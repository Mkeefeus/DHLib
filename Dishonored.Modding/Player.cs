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

    private static float Float(Match match, int group) => float.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static int Int(Match match, int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"X=(-?[\d.e+-]+),\s*Y=(-?[\d.e+-]+),\s*Z=(-?[\d.e+-]+)")]
    private static partial Regex PositionPattern();

    [GeneratedRegex(@"Pitch=(-?\d+),\s*Yaw=(-?\d+),\s*Roll=(-?\d+)")]
    private static partial Regex RotationPattern();
}
