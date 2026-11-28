#define WIN32_LEAN_AND_MEAN
#include "EventHook.h"

#include <windows.h>

#include <chrono>
#include <condition_variable>
#include <cstring>
#include <deque>
#include <mutex>
#include <unordered_map>

#include "EngineLayout.h"
#include "EngineTypes.h"
#include "GameThread.h"
#include "Objects.h"

namespace dh::events {
namespace {

namespace L = dh::layout;
using ProcessEventFn = void(__thiscall*)(UObject* self, UObject* function, void* parameters, void* result);

constexpr size_t MaxQueuedEvents = 4096;
constexpr size_t PatchSize = sizeof L::ProcessEventPrologue;

struct WatchEntry {
    UObject* classObject;
    std::string functionName;
    bool block;  // the watched call is not run: the event is published and the game skips the function
};

// Game thread only.
std::vector<WatchEntry> g_watches;
std::unordered_map<UObject*, std::vector<const WatchEntry*>> g_matchesByClass;

u8* g_trampoline = nullptr;
bool g_hooked = false;
volatile LONG g_callsInside = 0;

std::mutex g_queueMutex;
std::condition_variable g_queueChanged;
std::deque<GameEvent> g_queue;
uint32_t g_dropped = 0;

const std::vector<const WatchEntry*>& MatchesFor(UObject* objectClass) {
    auto cached = g_matchesByClass.find(objectClass);
    if (cached != g_matchesByClass.end()) return cached->second;

    std::vector<const WatchEntry*> matches;
    for (const WatchEntry& watch : g_watches)
        for (UObject* c = objectClass; c; c = ReadField<UObject*>(c, L::structure::Super))
            if (c == watch.classObject) {
                matches.push_back(&watch);
                break;
            }
    return g_matchesByClass.emplace(objectClass, std::move(matches)).first->second;
}

// Returns true if the call must be skipped.
bool RecordIfWatched(UObject* self, UObject* function) {
    const auto& matches = MatchesFor(objects::Class(self));
    if (matches.empty()) return false;

    std::string functionName = objects::Name(function);
    bool wanted = false;
    bool block = false;
    for (const WatchEntry* watch : matches)
        if (watch->functionName.empty() || _stricmp(watch->functionName.c_str(), functionName.c_str()) == 0) {
            wanted = true;
            block = block || watch->block;
        }
    if (!wanted) return false;

    GameEvent event;
    event.className = objects::ClassName(self);
    event.objectPath = objects::PathName(self);
    event.functionName = std::move(functionName);

    if (block) event.detail = "blocked";
    Publish(std::move(event));
    return block;
}

bool GuardedRecord(UObject* self, UObject* function) {
    __try {
        return RecordIfWatched(self, function);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

void __fastcall HookProcessEvent(UObject* self, void* /*edx*/, UObject* function, void* parameters, void* result) {
    InterlockedIncrement(&g_callsInside);
    bool skip = !g_watches.empty() && self && function && GameThread::IsCurrent() && GuardedRecord(self, function);
    if (!skip) reinterpret_cast<ProcessEventFn>(g_trampoline)(self, function, parameters, result);
    InterlockedDecrement(&g_callsInside);
}

void WriteCode(u8* target, const u8* bytes, size_t size) {
    DWORD oldProtection;
    VirtualProtect(target, size, PAGE_EXECUTE_READWRITE, &oldProtection);
    std::memcpy(target, bytes, size);
    VirtualProtect(target, size, oldProtection, &oldProtection);
    FlushInstructionCache(GetCurrentProcess(), target, size);
}

// Replaces the first 5 bytes of ProcessEvent with a jump to our hook. The trampoline runs those bytes, then jumps back.
bool InstallHook(std::string& error) {
    if (g_hooked) return true;
    u8* target = reinterpret_cast<u8*>(L::ProcessEvent);
    if (std::memcmp(target, L::ProcessEventPrologue, PatchSize) != 0) {
        error = "ProcessEvent prologue mismatch";
        return false;
    }
    if (!g_trampoline) {
        g_trampoline = static_cast<u8*>(VirtualAlloc(nullptr, 32, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
        if (!g_trampoline) {
            error = "could not allocate the trampoline";
            return false;
        }
        std::memcpy(g_trampoline, target, PatchSize);
        g_trampoline[PatchSize] = 0xE9;  // jmp rel32
        int32_t back = static_cast<int32_t>((target + PatchSize) - (g_trampoline + PatchSize + 5));
        std::memcpy(g_trampoline + PatchSize + 1, &back, sizeof back);
    }
    u8 patch[PatchSize] = { 0xE9 };
    int32_t toHook = static_cast<int32_t>(reinterpret_cast<u8*>(&HookProcessEvent) - (target + PatchSize));
    std::memcpy(patch + 1, &toHook, sizeof toHook);
    WriteCode(target, patch, PatchSize);  // safe: we run on the game thread, so ProcessEvent is not mid-prologue
    g_hooked = true;
    return true;
}

UObject* FindClassByName(const std::string& name) {
    TArray<UObject*>* table = objects::All();
    for (int i = 0; i < table->Num; ++i) {
        UObject* object = table->Data[i];
        if (object && objects::ClassName(object) == "Class" && _stricmp(objects::Name(object).c_str(), name.c_str()) == 0)
            return object;
    }
    return nullptr;
}

}  // namespace

void Publish(GameEvent event) {
    {
        std::lock_guard<std::mutex> lock(g_queueMutex);
        if (g_queue.size() >= MaxQueuedEvents) {
            ++g_dropped;
            return;
        }
        event.droppedBefore = g_dropped;
        g_dropped = 0;
        g_queue.push_back(std::move(event));
    }
    g_queueChanged.notify_one();
}

bool Watch(const std::string& className, const std::string& functionName, bool block, std::string& error) {
    UObject* classObject = FindClassByName(className);
    if (!classObject) {
        error = "class not found: " + className;
        return false;
    }
    if (!InstallHook(error)) return false;
    g_matchesByClass.clear();  // holds pointers into g_watches, which may move
    g_watches.push_back({ classObject, functionName, block });
    return true;
}

void Unwatch(const std::string& className) {
    g_matchesByClass.clear();
    if (className.empty()) {
        g_watches.clear();
        return;
    }
    for (size_t i = g_watches.size(); i-- > 0;)
        if (_stricmp(objects::Name(g_watches[i].classObject).c_str(), className.c_str()) == 0)
            g_watches.erase(g_watches.begin() + i);
}

void RemoveHook() {
    g_watches.clear();
    g_matchesByClass.clear();
    if (!g_hooked) return;
    WriteCode(reinterpret_cast<u8*>(L::ProcessEvent), L::ProcessEventPrologue, PatchSize);
    g_hooked = false;
}

bool WaitForEvents(std::vector<GameEvent>& output, unsigned long timeoutMs) {
    std::unique_lock<std::mutex> lock(g_queueMutex);
    g_queueChanged.wait_for(lock, std::chrono::milliseconds(timeoutMs), [] { return !g_queue.empty(); });
    if (g_queue.empty()) return false;
    output.assign(std::make_move_iterator(g_queue.begin()), std::make_move_iterator(g_queue.end()));
    g_queue.clear();
    return true;
}

void WakeWaiters() { g_queueChanged.notify_all(); }

long CallsInsideHook() { return g_callsInside; }

}  // namespace dh::events
