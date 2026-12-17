using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MBoard.Core;

/// <summary>Persists cloud AI API keys outside plaintext <c>ai-config.json</c>.</summary>
public interface IApiKeyStore
{
    IReadOnlyList<string> ReadKeys();
    void WriteKeys(IReadOnlyList<string> keys);
    void Clear();
}

/// <summary>In-memory store for unit tests.</summary>
public sealed class MemoryApiKeyStore : IApiKeyStore
{
    private readonly List<string> _keys = new();

    public IReadOnlyList<string> ReadKeys() => _keys.ToList();

    public void WriteKeys(IReadOnlyList<string> keys)
    {
        _keys.Clear();
        foreach (var k in AIKeyPool.ResolveKeys(null, keys)) _keys.Add(k);
    }

    public void Clear() => _keys.Clear();
}

/// <summary>
/// Owner-only file fallback used when Windows Credential Manager is unavailable
/// (non-Windows CI). Not used on real Windows installs.
/// </summary>
public sealed class FileApiKeyStore : IApiKeyStore
{
    public string Path { get; }

    public FileApiKeyStore(string path) => Path = path;

    public IReadOnlyList<string> ReadKeys()
    {
        try
        {
            if (!File.Exists(Path)) return Array.Empty<string>();
            var json = File.ReadAllText(Path, Encoding.UTF8);
            var keys = JsonSerializer.Deserialize<List<string>>(json);
            return AIKeyPool.ResolveKeys(null, keys);
        }
        catch { return Array.Empty<string>(); }
    }

    public void WriteKeys(IReadOnlyList<string> keys)
    {
        var clean = AIKeyPool.ResolveKeys(null, keys);
        if (clean.Count == 0) { Clear(); return; }
        PrivateFiles.Write(Path, JsonSerializer.Serialize(clean));
    }

    public void Clear()
    {
        try { if (File.Exists(Path)) File.Delete(Path); } catch { }
    }
}

/// <summary>Windows Credential Manager (CRED_TYPE_GENERIC) for MBoard AI API keys.</summary>
public sealed class WindowsCredentialApiKeyStore : IApiKeyStore
{
    public const string TargetName = "MBoard/AI/ApiKeys";

    public IReadOnlyList<string> ReadKeys()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<string>();
        if (!CredRead(TargetName, CredType.Generic, 0, out var ptr) || ptr == IntPtr.Zero)
            return Array.Empty<string>();
        try
        {
            var cred = Marshal.PtrToStructure<NativeCredential>(ptr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0)
                return Array.Empty<string>();
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            var text = Encoding.UTF8.GetString(bytes);
            try
            {
                var keys = JsonSerializer.Deserialize<List<string>>(text);
                return AIKeyPool.ResolveKeys(null, keys);
            }
            catch
            {
                // Older / hand-edited: one key per line.
                return AIKeyPool.ResolveKeys(null, text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            }
        }
        finally { CredFree(ptr); }
    }

    public void WriteKeys(IReadOnlyList<string> keys)
    {
        if (!OperatingSystem.IsWindows()) return;
        var clean = AIKeyPool.ResolveKeys(null, keys);
        if (clean.Count == 0) { Clear(); return; }
        var blob = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(clean));
        var blobPtr = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var cred = new NativeCredential
            {
                Type = CredType.Generic,
                TargetName = TargetName,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersist.LocalMachine,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                UserName = null,
                Comment = "MBoard AI API keys",
            };
            if (!CredWrite(ref cred, 0))
                throw new InvalidOperationException($"CredWrite failed: {Marshal.GetLastWin32Error()}");
        }
        finally { Marshal.FreeHGlobal(blobPtr); }
    }

    public void Clear()
    {
        if (!OperatingSystem.IsWindows()) return;
        CredDelete(TargetName, CredType.Generic, 0);
    }

    private enum CredType : uint { Generic = 1 }
    private enum CredPersist : uint { Session = 1, LocalMachine = 2, Enterprise = 3 }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public CredType Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public CredPersist Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite([In] ref NativeCredential userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, CredType type, int reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, CredType type, int flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);
}

public static class ApiKeyStore
{
    /// <summary>Credential Manager on Windows; owner-only file under <paramref name="dataDirectory"/> elsewhere.</summary>
    public static IApiKeyStore CreateDefault(string dataDirectory)
    {
        if (OperatingSystem.IsWindows()) return new WindowsCredentialApiKeyStore();
        return new FileApiKeyStore(Path.Combine(dataDirectory, "api-keys.secret"));
    }
}
