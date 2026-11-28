#define WIN32_LEAN_AND_MEAN
#include "SelfTest.h"

#include <windows.h>

#include <mutex>
#include <sstream>

#include "EngineLayout.h"
#include "Objects.h"
#include "Reflection.h"

namespace dh::selftest {
namespace {

namespace L = dh::layout;

std::mutex g_reportMutex;
std::string g_lastReport = "(not run)";

bool RunChecks(std::string& report) {
    std::ostringstream text;
    bool allPassed = true;
    auto check = [&](bool passed, const std::string& what) {
        text << (passed ? "ok   " : "FAIL ") << what << "\n";
        allPassed = allPassed && passed;
    };

    check(std::string(objects::NameText(0)) == "None", "GNames[0] == None");
    TArray<UObject*>* table = objects::All();
    check(table->Num > 1000, "GObjects.Num = " + std::to_string(table->Num));

    int wrongIndex = 0;
    for (int i = 0; i < table->Num; i += 997)
        if (table->Data[i] && ReadField<int>(table->Data[i], L::object::Index) != i) ++wrongIndex;
    check(wrongIndex == 0, "UObject.Index self-check");

    UObject* vector = objects::Find("Core.Object.Vector");
    check(vector != nullptr, "found Core.Object.Vector");
    if (vector) {
        UObject* x = reflection::FindProperty(vector, "X");
        UObject* z = reflection::FindProperty(vector, "Z");
        check(x && z && ReadField<int>(x, L::property::Offset) == 0 && ReadField<int>(z, L::property::Offset) == 8,
              "Vector X/Z offsets 0/8");
        check(ReadField<int>(vector, L::structure::PropertySize) == 12, "Vector PropertySize 12");
    }

    UObject* consoleCommand = objects::Find("Engine.PlayerController.ConsoleCommand");
    if (!consoleCommand) consoleCommand = objects::Find("Engine.Actor.ConsoleCommand");
    check(consoleCommand != nullptr, "found ConsoleCommand UFunction");
    if (consoleCommand) {
        int parmsSize = ReadField<uint16_t>(consoleCommand, L::function::ParmsSize);
        int returnOffset = ReadField<uint16_t>(consoleCommand, L::function::ReturnOffset);
        check(parmsSize == 28 && returnOffset == 16, "ConsoleCommand ParmsSize/RetOffset = " + std::to_string(parmsSize) +
                                                         "/" + std::to_string(returnOffset) + " (expect 28/16)");
    }

    check(objects::Find("DishonoredGame.DishonoredViewportClient.PostRender") != nullptr,
          "found DishonoredViewportClient.PostRender");

    text << (allPassed ? "ALL OK" : "LAYOUT CHECK FAILED") << "\n";
    report = text.str();
    return allPassed;
}

bool GuardedRun(std::string& report, bool& passed) {
    __try {
        passed = RunChecks(report);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

}  // namespace

bool Run(std::string& report) {
    bool passed = false;
    if (!GuardedRun(report, passed)) {
        report += "FAIL exception during layout checks\n";
        return false;
    }
    return passed;
}

std::string LastReport() {
    std::lock_guard<std::mutex> lock(g_reportMutex);
    return g_lastReport;
}

void SetLastReport(const std::string& report) {
    std::lock_guard<std::mutex> lock(g_reportMutex);
    g_lastReport = report;
}

}  // namespace dh::selftest
