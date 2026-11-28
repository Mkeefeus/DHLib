using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>How much saved level state to clear before a mission starts.</summary>
public enum MissionLevelReset
{
    /// <summary>Clear nothing.</summary>
    None,

    /// <summary>Clear only the stale state the base game leaves behind. Right for a start from the hub.</summary>
    Replay,

    /// <summary>Clear all of the mission's levels. Right for restarting after abandoning the mission partway.</summary>
    Full,
}

/// <summary>Which resets run before a mission starts. By default, everything needed for a clean replay.</summary>
public sealed record MissionStartOptions
{
    /// <summary>Clear the flags that belong only to this mission.</summary>
    public bool ResetStoryFlags { get; init; } = true;

    /// <summary>Hide this mission's played conversations, so its scenes play again.</summary>
    public bool ResetDialogue { get; init; } = true;

    /// <summary>Put this mission's objectives back to their first-run state.</summary>
    public bool ResetObjectives { get; init; } = true;

    /// <summary>How much saved level state to clear.</summary>
    public MissionLevelReset LevelReset { get; init; } = MissionLevelReset.Replay;

    /// <summary>
    /// Flooded District only: load the street level, where Corvo wakes up trapped, straight away, so the opening scene's level
    /// is never loaded: one load screen instead of two. The game's weapon strip may then not happen at all. Off by default.
    /// </summary>
    public bool SkipIntro { get; init; }
}

/// <summary>What a mission start changed.</summary>
/// <param name="FlagsReset">Story flags changed from True to False.</param>
/// <param name="ConversationsHidden">Conversations hidden from the play-once history.</param>
/// <param name="ObjectivesReset">Objectives put back to their start state.</param>
public sealed record MissionStartReport(int FlagsReset, int ConversationsHidden, int ObjectivesReset);

/// <summary>Starts missions, including replays of missions already played.</summary>
public sealed class Missions
{
    private const string WorldInfo = GamePaths.PersistentLevel + ".WorldInfo_0";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DefaultLoadTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SlowAnswer = TimeSpan.FromSeconds(1);  // the game thread was blocked

    private const string FloodedStreets = "L_Flooded_FStreets_P";
    private bool _startedAtStreets;

    private const string PrisonHudEvents = "L_Prison_Script.TheWorld:PersistentLevel.Main_Sequence.=HUD-Notes-Tutorials=.SeqEvent_RemoteEvent_";
    private const string GiveMyUi = GamePaths.MainSequence + ".SeqEvent_RemoteEvent_66";  // Debug_GiveMeMyUI
    private const string PrisonHandNode = "L_Prison_P.TheWorld:PersistentLevel.Main_Sequence.SeqAct_SetMatInstScalarParam_35";
    private const string HandMarkVisible = "0.995999";  // the Prison sets this material value to 0

    private readonly BridgeClient _bridge;
    private readonly StoryFlags _storyFlags;
    private readonly DialogueHistory _dialogue;
    private readonly Objectives _objectives;
    private readonly LevelStates _levelStates;

    internal Missions(BridgeClient bridge, StoryFlags storyFlags, DialogueHistory dialogue, Objectives objectives, LevelStates levelStates)
    {
        _bridge = bridge;
        _storyFlags = storyFlags;
        _dialogue = dialogue;
        _objectives = objectives;
        _levelStates = levelStates;
    }

    /// <summary>
    /// Puts a mission back to how it was before it was first played, as the options say, without starting it: hides its
    /// played conversations, clears its own story flags, resets its objectives and discards stale level state.
    /// </summary>
    /// <remarks>Run this after the last save load, because a load replaces memory.</remarks>
    /// <param name="mission">The mission.</param>
    /// <param name="options">Which resets to run. Null means the defaults. <see cref="MissionStartOptions.SkipIntro"/> is ignored.</param>
    /// <exception cref="BridgeException">A step failed.</exception>
    public async Task<MissionStartReport> ResetAsync(Mission mission, MissionStartOptions? options = null)
    {
        options ??= new MissionStartOptions();
        var definition = MissionDefinition.For(mission);

        int conversations = options.ResetDialogue ? await _dialogue.HideForMissionAsync(mission) : 0;
        int flags = options.ResetStoryFlags ? await _storyFlags.ResetForMissionAsync(mission) : 0;
        int objectives = options.ResetObjectives ? await _objectives.ResetForMissionAsync(mission) : 0;

        string[] discardKeys = options.LevelReset switch
        {
            MissionLevelReset.Replay => definition.ReplayDiscardKeys,
            MissionLevelReset.Full => definition.AllLevelKeys,
            _ => [],
        };
        await _levelStates.DiscardIfKnownAsync(discardKeys);
        return new MissionStartReport(flags, conversations, objectives);
    }

    /// <summary>
    /// Resets the mission (<see cref="ResetAsync"/>) and fires the game's own start event. Hub state and the player's inventory
    /// are not touched, and no loadout is applied: the mission's own scripts do what they always do, so the Prison and the
    /// Flooded District take the player's gear. Returns once the load has begun; use <see cref="WaitUntilLoadedAsync"/> to
    /// wait for the level.
    /// </summary>
    /// <remarks>
    /// Run this after the last save load, because a load replaces memory. Objectives that the mission adds later stay hidden
    /// until revealed, so keep <see cref="Objectives.KeepRevealedAsync"/> running during the mission.
    /// </remarks>
    /// <param name="mission">The mission.</param>
    /// <param name="options">Which resets to run. Null means the defaults.</param>
    /// <exception cref="BridgeException">A step failed.</exception>
    public async Task<MissionStartReport> StartAsync(Mission mission, MissionStartOptions? options = null)
    {
        options ??= new MissionStartOptions();
        var definition = MissionDefinition.For(mission);
        var report = await ResetAsync(mission, options);

        // Mission 7 leaves through a real conversation, so Mission 8 must already be clean.
        if (mission == Mission.PubAssault)
        {
            await _dialogue.HideForMissionAsync(Mission.Lighthouse);
            await _storyFlags.ResetForMissionAsync(Mission.Lighthouse);
            await _objectives.ResetForMissionAsync(Mission.Lighthouse);
        }

        _startedAtStreets = false;
        if (mission == Mission.FloodedDistrict && options.SkipIntro)
        {
            // Point the start chain at the street level (what the intro's own exit chain, ChangeLvl_fromFIntro_toFStreets1, loads),
            // and set the flag that exit chain sets.
            string chain = $"{GamePaths.MainSequence}.fromHub_toFloodedDistrict";
            var redirect = await _bridge.RunBatchAsync(
            [
                new BridgeCommand("property.set", $"{chain}.SeqAct_PrepareMapChange_1", "MainLevelName", FloodedStreets),
                new BridgeCommand("property.set", $"{chain}.DisSeqAct_SetPlayerTravelDestination_1", "m_Tag", "PlayerStart_FStreetsStart"),
            ], stopOnError: true);
            foreach (var result in redirect) result.RequireOk();
            try
            {
                await _storyFlags.SetAsync("SF_Global", "SF_Global_InFloodedDistrict", true);
            }
            catch (StoryFlagNotFoundException)
            {
                // The player has no entry for this flag until a script first sets it, and only the game's own set node can create
                // one. It is an area flag, so the mission starts without it.
            }
            _startedAtStreets = true;
        }

        string function = definition.StartNodeIsInput ? "ForceActivateInput" : "ForceActivateOutput";
        (await _bridge.RunAsync("function.call", $"{GamePaths.MainSequence}.{definition.StartEventNode}", function, "0")).RequireOk();
        return report;
    }

    private const string DreamStartEvent = "SeqEvent_RemoteEvent_87";  // ChangeLvl_fromHub01_toOutsiderDream
    private const string DreamLevel = "L_OutsiderDream_P";
    private const string DreamObjective = "OutsiderDream_Objectives.OutsiderDream";

    /// <summary>
    /// Starts the Outsider dream, the visit between the Prison and Mission 1: hides its played conversations, resets its
    /// objective, discards its saved level state and fires the game's own travel event. Returns once the load has begun;
    /// use <see cref="WaitUntilOutsiderDreamLoadedAsync"/> to wait for the level.
    /// </summary>
    /// <remarks>
    /// The dream ends the way it always does: it takes the player to the first hub visit's bedroom, marks that chapter and
    /// puts a rune up for sale. Sending the player somewhere else afterwards is the caller's job. The dream's script also
    /// gives Blink level 1. Inventory, powers and upgrades come back at the end, but the dream's rune is given again, and
    /// the first hub visit's chapter, its chapter log, a visit flag and the "(Optional) The Rune" objective are left
    /// behind; loading a save made before the call undoes all of it.
    /// </remarks>
    /// <exception cref="BridgeException">A step failed.</exception>
    public async Task StartOutsiderDreamAsync()
    {
        await _dialogue.HideAsync("L_OutsiderDream");
        await _objectives.ResetInstancesAsync(DreamObjective);
        await _levelStates.DiscardIfKnownAsync([DreamLevel]);
        (await _bridge.RunAsync("function.call", $"{GamePaths.MainSequence}.{DreamStartEvent}", "ForceActivateOutput", "0")).RequireOk();
    }

    private const string DreamStartName = "ChangeLvl_fromHub01_toOutsiderDream";
    private const string DreamExitName = "ChangeLvl_fromOutsiderDream_toHubSleep01";

    // The first hub visit's bed: the "activate remote event" node in each hub level that can start the dream.
    private static readonly string[] DreamBedNodes =
    [
        "L_Pub_Day_P.TheWorld:PersistentLevel.Main_Sequence.SeqAct_ActivateRemoteEvent_18",
        "L_Pub_Night_P.TheWorld:PersistentLevel.Main_Sequence.SeqAct_ActivateRemoteEvent_14",
    ];

    /// <summary>
    /// Makes the first hub visit's bed skip the Outsider dream, or lets it start the dream again. When skipped, sleeping
    /// calls the dream's exit instead: the player wakes in the bedroom with the visit's usual flags and objectives, and the
    /// dream never loads. The change is to the loaded hub level, so call it again after every load.
    /// </summary>
    /// <remarks>
    /// The skip gives nothing the dream gives: no Blink, rune or Heart, and the mana bar and hand mark stay hidden. See
    /// <see cref="Grants.GiveHeartAsync"/>, <see cref="Player.ShowHudAsync"/> and <see cref="Player.SetHandMarkAsync"/>.
    /// </remarks>
    /// <param name="skip">True to skip the dream.</param>
    /// <returns>True if a loaded bed now does what was asked; false if no level with that bed is loaded.</returns>
    /// <exception cref="BridgeException">The bed was found but could not be changed.</exception>
    public async Task<bool> SetOutsiderDreamSkippedAsync(bool skip)
    {
        bool found = false;
        foreach (string node in DreamBedNodes)
        {
            var name = await _bridge.RunAsync("property.get", node, "EventName");
            // The same node name can exist with another purpose, so only touch one that calls the dream or its exit.
            if (!name.IsOk || name.Output is not (DreamStartName or DreamExitName)) continue;
            (await _bridge.RunAsync("property.set", node, "EventName", skip ? DreamExitName : DreamStartName)).RequireOk();
            found = true;
        }
        return found;
    }

    /// <summary>Waits until the Outsider dream is in play, like <see cref="WaitUntilLoadedAsync"/>.</summary>
    /// <param name="timeout">How long to wait. Defaults to 5 minutes.</param>
    /// <param name="cancellation">Stops waiting.</param>
    /// <exception cref="BridgeException">The level did not load in time.</exception>
    public Task WaitUntilOutsiderDreamLoadedAsync(TimeSpan? timeout = null, CancellationToken cancellation = default) =>
        WaitForMapAsync(map => map == DreamLevel, DreamLevel, timeout, cancellation);

    /// <summary>
    /// Shows the parts of the HUD and the hand mark that the Prison's script hides, using the Prison's own events. It does not
    /// give gear back: the Prison takes weapons, ammo and adrenaline, and whether they return is the caller's choice
    /// (<see cref="Inventory.BackupAndClearAsync"/> before the start, <see cref="Inventory.RestoreFromBackupAsync"/> after).
    /// Only works while the Prison is loaded; failures are ignored.
    /// </summary>
    public async Task RestorePrisonHudAsync() =>
        await _bridge.RunBatchAsync(
        [
            new BridgeCommand("function.call", PrisonHudEvents + "5", "ForceActivateOutput", "0"),
            new BridgeCommand("function.call", PrisonHudEvents + "17", "ForceActivateOutput", "0"),
            new BridgeCommand("function.call", GiveMyUi, "ForceActivateOutput", "0"),
            new BridgeCommand("property.set", PrisonHandNode, "ScalarValue", HandMarkVisible),
            new BridgeCommand("function.call", PrisonHandNode, "ForceActivateInput", "0"),
        ]);

    /// <summary>
    /// Starts a Flooded District replay where Corvo wakes up trapped, instead of after the long opening scene (about 142 s
    /// before control, about 30 s with this). Fires the intro's own exit trigger, the node its last scene would fire, then waits
    /// for the street level. The game takes the player's weapons and ammo at the start and keeps them in its inventory backup,
    /// which <see cref="Inventory.RestoreFromBackupAsync"/> gives back. Call it after <see cref="WaitUntilLoadedAsync"/>.
    /// </summary>
    /// <param name="timeout">How long to wait for the intro to be ready and then for the street level. Defaults to 90 seconds.</param>
    /// <param name="cancellation">Stops waiting.</param>
    /// <returns>True if the intro was skipped and the street level is in play.</returns>
    public async Task<bool> SkipFloodedIntroAsync(TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(90));

        // The intro's exit is a "fire remote event" node in the intro level (ChangeLvl_fromFIntro_toFStreets1).
        string? exit = null;
        while (exit is null && DateTime.UtcNow < deadline)
        {
            var found = await _bridge.RunAsync("object.find", "*", "SeqAct_ActivateRemoteEvent", "400");
            if (found.IsOk)
                exit = found.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim())
                    .Select(line => line[(line.IndexOf(' ') + 1)..])
                    .FirstOrDefault(path => path.StartsWith("L_Flooded_FIntro_P.", StringComparison.Ordinal) && path.EndsWith(".SeqAct_ActivateRemoteEvent_9", StringComparison.Ordinal));
            if (exit is null) await Task.Delay(PollInterval, cancellation);
        }
        if (exit is null) return false;

        // Let the opening scene start before leaving it (tested: about 12 to 15 s after the start).
        await Task.Delay(SettleTime, cancellation);
        (await _bridge.RunAsync("function.call", exit, "ForceActivateInput", "0")).RequireOk();

        // The level change blocks the game thread. Wait until the street level is the map and the game answers steadily.
        DateTime? respondingSince = null;
        while (DateTime.UtcNow < deadline)
        {
            DateTime asked = DateTime.UtcNow;
            var committed = await _bridge.RunAsync("property.get", WorldInfo, "CommittedPersistentLevelName");
            DateTime answered = DateTime.UtcNow;
            bool inPlay = committed.IsOk && committed.Output == "L_Flooded_FStreets_P" && answered - asked < SlowAnswer;
            respondingSince = inPlay ? respondingSince ?? answered : null;
            if (respondingSince is { } since && answered - since >= SettleTime) return true;
            await Task.Delay(PollInterval, cancellation);
        }
        return false;
    }

    private const string PrisonScript = "L_Prison_Script.TheWorld:PersistentLevel.Main_Sequence";
    private static readonly string[] PrisonOpeningScenes = [PrisonScript + ".SeqAct_Interp_3", PrisonScript + ".SeqAct_Interp_1"];
    private const string PrisonWakesEvent = PrisonScript + ".=Soirees=.SeqEvent_RemoteEvent_74";  // Soiree_PlayerWakes_Play

    /// <summary>
    /// Starts a Prison replay at the cell wake-up instead of the interrogation: stops the opening scenes and plays the
    /// "player wakes" scene, after which the player has control in the cell corridor. Call it after
    /// <see cref="WaitUntilLoadedAsync"/>; it waits for the opening scene to start, and gives up quietly if it never does.
    /// </summary>
    /// <param name="timeout">How long to wait for the opening scene. Defaults to 40 seconds.</param>
    /// <param name="cancellation">Stops waiting.</param>
    /// <returns>True if the interrogation was skipped.</returns>
    public async Task<bool> SkipPrisonInterrogationAsync(TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(40));
        while (DateTime.UtcNow < deadline)
        {
            var playing = await _bridge.RunBatchAsync(PrisonOpeningScenes.Select(scene => new BridgeCommand("property.get", scene, "bIsPlaying")).ToList());
            if (playing.Any(result => result.IsOk && result.Output == "True"))
            {
                // Stop each scene (input 2), then let the game play its own wake-up.
                var stop = PrisonOpeningScenes.Select(scene => new BridgeCommand("function.call", scene, "ForceActivateInput", "2")).ToList();
                stop.Add(new BridgeCommand("function.call", PrisonWakesEvent, "ForceActivateOutput", "0"));
                await _bridge.RunBatchAsync(stop);
                return true;
            }
            await Task.Delay(PollInterval, cancellation);
        }
        return false;
    }

    /// <summary>
    /// Waits until the mission's first level is in play: it is the committed map and the game has kept answering quickly
    /// for a few seconds. The map commits just before the "Press any key" screen, which blocks the game thread until the
    /// player dismisses it, so a long wait is normal.
    /// </summary>
    /// <remarks>If the player is already in that map, for example when restarting the same mission, this returns early.</remarks>
    /// <param name="mission">The mission.</param>
    /// <param name="timeout">How long to wait. Defaults to 5 minutes.</param>
    /// <param name="cancellation">Stops waiting.</param>
    /// <exception cref="BridgeException">The level did not load in time.</exception>
    public Task WaitUntilLoadedAsync(Mission mission, TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        var definition = MissionDefinition.For(mission);
        return WaitForMapAsync(map => map == definition.FirstLevel || map == definition.AlternateFirstLevel
            || (_startedAtStreets && mission == Mission.FloodedDistrict && map == FloodedStreets), definition.FirstLevel, timeout, cancellation);
    }

    private async Task WaitForMapAsync(Func<string, bool> isTarget, string level, TimeSpan? timeout, CancellationToken cancellation)
    {
        TimeSpan limit = timeout ?? DefaultLoadTimeout;
        DateTime deadline = DateTime.UtcNow + limit;
        DateTime? respondingSince = null;

        while (DateTime.UtcNow < deadline)
        {
            DateTime asked = DateTime.UtcNow;
            var committed = await _bridge.RunAsync("property.get", WorldInfo, "CommittedPersistentLevelName");
            DateTime answered = DateTime.UtcNow;

            bool inPlay = committed.IsOk && isTarget(committed.Output) && answered - asked < SlowAnswer;
            respondingSince = inPlay ? respondingSince ?? answered : null;
            if (respondingSince is { } since && answered - since >= SettleTime) return;
            await Task.Delay(PollInterval, cancellation);
        }
        throw new BridgeException($"{level} did not load within {limit.TotalSeconds:0} seconds");
    }
}
