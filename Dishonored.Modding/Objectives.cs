using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Resets and reveals a mission's objectives on a replay.</summary>
/// <remarks>
/// The game only adds an objective once, so on a replay the old instance is reused. The reset puts each objective back to
/// its first-run start state and hides the ones that are added later. The mission's own "add objective" actions still
/// fire, and <see cref="RevealAddedAsync"/> shows the objectives they added.
/// Hub objectives are never touched.
/// </remarks>
public sealed partial class Objectives
{
    private const string Component = GamePaths.PersistentLevel + ".DishonoredPlayerController.DisObjComp";
    private const int MaxAddNodes = 600;
    private static readonly Lazy<Dictionary<string, Dictionary<string, ObjectiveStart>>> StartStates = new(LoadStartStates);

    private readonly BridgeClient _bridge;

    internal Objectives(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Puts a mission's objectives back to their first-run state.</summary>
    /// <param name="mission">The mission.</param>
    /// <returns>How many objectives were reset.</returns>
    public async Task<int> ResetForMissionAsync(Mission mission)
    {
        var owned = await ReadOwnedAsync(mission);
        var startStates = StartStates.Value[((int)mission).ToString(CultureInfo.InvariantCulture)];
        var writes = new List<BridgeCommand>();

        foreach (var (objective, template) in owned)
        {
            var tasks = await ReadTasksAsync(objective);
            if (startStates.TryGetValue(template, out var start))
            {
                writes.Add(Set(objective, "m_ObjectiveState", start.State));
                writes.Add(Set(objective, "m_bIsHidden", start.Hidden));
                for (int i = 0; i < Math.Min(tasks.Count, start.Tasks.Length); i++)
                {
                    writes.Add(Set(tasks[i], "m_TaskState", start.Tasks[i].State));
                    writes.Add(Set(tasks[i], "m_bHidden", start.Tasks[i].Hidden));
                }
            }
            else
            {
                writes.Add(Set(objective, "m_ObjectiveState", 0));
                writes.Add(Set(objective, "m_bIsHidden", true));
                foreach (string task in tasks)
                {
                    var initial = await _bridge.RunBatchAsync(
                    [
                        new BridgeCommand("property.get", task, "m_InitialState"),
                        new BridgeCommand("property.get", task, "m_bInitiallyHidden"),
                    ], stopOnError: true);
                    writes.Add(new BridgeCommand("property.set", task, "m_TaskState", initial[0].RequireOk()));
                    writes.Add(new BridgeCommand("property.set", task, "m_bHidden", initial[1].RequireOk()));
                }
            }
        }

        foreach (var chunk in writes.Chunk(BridgeArrays.BatchSize))
            foreach (var result in await _bridge.RunBatchAsync(chunk, stopOnError: true)) result.RequireOk();
        return owned.Count;
    }

    /// <summary>Shows hidden objectives of the mission whose "add objective" action has fired.</summary>
    /// <param name="mission">The mission.</param>
    /// <returns>How many objectives were revealed.</returns>
    public async Task<int> RevealAddedAsync(Mission mission)
    {
        var added = await ReadAddedTemplatesAsync();
        if (added.Count == 0) return 0;

        var candidates = (await ReadOwnedAsync(mission)).Where(entry => added.Contains(entry.Template)).ToList();
        if (candidates.Count == 0) return 0;
        var hidden = await _bridge.RunBatchAsync(
            candidates.Select(entry => new BridgeCommand("property.get", entry.Objective, "m_bIsHidden")).ToList());

        var reveals = new List<BridgeCommand>();
        for (int i = 0; i < candidates.Count; i++)
            if (hidden[i].IsOk && hidden[i].Output == "True") reveals.Add(Set(candidates[i].Objective, "m_bIsHidden", false));
        if (reveals.Count > 0)
            foreach (var result in await _bridge.RunBatchAsync(reveals)) result.RequireOk();
        return reveals.Count;
    }

    /// <summary>Calls <see cref="RevealAddedAsync"/> regularly until cancelled. Run it for the length of a mission.</summary>
    /// <param name="mission">The mission.</param>
    /// <param name="cancellation">Stops the loop.</param>
    /// <param name="interval">Time between checks. Defaults to 2 seconds.</param>
    public async Task KeepRevealedAsync(Mission mission, CancellationToken cancellation, TimeSpan? interval = null)
    {
        using var timer = new PeriodicTimer(interval ?? TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellation))
            {
                try
                {
                    await RevealAddedAsync(mission);
                }
                catch (BridgeException)
                {
                    // Expected during level loads. The next tick tries again.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal way to stop.
        }
    }

    /// <summary>
    /// Puts objective instances back to not-started and visible, so the game's own script can add them again.
    /// Always change the instances on the player, never the template objects.
    /// </summary>
    /// <param name="templates">Template names, such as <c>Pub_Objectives.The_Mad_Genius</c>.</param>
    /// <returns>How many objectives were reset.</returns>
    public async Task<int> ResetInstancesAsync(params string[] templates)
    {
        var instances = await ReadMatchingAsync(template => templates.Contains(template, StringComparer.Ordinal));
        var writes = new List<BridgeCommand>();
        foreach (var (objective, _) in instances)
        {
            writes.Add(Set(objective, "m_ObjectiveState", 0));
            writes.Add(Set(objective, "m_bIsHidden", false));
            foreach (string task in await ReadTasksAsync(objective))
            {
                var initial = await _bridge.RunBatchAsync(
                [
                    new BridgeCommand("property.get", task, "m_InitialState"),
                    new BridgeCommand("property.get", task, "m_bInitiallyHidden"),
                ], stopOnError: true);
                writes.Add(new BridgeCommand("property.set", task, "m_TaskState", initial[0].RequireOk()));
                writes.Add(new BridgeCommand("property.set", task, "m_bHidden", initial[1].RequireOk()));
            }
        }
        foreach (var result in await _bridge.RunBatchAsync(writes, stopOnError: true)) result.RequireOk();
        return instances.Count;
    }

    /// <summary>Sets the state of each task whose description contains the text.</summary>
    /// <param name="template">The objective's template name.</param>
    /// <param name="descriptionFragment">Part of the task's description.</param>
    /// <param name="state">The new state. 1 is active and 2 is completed.</param>
    /// <returns>How many tasks changed.</returns>
    public async Task<int> SetTaskStateAsync(string template, string descriptionFragment, int state)
    {
        int changed = 0;
        foreach (var (objective, _) in await ReadMatchingAsync(t => t == template))
        {
            foreach (string task in await ReadTasksAsync(objective))
            {
                string description = (await _bridge.RunAsync("property.get", task, "m_Description")).RequireOk();
                if (!description.Contains(descriptionFragment, StringComparison.Ordinal)) continue;
                (await _bridge.RunBatchAsync([Set(task, "m_TaskState", state)]))[0].RequireOk();
                changed++;
            }
        }
        return changed;
    }

    /// <summary>Sets an objective's own state.</summary>
    /// <param name="template">The objective's template name.</param>
    /// <param name="state">The new state. 1 is active and 2 is completed.</param>
    public async Task SetObjectiveStateAsync(string template, int state)
    {
        foreach (var (objective, _) in await ReadMatchingAsync(t => t == template))
            (await _bridge.RunBatchAsync([Set(objective, "m_ObjectiveState", state)]))[0].RequireOk();
    }

    private Task<List<(string Objective, string Template)>> ReadOwnedAsync(Mission mission)
    {
        string[] prefixes = MissionDefinition.For(mission).ObjectivePrefixes;
        return ReadMatchingAsync(template => prefixes.Any(prefix => template.StartsWith(prefix, StringComparison.Ordinal)));
    }

    private async Task<List<(string Objective, string Template)>> ReadMatchingAsync(Func<string, bool> matches)
    {
        var objectives = await BridgeArrays.ReadElementsAsync(_bridge, Component, "m_Objectives");
        var owned = new List<(string, string)>();
        foreach (var chunk in objectives.Chunk(BridgeArrays.BatchSize))
        {
            var templates = await _bridge.RunBatchAsync(
                chunk.Select(objective => new BridgeCommand("property.get", objective, "m_TemplateObjectiveName")).ToList());
            for (int i = 0; i < chunk.Length; i++)
            {
                string template = templates[i].RequireOk().Trim('"');
                if (matches(template)) owned.Add((chunk[i], template));
            }
        }
        return owned;
    }

    private Task<IReadOnlyList<string>> ReadTasksAsync(string objective) =>
        BridgeArrays.ReadElementsAsync(_bridge, objective, "m_Tasks");

    // An add node names its objective through a linked variable, not a field of its own.
    private async Task<HashSet<string>> ReadAddedTemplatesAsync()
    {
        string found = (await _bridge.RunAsync("object.find", "*", "DisSeqAct_AddObjective",
            MaxAddNodes.ToString(CultureInfo.InvariantCulture))).RequireOk();
        var nodes = found.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Contains("TheWorld", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf(' ') + 1)..])
            .ToList();

        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in nodes.Chunk(BridgeArrays.BatchSize))
        {
            var counts = await _bridge.RunBatchAsync(chunk.Select(node => new BridgeCommand("property.get", node, "ActivateCount")).ToList());
            var fired = chunk.Where((_, i) => counts[i].IsOk && counts[i].Output != "0").ToList();
            if (fired.Count == 0) continue;

            var links = await _bridge.RunBatchAsync(fired.Select(node => new BridgeCommand("property.get", node, "VariableLinks")).ToList());
            var variables = links.Where(link => link.IsOk)
                .SelectMany(link => VariablePattern().Matches(link.Output).Select(match => match.Value))
                .Distinct()
                .ToList();
            if (variables.Count == 0) continue;

            var values = await _bridge.RunBatchAsync(variables.Select(variable => new BridgeCommand("property.get", variable, "ObjValue")).ToList());
            foreach (var value in values.Where(v => v.IsOk))
            {
                Match template = TemplatePattern().Match(value.Output);
                if (template.Success) added.Add(template.Value);
            }
        }
        return added;
    }

    private static BridgeCommand Set(string target, string property, int value) =>
        new("property.set", target, property, value.ToString(CultureInfo.InvariantCulture));

    private static BridgeCommand Set(string target, string property, bool value) =>
        new("property.set", target, property, value ? "True" : "False");

    private static Dictionary<string, Dictionary<string, ObjectiveStart>> LoadStartStates()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dishonored.Modding.objective_start_states.json")
            ?? throw new InvalidOperationException("the objective table is missing from the assembly");
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, ObjectiveStart>>>(
                   stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
               ?? throw new InvalidDataException("the objective table is empty");
    }

    [GeneratedRegex(@"\w+\.TheWorld:PersistentLevel\.[\w.]*SeqVar_Object_\d+")]
    private static partial Regex VariablePattern();

    [GeneratedRegex(@"[A-Za-z_]+_Objectives\.[\w.]+")]
    private static partial Regex TemplatePattern();

    private sealed record TaskStart(int State, bool Hidden);

    private sealed record ObjectiveStart(int State, bool Hidden, TaskStart[] Tasks);
}
