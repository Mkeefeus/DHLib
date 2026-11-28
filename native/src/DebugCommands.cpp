// Raw memory research commands. Compiled only into DishonoredBridge.Debug.dll and never shipped in a release.
#include "Commands.h"

#ifndef DH_DEBUG_COMMANDS

namespace dh {
void AddDebugCommands(std::vector<CommandInfo>&) {}
}  // namespace dh

#else

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <unordered_map>

#include "Allocator.h"
#include "EngineLayout.h"
#include "Objects.h"
#include "Reflection.h"
#include "Values.h"

namespace dh {
namespace {

namespace L = dh::layout;
using reflection::ResolvedProperty;

constexpr int MaxAllocation = 1 << 24;
std::unordered_map<std::string, FString> g_savedStrings;  // "object|property" -> original string

uintptr_t ParseHex(const std::string& text) { return static_cast<uintptr_t>(std::strtoul(text.c_str(), nullptr, 16)); }

std::string Hex(const char* format, uintptr_t value) {
    char text[64];
    snprintf(text, sizeof text, format, static_cast<unsigned>(value));
    return text;
}

UObject* RequireObject(const std::string& path, std::string& output) {
    UObject* object = objects::Find(path);
    if (!object) output = "object not found: " + path;
    return object;
}

bool ReadFileBytes(const std::string& path, std::vector<u8>& bytes) {
    FILE* file = std::fopen(path.c_str(), "rb");
    if (!file) return false;
    u8 chunk[4096];
    size_t count;
    while ((count = std::fread(chunk, 1, sizeof chunk, file)) > 0) bytes.insert(bytes.end(), chunk, chunk + count);
    std::fclose(file);
    return true;
}

bool Peek(const Args& args, std::string& output) {
    uintptr_t address = ParseHex(args[0]);
    int length = args.size() >= 2 ? std::atoi(args[1].c_str()) : 64;
    if (length < 1 || length > 1024) {
        output = "bad length";
        return false;
    }
    char text[16];
    for (int i = 0; i < length; ++i) {
        if (i % 16 == 0) {
            snprintf(text, sizeof text, "%s%08X ", i ? "\n" : "", static_cast<unsigned>(address + i));
            output += text;
        }
        snprintf(text, sizeof text, "%02X ", reinterpret_cast<const u8*>(address)[i]);
        output += text;
    }
    return true;
}

bool Poke(const Args& args, std::string& output) {
    u8* address = reinterpret_cast<u8*>(ParseHex(args[0]));
    const std::string& hex = args[1];
    if (hex.size() % 2) {
        output = "odd hex length";
        return false;
    }
    for (size_t i = 0; i < hex.size(); i += 2)
        address[i / 2] = static_cast<u8>(std::strtoul(hex.substr(i, 2).c_str(), nullptr, 16));
    output = "wrote " + std::to_string(hex.size() / 2) + " bytes";
    return true;
}

bool PokeFile(const Args& args, std::string& output) {
    u8* address = reinterpret_cast<u8*>(ParseHex(args[0]));
    int length = std::atoi(args[2].c_str());
    std::vector<u8> bytes;
    if (!ReadFileBytes(args[1], bytes)) {
        output = "cannot open file";
        return false;
    }
    if (length < 0 || static_cast<size_t>(length) > bytes.size()) {
        output = "file shorter than length";
        return false;
    }
    std::memcpy(address, bytes.data(), length);
    output = "wrote " + std::to_string(length) + " bytes";
    return true;
}

bool FunctionInfo(const Args& args, std::string& output) {
    UObject* function = RequireObject(args[0], output);
    if (!function) return false;
    char text[160];
    snprintf(text, sizeof text, "%s iNative=%u flags=%08X Func=%p", objects::ClassName(function).c_str(),
             ReadField<uint16_t>(function, L::function::NativeIndex), ReadField<uint32_t>(function, L::function::Flags),
             ReadField<void*>(function, L::function::Func));
    output = text;
    return true;
}

// Locates the GNatives table in .data by matching native functions against their index.
bool FindNativesTable(const Args&, std::string& output) {
    std::vector<std::pair<int, void*>> probes;
    TArray<UObject*>* table = objects::All();
    for (int i = 0; i < table->Num && probes.size() < 8; ++i) {
        UObject* object = table->Data[i];
        if (!object || objects::ClassName(object) != "Function") continue;
        int index = ReadField<uint16_t>(object, L::function::NativeIndex);
        void* function = ReadField<void*>(object, L::function::Func);
        if (index == 0 || index >= 0x1000 || !function) continue;
        bool duplicate = false;
        for (auto& probe : probes) duplicate = duplicate || probe.first == index;
        if (duplicate) continue;
        probes.push_back({ index, function });
        char text[160];
        snprintf(text, sizeof text, "probe %s iNative=%d Func=%p\n", objects::PathName(object).c_str(), index, function);
        output += text;
    }
    if (probes.size() < 3) {
        output += "not enough native functions";
        return false;
    }
    int hits = 0;
    for (uintptr_t base = L::DataStart; base < L::InitializedDataEnd; base += 4) {
        bool matches = true;
        for (auto& probe : probes) {
            uintptr_t slot = base + 4 * static_cast<uintptr_t>(probe.first);
            if (slot + 4 > L::InitializedDataEnd || *reinterpret_cast<void**>(slot) != probe.second) {
                matches = false;
                break;
            }
        }
        if (matches) {
            char text[96];
            snprintf(text, sizeof text, "GNatives = %08X  [0x11 execNew] = %p\n", static_cast<unsigned>(base),
                     *reinterpret_cast<void**>(base + 4 * 0x11));
            output += text;
            ++hits;
        }
    }
    if (!hits) output += "GNatives not found in .data";
    return hits > 0;
}

bool ModuleInfo(const Args& args, std::string& output) {
    HMODULE module = GetModuleHandleA(args[0].c_str());
    if (!module) {
        output = "module not loaded";
        return false;
    }
    auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(module);
    auto* headers = reinterpret_cast<IMAGE_NT_HEADERS*>(reinterpret_cast<u8*>(module) + dos->e_lfanew);
    char text[96];
    snprintf(text, sizeof text, "%p %08X", static_cast<void*>(module), static_cast<unsigned>(headers->OptionalHeader.SizeOfImage));
    output = text;
    return true;
}

bool PropertyAddress(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    ResolvedProperty property;
    if (!object || !reflection::Resolve(object, args[1], property, output)) return false;
    char text[96];
    snprintf(text, sizeof text, "%p %s size %d", property.address, property.info.type.c_str(), property.info.elementSize);
    output = text;
    return true;
}

bool ObjectAddress(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    if (!object) return false;
    char text[32];
    snprintf(text, sizeof text, "%p", object);
    output = text;
    return true;
}

bool ObjectFlags(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    ResolvedProperty property;
    if (!object || !reflection::Resolve(object, "ObjectFlags", property, output)) return false;
    auto* flags = reinterpret_cast<unsigned __int64*>(property.address);
    if (args.size() >= 2 && !args[1].empty() && (args[1][0] == '+' || args[1][0] == '-')) {
        unsigned __int64 bits = _strtoui64(args[1].c_str() + 1, nullptr, 16);
        *flags = args[1][0] == '+' ? (*flags | bits) : (*flags & ~bits);
    }
    char text[32];
    snprintf(text, sizeof text, "%016llX", *flags);
    output = text;
    return true;
}

bool MakeName(const Args& args, std::string& output) {
    using FNameConstructor = void(__fastcall*)(FName* self, void* edx, const wchar_t* text, int number, int findType, int split);
    std::wstring text = values::Widen(args[0]);
    FName name = { -1, -1 };
    reinterpret_cast<FNameConstructor>(L::FNameConstructor)(&name, nullptr, text.c_str(), 0, 1, 1);
    char line[128];
    snprintf(line, sizeof line, "Index=%d Number=%d text=%s", name.Index, name.Number, objects::ToString(name).c_str());
    output = line;
    return name.Index >= 0;
}

bool AllocatorTest(const Args&, std::string& output) { return allocator::Verify(output); }

bool AllocateBlock(const Args& args, std::string& output, bool arrayAllocator) {
    int size = std::atoi(args[0].c_str());
    if (size <= 0 || size > MaxAllocation) {
        output = "bad size";
        return false;
    }
    if (!allocator::IsVerified()) {
        output = "engine allocator not verified";
        return false;
    }
    void* block = arrayAllocator ? allocator::ArrayRealloc(nullptr, 0, static_cast<uint32_t>(size))
                                 : allocator::Malloc(static_cast<uint32_t>(size));
    if (!block) {
        output = "allocation failed";
        return false;
    }
    std::memset(block, 0, size);
    char text[32];
    snprintf(text, sizeof text, "%p", block);
    output = text;
    return true;
}

bool EngineAlloc(const Args& args, std::string& output) { return AllocateBlock(args, output, false); }
bool ArrayAlloc(const Args& args, std::string& output) { return AllocateBlock(args, output, true); }

bool VirtualCallNoArgs(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    if (!object) return false;
    uintptr_t offset = ParseHex(args[1]);
    if (offset % 4 || offset > 0x400) {
        output = "bad vtable offset";
        return false;
    }
    using Function = void(__fastcall*)(UObject* self, void* edx);
    void* function = (*static_cast<void***>(object))[offset / 4];
    reinterpret_cast<Function>(function)(object, nullptr);
    char text[64];
    snprintf(text, sizeof text, "called %p", function);
    output = text;
    return true;
}

bool MemoryFind(const Args& args, std::string& output) {
    uint32_t value = static_cast<uint32_t>(ParseHex(args[0]));
    uintptr_t start = args.size() >= 3 ? ParseHex(args[1]) : L::DataStart;
    uintptr_t end = args.size() >= 3 ? ParseHex(args[2]) : L::DataEnd;
    int hits = 0;
    for (uintptr_t p = start; p + 4 <= end && hits < 64; p += 4) {
        MEMORY_BASIC_INFORMATION page;
        if ((p & 0xFFF) == 0 && (!VirtualQuery(reinterpret_cast<void*>(p), &page, sizeof page) ||
                                 page.State != MEM_COMMIT || (page.Protect & (PAGE_NOACCESS | PAGE_GUARD)))) {
            p += 0xFFC;
            continue;
        }
        if (*reinterpret_cast<uint32_t*>(p) == value) {
            output += Hex("%08X\n", p);
            ++hits;
        }
    }
    if (!hits) output = "not found";
    return true;
}

bool VtableFind(const Args& args, std::string& output) {
    uintptr_t vtable = ParseHex(args[0]);
    int limit = args.size() >= 2 ? std::atoi(args[1].c_str()) : 20;
    int found = 0;
    TArray<UObject*>* table = objects::All();
    for (int i = 0; i < table->Num && found < limit; ++i) {
        UObject* object = table->Data[i];
        if (object && ReadField<uintptr_t>(object, 0) == vtable) {
            output += objects::ClassName(object) + " " + objects::PathName(object) + "\n";
            ++found;
        }
    }
    if (!found) output = "none";
    return true;
}

// Points a string field at new text and remembers the original, so debug.strrestore can put it back.
bool StringSwap(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    ResolvedProperty property;
    if (!object || !reflection::Resolve(object, args[1], property, output)) return false;
    if (property.info.type != "StrProperty") {
        output = "not a string property: " + property.info.type;
        return false;
    }
    auto* text = reinterpret_cast<FString*>(property.address);
    std::string key = args[0] + "|" + args[1];
    if (!g_savedStrings.count(key)) g_savedStrings[key] = *text;
    std::string before = values::ToUtf8(text);
    if (!values::Write(property.info, property.address, args[2], output)) return false;
    output = "was: " + before + "\nnow: " + values::ToUtf8(text);
    return true;
}

bool StringRestore(const Args& args, std::string& output) {
    int restored = 0;
    for (auto it = g_savedStrings.begin(); it != g_savedStrings.end();) {
        size_t bar = it->first.find('|');
        std::string objectPath = it->first.substr(0, bar);
        std::string propertyName = it->first.substr(bar + 1);
        if (args[0] != "*" && !(args[0] == objectPath && (args.size() < 2 || args[1] == propertyName))) {
            ++it;
            continue;
        }
        UObject* object = objects::Find(objectPath);
        ResolvedProperty property;
        std::string error;
        if (object && reflection::Resolve(object, propertyName, property, error)) {
            auto* text = reinterpret_cast<FString*>(property.address);
            if (text->Data && text->Data != it->second.Data)
                allocator::ArrayRealloc(text->Data, static_cast<uint32_t>(text->Max * sizeof(wchar_t)), 0);
            *text = it->second;
            ++restored;
            output += "restored " + it->first + ": " + values::ToUtf8(text) + "\n";
        } else {
            output += "gone (object unloaded?) " + it->first + "\n";
        }
        it = g_savedStrings.erase(it);
    }
    if (!restored && output.empty()) output = "nothing to restore";
    return true;
}

struct TextureDescription {
    DWORD Format, Type, Usage, Pool, MultiSample, MultiSampleQuality, Width, Height;
};

bool DescribeTexture(void* texture, TextureDescription& description, std::string& output) {
    using GetLevelDesc = HRESULT(__stdcall*)(void*, UINT, TextureDescription*);
    void** vtable = *static_cast<void***>(texture);
    HRESULT result = reinterpret_cast<GetLevelDesc>(vtable[17])(texture, 0, &description);
    char text[160];
    snprintf(text, sizeof text, "hr=%08X Format=%u Type=%u Usage=%08X Pool=%u W=%u H=%u", static_cast<unsigned>(result),
             description.Format, description.Type, description.Usage, description.Pool, description.Width, description.Height);
    output = text;
    return result == 0;
}

bool D3dDescribe(const Args& args, std::string& output) {
    TextureDescription description = {};
    return DescribeTexture(reinterpret_cast<void*>(ParseHex(args[0])), description, output);
}

bool D3dWrite(const Args& args, std::string& output) {
    struct LockedRect {
        INT Pitch;
        void* Bits;
    };
    using LockRect = HRESULT(__stdcall*)(void*, UINT, LockedRect*, const RECT*, DWORD);
    using UnlockRect = HRESULT(__stdcall*)(void*, UINT);

    void* texture = reinterpret_cast<void*>(ParseHex(args[0]));
    TextureDescription description = {};
    DescribeTexture(texture, description, output);
    std::vector<u8> bytes;
    if (!ReadFileBytes(args[1], bytes)) {
        output += " | cannot open file";
        return false;
    }
    int rowBytes = std::atoi(args[2].c_str());
    int rows = std::atoi(args[3].c_str());
    if (rowBytes <= 0 || rows <= 0 || static_cast<size_t>(rowBytes) * rows > bytes.size()) {
        output += " | file too small";
        return false;
    }
    void** vtable = *static_cast<void***>(texture);
    LockedRect locked = {};
    HRESULT result = reinterpret_cast<LockRect>(vtable[19])(texture, 0, &locked, nullptr, 0);
    if (result != 0) {
        output += " | LockRect failed";
        return false;
    }
    for (int row = 0; row < rows; ++row)
        std::memcpy(static_cast<u8*>(locked.Bits) + static_cast<size_t>(row) * locked.Pitch,
                    bytes.data() + static_cast<size_t>(row) * rowBytes, rowBytes);
    result = reinterpret_cast<UnlockRect>(vtable[20])(texture, 0);
    char text[96];
    snprintf(text, sizeof text, " | wrote %d rows, pitch %d, unlock hr=%08X", rows, locked.Pitch, static_cast<unsigned>(result));
    output += text;
    return result == 0;
}

}  // namespace

void AddDebugCommands(std::vector<CommandInfo>& table) {
    table.insert(table.end(), {
        { "debug.peek",       1, "<hexaddr> [length]",                 Peek,              Thread::Game },
        { "debug.poke",       2, "<hexaddr> <hexbytes>",               Poke,              Thread::Game },
        { "debug.pokefile",   3, "<hexaddr> <file> <length>",          PokeFile,          Thread::Game },
        { "debug.funcinfo",   1, "<function>",                         FunctionInfo,      Thread::Game },
        { "debug.gnatives",   0, "",                                   FindNativesTable,  Thread::Game },
        { "debug.module",     1, "<name.dll>",                         ModuleInfo,        Thread::Game },
        { "debug.propaddr",   2, "<object> <property>",                PropertyAddress,   Thread::Game },
        { "debug.objaddr",    1, "<object>",                           ObjectAddress,     Thread::Game },
        { "debug.flags",      1, "<object> [+hex|-hex]",               ObjectFlags,       Thread::Game },
        { "debug.mkname",     1, "<text>",                             MakeName,          Thread::Game },
        { "debug.alloctest",  0, "",                                   AllocatorTest,     Thread::Game },
        { "debug.emalloc",    1, "<size>",                             EngineAlloc,       Thread::Game },
        { "debug.arralloc",   1, "<bytes>",                            ArrayAlloc,        Thread::Game },
        { "debug.vcall0",     2, "<object> <hex vtable offset>",       VirtualCallNoArgs, Thread::Game },
        { "debug.memfind",    1, "<hex dword> [hexstart hexend]",      MemoryFind,        Thread::Game },
        { "debug.vtfind",     1, "<hex vtable> [limit]",               VtableFind,        Thread::Game },
        { "debug.strswap",    3, "<object> <property> <text>",         StringSwap,        Thread::Game },
        { "debug.strrestore", 1, "<object|*> [property]",              StringRestore,     Thread::Game },
        { "debug.d3ddesc",    1, "<texture hex>",                      D3dDescribe,       Thread::Game },
        { "debug.d3dwrite",   4, "<texture hex> <file> <rowbytes> <rows>", D3dWrite,      Thread::Game },
    });
}

}  // namespace dh

#endif  // DH_DEBUG_COMMANDS
