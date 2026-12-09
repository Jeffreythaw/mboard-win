#include "IpcClient.h"
#include "Guids.h"
#include <windows.h>
#include <sstream>

namespace {

ULONGLONG g_serverDownUntil = 0;
ULONGLONG g_lastLaunchAttempt = 0;

std::wstring Utf8ToWide(const std::string& utf8) {
    if (utf8.empty()) return L"";
    int needed = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), nullptr, 0);
    std::wstring out(needed, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), out.data(), needed);
    return out;
}

void AppendUtf8(std::string& out, unsigned int code) {
    if (code < 0x80) {
        out.push_back((char)code);
    } else if (code < 0x800) {
        out.push_back((char)(0xC0 | (code >> 6)));
        out.push_back((char)(0x80 | (code & 0x3F)));
    } else if (code < 0x10000) {
        out.push_back((char)(0xE0 | (code >> 12)));
        out.push_back((char)(0x80 | ((code >> 6) & 0x3F)));
        out.push_back((char)(0x80 | (code & 0x3F)));
    } else {
        out.push_back((char)(0xF0 | (code >> 18)));
        out.push_back((char)(0x80 | ((code >> 12) & 0x3F)));
        out.push_back((char)(0x80 | ((code >> 6) & 0x3F)));
        out.push_back((char)(0x80 | (code & 0x3F)));
    }
}

unsigned int ParseHex4(const std::string& json, size_t at) {
    if (at + 4 > json.size()) return 0xFFFD;
    unsigned int code = 0;
    for (size_t k = 0; k < 4; ++k) {
        char c = json[at + k];
        code <<= 4;
        if (c >= '0' && c <= '9') code |= (unsigned)(c - '0');
        else if (c >= 'a' && c <= 'f') code |= (unsigned)(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') code |= (unsigned)(c - 'A' + 10);
        else return 0xFFFD;
    }
    return code;
}

// Minimal JSON string extraction for the server's flat response object (handles \uXXXX incl. surrogate pairs).
std::string ExtractJsonString(const std::string& json, const std::string& key) {
    std::string needle = "\"" + key + "\":\"";
    size_t pos = json.find(needle);
    if (pos == std::string::npos) return "";
    pos += needle.size();
    std::string val;
    for (size_t i = pos; i < json.size(); ++i) {
        char ch = json[i];
        if (ch == '"') break;
        if (ch != '\\' || i + 1 >= json.size()) {
            val.push_back(ch);
            continue;
        }
        char next = json[++i];
        switch (next) {
        case 'n': val.push_back('\n'); break;
        case 't': val.push_back('\t'); break;
        case 'r': val.push_back('\r'); break;
        case 'b': val.push_back('\b'); break;
        case 'f': val.push_back('\f'); break;
        case 'u': {
            unsigned int code = ParseHex4(json, i + 1);
            i += 4;
            if (code >= 0xD800 && code <= 0xDBFF && i + 6 < json.size() && json[i + 1] == '\\' && json[i + 2] == 'u') {
                unsigned int low = ParseHex4(json, i + 3);
                if (low >= 0xDC00 && low <= 0xDFFF) {
                    code = 0x10000 + ((code - 0xD800) << 10) + (low - 0xDC00);
                    i += 6;
                }
            }
            AppendUtf8(val, code);
            break;
        }
        default: val.push_back(next); break; // \" \\ \/
        }
    }
    return val;
}

bool JsonBool(const std::string& json, const char* key) {
    std::string needle = std::string("\"") + key + "\":true";
    return json.find(needle) != std::string::npos;
}

bool IsAppContainerProcess() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return false;
    DWORD isAc = 0, len = 0;
    BOOL ok = GetTokenInformation(token, TokenIsAppContainer, &isAc, sizeof(isAc), &len);
    CloseHandle(token);
    return ok && isAc != 0;
}

} // namespace

bool IpcClient::ServerLikelyDown() {
    return GetTickCount64() < g_serverDownUntil;
}

IpcKeyResponse IpcClient::Send(const IpcKeyRequest& req) {
    IpcKeyResponse resp;
    std::ostringstream oss;
    oss << "{\"Action\":\"" << req.action
        << "\",\"VkCode\":" << req.vkCode
        << ",\"Shift\":" << (req.shift ? "true" : "false")
        << ",\"Ctrl\":" << (req.ctrl ? "true" : "false")
        << ",\"Alt\":" << (req.alt ? "true" : "false")
        << ",\"CapsLock\":" << (req.capsLock ? "true" : "false")
        << ",\"CaretX\":" << req.caretX
        << ",\"CaretY\":" << req.caretY
        << ",\"CaretHeight\":" << req.caretHeight << "}";

    std::string payload = oss.str();
    char buf[8192] = {};
    DWORD bytesRead = 0;

    BOOL ok = CallNamedPipeW(
        MBOARD_PIPE_NAME,
        (LPVOID)payload.data(),
        (DWORD)payload.size(),
        buf,
        sizeof(buf) - 1,
        &bytesRead,
        150 // short timeout so host apps never hang if the server is busy or closed
    );
    if (!ok || bytesRead == 0) {
        // Back off for 2 s: keys pass straight to the app instead of paying a failed round-trip each time.
        g_serverDownUntil = GetTickCount64() + 2000;
        return resp;
    }
    g_serverDownUntil = 0;

    std::string reply(buf, bytesRead);
    resp.ok = true;
    resp.handled = JsonBool(reply, "Handled");
    resp.hasCandidates = JsonBool(reply, "HasCandidates");
    resp.english = reply.find("\"ActiveLanguage\":\"en\"") != std::string::npos;
    resp.commitText = Utf8ToWide(ExtractJsonString(reply, "CommitText"));
    resp.markedText = Utf8ToWide(ExtractJsonString(reply, "MarkedText"));
    return resp;
}

void IpcClient::EnsureServerRunning(HMODULE dllModule) {
    ULONGLONG now = GetTickCount64();
    if (g_lastLaunchAttempt != 0 && now - g_lastLaunchAttempt < 10000) return;
    g_lastLaunchAttempt = now;

    if (WaitNamedPipeW(MBOARD_PIPE_NAME, 0) || GetLastError() != ERROR_FILE_NOT_FOUND) return; // exists (maybe busy)
    if (IsAppContainerProcess()) return; // a sandboxed app must not spawn the server inside its sandbox

    wchar_t path[MAX_PATH] = {};
    DWORD n = GetModuleFileNameW(dllModule, path, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return;
    wchar_t* slash = wcsrchr(path, L'\\');
    if (!slash) return;
    *(slash + 1) = L'\0';
    std::wstring exe = std::wstring(path) + MBOARD_SERVER_EXE;
    if (GetFileAttributesW(exe.c_str()) == INVALID_FILE_ATTRIBUTES) return;

    std::wstring cmd = L"\"" + exe + L"\"";
    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE,
                       CREATE_NO_WINDOW | CREATE_BREAKAWAY_FROM_JOB, nullptr, path, &si, &pi) ||
        CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE,
                       CREATE_NO_WINDOW, nullptr, path, &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}
