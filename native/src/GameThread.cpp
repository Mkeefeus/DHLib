#define WIN32_LEAN_AND_MEAN
#include "GameThread.h"

#include <windows.h>

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <deque>
#include <memory>
#include <mutex>
#include <string>

#include "Allocator.h"
#include "EngineLayout.h"
#include "Objects.h"
#include "Overlay.h"

namespace dh::GameThread {
namespace {

namespace L = dh::layout;
using NativeFunction = void(__thiscall*)(UObject* self, void* stack, void* result);

constexpr auto BatchTimeout = std::chrono::seconds(15);

// Shared between the waiting client thread and the game thread. A client that times out drops its reference while
// the game thread may still be running the batch, so the batch must not live on the client's stack.
struct Batch {
    std::vector<Command> commands;
    bool stopOnError = false;
    std::vector<CommandResult> results;
    bool done = false;
    std::atomic<bool> cancelled{ false };
};

std::mutex g_mutex;
std::condition_variable g_batchFinished;
std::deque<std::shared_ptr<Batch>> g_queue;

UObject* g_postRender = nullptr;
NativeFunction g_originalFunction = nullptr;
std::atomic<bool> g_active{ false };
std::atomic<bool> g_unloadRequested{ false };
std::atomic<uint64_t> g_frames{ 0 };
std::atomic<DWORD> g_gameThreadId{ 0 };
std::atomic<long> g_framesInsideHook{ 0 };
bool g_allocatorChecked = false;
int g_postRenderIndex = -1;
std::atomic<bool> g_engineGone{ false };

std::vector<CommandResult> AllWithStatus(size_t count, CommandStatus status, const char* message) {
    return std::vector<CommandResult>(count, CommandResult{ status, message });
}

void RunBatch(Batch& batch) {
    std::vector<CommandResult> results;
    results.reserve(batch.commands.size());
    bool stopped = false;
    for (const Command& command : batch.commands) {
        if (stopped || batch.cancelled) {
            results.push_back({ CommandStatus::Skipped, "skipped: an earlier command failed" });
            continue;
        }
        results.push_back(ExecuteCommand(command));
        stopped = batch.stopOnError && results.back().status != CommandStatus::Ok;
    }
    std::lock_guard<std::mutex> lock(g_mutex);
    batch.results = std::move(results);
    batch.done = true;
}

void RunPendingBatches() {
    std::deque<std::shared_ptr<Batch>> batches;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        batches.swap(g_queue);
    }
    if (batches.empty()) return;
    for (auto& batch : batches) RunBatch(*batch);
    g_batchFinished.notify_all();
}

// The allocator is first exercised here, because it must run on the game thread.
void CheckAllocatorOnce() {
    if (g_allocatorChecked) return;
    g_allocatorChecked = true;
    std::string report;
    if (!allocator::Verify(report)) OutputDebugStringA(("DishonoredBridge: allocator check failed: " + report + "\n").c_str());
}

bool GuardedAllocatorCheck() {
    __try {
        CheckAllocatorOnce();
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

void __fastcall HookPostRender(UObject* self, void* /*edx*/, void* stack, void* result) {
    ++g_framesInsideHook;
    g_gameThreadId = GetCurrentThreadId();
    ++g_frames;
    GuardedAllocatorCheck();
    RunPendingBatches();
    g_originalFunction(self, stack, result);
    overlay::DrawFrame(stack);
    --g_framesInsideHook;
}

}  // namespace

bool Install() {
    UObject* postRender = objects::Find("DishonoredGame.DishonoredViewportClient.PostRender");
    if (!postRender) return false;
    auto original = reinterpret_cast<NativeFunction>(ReadField<void*>(postRender, L::function::Func));
    if (reinterpret_cast<uintptr_t>(original) != L::ProcessInternal) {
        // Keep nothing, so an unload leaves the pointer as it was found.
        OutputDebugStringA("DishonoredBridge: PostRender is not ProcessInternal (another hook?), not hooking\n");
        return false;
    }
    g_postRender = postRender;
    g_originalFunction = original;
    g_postRenderIndex = ReadField<int>(g_postRender, L::object::Index);
    g_active = true;
    Maintain();
    return true;
}

// Runs on the watchdog thread. When the game exits, the engine frees PostRender while this thread is still alive, so the
// object's table slot is checked first and any fault is treated as "the engine is gone".
void Maintain() {
    if (!g_active || !g_postRender || g_engineGone) return;
    __try {
        TArray<UObject*>* table = objects::All();
        if (g_postRenderIndex < 0 || g_postRenderIndex >= table->Num || table->Data[g_postRenderIndex] != g_postRender) {
            g_engineGone = true;
            return;
        }
        if (ReadField<void*>(g_postRender, L::function::Func) != reinterpret_cast<void*>(&HookPostRender))
            *FieldPtr<void*>(g_postRender, L::function::Func) = reinterpret_cast<void*>(&HookPostRender);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        g_engineGone = true;
    }
}

void Uninstall() {
    if (g_postRender && g_originalFunction && !g_engineGone)
        *FieldPtr<void*>(g_postRender, L::function::Func) = reinterpret_cast<void*>(g_originalFunction);
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_active = false;
        for (auto& batch : g_queue) {
            batch->results = AllWithStatus(batch->commands.size(), CommandStatus::Failed, "bridge is unloading");
            batch->done = true;
        }
        g_queue.clear();
    }
    g_batchFinished.notify_all();
    for (int i = 0; i < 300 && g_framesInsideHook > 0; ++i) Sleep(10);
    Sleep(100);  // let a frame that has just left the counter return from the hook function
}

bool IsActive() { return g_active; }
bool IsCurrent() { return g_gameThreadId == GetCurrentThreadId(); }
uint64_t FrameCount() { return g_frames; }

std::vector<CommandResult> Run(const std::vector<Command>& commands, bool stopOnError) {
    auto batch = std::make_shared<Batch>();
    batch->commands = commands;
    batch->stopOnError = stopOnError;

    std::unique_lock<std::mutex> lock(g_mutex);
    if (!g_active) return AllWithStatus(commands.size(), CommandStatus::Failed, "bridge is not hooked; see system.status");
    g_queue.push_back(batch);

    if (!g_batchFinished.wait_for(lock, BatchTimeout, [&] { return batch->done; })) {
        batch->cancelled = true;
        for (auto it = g_queue.begin(); it != g_queue.end(); ++it) {
            if (*it == batch) {
                g_queue.erase(it);
                break;
            }
        }
        return AllWithStatus(commands.size(), CommandStatus::TimedOut,
                             "timed out: the game thread did not finish (loading or 'Press any key' screen?)");
    }
    return std::move(batch->results);
}

void RequestUnload() { g_unloadRequested = true; }
bool UnloadRequested() { return g_unloadRequested; }

}  // namespace dh::GameThread
