#include "Sounds.h"

#include <cstring>

#include "EngineCalls.h"
#include "EngineLayout.h"
#include "Objects.h"
#include "Reflection.h"

namespace dh::sounds {
namespace {

namespace L = dh::layout;
using reflection::ResolvedProperty;

using BankLoadFn = int(__thiscall*)(UObject* bank);
using BankUnloadFn = void(__thiscall*)(UObject* bank);
using EventUpdateIdFn = void(__thiscall*)(UObject* event);

struct Target {
    UObject* object = nullptr;  // null if it has to be created
    UObject* package = nullptr;
    std::string name;
};

template <size_t Size>
bool Matches(uintptr_t address, const uint8_t (&prologue)[Size]) {
    return std::memcmp(reinterpret_cast<const void*>(address), prologue, Size) == 0;
}

// Finds an existing object, or the package to create it in.
bool Locate(const std::string& path, const char* className, Target& target, std::string& output) {
    target.object = objects::Find(path);
    if (target.object) {
        if (objects::ClassName(target.object) == className) return true;
        output = path + " is a " + objects::ClassName(target.object) + ", not a " + className;
        return false;
    }

    size_t cut = path.rfind('.');
    if (cut == std::string::npos || cut == 0 || cut + 1 == path.size()) {
        output = "expected Package.Name: " + path;
        return false;
    }
    target.name = path.substr(cut + 1);
    target.package = objects::Find(path.substr(0, cut));
    if (target.package && objects::ClassName(target.package) == "Package") return true;
    output = "package not found: " + path.substr(0, cut);
    return false;
}

// The name may not be in the name table yet, because no loaded level has used it.
bool Create(const char* classPath, Target& target, std::string& output) {
    UObject* objectClass = objects::Find(classPath);
    if (!objectClass || objects::ClassName(objectClass) != "Class") {
        output = std::string("class not found: ") + classPath;
        return false;
    }
    FName name;
    if (!engine::AddName(target.name, name, output)) return false;
    target.object = engine::NewObject(objectClass, target.package, name, L::ObjectIsPublic, nullptr, output);
    return target.object != nullptr;
}

}  // namespace

bool Load(const std::string& bankPath, const std::string& eventPath, std::string& output) {
    if (!Matches(L::AkBankLoad, L::AkBankLoadPrologue) || !Matches(L::AkBankUnload, L::AkBankUnloadPrologue) ||
        !Matches(L::AkEventUpdateId, L::AkEventUpdateIdPrologue)) {
        output = "sound function prologue mismatch (wrong build?)";
        return false;
    }

    // Check what can be checked before anything changes.
    Target bank, event;
    if (!Locate(bankPath, "AkBank", bank, output) || !Locate(eventPath, "AkEvent", event, output)) return false;

    ResolvedProperty requiredBank;
    if (event.object) {
        if (!reflection::Resolve(event.object, "RequiredBank", requiredBank, output)) return false;
        UObject* used = *reinterpret_cast<UObject**>(requiredBank.address);
        if (!bank.object || used != bank.object) {
            output = eventPath + " uses another bank: " + objects::PathName(used);
            return false;
        }
    }

    bool bankCreated = !bank.object;
    if (bankCreated && !Create("Engine.AkBank", bank, output)) return false;

    // The engine sets this when it loads the bank's file and clears it when it unloads it.
    ResolvedProperty packageId;
    if (!reflection::Resolve(bank.object, "m_AkPackageID", packageId, output)) return false;
    bool bankLoaded = *reinterpret_cast<int*>(packageId.address) != 0;
    if (!bankLoaded && !reinterpret_cast<BankLoadFn>(L::AkBankLoad)(bank.object)) {
        // Clears the ID if only the file loaded, so a retry does not take the bank for loaded.
        reinterpret_cast<BankUnloadFn>(L::AkBankUnload)(bank.object);
        output = "the engine could not load bank " + bankPath;
        return false;
    }
    if (!engine::PinObject(bank.object, output)) return false;

    // A constructed event skips the engine's load step, which would set its ID from its name.
    bool eventCreated = !event.object;
    if (eventCreated) {
        if (!Create("Engine.AkEvent", event, output)) return false;
        if (!reflection::Resolve(event.object, "RequiredBank", requiredBank, output)) return false;
        *reinterpret_cast<UObject**>(requiredBank.address) = bank.object;
        reinterpret_cast<EventUpdateIdFn>(L::AkEventUpdateId)(event.object);
    }
    if (!engine::PinObject(event.object, output)) return false;

    output = std::string("bank ") + (bankCreated ? "created" : "found") + (bankLoaded ? ", already loaded" : ", loaded now") +
             "; event " + (eventCreated ? "created" : "found");
    return true;
}

}  // namespace dh::sounds
