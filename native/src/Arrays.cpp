#include "Arrays.h"

#include <cstring>

#include "Allocator.h"
#include "Values.h"

namespace dh::arrays {
namespace {

constexpr int MaxResize = 4096;

bool CheckArray(const reflection::ResolvedProperty& array, std::string& error) {
    if (!allocator::IsVerified()) {
        error = "engine allocator not verified";
        return false;
    }
    if (array.info.type != "ArrayProperty" || !array.info.extra) {
        error = "not a dynamic array: " + array.info.type;
        return false;
    }
    return true;
}

bool Grow(TArray<u8>* array, int newMax, int elementSize, std::string& error) {
    u8* data = static_cast<u8*>(allocator::ArrayRealloc(array->Data, static_cast<uint32_t>(array->Max * elementSize),
                                                        static_cast<uint32_t>(newMax * elementSize)));
    if (!data) {
        error = "engine realloc failed";
        return false;
    }
    std::memset(data + array->Max * elementSize, 0, static_cast<size_t>(newMax - array->Max) * elementSize);
    array->Data = data;
    array->Max = newMax;
    return true;
}

}  // namespace

bool Resize(const reflection::ResolvedProperty& target, int newSize, std::string& error) {
    if (!CheckArray(target, error)) return false;
    if (newSize < 0 || newSize > MaxResize) {
        error = "bad size";
        return false;
    }
    auto* array = reinterpret_cast<TArray<u8>*>(target.address);
    int elementSize = reflection::Describe(target.info.extra).elementSize;

    if (newSize == 0) {
        if (array->Data) allocator::ArrayRealloc(array->Data, static_cast<uint32_t>(array->Max * elementSize), 0);
        *array = TArray<u8>{ nullptr, 0, 0 };
        return true;
    }
    if (newSize > array->Max && !Grow(array, newSize, elementSize, error)) return false;
    if (newSize > array->Num)
        std::memset(array->Data + array->Num * elementSize, 0, static_cast<size_t>(newSize - array->Num) * elementSize);
    array->Num = newSize;
    return true;
}

bool Append(const reflection::ResolvedProperty& target, const std::string& value, std::string& error) {
    if (!CheckArray(target, error)) return false;
    auto* array = reinterpret_cast<TArray<u8>*>(target.address);
    reflection::PropertyInfo element = reflection::Describe(target.info.extra);

    if (array->Num >= array->Max) {
        int newMax = array->Max < 4 ? 4 : array->Max * 2;
        if (!Grow(array, newMax, element.elementSize, error)) return false;
    }
    u8* slot = array->Data + array->Num * element.elementSize;
    if (!values::Write(element, slot, value, error)) return false;
    if (element.type == "ObjectProperty" && !*reinterpret_cast<void**>(slot)) {
        error = "refusing to append a null object";
        return false;
    }
    array->Num++;
    return true;
}

}  // namespace dh::arrays
