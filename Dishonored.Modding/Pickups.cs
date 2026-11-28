using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Identifies a placed pickup by level package and actor name.</summary>
/// <param name="Package">Level package, such as <c>L_Bridge_Part1a_Script</c>.</param>
/// <param name="Name">Actor name, such as <c>DisAbstractItemPickup_43</c>.</param>
public readonly record struct PickupId(string Package, string Name)
{
    /// <summary>The full engine path of the actor.</summary>
    public string ObjectPath => $"{GamePaths.LevelOf(Package)}.{Name}";

    /// <summary>Parses the <c>Package.Name</c> form used in the location tables.</summary>
    /// <param name="text">The text to parse.</param>
    /// <exception cref="FormatException">The text is not in that form.</exception>
    public static PickupId Parse(string text)
    {
        int dot = text.IndexOf('.');
        if (dot <= 0 || dot == text.Length - 1 || text.IndexOf('.', dot + 1) >= 0)
            throw new FormatException($"expected Package.Name: {text}");
        return new PickupId(text[..dot], text[(dot + 1)..]);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Package}.{Name}";
}

/// <summary>Where a pickup stands right now.</summary>
public enum PickupState
{
    /// <summary>The pickup's level is not loaded, so its state is unknown.</summary>
    LevelNotLoaded,

    /// <summary>The pickup is in the world.</summary>
    Present,

    /// <summary>The level is loaded and the pickup has been removed.</summary>
    Removed,
}

/// <summary>Checks and destroys placed pickups.</summary>
public sealed class Pickups
{
    private const int MaxDestroyAttempts = 3;
    private const int ChecksPerAttempt = 10;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(100);

    private readonly BridgeClient _bridge;

    internal Pickups(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Returns the state of one pickup.</summary>
    /// <param name="pickup">The pickup.</param>
    public async Task<PickupState> GetStateAsync(PickupId pickup) => (await GetStatesAsync([pickup]))[pickup];

    /// <summary>Returns the state of several pickups, read in one game frame.</summary>
    /// <param name="pickups">The pickups.</param>
    public async Task<IReadOnlyDictionary<PickupId, PickupState>> GetStatesAsync(IReadOnlyCollection<PickupId> pickups)
    {
        var ordered = pickups.Distinct().ToList();
        var commands = new List<BridgeCommand>(ordered.Count * 2);
        foreach (var pickup in ordered)
        {
            commands.Add(new BridgeCommand("property.get", GamePaths.LevelOf(pickup.Package), "ObjectFlags"));
            commands.Add(new BridgeCommand("property.get", pickup.ObjectPath, "bDeleteMe"));
        }
        var results = await _bridge.RunBatchAsync(commands);

        var states = new Dictionary<PickupId, PickupState>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            BridgeResult level = results[i * 2], actor = results[i * 2 + 1];
            if (level.Status == BridgeStatus.TimedOut || actor.Status == BridgeStatus.TimedOut)
                throw new BridgeException("timed out reading pickup state");
            states[ordered[i]] =
                !level.IsOk ? PickupState.LevelNotLoaded
                : actor.IsOk && actor.Output == "False" ? PickupState.Present
                : PickupState.Removed;  // a restored level can leave destroyed pickups out of the actor list
        }
        return states;
    }

    /// <summary>
    /// Destroys pickups with the engine's own destroy action and verifies the result, retrying if needed.
    /// A pickup whose level is not loaded is left alone and reported as <see cref="PickupState.LevelNotLoaded"/>.
    /// </summary>
    /// <param name="pickups">The pickups to destroy.</param>
    /// <returns>The final state of each pickup.</returns>
    public async Task<IReadOnlyDictionary<PickupId, PickupState>> DestroyAsync(IReadOnlyCollection<PickupId> pickups)
    {
        var states = await GetStatesAsync(pickups);
        for (int attempt = 0; attempt < MaxDestroyAttempts; attempt++)
        {
            var present = states.Where(entry => entry.Value == PickupState.Present).Select(entry => entry.Key).ToList();
            if (present.Count == 0) break;

            await FireDestroyAsync(present);
            for (int check = 0; check < ChecksPerAttempt; check++)
            {
                await Task.Delay(CheckInterval);
                states = await GetStatesAsync(pickups);
                if (!states.Values.Contains(PickupState.Present)) return states;
            }
        }
        return states;
    }

    private async Task FireDestroyAsync(IReadOnlyList<PickupId> targets)
    {
        string node = await KismetAction.CreateAsync(_bridge, "Engine.SeqAct_Destroy");
        var commands = new List<BridgeCommand> { KismetAction.Attach(node) };
        commands.AddRange(targets.Select(target => new BridgeCommand("array.append", node, "Targets", target.ObjectPath)));
        commands.Add(KismetAction.Activate(node));
        foreach (var result in await _bridge.RunBatchAsync(commands, stopOnError: true)) result.RequireOk();
    }
}
