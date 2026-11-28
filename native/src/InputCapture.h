// Lets a client take keys away from the game for a moment, for example while a menu is open.
// A capture is a lease: it ends by itself unless renewed, so a client that dies cannot leave the keyboard dead.
#pragma once
#include <string>
#include "Commands.h"

namespace dh::input {

// keys: "none", "all", or virtual-key codes in hex, such as "4D" for M. Captured presses are reported as bridge events
// (class "Input", function "KeyPressed", detail "<code>|<1 if auto-repeat>") and do not reach the game. Releases are reported
// as "KeyReleased" and always reach the game, so a key held when a capture starts does not stay stuck down.
// "all" also keeps mouse button presses and the wheel from the game.
bool Capture(const Args& keys, std::string& output);

// Sends a key to the game past the capture, for example to pass on a tap that turned out not to be a hold.
bool Send(const std::string& key, bool down, std::string& output);

// Restores the game's window procedure.
void Remove();

}  // namespace dh::input
