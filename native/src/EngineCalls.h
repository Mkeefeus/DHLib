// Calling into the engine: script functions, console commands and object construction.
// Everything here must run on the game thread.
#pragma once
#include <string>
#include <vector>
#include "EngineTypes.h"

namespace dh::engine {

void ProcessEvent(UObject* object, UObject* function, void* parameters);

// Calls a script function with text arguments. Omitted arguments are zero.
// Returns the out and return values as "name = value" lines, or "done".
bool CallFunction(UObject* object, const std::string& functionName, const std::vector<std::string>& arguments,
                  std::string& output);

bool RunConsoleCommand(const std::string& command, std::string& output);

// Creates an object. Outer defaults to the Transient package. The new object is unreferenced, so the garbage
// collector frees it later unless something holds it. Use "-" or an empty string to skip an optional argument.
bool ConstructObject(const std::string& classPath, const std::string& outerPath, const std::string& name,
                     const std::string& templatePath, std::string& output);

// The same, from resolved parts. The template may be null. Returns null and sets error on failure.
UObject* NewObject(UObject* objectClass, UObject* outer, FName name, unsigned __int64 flags, UObject* objectTemplate,
                   std::string& error);

// Finds a name, adding it to the engine's name table if it is new.
bool AddName(const std::string& text, FName& name, std::string& error);

// Sets RF_RootSet, so the garbage collector never frees the object.
bool PinObject(UObject* object, std::string& error);

}  // namespace dh::engine
