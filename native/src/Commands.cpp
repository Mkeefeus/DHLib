#define WIN32_LEAN_AND_MEAN
#include "Commands.h"

#include <windows.h>

#include "GameThread.h"

namespace dh {
namespace {

// Kept free of C++ objects that need unwinding, as __try requires.
bool GuardedCall(CommandHandler handler, const Args& args, std::string& output, bool& succeeded) {
    __try {
        succeeded = handler(args, output);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool NeedsGameThread(const std::vector<Command>& commands) {
    for (const Command& command : commands) {
        const CommandInfo* info = FindCommand(command.name);
        if (!info) continue;
        if (info->thread == Thread::Game) return true;
        if (info->thread == Thread::GameWhenHooked && GameThread::IsActive()) return true;
    }
    return false;
}

}  // namespace

const std::vector<CommandInfo>& AllCommands() {
    static const std::vector<CommandInfo> table = [] {
        std::vector<CommandInfo> commands;
        AddCoreCommands(commands);
        AddDebugCommands(commands);
        return commands;
    }();
    return table;
}

const CommandInfo* FindCommand(const std::string& name) {
    for (const CommandInfo& info : AllCommands())
        if (name == info.name) return &info;
    return nullptr;
}

CommandResult ExecuteCommand(const Command& command) {
    CommandResult result;
    const CommandInfo* info = FindCommand(command.name);
    if (!info) {
        result.output = "unknown command: " + command.name;
        return result;
    }
    if (command.args.size() < info->minArgs) {
        result.output = std::string("usage: ") + info->name + " " + info->usage;
        return result;
    }
    bool succeeded = false;
    if (!GuardedCall(info->handler, command.args, result.output, succeeded)) {
        result.output = "exception while executing (bad pointer or engine state)";
        return result;
    }
    result.status = succeeded ? CommandStatus::Ok : CommandStatus::Failed;
    return result;
}

std::vector<CommandResult> RunRequest(const std::vector<Command>& commands, bool stopOnError) {
    if (NeedsGameThread(commands)) return GameThread::Run(commands, stopOnError);

    std::vector<CommandResult> results;
    results.reserve(commands.size());
    bool stopped = false;
    for (const Command& command : commands) {
        if (stopped) {
            results.push_back({ CommandStatus::Skipped, "skipped: an earlier command failed" });
            continue;
        }
        results.push_back(ExecuteCommand(command));
        stopped = stopOnError && results.back().status != CommandStatus::Ok;
    }
    return results;
}

}  // namespace dh
