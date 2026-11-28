// Names, object paths and object lookup.
#pragma once
#include <string>
#include <vector>
#include "EngineTypes.h"

namespace dh::objects {

TArray<void*>* Names();
TArray<UObject*>* All();

// Raw text of a name table entry, without a number suffix.
const char* NameText(int index);
std::string ToString(FName name);

std::string Name(UObject* object);
UObject* Class(UObject* object);
UObject* Outer(UObject* object);
std::string ClassName(UObject* object);

// Full path, such as "Package.TheWorld:PersistentLevel.Actor_3".
std::string PathName(UObject* object);

// True if the object's class is, or inherits from, the named class.
bool IsA(UObject* object, const char* className);

// All FNames that can represent this text. "Foo_12" may be Foo with number 13, or a literal name.
std::vector<FName> FindNames(const std::string& text);

// Finds an object by path. '.' and ':' are interchangeable, and case is ignored. Returns null if not found.
UObject* Find(const std::string& path);

// The live player controller, or null.
UObject* LocalPlayerController();

}  // namespace dh::objects
