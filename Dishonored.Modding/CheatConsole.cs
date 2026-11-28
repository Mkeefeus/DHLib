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
        string manager = (await bridge.RunAsync("property.get", Controller, "CheatManager")).RequireOk();
        if (manager == "None")
        {
            string created = (await bridge.RunAsync("object.construct", "DishonoredGame.DishonoredCheatManager", Controller)).RequireOk();
            (await bridge.RunAsync("property.set", Controller, "CheatManager", created[(created.IndexOf(' ') + 1)..])).RequireOk();
        }
        foreach (string command in commands) (await bridge.RunAsync("console.run", command)).RequireOk();
    }
}
