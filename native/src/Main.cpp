// DishonoredBridge entry point: startup checks, hook installation and unload.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <string>

#include "CrashDiagnostics.h"
#include "EngineLayout.h"
#include "EngineTypes.h"
#include "EventHook.h"
#include "GameThread.h"
#include "InputCapture.h"
#include "Objects.h"
#include "PipeServer.h"
#include "SelfTest.h"

namespace {

using namespace dh;

constexpr DWORD EngineStartTimeoutMs = 60000;
constexpr DWORD RetryDelayMs = 250;

HMODULE g_self = nullptr;

void Log(const std::string& message) { OutputDebugStringA(("DishonoredBridge: " + message + "\n").c_str()); }

bool IsExpectedBuild() {
    auto* exe = reinterpret_cast<u8*>(GetModuleHandleW(nullptr));
    auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(exe);
    auto* headers = reinterpret_cast<IMAGE_NT_HEADERS*>(exe + dos->e_lfanew);
    return headers->FileHeader.TimeDateStamp == layout::ExpectedExeTimestamp;
}

// The engine may still be starting, so a failed self-test is retried until the timeout.
bool WaitForEngine(std::string& report) {
    for (DWORD waited = 0; waited < EngineStartTimeoutMs; waited += RetryDelayMs) {
        if (objects::All()->Num >= 1000 && selftest::Run(report)) return true;
        Sleep(RetryDelayMs);
    }
    return false;
}

DWORD WINAPI WatchdogThread(LPVOID) {
    while (!GameThread::UnloadRequested()) {
        GameThread::Maintain();
        Sleep(250);
    }

    Sleep(200);  // let the "unloading" reply go out
    input::Remove();
    GameThread::Uninstall();
    crash::Remove();
    for (int i = 0; i < 100 && events::CallsInsideHook() > 0; ++i) Sleep(10);

    if (!PipeServer::Stop()) {
        Log("a server thread did not stop; staying loaded");
        return 0;
    }
    Sleep(200);
    FreeLibraryAndExitThread(g_self, 0);
    return 0;
}

// Fails safe: if a check fails the game is left unhooked, and the pipe still answers system.status.
DWORD WINAPI StartupThread(LPVOID) {
    std::string report;
    bool ready = false;

    if (!IsExpectedBuild()) {
        report = std::string("unexpected Dishonored.exe build (this bridge supports ") + layout::GameBuild + ")\n";
    } else if (GetModuleHandleW(L"dhresearch.dll")) {
        report = "dhresearch.dll is loaded; unload it first, because only one bridge can hook the game\n";
    } else if (!WaitForEngine(report)) {
        report += "engine did not become ready\n";
    } else if (!GameThread::Install()) {
        report += "could not hook PostRender\n";
    } else {
        ready = true;
    }

    selftest::SetLastReport(report);
    Log(ready ? "ready" : "not hooking: " + report);
    if (ready) crash::Install(g_self);
    if (!PipeServer::Start()) {
        if (ready) GameThread::RequestUnload();  // no client could ever reach us
    }
    if (ready) CreateThread(nullptr, 0, WatchdogThread, nullptr, 0, nullptr);
    return 0;
}

}  // namespace

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = instance;
        DisableThreadLibraryCalls(instance);
        // Nothing else may run under the loader lock.
        HANDLE thread = CreateThread(nullptr, 0, StartupThread, nullptr, 0, nullptr);
        if (thread) CloseHandle(thread);
    }
    return TRUE;
}
