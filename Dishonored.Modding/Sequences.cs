using System.Globalization;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>
/// Fires nodes of the game's own Kismet sequences, the scripts that run missions, hubs and travel. Only fire nodes that lead
/// nowhere dangerous: a level change node fired at the wrong time can soft-lock the game.
/// </summary>
public sealed class Sequences
{
    private readonly BridgeClient _bridge;

    internal Sequences(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Activates one of a node's inputs, as if the link into it had fired.</summary>
    /// <param name="node">The node's full path. <see cref="GamePaths.MainSequence"/> and <see cref="GamePaths.SequenceOf"/> help build it.</param>
    /// <param name="input">The input's index.</param>
    public async Task FireInputAsync(string node, int input = 0) =>
        (await _bridge.RunAsync("function.call", node, "ForceActivateInput", input.ToString(CultureInfo.InvariantCulture))).RequireOk();

    /// <summary>Activates one of a node's outputs, so whatever it links to runs.</summary>
    /// <param name="node">The node's full path.</param>
    /// <param name="output">The output's index.</param>
    public async Task FireOutputAsync(string node, int output = 0) =>
        (await _bridge.RunAsync("function.call", node, "ForceActivateOutput", output.ToString(CultureInfo.InvariantCulture))).RequireOk();
}
