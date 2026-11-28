// Safe changes to engine dynamic arrays.
#pragma once
#include <string>
#include "Reflection.h"

namespace dh::arrays {

// Resizes an array. New elements are zero-filled, and size 0 frees the buffer.
// Shrinking does not destruct elements, so strings inside removed elements leak.
bool Resize(const reflection::ResolvedProperty& array, int newSize, std::string& error);

// Appends one element. The value is written into spare capacity BEFORE Num is raised, so the engine never sees a
// zeroed slot. (Some engine loops dereference every element without a null check.)
bool Append(const reflection::ResolvedProperty& array, const std::string& value, std::string& error);

}  // namespace dh::arrays
