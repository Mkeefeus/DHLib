using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>The state of the end-of-mission screen.</summary>
/// <param name="IsOpen">True while the screen is open.</param>
/// <param name="OpenedFromMenu">True if the player opened it from the pause menu, not at a mission's end.</param>
/// <param name="Mission">The mission whose screen it is, or null if none is open or it cannot be told.</param>
public sealed record EndScreenState(bool IsOpen, bool OpenedFromMenu, Mission? Mission);

/// <summary>Buttons of the end screen whose click can be blocked, see <see cref="EndScreen.BlockButtonsAsync"/>.</summary>
[Flags]
public enum EndScreenButtons
{
    /// <summary>No button.</summary>
    None = 0,

    /// <summary>REPLAY MISSION. The game's overwrite warning is what gets blocked, so no warning appears and nothing loads.</summary>
    ReplayMission = 1,

    /// <summary>CONTINUE. The screen stays open and the game does not travel on.</summary>
    Continue = 2,
}

/// <summary>Reads, waits for and closes the end-of-mission screen, and can hold the travel that follows it.</summary>
/// <remarks>
/// <para>
/// Each mission's end screen is a node in the game's travel chain to the next level. When the player closes it, its
/// "Closed" output starts that travel. <see cref="HoldTravelAsync"/> cuts that output, so closing the screen leaves the
/// player in the mission. A save load puts it back.
/// </para>
/// <para>
/// Where the player goes instead is the mod's decision. The library only holds the travel and reports the screen.
/// </para>
/// </remarks>
public sealed class EndScreen
{
    private const string ScreenClass = "DisGFxMoviePlayerMissionStats";
    private const string Screen = GamePaths.PersistentLevel + ".DishonoredGameInfo.pGlobalUIManager.pMissionStats";
    private const string ClosedLinks = "OutputLinks[1].Links";
    private const string ReplayWarning = "ShowMessageBox";
    private const string ContinueFunction = "OnContinueClicked";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(300);

    // Each mission's end screen node in the main sequence, for Missions 0 to 8. Its "Closed" output leads into the travel.
    private static readonly string[] Nodes =
    [
        "fromPrison_toHub.DisSeqAct_ShowMissionStats_1",
        "fromStreet1toHub.DisSeqAct_ShowMissionStats_1",
        "fromStreets2_toHub.DisSeqAct_ShowMissionStats_2",
        "fromBridge_toHub.DisSeqAct_ShowMissionStats_2",
        "fromBoyle_toHub.DisSeqAct_ShowMissionStats_2",
        "fromTowerReturn_toHub.DisSeqAct_ShowMissionStats_2",
        "fromStreetSewer_toHub7.DisSeqAct_ShowMissionStats_2",
        "fromHub7_toLighthouseIsland.DisSeqAct_ShowMissionStats_3",
        "fromLighthouse_toEpilogue.DisSeqAct_ShowMissionStats_3",
    ];

    // The end screen's backdrop package names the mission: UI_MissionStatsBg_<name>.
    private static readonly Dictionary<string, Mission> Backgrounds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Prison"] = Mission.Prison,
        ["Overseer"] = Mission.Overseer,
        ["Brothel"] = Mission.GoldenCat,
        ["Bridge"] = Mission.Bridge,
        ["Boyle"] = Mission.Boyle,
        ["TowerRet"] = Mission.TowerReturn,
        ["Flooded"] = Mission.FloodedDistrict,
        ["Hub"] = Mission.PubAssault,
        ["LightH"] = Mission.Lighthouse,
    };

    private readonly BridgeClient _bridge;
    private readonly GameEvents _events;
    private EndScreenButtons _blocked;
    private bool _listening;

    internal EndScreen(BridgeClient bridge, GameEvents events)
    {
        _bridge = bridge;
        _events = events;
    }

    /// <summary>
    /// Raised when the player clicks REPLAY MISSION while it is blocked, with the screen's mission (null if it could not be
    /// read). Raised on a background thread. Handlers must be quick.
    /// </summary>
    public event Action<Mission?>? ReplayMissionBlocked;

    /// <summary>
    /// Raised when the player clicks CONTINUE while it is blocked, with the screen's mission (null if it could not be read).
    /// The screen stays open until <see cref="CloseAsync"/> or <see cref="RunGameContinueAsync"/>. Raised on a background
    /// thread. Handlers must be quick.
    /// </summary>
    public event Action<Mission?>? ContinueBlocked;

    /// <summary>Reads whether the screen is open and for which mission.</summary>
    /// <exception cref="BridgeException">The game did not answer, for example during a load.</exception>
    public async Task<EndScreenState> ReadAsync()
    {
        var read = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", Screen, "bMovieIsOpen"),
            new BridgeCommand("property.get", Screen, "m_bOpenedFromMenu"),
            new BridgeCommand("property.get", Screen, "m_BackgroundPackageName"),
        ], stopOnError: true);
        foreach (var result in read) result.RequireOk();
        bool open = read[0].Output == "True";
        if (!open) return new EndScreenState(false, false, null);
        string background = read[2].Output.Trim('"');
        int underscore = background.LastIndexOf('_');
        Mission? mission = underscore >= 0 && Backgrounds.TryGetValue(background[(underscore + 1)..], out var found) ? found : null;
        return new EndScreenState(true, read[1].Output == "True", mission);
    }

    /// <summary>
    /// True if the mission's end screen has been shown since the mission's level was loaded and is closed now. A save load
    /// inside the mission resets this.
    /// </summary>
    /// <param name="mission">The mission.</param>
    /// <exception cref="BridgeException">The game did not answer, for example during a load.</exception>
    public async Task<bool> HasShownAndClosedAsync(Mission mission)
    {
        var read = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", NodeOf(mission), "ActivateCount"),
            new BridgeCommand("property.get", Screen, "bMovieIsOpen"),
        ], stopOnError: true);
        foreach (var result in read) result.RequireOk();
        return int.TryParse(read[0].Output, out int fired) && fired > 0 && read[1].Output != "True";
    }

    /// <summary>
    /// Cuts the travel that follows the mission's end screen, so closing the screen leaves the player in the mission. Lasts
    /// until a save load, which puts the game's travel back, so call it again after any load.
    /// </summary>
    /// <param name="mission">The mission.</param>
    /// <returns>True if the travel was cut now, false if it was already cut.</returns>
    /// <exception cref="BridgeException">The game did not answer, or the mission's travel chain is not in memory.</exception>
    public async Task<bool> HoldTravelAsync(Mission mission)
    {
        string node = NodeOf(mission);
        string links = (await _bridge.RunAsync("property.get", node, ClosedLinks)).RequireOk();
        if (links.StartsWith("[0]", StringComparison.Ordinal)) return false;
        (await _bridge.RunAsync("array.resize", node, ClosedLinks, "0")).RequireOk();
        return true;
    }

    /// <summary>
    /// Waits until the mission's end screen has been shown and closed. Returns at once if that already happened since the
    /// level was loaded (<see cref="HasShownAndClosedAsync"/>). Loads during the wait are ridden out.
    /// </summary>
    /// <param name="mission">The mission.</param>
    /// <param name="holdTravel">
    /// True also calls <see cref="HoldTravelAsync"/> on every check while waiting, so the travel stays cut through save loads
    /// and the player is still in the mission when this returns.
    /// </param>
    /// <param name="cancellation">Stops waiting.</param>
    public async Task WaitForCloseAsync(Mission mission, bool holdTravel, CancellationToken cancellation = default)
    {
        try
        {
            if (await HasShownAndClosedAsync(mission))
            {
                if (holdTravel) await HoldTravelAsync(mission);
                return;
            }
        }
        catch (BridgeException)
        {
            // Loading: the loop below handles it.
        }

        bool seen = false;
        while (true)
        {
            await Task.Delay(PollInterval, cancellation);
            try
            {
                if (holdTravel) await HoldTravelAsync(mission);
                var state = await ReadAsync();
                if (state.IsOpen && !state.OpenedFromMenu) seen = true;
                else if (seen && !state.IsOpen) return;
            }
            catch (BridgeException)
            {
                // The game is loading. Try again.
            }
        }
    }

    /// <summary>
    /// Closes the screen, as CONTINUE does. The travel follows unless it is held (<see cref="HoldTravelAsync"/>), and the
    /// game is unpaused.
    /// </summary>
    /// <exception cref="BridgeException">The call failed.</exception>
    public async Task CloseAsync() => (await _bridge.RunAsync("function.call", Screen, "Close")).RequireOk();

    /// <summary>
    /// Does what REPLAY MISSION does in the base game: closes the screen and loads the mission's start save. While the
    /// button is blocked, the overwrite warning stays blocked too.
    /// </summary>
    /// <exception cref="BridgeException">The call failed.</exception>
    public async Task RunGameReplayAsync() =>
        (await _bridge.RunAsync("function.call", Screen, "OnReplayMissionClicked")).RequireOk();

    /// <summary>
    /// Does what CONTINUE does in the base game, also while it is blocked: the block is lifted for the call and put back after it.
    /// </summary>
    /// <exception cref="BridgeException">The call failed.</exception>
    public async Task RunGameContinueAsync()
    {
        if (!_blocked.HasFlag(EndScreenButtons.Continue))
        {
            (await _bridge.RunAsync("function.call", Screen, ContinueFunction)).RequireOk();
            return;
        }
        // An unwatch removes every watch on the class.
        (await _bridge.RunAsync("events.unwatch", ScreenClass)).RequireOk();
        try
        {
            (await _bridge.RunAsync("function.call", Screen, ContinueFunction)).RequireOk();
        }
        finally
        {
            await WatchAsync(_blocked);
        }
    }

    /// <summary>
    /// Blocks clicks on these buttons and raises <see cref="ReplayMissionBlocked"/> or <see cref="ContinueBlocked"/> instead.
    /// Replaces the buttons blocked before; <see cref="EndScreenButtons.None"/> unblocks all.
    /// </summary>
    /// <remarks>
    /// The block lives in the bridge, not in a save: it lasts through loads, and after this client disconnects, until it is
    /// changed again or the bridge unloads. Changing it removes every bridge watch on the end screen class, including any
    /// added through the raw bridge.
    /// </remarks>
    /// <param name="buttons">The buttons to block.</param>
    /// <exception cref="BridgeException">The bridge refused the watch.</exception>
    public async Task BlockButtonsAsync(EndScreenButtons buttons)
    {
        await _events.StartAsync();
        if (!_listening)
        {
            _events.ScriptEvent += OnScriptEvent;
            _listening = true;
        }
        (await _bridge.RunAsync("events.unwatch", ScreenClass)).RequireOk();
        _blocked = EndScreenButtons.None;
        await WatchAsync(buttons);
        _blocked = buttons;
    }

    private async Task WatchAsync(EndScreenButtons buttons)
    {
        if (buttons.HasFlag(EndScreenButtons.ReplayMission))
            (await _bridge.RunAsync("events.watch", ScreenClass, ReplayWarning, "block")).RequireOk();
        if (buttons.HasFlag(EndScreenButtons.Continue))
            (await _bridge.RunAsync("events.watch", ScreenClass, ContinueFunction, "block")).RequireOk();
    }

    private static string NodeOf(Mission mission) =>
        (int)mission >= 0 && (int)mission < Nodes.Length
            ? $"{GamePaths.MainSequence}.{Nodes[(int)mission]}"
            : throw new ArgumentOutOfRangeException(nameof(mission), mission, "not a mission with an end screen");

    private void OnScriptEvent(GameEvent gameEvent)
    {
        if (gameEvent.ClassName != ScreenClass || gameEvent.Detail != "blocked") return;
        Action<Mission?>? handler = gameEvent.FunctionName switch
        {
            ReplayWarning => ReplayMissionBlocked,
            ContinueFunction => ContinueBlocked,
            _ => null,
        };
        if (handler is null) return;
        _ = Task.Run(async () =>
        {
            Mission? mission = null;
            try
            {
                mission = (await ReadAsync()).Mission;
            }
            catch (BridgeException)
            {
                // Report the click without the mission.
            }
            handler(mission);
        });
    }
}
