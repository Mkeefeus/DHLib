#include "Packages.h"

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstring>

#include "EngineLayout.h"
#include "EngineTypes.h"
#include "Objects.h"
#include "Values.h"

namespace dh::packages {
namespace {

namespace L = dh::layout;

// UObject::LoadPackage(outer, file name, load flags), cdecl. Returns the package, or null if it could not be loaded.
using LoadPackageFn = UObject*(__cdecl*)(UObject* outer, const wchar_t* name, unsigned long flags);

// The flags the game passes when it loads a seek-free package itself (LOAD_SeekFree). Without LOAD_Throw a failure
// returns null instead of throwing.
constexpr unsigned long SeekFreeLoad = 1;

bool ValidName(const std::string& name) {
    if (name.empty() || name.size() > 100) return false;
    for (char c : name)
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')) return false;
    return true;
}

// <game>\DishonoredGame\CookedPCConsole\<name>.upk, from <game>\Binaries\Win32\Dishonored.exe.
bool FileExists(const std::string& name, std::wstring& path) {
    wchar_t exe[1024];
    DWORD length = GetModuleFileNameW(nullptr, exe, ARRAYSIZE(exe));
    if (length == 0 || length == ARRAYSIZE(exe)) return false;
    std::wstring folder(exe, length);
    for (int up = 0; up < 3; up++) {
        size_t cut = folder.find_last_of(L"\\/");
        if (cut == std::wstring::npos) return false;
        folder.resize(cut);
    }
    path = folder + L"\\DishonoredGame\\CookedPCConsole\\" + values::Widen(name) + L".upk";
    DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
}

}  // namespace

bool Load(const std::string& name, std::string& output) {
    if (std::memcmp(reinterpret_cast<const void*>(L::LoadPackage), L::LoadPackagePrologue, sizeof L::LoadPackagePrologue) != 0) {
        output = "LoadPackage prologue mismatch (wrong build?)";
        return false;
    }
    if (!ValidName(name)) {
        output = "expected a package file name such as Blueprints_twk_Abst_SF: " + name;
        return false;
    }
    // Checked first, because a failed load still leaves an empty package object behind.
    std::wstring path;
    if (!FileExists(name, path)) {
        output = "no package file " + name + ".upk in the cooked folder";
        return false;
    }

    std::wstring wide = values::Widen(name);
    UObject* package = reinterpret_cast<LoadPackageFn>(L::LoadPackage)(nullptr, wide.c_str(), SeekFreeLoad);
    if (!package) {
        output = "the engine could not load " + name;
        return false;
    }
    output = objects::PathName(package);
    return true;
}

}  // namespace dh::packages
