using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>
/// Markers that the game keeps in its saves. A marker holds one ID, and loading a save brings back the ID it was saved
/// with. What an ID means is up to the caller.
/// </summary>
/// <remarks>
/// A marker is stored as an extra story flag entry. A new marker or ID only reaches a save file when the game next saves.
/// </remarks>
public sealed partial class SaveMarkers
{
    private const int MaxNameLength = 50;

    private readonly BridgeClient _bridge;

    internal SaveMarkers(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Gets a marker by name. This does not read or change the game.</summary>
    /// <param name="name">
    /// A name only your mod uses, such as <c>SF_MyMod</c>. It can have up to 50 letters, digits and underscores, must
    /// start with a letter, and cannot end with an underscore and digits. Capital letters make no difference.
    /// </param>
    /// <exception cref="ArgumentException">The name is not allowed, or is one of the game's own flag sets.</exception>
    public SaveMarker Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length > MaxNameLength || !NamePattern().IsMatch(name))
            throw new ArgumentException($"not a valid marker name: {name}", nameof(name));
        if (StoryFlags.IsGameFlagSet(name))
            throw new ArgumentException($"the game uses this name for its own flags: {name}", nameof(name));
        return new SaveMarker(_bridge, name);
    }

    // The engine stores "_12" at the end of a name as a number, so names like that are left out.
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(?<!_[0-9]+)\z")]
    private static partial Regex NamePattern();
}

/// <summary>One named marker. See <see cref="SaveMarkers"/>.</summary>
public sealed class SaveMarker
{
    private readonly BridgeClient _bridge;
    private readonly string _path;

    internal SaveMarker(BridgeClient bridge, string name)
    {
        _bridge = bridge;
        Name = name;
        _path = $"{name}.{name}";  // the game's flag set paths are package.set
    }

    /// <summary>The marker's name.</summary>
    public string Name { get; }

    /// <summary>Reads the marker from the game being played.</summary>
    /// <returns>The ID, or null if there is no marker.</returns>
    /// <exception cref="BridgeException">The marker could not be read, for example because there is no player.</exception>
    public async Task<Guid?> ReadAsync()
    {
        string id = (await _bridge.RunAsync("marker.get", GamePaths.PlayerPawn, _path)).RequireOk();
        return id == SaveMarkerChange.None ? null : Guid.ParseExact(id, "N");
    }

    /// <summary>Changes the marker, if it still has the ID you expect. The check and the change happen in one frame.</summary>
    /// <param name="from">The ID the marker should have now, or null for no marker.</param>
    /// <param name="to">The new ID.</param>
    /// <exception cref="ArgumentException">The new ID is empty.</exception>
    /// <exception cref="SaveMarkerChangedException">The marker did not have the expected ID. Nothing was changed.</exception>
    /// <exception cref="BridgeException">A step failed. Read the marker again before retrying.</exception>
    public async Task ChangeAsync(Guid? from, Guid to)
    {
        foreach (var result in await SaveMarkerChange.RunAsync(_bridge, [], Change(from, to))) result.RequireOk();
    }

    /// <summary>Describes a change to make together with a grant. Pass it to a call in <see cref="Grants"/>.</summary>
    /// <param name="from">The ID the marker should have now, or null for no marker.</param>
    /// <param name="to">The new ID.</param>
    /// <exception cref="ArgumentException">The new ID is empty.</exception>
    public SaveMarkerChange Change(Guid? from, Guid to)
    {
        if (to == Guid.Empty) throw new ArgumentException("the new ID cannot be empty", nameof(to));
        return new SaveMarkerChange(_path, from, to);
    }
}

/// <summary>A marker change to make in the same frame as a grant. Made by <see cref="SaveMarker.Change"/>.</summary>
public sealed class SaveMarkerChange
{
    internal const string None = "none";
    private const string ChangedPrefix = "changed: ";

    private readonly string _path;

    internal SaveMarkerChange(string path, Guid? from, Guid to)
    {
        _path = path;
        From = from;
        To = to;
    }

    /// <summary>The ID the marker should have before the change, or null for no marker.</summary>
    public Guid? From { get; }

    /// <summary>The new ID.</summary>
    public Guid To { get; }

    /// <summary>
    /// Runs commands in one frame and stops at the first that fails. With a change, the marker is checked before them
    /// and changed after them.
    /// </summary>
    /// <returns>The result of each command, in order, then the result of changing the marker if there is a change.</returns>
    /// <exception cref="SaveMarkerChangedException">The marker did not have the expected ID. No command ran.</exception>
    /// <exception cref="BridgeException">The marker could not be checked. No command ran.</exception>
    internal static async Task<IReadOnlyList<BridgeResult>> RunAsync(
        BridgeClient bridge, IReadOnlyList<BridgeCommand> commands, SaveMarkerChange? change)
    {
        if (change is null) return await bridge.RunBatchAsync(commands, stopOnError: true);

        string player = GamePaths.PlayerPawn;
        var results = await bridge.RunBatchAsync(
            [
                new("marker.expect", player, change._path, change.From?.ToString("N") ?? None),
                .. commands,
                new("marker.set", player, change._path, change.To.ToString("N")),
            ], stopOnError: true);

        // A timeout is left to the caller, because some of the commands may have run.
        BridgeResult check = results[0];
        if (check.Status == BridgeStatus.Failed)
        {
            if (!check.Output.StartsWith(ChangedPrefix, StringComparison.Ordinal)) check.RequireOk();
            string current = check.Output[ChangedPrefix.Length..];
            throw new SaveMarkerChangedException(change.From, current == None ? null : Guid.ParseExact(current, "N"));
        }
        return results.Skip(1).ToList();
    }
}

/// <summary>
/// The marker did not have the expected ID, so nothing was changed or given. This usually means a save was loaded.
/// </summary>
/// <param name="expected">The ID that was expected, or null for no marker.</param>
/// <param name="actual">The ID the marker had, or null for no marker.</param>
public sealed class SaveMarkerChangedException(Guid? expected, Guid? actual)
    : BridgeException($"the save marker is {actual?.ToString() ?? "missing"}, not {expected?.ToString() ?? "missing"}")
{
    /// <summary>The ID that was expected, or null for no marker.</summary>
    public Guid? Expected { get; } = expected;

    /// <summary>The ID the marker had, or null for no marker.</summary>
    public Guid? Actual { get; } = actual;
}
