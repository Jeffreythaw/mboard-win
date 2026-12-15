#include "TextService.h"
#include "DisplayAttribute.h"
#include "Guids.h"
#include "IpcClient.h"

#include <inputscope.h>
#include <oleauto.h>

#ifndef ES_PASSWORD
#define ES_PASSWORD 0x0020L
#endif
#ifndef EM_GETPASSWORDCHAR
#define EM_GETPASSWORDCHAR 0x00D2
#endif

namespace {

// HWND password heuristics: classic Edit ES_PASSWORD, EM_GETPASSWORDCHAR, WPF PasswordBox class.
bool IsPasswordHwnd(HWND hwnd) {
    for (int depth = 0; hwnd && depth < 5; depth++, hwnd = GetParent(hwnd)) {
        LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
        if (style & ES_PASSWORD) return true;
        if (SendMessageW(hwnd, EM_GETPASSWORDCHAR, 0, 0) != 0) return true;
        wchar_t cls[256] = {};
        if (GetClassNameW(hwnd, cls, 256) > 0) {
            if (_wcsicmp(cls, L"PasswordBox") == 0) return true;
            if (wcsstr(cls, L"Password") != nullptr || wcsstr(cls, L"password") != nullptr) return true;
        }
    }
    return false;
}

bool InputScopeIsPassword(ITfContext* pic, TfEditCookie ec) {
    if (!pic) return false;
    ITfReadOnlyProperty* prop = nullptr;
    if (FAILED(pic->GetAppProperty(MBOARD_PROP_INPUTSCOPE, &prop)) || !prop) return false;
    bool secure = false;
    TF_SELECTION sel = {};
    ULONG fetched = 0;
    if (SUCCEEDED(pic->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) && fetched == 1 && sel.range) {
        VARIANT var;
        VariantInit(&var);
        if (SUCCEEDED(prop->GetValue(ec, sel.range, &var)) && var.vt == VT_UNKNOWN && var.punkVal) {
            ITfInputScope* scope = nullptr;
            if (SUCCEEDED(var.punkVal->QueryInterface(IID_ITfInputScope, (void**)&scope)) && scope) {
                InputScope* scopes = nullptr;
                UINT count = 0;
                if (SUCCEEDED(scope->GetInputScopes(&scopes, &count)) && scopes && count > 0) {
                    for (UINT i = 0; i < count; i++) {
                        InputScope s = scopes[i];
                        // IS_PASSWORD (18) is the documented secure-field scope in inputscope.h.
                        // Do not reference later enum names — older Windows SDKs omit them.
                        if (s == IS_PASSWORD) {
                            secure = true;
                            break;
                        }
                    }
                    CoTaskMemFree(scopes);
                }
                scope->Release();
            }
        }
        VariantClear(&var);
        sel.range->Release();
    }
    prop->Release();
    return secure;
}

} // namespace (password helpers)

namespace {

bool IsModifierKey(WPARAM vk) {
    switch (vk) {
    case VK_SHIFT: case VK_CONTROL: case VK_MENU:
    case VK_LSHIFT: case VK_RSHIFT: case VK_LCONTROL: case VK_RCONTROL: case VK_LMENU: case VK_RMENU:
    case VK_CAPITAL: case VK_NUMLOCK: case VK_SCROLL:
    case VK_LWIN: case VK_RWIN: case VK_APPS:
        return true;
    default:
        return false;
    }
}

bool KeyDown(int vk) { return (GetKeyState(vk) & 0x8000) != 0; }

// Base for the small ref-counted edit sessions below.
class EditSessionBase : public ITfEditSession {
public:
    EditSessionBase(MBoardTextService* svc, ITfContext* ctx) : _svc(svc), _ctx(ctx) {
        _svc->AddRef();
        _ctx->AddRef();
    }
    virtual ~EditSessionBase() {
        _ctx->Release();
        _svc->Release();
    }
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override {
        if (!ppvObj) return E_INVALIDARG;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfEditSession)) {
            *ppvObj = static_cast<ITfEditSession*>(this);
            AddRef();
            return S_OK;
        }
        *ppvObj = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        ULONG r = InterlockedDecrement(&_ref);
        if (r == 0) delete this;
        return r;
    }

protected:
    LONG _ref = 1;
    MBoardTextService* _svc;
    ITfContext* _ctx;
};

// Synchronous key session: read the caret rect, ask the engine, apply the result — all under one document lock,
// so the popup is placed at the real text caret and commit text lands before the app sees a passed-through key.
class KeyEditSession : public EditSessionBase {
public:
    KeyEditSession(MBoardTextService* svc, ITfContext* ctx, const IpcKeyRequest& req)
        : EditSessionBase(svc, ctx), _req(req) {}

    STDMETHODIMP DoEditSession(TfEditCookie ec) override {
        _req.secureField = _svc->IsSecureField(ec, _ctx);
        _svc->FillCaretRect(ec, _ctx, _req);
        // Never read document text from a password field. Otherwise Ctrl+Alt hotkeys /
        // Auto Grammar pokes need the paragraph around the caret.
        if (!_req.secureField) {
            bool wide = (_req.ctrl && _req.alt) || _req.vkCode == MBOARD_VK_CANDIDATE_CLICK;
            _svc->FillTextContext(ec, _ctx, _req, wide);
        }
        response = IpcClient::Send(_req);
        if (!response.ok) return S_OK;
        if (_req.secureField) {
            // Drop any leftover composition; do not insert engine text into the password field.
            if (_svc->HasComposition()) _svc->EndCompositionKeepingText(ec);
            return S_OK;
        }
        if (NeedsEdit(response, _svc->HasComposition()))
            _svc->ApplyEdit(ec, _ctx, response);
        return S_OK;
    }

    static bool NeedsEdit(const IpcKeyResponse& r, bool hasComposition) {
        return !r.commitText.empty() || !r.markedText.empty() || !r.replaceBefore.empty() ||
               !r.expectSelection.empty() || hasComposition;
    }

    IpcKeyResponse response;

private:
    IpcKeyRequest _req;
};

// Asynchronous fallback used when the app refuses a synchronous lock.
class ApplyEditSession : public EditSessionBase {
public:
    ApplyEditSession(MBoardTextService* svc, ITfContext* ctx, IpcKeyResponse resp)
        : EditSessionBase(svc, ctx), _resp(std::move(resp)) {}

    STDMETHODIMP DoEditSession(TfEditCookie ec) override {
        _svc->ApplyEdit(ec, _ctx, _resp);
        return S_OK;
    }

private:
    IpcKeyResponse _resp;
};

// Ends a composition we already handed off (focus change / deactivation). Owns one reference to it.
class EndCompositionEditSession : public EditSessionBase {
public:
    EndCompositionEditSession(MBoardTextService* svc, ITfContext* ctx, ITfComposition* composition)
        : EditSessionBase(svc, ctx), _composition(composition) {}
    ~EndCompositionEditSession() override {
        if (_composition) _composition->Release();
    }
    STDMETHODIMP DoEditSession(TfEditCookie ec) override {
        if (!_composition) return S_OK;
        ITfRange* range = nullptr;
        if (SUCCEEDED(_composition->GetRange(&range)) && range) {
            _svc->ClearMarkedAttribute(ec, _ctx, range);
            range->Release();
        }
        _composition->EndComposition(ec);
        return S_OK;
    }

private:
    ITfComposition* _composition;
};

} // namespace

// Reject Excel denormal / off-screen / absurd heights (Mac caretScreenRect.usable).
static bool CaretRectUsable(const RECT& rc) {
    int h = rc.bottom - rc.top;
    if (h < 4 || h > 120) return false;
    if (rc.left == 0 && rc.top == 0 && rc.right == 0 && rc.bottom == 0) return false;
    POINT mid = { (rc.left + rc.right) / 2, (rc.top + rc.bottom) / 2 };
    HMONITOR mon = MonitorFromPoint(mid, MONITOR_DEFAULTTONULL);
    return mon != nullptr;
}

static void ApplyCaretRect(IpcKeyRequest& req, const RECT& rc) {
    req.caretX = rc.left;
    req.caretY = rc.bottom;
    int h = rc.bottom - rc.top;
    req.caretHeight = h > 0 ? h : 20;
}

// Span caret + composition when both are nearby; prefer composition when far (stale Chromium).
static RECT AnchorCaret(const RECT& caret, const RECT& composition) {
    int caretH = caret.bottom - caret.top;
    int compH = composition.bottom - composition.top;
    int lines = caretH > compH ? caretH : compH;
    int apartTop = composition.top - caret.bottom;
    int apartBot = caret.top - composition.bottom;
    int apart = apartTop > apartBot ? apartTop : apartBot;
    if (apart > 3 * lines) return composition;
    RECT out = caret;
    out.top = caret.top < composition.top ? caret.top : composition.top;
    out.bottom = caret.bottom > composition.bottom ? caret.bottom : composition.bottom;
    return out;
}

void FillCaretFromGuiThread(IpcKeyRequest& req) {
    GUITHREADINFO gti = {};
    gti.cbSize = sizeof(gti);
    HWND fg = GetForegroundWindow();
    DWORD tid = fg ? GetWindowThreadProcessId(fg, nullptr) : 0;
    if (GetGUIThreadInfo(tid, &gti) && gti.hwndCaret) {
        RECT rc = gti.rcCaret;
        POINT tl = { rc.left, rc.top };
        POINT br = { rc.right, rc.bottom };
        ClientToScreen(gti.hwndCaret, &tl);
        ClientToScreen(gti.hwndCaret, &br);
        rc.left = tl.x; rc.top = tl.y; rc.right = br.x; rc.bottom = br.y;
        if (CaretRectUsable(rc)) {
            ApplyCaretRect(req, rc);
            return;
        }
    }
    // Otherwise leave 0,0: the server falls back to last-good / mouse.
}

MBoardTextService::MBoardTextService() { InterlockedIncrement(&g_dllRefCount); }
MBoardTextService::~MBoardTextService() {
    Deactivate();
    InterlockedDecrement(&g_dllRefCount);
}

STDMETHODIMP MBoardTextService::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfTextInputProcessor) || IsEqualIID(riid, IID_ITfTextInputProcessorEx)) {
        *ppvObj = static_cast<ITfTextInputProcessorEx*>(this);
    } else if (IsEqualIID(riid, IID_ITfKeyEventSink)) {
        *ppvObj = static_cast<ITfKeyEventSink*>(this);
    } else if (IsEqualIID(riid, IID_ITfCompositionSink)) {
        *ppvObj = static_cast<ITfCompositionSink*>(this);
    } else if (IsEqualIID(riid, IID_ITfDisplayAttributeProvider)) {
        *ppvObj = static_cast<ITfDisplayAttributeProvider*>(this);
    } else if (IsEqualIID(riid, IID_ITfThreadMgrEventSink)) {
        *ppvObj = static_cast<ITfThreadMgrEventSink*>(this);
    } else {
        *ppvObj = nullptr;
        return E_NOINTERFACE;
    }
    AddRef();
    return S_OK;
}

STDMETHODIMP_(ULONG) MBoardTextService::AddRef() { return InterlockedIncrement(&_refCount); }
STDMETHODIMP_(ULONG) MBoardTextService::Release() {
    ULONG r = InterlockedDecrement(&_refCount);
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP MBoardTextService::Activate(ITfThreadMgr* ptim, TfClientId tid) {
    return ActivateEx(ptim, tid, 0);
}

STDMETHODIMP MBoardTextService::ActivateEx(ITfThreadMgr* ptim, TfClientId tid, DWORD) {
    if (!ptim) return E_INVALIDARG;
    _threadMgr = ptim;
    _threadMgr->AddRef();
    _clientId = tid;

    ITfKeystrokeMgr* keyMgr = nullptr;
    if (SUCCEEDED(_threadMgr->QueryInterface(IID_ITfKeystrokeMgr, (void**)&keyMgr)) && keyMgr) {
        _keySinkAdvised = SUCCEEDED(keyMgr->AdviseKeyEventSink(_clientId, static_cast<ITfKeyEventSink*>(this), TRUE));
        keyMgr->Release();
    }

    ITfSource* source = nullptr;
    if (SUCCEEDED(_threadMgr->QueryInterface(IID_ITfSource, (void**)&source)) && source) {
        if (FAILED(source->AdviseSink(IID_ITfThreadMgrEventSink, static_cast<ITfThreadMgrEventSink*>(this), &_threadMgrSinkCookie)))
            _threadMgrSinkCookie = TF_INVALID_COOKIE;
        source->Release();
    }

    ITfCategoryMgr* catMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER, IID_ITfCategoryMgr, (void**)&catMgr)) && catMgr) {
        catMgr->RegisterGUID(GUID_MBoardDisplayAttributeInput, &_markedAttrAtom);
        catMgr->Release();
    }

    // Start the engine if nobody has yet (e.g. autostart disabled): no more "keyboard silently does nothing".
    IpcClient::EnsureServerRunning(g_hInst);
    return S_OK;
}

STDMETHODIMP MBoardTextService::Deactivate() {
    if (_composition) RequestEndComposition(); // must run before _clientId is cleared
    if (_threadMgr) {
        if (_keySinkAdvised) {
            ITfKeystrokeMgr* keyMgr = nullptr;
            if (SUCCEEDED(_threadMgr->QueryInterface(IID_ITfKeystrokeMgr, (void**)&keyMgr)) && keyMgr) {
                keyMgr->UnadviseKeyEventSink(_clientId);
                keyMgr->Release();
            }
            _keySinkAdvised = false;
        }
        if (_threadMgrSinkCookie != TF_INVALID_COOKIE) {
            ITfSource* source = nullptr;
            if (SUCCEEDED(_threadMgr->QueryInterface(IID_ITfSource, (void**)&source)) && source) {
                source->UnadviseSink(_threadMgrSinkCookie);
                source->Release();
            }
            _threadMgrSinkCookie = TF_INVALID_COOKIE;
        }
        _threadMgr->Release();
        _threadMgr = nullptr;

        if (!IpcClient::ServerLikelyDown()) {
            IpcKeyRequest req;
            req.action = "deactivate";
            IpcClient::Send(req);
        }
    }
    _clientId = TF_CLIENTID_NULL;
    return S_OK;
}

// ---------------- key handling

bool MBoardTextService::WantsKey(WPARAM vk) const {
    if (IsModifierKey(vk)) return false;              // never let Shift alone touch the composition
    if (vk == MBOARD_VK_CANDIDATE_CLICK) return true;   // popup mouse click poke from the server
    if (KeyDown(VK_CONTROL) && KeyDown(VK_MENU) && (vk == 'R' || vk == 'L' || vk == 'Z') && !IpcClient::ServerLikelyDown())
        return true;                                    // Ctrl+Alt+R AI Rewrite, Ctrl+Alt+L Local Translate, Ctrl+Alt+Z undo
    if (!KeyDown(VK_CONTROL) && KeyDown(VK_MENU) && KeyDown(VK_SHIFT) && vk == VK_SPACE && !IpcClient::ServerLikelyDown())
        return true;                                    // Alt+Shift+Space temporary English word
    if (KeyDown(VK_CONTROL) || KeyDown(VK_MENU))
        return _composition != nullptr;                 // commit before Ctrl+C / Alt+Tab …, otherwise hands off
    if (IpcClient::ServerLikelyDown())
        return _composition != nullptr;                 // server gone: type plain text
    return true;
}

IpcKeyRequest MBoardTextService::BuildRequest(WPARAM vk) const {
    IpcKeyRequest req;
    req.action = "keydown";
    req.vkCode = (int)vk;
    req.shift = KeyDown(VK_SHIFT);
    req.ctrl = KeyDown(VK_CONTROL);
    req.alt = KeyDown(VK_MENU);
    req.capsLock = (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
    req.app = IpcClient::HostAppName();
    return req;
}

STDMETHODIMP MBoardTextService::OnSetFocus(BOOL) { return S_OK; }
STDMETHODIMP MBoardTextService::OnTestKeyUp(ITfContext*, WPARAM, LPARAM, BOOL* pfEaten) {
    if (pfEaten) *pfEaten = FALSE;
    return S_OK;
}
STDMETHODIMP MBoardTextService::OnKeyUp(ITfContext*, WPARAM, LPARAM, BOOL* pfEaten) {
    if (pfEaten) *pfEaten = FALSE;
    return S_OK;
}
STDMETHODIMP MBoardTextService::OnPreservedKey(ITfContext*, REFGUID, BOOL* pfEaten) {
    if (pfEaten) *pfEaten = FALSE;
    return S_OK;
}

STDMETHODIMP MBoardTextService::OnTestKeyDown(ITfContext*, WPARAM wParam, LPARAM, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    if (IpcClient::ServerLikelyDown()) IpcClient::EnsureServerRunning(g_hInst);
    *pfEaten = WantsKey(wParam) ? TRUE : FALSE;
    return S_OK;
}

STDMETHODIMP MBoardTextService::OnKeyDown(ITfContext* pic, WPARAM wParam, LPARAM, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    *pfEaten = FALSE;
    if (!WantsKey(wParam)) return S_OK;

    IpcKeyRequest req = BuildRequest(wParam);
    IpcKeyResponse resp;

    bool done = false;
    if (pic) {
        auto* session = new KeyEditSession(this, pic, req);
        HRESULT hrSession = E_FAIL;
        HRESULT hr = pic->RequestEditSession(_clientId, session, TF_ES_SYNC | TF_ES_READWRITE, &hrSession);
        if (SUCCEEDED(hr) && SUCCEEDED(hrSession)) {
            resp = session->response;
            done = true;
        }
        session->Release();
    }

    if (!done) {
        // No synchronous document lock: HWND password heuristic only (no TSF input scope).
        req.secureField = IsPasswordHwnd(GetFocus());
        FillCaretFromGuiThread(req);
        resp = IpcClient::Send(req);
        if (resp.ok && !req.secureField && pic && KeyEditSession::NeedsEdit(resp, _composition != nullptr)) {
            auto* apply = new ApplyEditSession(this, pic, resp);
            HRESULT hrSession = S_OK;
            pic->RequestEditSession(_clientId, apply, TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hrSession);
            apply->Release();
        }
    }

    if (!resp.ok) {
        IpcClient::EnsureServerRunning(g_hInst);
        *pfEaten = FALSE;
        return S_OK;
    }
    *pfEaten = resp.handled ? TRUE : FALSE;
    return S_OK;
}

// ---------------- composition

STDMETHODIMP MBoardTextService::OnCompositionTerminated(TfEditCookie, ITfComposition* pComposition) {
    // The app ended our composition (mouse click elsewhere, focus change, …). The text stays in the
    // document; tell the engine to forget its copy so it does not get committed twice.
    if (_composition && _composition == pComposition) {
        _composition->Release();
        _composition = nullptr;
    }
    if (!IpcClient::ServerLikelyDown()) {
        IpcKeyRequest req;
        req.action = "commit";
        IpcClient::Send(req);
    }
    return S_OK;
}

void MBoardTextService::FillCaretRect(TfEditCookie ec, ITfContext* pic, IpcKeyRequest& req) {
    ITfContextView* view = nullptr;
    if (FAILED(pic->GetActiveView(&view)) || !view) {
        FillCaretFromGuiThread(req);
        return;
    }

    RECT selRc = {};
    bool haveSel = false;
    TF_SELECTION sel = {};
    ULONG fetched = 0;
    if (SUCCEEDED(pic->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) && fetched == 1 && sel.range) {
        BOOL clipped = FALSE;
        if (SUCCEEDED(view->GetTextExt(ec, sel.range, &selRc, &clipped)) && CaretRectUsable(selRc))
            haveSel = true;
        sel.range->Release();
    }

    RECT compRc = {};
    bool haveComp = false;
    if (_composition) {
        ITfRange* range = nullptr;
        if (SUCCEEDED(_composition->GetRange(&range)) && range) {
            BOOL clipped = FALSE;
            if (SUCCEEDED(view->GetTextExt(ec, range, &compRc, &clipped)) && CaretRectUsable(compRc))
                haveComp = true;
            range->Release();
        }
    }
    view->Release();

    if (haveSel && haveComp) {
        ApplyCaretRect(req, AnchorCaret(selRc, compRc));
        return;
    }
    if (haveComp) {
        ApplyCaretRect(req, compRc);
        return;
    }
    if (haveSel) {
        ApplyCaretRect(req, selRc);
        return;
    }
    FillCaretFromGuiThread(req);
}

void MBoardTextService::SetMarkedAttribute(TfEditCookie ec, ITfContext* pic, ITfRange* range, bool on) {
    if (_markedAttrAtom == TF_INVALID_GUIDATOM || !range) return;
    ITfProperty* prop = nullptr;
    if (FAILED(pic->GetProperty(MBOARD_PROP_ATTRIBUTE, &prop)) || !prop) return;
    if (on) {
        VARIANT var;
        VariantInit(&var);
        var.vt = VT_I4;
        var.lVal = (LONG)_markedAttrAtom;
        prop->SetValue(ec, range, &var);
    } else {
        prop->Clear(ec, range);
    }
    prop->Release();
}

void MBoardTextService::EndCompositionKeepingText(TfEditCookie ec) {
    if (!_composition) return;
    ITfRange* range = nullptr;
    if (SUCCEEDED(_composition->GetRange(&range)) && range) {
        ITfContext* ctx = nullptr;
        if (SUCCEEDED(range->GetContext(&ctx)) && ctx) {
            SetMarkedAttribute(ec, ctx, range, false);
            ctx->Release();
        }
        range->Release();
    }
    _composition->EndComposition(ec);
    if (_composition) { // EndComposition does not call OnCompositionTerminated for our own end
        _composition->Release();
        _composition = nullptr;
    }
}

void MBoardTextService::RequestEndComposition() {
    if (!_composition) return;
    // Hand the composition to an async session right away so the next key (maybe in another
    // field) never sees a stale composition from the previous document.
    ITfComposition* composition = _composition;
    _composition = nullptr;

    ITfRange* range = nullptr;
    ITfContext* ctx = nullptr;
    if (SUCCEEDED(composition->GetRange(&range)) && range) {
        range->GetContext(&ctx);
        range->Release();
    }
    if (!ctx || _clientId == TF_CLIENTID_NULL) {
        if (ctx) ctx->Release();
        composition->Release();
        return;
    }
    auto* session = new EndCompositionEditSession(this, ctx, composition); // takes the reference
    HRESULT hrSession = S_OK;
    ctx->RequestEditSession(_clientId, session, TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hrSession);
    session->Release();
    ctx->Release();
}

void MBoardTextService::ClearMarkedAttribute(TfEditCookie ec, ITfContext* pic, ITfRange* range) {
    SetMarkedAttribute(ec, pic, range, false);
}

void MBoardTextService::ApplyEdit(TfEditCookie ec, ITfContext* pic, const IpcKeyResponse& resp) {
    if (!resp.replaceBefore.empty() || !resp.expectSelection.empty()) {
        // Replacing existing text (typo fix, text replacement, arithmetic, Rewrite, Auto Grammar, undo):
        // finish any composition first, then change the document only if it still holds the expected text.
        if (_composition) EndCompositionKeepingText(ec);
        ApplyVerifiedReplace(ec, pic, resp);
        return;
    }
    ApplyCommitAndMarked(ec, pic, resp.commitText, resp.markedText, resp.handled);
}

namespace {

// Reads up to maxChars of a range's text.
bool ReadRangeText(TfEditCookie ec, ITfRange* range, ULONG maxChars, std::wstring& out) {
    out.assign(maxChars, L'\0');
    ULONG got = 0;
    if (FAILED(range->GetText(ec, 0, out.data(), maxChars, &got))) {
        out.clear();
        return false;
    }
    out.resize(got);
    return true;
}

void SelectEnd(TfEditCookie ec, ITfContext* pic, ITfRange* range) {
    range->Collapse(ec, TF_ANCHOR_END);
    TF_SELECTION sel = {};
    sel.range = range;
    sel.style.ase = TF_AE_NONE;
    pic->SetSelection(ec, 1, &sel);
}

} // namespace

bool MBoardTextService::ApplyVerifiedReplace(TfEditCookie ec, ITfContext* pic, const IpcKeyResponse& resp) {
    TF_SELECTION sel = {};
    ULONG fetched = 0;
    if (FAILED(pic->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) || fetched != 1 || !sel.range) return false;
    bool done = false;
    if (!resp.expectSelection.empty()) {
        std::wstring current;
        if (ReadRangeText(ec, sel.range, (ULONG)resp.expectSelection.size() + 1, current) && current == resp.expectSelection) {
            done = SUCCEEDED(sel.range->SetText(ec, 0, resp.commitText.c_str(), (LONG)resp.commitText.size()));
            if (done) SelectEnd(ec, pic, sel.range);
        }
    } else {
        BOOL empty = FALSE;
        ITfRange* span = nullptr;
        if (SUCCEEDED(sel.range->IsEmpty(ec, &empty)) && empty && SUCCEEDED(sel.range->Clone(&span)) && span) {
            LONG want = (LONG)resp.replaceBefore.size();
            LONG shifted = 0;
            std::wstring current;
            if (SUCCEEDED(span->ShiftStart(ec, -want, &shifted, nullptr)) && shifted == -want &&
                ReadRangeText(ec, span, (ULONG)want, current) && current == resp.replaceBefore) {
                done = SUCCEEDED(span->SetText(ec, 0, resp.commitText.c_str(), (LONG)resp.commitText.size()));
                if (done) SelectEnd(ec, pic, span);
            }
            span->Release();
        }
    }
    sel.range->Release();
    return done; // when the text changed meanwhile nothing is inserted (never a blind insert)
}

bool MBoardTextService::IsSecureField(TfEditCookie ec, ITfContext* pic) const {
    if (IsPasswordHwnd(GetFocus())) return true;
    if (InputScopeIsPassword(pic, ec)) return true;
    return false;
}

void MBoardTextService::FillTextContext(TfEditCookie ec, ITfContext* pic, IpcKeyRequest& req, bool wide) {
    ITfRange* anchor = nullptr;
    ITfRange* selection = nullptr;
    if (_composition) {
        _composition->GetRange(&anchor);
    } else {
        TF_SELECTION sel = {};
        ULONG fetched = 0;
        if (SUCCEEDED(pic->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) && fetched == 1 && sel.range) {
            selection = sel.range; // owned
            selection->Clone(&anchor);
        }
    }
    if (anchor) {
        const LONG maxChars = wide ? 1000 : 64;
        anchor->Collapse(ec, TF_ANCHOR_START);
        LONG shifted = 0;
        if (SUCCEEDED(anchor->ShiftStart(ec, -maxChars, &shifted, nullptr))) {
            std::wstring text;
            if (ReadRangeText(ec, anchor, (ULONG)maxChars, text)) {
                req.hasBefore = true;
                req.before = std::move(text);
                req.beforeIsStart = shifted > -maxChars;
            }
        }
        anchor->Release();
    }
    if (selection) {
        BOOL empty = TRUE;
        if (wide && SUCCEEDED(selection->IsEmpty(ec, &empty)) && !empty) {
            std::wstring text;
            if (ReadRangeText(ec, selection, 1001, text)) req.selection = std::move(text);
        }
        selection->Release();
    }
}

void MBoardTextService::ApplyCommitAndMarked(TfEditCookie ec, ITfContext* pic, const std::wstring& commitText,
                                             const std::wstring& markedText, bool handled) {
    // 1. Commit text: replaces the current composition (or is inserted at the caret).
    if (!commitText.empty()) {
        if (_composition) {
            ITfRange* range = nullptr;
            if (SUCCEEDED(_composition->GetRange(&range)) && range) {
                range->SetText(ec, 0, commitText.c_str(), (LONG)commitText.size());
                SetMarkedAttribute(ec, pic, range, false);
                range->Collapse(ec, TF_ANCHOR_END);
                TF_SELECTION sel = {};
                sel.range = range;
                sel.style.ase = TF_AE_NONE;
                pic->SetSelection(ec, 1, &sel);
                range->Release();
            }
            _composition->EndComposition(ec);
            if (_composition) {
                _composition->Release();
                _composition = nullptr;
            }
        } else {
            ITfInsertAtSelection* insert = nullptr;
            if (SUCCEEDED(pic->QueryInterface(IID_ITfInsertAtSelection, (void**)&insert)) && insert) {
                ITfRange* range = nullptr;
                if (SUCCEEDED(insert->InsertTextAtSelection(ec, 0, commitText.c_str(), (LONG)commitText.size(), &range)) && range) {
                    range->Collapse(ec, TF_ANCHOR_END);
                    TF_SELECTION sel = {};
                    sel.range = range;
                    sel.style.ase = TF_AE_NONE;
                    pic->SetSelection(ec, 1, &sel);
                    range->Release();
                }
                insert->Release();
            }
        }
    }

    // 2. Marked (composing) text: start a composition if needed and show it underlined.
    if (!markedText.empty()) {
        if (!_composition) {
            ITfContextComposition* ctxComp = nullptr;
            ITfInsertAtSelection* insert = nullptr;
            if (SUCCEEDED(pic->QueryInterface(IID_ITfContextComposition, (void**)&ctxComp)) &&
                SUCCEEDED(pic->QueryInterface(IID_ITfInsertAtSelection, (void**)&insert))) {
                ITfRange* range = nullptr;
                if (SUCCEEDED(insert->InsertTextAtSelection(ec, TF_IAS_QUERYONLY, nullptr, 0, &range)) && range) {
                    ctxComp->StartComposition(ec, range, static_cast<ITfCompositionSink*>(this), &_composition);
                    range->Release();
                }
            }
            if (insert) insert->Release();
            if (ctxComp) ctxComp->Release();
        }
        if (_composition) {
            ITfRange* range = nullptr;
            if (SUCCEEDED(_composition->GetRange(&range)) && range) {
                range->SetText(ec, 0, markedText.c_str(), (LONG)markedText.size());
                SetMarkedAttribute(ec, pic, range, true);
                ITfRange* caret = nullptr;
                if (SUCCEEDED(range->Clone(&caret)) && caret) {
                    caret->Collapse(ec, TF_ANCHOR_END);
                    TF_SELECTION sel = {};
                    sel.range = caret;
                    sel.style.ase = TF_AE_NONE;
                    pic->SetSelection(ec, 1, &sel);
                    caret->Release();
                }
                range->Release();
            }
        }
    } else if (_composition) {
        if (handled) {
            // Engine emptied the composition (e.g. Backspace over the last character): remove it.
            ITfRange* range = nullptr;
            if (SUCCEEDED(_composition->GetRange(&range)) && range) {
                range->SetText(ec, 0, L"", 0);
                range->Release();
            }
            _composition->EndComposition(ec);
            if (_composition) {
                _composition->Release();
                _composition = nullptr;
            }
        } else {
            // Out of sync (e.g. the server restarted): never delete the user's text, just finish it.
            EndCompositionKeepingText(ec);
        }
    }
}

// ---------------- ITfDisplayAttributeProvider

STDMETHODIMP MBoardTextService::EnumDisplayAttributeInfo(IEnumTfDisplayAttributeInfo** ppEnum) {
    if (!ppEnum) return E_INVALIDARG;
    *ppEnum = new MBoardEnumDisplayAttributeInfo();
    return S_OK;
}

STDMETHODIMP MBoardTextService::GetDisplayAttributeInfo(REFGUID guid, ITfDisplayAttributeInfo** ppInfo) {
    if (!ppInfo) return E_INVALIDARG;
    *ppInfo = nullptr;
    if (!IsEqualGUID(guid, GUID_MBoardDisplayAttributeInput)) return E_INVALIDARG;
    *ppInfo = new MBoardDisplayAttributeInfo();
    return S_OK;
}

// ---------------- ITfThreadMgrEventSink

STDMETHODIMP MBoardTextService::OnInitDocumentMgr(ITfDocumentMgr*) { return S_OK; }
STDMETHODIMP MBoardTextService::OnUninitDocumentMgr(ITfDocumentMgr*) { return S_OK; }
STDMETHODIMP MBoardTextService::OnPushContext(ITfContext*) { return S_OK; }
STDMETHODIMP MBoardTextService::OnPopContext(ITfContext*) { return S_OK; }

STDMETHODIMP MBoardTextService::OnSetFocus(ITfDocumentMgr*, ITfDocumentMgr*) {
    // Focus moved to another text field / window: finish any composition where it is and reset the
    // engine, so a half-typed syllable never jumps into the newly focused field.
    if (_composition) RequestEndComposition();
    if (!IpcClient::ServerLikelyDown()) {
        IpcKeyRequest req;
        req.action = "focus";
        IpcClient::Send(req);
    }
    return S_OK;
}
