using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>
/// The game saves a level's state (pickups, doors, NPCs, corpses) when the player leaves it, and restores that state on
/// return. Discarding it makes the level load fresh.
/// </summary>
/// <remarks>
/// A discard only counts if it runs after the last save load and before the level is entered. A load replaces memory
/// with the save's own snapshots. A mission start also saves the hub, so to reset the hub, discard while inside the mission.
/// </remarks>
public sealed class LevelStates
{
    private const string DiscardOne = "DishonoredGame.DisSeqAct_DiscardLevelState";
    private const string DiscardEverything = "DishonoredGame.DisSeqAct_DiscardAllLevelStates";

    private readonly BridgeClient _bridge;

    internal LevelStates(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Discards the saved state of each named level.</summary>
    /// <param name="levelNames">Level state keys, such as <c>L_TowerRtrn_Int_P</c>.</param>
    /// <exception cref="BridgeException">A level name is unknown to the engine, or the action failed.</exception>
    public async Task DiscardAsync(params string[] levelNames)
    {
        foreach (string levelName in levelNames)
        {
            string node = await KismetAction.CreateAsync(_bridge, DiscardOne);
            await RunAllAsync(
                new BridgeCommand("property.set", node, "m_LevelName", levelName),
                KismetAction.Attach(node),
                KismetAction.Activate(node));
        }
    }

    /// <summary>Discards the saved state of every level, including the hub.</summary>
    public async Task DiscardAllAsync()
    {
        string node = await KismetAction.CreateAsync(_bridge, DiscardEverything);
        await RunAllAsync(KismetAction.Attach(node), KismetAction.Activate(node));
    }

    /// <summary>
    /// Like <see cref="DiscardAsync"/>, but skips level names the engine has never seen: they cannot have saved state.
    /// </summary>
    /// <param name="levelNames">Level state keys.</param>
    public async Task DiscardIfKnownAsync(IEnumerable<string> levelNames)
    {
        foreach (string levelName in levelNames)
        {
            try
            {
                await DiscardAsync(levelName);
            }
            catch (BridgeException exception) when (exception.Message.Contains("name not in name table", StringComparison.Ordinal))
            {
            }
        }
    }

    private async Task RunAllAsync(params BridgeCommand[] commands)
    {
        foreach (var result in await _bridge.RunBatchAsync(commands, stopOnError: true)) result.RequireOk();
    }
}
