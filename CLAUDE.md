# DHLib

A modding library for Dishonored (2012), Steam build 8335061, 32-bit. `native/` is a C++ DLL that runs inside the game,
`Dishonored.Modding/` is the C# library that talks to it over a named pipe, and `Dishonored.Tool/` is its command-line
front end (`dhmod`). Read [docs/architecture.md](docs/architecture.md) before changing how the layers divide work.

## The design rule

**The library gives access to the game and does not change how it behaves by itself.** Add one-shot calls (start, move,
give, save) and observations (events, state reads). Anything that keeps running or decides on the caller's behalf, such
as hiding pickups, keeping inventory across a replay or routing the player somewhere, belongs in the mod that uses the
library. An optional skip is fine when the caller has to ask for it.

- Dependencies point one way: mod → library → bridge. A lower layer never learns about a higher one.
- The bridge only holds what must run inside the game process. Game knowledge belongs in the C# library.
- The library knows nothing about any particular mod, including randomizers.

## Build

Run from the repository root.

```powershell
.\native\build.bat                      # release and debug DLLs, and injector.exe, in native\build
dotnet build DHLib.slnx -c Release
```

- Every public C# member needs an XML doc comment. A missing one (CS1591) fails the build.
- A running `dhmod.exe` or a loaded bridge DLL locks its file. Unload the bridge with
  `dotnet run --project Dishonored.Tool -- raw system.unload`. Do not end processes you did not start.
- `native/build.bat` expects Visual Studio 18 Community in its default folder (`VSDIR`).

## Testing

There are no offline tests. `native/test/bridge_smoke.py` needs the game running with the debug bridge loaded, and it
unloads the bridge at the end. A successful build does not show that a call works. Say which calls have been tried in the
game, and do not describe untested ones as working.

## Changing things

- **New bridge command:** handler and table row in `native/src/CoreCommands.cpp`, then document it in
  `docs/protocol.md`. Add a typed action in the library, a `dhmod` command if useful, and update the library README.
- **Addresses and offsets** live only in `native/src/EngineLayout.h`.
- Commands that touch the engine run on the game thread. See the thread table in the architecture document.
- Raw memory `debug.*` commands stay in the debug build.

## Game safety

These calls change a running game and its saves. Mistakes can soft-lock it or damage a save.

- Ask before changing the state of someone's game, and have them back up their saves first.
- Do not run the console command `ce ChangeLvl_*`. Only fire Kismet nodes that cannot start a level change at the wrong
  time. Use the library's own mission start calls instead.
- Dialogue history left from an earlier play causes black screens and soft-locks in replays. Hide it with
  `game.Dialogue`.
- Story flags are changed in place. Rewriting the whole array empties every entry.
- A save load rolls back changes and restores level objects.
- A timed-out command may have partly run. Re-read the state before retrying.

## Repository hygiene

This repository is public.

- No game files, game text, decompiled scripts, saves or memory dumps.
- No personal paths, names, account IDs or credentials. Use paths relative to the repository root.
- Commit or push only when asked.
