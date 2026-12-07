using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>A usable object placed in a loaded level, such as a bed, a door switch or a valve.</summary>
/// <param name="Actor">The actor's object path.</param>
/// <param name="X">X coordinate.</param>
/// <param name="Y">Y coordinate.</param>
/// <param name="Z">Z coordinate.</param>
public sealed record UsableObject(string Actor, float X, float Y, float Z)
{
    /// <summary>The straight-line distance to a point.</summary>
    /// <param name="x">X coordinate.</param>
    /// <param name="y">Y coordinate.</param>
    /// <param name="z">Z coordinate.</param>
    public float DistanceTo(float x, float y, float z) => MathF.Sqrt((X - x) * (X - x) + (Y - y) * (Y - y) + (Z - z) * (Z - z));
}

/// <summary>The prompt the game shows when the player looks at a usable object.</summary>
/// <param name="Name">The object's name, the first line.</param>
/// <param name="Text">
/// The action line. Key names in backquotes, such as <c>`GBA_Use`</c>, are drawn as the key the player has bound.
/// <c>&lt;br /&gt;</c> starts a second line, as the game shows a tap above a hold.
/// </param>
public sealed record UsablePrompt(string Name, string Text);

/// <summary>Finds usable objects, reads and changes their prompts and whether they can be used, and reports their use.</summary>
/// <remarks>
/// <para>
/// A usable object's prompt belongs to its tweak, which every object of the same kind shares: changing the prompt of one
/// bed changes it for every bed with that tweak. Changes live in memory, not in saves, but the next level save writes the
/// enabled state, so put back what the game had before the player can save or travel.
/// </para>
/// <para>
/// Keys can be taken from the game with <see cref="GameInput"/>, for example to add a hold action to an object. What the
/// object then does is the mod's decision.
/// </para>
/// </remarks>
public sealed partial class UsableObjects
{
    private const string UsableClass = "DishonoredUsableObject";
    private const string TweakProperty = "m_pUsableObjTweaks";
    private const string PromptProperty = "m_pInteractableTweaks";
    private const string ToggleFunction = "OnToggle";
    private const string DeletedProperty = "bDeleteMe";  // set on an actor the game has destroyed but not yet cleaned up

    private readonly BridgeClient _bridge;
    private readonly GameEvents _events;
    private bool _watching;

    internal UsableObjects(BridgeClient bridge, GameEvents events)
    {
        _bridge = bridge;
        _events = events;
    }

    /// <summary>
    /// Raised with the actor's path when the game switches a usable object on or off (its <c>OnToggle</c>, called by the
    /// level's scripts). <see cref="SetEnabledAsync"/> writes the property directly and does not raise it. Only after
    /// <see cref="WatchTogglesAsync"/>. Handlers must be quick.
    /// </summary>
    public event Action<string>? Toggled;

    /// <summary>Finds the usable objects in the loaded levels that use a tweak.</summary>
    /// <remarks>
    /// Destroyed actors are left out. A level script can destroy a usable object and use another in its place (the hub's
    /// visit 2 does this with Corvo's bed), and the destroyed one stays findable, still answering property reads, until
    /// the engine cleans it up.
    /// </remarks>
    /// <param name="tweak">The tweak's path, such as <c>Hub_Twk.mattress_01_twk</c>.</param>
    /// <param name="searchLimit">How many usable objects to look through. Default 1500.</param>
    /// <returns>The objects, in the order the game lists them.</returns>
    /// <exception cref="BridgeException">The game did not answer.</exception>
    public async Task<IReadOnlyList<UsableObject>> FindAsync(string tweak, int searchLimit = 1500)
    {
        string found = (await _bridge.RunAsync("object.find", "*", UsableClass, searchLimit.ToString(CultureInfo.InvariantCulture))).RequireOk();
        string[] actors = found.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(UsableClass + " ", StringComparison.Ordinal))
            .Select(line => line[(UsableClass.Length + 1)..].Trim())
            .Where(path => path.Contains("TheWorld", StringComparison.Ordinal))  // placed actors, not class defaults or archetypes
            .ToArray();
        if (actors.Length == 0) return [];

        var tweaks = await _bridge.RunBatchAsync(actors.Select(actor => new BridgeCommand("property.get", actor, TweakProperty)).ToList());
        var matching = actors.Where((_, i) => tweaks[i].IsOk && tweaks[i].Output == tweak).ToList();
        if (matching.Count == 0) return [];

        // Location and the deleted flag of each match, in one batch: two commands per actor.
        var reads = await _bridge.RunBatchAsync(matching.SelectMany(actor => new[]
        {
            new BridgeCommand("property.get", actor, "Location"),
            new BridgeCommand("property.get", actor, DeletedProperty),
        }).ToList());
        var result = new List<UsableObject>();
        for (int i = 0; i < matching.Count; i++)
        {
            var place = reads[2 * i];
            var deleted = reads[2 * i + 1];
            if (!deleted.IsOk || deleted.Output == "True") continue;
            Match m = place.IsOk ? LocationPattern().Match(place.Output) : Match.Empty;
            if (m.Success) result.Add(new UsableObject(matching[i], Float(m, 1), Float(m, 2), Float(m, 3)));
        }
        return result;
    }

    /// <summary>Reads whether each object can be used.</summary>
    /// <param name="actors">The actors' paths.</param>
    /// <returns>
    /// One value per actor: its state, or null if the actor is gone (its level was unloaded, or the game destroyed it).
    /// </returns>
    public async Task<IReadOnlyList<bool?>> ReadEnabledAsync(IReadOnlyList<string> actors)
    {
        if (actors.Count == 0) return [];
        var read = await _bridge.RunBatchAsync(actors.SelectMany(actor => new[]
        {
            new BridgeCommand("property.get", actor, "m_bEnabled"),
            new BridgeCommand("property.get", actor, DeletedProperty),
        }).ToList());
        var states = new List<bool?>(actors.Count);
        for (int i = 0; i < actors.Count; i++)
        {
            var enabled = read[2 * i];
            var deleted = read[2 * i + 1];
            bool gone = !enabled.IsOk || !deleted.IsOk || deleted.Output == "True";
            states.Add(gone ? null : enabled.Output == "True");
        }
        return states;
    }

    /// <summary>Makes objects usable or not, in one game frame. A disabled object shows no prompt.</summary>
    /// <param name="states">Each actor's path and its new state.</param>
    /// <exception cref="BridgeException">An actor could not be changed.</exception>
    public async Task SetEnabledAsync(IReadOnlyDictionary<string, bool> states)
    {
        if (states.Count == 0) return;
        var results = await _bridge.RunBatchAsync(
            states.Select(state => new BridgeCommand("property.set", state.Key, "m_bEnabled", state.Value ? "True" : "False")).ToList());
        foreach (var result in results) result.RequireOk();
    }

    /// <summary>Reads the prompt of a tweak.</summary>
    /// <param name="tweak">The tweak's path, such as <c>Hub_Twk.mattress_01_twk</c>.</param>
    /// <exception cref="BridgeException">The tweak is not loaded or has no prompt.</exception>
    public async Task<UsablePrompt> ReadPromptAsync(string tweak)
    {
        string prompt = await PromptOfAsync(tweak);
        var read = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", prompt, "m_Name"),
            new BridgeCommand("property.get", prompt, "m_InteractText"),
        ], stopOnError: true);
        foreach (var result in read) result.RequireOk();
        return new UsablePrompt(Unquote(read[0].Output), Unquote(read[1].Output));
    }

    /// <summary>Changes the prompt of a tweak, for every object that uses it, in one game frame.</summary>
    /// <param name="tweak">The tweak's path.</param>
    /// <param name="prompt">The new prompt. A single space shows nothing.</param>
    /// <exception cref="BridgeException">The tweak is not loaded or has no prompt.</exception>
    public async Task SetPromptAsync(string tweak, UsablePrompt prompt)
    {
        string target = await PromptOfAsync(tweak);
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", target, "m_Name", prompt.Name),
            new BridgeCommand("property.set", target, "m_InteractText", prompt.Text),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
    }

    /// <summary>Starts raising <see cref="Toggled"/>. Safe to call more than once. The watch survives loads.</summary>
    /// <exception cref="BridgeException">The bridge refused the watch.</exception>
    public async Task WatchTogglesAsync()
    {
        await _events.StartAsync();
        if (_watching) return;
        (await _bridge.RunAsync("events.watch", UsableClass, ToggleFunction)).RequireOk();
        _events.ScriptEvent += OnScriptEvent;
        _watching = true;
    }

    /// <summary>Stops raising <see cref="Toggled"/>. This removes every bridge watch on the usable object class.</summary>
    /// <exception cref="BridgeException">The bridge refused the call.</exception>
    public async Task StopWatchingTogglesAsync()
    {
        if (!_watching) return;
        _events.ScriptEvent -= OnScriptEvent;
        _watching = false;
        (await _bridge.RunAsync("events.unwatch", UsableClass)).RequireOk();
    }

    private void OnScriptEvent(GameEvent gameEvent)
    {
        if (gameEvent.ClassName == UsableClass && gameEvent.FunctionName == ToggleFunction) Toggled?.Invoke(gameEvent.ObjectPath);
    }

    private async Task<string> PromptOfAsync(string tweak)
    {
        string prompt = (await _bridge.RunAsync("property.get", tweak, PromptProperty)).RequireOk();
        if (prompt is "" or "None") throw new BridgeException($"{tweak} has no prompt");
        return prompt;
    }

    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;

    private static float Float(Match match, int group) => float.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"X=(-?[\d.e+-]+),\s*Y=(-?[\d.e+-]+),\s*Z=(-?[\d.e+-]+)")]
    private static partial Regex LocationPattern();
}
