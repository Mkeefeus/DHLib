// Creating textures while the game runs.
// Everything here must run on the game thread.
#pragma once
#include <string>

namespace dh::textures {

// Creates and pins a texture, so it stays until the game quits. An existing texture is left as it is.
// The path is "Package.Name", and the package must be in memory. The pixels are hex text, four bytes each in the
// order blue, green, red, alpha, starting with the top row.
bool Create(const std::string& path, int width, int height, const std::string& pixels, std::string& output);

}  // namespace dh::textures
