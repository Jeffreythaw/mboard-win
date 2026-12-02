#include "TextService.h"
#include "IpcClient.h"

namespace {

class MBoardEditSession : public ITfEditSession {
public:
    MBoardEditSession(MBoardTextService* svc, ITfContext* ctx, std::wstring commit, std::wstring marked)
        : _svc(svc), _ctx(ctx), _commit(std::move(commit)), _marked(std::move(marked))
    {
        _svc->AddRef();
        _ctx->AddRef();
    }
    ~MBoardEditSession() {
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

    STDMETHODIMP DoEditSession(TfEditCookie ec) override {
        _svc->ApplyEdit(ec, _ctx, _commit, _marked);
        return S_OK;
    }

private:
    LONG _ref = 1;
    MBoardTextService* _svc;
    ITfContext* _ctx;
    std::wstring _commit;
    std::wstring _marked;
};

} // namespace

MBoardTextService::MBoardTextService() = default;
MBoardTextService::~MBoardTextService() { Deactivate(); }

STDMETHODIMP MBoardTextService::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfTextInputProcessor) || IsEqualIID(riid, IID_ITfTextInputProcessorEx)) {
        *ppvObj = static_cast<ITfTextInputProcessorEx*>(this);
    } else if (IsEqualIID(riid, IID_ITfKeyEventSink)) {
        *ppvObj = static_cast<ITfKeyEventSink*>(this);
    } else if (IsEqualIID(riid, IID_ITfCompositionSink)) {
        *ppvObj = static_cast<ITfCompositionSink*>(this);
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
    _threadMgr = ptim;
    if (_threadMgr) _threadMgr->AddRef();
    _clientId = tid;

    ITfKeystrokeMgr* keyMgr = nullptr;
    if (_threadMgr && SUCCEEDED(_threadMgr->QueryInterface(IID_ITfKeystrokeMgr, (void**)&keyMgr))) {
        keyMgr->AdviseKeyEventSink(_clientId, static_cast<ITfKeyEventSink*>(this), TRUE);
        keyMgr->Release();
    }
    return S_OK;
}

STDMETHODIMP MBoardTextService::Deactivate() {
    if (_composition) {
        _composition->Release();
        _composition = nullptr;
    }
    if (_threadMgr) {
        ITfKeystrokeMgr* keyMgr = nullptr;
        if (SUCCEEDED(_threadMgr->QueryInterface(IID_ITfKeystrokeMgr, (void**)&keyMgr))) {
            keyMgr->UnadviseKeyEventSink(_clientId);
            keyMgr->Release();
        }
        _threadMgr->Release();
        _threadMgr = nullptr;
    }
    _clientId = TF_CLIENTID_NULL;
    return S_OK;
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
    bool ctrl = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
    bool alt = (GetKeyState(VK_MENU) & 0x8000) != 0;
    if (ctrl || alt) {
        *pfEaten = FALSE;
        return S_OK;
    }
    // Let OnKeyDown decide via IPC for printable keys, Space, Backspace, Tab, Enter, Escape, Arrows
    *pfEaten = TRUE;
    return S_OK;
}

STDMETHODIMP MBoardTextService::OnKeyDown(ITfContext* pic, WPARAM wParam, LPARAM, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    IpcKeyRequest req;
    req.action = "keydown";
    req.vkCode = (int)wParam;
    req.shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
    req.ctrl = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
    req.alt = (GetKeyState(VK_MENU) & 0x8000) != 0;

    POINT pt = {};
    GetCursorPos(&pt);
    req.caretX = pt.x;
    req.caretY = pt.y;

    IpcKeyResponse resp = IpcClient::Send(req);
    *pfEaten = resp.handled ? TRUE : FALSE;

    if (pic && (!resp.commitText.empty() || !resp.markedText.empty() || _composition != nullptr)) {
        auto* session = new MBoardEditSession(this, pic, resp.commitText, resp.markedText);
        HRESULT hrSession = S_OK;
        pic->RequestEditSession(_clientId, session, TF_ES_SYNC | TF_ES_READWRITE, &hrSession);
        session->Release();
    }
    return S_OK;
}

STDMETHODIMP MBoardTextService::OnCompositionTerminated(TfEditCookie, ITfComposition* pComposition) {
    if (_composition && _composition == pComposition) {
        _composition->Release();
        _composition = nullptr;
    }
    IpcKeyRequest req;
    req.action = "commit";
    IpcClient::Send(req);
    return S_OK;
}

void MBoardTextService::ApplyEdit(TfEditCookie ec, ITfContext* pic, const std::wstring& commitText, const std::wstring& markedText) {
    if (!commitText.empty()) {
        if (_composition) {
            ITfRange* range = nullptr;
            if (SUCCEEDED(_composition->GetRange(&range)) && range) {
                range->SetText(ec, 0, commitText.c_str(), (LONG)commitText.size());
                range->Collapse(ec, TF_ANCHOR_END);
                TF_SELECTION sel = {};
                sel.range = range;
                sel.style.ase = TF_AE_NONE;
                pic->SetSelection(ec, 1, &sel);
                range->Release();
            }
            _composition->EndComposition(ec);
            _composition->Release();
            _composition = nullptr;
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
                range->Collapse(ec, TF_ANCHOR_END);
                TF_SELECTION sel = {};
                sel.range = range;
                sel.style.ase = TF_AE_NONE;
                pic->SetSelection(ec, 1, &sel);
                range->Release();
            }
        }
    } else if (_composition) {
        ITfRange* range = nullptr;
        if (SUCCEEDED(_composition->GetRange(&range)) && range) {
            range->SetText(ec, 0, L"", 0);
            range->Release();
        }
        _composition->EndComposition(ec);
        _composition->Release();
        _composition = nullptr;
    }
}
