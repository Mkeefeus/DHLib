#define WIN32_LEAN_AND_MEAN
#include "PickupRedirect.h"

#include <windows.h>

#include <cstdio>
#include <unordered_map>
#include <vector>

#include "EngineCalls.h"
#include "EngineLayout.h"
#include "EventHook.h"
#include "Objects.h"
#include "Reflection.h"
#include "Values.h"

namespace dh::pickups {
namespace {

namespace L = dh::layout;
using GiveFunction = int(__fastcall*)(void* self, void* edx, void* argument);

constexpr size_t MaxLogLines = 256;
constexpr const char* PlayerPawnPath = "DishonoredGameFull_P.TheWorld:PersistentLevel.DishonoredPlayerPawn";

struct Mark_ {
    UObject* giveAction;
    UObject* removeAction;
    std::string actorPath;  // detects a different actor created later at the same address
};

std::unordered_map<uintptr_t, Mark_> g_marks;
std::unordered_map<uintptr_t, uintptr_t> g_originalByVtable;
std::vector<std::pair<uintptr_t*, uintptr_t>> g_patchedSlots;
std::vector<std::string> g_log;
bool g_showingDisplay = false;  // the popup spawns a temporary pickup, which is not a real collection

void Log(std::string line) {
    if (g_log.size() < MaxLogLines) g_log.push_back(std::move(line));
}

void WriteSlot(uintptr_t* slot, uintptr_t value) {
    DWORD oldProtection;
    VirtualProtect(slot, sizeof value, PAGE_READWRITE, &oldProtection);
    *slot = value;
    VirtualProtect(slot, sizeof value, oldProtection, &oldProtection);
}

void ShowDisplayItem(UObject* actor, const Mark_& mark) {
    std::string result = "ok";
    UObject* pawn = objects::Find(PlayerPawnPath);
    if (pawn) {
        std::string output;
        if (!engine::CallFunction(pawn, "OnGivePickup", { objects::PathName(mark.giveAction) }, output)) result = output;
        if (mark.removeAction &&
            !engine::CallFunction(pawn, "OnRemoveAbstractItem", { objects::PathName(mark.removeAction) }, output))
            result = output;
    } else {
        result = "player pawn not found";
    }
    Log("redirected " + objects::PathName(actor) + ": " + result);
}

// Pickup classes keep their tweak in differently named fields.
std::string TweakOf(UObject* actor) {
    for (const char* field : { "m_pTweaks", "m_pStatPickupTweaks", "m_pPickupTweaks", "m_pKeyTweaks", "m_pInvPickupTweaks",
                               "m_pGenericPickupTweaks" }) {
        reflection::ResolvedProperty property;
        std::string error;
        if (!reflection::Resolve(actor, field, property, error)) continue;
        std::string value = values::Format(property.info, property.address);
        if (value != "None") return value;
    }
    return "";
}

void PublishPickupEvent(UObject* actor, const char* functionName, const char* suffix) {
    events::GameEvent event;
    event.className = objects::ClassName(actor);
    event.objectPath = objects::PathName(actor);
    event.functionName = functionName;
    event.detail = TweakOf(actor) + "|";
    reflection::ResolvedProperty location;
    std::string error;
    if (reflection::Resolve(actor, "Location", location, error)) event.detail += values::Format(location.info, location.address);
    event.detail += suffix;
    events::Publish(std::move(event));
}

// A failure while reporting must never break the pickup itself.
void GuardedPublish(UObject* actor, bool redirected) {
    __try {
        PublishPickupEvent(actor, redirected ? "PickupRedirected" : "PickupCollected", "");
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
}

// Every call of the give function, whatever it returned. Reading a note that stays in the world calls it but gives nothing.
void GuardedPublishUsed(UObject* actor, int given) {
    __try {
        PublishPickupEvent(actor, "PickupUsed", given ? "|given=1" : "|given=0");
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
}

int __fastcall GiveHook(void* self, void* edx, void* argument) {
    auto mark = g_marks.find(reinterpret_cast<uintptr_t>(self));
    if (mark != g_marks.end() && mark->second.actorPath != objects::PathName(self)) {
        Log("stale mark dropped for " + mark->second.actorPath);
        g_marks.erase(mark);
        mark = g_marks.end();
    }
    if (mark != g_marks.end()) {
        Mark_ current = mark->second;
        g_marks.erase(mark);  // one use only
        g_showingDisplay = true;
        ShowDisplayItem(self, current);
        g_showingDisplay = false;
        GuardedPublish(self, true);
        return 1;
    }
    auto original = g_originalByVtable.find(*static_cast<uintptr_t*>(self));
    if (original == g_originalByVtable.end()) return 0;
    int given = reinterpret_cast<GiveFunction>(original->second)(self, edx, argument);
    if (!g_showingDisplay) GuardedPublishUsed(static_cast<UObject*>(self), given);
    if (given && !g_showingDisplay) GuardedPublish(self, false);
    return given;
}

}  // namespace

bool HookClass(const std::string& className, std::string& report) {
    UObject* classDefault = objects::Find("DishonoredGame.Default__" + className);
    if (!classDefault) {
        report += className + ": class default not found\n";
        return false;
    }
    uintptr_t vtable = ReadField<uintptr_t>(classDefault, L::object::Vtable);
    auto* slot = reinterpret_cast<uintptr_t*>(vtable + sizeof(uintptr_t) * L::PickupGiveVtableSlot);

    if (*slot == reinterpret_cast<uintptr_t>(&GiveHook)) {
        report += className + ": already hooked\n";
        return true;
    }
    if (*slot < L::CodeStart || *slot >= L::CodeEnd) {
        report += className + ": give slot is not code, refusing\n";
        return false;
    }
    g_originalByVtable[vtable] = *slot;
    g_patchedSlots.push_back({ slot, *slot });
    WriteSlot(slot, reinterpret_cast<uintptr_t>(&GiveHook));
    report += className + ": hooked\n";
    return true;
}

bool Mark(UObject* actor, UObject* giveAction, UObject* removeAction, std::string& output) {
    if (!g_originalByVtable.count(ReadField<uintptr_t>(actor, L::object::Vtable))) {
        output = "class of " + objects::ClassName(actor) + " is not hooked (use pickup.hook first)";
        return false;
    }
    g_marks[reinterpret_cast<uintptr_t>(actor)] = { giveAction, removeAction, objects::PathName(actor) };
    output = "marked " + objects::PathName(actor);
    return true;
}

std::string TakeLog() {
    std::string text;
    for (const std::string& line : g_log) text += line + "\n";
    char summary[64];
    snprintf(summary, sizeof summary, "(%u marked, %u hooked classes)", static_cast<unsigned>(g_marks.size()),
             static_cast<unsigned>(g_originalByVtable.size()));
    g_log.clear();
    return text + summary;
}

void UnhookAll() {
    for (auto& patched : g_patchedSlots) WriteSlot(patched.first, patched.second);
    g_patchedSlots.clear();
    g_originalByVtable.clear();
    g_marks.clear();
}

}  // namespace dh::pickups
