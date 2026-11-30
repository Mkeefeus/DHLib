#include "EngineCalls.h"

#include <cstring>

#include "EngineLayout.h"
#include "Objects.h"
#include "Reflection.h"
#include "Values.h"

namespace dh::engine {
namespace {

namespace L = dh::layout;
using reflection::PropertyInfo;

using ProcessEventFn = void(__thiscall*)(UObject* self, UObject* function, void* parameters, void* result);
using StaticConstructObjectFn = UObject*(__cdecl*)(UObject* objectClass, UObject* outer, FName name,
                                                   unsigned __int64 flags, UObject* objectTemplate, void* error,
                                                   UObject* subobjectRoot, void* instanceGraph);

using FNameConstructorFn = void(__fastcall*)(FName* self, void* edx, const wchar_t* text, int number, int findType,
                                             int split);

bool IsGiven(const std::string& argument) { return !argument.empty() && argument != "-"; }

FString BorrowString(std::wstring& text) {
    int length = static_cast<int>(text.size()) + 1;
    return FString{ &text[0], length, length };
}

}  // namespace

void ProcessEvent(UObject* object, UObject* function, void* parameters) {
    void** vtable = ReadField<void**>(object, L::object::Vtable);
    reinterpret_cast<ProcessEventFn>(vtable[L::ProcessEventVtableSlot])(object, function, parameters, nullptr);
}

bool CallFunction(UObject* object, const std::string& functionName, const std::vector<std::string>& arguments,
                  std::string& output) {
    UObject* function = reflection::FindFunction(objects::Class(object), functionName);
    if (!function) {
        output = "no function '" + functionName + "' in " + objects::ClassName(object);
        return false;
    }

    std::vector<u8> parameters(ReadField<uint16_t>(function, L::function::ParmsSize) + 16u, 0);
    std::vector<std::wstring> stringStorage;
    stringStorage.reserve(arguments.size() + 1);  // FString parameters point into these buffers
    std::vector<PropertyInfo> results;
    size_t nextArgument = 0;

    for (UObject* field = ReadField<UObject*>(function, L::structure::Children); field;
         field = ReadField<UObject*>(field, L::field::Next)) {
        if (!reflection::IsPropertyClass(objects::ClassName(field))) continue;
        PropertyInfo info = reflection::Describe(field);
        if (!(info.flags & L::PropertyIsParm)) continue;
        if (info.flags & (L::PropertyIsOutParm | L::PropertyIsReturnParm)) results.push_back(info);
        if (info.flags & L::PropertyIsReturnParm) continue;
        if (nextArgument >= arguments.size()) continue;

        const std::string& argument = arguments[nextArgument++];
        u8* address = parameters.data() + info.offset;
        if (info.type == "StrProperty") {
            stringStorage.push_back(values::Widen(argument));
            *reinterpret_cast<FString*>(address) = BorrowString(stringStorage.back());
        } else {
            std::string error;
            if (!values::Write(info, address, argument, error)) {
                output = "arg " + std::to_string(nextArgument) + " (" + objects::Name(field) + "): " + error;
                return false;
            }
        }
    }

    ProcessEvent(object, function, parameters.data());

    output.clear();
    for (const PropertyInfo& info : results)
        output += objects::Name(info.property) + " = " + values::Format(info, parameters.data() + info.offset) + "\n";
    if (output.empty()) output = "done\n";
    return true;
}

bool RunConsoleCommand(const std::string& command, std::string& output) {
    UObject* controller = objects::LocalPlayerController();
    if (!controller) {
        output = "no local PlayerController";
        return false;
    }
    UObject* function = reflection::FindFunction(objects::Class(controller), "ConsoleCommand");
    if (!function) {
        output = "ConsoleCommand not found";
        return false;
    }
    struct {
        FString Command;
        uint32_t bWriteToLog;
        FString ReturnValue;
    } parameters = {};
    std::wstring text = values::Widen(command);
    parameters.Command = BorrowString(text);
    ProcessEvent(controller, function, &parameters);
    output = values::ToUtf8(&parameters.ReturnValue);  // the small engine-allocated return string is not freed
    return true;
}

bool ConstructObject(const std::string& classPath, const std::string& outerPath, const std::string& name,
                     const std::string& templatePath, std::string& output) {
    UObject* objectClass = objects::Find(classPath);
    if (!objectClass || objects::ClassName(objectClass) != "Class") {
        output = "class not found: " + classPath;
        return false;
    }

    // The default outer is the Transient package. Passing INVALID_OBJECT (-1) crashes in this build.
    UObject* outer = objects::Find("Transient");
    if (!outer || objects::ClassName(outer) != "Package") {
        output = "transient package not found";
        return false;
    }
    if (IsGiven(outerPath)) {
        outer = objects::Find(outerPath);
        if (!outer) {
            output = "outer not found: " + outerPath;
            return false;
        }
    }

    FName objectName = { 0, 0 };
    if (IsGiven(name)) {
        std::vector<FName> candidates = objects::FindNames(name);
        if (candidates.empty()) {
            output = "name not in the name table: " + name;
            return false;
        }
        objectName = candidates[0];
    }

    UObject* objectTemplate = nullptr;
    if (IsGiven(templatePath)) {
        objectTemplate = objects::Find(templatePath);
        if (!objectTemplate) {
            output = "template not found: " + templatePath;
            return false;
        }
        if (objects::Class(objectTemplate) != objectClass) {
            output = "template class " + objects::ClassName(objectTemplate) + " != " + objects::Name(objectClass);
            return false;
        }
    }

    UObject* created = NewObject(objectClass, outer, objectName, 0, objectTemplate, output);
    if (!created) return false;
    output = objects::ClassName(created) + " " + objects::PathName(created);
    return true;
}

UObject* NewObject(UObject* objectClass, UObject* outer, FName name, unsigned __int64 flags, UObject* objectTemplate,
                   std::string& error) {
    if (std::memcmp(reinterpret_cast<const void*>(L::StaticConstructObject), L::StaticConstructObjectPrologue,
                    sizeof L::StaticConstructObjectPrologue) != 0) {
        error = "StaticConstructObject prologue mismatch (wrong build?)";
        return nullptr;
    }
    void* engineError = *reinterpret_cast<void**>(L::GError);
    if (!engineError) {
        error = "GError is null";
        return nullptr;
    }
    UObject* created = reinterpret_cast<StaticConstructObjectFn>(L::StaticConstructObject)(
        objectClass, outer, name, flags, objectTemplate, engineError, nullptr, nullptr);
    if (!created) error = "StaticConstructObject returned null";
    return created;
}

bool AddName(const std::string& text, FName& name, std::string& error) {
    if (std::memcmp(reinterpret_cast<const void*>(L::FNameConstructor), L::FNameConstructorPrologue,
                    sizeof L::FNameConstructorPrologue) != 0) {
        error = "FName constructor prologue mismatch (wrong build?)";
        return false;
    }
    std::wstring wide = values::Widen(text);
    name = { -1, -1 };
    reinterpret_cast<FNameConstructorFn>(L::FNameConstructor)(&name, nullptr, wide.c_str(), 0, 1, 1);
    if (name.Index >= 0) return true;
    error = "could not add name: " + text;
    return false;
}

bool PinObject(UObject* object, std::string& error) {
    reflection::ResolvedProperty flags;
    if (!reflection::Resolve(object, "ObjectFlags", flags, error)) return false;
    *reinterpret_cast<unsigned __int64*>(flags.address) |= L::ObjectIsPinned;
    return true;
}

}  // namespace dh::engine
