#pragma once
#include <windows.h>
#include <string>

struct IpcKeyRequest {
    std::string action = "keydown";
    int vkCode = 0;
    bool shift = false;
    bool ctrl = false;
    bool alt = false;
    bool capsLock = false;
    int caretX = 0;      // composition / caret left, physical screen px
    int caretY = 0;      // bottom of the caret line, physical screen px
    int caretHeight = 20;
    bool hasBefore = false;       // true when the app exposed the text before the caret
    std::wstring before;          // document text right before the caret / composition
    bool beforeIsStart = false;   // `before` reaches the start of the document
    std::wstring selection;       // selected text (Ctrl+Alt hotkeys only)
    std::wstring app;             // host exe name, lower case
    bool secureField = false;     // password / secure edit control — engine stays off
};

struct IpcKeyResponse {
    bool ok = false;          // false = server unreachable (key goes to the app untouched)
    bool handled = false;
    bool hasCandidates = false;
    bool english = false;
    std::wstring commitText;
    std::wstring markedText;
    std::wstring replaceBefore;   // verify + replace this text right before the caret with commitText
    std::wstring expectSelection; // verify + replace the selection with commitText
};

class IpcClient {
public:
    static IpcKeyResponse Send(const IpcKeyRequest& req);

    // True while the server recently failed to answer (avoids a pipe round-trip per key when it is down).
    static bool ServerLikelyDown();

    // Starts MBoard.Server.exe next to MBoardTSF.dll if the pipe does not exist (throttled, skipped in AppContainers).
    static void EnsureServerRunning(HMODULE dllModule);

    // Lower-case file name of the host process (e.g. L"notepad.exe"), computed once.
    static const std::wstring& HostAppName();
};
