// Debug build only: logs engine fatal errors and allocator faults to crash_diag.txt beside the DLL.
#pragma once
#include <windows.h>

namespace dh::crash {

void Install(HMODULE self);  // does nothing in a release build
void Remove();

}  // namespace dh::crash
