// The engine's two allocators.
//
// General blocks come from GMalloc. TArray and FString storage MUST come from ArrayRealloc: the engine frees array
// storage as Max * ElementSize bytes, and blocks of 31 bytes or fewer live in a separate small-block pool. A GMalloc
// block of that size crashes the pool's Free during garbage collection.
#pragma once
#include <cstdint>
#include <string>

namespace dh::allocator {

// Exercises the allocator once. Must run on the game thread. Writing strings and arrays is refused until it passes.
bool Verify(std::string& report);
bool IsVerified();

void* Malloc(uint32_t size);
void* Realloc(void* block, uint32_t size);
void Free(void* block);

// Allocates, grows or frees (newBytes = 0) TArray/FString storage.
void* ArrayRealloc(void* block, uint32_t oldBytes, uint32_t newBytes);

}  // namespace dh::allocator
