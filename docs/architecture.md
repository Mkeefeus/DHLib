# Architecture

```text
Dishonored.exe (32-bit)
└─ DishonoredBridge.dll (C++): hooks, game-thread queue, engine calls
        │  named pipe \\.\pipe\DishonoredBridge, versioned protocol
Dishonored.Modding (C#): typed game actions and events
        │
Your mod: the rules (Dishonored.Tool, dhmod, is a command-line example)
```

## Rules for each layer

**Native bridge.** Holds only what must run inside the game process. It exposes generic engine operations: find an
object, read or write a property, call a function, construct an object, watch events. It has no knowledge of missions,
runes or chaos.

**Dishonored.Modding.** Turns those generic operations into named game actions, such as `DiscardLevelState` or
`SetStoryFlag`. Any Dishonored mod can use it. This is where game knowledge lives. It gives access and never changes
how the game behaves by itself: one-shot calls (start a mission, move the player, save, give) and observations. Nothing
in it runs a standing rule or decides on the caller's behalf.

**The mod.** Decides *when* to use those actions. All of its rules live there, including anything that
keeps running or changes default behavior: hiding checks, keeping inventory across replays, routing a mission's end to a
different hub, chaos per run, taking over game buttons.

A dependency only points downward in the diagram above. If a change would make a lower layer aware of a higher one, the
change belongs in the higher layer.

## Why C# runs outside the game

- A .NET runtime inside a 32-bit 2012 game adds a garbage collector and memory use to a process that is already tight.
- A crash or bug in the mod does not take the game down.
- The C# side can be rebuilt and restarted while the game keeps running.
- A mod can use any .NET library, such as a network client.

## What must stay in C++

Code that has to run synchronously on the game thread, or inside an engine call:

- the per-frame hook that runs queued commands;
- the `ProcessEvent` hook that observes script events;
- the pickup redirect, which must decide during a pickup whether to grant the item;
- save markers, which must find a story flag entry by name and read, check or change it in one step;
- memory layout, reflection and engine allocator calls.

## Threads inside the bridge

| Thread | Job |
|---|---|
| Game thread | Runs every command that touches the engine, once per frame, inside the `PostRender` hook |
| Pipe accept thread | Accepts client connections |
| One thread per client | Reads requests, waits for results, writes replies |
| Event pump | Sends queued game events to all connected clients |
| Watchdog | Re-applies the frame hook if the engine resets it, and performs the unload. It also runs when the hook failed, so a bridge that is not ready can still be unloaded |

Engine state is only touched on the game thread. Other threads hand it work through `GameThread::Run`.

## Loading

The bridge is loaded by `injector.exe`, from the repository root:

```powershell
.\native\build\injector.exe .\native\build\DishonoredBridge.Debug.dll
```

The bridge does not depend on how it was loaded, so a `dinput8.dll` proxy or another loader can start it later without
changes to the bridge.

It can be loaded while the game is still starting. It waits up to 60 seconds for the engine self-test to pass, then up to
60 seconds more for `PostRender` to become the engine's own script function before hooking it. The pipe opens only after
that, so until then clients see no bridge rather than one that is not ready. If either wait runs out, the bridge stays
loaded without hooks; `system.status` explains why and `system.unload` removes it.

## Release and debug builds

| Build | File | Contains |
|---|---|---|
| Release | `DishonoredBridge.dll` | Core commands only |
| Debug | `DishonoredBridge.Debug.dll` | Core commands, raw memory `debug.*` commands, crash diagnostics |

Raw memory commands such as `debug.poke` must never ship in a release build.

## Safety rules

- The bridge checks the exe timestamp and runs a layout self-test. If either fails, it does not hook the game.
- Commands run inside an exception guard, so a bad pointer fails the command instead of crashing the game.
- The pipe rejects remote clients. Unlike a localhost socket, a web page cannot reach it.
- Commands do not run on screens where the game does not render a frame through the hook, such as "Press any key".
  They return `TimedOut`. A timed-out batch may have partly run, so callers must re-check state before retrying.
  A timed-out batch is taken off the queue and cancelled, so its remaining commands never run later, after the screen
  closes. `system.ping` answers on the pipe thread with the frame count, so `DishonoredGame.IsDrawingFramesAsync` can
  tell that screen apart without waiting for a timeout (tested: False for the whole load and "Press any key" screen).
