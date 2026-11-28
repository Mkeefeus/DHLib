// Converts property values to and from text.
#pragma once
#include <string>
#include "Reflection.h"

namespace dh::values {

std::wstring Widen(const std::string& utf8);
std::string Narrow(const wchar_t* text, int length);
std::string ToUtf8(const FString* text);

// Formats the value at this address, such as "12", "True" or "(X=1,Y=2,Z=3)".
std::string Format(const reflection::PropertyInfo& info, u8* address, int depth = 0);

// Parses text into the value at this address.
// Supported: int, float, byte, bool, name, string, object, class, Vector, Rotator, Color, Vector2D.
bool Write(const reflection::PropertyInfo& info, u8* address, const std::string& text, std::string& error);

}  // namespace dh::values
