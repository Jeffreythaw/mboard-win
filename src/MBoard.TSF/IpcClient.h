#pragma once
#include <string>

struct IpcKeyRequest {
    std::string action = "keydown";
    int vkCode = 0;
    bool shift = false;
    bool ctrl = false;
    bool alt = false;
    int caretX = 0;
    int caretY = 0;
    int caretHeight = 20;
};

struct IpcKeyResponse {
    bool handled = false;
    std::wstring commitText;
    std::wstring markedText;
};

class IpcClient {
public:
    static IpcKeyResponse Send(const IpcKeyRequest& req);
};
