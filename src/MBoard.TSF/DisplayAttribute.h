#pragma once
#include <windows.h>
#include <msctf.h>

// Underline style TSF applies to MBoard's composing (marked) text — the Windows equivalent of
// the macOS marked-text underline. Exposed through ITfDisplayAttributeProvider on the text service.
class MBoardDisplayAttributeInfo : public ITfDisplayAttributeInfo {
public:
    virtual ~MBoardDisplayAttributeInfo() = default;
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    STDMETHODIMP GetGUID(GUID* pguid) override;
    STDMETHODIMP GetDescription(BSTR* pbstrDesc) override;
    STDMETHODIMP GetAttributeInfo(TF_DISPLAYATTRIBUTE* pda) override;
    STDMETHODIMP SetAttributeInfo(const TF_DISPLAYATTRIBUTE* pda) override;
    STDMETHODIMP Reset() override;

    static TF_DISPLAYATTRIBUTE Default();

private:
    LONG _ref = 1;
};

class MBoardEnumDisplayAttributeInfo : public IEnumTfDisplayAttributeInfo {
public:
    virtual ~MBoardEnumDisplayAttributeInfo() = default;
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    STDMETHODIMP Clone(IEnumTfDisplayAttributeInfo** ppEnum) override;
    STDMETHODIMP Next(ULONG ulCount, ITfDisplayAttributeInfo** rgInfo, ULONG* pcFetched) override;
    STDMETHODIMP Reset() override;
    STDMETHODIMP Skip(ULONG ulCount) override;

private:
    LONG _ref = 1;
    ULONG _index = 0;
};
