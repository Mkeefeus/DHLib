// A list of rectangles and text that the bridge draws on the game's canvas every frame.
// It knows nothing about what it shows: menus and messages are built by clients. Game thread only.
#pragma once
#include <string>
#include "Commands.h"

namespace dh::overlay {

// Replaces everything on screen. Positions and sizes are fractions of the screen (0 to 1), so they fit any resolution.
//   rect|x|y|width|height|RRGGBBAA
//   text|x|y|scale|RRGGBBAA|font|the text
//   image|x|y|width|height|RRGGBBAA|texture|u|v|uWidth|vHeight   (u, v and their sizes are fractions of the texture)
// Text scale 1 is the font's own size at 1080p. Font is an object path, or "-" for the default.
bool Set(const Args& elements, std::string& output);

void Clear();

// Makes the overlay disappear unless called again within this time, so a client that dies leaves nothing on screen.
// 0 turns it off. With releaseControls set, one level of the player's ignored move and look input is also given back
// when the time runs out.
void Hold(unsigned long milliseconds, bool releaseControls);

// How many elements are shown, how many frames were drawn, the screen size and the last error.
std::string Status();

// Draws the list. Call from the PostRender hook with its script frame, after the game's own PostRender has run.
void DrawFrame(void* scriptFrame);

}  // namespace dh::overlay
