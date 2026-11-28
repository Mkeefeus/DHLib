// Finding properties and functions through the engine's own type information.
#pragma once
#include <string>
#include "EngineLayout.h"
#include "EngineTypes.h"
#include "Objects.h"

namespace dh::reflection {

struct PropertyInfo {
    UObject* property = nullptr;
    std::string type;          // engine class name, such as "IntProperty"
    int offset = 0;
    int elementSize = 0;
    int arrayDimension = 0;
    uint32_t flags = 0;
    UObject* extra = nullptr;  // bool mask, struct type or array inner property, depending on the type
};

// A property value located in memory.
struct ResolvedProperty {
    u8* address = nullptr;
    PropertyInfo info;
};

bool IsPropertyClass(const std::string& className);
PropertyInfo Describe(UObject* property);
UObject* FindProperty(UObject* structure, const std::string& name);
UObject* FindFunction(UObject* structure, const std::string& name);

// Resolves "prop", "prop[3]", "prop[3].field" or "field.sub" against an object.
bool Resolve(UObject* object, const std::string& spec, ResolvedProperty& result, std::string& error);

// Calls visit(propertyObject) for each property of a struct or class, including inherited ones.
template <class Visitor>
void ForEachProperty(UObject* structure, Visitor visit) {
    namespace L = dh::layout;
    for (UObject* s = structure; s; s = ReadField<UObject*>(s, L::structure::Super))
        for (UObject* f = ReadField<UObject*>(s, L::structure::Children); f; f = ReadField<UObject*>(f, L::field::Next))
            if (IsPropertyClass(objects::ClassName(f))) visit(f);
}

}  // namespace dh::reflection
