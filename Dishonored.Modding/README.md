# Dishonored.Modding

A C# library for controlling Dishonored (2012, Steam build 8335061) from a separate program. It talks to the
[native bridge](../native/README.md) and knows nothing about the mods built on it.

**The rule:** the library gives access to the game and never changes how it behaves by itself. It has things to call once
(start a mission, move the player, give an item, save) and things to observe (pickups, notes, flags, completions). Rules
that keep running or decide what should happen, such as hiding checks, keeping inventory across a replay, returning to a
particular hub, or judging chaos per mission, belong to the mod.

## Quick start

Start the game, inject the bridge, then:

```csharp
using Dishonored.Modding;

await using var game = await DishonoredGame.ConnectAsync();

// Story flags
bool? ready = await game.StoryFlags.GetAsync("SF_Overseer", "Ovrsr_BoatmanReady");
await game.StoryFlags.SetAsync("SF_Overseer", "Ovrsr_BoatmanReady", false);

// Pickups
var coin = PickupId.Parse("L_Bridge_Part1a_Script.DisAbstractItemPickup_43");
PickupState state = await game.Pickups.GetStateAsync(coin);
await game.Pickups.DestroyAsync([coin]);

// Level state: forget a level's saved state so it is fresh next time it loads
await game.LevelStates.DiscardAsync("L_TowerRtrn_Int_P", "L_TowerRtrn_Yard_P");
```

## Replaying a mission

```csharp
// After the last save load, from the hub:
var report = await game.Missions.StartAsync(Mission.Boyle);
await game.Missions.WaitUntilLoadedAsync(Mission.Boyle);

// Objectives the mission adds later stay hidden until revealed, so keep this running during the mission:
using var missionOver = new CancellationTokenSource();
var reveal = game.Objectives.KeepRevealedAsync(Mission.Boyle, missionOver.Token);
```

`StartAsync` runs `ResetAsync` (hides the mission's dialogue history, clears its own story flags, resets its objectives,
discards stale level state) and fires the game's own start event. It supports Missions 0 to 8. After abandoning a mission
partway, pass `new MissionStartOptions { LevelReset = MissionLevelReset.Full }`. `ResetAsync` on its own makes a mission
fresh without starting it, for example before the player talks to Samuel.

The mission's own scripts run as they always do: the Prison and the Flooded District take the player's gear. Keeping it is
the mod's choice: `Inventory.BackupAndClearAsync()` before the start and `Inventory.RestoreFromBackupAsync()` after, plus
`Missions.RestorePrisonHudAsync()` for the HUD and hand mark the Prison hides.

`StartOutsiderDreamAsync` and `WaitUntilOutsiderDreamLoadedAsync` replay the Outsider dream. It ends where it always
does, in the first hub bedroom, and gives its rune again.

Optional skips, each a call the mod chooses to make: `MissionStartOptions.SkipIntro` (Flooded District),
`SkipPrisonInterrogationAsync`, `SkipFloodedIntroAsync`, and `SetOutsiderDreamSkippedAsync` (the first hub bed wakes the
player without the dream; call it after every load). The dream skip gives nothing the dream gives:
`Grants.GiveHeartAsync()`, `Player.ShowHudAsync()` (mana bar) and `Player.SetHandMarkAsync(true)` are separate calls.

Where a mission ends up is the game's: each mission travels to its normal next hub visit, and Mission 8 plays the ending.
Changing that (back to the bed, to the visit the player left from) is replay policy and belongs to the mod. If the player is already in the mission's first level, `WaitUntilLoadedAsync` returns early.

Hub levels keep removed pickups across replays. `game.LevelStates.DiscardAllAsync()` inside a mission brings them back, but
it also restores everything the player already took.

## Pieces for replay systems

What a mod needs to replay a mission from the hub and come back. Each is a one-shot call or a wait the mod asks for; when
to use them, and what the player keeps, is the mod's.

```csharp
// Which hub visit the player is in. Read it before starting a mission: the start changes the flags it reads.
HubVisit? visit = await game.Hub.ReadVisitAsync();   // Number 1-7, After, IsSleepPart, MainLevel, ScriptLevel

// The player's whole state, and making the player match one later (no popups, never takes powers or gear away).
PlayerSnapshot hub = await game.Snapshots.ReadAsync();
IReadOnlyList<string> failed = await game.Snapshots.ApplyAsync(target);
SnapshotDifferences left = PlayerSnapshots.Compare(target, await game.Snapshots.ReadAsync());

// The end screen: hold the travel after it, so closing it leaves the player in the mission (a load undoes the hold).
await game.EndScreen.WaitForCloseAsync(Mission.Boyle, holdTravel: true, cancellation);
bool alreadyClosed = await game.EndScreen.HasShownAndClosedAsync(Mission.Boyle);
EndScreenState screen = await game.EndScreen.ReadAsync();
await game.EndScreen.CloseAsync();

// Block REPLAY MISSION (its overwrite warning) or CONTINUE, and get the click instead.
game.EndScreen.ReplayMissionBlocked += mission => { /* start your own replay */ };
await game.EndScreen.BlockButtonsAsync(EndScreenButtons.ReplayMission);
await game.EndScreen.RunGameContinueAsync();   // what CONTINUE does, also while blocked

// Saves that the game may refuse or ignore for a while.
string? file = await game.Saves.SaveWhenAllowedAsync(99, stillWanted: () => /* same game as before? */ Task.FromResult(true));
bool ready = await game.Saves.LoadAndWaitAsync(99, new LoadWaitOptions
{
    WaitFor = LoadReadiness.Control,
    HasLoaded = async () => await marker.ReadAsync() == returnPointMarker,   // a better sign than map and game time
});

// Gear the mission scripts take.
await game.Inventory.BackupAndClearAsMission6Async();   // the travel to Mission 6's own strip
bool adrenaline = await game.Player.IsAdrenalineEnabledAsync();   // the Prison turns it off; the backup does not hold it
await game.Player.SetAdrenalineEnabledAsync(adrenaline);

// A custom action on a usable object, such as a bed: find it, change its prompt, see what the player looks at.
var beds = await game.Usables.FindAsync("Hub_Twk.mattress_01_twk");
UsablePrompt before = await game.Usables.ReadPromptAsync("Hub_Twk.mattress_01_twk");
await game.Usables.SetPromptAsync("Hub_Twk.mattress_01_twk", new UsablePrompt("Bed", "Hold `GBA_Use` Travel"));
await game.Usables.SetEnabledAsync(new Dictionary<string, bool> { [beds[0].Actor] = true });
PlayerView? view = await game.Player.ReadViewAsync();   // Map, IsFree, X/Y/Z, CrosshairActor
```

- `LoadAndWaitAsync` asks for the load again only while the game keeps drawing frames and nothing shows a load: the game
  ignores a load asked for while it changes maps or just after the end screen closes.
- `SaveWhenAllowedAsync` retries while the game refuses saves: during its own autosave, and in some scenes where the player
  already has control (Mission 1's boat ride, for most of a minute).
- A usable object's prompt belongs to its tweak, shared by every object of that kind. Changes live in memory, but a level
  save writes the enabled state, so put back what the game had before the player can save or travel. With
  `game.Input.CaptureAsync(GameKeys.F)` and `TapAsync` a mod can tell a hold from a tap and pass the tap on.
- `ApplyAsync` gives what the target has and the player lacks, then sets every count and quantity to the target's. Many
  mission notes cannot be given outside their mission; those come back as failures and in `SnapshotDifferences.Items`.
- Tried in the game (2026-12-04): `ReadVisitAsync`, `Snapshots.ReadAsync` and `Compare`, `ReadViewAsync`,
  `EndScreen.ReadAsync`, `Usables.FindAsync`, `ReadEnabledAsync`, `ReadPromptAsync`, `IsAdrenalineEnabledAsync`. Not run
  from the library yet: the end screen hold, wait and button block, `ApplyAsync`, `SaveWhenAllowedAsync`, the Mission 6
  strip and the prompt and enabled changes (each worked in game as code in a test tool), the adrenaline change, the toggle
  watch, and `LoadAndWaitAsync`, whose load detection is new.

## The player, saves and scripts

```csharp
string map = await game.Player.CurrentMapAsync();
PlayerPlacement? here = await game.Player.ReadPlacementAsync();
await game.Player.TeleportAsync(new PlayerPlacement(-1418, -812, 1425, 0, 5120, 0));
bool canMove = await game.Player.HasControlAsync();   // no cutscene, not faded out
bool running = await game.IsDrawingFramesAsync();     // false while loading or on "Press any key"

// Test helpers: both are toggles in the game, so these only send them when needed, then read the state back.
// A load clears both.
await game.Player.SetGodModeAsync(true);       // God
await game.Player.SetWorldFrozenAsync(true);   // PlayersOnly: NPCs, physics and scripts stop

string? file = await game.Saves.SaveAsync(99);   // waits for the file
await game.Saves.LoadAsync(99);                  // returns at once; the load follows

await game.Sequences.FireInputAsync($"{GamePaths.MainSequence}.fromBoyle_toHub.SeqAct_ActivateRemoteEvent_4");
```

`GamePaths` has the paths of the objects that always exist (player, controller, world info, main sequence) for raw
bridge calls. Only fire Kismet nodes that lead nowhere dangerous: a level change at the wrong time can soft-lock the game.

## Inventory

```csharp
PlayerInventory carried = await game.Inventory.ReadAsync();
Console.WriteLine($"{carried.Coins} coins, {carried.Runes} runes");

// The game's own backups. Upgrades have a separate one:
bool gearHeld = await game.Inventory.HasBackupAsync();
bool upgradesHeld = await game.Inventory.HasUpgradeBackupAsync();

// Make and restore the gear backup, as Mission 6 does:
await game.Inventory.BackupAndClearAsync();
bool restored = await game.Inventory.RestoreFromBackupAsync();

// Match counts to an earlier read (coins, runes, elixirs, ammo, item quantities). Returns what the player lacks entirely:
var (missingItems, missingKeys) = await game.Inventory.SetCountsAsync(earlier);
```

## Giving items

```csharp
await game.Grants.GiveCoinsAsync(100);
await game.Grants.GiveRunesAsync(1);
await game.Grants.GivePowerAsync(Power.DarkVision, 1);
await game.Grants.GiveUpgradeAsync("SilentRunning");
await game.Grants.GiveRandomBoneCharmAsync();
await game.Grants.GiveRandomBoneCharmAsync(includeFixed: true);  // may also draw a fixed charm, not yet tried
await game.Grants.GiveAmmoAsync(AmmoType.Bolt, 5);
await game.Grants.GiveElixirAsync(ElixirType.Mana, 1);
await game.Grants.GiveWeaponAsync(Weapon.SpringRazor);
await game.Grants.GiveKeyAsync("Piero's Workshop Key");
await game.Grants.GiveCoinsAsync(100, showPopup: false);  // silently
```

Coins, runes, ammo, elixirs, bone charms and keys show the pickup popup with their icon and sound. Pass
`showPopup: false` to give them silently, such as when restoring an inventory or showing your own popup. Of these
popups, only the coin and rune combinations have been seen in the game, and not yet through these calls.

The game's own key handler always shows the game's key notification, so a silent key grant writes the key ring entry
directly instead, with the display name from the game's `RPG.DisKeyNames` text. In the game, that showed no
notification and listed the key with its proper name. Whether a door accepts a key added this way has not been tried. A
key name the game has no text for shows as `?INT?RPG.DisKeyNames.<name>?`, either way.

- A save load rolls back grants, so the caller must keep its own record and top up after each load. [Save markers](#save-markers) help with this.
- Abstract items stack: giving a blueprint twice leaves a quantity of 2, so grant one-time items only once.
- `GiveItemAsync` needs the item's object in memory, and levels only load what they use. In the game, the seven
  blueprints were loaded in the hub, Mission 1 and Mission 6, but the rewire tool was not loaded in Mission 6, where the
  grant failed with `object not found`. Pass `loadPackage: true` to load the item's standalone package file
  (`Blueprints_twk_Abst_SF` for both) in the same frame first; that gave the rewire tool in Mission 6. See
  [Packages](#packages).
- Giving items while `Inventory.HasBackupAsync()` or `Inventory.HasUpgradeBackupAsync()` is true works. In one game test,
  coins, runes, both elixirs, bolts, a power, a charm, a key, an upgrade and a weapon given while both backups were held
  were all kept when the game's restore ran. The restore adds the backup to what the player has, and does not replace it.
  Until the restore, the player carries only what was given. Both flags read true while the backup was held.
- In the same tests, a weapon given with `GiveWeaponAsync` (the grenade) was not taken by a later backup, while the
  player's other gear was. The cause is not known.

## Save markers

A save marker is an ID that the game keeps in its saves. Loading a save brings back the ID it was saved with, so a mod can
use it to look up which items that save already has.

```csharp
SaveMarker marker = game.SaveMarkers.Get("SF_MyMod");   // a name only your mod uses
Guid? current = await marker.ReadAsync();               // null if there is no marker
Guid next = Guid.NewGuid();

await game.Grants.GiveCoinsAsync(50, marker: marker.Change(current, next));
// or, without a grant:
await marker.ChangeAsync(current, next);
```

- A grant with a marker checks the marker, gives the item and changes the marker, all in one frame.
- If the marker does not have the expected ID, usually because a save was loaded, nothing is given and the call throws
  `SaveMarkerChangedException`.
- After any other exception, read the marker before retrying. The new ID means the grant ran. The old ID usually means it
  did not, but a call that failed partway can give the item without changing the marker.
- `GiveBoneCharmAsync` does not check or change the marker when it returns false.
- A change only reaches a save file when the game next saves. What an ID means is up to the mod.

Tried in the game, in one hub map: adding and changing a marker, on its own and with coins, a rune, ammo, and a new and an
upgraded bone charm. Nothing was given and the marker stayed the same when the marker had another ID (tried with coins, a
rune, and a new and an upgraded bone charm), when an item did not exist, and when the cheat manager was missing. An
elixir, a power and an upgrade have also been given with a marker, in the opening (below). The other grants have not been
tried with a marker. Neither has putting the charm pool back after a failed upgrade.

A marker added with `ChangeAsync` was kept by a quicksave, by travel from the hub to Mission 1 and by the autosave on
arrival. Both saves brought it back after a save without it was loaded. An earlier test wrote the same story flag entry
one field at a time. Manual saves kept that marker, including after a game restart.

A new game started with no marker, even after playing with one. A marker added in the opening was kept on arrival in the
prison. Replaying the prison or Mission 1 from the game's main menu brought back the marker that run started with.

Coins, runes, bolts, a health elixir, a bone charm, a passive power (Vitality) and an upgrade (Silent Running) were also
given in the opening, each with a marker change. They were all still there in the prison, and after replaying it from the
main menu. This only checked that the player had them, not that they work. Weapons and other ammo have not been tried in
the opening. The prison's script removes the sword, crossbow and pistol and changes ammo without making a gear backup, so
`Inventory.HasBackupAsync()` does not show this.

In the same run, the marker, charm, power and upgrade were also there at the end of the sewers, on arrival in the first hub
and after the Outsider dream. The dream left the marker, charm, power and coins alone. It moved weapons, ammo, health
elixirs and runes into the gear backup, and upgrades into their own backup. After waking, all of them were back and both
backups were empty. Runes went from 3 before the dream to 4 after it, which fits the restore adding to the rune picked up
in the dream, but this is not confirmed. The new autosaves during and after the dream had the marker, but have not been
loaded.

After a death, the game loads an earlier save, which may not have the latest marker or items. Read the marker again after
every load.

Other trips and replays (including `Missions.StartAsync`), and Mission 6, where the player loses their gear, have not been
tried.

## Events and chaos

```csharp
await game.Events.StartAsync();
await foreach (PickupCollected taken in game.Events.Pickups.ReadAllAsync())
    Console.WriteLine($"{taken.Pickup} ({taken.Tweak})");

ChaosStatus chaos = await game.Chaos.ReadAsync();
bool high = Chaos.IsHighOnEndScreen(missionNumber: 3, chaos.Level);
```

`PickupCollected` fires when the player takes a pickup. It does not fire when a script removes one or a save load restores
a level. A book (which stays in the world) is not reported here, because the game gives nothing; see Notes below. A letter is reported here once the game takes it into the journal. A script-spawned
pickup has a new name on every load, so identify it by `Tweak` and `Position`.

## Mission completion and story flags

```csharp
game.Monitor.Start();

await foreach (MissionCompleted done in game.Monitor.Completions.ReadAllAsync())
    Console.WriteLine($"Mission {done.MissionNumber}: {done.Stats}");

await foreach (StoryFlagRaised flag in game.Monitor.FlagsRaised.ReadAllAsync())
    Console.WriteLine($"{flag.FlagSet}.{flag.Flag}");
```

- `Monitor.Ticked` hands every look (about twice a second) to the mod as a `MonitorTick`: the story flags before and now,
  whether a save loaded, the map, whether the end screen is open, and any completion. Build rules on it.
- Chaos is the game's running total. Judging it per mission run is a mod rule, which can be built on `Ticked`.
- A save load is never reported as a flag turning on.
- Flags can rise again on a replay, so keep your own record of what you have already handled.

## Notes

```csharp
await game.Notes.StartAsync();
await foreach (NoteRead read in game.Notes.Reads.ReadAllAsync())
    Console.WriteLine($"{read.Kind}: {read.Name}");   // Letter, Book or Audiograph
```

- **Letters** (written notes) are taken into the journal after the reading screen closes. They are also reported in
  `game.Events.Pickups` at that moment, which the game's own give function does not do.
- **Books, ledgers, plaques and maps** stay in the world, so they never reach `Pickups`. Only `Notes.Reads` sees them.
- **Audiographs** are played from a player object. They are detected by polling its playing flag.
- Every read is reported, first or repeat, so keep your own record of what you have already handled. A read from the
  journal is not reported.
- How it works: the bridge raises `PickupUsed` each time a pickup's give function runs, with `|given=0` or `|given=1`
  at the end of the detail ([protocol](../docs/protocol.md)). The reading screen opens from inside that call.

## Main menu Missions

```csharp
await game.MainMenu.StartAsync();
game.MainMenu.MissionListShown += () => { /* lock now, retrying until the items exist */ };
int locked = await game.MainMenu.LockMissionListAsync();       // every mission shows locked; Enter and clicks fail
game.MainMenu.MainScreenShown += () => { /* lock again once the new buttons exist */ };
bool greyed = await game.MainMenu.LockMissionsButtonAsync();   // or grey out the Missions button itself

game.MainMenu.MissionSelectBlocked += () => { /* tell the player why nothing happened */ };
await game.MainMenu.BlockMissionSelectAsync();   // clicking a mission inside the list does nothing
await game.MainMenu.AllowMissionSelectAsync();   // back to normal
```

- Both locks use the menu's own locked state, so missions and the button look and act like any locked entry.
- The list builds its items again on every open and tab switch: lock again after `MissionListShown`, retrying until it
  returns more than 0. The lock is three batched calls and lands within a few frames, so the unlocked list is not seen.
- The menu builds its buttons again each time the main screen opens, which undoes it: lock again after `MainScreenShown`, retrying until it
  returns true. It returns false while a submenu is open or no main menu is showing.
- The mission select block makes the game skip the click handler, so no confirmation box appears and nothing loads. The
  event does not say which mission. The block lives in the bridge: it lasts through loads and after the client
  disconnects, until it is turned back on or the bridge unloads. Turning it back on removes every bridge watch on the
  main menu class (the `MainScreenShown` and `MissionListShown` watches are put back).

## Shops

```csharp
var entries = await game.Shop.ReadEntriesAsync(Shop.Piero);          // while the hub is loaded

// An upgrade with no effect, with the same path every session:
string standIn = await game.Shop.CreateStandInAsync(10034, "Mario's Power Star");
await game.Shop.SetItemAsync(Shop.Piero, 34, standIn);
await game.Shop.SetTextAsync(Shop.Piero, 34, "Mario's Power Star", "An item for Player2.");

await game.Shop.StartAsync();
game.Shop.BuyClicked += () => { /* then look at the owned upgrades */ };
bool bought = (await game.Shop.ReadOwnedUpgradesAsync()).Contains(standIn);
await game.Shop.RemoveOwnedUpgradeAsync(standIn);
```

- The shop hides an entry once the player owns what it sells.
- Griff's shop lists no upgrades, so pointing one of his entries at any upgrade hides it. To sell something there, use a
  renamed copy of a pickup:

```csharp
var entry = (await game.Shop.ReadEntriesAsync(Shop.Griff))[2];
var display = await game.Shop.CreateDisplayItemAsync(20002, "Mario's Power Star", "An item for Player2.", entry.Item);
await game.Shop.SetItemAsync(Shop.Griff, 2, display.Pickup);
await game.Shop.SetTextAsync(Shop.Griff, 2, "Mario's Power Star", "An item for Player2.");
// after BuyClicked:
if (await game.Shop.HoldsItemAsync(display.Item)) await game.Shop.RemoveItemAsync(display.Item);
```
 `SetPrerequisiteAsync` changes what must be owned first.
- A load puts the original entries back and blanks stand-in names, so apply changes again.
- Which entries to change, and what happens on a purchase, is the mod's rule.

## Showing another item on a pickup

```csharp
var coin = PickupId.Parse("L_Bridge_Part1a_Script.DisAbstractItemPickup_43");
await game.PickupDisplays.ShowAsync(coin, "Mario's Power Star");

// When the player takes it, game.Events.Pickups reports WasRedirected = true.
await game.PickupDisplays.AddFoundAsync(FoundStat.Coins, 5);  // keep the end screen's totals complete
await game.PickupDisplays.ShowMessageAsync("Sent Mario's Power Star to Player2");
```

The crosshair and popup show the given name, nothing is granted, and the game removes the pickup as usual. A save load
restores every pickup, so apply displays again after each load. Notes stay in the world, so call `RestoreAsync` once one
has been taken.

`ShowPopupAsync` shows the same popup at any time, with no pickup in the world and nothing granted. It takes the text and,
optionally, an icon name and a sound event path. `GameIcons` and `GameSounds` list known values, and any other name
that is loaded works too. The default sound is the ammo pickup:

```csharp
await game.PickupDisplays.ShowPopupAsync("Received Mario's Power Star", GameIcons.Rune, GameSounds.Rune);
```

Some sounds are only in some levels. `ShowPopupAsync` loads a `GameSounds` sound that the game does not have and keeps it
until the game quits. To load one for another use, call `game.Sounds.LoadAsync`.

Only the rune sound has been loaded into a level without it: in Coldridge Prison, both by `LoadAsync` and by
`ShowPopupAsync`. After `LoadAsync` it also played in the Hound Pits Pub and back in the prison. Loading other missing
sounds, and other levels, have not been tried.

To use your own image as an icon, add it from a PNG file once per game session. It is scaled to 96×96 and kept until the
game quits, and no game files are changed:

```csharp
await game.Icons.AddAsync("MyMod_Star", await File.ReadAllBytesAsync("star.png"));
await game.PickupDisplays.ShowPopupAsync("Received Mario's Power Star", "MyMod_Star");
```

The icons of the ten powers, such as `GameIcons.Blink` or `GameIcons.ForPower(power)`, come from the power menu. A popup
reads the one it needs from the installed game and adds it the same way.

A custom icon and all ten power icons showed correctly in the game. Their textures were still in memory after one level
load. How they look after a load has only been checked for a custom icon made the same way during research.

## Building your own detectors

The library reports raw observations. Rules about what counts as a check belong to the caller:

```csharp
game.Events.PickupTaken += pickup => { /* every pickup, with tweak and position */ };
game.Events.ScriptEvent += e => { /* anything you watch with events.watch, such as a shop's Req_BuyItem */ };
game.Monitor.Ticked += async tick => { /* every story flag, the map, the end screen, and whether a save loaded */ };
```

For example, a mod can detect scripted rewards and shop purchases from these, judge non-lethal, ghost and low chaos
from `MissionCompleted`, and keep pickups out of the world with `Pickups.GetStatesAsync` and `DestroyAsync`.

## API

| Member | Purpose |
|---|---|
| `DishonoredGame.ConnectAsync` | Connects and checks the protocol version and game build |
| `game.StoryFlags` | Read and change story flags by name |
| `game.Pickups` | Check and destroy placed pickups |
| `game.LevelStates` | Discard saved level state |
| `game.Missions` | Reset and start Missions 0 to 8, optional intro skips, the Prison HUD |
| `game.Player` | The map, the player's placement, view and control, adrenaline, and teleporting |
| `game.Saves` | Save to and load numbered slots, with retries and a wait for the loaded game |
| `game.SaveMarkers` | Read and change IDs that the game keeps in its saves |
| `game.Sequences` | Fire nodes of the game's Kismet scripts |
| `game.Menu` | A list menu drawn over the game: `ShowAsync(rows)` returns the chosen key. Opening it is the caller's job |
| `game.Overlay` | Draws panels, text and images over the game |
| `game.Input` | Takes keys from the game for menus, and reads the mouse |
| `game.Monitor` | Mission completions, story flags turning on, and a tick with the flags, map and end screen |
| `game.PickupDisplays` | Show another item on a pickup, adjust Found totals, show HUD messages |
| `game.Icons` | Add your own icons, and load the power icons |
| `game.Sounds` | Load sounds that the current level does not have |
| `game.Packages` | Load package files that the current level did not load |
| `game.Events` | Pushed events, such as pickups collected |
| `game.Shop` | Read and change shop entries, make stand-ins and display items, read or remove what a purchase gave |
| `game.Notes` | Letters, books and audiographs being read or played |
| `game.Chaos` | Read the chaos score and level |
| `game.Grants` | Give items, powers, upgrades and charms |
| `game.Abilities` | Read powers, upgrades and charms |
| `game.Inventory` | Read and set what the player carries, and use the game's gear backup |
| `game.Dialogue` | Hide played conversations |
| `game.Objectives` | Reset and reveal mission objectives |
| `game.Snapshots` | Read the player's whole state, compare states, make the player match one |
| `game.Hub` | Which hub visit the player is in |
| `game.EndScreen` | Read, wait for and close the end screen, hold the travel after it, block its buttons |
| `game.Usables` | Find usable objects, change their prompts and enabled state, watch their toggles |
| `game.Bridge` | The raw bridge, for anything without a typed action yet |

## Packages

Script loads such as `DynamicLoadObject` never read a package file in this game, so an object that the current level
did not load cannot be found by name. `game.Packages.LoadAsync` loads a file from `DishonoredGame\CookedPCConsole` with
the engine's own loader, as the game does for the seek-free packages its inventory needs:

```csharp
await game.Packages.LoadAsync("Blueprints_twk_Abst_SF");
await game.Grants.GiveItemAsync("Blueprints_twk_Abst.AbstractItems.RewireTool_AbsItm", loadPackage: true);  // both in one step
```

- Only standalone files can be loaded: the `+SeekFreePackage` packages, such as blueprints, notes, upgrades and each
  mission's `*_AbstractInv*` package. Most objects of a level, such as its pickups, are only inside the level's file.
- An object that nothing refers to is freed at the next garbage collection, so use it in the same frame.
  `GiveItemAsync` with `loadPackage: true` does both in one step.
- Tried in the game: `Blueprints_twk_Abst_SF` in Mission 6, where the rewire tool was then found and given. The seven
  blueprints already in memory were not duplicated. No other package has been tried.

## Rules the library follows

- **Story flags are changed in place.** A flag with no entry on the player yet cannot be set, and `SetAsync` throws
  `StoryFlagNotFoundException`. Rewriting the array as a whole empties every entry.
- **A destroy is verified.** `DestroyAsync` checks `bDeleteMe` and retries, then reports what happened to each pickup.
- **A missing pickup in a loaded level counts as removed.** A restored level can leave destroyed pickups out of the
  actor list entirely.
- **A discard only counts if it runs after the last load and before the level is entered.** A load replaces memory
  with the save's own snapshots.
- **A timed-out command may have partly run.** Re-check state before retrying.

## Command-line tool

`Dishonored.Tool` exposes the same actions for manual use:

```powershell
dotnet run --project Dishonored.Tool -- help
```
