namespace MBoard.Core;

/// <summary>
/// Named Pipe IPC protocol between the thin C++ TSF DLL (MBoardTSF.dll)
/// and the C# .NET 8 Engine/UI server (MBoard.Server.exe).
/// </summary>
public static class IpcProtocol
{
    public const string PipeName = @"\\.\pipe\MBoardWinEngine";
}

public sealed class KeyEventRequest
{
    public string Action { get; set; } = "keydown"; // "keydown" | "commit" | "deactivate"
    public int VkCode { get; set; }
    public bool Shift { get; set; }
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public int CaretX { get; set; }
    public int CaretY { get; set; }
    public int CaretHeight { get; set; } = 20;
}

public sealed class KeyEventResponse
{
    public bool Handled { get; set; }
    public string? CommitText { get; set; }
    public string? MarkedText { get; set; }
    public string ActiveLanguage { get; set; } = "my";
}
