// Lets a specific pickup show a display item instead of granting what it holds.
//
// Every pickup's interact handler calls its class's "give" virtual function. This module patches that vtable slot per
// class. Unmarked actors call the original. A marked actor skips the grant, shows a popup through the pawn's
// OnGivePickup, removes the display item again, and reports success so the game finishes the pickup normally.
//
// Every successful pickup through a hooked class is also published as a PickupCollected or PickupRedirected event.
//
// The decision happens inside the engine call, so marks must be set ahead of time.
#pragma once
#include <string>
#include "EngineTypes.h"

namespace dh::pickups {

// Patches the give function of a DishonoredGame pickup class.
bool HookClass(const std::string& className, std::string& report);

// The actor's next pickup shows giveAction instead of granting. removeAction may be null.
bool Mark(UObject* actor, UObject* giveAction, UObject* removeAction, std::string& output);

// Returns and clears the log of redirected pickups.
std::string TakeLog();

void UnhookAll();

}  // namespace dh::pickups
