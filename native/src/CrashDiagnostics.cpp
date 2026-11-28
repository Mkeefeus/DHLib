#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "CrashDiagnostics.h"

#ifndef DH_DEBUG_COMMANDS

namespace dh::crash {
void Install(HMODULE) {}
void Remove() {}
}  // namespace dh::crash

#else

#include <cstdio>
#include <cstdlib>
#include <cstring>

#include "EngineLayout.h"
#include "EngineTypes.h"
#include "Objects.h"

namespace dh::crash {
namespace {

namespace L = dh::layout;

constexpr DWORD EngineFatalError = 1;  // appErrorf raises exception code 1
constexpr DWORD HeapCorruption = 0xC0000374;
constexpr int MaxOuterDepth = 8;

HMODULE g_self = nullptr;
PVOID g_handler = nullptr;
volatile LONG g_alreadyLogged = 0;
uintptr_t g_objectSnapshot[400000];  // static: a crash handler should not allocate

// These helpers hold no C++ objects, so they can use __try.
bool SafeRead(uintptr_t address, uintptr_t* value) {
    __try {
        *value = *reinterpret_cast<const uintptr_t*>(address);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

int ComparePointers(const void* x, const void* y) {
    uintptr_t a = *static_cast<const uintptr_t*>(x);
    uintptr_t b = *static_cast<const uintptr_t*>(y);
    return a < b ? -1 : a > b;
}

int SnapshotObjects(uintptr_t* buffer, int capacity) {
    int count = 0;
    __try {
        TArray<UObject*>* table = objects::All();
        for (int i = 0; i < table->Num && count < capacity; ++i)
            if (table->Data[i]) buffer[count++] = reinterpret_cast<uintptr_t>(table->Data[i]);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
    std::qsort(buffer, count, sizeof(uintptr_t), ComparePointers);
    return count;
}

void DescribeObject(uintptr_t object, char* text, size_t capacity) {
    text[0] = 0;
    __try {
        uintptr_t objectClass = *reinterpret_cast<uintptr_t*>(object + L::object::Class);
        FName className = *reinterpret_cast<FName*>(objectClass + L::object::Name);
        size_t length = static_cast<size_t>(_snprintf_s(text, capacity, _TRUNCATE, "%s ", objects::NameText(className.Index)));
        uintptr_t chain[MaxOuterDepth];
        int depth = 0;
        for (uintptr_t x = object; x && depth < MaxOuterDepth; x = *reinterpret_cast<uintptr_t*>(x + L::object::Outer))
            chain[depth++] = x;
        for (int i = depth - 1; i >= 0 && length < capacity; --i) {
            FName name = *reinterpret_cast<FName*>(chain[i] + L::object::Name);
            int written = name.Number > 0
                ? _snprintf_s(text + length, capacity - length, _TRUNCATE, "%s_%d%s", objects::NameText(name.Index), name.Number - 1, i ? "." : "")
                : _snprintf_s(text + length, capacity - length, _TRUNCATE, "%s%s", objects::NameText(name.Index), i ? "." : "");
            if (written < 0) break;
            length += static_cast<size_t>(written);
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        strcat_s(text, capacity, "<unreadable>");
    }
}

void WriteReport(FILE* file, EXCEPTION_POINTERS* exception) {
    CONTEXT* c = exception->ContextRecord;
    SYSTEMTIME now;
    GetLocalTime(&now);
    fprintf(file, "=== %04d-%02d-%02d %02d:%02d:%02d fault %08X at %p  EAX=%08X ECX=%08X EDX=%08X ESI=%08X EDI=%08X EBP=%08X ESP=%08X\n",
            now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond,
            static_cast<unsigned>(exception->ExceptionRecord->ExceptionCode), exception->ExceptionRecord->ExceptionAddress,
            static_cast<unsigned>(c->Eax), static_cast<unsigned>(c->Ecx), static_cast<unsigned>(c->Edx),
            static_cast<unsigned>(c->Esi), static_cast<unsigned>(c->Edi), static_cast<unsigned>(c->Ebp), static_cast<unsigned>(c->Esp));

    uintptr_t freed = 0;
    if (SafeRead(c->Ebp + 8, &freed)) fprintf(file, "freed pointer [ebp+8] = %08X\n", static_cast<unsigned>(freed));

    for (uintptr_t sp = c->Esp; sp < c->Esp + 0x200; sp += 16) {
        uintptr_t words[4] = {};
        for (int k = 0; k < 4; ++k) SafeRead(sp + 4 * k, &words[k]);
        fprintf(file, "  raw %08X: %08X %08X %08X %08X\n", static_cast<unsigned>(sp), static_cast<unsigned>(words[0]),
                static_cast<unsigned>(words[1]), static_cast<unsigned>(words[2]), static_cast<unsigned>(words[3]));
    }

    int objectCount = SnapshotObjects(g_objectSnapshot, static_cast<int>(sizeof g_objectSnapshot / sizeof g_objectSnapshot[0]));
    char description[512];
    for (uintptr_t sp = c->Esp; sp < c->Esp + 0x3000; sp += 4) {
        uintptr_t value;
        if (!SafeRead(sp, &value)) break;
        unsigned offset = static_cast<unsigned>(sp - c->Esp);
        if (std::bsearch(&value, g_objectSnapshot, objectCount, sizeof(uintptr_t), ComparePointers)) {
            DescribeObject(value, description, sizeof description);
            fprintf(file, "  [esp+%04X] %08X %s\n", offset, static_cast<unsigned>(value), description);
        } else if (value >= L::CodeStart && value < L::CodeEnd) {
            fprintf(file, "  [esp+%04X] %08X (code)\n", offset, static_cast<unsigned>(value));
        }
    }
}

LONG CALLBACK OnException(EXCEPTION_POINTERS* exception) {
    uintptr_t address = reinterpret_cast<uintptr_t>(exception->ExceptionRecord->ExceptionAddress);
    DWORD code = exception->ExceptionRecord->ExceptionCode;
    bool insideFree = address >= L::SmallPoolFreeStart && address < L::SmallPoolFreeEnd;
    bool fatalCode = code == EXCEPTION_ACCESS_VIOLATION || code == EXCEPTION_ILLEGAL_INSTRUCTION || code == HeapCorruption;
    if (!((insideFree && fatalCode) || code == EngineFatalError)) return EXCEPTION_CONTINUE_SEARCH;
    if (InterlockedExchange(&g_alreadyLogged, 1)) return EXCEPTION_CONTINUE_SEARCH;

    char path[MAX_PATH];
    GetModuleFileNameA(g_self, path, MAX_PATH);
    char* slash = std::strrchr(path, '\\');
    if (slash) strcpy_s(slash + 1, MAX_PATH - (slash + 1 - path), "crash_diag.txt");
    FILE* file = nullptr;
    fopen_s(&file, path, "a");
    if (!file) return EXCEPTION_CONTINUE_SEARCH;
    WriteReport(file, exception);
    fclose(file);
    return EXCEPTION_CONTINUE_SEARCH;  // the game's own crash handling still runs
}

}  // namespace

void Install(HMODULE self) {
    g_self = self;
    g_handler = AddVectoredExceptionHandler(1, OnException);
}

void Remove() {
    if (g_handler) RemoveVectoredExceptionHandler(g_handler);
    g_handler = nullptr;
}

}  // namespace dh::crash

#endif  // DH_DEBUG_COMMANDS
