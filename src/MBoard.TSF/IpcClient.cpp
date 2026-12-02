#include "IpcClient.h"
#include "Guids.h"
#include <windows.h>
#include <sstream>

namespace {

std::wstring Utf8ToWide(const std::string& utf8) {
    if (utf8.empty()) return L"";
    int needed = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), nullptr, 0);
    std::wstring out(needed, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), out.data(), needed);
    return out;
}

std::string ExtractJsonString(const std::string& json, const std::string& key) {
    std::string needle = "\"" + key + "\":\"";
    size_t pos = json.find(needle);
    if (pos == std::string::npos) return "";
    pos += needle.size();
    std::string val;
    for (size_t i = pos; i < json.size(); ++i) {
        if (json[i] == '\\' && i + 1 < json.size()) {
            char next = json[++i];
            if (next == 'u' && i + 4 < json.size()) {
                unsigned int code = std::stoul(json.substr(i + 1, 4), nullptr, 16);
                i += 4;
                if (code < 0x80) {
                    val.push_back((char)code);
                } else if (code < 0x800) {
                    val.push_back((char)(0xC0 | (code >> 6)));
                    val.push_back((char)(0x80 | (code & 0x3F)));
                } else {
                    val.push_back((char)(0xE0 | (code >> 12)));
                    val.push_back((char)(0x80 | ((code >> 6) & 0x3F)));
                    val.push_back((char)(0x80 | (code & 0x3F)));
                }
            } else {
                val.push_back(next);
            }
        } else if (json[i] == '"') {
            break;
        } else {
            val.push_back(json[i]);
        }
    }
    return val;
}

} // namespace

IpcKeyResponse IpcClient::Send(const IpcKeyRequest& req) {
    IpcKeyResponse resp;
    std::ostringstream oss;
    oss << "{\"Action\":\"" << req.action
        << "\",\"VkCode\":" << req.vkCode
        << ",\"Shift\":" << (req.shift ? "true" : "false")
        << ",\"Ctrl\":" << (req.ctrl ? "true" : "false")
        << ",\"Alt\":" << (req.alt ? "true" : "false")
        << ",\"CaretX\":" << req.caretX
        << ",\"CaretY\":" << req.caretY
        << ",\"CaretHeight\":" << req.caretHeight << "}";

    std::string payload = oss.str();
    char buf[4096] = {};
    DWORD bytesRead = 0;

    BOOL ok = CallNamedPipeW(
        MBOARD_PIPE_NAME,
        (LPVOID)payload.data(),
        (DWORD)payload.size(),
        buf,
        sizeof(buf) - 1,
        &bytesRead,
        120 // 120ms timeout so host apps never hang if server is closed
    );
    if (!ok || bytesRead == 0) {
        return resp;
    }

    std::string reply(buf, bytesRead);
    resp.handled = (reply.find("\"Handled\":true") != std::string::npos);
    resp.commitText = Utf8ToWide(ExtractJsonString(reply, "CommitText"));
    resp.markedText = Utf8ToWide(ExtractJsonString(reply, "MarkedText"));
    return resp;
}
