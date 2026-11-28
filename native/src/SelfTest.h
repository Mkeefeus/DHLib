// Verifies the engine layout before the bridge hooks anything.
#pragma once
#include <string>

namespace dh::selftest {

// Runs all checks inside an exception guard. Returns true only if every check passed.
bool Run(std::string& report);

// The most recent startup report, for system.status.
std::string LastReport();
void SetLastReport(const std::string& report);

}  // namespace dh::selftest
