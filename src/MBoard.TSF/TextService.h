#pragma once
#include <windows.h>
#include <msctf.h>
#include <string>
#include "IpcClient.h"

extern HINSTANCE g_hInst;
extern LONG g_dllRefCount;

class MBoardTextService
    : public ITfTextInputProcessorEx
    , public ITfKeyEventSink
    , public ITfCompositionSink
    , public ITfDisplayAttributeProvider
    , public ITfThreadMgrEventSink
{
public:
    MBoardTextService();
    virtual ~MBoardTextService();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // ITfTextInputProcessor / ITfTextInputProcessorEx
    STDMETHODIMP Activate(ITfThreadMgr* ptim, TfClientId tid) override;
    STDMETHODIMP ActivateEx(ITfThreadMgr* ptim, TfClientId tid, DWORD dwFlags) override;
    STDMETHODIMP Deactivate() override;

    // ITfKeyEventSink
    STDMETHODIMP OnSetFocus(BOOL fForeground) override;
    STDMETHODIMP OnTestKeyDown(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnTestKeyUp(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnKeyDown(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnKeyUp(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnPreservedKey(ITfContext* pic, REFGUID rguid, BOOL* pfEaten) override;

    // ITfCompositionSink
    STDMETHODIMP OnCompositionTerminated(TfEditCookie ecWrite, ITfComposition* pComposition) override;

    // ITfDisplayAttributeProvider
    STDMETHODIMP EnumDisplayAttributeInfo(IEnumTfDisplayAttributeInfo** ppEnum) override;
    STDMETHODIMP GetDisplayAttributeInfo(REFGUID guid, ITfDisplayAttributeInfo** ppInfo) override;

    // ITfThreadMgrEventSink
    STDMETHODIMP OnInitDocumentMgr(ITfDocumentMgr* pdim) override;
    STDMETHODIMP OnUninitDocumentMgr(ITfDocumentMgr* pdim) override;
    STDMETHODIMP OnSetFocus(ITfDocumentMgr* pdimFocus, ITfDocumentMgr* pdimPrevFocus) override;
    STDMETHODIMP OnPushContext(ITfContext* pic) override;
    STDMETHODIMP OnPopContext(ITfContext* pic) override;

    // Called from edit sessions
    void ApplyEdit(TfEditCookie ec, ITfContext* pic, const IpcKeyResponse& resp);
    void FillCaretRect(TfEditCookie ec, ITfContext* pic, IpcKeyRequest& req);
    void FillTextContext(TfEditCookie ec, ITfContext* pic, IpcKeyRequest& req, bool wide);
    // Password HWND / TSF input-scope heuristics (Mac Secure Input equivalent).
    bool IsSecureField(TfEditCookie ec, ITfContext* pic) const;
    void EndCompositionKeepingText(TfEditCookie ec);
    bool HasComposition() const { return _composition != nullptr; }
    void ClearMarkedAttribute(TfEditCookie ec, ITfContext* pic, ITfRange* range);

private:
    bool WantsKey(WPARAM vk) const;
    IpcKeyRequest BuildRequest(WPARAM vk) const;
    void SetMarkedAttribute(TfEditCookie ec, ITfContext* pic, ITfRange* range, bool on);
    void RequestEndComposition();
    void ApplyCommitAndMarked(TfEditCookie ec, ITfContext* pic, const std::wstring& commitText,
                              const std::wstring& markedText, bool handled);
    bool ApplyVerifiedReplace(TfEditCookie ec, ITfContext* pic, const IpcKeyResponse& resp);

    LONG _refCount = 1;
    ITfThreadMgr* _threadMgr = nullptr;
    TfClientId _clientId = TF_CLIENTID_NULL;
    ITfComposition* _composition = nullptr;
    TfGuidAtom _markedAttrAtom = TF_INVALID_GUIDATOM;
    DWORD _threadMgrSinkCookie = TF_INVALID_COOKIE;
    bool _keySinkAdvised = false;
};

// Fills req.caretX/Y/Height from the focused window's system caret (fallback when TSF has no text extent).
void FillCaretFromGuiThread(IpcKeyRequest& req);
