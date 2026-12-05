using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Loads package files that the current level did not load.</summary>
/// <remarks>
/// <para>
/// Script loads such as <c>DynamicLoadObject</c> never read a package file in this game, so an object that the current
/// level does not use cannot be found by name. This loads the file with the engine's own loader, as the game does for
/// the seek-free packages its inventory needs.
/// </para>
/// <para>
/// Only standalone packages can be loaded: the files in <c>DishonoredGame\CookedPCConsole</c>, such as
/// <c>Blueprints_twk_Abst_SF</c>, which holds the blueprints and the rewire tool. Most objects of a level, such as its
/// pickups, are only inside the level's own file.
/// </para>
/// <para>
/// A loaded object that nothing refers to is freed at the next garbage collection, so use it in the same frame. A call
/// such as <see cref="Grants.GiveItemAsync"/> with <c>loadPackage</c> does both in one step.
/// </para>
/// </remarks>
public sealed class Packages
{
    private readonly BridgeClient _bridge;

    internal Packages(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Loads a package file. Loading one that is already loaded is safe.</summary>
    /// <param name="fileName">The file name without <c>.upk</c>, such as <c>Blueprints_twk_Abst_SF</c>.</param>
    /// <returns>The loaded package's path.</returns>
    /// <exception cref="BridgeException">
    /// There is no such file, the engine could not load it, or the bridge is too old to load packages.
    /// </exception>
    public async Task<string> LoadAsync(string fileName) =>
        (await _bridge.RunAsync("package.load", fileName)).RequireOk();

    /// <summary>
    /// The standalone package file that holds an object: its top package with <c>_SF</c> added, which is how the game names
    /// them. For example <c>Blueprints_twk_Abst_SF</c> for <c>Blueprints_twk_Abst.AbstractItems.RewireTool_AbsItm</c>.
    /// </summary>
    /// <param name="objectPath">The object's path.</param>
    public static string SeekFreeFileOf(string objectPath)
    {
        int dot = objectPath.IndexOf('.');
        if (dot <= 0) throw new ArgumentException($"expected Package.Name: {objectPath}", nameof(objectPath));
        return objectPath[..dot] + "_SF";
    }
}
