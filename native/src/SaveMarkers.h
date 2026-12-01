// Markers that the game keeps in its saves. A marker is an extra entry in the player's story flag list, and its ID is
// the entry's GUID. Entries are found by name on every call, because their positions change when a save loads.
// Everything here must run on the game thread.
#pragma once
#include <string>
#include "EngineTypes.h"

namespace dh::markers {

// Names are the full "Package.Set" text. IDs are 32 hex digits, or "none" for a missing marker.
// All of these fail if the name has more than one entry.

// Returns the marker's ID, or "none".
bool Get(UObject* player, const std::string& name, std::string& output);

// Fails with "changed: <current ID>" if the marker does not have this ID. For "none", it also checks that Set can add
// the marker, which adds the name to the engine's name table.
bool Expect(UObject* player, const std::string& name, const std::string& id, std::string& output);

// Changes the marker's ID, and adds the marker if it is missing. "none" is not allowed.
bool Set(UObject* player, const std::string& name, const std::string& id, std::string& output);

}  // namespace dh::markers
