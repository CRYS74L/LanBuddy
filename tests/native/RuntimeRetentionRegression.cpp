#include "../../src/LanBuddy.App/Native/RuntimeRetention.h"
#include <iostream>
int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 2;
    namespace fs = std::filesystem;
    auto root = fs::absolute(argv[1]);
    if (fs::exists(root)) return 3;
    try {
        auto current = root / L"Data/Runtime/0123456789ABCDEF";
        auto old = current.parent_path() / L"AAAAAAAAAAAAAAAA";
        auto staging = current.parent_path() / L".extract-99999";
        fs::create_directories(current); fs::create_directories(old); fs::create_directories(staging);
        std::ofstream(current / L"current.txt") << "current";
        std::ofstream(old / L"old.txt") << "old";
        std::ofstream(root / L"Data/state.json") << "preserve";
        runtime_retention::Prune(current);
        if (fs::exists(old) || fs::exists(staging) || !fs::exists(current / L"current.txt") || !fs::exists(root / L"Data/state.json"))
            throw std::runtime_error("Retention deleted current data or retained old versions");
        auto unknown = current.parent_path() / L"user-files";
        fs::create_directories(unknown);
        runtime_retention::Prune(current);
        if (!fs::exists(unknown) || !fs::exists(root / L"Data/runtime-cleanup.log"))
            throw std::runtime_error("Unknown files were deleted without diagnosis");
        fs::remove_all(root);
        std::cout << "Runtime retention PASS: old versions, staging, current runtime, user data, unknown entry diagnostics\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        fs::remove_all(root);
        return 1;
    }
}
