// Observes script events by hooking UObject::ProcessEvent, and queues matches for delivery to clients.
#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace dh::events {

struct GameEvent {
    uint32_t droppedBefore = 0;  // events lost to a full queue just before this one
    std::string className;
    std::string objectPath;
    std::string functionName;
    std::string detail;  // extra data for bridge-raised events; empty for script events
};

// Game thread only. An empty functionName watches every function of the class. With block set, matching calls are
// published and then skipped, so the game never runs them.
bool Watch(const std::string& className, const std::string& functionName, bool block, std::string& error);

// Game thread only. An empty className removes every watch.
void Unwatch(const std::string& className);

// Removes the hook. Game thread only.
void RemoveHook();

// Queues an event raised by the bridge itself.
void Publish(GameEvent event);

// Waits up to timeoutMs for events and moves them into output.
bool WaitForEvents(std::vector<GameEvent>& output, unsigned long timeoutMs);

// Wakes any thread blocked in WaitForEvents.
void WakeWaiters();

// Number of calls currently inside the hook.
long CallsInsideHook();

}  // namespace dh::events
