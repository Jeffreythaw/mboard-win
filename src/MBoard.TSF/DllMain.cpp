#include "Guids.h"
#include "TextService.h"
#include <windows.h>
#include <msctf.h>
#include <olectl.h>
#include <string>

static HINSTANCE g_hInst = nullptr;
static LONG g_dllRefCount = 0;

class MBoardClassFactory : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override {
        if (!ppvObj) return E_INVALIDARG;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
            *ppvObj = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppvObj = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&g_dllRefCount); }
    STDMETHODIMP_(ULONG) Release() override { return InterlockedDecrement(&g_dllRefCount); }

    STDMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppvObj) override {
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* svc = new MBoardTextService();
        HRESULT hr = svc->QueryInterface(riid, ppvObj);
        svc->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL fLock) override {
        if (fLock) InterlockedIncrement(&g_dllRefCount);
        else InterlockedDecrement(&g_dllRefCount);
        return S_OK;
    }
};

static MBoardClassFactory g_factory;

BOOL APIENTRY DllMain(HINSTANCE hInstance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_hInst = hInstance;
        DisableThreadLibraryCalls(hInstance);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow() {
    return g_dllRefCount == 0 ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, void** ppv) {
    if (!IsEqualCLSID(rclsid, CLSID_MBoardTextService)) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(riid, ppv);
}

static std::wstring GuidToString(REFGUID guid) {
    wchar_t buf[64] = {};
    StringFromGUID2(guid, buf, 64);
    return buf;
}

STDAPI DllRegisterServer() {
    wchar_t modulePath[MAX_PATH] = {};
    GetModuleFileNameW(g_hInst, modulePath, MAX_PATH);

    std::wstring clsidKey = L"CLSID\\" + GuidToString(CLSID_MBoardTextService);
    HKEY hKey = nullptr;
    if (RegCreateKeyExW(HKEY_CLASSES_ROOT, clsidKey.c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &hKey, nullptr) == ERROR_SUCCESS) {
        RegSetValueExW(hKey, nullptr, 0, REG_SZ, (const BYTE*)MBOARD_DESC, (DWORD)((wcslen(MBOARD_DESC) + 1) * sizeof(wchar_t)));
        HKEY hInproc = nullptr;
        if (RegCreateKeyExW(hKey, L"InprocServer32", 0, nullptr, 0, KEY_WRITE, nullptr, &hInproc, nullptr) == ERROR_SUCCESS) {
            RegSetValueExW(hInproc, nullptr, 0, REG_SZ, (const BYTE*)modulePath, (DWORD)((wcslen(modulePath) + 1) * sizeof(wchar_t)));
            const wchar_t* model = L"Apartment";
            RegSetValueExW(hInproc, L"ThreadingModel", 0, REG_SZ, (const BYTE*)model, (DWORD)((wcslen(model) + 1) * sizeof(wchar_t)));
            RegCloseKey(hInproc);
        }
        RegCloseKey(hKey);
    }

    ITfInputProcessorProfileMgr* profileMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_InputProcessorProfiles, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfInputProcessorProfileMgr, (void**)&profileMgr)) && profileMgr) {
        profileMgr->RegisterProfile(
            CLSID_MBoardTextService,
            MBOARD_LANGID,
            GUID_MBoardProfile,
            MBOARD_DESC, (ULONG)wcslen(MBOARD_DESC),
            modulePath, (ULONG)wcslen(modulePath),
            0, nullptr, 0, TRUE, 0
        );
        profileMgr->Release();
    }

    ITfCategoryMgr* catMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfCategoryMgr, (void**)&catMgr)) && catMgr) {
        catMgr->RegisterCategory(CLSID_MBoardTextService, GUID_TFCAT_TIP_KEYBOARD, CLSID_MBoardTextService);
        catMgr->Release();
    }
    return S_OK;
}

STDAPI DllUnregisterServer() {
    ITfInputProcessorProfileMgr* profileMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_InputProcessorProfiles, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfInputProcessorProfileMgr, (void**)&profileMgr)) && profileMgr) {
        profileMgr->UnregisterProfile(CLSID_MBoardTextService, MBOARD_LANGID, GUID_MBoardProfile, 0);
        profileMgr->Release();
    }

    std::wstring clsidKey = L"CLSID\\" + GuidToString(CLSID_MBoardTextService);
    RegDeleteTreeW(HKEY_CLASSES_ROOT, clsidKey.c_str());
    return S_OK;
}
