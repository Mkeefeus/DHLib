using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>
/// Runs commands that need the game's cheat manager. The player controller is re-created on every load and starts
/// without one, so it is checked each time.
/// </summary>
internal sealed class CheatConsole(BridgeClient bridge)
{
    private const string Controller = GamePaths.PersistentLevel + ".DishonoredPlayerController";

    public async Task RunAsync(params string[] commands)
    {
        await PrepareAsync();
        foreach (string command in commands) (await bridge.RunAsync("console.run", command)).RequireOk();
    }

    /// <summary>Creates the cheat manager if it is missing. Call this before a batch that uses <c>console.run</c>.</summary>
    /// <returns>
    /// A check to put before <c>console.run</c> in a batch that stops on errors. It fails if a load has removed the cheat
    /// manager since this call. Without it, the console command would do nothing and still report success.
    /// </returns>
    public async Task<BridgeCommand> PrepareAsync()
    {
        string manager = (await bridge.RunAsync("property.get", Controller, "CheatManager")).RequireOk();
        if (manager == "None")
        {
            string created = (await bridge.RunAsync("object.construct", "DishonoredGame.DishonoredCheatManager", Controller)).RequireOk();
            string path = created[(created.IndexOf(' ') + 1)..];
            manager = (await bridge.RunAsync("property.set", Controller, "CheatManager", path)).RequireOk();
        }
        return new BridgeCommand("property.expect", Controller, "CheatManager", manager);
    }
}
