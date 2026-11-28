#include "Protocol.h"

#include <cstring>

namespace dh::protocol {
namespace {

constexpr uint32_t FrameHeaderBytes = 5;  // type + requestId

class Writer {
public:
    void U8(uint8_t value) { bytes_.push_back(value); }
    void U32(uint32_t value) {
        for (int i = 0; i < 4; ++i) bytes_.push_back(static_cast<uint8_t>(value >> (8 * i)));
    }
    void String(const std::string& value) {
        U32(static_cast<uint32_t>(value.size()));
        bytes_.insert(bytes_.end(), value.begin(), value.end());
    }
    std::vector<uint8_t> Take() { return std::move(bytes_); }

private:
    std::vector<uint8_t> bytes_;
};

// Every read is bounds-checked, because the bytes come from another process.
class Reader {
public:
    explicit Reader(const std::vector<uint8_t>& bytes) : bytes_(bytes) {}

    bool U8(uint8_t& value) {
        if (Remaining() < 1) return false;
        value = bytes_[position_++];
        return true;
    }
    bool U32(uint32_t& value) {
        if (Remaining() < 4) return false;
        value = 0;
        for (int i = 0; i < 4; ++i) value |= static_cast<uint32_t>(bytes_[position_++]) << (8 * i);
        return true;
    }
    bool String(std::string& value) {
        uint32_t length;
        if (!U32(length) || length > Remaining()) return false;
        value.assign(reinterpret_cast<const char*>(bytes_.data()) + position_, length);
        position_ += length;
        return true;
    }
    size_t Remaining() const { return bytes_.size() - position_; }

private:
    const std::vector<uint8_t>& bytes_;
    size_t position_ = 0;
};

}  // namespace

std::vector<uint8_t> Encode(FrameType type, uint32_t requestId, const std::vector<uint8_t>& body) {
    Writer header;
    header.U32(FrameHeaderBytes + static_cast<uint32_t>(body.size()));
    header.U8(static_cast<uint8_t>(type));
    header.U32(requestId);
    std::vector<uint8_t> frame = header.Take();
    frame.insert(frame.end(), body.begin(), body.end());
    return frame;
}

bool DecodeHello(const std::vector<uint8_t>& body, uint32_t& clientVersion) {
    Reader reader(body);
    return reader.U32(clientVersion);
}

bool DecodeRequest(const std::vector<uint8_t>& body, Request& request) {
    Reader reader(body);
    uint8_t flags;
    uint32_t commandCount;
    if (!reader.U8(flags) || !reader.U32(commandCount)) return false;
    request.stopOnError = (flags & FlagStopOnError) != 0;

    // Each command takes at least 8 bytes, so a forged count cannot force a huge allocation.
    if (commandCount > reader.Remaining() / 8) return false;
    request.commands.resize(commandCount);
    for (Command& command : request.commands) {
        uint32_t fieldCount;
        if (!reader.U32(fieldCount) || fieldCount == 0 || fieldCount > reader.Remaining() / 4) return false;
        if (!reader.String(command.name)) return false;
        command.args.resize(fieldCount - 1);
        for (std::string& argument : command.args)
            if (!reader.String(argument)) return false;
    }
    return reader.Remaining() == 0;
}

std::vector<uint8_t> EncodeHelloReply(const std::string& gameBuild, const std::string& flavor, bool hookActive) {
    Writer writer;
    writer.U32(Version);
    writer.String(gameBuild);
    writer.String(flavor);
    writer.U8(hookActive ? 1 : 0);
    return writer.Take();
}

std::vector<uint8_t> EncodeResponse(const std::vector<CommandResult>& results) {
    Writer writer;
    writer.U32(static_cast<uint32_t>(results.size()));
    for (const CommandResult& result : results) {
        writer.U8(static_cast<uint8_t>(result.status));
        writer.String(result.output);
    }
    return writer.Take();
}

std::vector<uint8_t> EncodeEvent(const events::GameEvent& event) {
    Writer writer;
    writer.U32(event.droppedBefore);
    writer.String(event.className);
    writer.String(event.objectPath);
    writer.String(event.functionName);
    writer.String(event.detail);
    return writer.Take();
}

std::vector<uint8_t> EncodeError(const std::string& message) {
    Writer writer;
    writer.String(message);
    return writer.Take();
}

}  // namespace dh::protocol
