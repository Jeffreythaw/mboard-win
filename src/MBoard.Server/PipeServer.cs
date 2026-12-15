using System.IO;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using MBoard.Core;

namespace MBoard.Server;

/// <summary>
/// Named Pipe server bridging MBoardTSF.dll keystrokes to <see cref="KeyboardEngine"/>.
/// Runs several listeners so concurrent apps never get ERROR_PIPE_BUSY; a bad request never stops the loop.
/// </summary>
public sealed class PipeServer
{
    private const int ListenerCount = 4;

    public KeyboardEngine Engine { get; }

    public PipeServer(string? burmeseDictPath = null)
    {
        Engine = new KeyboardEngine(burmeseDictPath)
        {
            PokeFocusedApp = NativeInput.SendKey,
            Logger = Log,
        };
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var listeners = Enumerable.Range(0, ListenerCount).Select(_ => ListenLoopAsync(ct)).ToArray();
        await Task.WhenAll(listeners);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = PipeFactory.Create();
                await server.WaitForConnectionAsync(ct);

                // Requests can carry up to ~1000 chars of document text: read the whole message.
                using var message = new MemoryStream();
                var buffer = new byte[16384];
                do
                {
                    int read = await server.ReadAsync(buffer, ct);
                    if (read <= 0) break;
                    message.Write(buffer, 0, read);
                } while (!IsMessageComplete(server) && message.Length < 1_048_576);
                if (message.Length == 0) continue;

                KeyEventResponse resp;
                try
                {
                    var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    var req = JsonSerializer.Deserialize<KeyEventRequest>(json) ?? new KeyEventRequest();
                    resp = Engine.HandleRequest(req);
                }
                catch (Exception ex)
                {
                    Log($"request failed: {ex}");
                    resp = new KeyEventResponse { Handled = false };
                }

                var replyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(resp));
                await server.WriteAsync(replyBytes, ct);
                await server.FlushAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A broken client must never take the keyboard down: log and keep listening.
                Log($"pipe listener error: {ex.Message}");
                await Task.Delay(50, CancellationToken.None);
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private static bool IsMessageComplete(NamedPipeServerStream server)
    {
        try { return server.IsMessageComplete; }
        catch (InvalidOperationException) { return true; } // byte-mode fallback pipe
    }

    internal static void Log(string message)
    {
        try
        {
            // Diagnostics only — never log keystrokes, document text, or API keys.
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBoard");
            Directory.CreateDirectory(dir);
            PrivateFiles.RestrictPath(dir, isDirectory: true);
            var path = Path.Combine(dir, "server.log");
            File.AppendAllText(path, $"{DateTime.Now:O} {message}{Environment.NewLine}");
            PrivateFiles.RestrictPath(path, isDirectory: false);
        }
        catch { }
    }
}

/// <summary>
/// Creates the pipe with a DACL that also admits AppContainer (Store / UWP / WinUI) processes and a
/// low-integrity mandatory label, so MBoard works in Start search, Settings, new Notepad, etc.
/// Falls back to the default ACL if the native call fails.
/// </summary>
internal static class PipeFactory
{
    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint PIPE_TYPE_MESSAGE = 0x00000004;
    private const uint PIPE_READMODE_MESSAGE = 0x00000002;
    private const uint PIPE_WAIT = 0x00000000;
    private const uint PIPE_UNLIMITED_INSTANCES = 255;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string sddl, uint revision, out IntPtr securityDescriptor, IntPtr size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipeW(
        string name, uint openMode, uint pipeMode, uint maxInstances, uint outBuffer, uint inBuffer,
        uint defaultTimeout, ref SECURITY_ATTRIBUTES sa);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    private static bool _nativeFailed;

    public static NamedPipeServerStream Create()
    {
        if (OperatingSystem.IsWindows() && !_nativeFailed)
        {
            try
            {
                return CreateNative();
            }
            catch (Exception ex)
            {
                _nativeFailed = true;
                PipeServer.Log($"secure pipe creation failed, using default ACL: {ex.Message}");
            }
        }
        return new NamedPipeServerStream(
            IpcProtocol.PipeShortName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Message,
            PipeOptions.Asynchronous);
    }

    private static NamedPipeServerStream CreateNative()
    {
        string userSid = WindowsIdentity.GetCurrent().User?.Value ?? "OW";
        // SYSTEM + current user full access; ALL APPLICATION PACKAGES + ALL RESTRICTED APPLICATION PACKAGES read/write;
        // low-integrity label so low-IL hosts (e.g. sandboxed browser renderers, AppContainers) can connect.
        string sddl = $"D:(A;;GA;;;SY)(A;;GA;;;{userSid})(A;;GRGW;;;AC)(A;;GRGW;;;S-1-15-2-2)S:(ML;;NW;;;LW)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd };
            var handle = CreateNamedPipeW(
                IpcProtocol.PipeName,
                PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
                PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT,
                PIPE_UNLIMITED_INSTANCES, 65536, 65536, 0, ref sa);
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(sd);
        }
    }
}

/// <summary>SendInput helper used to deliver a popup mouse click to the focused app's TSF DLL.</summary>
internal static class NativeInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    public static void SendKey(int vk)
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = (ushort)vk;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki.wVk = (ushort)vk;
        inputs[1].u.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }
}
