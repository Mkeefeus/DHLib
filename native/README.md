# Native bridge

The small C++ DLL that runs inside `Dishonored.exe`. See [architecture](../docs/architecture.md) and
[protocol](../docs/protocol.md).

## Build

Needs Visual Studio with the C++ workload. If yours is not Visual Studio 18 Community in the default folder, change
`VSDIR` in `build.bat`. Commands run from the repository root.

```powershell
.\native\build.bat
```

Output in `build\`: `DishonoredBridge.dll` (release), `DishonoredBridge.Debug.dll` (debug commands included) and
`injector.exe`, which loads a DLL into the running game (`injector.exe [dll]`, default `DishonoredBridge.dll`).

## Test

Start the game, wait for the main menu, then:

```powershell
.\native\build\injector.exe .\native\build\DishonoredBridge.Debug.dll
python .\native\test\bridge_smoke.py
```

The smoke test unloads the bridge at the end.

## Source map

| File | Responsibility |
|---|---|
| `EngineLayout.h` | **Every build-specific address and offset.** Start here if the game updates |
| `EngineTypes.h` | Engine data shapes: `FName`, `TArray`, `FString` |
| `Objects` | Names, paths and object lookup |
| `Reflection` | Finding properties and functions, resolving `a[3].b` |
| `Values` | Converting property values to and from text |
| `Arrays` | Resizing and appending to engine arrays |
| `Allocator` | The engine's memory allocators |
| `SaveMarkers` | Finding, checking and changing markers in the player's story flags |
| `EngineCalls` | Calling script functions, console commands, constructing and pinning objects, adding names |
| `Sounds` | Loading sound banks and events the current level does not have |
| `Textures` | Creating textures while the game runs |
| `SelfTest` | Verifies the layout before the bridge hooks anything |
| `GameThread` | The per-frame hook and the queue of command batches |
| `EventHook` | The `ProcessEvent` hook that reports script events |
| `PickupRedirect` | Replaces what a marked pickup grants |
| `Commands` / `CoreCommands` | The command table and its handlers |
| `DebugCommands` / `CrashDiagnostics` | Debug build only |
| `Protocol` | Frame encoding and decoding |
| `PipeServer` | Named pipe, client threads, event delivery |
| `Main` | Startup and unload |
| `injector/` | The separate program that loads the DLL |

## Adding a command

1. Write a handler in `CoreCommands.cpp`: `static bool MyCommand(const Args& args, std::string& output)`.
   Return `true` on success. On failure, put the reason in `output` and return `false`.
2. Add one row to the table in `AddCoreCommands`.
3. Document it in [protocol.md](../docs/protocol.md).

Game-specific behavior does not belong here. Put it in the C# library unless it must run inside an engine call.
