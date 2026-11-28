#include "Reflection.h"

#include <cstdlib>
#include <cstring>

namespace dh::reflection {
namespace {

namespace L = dh::layout;

UObject* FindField(UObject* structure, const std::string& name, bool wantFunction) {
    for (UObject* s = structure; s; s = ReadField<UObject*>(s, L::structure::Super)) {
        for (UObject* f = ReadField<UObject*>(s, L::structure::Children); f; f = ReadField<UObject*>(f, L::field::Next)) {
            std::string className = objects::ClassName(f);
            bool matchesKind = wantFunction ? className == "Function" : IsPropertyClass(className);
            if (matchesKind && _stricmp(objects::Name(f).c_str(), name.c_str()) == 0) return f;
        }
    }
    return nullptr;
}

}  // namespace

bool IsPropertyClass(const std::string& className) {
    static const std::string suffix = "Property";
    return className.size() >= suffix.size() &&
           className.compare(className.size() - suffix.size(), suffix.size(), suffix) == 0;
}

PropertyInfo Describe(UObject* property) {
    PropertyInfo info;
    info.property = property;
    info.type = objects::ClassName(property);
    info.offset = ReadField<int>(property, L::property::Offset);
    info.elementSize = ReadField<int>(property, L::property::ElementSize);
    info.arrayDimension = ReadField<int>(property, L::property::ArrayDimension);
    info.flags = ReadField<uint32_t>(property, L::property::Flags);
    info.extra = ReadField<UObject*>(property, L::property::Extra);
    return info;
}

UObject* FindProperty(UObject* structure, const std::string& name) { return FindField(structure, name, false); }
UObject* FindFunction(UObject* structure, const std::string& name) { return FindField(structure, name, true); }

bool Resolve(UObject* object, const std::string& spec, ResolvedProperty& result, std::string& error) {
    UObject* structure = objects::Class(object);
    u8* base = static_cast<u8*>(object);
    size_t position = 0;

    while (position <= spec.size()) {
        size_t end = spec.find_first_of(".[", position);
        std::string name = spec.substr(position, end == std::string::npos ? std::string::npos : end - position);
        UObject* property = FindProperty(structure, name);
        if (!property) {
            error = "no property '" + name + "' in " + objects::Name(structure);
            return false;
        }
        result.info = Describe(property);
        result.address = base + result.info.offset;
        if (end == std::string::npos) return true;
        position = end;

        if (spec[position] == '[') {
            size_t close = spec.find(']', position);
            if (close == std::string::npos) {
                error = "missing ']' in " + spec;
                return false;
            }
            int index = std::atoi(spec.c_str() + position + 1);
            position = close + 1;

            if (result.info.type == "ArrayProperty") {
                auto* array = reinterpret_cast<TArray<u8>*>(result.address);
                if (index < 0 || index >= array->Num) {
                    error = "index out of range (Num=" + std::to_string(array->Num) + ")";
                    return false;
                }
                PropertyInfo inner = Describe(result.info.extra);
                result.address = array->Data + index * inner.elementSize;
                result.info = inner;
            } else {
                if (index < 0 || index >= result.info.arrayDimension) {
                    error = "static index out of range";
                    return false;
                }
                result.address += index * result.info.elementSize;
            }
            if (position >= spec.size()) return true;
        }

        if (spec[position] == '.') {
            const std::string& type = result.info.type;
            if (type == "StructProperty") {
                structure = result.info.extra;
                base = result.address;
            } else if (type == "ObjectProperty" || type == "ComponentProperty") {
                UObject* child = *reinterpret_cast<UObject**>(result.address);
                if (!child) {
                    error = "null object at " + spec.substr(0, position);
                    return false;
                }
                structure = objects::Class(child);
                base = static_cast<u8*>(child);
            } else {
                error = "cannot descend into " + type;
                return false;
            }
            ++position;
        } else {
            error = "unexpected text after ']' in " + spec;
            return false;
        }
    }
    return true;
}

}  // namespace dh::reflection
