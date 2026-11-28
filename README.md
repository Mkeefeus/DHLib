# DHLib

A modding library for Dishonored (2012), Steam build 8335061 (32-bit). A C# program outside the game reads and changes
the running game through a small DLL inside it.

The library gives access to the game and does not change how it behaves by itself. Rules belong to the mod built on it.

| Part | Folder | Language |
|---|---|---|
| Native bridge: the DLL that runs inside the game, and its injector | [`native/`](native/README.md) | C++ |
| Library: typed game actions and events | [`Dishonored.Modding/`](Dishonored.Modding/README.md) | C# |
| `dhmod`: a command-line tool for the library | `Dishonored.Tool/` | C# |

Documentation: [architecture](docs/architecture.md) and [bridge protocol](docs/protocol.md).

## Requirements

- Windows, with Dishonored (2012) from Steam, build 8335061. The bridge checks the game's executable and does not hook
  a build it does not know.
- .NET 10 SDK.
- Visual Studio with the C++ workload, to build the native bridge.

## Quick start

From the repository root:

```powershell
.\native\build.bat
dotnet build DHLib.slnx -c Release
```

Start the game, wait for the main menu, then:

```powershell
.\native\build\injector.exe .\native\build\DishonoredBridge.dll
dotnet run --project Dishonored.Tool -c Release -- ping
```

The library changes the memory and saves of a running game. **Back up your saves first.**

## Status

Work in progress. The API may change. Not every call has been tested in the game.

## License

[MIT](LICENSE).

This project is not affiliated with or endorsed by Arkane Studios or Bethesda Softworks. Dishonored is a trademark of
its owners. You need your own copy of the game, and no game files are included here.
