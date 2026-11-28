// Data shapes shared with the engine, plus small helpers for reading fields at known offsets.
#pragma once
#include <cstdint>

namespace dh {

using u8 = unsigned char;
using UObject = void;  // Objects are opaque: their fields are read through the offsets in EngineLayout.h.

struct FName {
    int Index;
    int Number;  // 0 = no suffix; N = suffix "_(N-1)"
};

template <class T>
struct TArray {
    T* Data;
    int Num;
    int Max;
};

using FString = TArray<wchar_t>;  // Num includes the terminating null.

// Reads a field of type T at an offset.
template <class T>
inline T ReadField(const void* base, uintptr_t offset) {
    return *reinterpret_cast<const T*>(static_cast<const u8*>(base) + offset);
}

// Returns a pointer to a field of type T at an offset.
template <class T>
inline T* FieldPtr(void* base, uintptr_t offset) {
    return reinterpret_cast<T*>(static_cast<u8*>(base) + offset);
}

}  // namespace dh
