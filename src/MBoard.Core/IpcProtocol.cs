namespace MBoard.Core;

/// <summary>
/// Named Pipe IPC protocol between the thin C++ TSF DLL (MBoardTSF.dll)
/// and the C# .NET 8 Engine/UI server (MBoard.Server.exe).
///
/// Contract: every <see cref="KeyEventResponse.MarkedText"/> is the FULL current composition after the
/// request was handled (empty = no composition). The DLL commits <see cref="KeyEventResponse.CommitText"/>
/// first, then shows MarkedText as the underlined composition.
/// </summary>
public static class IpcProtocol
{
    public const string PipeName = @"\\.\pipe\MBoardWinEngine";
    public const string PipeShortName = "MBoardWinEngine";

    /// <summary>Virtual key the server injects (SendInput) after a mouse click on the candidate popup,
    /// so the focused app's TSF DLL asks the server for the clicked candidate.</summary>
    public const int VK_CANDIDATE_CLICK = 0x87; // VK_F24

    public static bool IsModifierKey(int vk) => vk is
        0x10 or 0x11 or 0x12 or          // Shift, Ctrl, Alt
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or // L/R variants
        0x14 or 0x90 or 0x91 or          // Caps / Num / Scroll lock
        0x5B or 0x5C or 0x5D;            // Win keys, Apps
}

public sealed class KeyEventRequest
{
    public string Action { get; set; } = "keydown"; // "keydown" | "commit" | "deactivate" | "focus"
    public int VkCode { get; set; }
    public bool Shift { get; set; }
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool CapsLock { get; set; }
    /// <summary>Screen position (physical pixels) of the composition start / caret: left edge.</summary>
    public int CaretX { get; set; }
    /// <summary>Screen position (physical pixels) of the bottom of the caret line.</summary>
    public int CaretY { get; set; }
    public int CaretHeight { get; set; } = 20;
    /// <summary>Document text right before the caret (before the composition, if any); null when the app
    /// does not expose its text. Up to 64 chars, or up to 1000 for Ctrl+Alt hotkeys and server pokes.</summary>
    public string? Before { get; set; }
    /// <summary>True when <see cref="Before"/> reaches the start of the document.</summary>
    public bool BeforeIsStart { get; set; }
    /// <summary>Selected text (only sent for Ctrl+Alt hotkeys, max 1000 chars).</summary>
    public string? Selection { get; set; }
    /// <summary>Host process executable name, lower case (e.g. "notepad.exe").</summary>
    public string App { get; set; } = "";
    /// <summary>
    /// True when the focused edit control is a password / secure field (TSF input scope or
    /// HWND ES_PASSWORD / PasswordBox heuristics). Engine must not suggest, learn, or call AI.
    /// </summary>
    public bool SecureField { get; set; }
}

public sealed class KeyEventResponse
{
    public bool Handled { get; set; }
    public string? CommitText { get; set; }
    public string? MarkedText { get; set; }
    public string ActiveLanguage { get; set; } = "my";
    /// <summary>True while typing one English term in Myanmar mode (Alt+Shift+Space / mixedTyping).</summary>
    public bool TemporaryEnglish { get; set; }
    public bool HasCandidates { get; set; }
    /// <summary>When set, the DLL replaces exactly this text right before the caret with CommitText —
    /// only after re-reading the document and verifying it is still there (otherwise nothing is inserted).</summary>
    public string? ReplaceBefore { get; set; }
    /// <summary>When set, the DLL replaces the current selection with CommitText, only if the selection
    /// still equals this text.</summary>
    public string? ExpectSelection { get; set; }
}
