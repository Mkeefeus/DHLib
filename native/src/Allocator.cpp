#include "Allocator.h"

#include <atomic>
#include <cstdio>

#include "EngineLayout.h"
#include "EngineTypes.h"

namespace dh::allocator {
namespace {

namespace L = dh::layout;

// FMalloc virtual table: +4 Malloc, +8 Realloc, +0xC Free.
using MallocFn = void*(__thiscall*)(void* self, uint32_t size, uint32_t alignment);
using ReallocFn = void*(__thiscall*)(void* self, void* block, uint32_t size, uint32_t alignment);
using FreeFn = void(__thiscall*)(void* self, void* block);
using ArrayReallocFn = void*(__cdecl*)(void* block, uint32_t oldBytes, uint32_t newBytes, uint32_t alignment);

constexpr uint32_t Alignment = 8;
std::atomic<bool> g_verified{ false };

void* EngineAllocator() { return *reinterpret_cast<void**>(L::GMalloc); }
void** AllocatorVtable() { return *static_cast<void***>(EngineAllocator()); }

}  // namespace

void* Malloc(uint32_t size) { return reinterpret_cast<MallocFn>(AllocatorVtable()[1])(EngineAllocator(), size, Alignment); }

void* Realloc(void* block, uint32_t size) {
    return reinterpret_cast<ReallocFn>(AllocatorVtable()[2])(EngineAllocator(), block, size, Alignment);
}

void Free(void* block) {
    if (block) reinterpret_cast<FreeFn>(AllocatorVtable()[3])(EngineAllocator(), block);
}

void* ArrayRealloc(void* block, uint32_t oldBytes, uint32_t newBytes) {
    return reinterpret_cast<ArrayReallocFn>(L::ArrayRealloc)(block, oldBytes, newBytes, Alignment);
}

bool IsVerified() { return g_verified; }

bool Verify(std::string& report) {
    char line[160];
    u8* first = static_cast<u8*>(Malloc(64));
    if (!first) {
        report = "Malloc returned null";
        return false;
    }
    for (int i = 0; i < 64; ++i) first[i] = static_cast<u8>(i);

    u8* grown = static_cast<u8*>(Realloc(first, 256));
    bool preserved = grown != nullptr;
    for (int i = 0; preserved && i < 64; ++i) preserved = grown[i] == static_cast<u8>(i);
    if (grown) Free(grown);

    snprintf(line, sizeof line, "Malloc(64) -> %p, Realloc(256) -> %p, data preserved: %s", first, grown,
             preserved ? "yes" : "NO");
    report = line;
    g_verified = preserved;
    return preserved;
}

}  // namespace dh::allocator
