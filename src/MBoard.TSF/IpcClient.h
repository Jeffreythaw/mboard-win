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
};

struct IpcKeyResponse {
    bool ok = false;          // false = server unreachable (key goes to the app untouched)
    bool handled = false;
    bool hasCandidates = false;
    bool english = false;
    std::wstring commitText;
    std::wstring markedText;
};

class IpcClient {
public:
    static IpcKeyResponse Send(const IpcKeyRequest& req);

    // True while the server recently failed to answer (avoids a pipe round-trip per key when it is down).
    static bool ServerLikelyDown();

    // Starts MBoard.Server.exe next to MBoardTSF.dll if the pipe does not exist (throttled, skipped in AppContainers).
    static void EnsureServerRunning(HMODULE dllModule);
};
