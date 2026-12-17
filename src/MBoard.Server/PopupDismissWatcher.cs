using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MBoard.Server;

/// <summary>
/// Closes the suggestion bar when the user clicks anywhere outside it (in the text field, another window,
/// a browser's autofill list) or switches apps — mboard-mac 0.6.x "Suggestion popup no longer sticks".
/// A low-level mouse hook is installed only while the bar is visible; the foreground hook is always on.
/// Both run on the WPF UI thread (its message loop delivers the callbacks).
/// </summary>
internal sealed class PopupDismissWatcher : IDisposable
{
    private readonly Window _popup;
    private readonly Action _dismiss;
    private readonly LowLevelMouseProc _mouseProc;
    private readonly WinEventProc _winEventProc;
    private IntPtr _mouseHook;
    private readonly IntPtr _foregroundHook;

    public PopupDismissWatcher(Window popup, Action dismiss)
    {
        _popup = popup;
        _dismiss = dismiss;
        _mouseProc = MouseHook;          // keep the delegates alive for the hooks' lifetime
        _winEventProc = ForegroundChanged;
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
            _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _popup.IsVisibleChanged += (_, _) =>
        {
            if (_popup.IsVisible) InstallMouseHook();
            else RemoveMouseHook();
        };
    }

    private void InstallMouseHook()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
        if (_mouseHook == IntPtr.Zero) PipeServer.Log($"mouse hook failed: {Marshal.GetLastWin32Error()}");
    }

    private void RemoveMouseHook()
    {
        if (_mouseHook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_mouseHook);
        _mouseHook = IntPtr.Zero;
    }

    private IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Keep this cheap: Windows drops slow low-level hooks.
        if (nCode >= 0 && (int)wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (!IsOverPopup(info.pt)) Dismiss();
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void ForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!_popup.IsVisible) return;
        var popupHwnd = new WindowInteropHelper(_popup).Handle;
        if (hwnd != popupHwnd) Dismiss();
    }

    private bool IsOverPopup(POINT pt)
    {
        var hwnd = new WindowInteropHelper(_popup).Handle;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r)
            && pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom;
    }

    private void Dismiss() => ThreadPool.QueueUserWorkItem(_ =>
    {
        try { _dismiss(); }
        catch (Exception ex) { PipeServer.Log($"dismiss failed: {ex.Message}"); }
    });

    public void Dispose()
    {
        RemoveMouseHook();
        if (_foregroundHook != IntPtr.Zero) UnhookWinEvent(_foregroundHook);
    }

    // ---------------- Win32

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData, flags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc proc,
                                                 uint idProcess, uint idThread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
