#include "SaveMarkers.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>

#include "Allocator.h"
#include "Arrays.h"
#include "EngineCalls.h"
#include "Objects.h"
#include "Reflection.h"

namespace dh::markers {
namespace {

using reflection::PropertyInfo;

constexpr const char* None = "none";
constexpr size_t IdLength = 32;

struct Id {
    uint32_t parts[4];
};

// The player's story flag list, and where each field is in its entries.
struct FlagList {
    reflection::ResolvedProperty property;
    TArray<u8>* entries = nullptr;
    int entrySize = 0;
    PropertyInfo name;
    PropertyInfo id;
    PropertyInfo value;

    u8* Entry(int index) const { return entries->Data + index * entrySize; }
    Id* EntryId(int index) const { return reinterpret_cast<Id*>(Entry(index) + id.offset); }
};

bool FindField(UObject* structure, const char* fieldName, const char* type, PropertyInfo& field, std::string& error) {
    UObject* property = reflection::FindProperty(structure, fieldName);
    if (property) field = reflection::Describe(property);
    if (property && field.type == type) return true;
    error = std::string("unexpected story flag layout: ") + fieldName;
    return false;
}

bool Open(UObject* player, FlagList& list, std::string& error) {
    if (!reflection::Resolve(player, "m_StoryFlagInstances", list.property, error)) return false;
    if (list.property.info.type != "ArrayProperty" || !list.property.info.extra) {
        error = "the story flags are not a list";
        return false;
    }
    PropertyInfo entry = reflection::Describe(list.property.info.extra);
    if (entry.type != "StructProperty" || !entry.extra) {
        error = "the story flags are not structs";
        return false;
    }
    if (!FindField(entry.extra, "m_StoryFlagSet_Path", "NameProperty", list.name, error) ||
        !FindField(entry.extra, "m_GUID", "StructProperty", list.id, error) ||
        !FindField(entry.extra, "m_bCurValue", "BoolProperty", list.value, error))
        return false;
    if (list.id.elementSize != static_cast<int>(sizeof(Id))) {
        error = "unexpected story flag layout: m_GUID size";
        return false;
    }
    list.entries = reinterpret_cast<TArray<u8>*>(list.property.address);
    list.entrySize = entry.elementSize;
    return true;
}

// Sets index to the marker's position, or -1 if it is missing.
bool Find(const FlagList& list, const std::string& name, int& index, std::string& error) {
    index = -1;
    for (int i = 0; i < list.entries->Num; ++i) {
        FName entryName = *reinterpret_cast<FName*>(list.Entry(i) + list.name.offset);
        if (_stricmp(objects::ToString(entryName).c_str(), name.c_str()) != 0) continue;
        if (index >= 0) {
            error = "more than one story flag entry is named " + name;
            return false;
        }
        index = i;
    }
    return true;
}

bool Locate(UObject* player, const std::string& name, FlagList& list, int& index, std::string& error) {
    return Open(player, list, error) && Find(list, name, index, error);
}

// Everything adding a marker needs, short of changing the list.
bool PrepareAdd(const std::string& name, FName& engineName, std::string& error) {
    if (!allocator::IsVerified()) {
        error = "engine allocator not verified";
        return false;
    }
    if (!engine::AddName(name, engineName, error)) return false;
    if (_stricmp(objects::ToString(engineName).c_str(), name.c_str()) == 0) return true;
    error = "the engine does not keep this name as it is: " + name;
    return false;
}

bool Parse(const std::string& text, Id& id, std::string& error) {
    if (text.size() != IdLength || text.find_first_not_of("0123456789abcdefABCDEF") != std::string::npos) {
        error = "a marker ID must be 32 hex digits: " + text;
        return false;
    }
    for (int i = 0; i < 4; ++i)
        id.parts[i] = static_cast<uint32_t>(std::strtoul(text.substr(i * 8, 8).c_str(), nullptr, 16));
    return true;
}

std::string Format(const FlagList& list, int index) {
    if (index < 0) return None;
    const Id* id = list.EntryId(index);
    char text[IdLength + 1];
    snprintf(text, sizeof text, "%08x%08x%08x%08x", id->parts[0], id->parts[1], id->parts[2], id->parts[3]);
    return text;
}

}  // namespace

bool Get(UObject* player, const std::string& name, std::string& output) {
    FlagList list;
    int index;
    if (!Locate(player, name, list, index, output)) return false;
    output = Format(list, index);
    return true;
}

bool Expect(UObject* player, const std::string& name, const std::string& id, std::string& output) {
    bool expectNone = id == None;
    Id expected{};
    if (!expectNone && !Parse(id, expected, output)) return false;

    FlagList list;
    int index;
    if (!Locate(player, name, list, index, output)) return false;

    bool matches = expectNone ? index < 0
                              : index >= 0 && std::memcmp(list.EntryId(index), &expected, sizeof expected) == 0;
    if (!matches) {
        output = "changed: " + Format(list, index);
        return false;
    }
    FName engineName;
    if (expectNone && !PrepareAdd(name, engineName, output)) return false;
    output = Format(list, index);
    return true;
}

bool Set(UObject* player, const std::string& name, const std::string& id, std::string& output) {
    Id newId{};
    if (!Parse(id, newId, output)) return false;

    FlagList list;
    int index;
    if (!Locate(player, name, list, index, output)) return false;

    if (index < 0) {
        FName engineName;
        if (!PrepareAdd(name, engineName, output)) return false;
        int added = list.entries->Num;
        if (!arrays::Resize(list.property, added + 1, output)) return false;  // zero-fills the new entry
        index = added;
        *reinterpret_cast<FName*>(list.Entry(index) + list.name.offset) = engineName;
        *reinterpret_cast<uint32_t*>(list.Entry(index) + list.value.offset) |=
            static_cast<uint32_t>(reinterpret_cast<uintptr_t>(list.value.extra));  // the bool's bit
    }
    *list.EntryId(index) = newId;
    output = Format(list, index);
    return true;
}

}  // namespace dh::markers
