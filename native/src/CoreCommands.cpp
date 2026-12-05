// Handlers for the stable commands. Documented in docs/protocol.md.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstdlib>

#include "Arrays.h"
#include "Commands.h"
#include "EngineCalls.h"
#include "EngineLayout.h"
#include "EventHook.h"
#include "GameThread.h"
#include "InputCapture.h"
#include "Objects.h"
#include "Overlay.h"
#include "Packages.h"
#include "PickupRedirect.h"
#include "Reflection.h"
#include "SaveMarkers.h"
#include "SelfTest.h"
#include "Sounds.h"
#include "Textures.h"
#include "Values.h"

namespace dh {
namespace {

using reflection::ResolvedProperty;

UObject* RequireObject(const std::string& path, std::string& output) {
    UObject* object = objects::Find(path);
    if (!object) output = "object not found: " + path;
    return object;
}

bool RequireProperty(const Args& args, ResolvedProperty& property, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    return object && reflection::Resolve(object, args[1], property, output);
}

std::string OptionalArg(const Args& args, size_t index) { return index < args.size() ? args[index] : ""; }

// ----- system -------------------------------------------------------------------------------------------------------

bool SystemPing(const Args&, std::string& output) {
    output = std::string("pong ") + layout::GameBuild + " hook=" + (GameThread::IsActive() ? "on" : "off") +
             " frames=" + std::to_string(GameThread::FrameCount());
    return true;
}

bool SystemStatus(const Args&, std::string& output) {
    output = selftest::LastReport();
    return GameThread::IsActive();
}

bool SystemSelfTest(const Args&, std::string& output) { return selftest::Run(output); }

bool SystemCommands(const Args&, std::string& output) {
    for (const CommandInfo& info : AllCommands()) output += std::string(info.name) + " " + info.usage + "\n";
    return true;
}

// Where the game is installed, so a client can read its files.
bool SystemExecutable(const Args&, std::string& output) {
    wchar_t path[1024];
    DWORD length = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
    if (length == 0 || length == ARRAYSIZE(path)) {
        output = "could not read the game's path";
        return false;
    }
    output = values::Narrow(path, static_cast<int>(length));
    return true;
}

// Hooks are removed here, on the game thread. The watchdog then finishes the unload.
bool SystemUnload(const Args&, std::string& output) {
    pickups::UnhookAll();
    events::RemoveHook();
    GameThread::RequestUnload();
    output = "unloading";
    return true;
}

// ----- console and objects ------------------------------------------------------------------------------------------

bool ConsoleRun(const Args& args, std::string& output) { return engine::RunConsoleCommand(args[0], output); }

bool ObjectFind(const Args& args, std::string& output) {
    const std::string& text = args[0];
    std::string className = OptionalArg(args, 1);
    int limit = args.size() >= 3 ? std::atoi(args[2].c_str()) : 200;
    TArray<UObject*>* table = objects::All();
    int found = 0;
    for (int i = 0; i < table->Num && found < limit; ++i) {
        UObject* object = table->Data[i];
        if (!object) continue;
        if (!className.empty() && !objects::IsA(object, className.c_str())) continue;
        if (text != "*" && objects::Name(object).find(text) == std::string::npos) continue;
        output += objects::ClassName(object) + " " + objects::PathName(object) + "\n";
        ++found;
    }
    return true;
}

bool ObjectProperties(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    if (!object) return false;
    output = objects::ClassName(object) + " " + objects::PathName(object) + "\n";
    reflection::ForEachProperty(objects::Class(object), [&](UObject* field) {
        reflection::PropertyInfo info = reflection::Describe(field);
        output += "  " + objects::Name(field) + " (" + info.type + ") = " +
                  values::Format(info, static_cast<u8*>(object) + info.offset) + "\n";
    });
    return true;
}

bool ObjectPin(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    if (!object || !engine::PinObject(object, output)) return false;
    output = objects::PathName(object);
    return true;
}

// With "pin" as the fifth argument, the object is pinned in the same game-thread step that creates it.
bool ObjectConstruct(const Args& args, std::string& output) {
    if (!engine::ConstructObject(args[0], OptionalArg(args, 1), OptionalArg(args, 2), OptionalArg(args, 3), output)) return false;
    if (OptionalArg(args, 4) != "pin") return true;

    std::string created = output;
    UObject* object = objects::Find(created.substr(created.find(' ') + 1));
    if (!object) {
        output = "new object not found: " + created;
        return false;
    }
    if (!engine::PinObject(object, output)) return false;
    output = created;
    return true;
}

// ----- properties, functions and arrays -----------------------------------------------------------------------------

bool PropertyGet(const Args& args, std::string& output) {
    ResolvedProperty property;
    if (!RequireProperty(args, property, output)) return false;
    output = values::Format(property.info, property.address);
    return true;
}

bool PropertySet(const Args& args, std::string& output) {
    ResolvedProperty property;
    if (!RequireProperty(args, property, output)) return false;
    if (!values::Write(property.info, property.address, args[2], output)) return false;
    output = values::Format(property.info, property.address);
    return true;
}

// In a stop-on-error batch, this skips the commands after it unless the value is still what the client read.
bool PropertyExpect(const Args& args, std::string& output) {
    ResolvedProperty property;
    if (!RequireProperty(args, property, output)) return false;
    std::string value = values::Format(property.info, property.address);
    if (value == args[2]) {
        output = value;
        return true;
    }
    output = args[1] + " is " + value + ", not " + args[2];
    return false;
}

bool FunctionCall(const Args& args, std::string& output) {
    UObject* object = RequireObject(args[0], output);
    if (!object) return false;
    return engine::CallFunction(object, args[1], Args(args.begin() + 2, args.end()), output);
}

bool ArrayResize(const Args& args, std::string& output) {
    ResolvedProperty property;
    if (!RequireProperty(args, property, output)) return false;
    if (!arrays::Resize(property, std::atoi(args[2].c_str()), output)) return false;
    output = values::Format(property.info, property.address);
    return true;
}

bool ArrayAppend(const Args& args, std::string& output) {
    ResolvedProperty property;
    if (!RequireProperty(args, property, output)) return false;
    if (!arrays::Append(property, args[2], output)) return false;
    output = values::Format(property.info, property.address);
    return true;
}

// Creates an action object, fills its fields and passes it to a handler, all in one game-thread step, so the garbage
// collector cannot free the new object partway through. A field written "name[]=n" resizes that array.
bool ActionRun(const Args& args, std::string& output) {
    UObject* target = RequireObject(args[0], output);
    if (!target) return false;

    std::string created;
    if (!engine::ConstructObject(args[2], "", "", "", created)) {
        output = created;
        return false;
    }
    UObject* action = objects::Find(created.substr(created.find(' ') + 1));
    if (!action) {
        output = "new action not found: " + created;
        return false;
    }

    for (size_t i = 3; i < args.size(); ++i) {
        size_t equals = args[i].find('=');
        if (equals == std::string::npos) {
            output = "expected field=value: " + args[i];
            return false;
        }
        std::string field = args[i].substr(0, equals);
        std::string value = args[i].substr(equals + 1);
        bool isResize = field.size() > 2 && field.compare(field.size() - 2, 2, "[]") == 0;
        if (isResize) field.resize(field.size() - 2);

        ResolvedProperty property;
        if (!reflection::Resolve(action, field, property, output)) return false;
        bool written = isResize ? arrays::Resize(property, std::atoi(value.c_str()), output)
                                : values::Write(property.info, property.address, value, output);
        if (!written) {
            output = field + ": " + output;
            return false;
        }
    }
    return engine::CallFunction(target, args[1], { objects::PathName(action) }, output);
}

// ----- save markers -------------------------------------------------------------------------------------------------

bool MarkerGet(const Args& args, std::string& output) {
    UObject* player = RequireObject(args[0], output);
    return player && markers::Get(player, args[1], output);
}

bool MarkerExpect(const Args& args, std::string& output) {
    UObject* player = RequireObject(args[0], output);
    return player && markers::Expect(player, args[1], args[2], output);
}

bool MarkerSet(const Args& args, std::string& output) {
    UObject* player = RequireObject(args[0], output);
    return player && markers::Set(player, args[1], args[2], output);
}

// ----- sounds -------------------------------------------------------------------------------------------------------

bool SoundLoad(const Args& args, std::string& output) { return sounds::Load(args[0], args[1], output); }

// ----- packages -----------------------------------------------------------------------------------------------------

bool PackageLoad(const Args& args, std::string& output) { return packages::Load(args[0], output); }

// ----- textures -----------------------------------------------------------------------------------------------------

bool TextureCreate(const Args& args, std::string& output) {
    return textures::Create(args[0], std::atoi(args[1].c_str()), std::atoi(args[2].c_str()), args[3], output);
}

// ----- events -------------------------------------------------------------------------------------------------------

bool EventsWatch(const Args& args, std::string& output) {
    bool block = args.size() >= 3 && _stricmp(args[2].c_str(), "block") == 0;
    if (!events::Watch(args[0], OptionalArg(args, 1), block, output)) return false;
    output = (block ? "blocking " : "watching ") + args[0];
    return true;
}

bool EventsUnwatch(const Args& args, std::string& output) {
    events::Unwatch(OptionalArg(args, 0));
    output = "stopped";
    return true;
}

// ----- on-screen overlay --------------------------------------------------------------------------------------------

bool OverlaySet(const Args& args, std::string& output) { return overlay::Set(args, output); }

bool OverlayClear(const Args&, std::string& output) {
    overlay::Clear();
    output = "cleared";
    return true;
}

bool OverlayHold(const Args& args, std::string& output) {
    overlay::Hold(std::strtoul(args[0].c_str(), nullptr, 10), args.size() >= 2 && args[1] == "release-controls");
    output = "held";
    return true;
}

bool InputCaptureKeys(const Args& args, std::string& output) { return input::Capture(args, output); }

bool InputSend(const Args& args, std::string& output) { return input::Send(args[0], args[1] == "down", output); }

bool OverlayStatus(const Args&, std::string& output) {
    output = overlay::Status();
    return true;
}

// ----- pickup redirect ----------------------------------------------------------------------------------------------

bool PickupHook(const Args& args, std::string& output) {
    bool allHooked = true;
    for (const std::string& className : args) allHooked = pickups::HookClass(className, output) && allHooked;
    return allHooked;
}

bool PickupMark(const Args& args, std::string& output) {
    UObject* actor = RequireObject(args[0], output);
    if (!actor) return false;
    UObject* give = RequireObject(args[1], output);
    if (!give) return false;
    UObject* remove = nullptr;
    if (args.size() >= 3 && !(remove = RequireObject(args[2], output))) return false;
    return pickups::Mark(actor, give, remove, output);
}

bool PickupLog(const Args&, std::string& output) {
    output = pickups::TakeLog();
    return true;
}

bool PickupUnhook(const Args&, std::string& output) {
    pickups::UnhookAll();
    output = "unhooked";
    return true;
}

}  // namespace

void AddCoreCommands(std::vector<CommandInfo>& table) {
    table.insert(table.end(), {
        // name               min  usage                                  handler           thread
        { "system.ping",       0, "",                                     SystemPing,       Thread::Any },
        { "system.status",     0, "",                                     SystemStatus,     Thread::Any },
        { "system.selftest",   0, "",                                     SystemSelfTest,   Thread::Game },
        { "system.commands",   0, "",                                     SystemCommands,   Thread::Any },
        { "system.executable", 0, "",                                     SystemExecutable, Thread::Any },
        { "system.unload",     0, "",                                     SystemUnload,     Thread::GameWhenHooked },
        { "console.run",       1, "<command>",                            ConsoleRun,       Thread::Game },
        { "object.find",       1, "<name|*> [class] [limit]",             ObjectFind,       Thread::Game },
        { "object.properties", 1, "<object>",                             ObjectProperties, Thread::Game },
        { "object.construct",  1, "<class> [outer|-] [name|-] [template|-] [pin]", ObjectConstruct, Thread::Game },
        { "object.pin",        1, "<object>",                             ObjectPin,        Thread::Game },
        { "property.get",      2, "<object> <property>",                  PropertyGet,      Thread::Game },
        { "property.set",      3, "<object> <property> <value>",          PropertySet,      Thread::Game },
        { "property.expect",   3, "<object> <property> <value>",          PropertyExpect,   Thread::Game },
        { "function.call",     2, "<object> <function> [args...]",        FunctionCall,     Thread::Game },
        { "array.resize",      3, "<object> <property> <size>",           ArrayResize,      Thread::Game },
        { "array.append",      3, "<object> <property> <value>",          ArrayAppend,      Thread::Game },
        { "action.run",        3, "<target> <handler> <class> [field=value...]", ActionRun, Thread::Game },
        { "marker.get",        2, "<player> <name>",                      MarkerGet,        Thread::Game },
        { "marker.expect",     3, "<player> <name> <id|none>",            MarkerExpect,     Thread::Game },
        { "marker.set",        3, "<player> <name> <id>",                 MarkerSet,        Thread::Game },
        { "sound.load",        2, "<bank> <event>",                       SoundLoad,        Thread::Game },
        { "package.load",      1, "<file name without .upk>",             PackageLoad,      Thread::Game },
        { "texture.create",    4, "<package.name> <width> <height> <hex pixels>", TextureCreate, Thread::Game },
        { "events.watch",      1, "<class> [function] [block]",                   EventsWatch,      Thread::Game },
        { "events.unwatch",    0, "[class]",                              EventsUnwatch,    Thread::Game },
        { "overlay.set",       1, "<rect|x|y|w|h|RRGGBBAA, text|x|y|scale|RRGGBBAA|font|text or image|x|y|w|h|RRGGBBAA|texture|u|v|uw|vh>...", OverlaySet, Thread::Game },
        { "overlay.clear",     0, "",                                     OverlayClear,     Thread::Game },
        { "overlay.status",    0, "",                                     OverlayStatus,    Thread::Game },
        { "overlay.hold",      1, "<milliseconds> [release-controls]",    OverlayHold,      Thread::Game },
        { "input.capture",     1, "<none|all|hex key codes...>",          InputCaptureKeys, Thread::Any },
        { "input.send",        2, "<hex key code> <down|up>",             InputSend,        Thread::Any },
        { "pickup.hook",       1, "<class> [class...]",                   PickupHook,       Thread::Game },
        { "pickup.mark",       2, "<actor> <giveAction> [removeAction]",  PickupMark,       Thread::Game },
        { "pickup.log",        0, "",                                     PickupLog,        Thread::Game },
        { "pickup.unhook",     0, "",                                     PickupUnhook,     Thread::Game },
    });
}

}  // namespace dh
