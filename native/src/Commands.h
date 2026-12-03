// The command table: what clients can ask the bridge to do.
#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace dh {

using Args = std::vector<std::string>;

// Returns true on success. On failure, output holds the reason.
using CommandHandler = bool (*)(const Args& args, std::string& output);

// Any = safe to run without waiting for a frame. GameWhenHooked = on the game thread while the bridge is hooked, and on
// the client's thread when it is not (nothing then runs on the game thread to race with).
enum class Thread { Game, Any, GameWhenHooked };

struct CommandInfo {
    const char* name;
    size_t minArgs;
    const char* usage;
    CommandHandler handler;
    Thread thread;
};

struct Command {
    std::string name;
    Args args;
};

enum class CommandStatus : uint8_t { Ok = 0, Failed = 1, Skipped = 2, TimedOut = 3 };

struct CommandResult {
    CommandStatus status = CommandStatus::Failed;
    std::string output;
};

const std::vector<CommandInfo>& AllCommands();
const CommandInfo* FindCommand(const std::string& name);

// Runs one command inside an exception guard, on the calling thread.
CommandResult ExecuteCommand(const Command& command);

// Runs a whole request, on the game thread when any command needs it.
std::vector<CommandResult> RunRequest(const std::vector<Command>& commands, bool stopOnError);

void AddCoreCommands(std::vector<CommandInfo>& table);
void AddDebugCommands(std::vector<CommandInfo>& table);  // adds nothing in a release build

}  // namespace dh
