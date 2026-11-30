// Loading sound banks and events that the current level does not have.
// Everything here must run on the game thread.
#pragma once
#include <string>

namespace dh::sounds {

// Makes a sound event playable and pins it and its bank, so both stay until the game quits.
// Whatever is missing is created under the given paths. The bank's audio comes from "<bank name>.pck" in the game's
// files. A bank that is already loaded is not loaded again.
// Both paths are "Package.Name", and the package must be in memory.
bool Load(const std::string& bankPath, const std::string& eventPath, std::string& output);

}  // namespace dh::sounds
