// Loading package files that the current level did not load.
// Everything here must run on the game thread.
#pragma once
#include <string>

namespace dh::packages {

// Loads a package file from the game's cooked folder with the engine's own LoadPackage, as the game does for the
// seek-free packages its inventory needs. The name is the file name without ".upk", such as "Blueprints_twk_Abst_SF".
// Objects that nothing references stay only until the next garbage collection, so use them in the same frame.
bool Load(const std::string& name, std::string& output);

}  // namespace dh::packages
