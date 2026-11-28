#define WIN32_LEAN_AND_MEAN
#include "InputCapture.h"

#include <windows.h>

#include <atomic>
#include <cstdlib>
#include <mutex>

#include "EventHook.h"

#pragma comment(lib, "user32.lib")

namespace dh::input {
namespace {

constexpr ULONGLONG LeaseMs = 3000;
constexpr wchar_t GameWindowClass[] = L"LaunchUnrealUWindowsClient";
constexpr LPARAM SyntheticKeyBit = 1 << 27;  // a reserved bit of the key message, marks keys sent by Send

std::mutex g_installMutex;
HWND g_window = nullptr;
WNDPROC g_originalProcedure = nullptr;
std::atomic<long> g_callsInside{ 0 };

std::atomic<bool> g_captureAll{ false };
std::atomic<uint32_t> g_keyBits[8];  // one bit per virtual-key code
std::atomic<ULONGLONG> g_leaseEnd{ 0 };

bool LeaseActive() { return GetTickCount64() < g_leaseEnd; }

bool IsCaptured(unsigned key) {
    if (!LeaseActive()) return false;
    return g_captureAll || (g_keyBits[key / 32] & (1u << (key % 32)));
}

void PublishKey(const char* function, unsigned key, bool isRepeat) {
    events::GameEvent event;
    event.className = "Input";
    event.functionName = function;
    event.detail = std::to_string(key) + (isRepeat ? "|1" : "|0");
    events::Publish(std::move(event));
}

LRESULT CALLBACK CaptureProcedure(HWND window, UINT message, WPARAM wParam, LPARAM lParam) {
    ++g_callsInside;
    bool swallow = false;
    bool synthetic = (message == WM_KEYDOWN || message == WM_KEYUP) && (lParam & SyntheticKeyBit);
    if (synthetic) {
        lParam &= ~SyntheticKeyBit;
    } else switch (message) {
    case WM_KEYDOWN:
    case WM_SYSKEYDOWN: {
        unsigned key = static_cast<unsigned>(wParam) & 0xFF;
        if (IsCaptured(key)) {
            PublishKey("KeyPressed", key, (lParam & (1 << 30)) != 0);
            swallow = true;
        }
        break;
    }
    case WM_KEYUP:
    case WM_SYSKEYUP: {
        unsigned key = static_cast<unsigned>(wParam) & 0xFF;
        if (IsCaptured(key)) PublishKey("KeyReleased", key, false);
        break;
    }
    case WM_CHAR:
    case WM_SYSCHAR:
    case WM_LBUTTONDOWN:
    case WM_LBUTTONDBLCLK:
    case WM_RBUTTONDOWN:
    case WM_RBUTTONDBLCLK:
    case WM_MBUTTONDOWN:
    case WM_MBUTTONDBLCLK:
    case WM_XBUTTONDOWN:
    case WM_XBUTTONDBLCLK:
    case WM_MOUSEWHEEL:
        swallow = g_captureAll && LeaseActive();
        break;
    default:
        break;
    }
    LRESULT result = swallow ? 0 : CallWindowProcW(g_originalProcedure, window, message, wParam, lParam);
    --g_callsInside;
    return result;
}

BOOL CALLBACK FindGameWindow(HWND window, LPARAM found) {
    DWORD process = 0;
    GetWindowThreadProcessId(window, &process);
    if (process != GetCurrentProcessId()) return TRUE;
    wchar_t className[64] = {};
    GetClassNameW(window, className, 64);
    if (wcscmp(className, GameWindowClass) != 0) return TRUE;
    *reinterpret_cast<HWND*>(found) = window;
    return FALSE;
}

bool Install(std::string& error) {
    std::lock_guard<std::mutex> lock(g_installMutex);
    if (g_originalProcedure) return true;
    HWND window = nullptr;
    EnumWindows(FindGameWindow, reinterpret_cast<LPARAM>(&window));
    if (!window) {
        error = "game window not found";
        return false;
    }
    g_window = window;
    g_originalProcedure = reinterpret_cast<WNDPROC>(
        SetWindowLongPtrW(window, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(&CaptureProcedure)));
    if (!g_originalProcedure) {
        error = "could not hook the game window";
        return false;
    }
    return true;
}

}  // namespace

bool Capture(const Args& keys, std::string& output) {
    if (!Install(output)) return false;

    uint32_t bits[8] = {};
    bool all = false;
    for (const std::string& key : keys) {
        if (key == "none") continue;
        if (key == "all") {
            all = true;
            continue;
        }
        char* end = nullptr;
        unsigned long code = std::strtoul(key.c_str(), &end, 16);
        if (*end || code > 0xFF) {
            output = "bad key code: " + key;
            return false;
        }
        bits[code / 32] |= 1u << (code % 32);
    }
    for (int i = 0; i < 8; ++i) g_keyBits[i] = bits[i];
    g_captureAll = all;

    bool any = all;
    for (uint32_t word : bits) any = any || word != 0;
    g_leaseEnd = any ? GetTickCount64() + LeaseMs : 0;
    output = any ? "captured" : "released";
    return true;
}

bool Send(const std::string& key, bool down, std::string& output) {
    if (!Install(output)) return false;
    char* end = nullptr;
    unsigned long code = std::strtoul(key.c_str(), &end, 16);
    if (*end || code > 0xFF) {
        output = "bad key code: " + key;
        return false;
    }
    UINT scan = MapVirtualKeyW(code, MAPVK_VK_TO_VSC);
    LPARAM flags = 1 | (static_cast<LPARAM>(scan) << 16) | SyntheticKeyBit;
    if (!down) flags |= static_cast<LPARAM>(0xC0000000u);
    if (!PostMessageW(g_window, down ? WM_KEYDOWN : WM_KEYUP, code, flags)) {
        output = "could not post the key";
        return false;
    }
    output = "sent";
    return true;
}

void Remove() {
    std::lock_guard<std::mutex> lock(g_installMutex);
    g_leaseEnd = 0;
    if (!g_originalProcedure) return;
    if (IsWindow(g_window))
        SetWindowLongPtrW(g_window, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(g_originalProcedure));
    for (int i = 0; i < 100 && g_callsInside > 0; ++i) Sleep(10);
    Sleep(50);  // let a call that has just left the counter return
    g_originalProcedure = nullptr;
    g_window = nullptr;
}

}  // namespace dh::input
