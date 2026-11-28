// injector.exe: loads the bridge DLL into the running Dishonored.exe (32-bit build; must be compiled as x86).
// Usage: injector.exe [path\to\bridge.dll]     (default: DishonoredBridge.dll next to injector.exe)
// Unloading is done through the bridge itself (the "system.unload" command), which restores its hooks first.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <tlhelp32.h>
#include <cstdio>
#include <cwchar>

static DWORD FindProcess(const wchar_t* exe) {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    PROCESSENTRY32W pe = { sizeof pe };
    DWORD pid = 0;
    for (BOOL ok = Process32FirstW(snap, &pe); ok; ok = Process32NextW(snap, &pe))
        if (_wcsicmp(pe.szExeFile, exe) == 0) { pid = pe.th32ProcessID; break; }
    CloseHandle(snap);
    return pid;
}

static bool ModuleLoaded(DWORD pid, const wchar_t* name) {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
    if (snap == INVALID_HANDLE_VALUE) return false;
    MODULEENTRY32W me = { sizeof me };
    bool found = false;
    for (BOOL ok = Module32FirstW(snap, &me); ok; ok = Module32NextW(snap, &me))
        if (_wcsicmp(me.szModule, name) == 0) { found = true; break; }
    CloseHandle(snap);
    return found;
}

int wmain(int argc, wchar_t** argv) {
    wchar_t dll[MAX_PATH];
    if (argc > 1) GetFullPathNameW(argv[1], MAX_PATH, dll, nullptr);
    else {
        GetModuleFileNameW(nullptr, dll, MAX_PATH);
        wchar_t* slash = wcsrchr(dll, L'\\');
        wcscpy_s(slash + 1, MAX_PATH - (slash + 1 - dll), L"DishonoredBridge.dll");
    }
    if (GetFileAttributesW(dll) == INVALID_FILE_ATTRIBUTES) { fwprintf(stderr, L"DLL not found: %s\n", dll); return 2; }

    DWORD pid = FindProcess(L"Dishonored.exe");
    if (!pid) { fwprintf(stderr, L"Dishonored.exe is not running\n"); return 3; }
    wchar_t* lastSlash = wcsrchr(dll, L'\\');
    const wchar_t* name = lastSlash ? lastSlash + 1 : dll;
    if (ModuleLoaded(pid, name)) { wprintf(L"%s is already loaded in pid %lu\n", name, pid); return 0; }

    HANDLE proc = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ |
                              PROCESS_QUERY_INFORMATION, FALSE, pid);
    if (!proc) { fwprintf(stderr, L"OpenProcess failed (%lu)\n", GetLastError()); return 4; }
    SIZE_T bytes = (wcslen(dll) + 1) * sizeof(wchar_t);
    void* remote = VirtualAllocEx(proc, nullptr, bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    WriteProcessMemory(proc, remote, dll, bytes, nullptr);
    // kernel32 is mapped at the same address in every 32-bit process of this session
    auto loadLib = (LPTHREAD_START_ROUTINE)GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "LoadLibraryW");
    HANDLE th = CreateRemoteThread(proc, nullptr, 0, loadLib, remote, 0, nullptr);
    if (!th) { fwprintf(stderr, L"CreateRemoteThread failed (%lu)\n", GetLastError()); return 5; }
    WaitForSingleObject(th, 10000);
    DWORD code = 0; GetExitCodeThread(th, &code);
    CloseHandle(th);
    VirtualFreeEx(proc, remote, 0, MEM_RELEASE);
    CloseHandle(proc);
    if (!code) { fwprintf(stderr, L"LoadLibraryW returned NULL in the game process\n"); return 6; }
    wprintf(L"injected %s into pid %lu (module 0x%08lx)\n", dll, pid, code);
    return 0;
}
