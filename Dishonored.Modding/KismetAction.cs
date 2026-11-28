using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>
/// Runs an engine script action (a Kismet node) that the library creates itself.
/// Using the game's own actions means its bookkeeping runs as it would in normal play.
/// </summary>
internal static class KismetAction
{
    /// <summary>Creates an action node and returns its object path.</summary>
    public static async Task<string> CreateAsync(BridgeClient bridge, string classPath)
    {
        string created = (await bridge.RunAsync("object.construct", classPath)).RequireOk();  // "Class Path"
        return created[(created.IndexOf(' ') + 1)..];
    }

    /// <summary>The command that attaches a node to the world's main sequence, which it needs in order to run.</summary>
    public static BridgeCommand Attach(string node) =>
        new("property.set", node, "ParentSequence", GamePaths.MainSequence);

    /// <summary>The command that fires a node's first input.</summary>
    public static BridgeCommand Activate(string node) =>
        new("function.call", node, "ForceActivateInput", "0");
}
