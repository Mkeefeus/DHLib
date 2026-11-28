// Runs command batches on the game thread, from a hook on the per-frame PostRender function.
#pragma once
#include <cstdint>
#include <vector>
#include "Commands.h"
#include "EngineTypes.h"

namespace dh::GameThread {

// Hooks PostRender. Requires that the self-test has passed.
bool Install();

// Re-applies the hook if the engine has reset it. Called regularly by the watchdog.
void Maintain();

// Restores PostRender, fails pending batches and waits for the current frame to leave the hook.
void Uninstall();

bool IsActive();
bool IsCurrent();             // true when called on the game thread
uint64_t FrameCount();

// Queues a batch and waits for it. All commands run in one frame, in order.
// After 15 seconds every result is TimedOut, and the batch may have partly run.
std::vector<CommandResult> Run(const std::vector<Command>& commands, bool stopOnError);

void RequestUnload();
bool UnloadRequested();

}  // namespace dh::GameThread
