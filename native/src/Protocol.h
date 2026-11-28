// Encoding and decoding of protocol frames. The format is documented in docs/protocol.md.
#pragma once
#include <cstdint>
#include <string>
#include <vector>
#include "Commands.h"
#include "EventHook.h"

namespace dh::protocol {

inline constexpr uint32_t Version = 1;
inline constexpr uint32_t MaxFrameBytes = 16 * 1024 * 1024;
inline constexpr uint8_t FlagStopOnError = 0x01;

enum class FrameType : uint8_t { Hello = 1, HelloReply = 2, Request = 3, Response = 4, Event = 5, Error = 6 };

struct Frame {
    FrameType type = FrameType::Error;
    uint32_t requestId = 0;
    std::vector<uint8_t> body;
};

struct Request {
    bool stopOnError = false;
    std::vector<Command> commands;
};

// Returns the frame as bytes, including its length prefix.
std::vector<uint8_t> Encode(FrameType type, uint32_t requestId, const std::vector<uint8_t>& body);

bool DecodeHello(const std::vector<uint8_t>& body, uint32_t& clientVersion);
bool DecodeRequest(const std::vector<uint8_t>& body, Request& request);

std::vector<uint8_t> EncodeHelloReply(const std::string& gameBuild, const std::string& flavor, bool hookActive);
std::vector<uint8_t> EncodeResponse(const std::vector<CommandResult>& results);
std::vector<uint8_t> EncodeEvent(const events::GameEvent& event);
std::vector<uint8_t> EncodeError(const std::string& message);

}  // namespace dh::protocol
