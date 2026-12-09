#include "Guids.h"
#include "TextService.h"
#include <windows.h>
#include <msctf.h>
#include <olectl.h>
#include <string>

HINSTANCE g_hInst = nullptr;
LONG g_dllRefCount = 0;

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
    // Static object: reference counting is a no-op (LockServer keeps the DLL loaded).
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }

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

// Keyboard TIP + underline provider + works in Store/UWP apps + shown in the taskbar input switcher.
static const GUID* const kCategories[] = {
    &MBOARD_TFCAT_TIP_KEYBOARD,
    &MBOARD_TFCAT_DISPLAYATTRIBUTEPROVIDER,
    &MBOARD_TFCAT_TIPCAP_IMMERSIVESUPPORT,
    &MBOARD_TFCAT_TIPCAP_SYSTRAYSUPPORT,
};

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

    HRESULT hrProfile = E_FAIL;
    ITfInputProcessorProfileMgr* profileMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_InputProcessorProfiles, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfInputProcessorProfileMgr, (void**)&profileMgr)) && profileMgr) {
        // Icon: resource IDI_MBOARD in this DLL (negative index = resource id), shown in the input switcher.
        hrProfile = profileMgr->RegisterProfile(
            CLSID_MBoardTextService,
            MBOARD_LANGID,
            GUID_MBoardProfile,
            MBOARD_DESC, (ULONG)wcslen(MBOARD_DESC),
            modulePath, (ULONG)wcslen(modulePath),
            (UINT)-IDI_MBOARD, nullptr, 0, TRUE, 0
        );
        profileMgr->Release();
    }
    if (FAILED(hrProfile)) return hrProfile;

    ITfCategoryMgr* catMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfCategoryMgr, (void**)&catMgr)) && catMgr) {
        for (const GUID* cat : kCategories)
            catMgr->RegisterCategory(CLSID_MBoardTextService, *cat, CLSID_MBoardTextService);
        catMgr->Release();
    }
    return S_OK;
}

STDAPI DllUnregisterServer() {
    ITfCategoryMgr* catMgr = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfCategoryMgr, (void**)&catMgr)) && catMgr) {
        for (const GUID* cat : kCategories)
            catMgr->UnregisterCategory(CLSID_MBoardTextService, *cat, CLSID_MBoardTextService);
        catMgr->Release();
    }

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
