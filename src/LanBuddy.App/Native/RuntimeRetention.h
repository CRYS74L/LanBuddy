#pragma once
#include <windows.h>
#include <tlhelp32.h>
#include <filesystem>
#include <fstream>
#include <string>
#include <cwctype>

namespace runtime_retention {
namespace fs = std::filesystem;
inline bool SafeTree(const fs::path& path) {
    auto attributes = GetFileAttributesW(path.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & FILE_ATTRIBUTE_REPARSE_POINT)) return false;
    if (attributes & FILE_ATTRIBUTE_DIRECTORY)
        for (const auto& entry : fs::directory_iterator(path))
            if (!SafeTree(entry.path())) return false;
    return true;
}
inline bool InUse(const fs::path& directory) {
    auto snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) throw std::runtime_error("Cannot enumerate runtime processes");
    struct Close { HANDLE value; ~Close() { CloseHandle(value); } } close{snapshot};
    PROCESSENTRY32W entry{sizeof(entry)};
    if (!Process32FirstW(snapshot, &entry)) throw std::runtime_error("Cannot read runtime processes");
    auto prefix = directory.wstring() + L"\\";
    do {
        // Both names are needed to protect a still-running pre-rename version.
        if (_wcsicmp(entry.szExeFile, L"LanBuddy.exe") && _wcsicmp(entry.szExeFile, L"LanPod.exe")) continue;
        auto process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, entry.th32ProcessID);
        if (!process) return true; // Never delete a runtime whose owner cannot be checked.
        wchar_t path[32768]; DWORD size = 32768;
        bool found = QueryFullProcessImageNameW(process, 0, path, &size);
        CloseHandle(process);
        if (!found || _wcsnicmp(path, prefix.c_str(), prefix.size()) == 0) return true;
    } while (Process32NextW(snapshot, &entry));
    return false;
}
inline void Prune(const fs::path& current) {
    auto root = current.parent_path();
    auto log = root.parent_path() / L"runtime-cleanup.log";
    std::ofstream diagnostics;
    auto report = [&](const std::string& message) {
        if (!diagnostics.is_open()) diagnostics.open(log, std::ios::trunc);
        diagnostics << message << '\n';
    };
    try {
        if ((GetFileAttributesW(root.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            throw std::runtime_error("Runtime root is a reparse point; cleanup refused");
        for (const auto& entry : fs::directory_iterator(root)) {
            if (entry.path() == current) continue;
            auto name = entry.path().filename().wstring();
            bool version = name.size() == 16 && name.find_first_not_of(L"0123456789abcdefABCDEF") == std::wstring::npos;
            bool staging = name.starts_with(L".extract-");
            if (!version && !staging) { report("Unrecognized runtime entry retained: " + entry.path().filename().string()); continue; }
            if (!SafeTree(entry.path())) { report("Unsafe runtime tree retained"); continue; }
            if (InUse(entry.path())) { report("Running runtime retained; exit the previous version and retry"); continue; }
            try { fs::remove_all(entry.path()); }
            catch (const std::exception& error) { report(error.what()); }
        }
        if (!diagnostics.is_open()) { std::error_code error; fs::remove(log, error); }
    } catch (const std::exception& error) { report(error.what()); }
}
}
