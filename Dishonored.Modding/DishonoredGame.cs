using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>The main entry point: typed actions on the running game.</summary>
/// <remarks>
/// The library gives access to the game: things to call once (start a mission, move the player, give an item, save) and
/// things to observe. Nothing in it runs a rule by itself or changes how the game behaves; that is the mod's job.
/// </remarks>
public sealed partial class DishonoredGame : IAsyncDisposable
{
    /// <summary>The game build this library supports.</summary>
    public const string SupportedBuild = "8335061";

    private DishonoredGame(BridgeClient bridge)
    {
        Bridge = bridge;
        var console = new CheatConsole(bridge);
        StoryFlags = new StoryFlags(bridge);
        Pickups = new Pickups(bridge);
        LevelStates = new LevelStates(bridge);
        Dialogue = new DialogueHistory(bridge);
        Objectives = new Objectives(bridge);
        Chaos = new Chaos(bridge);
        Inventory = new Inventory(bridge);
        Missions = new Missions(bridge, StoryFlags, Dialogue, Objectives, LevelStates);
        Player = new Player(bridge, console);
        Saves = new Saves(bridge, Player, IsDrawingFramesAsync);
        SaveMarkers = new SaveMarkers(bridge);
        Sequences = new Sequences(bridge);
        Events = new GameEvents(bridge);
        Notes = new Notes(bridge, Events, Inventory);
        Shop = new Shop(bridge, Events);
        MainMenu = new MainMenu(bridge, Events);
        Sounds = new Sounds(bridge);
        Packages = new Packages(bridge);
        Icons = new Icons(bridge);
        PickupDisplays = new PickupDisplays(bridge, Sounds, Icons);
        Grants = new Grants(bridge, console, PickupDisplays);
        Monitor = new MissionMonitor(bridge, StoryFlags);
        Abilities = new Abilities(bridge);
        Overlay = new ScreenOverlay(bridge);
        Input = new GameInput(bridge, Events);
        Menu = new ChoiceMenu(bridge, Overlay, Input);
        Snapshots = new PlayerSnapshots(Inventory, Abilities, Grants);
        Hub = new Hub(StoryFlags, Player);
        EndScreen = new EndScreen(bridge, Events);
        Usables = new UsableObjects(bridge, Events);
    }

    /// <summary>Reads the player's whole state as one snapshot, compares snapshots and makes the player match one.</summary>
    public PlayerSnapshots Snapshots { get; }

    /// <summary>Reads which hub visit the player is in.</summary>
    public Hub Hub { get; }

    /// <summary>Reads, waits for and closes the end-of-mission screen, and can hold the travel after it.</summary>
    public EndScreen EndScreen { get; }

    /// <summary>Finds usable objects and reads or changes their prompts and enabled state.</summary>
    public UsableObjects Usables { get; }

    /// <summary>Makes pickups show another item, and shows HUD messages.</summary>
    public PickupDisplays PickupDisplays { get; }

    /// <summary>Loads sounds that the current level does not have.</summary>
    public Sounds Sounds { get; }

    /// <summary>Loads package files that the current level did not load, such as the one with the rewire tool.</summary>
    public Packages Packages { get; }

    /// <summary>Adds icons for popups.</summary>
    public Icons Icons { get; }

    /// <summary>Reports letters, books and audiographs being read or played.</summary>
    public Notes Notes { get; }

    /// <summary>Reads and changes the shops, and makes stand-in upgrades for them.</summary>
    public Shop Shop { get; }

    /// <summary>Locks the main menu's missions and turns its mission select on and off.</summary>
    public MainMenu MainMenu { get; }

    /// <summary>Typed events pushed from the game, such as pickups collected.</summary>
    public GameEvents Events { get; }

    /// <summary>Watches for mission completions and story flags turning on.</summary>
    public MissionMonitor Monitor { get; }

    /// <summary>Reads the player's chaos.</summary>
    public Chaos Chaos { get; }

    /// <summary>Gives the player items, powers, upgrades and charms.</summary>
    public Grants Grants { get; }

    /// <summary>Reads the player's powers, upgrades and bone charms.</summary>
    public Abilities Abilities { get; }

    /// <summary>Reads and sets the player's inventory, and uses the game's gear backup.</summary>
    public Inventory Inventory { get; }

    /// <summary>Resets and starts missions, including replays of missions already played.</summary>
    public Missions Missions { get; }

    /// <summary>Where the player is, whether they have control, and moving them.</summary>
    public Player Player { get; }

    /// <summary>Saves and loads numbered save slots.</summary>
    public Saves Saves { get; }

    /// <summary>Markers that the game keeps in its saves.</summary>
    public SaveMarkers SaveMarkers { get; }

    /// <summary>Fires nodes of the game's own Kismet sequences.</summary>
    public Sequences Sequences { get; }

    /// <summary>Hides played conversations so their scenes run again.</summary>
    public DialogueHistory Dialogue { get; }

    /// <summary>Resets and reveals mission objectives.</summary>
    public Objectives Objectives { get; }

    /// <summary>The raw bridge, for operations that have no typed action yet.</summary>
    public BridgeClient Bridge { get; }

    /// <summary>Reads and changes story flags.</summary>
    public StoryFlags StoryFlags { get; }

    /// <summary>Checks and destroys placed pickups.</summary>
    public Pickups Pickups { get; }

    /// <summary>Draws panels, text and images over the game.</summary>
    public ScreenOverlay Overlay { get; }

    /// <summary>Takes keys away from the game for menus.</summary>
    public GameInput Input { get; }

    /// <summary>A list menu drawn over the game. What opens it and what a choice does is up to the caller.</summary>
    public ChoiceMenu Menu { get; }

    /// <summary>Discards saved level state.</summary>
    public LevelStates LevelStates { get; }

    /// <summary>Connects to the game and checks the build and hook state.</summary>
    /// <param name="timeout">How long to wait for the bridge. Defaults to 5 seconds.</param>
    /// <param name="cancellation">Cancels the attempt.</param>
    /// <exception cref="BridgeException">The bridge is unavailable, unhooked, or for another game build.</exception>
    public static async Task<DishonoredGame> ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        var bridge = await BridgeClient.ConnectAsync(timeout, cancellation);
        if (bridge.Info.GameBuild != SupportedBuild || !bridge.Info.HookActive)
        {
            string status = (await bridge.RunAsync("system.status")).Output;
            await bridge.DisposeAsync();
            throw new BridgeException($"the bridge is not ready for build {SupportedBuild}: {status}");
        }
        return new DishonoredGame(bridge);
    }

    /// <summary>
    /// True if the game is drawing frames, so commands that run in the game can work now. False on screens that block the
    /// game thread, such as "Press any key" after a load, where every game command would wait and then time out.
    /// </summary>
    /// <remarks>This only asks the bridge's pipe thread, so it never waits for the game. It takes about a quarter second.</remarks>
    /// <param name="cancellation">Cancels the check.</param>
    public async Task<bool> IsDrawingFramesAsync(CancellationToken cancellation = default)
    {
        long before = await ReadFrameCountAsync();
        await Task.Delay(FrameCheckDelay, cancellation);
        return await ReadFrameCountAsync() > before;
    }

    private static readonly TimeSpan FrameCheckDelay = TimeSpan.FromMilliseconds(250);

    private async Task<long> ReadFrameCountAsync()
    {
        string pong = (await Bridge.RunAsync("system.ping")).RequireOk();
        Match frames = FramesPattern().Match(pong);
        if (!frames.Success) throw new BridgeException($"no frame count in the ping reply: {pong}");
        return long.Parse(frames.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"frames=(\d+)")]
    private static partial Regex FramesPattern();

    /// <summary>Closes the connection. The game keeps running.</summary>
    public async ValueTask DisposeAsync()
    {
        await Monitor.StopAsync();
        await Notes.StopAsync();
        await Bridge.DisposeAsync();
    }
}
