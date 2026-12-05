using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Where the player stands and which way they face.</summary>
/// <param name="X">X coordinate.</param>
/// <param name="Y">Y coordinate.</param>
/// <param name="Z">Z coordinate.</param>
/// <param name="Pitch">Pitch, in engine rotation units (65536 is a full turn).</param>
/// <param name="Yaw">Yaw, in engine rotation units.</param>
/// <param name="Roll">Roll, in engine rotation units.</param>
public readonly record struct PlayerPlacement(float X, float Y, float Z, int Pitch, int Yaw, int Roll)
{
    /// <summary>The placement as the game's <c>BugItGo</c> command takes it: <c>x y z pitch yaw roll</c>.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X} {Y} {Z} {Pitch} {Yaw} {Roll}");
}

/// <summary>What the player is doing and looking at, read in one game frame.</summary>
/// <param name="Map">The map, such as <c>L_Pub_Day_P</c>.</param>
/// <param name="IsFree">True if the game is not paused, no cutscene runs, movement is not blocked and the player has a body.
/// Unlike <see cref="Player.HasControlAsync"/>, a faded-out screen does not count.</param>
/// <param name="X">X coordinate of the player.</param>
/// <param name="Y">Y coordinate.</param>
/// <param name="Z">Z coordinate.</param>
/// <param name="CrosshairActor">The actor under the crosshair that the player could use, or null if none.</param>
public sealed record PlayerView(string Map, bool IsFree, float X, float Y, float Z, string? CrosshairActor);

/// <summary>Reads where the player is and moves them.</summary>
public sealed partial class Player
{
    private readonly BridgeClient _bridge;
    private readonly CheatConsole _console;

    internal Player(BridgeClient bridge, CheatConsole console)
    {
        _bridge = bridge;
        _console = console;
    }

    /// <summary>The map the game is in, such as <c>L_Pub_Day_P</c>.</summary>
    /// <exception cref="BridgeException">The game did not answer, for example during a load.</exception>
    public async Task<string> CurrentMapAsync() =>
        (await _bridge.RunAsync("property.get", GamePaths.WorldInfo, "CommittedPersistentLevelName")).RequireOk();

    /// <summary>True if a streamed level package, such as a hub visit's script level, is loaded.</summary>
    /// <param name="package">The package name.</param>
    public async Task<bool> IsLevelLoadedAsync(string package) =>
        (await _bridge.RunAsync("property.get", GamePaths.LevelOf(package), "ObjectFlags")).IsOk;

    /// <summary>The player's position and facing, or null if the game did not answer.</summary>
    public async Task<PlayerPlacement?> ReadPlacementAsync()
    {
        var read = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", GamePaths.PlayerPawn, "Location"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "Rotation"),
        ]);
        if (!read[0].IsOk || !read[1].IsOk) return null;
        Match place = PositionPattern().Match(read[0].Output);
        Match turn = RotationPattern().Match(read[1].Output);
        if (!place.Success || !turn.Success) return null;
        return new PlayerPlacement(Float(place, 1), Float(place, 2), Float(place, 3), Int(turn, 1), Int(turn, 2), Int(turn, 3));
    }

    /// <summary>Moves the player, then puts them back on their feet (the game's <c>BugItGo</c>, then <c>Walk</c>).</summary>
    /// <param name="to">Where to put them.</param>
    public Task TeleportAsync(PlayerPlacement to) => _console.RunAsync($"BugItGo {to}", "Walk");

    /// <summary>
    /// Shows the whole HUD, including the mana bar, and enables the power wheel and journal, with the game's own
    /// <c>Debug_GiveMeMyUI</c> event. The result is saved with the game.
    /// </summary>
    public async Task ShowHudAsync() =>
        (await _bridge.RunAsync("function.call", GamePaths.MainSequence + ".SeqEvent_RemoteEvent_66", "ForceActivateOutput", "0")).RequireOk();

    /// <summary>
    /// Shows or hides the Outsider's mark on the left hand. The value lives in the running game, not in the save, so apply
    /// it again when it matters.
    /// </summary>
    /// <param name="visible">True to show the mark.</param>
    public async Task SetHandMarkAsync(bool visible) =>
        (await _bridge.RunAsync("function.call", "Twk_Pawn_Corvo.PlayerArms_Tatoo_inst", "SetScalarParameterValue",
            "F_Firy_Amount", visible ? "0.995999" : "0")).RequireOk();

    /// <summary>
    /// True if the player can move: no cutscene, movement not blocked, and the screen not faded out. False while the game is
    /// loading or does not answer.
    /// </summary>
    public async Task<bool> HasControlAsync()
    {
        var state = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", GamePaths.PlayerController, "bCinematicMode"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "bIgnoreMoveInput"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "PlayerCamera"),
        ]);
        if (state.Any(result => !result.IsOk)) return false;
        if (state[0].Output != "False" || state[1].Output != "0") return false;

        var fade = await _bridge.RunAsync("property.get", state[2].Output, "FadeAmount");
        return fade.IsOk && float.TryParse(fade.Output, CultureInfo.InvariantCulture, out float amount) && amount < 0.05f;
    }

    /// <summary>The map, whether the player is free to act, where they stand and what usable actor they look at.</summary>
    /// <returns>The view, or null if the game did not answer, for example during a load.</returns>
    public async Task<PlayerView?> ReadViewAsync()
    {
        var state = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", GamePaths.WorldInfo, "CommittedPersistentLevelName"),
            new BridgeCommand("property.get", GamePaths.WorldInfo, "Paused"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "bCinematicMode"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "bIgnoreMoveInput"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "Pawn"),
            new BridgeCommand("property.get", GamePaths.PlayerController, "m_pCrosshairActor"),
            new BridgeCommand("property.get", GamePaths.PlayerPawn, "Location"),
        ]);
        if (state.Take(6).Any(result => !result.IsOk)) return null;
        bool hasBody = state[4].Output != "None";
        bool free = state[1].Output == "False" && state[2].Output == "False" && state[3].Output == "0" && hasBody;
        Match place = state[6].IsOk ? PositionPattern().Match(state[6].Output) : Match.Empty;
        (float x, float y, float z) = place.Success ? (Float(place, 1), Float(place, 2), Float(place, 3)) : (0f, 0f, 0f);
        string? crosshair = state[5].Output is "" or "None" ? null : state[5].Output;
        return new PlayerView(state[0].Output, free && place.Success, x, y, z, crosshair);
    }

    /// <summary>
    /// True if the player's adrenaline is enabled (<c>m_bAdrenalineEnabled</c>). The Prison's script turns it off on level
    /// load, and the game's gear backup does not hold it.
    /// </summary>
    /// <exception cref="BridgeException">The game did not answer.</exception>
    public async Task<bool> IsAdrenalineEnabledAsync() =>
        (await _bridge.RunAsync("property.get", GamePaths.PlayerPawn, Adrenaline)).RequireOk() == "True";

    /// <summary>Enables or disables adrenaline. The value is saved with the game.</summary>
    /// <param name="enabled">True to enable it.</param>
    /// <exception cref="BridgeException">The game did not answer.</exception>
    public async Task SetAdrenalineEnabledAsync(bool enabled) =>
        (await _bridge.RunAsync("property.set", GamePaths.PlayerPawn, Adrenaline, enabled ? "True" : "False")).RequireOk();

    private const string Adrenaline = "m_bAdrenalineEnabled";

    /// <summary>True if the player cannot be hurt (the cheat manager's <c>God</c>).</summary>
    public async Task<bool> IsGodModeAsync() =>
        (await _bridge.RunAsync("property.get", GamePaths.PlayerController, "bGodMode")).RequireOk() == "True";

    /// <summary>
    /// Turns god mode on or off and checks the result. <c>God</c> is a toggle, so it is only sent when the state differs.
    /// A load re-creates the player controller without it, so set it again after every load.
    /// </summary>
    /// <param name="on">True to make the player unhurtable.</param>
    /// <exception cref="BridgeException">The state did not change.</exception>
    public async Task SetGodModeAsync(bool on)
    {
        if (await IsGodModeAsync() == on) return;
        await _console.RunAsync("God");
        if (await IsGodModeAsync() != on) throw new BridgeException($"god mode is still {!on}");
    }

    /// <summary>
    /// True if everything but the player is frozen (the cheat manager's <c>PlayersOnly</c>), including a freeze that
    /// starts on the next frame.
    /// </summary>
    public async Task<bool> IsWorldFrozenAsync()
    {
        var state = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", GamePaths.WorldInfo, "bPlayersOnly"),
            new BridgeCommand("property.get", GamePaths.WorldInfo, "bPlayersOnlyPending"),
        ], stopOnError: true);
        return state.Any(result => result.RequireOk() == "True");
    }

    /// <summary>
    /// Freezes or unfreezes everything but the player and checks the result. NPCs, physics and scripts stop while it is on.
    /// <c>PlayersOnly</c> is a toggle, so it is only sent when the state differs. A load clears it.
    /// </summary>
    /// <param name="frozen">True to freeze the world.</param>
    /// <param name="ct">Cancels the wait for the change.</param>
    /// <exception cref="BridgeException">The state did not change within a second.</exception>
    public async Task SetWorldFrozenAsync(bool frozen, CancellationToken ct = default)
    {
        if (await IsWorldFrozenAsync() == frozen) return;
        await _console.RunAsync("PlayersOnly");
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (await IsWorldFrozenAsync() == frozen) return;
            await Task.Delay(50, ct);
        }
        throw new BridgeException($"the world is still {(frozen ? "running" : "frozen")}");
    }

    private static float Float(Match match, int group) => float.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static int Int(Match match, int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"X=(-?[\d.e+-]+),\s*Y=(-?[\d.e+-]+),\s*Z=(-?[\d.e+-]+)")]
    private static partial Regex PositionPattern();

    [GeneratedRegex(@"Pitch=(-?\d+),\s*Yaw=(-?\d+),\s*Roll=(-?\d+)")]
    private static partial Regex RotationPattern();
}
