#include <windows.h>
#include <shlobj.h>
#include <propkey.h>
#include <propvarutil.h>
#include <filesystem>
#include <iostream>
#include <stdexcept>

namespace fs = std::filesystem;
using RemoveShortcut = HRESULT (__cdecl*)(PCWSTR, PCWSTR);
using EnsureShortcut = HRESULT (__cdecl*)(PCWSTR, PCWSTR, PCWSTR, PCWSTR);

static void Check(HRESULT result) {
    if (FAILED(result)) throw std::runtime_error("Shortcut API failed");
}

static void CreateShortcut(const fs::path& path, PCWSTR identity) {
    IShellLinkW* link = nullptr;
    IPropertyStore* properties = nullptr;
    IPersistFile* file = nullptr;
    PROPVARIANT value{};
    Check(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link)));
    Check(link->QueryInterface(IID_PPV_ARGS(&properties)));
    Check(link->QueryInterface(IID_PPV_ARGS(&file)));
    Check(link->SetPath(L"C:\\Fictional\\LanBuddy.exe"));
    if (identity) {
        Check(InitPropVariantFromString(identity, &value));
        Check(properties->SetValue(PKEY_AppUserModel_ID, value));
        PropVariantClear(&value);
    }
    Check(properties->Commit());
    Check(file->Save(path.c_str(), TRUE));
    file->Release(); properties->Release(); link->Release();
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 3) return 2;
    auto directory = fs::path(argv[2]) / (L"shortcut-" + std::to_wstring(GetCurrentProcessId()));
    HMODULE module = nullptr;
    try {
        Check(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED));
        module = LoadLibraryW(argv[1]);
        if (!module) throw std::runtime_error("Cannot load native notification module");
        auto remove = reinterpret_cast<RemoveShortcut>(GetProcAddress(module, "LanRemoveLegacyNotificationShortcut"));
        if (!remove) throw std::runtime_error("Missing cleanup export");
        auto shortcut = directory / L"LanBuddy.lnk";
        if (remove(shortcut.c_str(), L"CRYS74L.LanBuddy") != S_FALSE || fs::exists(directory))
            throw std::runtime_error("Clean launch created an external shortcut directory");
        fs::create_directories(directory);
        CreateShortcut(shortcut, L"CRYS74L.LanBuddy");
        Check(remove(shortcut.c_str(), L"CRYS74L.LanBuddy"));
        if (fs::exists(shortcut)) throw std::runtime_error("Owned legacy shortcut was retained");
        CreateShortcut(shortcut, L"OtherVendor.Application");
        if (remove(shortcut.c_str(), L"CRYS74L.LanBuddy") != S_FALSE || !fs::exists(shortcut))
            throw std::runtime_error("Foreign shortcut was removed");
        fs::remove(shortcut);
        CreateShortcut(shortcut, nullptr);
        if (remove(shortcut.c_str(), L"CRYS74L.LanBuddy") != S_FALSE || !fs::exists(shortcut))
            throw std::runtime_error("Unmarked user shortcut was removed");
        fs::remove_all(directory);
        fs::create_directories(directory);
        auto ensure = reinterpret_cast<EnsureShortcut>(GetProcAddress(module, "LanEnsureNotificationShortcut"));
        if (!ensure) throw std::runtime_error("Missing Shell registration export");
        constexpr auto identity = L"CRYS74L.LanBuddy";
        constexpr auto activator = L"{22222222-2222-2222-2222-222222222222}";
        for (auto executable : {L"C:\\Fictional\\LanBuddy.exe", L"C:\\Moved\\LanBuddy.exe"}) {
            Check(ensure(shortcut.c_str(), identity, executable, activator));
            IShellLinkW* link = nullptr; IPersistFile* file = nullptr; IPropertyStore* properties = nullptr;
            Check(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link)));
            Check(link->QueryInterface(IID_PPV_ARGS(&file))); Check(link->QueryInterface(IID_PPV_ARGS(&properties)));
            Check(file->Load(shortcut.c_str(), STGM_READ));
            PROPVARIANT id{}, clsid{};
            Check(properties->GetValue(PKEY_AppUserModel_ID, &id));
            Check(properties->GetValue(PKEY_AppUserModel_ToastActivatorCLSID, &clsid));
            wchar_t target[32768]{}, icon[32768]{}; int index = -1;
            Check(link->GetPath(target, 32768, nullptr, SLGP_RAWPATH)); Check(link->GetIconLocation(icon, 32768, &index));
            if (id.vt != VT_LPWSTR || wcscmp(id.pwszVal, identity) || clsid.vt != VT_CLSID ||
                wcscmp(target, executable) || wcscmp(icon, executable) || index != 0)
                throw std::runtime_error("Shell identity, activator, target or icon binding is incorrect");
            PropVariantClear(&id); PropVariantClear(&clsid);
            file->Release(); properties->Release(); link->Release();
        }
        fs::remove(shortcut);
        CreateShortcut(shortcut, nullptr);
        Check(ensure(shortcut.c_str(), identity, L"C:\\Fictional\\LanBuddy.exe", activator));
        fs::remove(shortcut);
        CreateShortcut(shortcut, L"OtherVendor.Application");
        if (ensure(shortcut.c_str(), identity, L"C:\\Moved\\LanBuddy.exe", activator) != HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS))
            throw std::runtime_error("Foreign shortcut was overwritten");
        fs::remove_all(directory);
        FreeLibrary(module); CoUninitialize();
        std::cout << "Shell notification registration PASS: creation, identity, activation, icon, relocation, unmarked upgrade and foreign collision.\n";
        std::cout << "Notification shortcut PASS: no new entry, owned legacy cleanup, foreign and unmarked shortcuts preserved.\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        std::error_code ignored;
        fs::remove_all(directory, ignored);
        if (module) FreeLibrary(module);
        CoUninitialize();
        return 1;
    }
}
