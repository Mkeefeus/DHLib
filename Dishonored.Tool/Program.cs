// dhmod: a small command-line front end for Dishonored.Modding.
using Dishonored.Modding;
using Dishonored.Modding.Bridge;

const string Usage = """
    dhmod ping                          Check the connection and whether the game is drawing frames
    dhmod flags [set-prefix]            List flags that are True
    dhmod flag <set> <flag> [true|false]  Read or change a flag
    dhmod state <Package.Name>...       Show pickup states
    dhmod destroy <Package.Name>...     Destroy pickups and verify
    dhmod discard <level>...            Discard saved level state
    dhmod discard-all                   Discard every saved level state
    dhmod start <0-8> [--full]          Reset and start a mission (--full after abandoning it)
    dhmod wait <0-8>                    Wait until the mission's first level is in play
    dhmod dream                         Start the Outsider dream (it ends in the first hub bedroom)
    dhmod skip-dream on|off             Make the first hub bed skip the Outsider dream (redo after a load)
    dhmod heart | show-hud | hand-mark on|off   Give what the dream gives besides Blink and its rune
    dhmod reveal <0-8>                  Show objectives the mission has added
    dhmod inventory                     Show what the player is carrying
    dhmod abilities                     Show powers, upgrades and bone charms
    dhmod chaos                         Show the chaos score and level
    dhmod display <Package.Name> <text>  Make a pickup show another item (per process: objects are not reused)
    dhmod found Coins|Runes|BoneCharms <n>  Add to an end-screen Found counter
    dhmod message <text>                Show a HUD message
    dhmod watch-pickups <seconds>       Print pickups as the player takes them
    dhmod watch-toggles <seconds>       Print usable objects as the game switches them on or off
    dhmod watch-notes <seconds>         Print letters, books and audiographs as they are read, and pickups
    dhmod monitor <seconds>             Print mission completions and flags turning on
    dhmod grant coins|runes <n>
    dhmod grant ammo <AmmoType> <n>  |  grant elixir Health|Mana <n>
    dhmod grant weapon <Weapon>  |  grant power <Power> <1|2>  |  grant upgrade <Name>
    dhmod grant charm random [fixed]  |  grant charm <0-28> [1|2]  |  grant charm fixed <0-11>
    dhmod grant item <path> [n] [load]  |  grant key <name> [silent]   (load: load the item's _SF package first)
    dhmod load-package <file name>      Load a package file from CookedPCConsole, such as Blueprints_twk_Abst_SF
    dhmod where                         Show the map, the player's placement and whether they have control
    dhmod teleport <x> <y> <z> <pitch> <yaw> <roll>  Move the player
    dhmod cheats [on|off]               Show or set god mode and the world freeze (PlayersOnly) together
    dhmod god on|off  |  freeze on|off  Set one of them (redo after every load)
    dhmod shop piero|griff             List a shop's entries (its level must be loaded)
    dhmod restore-prison-hud            Show the HUD and hand mark the Prison hides
    dhmod backup  |  restore            Move the player's gear into the game's backup, or give it back
    dhmod mission-select on|off [seconds]  Turn the main menu's mission select on or off; with seconds, print blocked clicks
    dhmod lock-missions                 Grey out the main menu's Missions button until the menu builds its buttons again
    dhmod lock-mission-list             Lock every mission in the open Missions list until it builds its items again
    dhmod visit                         Show the hub visit the player is in
    dhmod view                          Show the map, whether the player is free, where they stand and the crosshair actor
    dhmod showpos [seconds]             Draw the map, position and crosshair actor at the top of the screen until Ctrl+C
    dhmod showpos on|off                The same in a hidden background process, so this window stays free
    dhmod adrenaline [on|off]           Show or set whether adrenaline is enabled
    dhmod snapshot save|compare|apply <file>  Save the player's state to a JSON file, compare with it, or apply it
    dhmod strip-m6                      Strip the player into the gear backup exactly as the travel to Mission 6 does
    dhmod save-retry <slot> [seconds]   Save, trying again while the game refuses (default 180 s)
    dhmod load-wait <slot> [control]    Load a slot and wait until playable (or until the player has control)
    dhmod end-screen                    Show the end screen's state
    dhmod end-hold <0-8>                Cut the travel after a mission's end screen (until a load)
    dhmod end-wait <0-8> [hold] [seconds]  Wait until the end screen was shown and closed; hold keeps the travel cut
    dhmod end-block none|replay|continue|both [seconds]  Block end screen buttons; with seconds, print blocked clicks
    dhmod usables <tweak>               List the usable objects of a tweak, their enabled state and the tweak's prompt
    dhmod raw <command> [args...]       Run a bridge command (also works when the bridge is not hooked)
    """;

if (args.Length == 0 || args[0] is "help" or "--help")
{
    Console.WriteLine(Usage);
    return 0;
}

try
{
    if (args is ["raw", _, ..])
    {
        // The bare bridge client, so this also reaches a bridge that is not hooked (system.status, system.unload).
        await using var bridge = await BridgeClient.ConnectAsync();
        var raw = await bridge.RunAsync(args[1], args[2..]);
        Console.WriteLine($"{raw.Status}: {raw.Output}");
        return raw.IsOk ? 0 : 1;
    }

    await using var game = await DishonoredGame.ConnectAsync();
    string[] rest = args[1..];

    switch (args[0])
    {
        case "ping":
            Console.WriteLine($"{game.Bridge.Info}");
            Console.WriteLine((await game.Bridge.RunAsync("system.ping")).RequireOk());
            Console.WriteLine($"drawing frames {await game.IsDrawingFramesAsync()}");
            break;

        case "flags":
            var entries = await game.StoryFlags.ReadAllAsync();
            string prefix = rest.FirstOrDefault() ?? "";
            foreach (var entry in entries.Where(e => e.Value && e.FlagSet.StartsWith(prefix, StringComparison.Ordinal)))
                Console.WriteLine($"{entry.Index} {entry.FlagSet} {entry.Flag ?? "<unknown>"}");
            Console.WriteLine($"({entries.Count} entries, {entries.Count(e => e.Value)} True, {entries.Count(e => e.Flag is null)} unnamed)");
            break;

        case "flag" when rest.Length >= 2:
            if (rest.Length >= 3) await game.StoryFlags.SetAsync(rest[0], rest[1], bool.Parse(rest[2]));
            bool? value = await game.StoryFlags.GetAsync(rest[0], rest[1]);
            Console.WriteLine(value?.ToString() ?? "no entry");
            break;

        case "state" when rest.Length >= 1:
            PrintStates(await game.Pickups.GetStatesAsync(rest.Select(PickupId.Parse).ToList()));
            break;

        case "destroy" when rest.Length >= 1:
            PrintStates(await game.Pickups.DestroyAsync(rest.Select(PickupId.Parse).ToList()));
            break;

        case "discard" when rest.Length >= 1:
            await game.LevelStates.DiscardAsync(rest);
            Console.WriteLine("discarded");
            break;

        case "discard-all":
            await game.LevelStates.DiscardAllAsync();
            Console.WriteLine("discarded all");
            break;

        case "start" when rest.Length >= 1:
            var mission = (Mission)int.Parse(rest[0]);
            var options = new MissionStartOptions
            {
                LevelReset = rest.Contains("--full") ? MissionLevelReset.Full : MissionLevelReset.Replay,
            };
            Console.WriteLine(await game.Missions.StartAsync(mission, options));
            break;

        case "dream":
            await game.Missions.StartOutsiderDreamAsync();
            await game.Missions.WaitUntilOutsiderDreamLoadedAsync();
            Console.WriteLine("loaded");
            break;

        case "skip-dream" when rest is ["on" or "off"]:
            Console.WriteLine(await game.Missions.SetOutsiderDreamSkippedAsync(rest[0] == "on")
                ? $"dream skip {rest[0]}"
                : "no bed that starts the dream is loaded");
            break;

        case "heart":
            await game.Grants.GiveHeartAsync();
            Console.WriteLine("given");
            break;

        case "show-hud":
            await game.Player.ShowHudAsync();
            Console.WriteLine("sent");
            break;

        case "hand-mark" when rest is ["on" or "off"]:
            await game.Player.SetHandMarkAsync(rest[0] == "on");
            Console.WriteLine($"hand mark {rest[0]}");
            break;

        case "wait" when rest.Length >= 1:
            await game.Missions.WaitUntilLoadedAsync((Mission)int.Parse(rest[0]));
            Console.WriteLine("loaded");
            break;

        case "where":
            Console.WriteLine($"map {await game.Player.CurrentMapAsync()}");
            Console.WriteLine($"placement {(await game.Player.ReadPlacementAsync())?.ToString() ?? "unknown"}");
            Console.WriteLine($"has control {await game.Player.HasControlAsync()}");
            break;

        case "teleport" when rest.Length >= 6:
            var to = new PlayerPlacement(Float(rest[0]), Float(rest[1]), Float(rest[2]), int.Parse(rest[3]), int.Parse(rest[4]), int.Parse(rest[5]));
            await game.Player.TeleportAsync(to);
            Console.WriteLine($"moved to {to}");
            break;

        case "cheats" when rest is [] or ["on" or "off"]:
        case "god" when rest is ["on" or "off"]:
        case "freeze" when rest is ["on" or "off"]:
            if (rest is [string wanted])
            {
                bool on = wanted == "on";
                if (args[0] != "freeze") await game.Player.SetGodModeAsync(on);
                if (args[0] != "god") await game.Player.SetWorldFrozenAsync(on);
            }
            Console.WriteLine($"god mode {await game.Player.IsGodModeAsync()}");
            Console.WriteLine($"world frozen {await game.Player.IsWorldFrozenAsync()}");
            break;

        case "mission-select" when rest is ["on" or "off"] or ["off", _]:
            if (rest[0] == "on")
            {
                await game.MainMenu.AllowMissionSelectAsync();
                Console.WriteLine("mission select on");
                break;
            }
            game.MainMenu.MissionSelectBlocked += () => Console.WriteLine($"{DateTime.Now:HH:mm:ss} mission click blocked");
            await game.MainMenu.BlockMissionSelectAsync();
            Console.WriteLine("mission select off (stays off after this exits)");
            if (rest is [_, string seconds]) await Task.Delay(TimeSpan.FromSeconds(int.Parse(seconds)));
            break;

        case "lock-missions":
            Console.WriteLine(await game.MainMenu.LockMissionsButtonAsync() ? "locked" : "the main screen's buttons are not showing");
            break;

        case "lock-mission-list":
            int listLocked = await game.MainMenu.LockMissionListAsync();
            Console.WriteLine(listLocked < 0 ? "the Missions list is not showing" : $"locked {listLocked}");
            break;

        case "shop" when rest.Length >= 1:
            string shop = rest[0].ToLowerInvariant() switch { "piero" => Shop.Piero, "griff" => Shop.Griff, _ => rest[0] };
            foreach (var entry in await game.Shop.ReadEntriesAsync(shop))
                Console.WriteLine($"{entry.Index,2} tab {entry.Section} {entry.Cost,4} {entry.Name} | {entry.Item}"
                    + (entry.AdditionalItem is { } extra ? $" +{extra}" : "")
                    + (entry.Prerequisites.Count > 0 ? $" requires {string.Join(", ", entry.Prerequisites)}" : ""));
            Console.WriteLine($"owned upgrades: {string.Join(", ", await game.Shop.ReadOwnedUpgradesAsync())}");
            break;

        case "restore-prison-hud":
            await game.Missions.RestorePrisonHudAsync();
            Console.WriteLine("sent");
            break;

        case "backup":
            await game.Inventory.BackupAndClearAsync();
            Console.WriteLine("backup held");
            break;

        case "restore":
            Console.WriteLine(await game.Inventory.RestoreFromBackupAsync() ? "restored" : "no backup held");
            break;

        case "inventory":
            var carried = await game.Inventory.ReadAsync();
            Console.WriteLine($"coins {carried.Coins}, runes {carried.Runes}, elixirs {carried.HealthElixirs} health / {carried.ManaElixirs} mana");
            Console.WriteLine($"ammo {string.Join(' ', carried.Ammo)}");
            Console.WriteLine($"equipment {string.Join(", ", carried.Equipment)}");
            Console.WriteLine($"{carried.Keys.Count} keys, {carried.Items.Count} items, backup held: {await game.Inventory.HasBackupAsync()}");
            break;

        case "chaos":
            Console.WriteLine(await game.Chaos.ReadAsync());
            break;

        case "watch-pickups" when rest.Length >= 1:
            await game.Events.StartAsync();
            Console.WriteLine("watching");
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(rest[0]))))
            {
                try
                {
                    await foreach (var taken in game.Events.Pickups.ReadAllAsync(stop.Token))
                        Console.WriteLine($"{taken.Pickup} {taken.ClassName} tweak={taken.Tweak} at={taken.Position} redirected={taken.WasRedirected}");
                }
                catch (OperationCanceledException)
                {
                    // The watch time ended.
                }
            }
            break;

        case "watch-toggles" when rest.Length >= 1:
            // Prints each usable object the game switches on or off (its OnToggle). Our own SetEnabledAsync does not show here.
            game.Usables.Toggled += actor => Console.WriteLine($"{DateTime.Now:HH:mm:ss} toggled {actor}");
            await game.Usables.WatchTogglesAsync();
            Console.WriteLine("watching");
            await Task.Delay(TimeSpan.FromSeconds(int.Parse(rest[0])));
            await game.Usables.StopWatchingTogglesAsync();
            break;

        case "watch-notes" when rest.Length >= 1:
            await game.Notes.StartAsync();
            Console.WriteLine("watching");
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(rest[0]))))
            {
                var reads = Task.Run(async () =>
                {
                    await foreach (var note in game.Notes.Reads.ReadAllAsync(stop.Token))
                        Console.WriteLine($"{DateTime.Now:HH:mm:ss} note read: {note.Kind} {note.Name} first={note.FirstRead?.ToString() ?? "unknown"} ({note.Source})");
                });
                var taken = Task.Run(async () =>
                {
                    await foreach (var pickup in game.Events.Pickups.ReadAllAsync(stop.Token))
                        Console.WriteLine($"{DateTime.Now:HH:mm:ss} pickup: {pickup.Pickup} {pickup.ClassName}");
                });
                try
                {
                    await Task.WhenAll(reads, taken);
                }
                catch (OperationCanceledException)
                {
                    // The watch time ended.
                }
            }
            break;

        case "watch-events" when rest.Length >= 2:   // watch-events <seconds> <class> [function]
            (await game.Bridge.RunAsync("events.watch", rest.Skip(1).ToArray())).RequireOk();
            Console.WriteLine("watching");
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(rest[0]))))
            {
                try
                {
                    await foreach (var seen in game.Bridge.Events.ReadAllAsync(stop.Token))
                        Console.WriteLine($"{DateTime.Now:HH:mm:ss} {seen.ClassName} {seen.FunctionName} {seen.ObjectPath} {seen.Detail}");
                }
                catch (OperationCanceledException)
                {
                    // The watch time ended.
                }
            }
            break;

        case "monitor" when rest.Length >= 1:
            game.Monitor.Start();
            Console.WriteLine("monitoring");
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(rest[0]))))
            {
                var completions = Task.Run(async () =>
                {
                    await foreach (var done in game.Monitor.Completions.ReadAllAsync(stop.Token)) Console.WriteLine(done);
                });
                var flags = Task.Run(async () =>
                {
                    await foreach (var flag in game.Monitor.FlagsRaised.ReadAllAsync(stop.Token)) Console.WriteLine(flag);
                });
                try
                {
                    await Task.WhenAll(completions, flags);
                }
                catch (OperationCanceledException)
                {
                    // The watch time ended.
                }
            }
            break;

        case "display" when rest.Length >= 2:
            await game.PickupDisplays.ShowAsync(PickupId.Parse(rest[0]), rest[1]);
            Console.WriteLine("display set");
            break;

        case "display-restore" when rest.Length >= 1:
            await game.PickupDisplays.RestoreAsync(PickupId.Parse(rest[0]));
            Console.WriteLine("restored");
            break;

        case "found" when rest.Length >= 2:
            await game.PickupDisplays.AddFoundAsync(Enum.Parse<FoundStat>(rest[0]), int.Parse(rest[1]));
            Console.WriteLine("added");
            break;

        case "message" when rest.Length >= 1:
            await game.PickupDisplays.ShowMessageAsync(rest[0]);
            Console.WriteLine("shown");
            break;

        case "abilities":
            var abilities = await game.Abilities.ReadAsync();
            Console.WriteLine("powers " + string.Join(" ", abilities.Powers.Select(p => $"{p.Key}={p.Value}")));
            Console.WriteLine("upgrades " + string.Join(" ", abilities.Upgrades));
            Console.WriteLine("charms " + string.Join(" ", abilities.Charms.Select(c => c.Level == 2 ? $"{c.Index}(II)" : $"{c.Index}")));
            break;

        case "load-package" when rest.Length >= 1:
            Console.WriteLine(await game.Packages.LoadAsync(rest[0]));
            break;

        case "grant" when rest.Length >= 2:
            await GrantAsync(game, rest);
            Console.WriteLine("granted");
            break;

        case "reveal" when rest.Length >= 1:
            Console.WriteLine($"revealed {await game.Objectives.RevealAddedAsync((Mission)int.Parse(rest[0]))}");
            break;

        case "visit":
            Console.WriteLine(await game.Hub.ReadVisitAsync() is { } visit ? visit.ToString() : "not in a hub visit");
            break;

        case "view":
            Console.WriteLine(await game.Player.ReadViewAsync() is { } view ? view.ToString() : "no answer (loading?)");
            break;

        case "adrenaline" when rest is [] or ["on" or "off"]:
            if (rest is [var adrenaline]) await game.Player.SetAdrenalineEnabledAsync(adrenaline == "on");
            Console.WriteLine($"adrenaline {(await game.Player.IsAdrenalineEnabledAsync() ? "on" : "off")}");
            break;

        case "snapshot" when rest is ["save" or "compare" or "apply", _]:
            await SnapshotAsync(game, rest[0], rest[1]);
            break;

        case "strip-m6":
            await game.Inventory.BackupAndClearAsMission6Async();
            Console.WriteLine("stripped; backup held");
            break;

        case "save-retry" when rest.Length >= 1:
            Console.WriteLine(await game.Saves.SaveWhenAllowedAsync(int.Parse(rest[0]),
                rest.Length > 1 ? TimeSpan.FromSeconds(int.Parse(rest[1])) : null) ?? "not saved");
            break;

        case "load-wait" when rest is [_] or [_, "control"]:
            var started = DateTime.UtcNow;
            bool ready = await game.Saves.LoadAndWaitAsync(int.Parse(rest[0]),
                new LoadWaitOptions { WaitFor = rest.Length > 1 ? LoadReadiness.Control : LoadReadiness.Playable });
            Console.WriteLine($"{(ready ? "ready" : "timed out")} after {(DateTime.UtcNow - started).TotalSeconds:0.0}s");
            break;

        case "end-screen":
            Console.WriteLine(await game.EndScreen.ReadAsync());
            break;

        case "end-hold" when rest.Length >= 1:
            Console.WriteLine(await game.EndScreen.HoldTravelAsync((Mission)int.Parse(rest[0])) ? "travel cut" : "travel was already cut");
            break;

        case "end-wait" when rest.Length >= 1:
            bool hold = rest.Length > 1 && rest[1] == "hold";
            int waitSeconds = rest.Length > (hold ? 2 : 1) ? int.Parse(rest[hold ? 2 : 1]) : 3600;
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(waitSeconds)))
            {
                try
                {
                    await game.EndScreen.WaitForCloseAsync((Mission)int.Parse(rest[0]), hold, stop.Token);
                    Console.WriteLine("end screen shown and closed");
                }
                catch (OperationCanceledException)
                {
                    Console.WriteLine("timed out");
                }
            }
            break;

        case "end-block" when rest is [("none" or "replay" or "continue" or "both"), ..]:
            var buttons = rest[0] switch
            {
                "replay" => EndScreenButtons.ReplayMission,
                "continue" => EndScreenButtons.Continue,
                "both" => EndScreenButtons.ReplayMission | EndScreenButtons.Continue,
                _ => EndScreenButtons.None,
            };
            game.EndScreen.ReplayMissionBlocked += m => Console.WriteLine($"{DateTime.Now:HH:mm:ss} REPLAY MISSION blocked ({m?.ToString() ?? "unknown"})");
            game.EndScreen.ContinueBlocked += m => Console.WriteLine($"{DateTime.Now:HH:mm:ss} CONTINUE blocked ({m?.ToString() ?? "unknown"})");
            await game.EndScreen.BlockButtonsAsync(buttons);
            Console.WriteLine($"blocked: {buttons}");
            if (rest.Length > 1) await Task.Delay(TimeSpan.FromSeconds(int.Parse(rest[1])));
            break;

        case "showpos" when rest is ["on"]:
            if (!await ShowPositionInBackgroundAsync()) return 1;
            break;

        case "showpos" when rest is ["off"]:
            await StopShowingPositionAsync(game);
            break;

        case "showpos" when rest is ["run"]:
            // The hidden process that "showpos on" starts.
            await ShowPositionAsync(game, null, background: true);
            break;

        case "showpos" when rest is [] or [_]:
            await ShowPositionAsync(game, rest.Length == 1 ? TimeSpan.FromSeconds(int.Parse(rest[0])) : null, background: false);
            break;

        case "usables" when rest.Length >= 1:
            var usables = await game.Usables.FindAsync(rest[0]);
            var enabled = await game.Usables.ReadEnabledAsync(usables.Select(u => u.Actor).ToList());
            for (int i = 0; i < usables.Count; i++)
                Console.WriteLine($"{usables[i].Actor} at {usables[i].X:0} {usables[i].Y:0} {usables[i].Z:0}, enabled {enabled[i]?.ToString() ?? "gone"}");
            Console.WriteLine($"prompt: {await game.Usables.ReadPromptAsync(rest[0])}");
            break;

        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
    return 0;
}
catch (Exception exception) when (exception is BridgeException or FormatException)
{
    Console.Error.WriteLine($"error: {exception.Message}");
    return 1;
}

static Task GrantAsync(DishonoredGame game, string[] a) => a[0] switch
{
    "coins" => game.Grants.GiveCoinsAsync(int.Parse(a[1])),
    "runes" => game.Grants.GiveRunesAsync(int.Parse(a[1])),
    "ammo" => game.Grants.GiveAmmoAsync(Enum.Parse<AmmoType>(a[1]), int.Parse(a[2])),
    "elixir" => game.Grants.GiveElixirAsync(Enum.Parse<ElixirType>(a[1]), int.Parse(a[2])),
    "weapon" => game.Grants.GiveWeaponAsync(Enum.Parse<Weapon>(a[1])),
    "power" => game.Grants.GivePowerAsync(Enum.Parse<Power>(a[1]), int.Parse(a[2])),
    "upgrade" => game.Grants.GiveUpgradeAsync(a[1]),
    "charm" when a[1] == "random" => game.Grants.GiveRandomBoneCharmAsync(includeFixed: a.Length > 2 && a[2] == "fixed"),
    "charm" when a[1] == "fixed" => game.Grants.GiveBoneCharmAsync(BoneCharm.Fixed(int.Parse(a[2]))),
    "charm" => game.Grants.GiveBoneCharmAsync(new BoneCharm(int.Parse(a[1]), a.Length > 2 ? int.Parse(a[2]) : 1)),
    "item" => game.Grants.GiveItemAsync(a[1], a.Length > 2 ? int.Parse(a[2]) : 1, loadPackage: a.Length > 3 && a[3] == "load"),
    "key" => game.Grants.GiveKeyAsync(a[1], showPopup: a.Length < 3 || a[2] != "silent"),
    _ => throw new FormatException($"unknown grant: {a[0]}"),
};

// Starts a hidden dhmod that runs "showpos run", and waits until it is drawing. Returns false if it could not start.
static async Task<bool> ShowPositionInBackgroundAsync()
{
    if (EventWaitHandle.TryOpenExisting(ShowPosition.StopEventName, out var existing))
    {
        existing.Dispose();
        Console.WriteLine("showpos is already on");
        return true;
    }

    // Under "dotnet dhmod.dll" the process is dotnet itself, so the worker needs the assembly path as well.
    string executable = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
    var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
    if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
    start.ArgumentList.Add("showpos");
    start.ArgumentList.Add("run");
    using var worker = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("dhmod did not start");

    // The worker creates the stop event once it is connected, so its existence means it is running.
    for (int waited = 0; waited < 10_000; waited += 100)
    {
        if (EventWaitHandle.TryOpenExisting(ShowPosition.StopEventName, out var started))
        {
            started.Dispose();
            Console.WriteLine($"showpos on (process {worker.Id}); \"dhmod showpos off\" to stop");
            return true;
        }
        if (worker.HasExited)
        {
            Console.Error.WriteLine($"error: the showpos process ended with code {worker.ExitCode} (bridge not loaded?)");
            return false;
        }
        await Task.Delay(100);
    }
    Console.Error.WriteLine("error: the showpos process did not start drawing within 10 seconds");
    return false;
}

// Tells the hidden process to stop, waits for it to go, then clears the overlay. The overlay stays on screen when its
// client dies, so the clear also removes what a crashed worker left behind.
static async Task StopShowingPositionAsync(DishonoredGame game)
{
    if (EventWaitHandle.TryOpenExisting(ShowPosition.StopEventName, out var stopEvent))
    {
        stopEvent.Set();
        stopEvent.Dispose(); // the event disappears once the worker closes its handle too
        for (int waited = 0; waited < 5_000 && EventWaitHandle.TryOpenExisting(ShowPosition.StopEventName, out var still); waited += 100)
        {
            still.Dispose();
            await Task.Delay(100);
        }
        Console.WriteLine("showpos off");
    }
    else
    {
        Console.WriteLine("showpos was not on; clearing the overlay anyway");
    }
    await game.Overlay.ClearAsync();
}

// Redraws the player's view at the top of the screen every 200 ms until stopped, then clears the overlay. In the
// foreground, Ctrl+C or the time limit stops it; in the background, "showpos off". The overlay holds one set of
// elements, so this replaces whatever another client is drawing.
static async Task ShowPositionAsync(DishonoredGame game, TimeSpan? limit, bool background)
{
    using var stop = limit is { } time ? new CancellationTokenSource(time) : new CancellationTokenSource();
    EventWaitHandle? stopEvent = null;
    RegisteredWaitHandle? stopWait = null;
    if (background)
    {
        stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ShowPosition.StopEventName, out bool createdNew);
        if (!createdNew)
        {
            stopEvent.Dispose(); // another worker is already drawing
            return;
        }
        stopWait = ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) => stop.Cancel(), null, Timeout.Infinite, executeOnlyOnce: true);
    }
    ConsoleCancelEventHandler onCtrlC = (_, e) => { e.Cancel = true; stop.Cancel(); };
    Console.CancelKeyPress += onCtrlC;
    if (!background) Console.WriteLine("showing the position; Ctrl+C to stop");
    var barColor = new OverlayColor(0, 0, 0, 160);
    var textColor = new OverlayColor(235, 225, 200);
    string? lastError = null;
    try
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                string line = await game.Player.ReadViewAsync() is { } view
                    ? $"{view.Map}   {view.X:0} {view.Y:0} {view.Z:0}{(view.CrosshairActor is { } actor ? $"   {actor[(actor.LastIndexOf('.') + 1)..]}" : "")}"
                    : "loading";
                await game.Overlay.ShowAsync(
                [
                    new OverlayRect(0.25f, 0.01f, 0.5f, 0.05f, barColor),
                    new OverlayText(0.26f, 0.018f, line, 0.8f, textColor),
                ]);
                lastError = null;
            }
            catch (BridgeException exception) when (exception.Message != lastError)
            {
                // Said once per new error, not every frame (a load, or the main menu).
                Console.WriteLine($"no answer: {exception.Message}");
                lastError = exception.Message;
            }
            catch (BridgeException)
            {
            }
            try
            {
                await Task.Delay(200, stop.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
    finally
    {
        Console.CancelKeyPress -= onCtrlC;
        try
        {
            await game.Overlay.ClearAsync();
        }
        catch (BridgeException exception)
        {
            Console.WriteLine($"could not clear the overlay: {exception.Message}");
        }
        // Last, so "showpos off" sees the event go only after the overlay is cleared.
        stopWait?.Unregister(null);
        stopEvent?.Dispose();
    }
}

static float Float(string text) => float.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

static void PrintStates(IReadOnlyDictionary<PickupId, PickupState> states)
{
    foreach (var (pickup, state) in states) Console.WriteLine($"{state,-15} {pickup}");
}

static async Task SnapshotAsync(DishonoredGame game, string action, string file)
{
    var json = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
    switch (action)
    {
        case "save":
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(await game.Snapshots.ReadAsync(), json));
            Console.WriteLine($"saved to {file}");
            break;
        case "compare":
        case "apply":
            var stored = System.Text.Json.JsonSerializer.Deserialize<PlayerSnapshot>(File.ReadAllText(file), json)
                ?? throw new FormatException($"{file} holds no snapshot");
            if (action == "apply")
                foreach (string failure in await game.Snapshots.ApplyAsync(stored)) Console.WriteLine($"not applied: {failure}");
            Console.WriteLine(PlayerSnapshots.Compare(stored, await game.Snapshots.ReadAsync()));
            break;
    }
}

// Shared between "showpos on|off" and the hidden worker. The worker owns the event while it runs, so the event existing
// means a worker is drawing, and setting it stops the worker.
internal static class ShowPosition
{
    internal const string StopEventName = @"Local\dhmod-showpos-stop";
}
