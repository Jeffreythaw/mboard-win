#include "DisplayAttribute.h"
#include "Guids.h"

// ---------------- MBoardDisplayAttributeInfo

STDMETHODIMP MBoardDisplayAttributeInfo::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfDisplayAttributeInfo)) {
        *ppvObj = static_cast<ITfDisplayAttributeInfo*>(this);
        AddRef();
        return S_OK;
    }
    *ppvObj = nullptr;
    return E_NOINTERFACE;
}
STDMETHODIMP_(ULONG) MBoardDisplayAttributeInfo::AddRef() { return InterlockedIncrement(&_ref); }
STDMETHODIMP_(ULONG) MBoardDisplayAttributeInfo::Release() {
    ULONG r = InterlockedDecrement(&_ref);
    if (r == 0) delete this;
    return r;
}

TF_DISPLAYATTRIBUTE MBoardDisplayAttributeInfo::Default() {
    TF_DISPLAYATTRIBUTE da = {};
    da.crText.type = TF_CT_NONE;
    da.crBk.type = TF_CT_NONE;
    da.lsStyle = TF_LS_SOLID;   // solid underline under the composing syllable / word
    da.fBoldLine = FALSE;
    da.crLine.type = TF_CT_NONE; // use the text colour
    da.bAttr = TF_ATTR_INPUT;
    return da;
}

STDMETHODIMP MBoardDisplayAttributeInfo::GetGUID(GUID* pguid) {
    if (!pguid) return E_INVALIDARG;
    *pguid = GUID_MBoardDisplayAttributeInput;
    return S_OK;
}

STDMETHODIMP MBoardDisplayAttributeInfo::GetDescription(BSTR* pbstrDesc) {
    if (!pbstrDesc) return E_INVALIDARG;
    *pbstrDesc = SysAllocString(L"MBoard composing text");
    return *pbstrDesc ? S_OK : E_OUTOFMEMORY;
}

STDMETHODIMP MBoardDisplayAttributeInfo::GetAttributeInfo(TF_DISPLAYATTRIBUTE* pda) {
    if (!pda) return E_INVALIDARG;
    *pda = Default();
    return S_OK;
}

STDMETHODIMP MBoardDisplayAttributeInfo::SetAttributeInfo(const TF_DISPLAYATTRIBUTE*) { return E_NOTIMPL; }
STDMETHODIMP MBoardDisplayAttributeInfo::Reset() { return S_OK; }

// ---------------- MBoardEnumDisplayAttributeInfo

STDMETHODIMP MBoardEnumDisplayAttributeInfo::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IEnumTfDisplayAttributeInfo)) {
        *ppvObj = static_cast<IEnumTfDisplayAttributeInfo*>(this);
        AddRef();
        return S_OK;
    }
    *ppvObj = nullptr;
    return E_NOINTERFACE;
}
STDMETHODIMP_(ULONG) MBoardEnumDisplayAttributeInfo::AddRef() { return InterlockedIncrement(&_ref); }
STDMETHODIMP_(ULONG) MBoardEnumDisplayAttributeInfo::Release() {
    ULONG r = InterlockedDecrement(&_ref);
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP MBoardEnumDisplayAttributeInfo::Clone(IEnumTfDisplayAttributeInfo** ppEnum) {
    if (!ppEnum) return E_INVALIDARG;
    auto* clone = new MBoardEnumDisplayAttributeInfo();
    clone->_index = _index;
    *ppEnum = clone;
    return S_OK;
}

STDMETHODIMP MBoardEnumDisplayAttributeInfo::Next(ULONG ulCount, ITfDisplayAttributeInfo** rgInfo, ULONG* pcFetched) {
    if (!rgInfo) return E_INVALIDARG;
    ULONG fetched = 0;
    while (fetched < ulCount && _index < 1) {
        rgInfo[fetched++] = new MBoardDisplayAttributeInfo();
        ++_index;
    }
    if (pcFetched) *pcFetched = fetched;
    return fetched == ulCount ? S_OK : S_FALSE;
}

STDMETHODIMP MBoardEnumDisplayAttributeInfo::Reset() {
    _index = 0;
    return S_OK;
}

STDMETHODIMP MBoardEnumDisplayAttributeInfo::Skip(ULONG ulCount) {
    _index = (_index + ulCount > 1) ? 1 : _index + ulCount;
    return S_OK;
}
