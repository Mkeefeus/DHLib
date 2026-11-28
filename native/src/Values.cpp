#define WIN32_LEAN_AND_MEAN
#include "Values.h"

#include <windows.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

#include "Allocator.h"

namespace dh::values {
namespace {

using reflection::PropertyInfo;
constexpr int MaxStructDepth = 4;
constexpr int MaxArrayElementsShown = 200;

std::string FormatStruct(UObject* structure, u8* address, int depth) {
    if (depth > MaxStructDepth) return "(...)";
    std::string text = "(";
    bool first = true;
    reflection::ForEachProperty(structure, [&](UObject* field) {
        PropertyInfo info = reflection::Describe(field);
        if (!first) text += ",";
        first = false;
        text += objects::Name(field) + "=" + Format(info, address + info.offset, depth + 1);
    });
    return text + ")";
}

std::string FormatArray(const PropertyInfo& info, u8* address, int depth) {
    if (!info.extra) return "<array>";
    auto* array = reinterpret_cast<TArray<u8>*>(address);
    PropertyInfo inner = reflection::Describe(info.extra);
    std::string text = "[" + std::to_string(array->Num) + "]{";
    int shown = array->Num < MaxArrayElementsShown ? array->Num : MaxArrayElementsShown;
    for (int i = 0; i < shown; ++i) {
        if (i) text += ", ";
        text += std::to_string(i) + ": " + Format(inner, array->Data + i * inner.elementSize, depth + 1);
    }
    if (shown < array->Num) text += ", ...";
    return text + "}";
}

// The new text comes from the engine's array allocator, so the engine may free it later.
// The previous buffer is not freed here, because other code may still hold it.
bool WriteString(u8* address, const std::string& text, std::string& error) {
    auto* target = reinterpret_cast<FString*>(address);
    if (text.empty()) {
        *target = FString{ nullptr, 0, 0 };
        return true;
    }
    if (!allocator::IsVerified()) {
        error = "engine allocator not verified";
        return false;
    }
    std::wstring wide = Widen(text);
    uint32_t bytes = static_cast<uint32_t>((wide.size() + 1) * sizeof(wchar_t));
    auto* buffer = static_cast<wchar_t*>(allocator::ArrayRealloc(nullptr, 0, bytes));
    if (!buffer) {
        error = "engine allocation failed";
        return false;
    }
    std::memcpy(buffer, wide.c_str(), bytes);
    int length = static_cast<int>(wide.size()) + 1;
    *target = FString{ buffer, length, length };
    return true;
}

std::vector<double> ParseNumbers(const std::string& text) {
    std::vector<double> numbers;
    const char* cursor = text.c_str();
    while (*cursor) {
        if ((*cursor >= '0' && *cursor <= '9') || *cursor == '-' || *cursor == '.') {
            char* next;
            numbers.push_back(std::strtod(cursor, &next));
            if (next == cursor) ++next;  // a lone '-' or '.'
            cursor = next;
        } else {
            ++cursor;
        }
    }
    return numbers;
}

bool WriteStruct(const PropertyInfo& info, u8* address, const std::string& text, std::string& error) {
    std::string type = objects::Name(info.extra);
    std::vector<double> n = ParseNumbers(text);

    if (type == "Vector" && n.size() == 3) {
        for (int i = 0; i < 3; ++i) reinterpret_cast<float*>(address)[i] = static_cast<float>(n[i]);
        return true;
    }
    if (type == "Rotator" && n.size() == 3) {
        for (int i = 0; i < 3; ++i) reinterpret_cast<int*>(address)[i] = static_cast<int>(n[i]);
        return true;
    }
    if (type == "Color" && n.size() == 4) {  // text is r,g,b,a; memory is B,G,R,A
        address[0] = static_cast<u8>(n[2]);
        address[1] = static_cast<u8>(n[1]);
        address[2] = static_cast<u8>(n[0]);
        address[3] = static_cast<u8>(n[3]);
        return true;
    }
    if (type == "Vector2D" && n.size() == 2) {
        for (int i = 0; i < 2; ++i) reinterpret_cast<float*>(address)[i] = static_cast<float>(n[i]);
        return true;
    }
    error = "struct " + type + " needs 3 numbers (Color 4, Vector2D 2)";
    return false;
}

}  // namespace

std::wstring Widen(const std::string& utf8) {
    if (utf8.empty()) return {};
    int length = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), static_cast<int>(utf8.size()), nullptr, 0);
    std::wstring wide(length, 0);
    MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), static_cast<int>(utf8.size()), &wide[0], length);
    return wide;
}

std::string Narrow(const wchar_t* text, int length) {
    if (!text || length <= 0) return "";
    int bytes = WideCharToMultiByte(CP_UTF8, 0, text, length, nullptr, 0, nullptr, nullptr);
    std::string utf8(bytes, 0);
    WideCharToMultiByte(CP_UTF8, 0, text, length, &utf8[0], bytes, nullptr, nullptr);
    return utf8;
}

std::string ToUtf8(const FString* text) {
    if (!text || !text->Data || text->Num <= 0) return "";
    int length = text->Num;
    if (text->Data[length - 1] == 0) --length;
    return Narrow(text->Data, length);
}

std::string Format(const PropertyInfo& info, u8* address, int depth) {
    const std::string& type = info.type;
    char buffer[64];
    if (type == "IntProperty") return std::to_string(*reinterpret_cast<int*>(address));
    if (type == "FloatProperty") {
        snprintf(buffer, sizeof buffer, "%g", *reinterpret_cast<float*>(address));
        return buffer;
    }
    if (type == "ByteProperty") return std::to_string(static_cast<int>(*address));  // enums are shown as numbers
    if (type == "BoolProperty") {
        uint32_t mask = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(info.extra));
        return (*reinterpret_cast<uint32_t*>(address) & mask) ? "True" : "False";
    }
    if (type == "NameProperty") return objects::ToString(*reinterpret_cast<FName*>(address));
    if (type == "StrProperty") return "\"" + ToUtf8(reinterpret_cast<FString*>(address)) + "\"";
    if (type == "ObjectProperty" || type == "ClassProperty" || type == "ComponentProperty" || type == "InterfaceProperty")
        return objects::PathName(*reinterpret_cast<UObject**>(address));
    if (type == "StructProperty") return FormatStruct(info.extra, address, depth);
    if (type == "ArrayProperty") return FormatArray(info, address, depth);
    if (type == "DelegateProperty") return "<delegate>";
    snprintf(buffer, sizeof buffer, "<%s size %d>", type.c_str(), info.elementSize);
    return buffer;
}

bool Write(const PropertyInfo& info, u8* address, const std::string& text, std::string& error) {
    const std::string& type = info.type;
    if (type == "StrProperty") return WriteString(address, text, error);
    if (type == "IntProperty") {
        *reinterpret_cast<int*>(address) = std::atoi(text.c_str());
        return true;
    }
    if (type == "FloatProperty") {
        *reinterpret_cast<float*>(address) = static_cast<float>(std::atof(text.c_str()));
        return true;
    }
    if (type == "ByteProperty") {
        *address = static_cast<u8>(std::atoi(text.c_str()));
        return true;
    }
    if (type == "BoolProperty") {
        uint32_t mask = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(info.extra));
        bool value = _stricmp(text.c_str(), "true") == 0 || text == "1";
        auto* bits = reinterpret_cast<uint32_t*>(address);
        *bits = value ? (*bits | mask) : (*bits & ~mask);
        return true;
    }
    if (type == "NameProperty") {
        std::vector<FName> names = objects::FindNames(text);
        if (names.empty()) {
            error = "name not in name table: " + text;
            return false;
        }
        *reinterpret_cast<FName*>(address) = names[0];
        return true;
    }
    if (type == "ObjectProperty" || type == "ClassProperty") {
        if (_stricmp(text.c_str(), "None") == 0) {
            *reinterpret_cast<UObject**>(address) = nullptr;
            return true;
        }
        UObject* object = objects::Find(text);
        if (!object) {
            error = "object not found: " + text;
            return false;
        }
        *reinterpret_cast<UObject**>(address) = object;
        return true;
    }
    if (type == "StructProperty" && info.extra) return WriteStruct(info, address, text, error);
    error = "writing " + type + " is not supported";
    return false;
}

}  // namespace dh::values
