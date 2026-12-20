#include <windows.h>
#include <shlobj.h>
#include <propkey.h>
#include <propvarutil.h>
#include <filesystem>

extern "C" __declspec(dllexport) HRESULT __cdecl LanEnsureNotificationShortcut(
    PCWSTR shortcutPath, PCWSTR appUserModelId, PCWSTR executablePath, PCWSTR activatorText)
{
    CLSID activator{};
    HRESULT result = CLSIDFromString(activatorText, &activator);
    if (FAILED(result)) return result;
    auto attributes = GetFileAttributesW(shortcutPath);
    bool exists = attributes != INVALID_FILE_ATTRIBUTES;
    if (exists && (attributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY))) return E_ACCESSDENIED;
    IShellLinkW* link = nullptr;
    IPropertyStore* properties = nullptr;
    IPersistFile* file = nullptr;
    result = CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link));
    if (SUCCEEDED(result)) result = link->QueryInterface(IID_PPV_ARGS(&properties));
    if (SUCCEEDED(result)) result = link->QueryInterface(IID_PPV_ARGS(&file));
    if (SUCCEEDED(result) && exists) {
        result = file->Load(shortcutPath, STGM_READWRITE);
        PROPVARIANT identity{};
        wchar_t target[32768]{};
        if (SUCCEEDED(result)) result = properties->GetValue(PKEY_AppUserModel_ID, &identity);
        if (SUCCEEDED(result)) result = link->GetPath(target, 32768, nullptr, SLGP_RAWPATH);
        const bool owned = identity.vt == VT_LPWSTR && identity.pwszVal && wcscmp(identity.pwszVal, appUserModelId) == 0;
        const bool sameTarget = _wcsicmp(target, executablePath) == 0;
        if (SUCCEEDED(result) && !owned && !sameTarget) result = HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
        PropVariantClear(&identity);
    }
    if (SUCCEEDED(result)) result = link->SetPath(executablePath);
    if (SUCCEEDED(result)) result = link->SetWorkingDirectory(std::filesystem::path(executablePath).parent_path().c_str());
    if (SUCCEEDED(result)) result = link->SetIconLocation(executablePath, 0);
    if (SUCCEEDED(result)) {
        PROPVARIANT identity{};
        result = InitPropVariantFromString(appUserModelId, &identity);
        if (SUCCEEDED(result)) result = properties->SetValue(PKEY_AppUserModel_ID, identity);
        PropVariantClear(&identity);
    }
    if (SUCCEEDED(result)) {
        PROPVARIANT value{};
        result = InitPropVariantFromCLSID(activator, &value);
        if (SUCCEEDED(result)) result = properties->SetValue(PKEY_AppUserModel_ToastActivatorCLSID, value);
        PropVariantClear(&value);
    }
    if (SUCCEEDED(result)) result = properties->Commit();
    if (SUCCEEDED(result)) result = file->Save(shortcutPath, TRUE);
    if (file) file->Release();
    if (properties) properties->Release();
    if (link) link->Release();
    if (SUCCEEDED(result)) SHChangeNotify(exists ? SHCNE_UPDATEITEM : SHCNE_CREATE, SHCNF_PATHW | SHCNF_FLUSH, shortcutPath, nullptr);
    return result;
}

extern "C" __declspec(dllexport) HRESULT __cdecl LanRemoveLegacyNotificationShortcut(
    PCWSTR shortcutPath, PCWSTR appUserModelId)
{
    auto attributes = GetFileAttributesW(shortcutPath);
    if (attributes == INVALID_FILE_ATTRIBUTES) {
        auto error = GetLastError();
        return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? S_FALSE : HRESULT_FROM_WIN32(error);
    }
    if (attributes & FILE_ATTRIBUTE_REPARSE_POINT) return S_FALSE;
    IShellLinkW* link = nullptr;
    IPropertyStore* properties = nullptr;
    IPersistFile* file = nullptr;
    PROPVARIANT value{};

    HRESULT result = CoCreateInstance(
        CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link));
    if (SUCCEEDED(result)) result = link->QueryInterface(IID_PPV_ARGS(&properties));
    if (SUCCEEDED(result)) result = link->QueryInterface(IID_PPV_ARGS(&file));

    if (SUCCEEDED(result)) result = file->Load(shortcutPath, STGM_READ);
    if (SUCCEEDED(result)) result = properties->GetValue(PKEY_AppUserModel_ID, &value);
    const bool owned = SUCCEEDED(result) && value.vt == VT_LPWSTR &&
        value.pwszVal && wcscmp(value.pwszVal, appUserModelId) == 0;
    PropVariantClear(&value);

    if (file) file->Release();
    if (properties) properties->Release();
    if (link) link->Release();

    if (SUCCEEDED(result) && !owned) return S_FALSE;
    if (SUCCEEDED(result)) {
        if (!DeleteFileW(shortcutPath)) return HRESULT_FROM_WIN32(GetLastError());
        SHChangeNotify(SHCNE_DELETE, SHCNF_PATHW | SHCNF_FLUSH, shortcutPath, nullptr);
    }
    return result;
}
