using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>One story flag entry on the player.</summary>
/// <param name="Index">Position in the player's flag array.</param>
/// <param name="FlagSet">Flag set, such as <c>SF_Overseer</c>.</param>
/// <param name="Flag">Flag name, or null if the catalog does not know this entry.</param>
/// <param name="Value">Current value.</param>
public sealed record StoryFlagEntry(int Index, string FlagSet, string? Flag, bool Value);

/// <summary>The flag exists in the catalog but has no entry on the player, or is not a known flag.</summary>
/// <param name="message">What went wrong.</param>
public sealed class StoryFlagNotFoundException(string message) : BridgeException(message);

/// <summary>
/// Reads and changes story flags. Entries are changed in place, because rewriting the array as a whole empties every entry.
/// </summary>
public sealed partial class StoryFlags
{
    private const string ArrayProperty = "m_StoryFlagInstances";
    private static readonly Lazy<FlagCatalog> Catalog = new(FlagCatalog.Load);

    private readonly BridgeClient _bridge;

    internal StoryFlags(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Reads every flag entry on the player.</summary>
    public async Task<IReadOnlyList<StoryFlagEntry>> ReadAllAsync()
    {
        var elements = await BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn, ArrayProperty);
        return elements.Select(ParseEntry).ToList();
    }

    /// <summary>
    /// Sets every flag that belongs only to this mission to False. Hub, travel, shop and shared flags are left alone,
    /// and so are outcome flags that another mission or a travel chain also sets.
    /// </summary>
    /// <param name="mission">The mission.</param>
    /// <returns>How many flags changed.</returns>
    public async Task<int> ResetForMissionAsync(Mission mission)
    {
        string ownSet = MissionDefinition.For(mission).OwnFlagSet;
        string token = $"M{(int)mission}";
        var writes = (await ReadAllAsync())
            .Where(entry => entry.Value && entry.Flag is not null && Catalog.Value.BelongsToMission(entry.FlagSet, entry.Flag, ownSet, token))
            .Select(entry => new BridgeCommand("property.set", GamePaths.PlayerPawn, $"{ArrayProperty}[{entry.Index}].m_bCurValue", "False"))
            .ToList();

        foreach (var chunk in writes.Chunk(BridgeArrays.BatchSize))
            foreach (var result in await _bridge.RunBatchAsync(chunk, stopOnError: true)) result.RequireOk();
        return writes.Count;
    }

    /// <summary>Reads one flag.</summary>
    /// <param name="flagSet">Flag set, such as <c>SF_Overseer</c>.</param>
    /// <param name="flag">Flag name.</param>
    /// <returns>The value, or null if the player has no entry for this flag yet.</returns>
    /// <exception cref="StoryFlagNotFoundException">The flag is not in the catalog.</exception>
    public async Task<bool?> GetAsync(string flagSet, string flag)
    {
        RequireKnown(flagSet, flag);
        return (await FindAsync(flagSet, flag))?.Value;
    }

    /// <summary>Changes one flag and verifies the new value.</summary>
    /// <param name="flagSet">Flag set, such as <c>SF_Overseer</c>.</param>
    /// <param name="flag">Flag name.</param>
    /// <param name="value">The new value.</param>
    /// <exception cref="StoryFlagNotFoundException">The flag is unknown, or the player has no entry for it yet.</exception>
    public async Task SetAsync(string flagSet, string flag, bool value)
    {
        RequireKnown(flagSet, flag);
        StoryFlagEntry entry = await FindAsync(flagSet, flag)
            ?? throw new StoryFlagNotFoundException($"the player has no entry for {flagSet}.{flag} yet");

        string element = $"{ArrayProperty}[{entry.Index}]";
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", GamePaths.PlayerPawn, $"{element}.m_bCurValue", value ? "True" : "False"),
            new BridgeCommand("property.get", GamePaths.PlayerPawn, element),
        ], stopOnError: true);

        StoryFlagEntry after = ParseEntry(results[1].RequireOk(), entry.Index);
        if (after.FlagSet != flagSet || after.Flag != flag || after.Value != value)
            throw new BridgeException($"could not verify {flagSet}.{flag}: entry {entry.Index} now reads {after}");
    }

    internal static bool IsGameFlagSet(string flagSet) => Catalog.Value.HasSet(flagSet);

    private async Task<StoryFlagEntry?> FindAsync(string flagSet, string flag) =>
        (await ReadAllAsync()).FirstOrDefault(entry => entry.FlagSet == flagSet && entry.Flag == flag);

    private static void RequireKnown(string flagSet, string flag)
    {
        if (!Catalog.Value.Contains(flagSet, flag))
            throw new StoryFlagNotFoundException($"unknown story flag: {flagSet}.{flag}");
    }

    private static StoryFlagEntry ParseEntry(string text, int index)
    {
        Match match = EntryPattern().Match(text);
        if (!match.Success) throw new BridgeException($"unexpected story flag format: {text}");
        string flagSet = match.Groups["set"].Value;
        var guid = new FlagGuid(Int(match, "a"), Int(match, "b"), Int(match, "c"), Int(match, "d"));
        return new StoryFlagEntry(index, flagSet, Catalog.Value.NameOf(flagSet, guid), match.Groups["value"].Value == "True");
    }

    private static int Int(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    // The path is package.set. They usually match, but not for SF_Streets.SF_GriffShop, so the set is the last part.
    [GeneratedRegex("m_StoryFlagSet_Path=\"?\\w+\\.(?<set>\\w+)\"?,m_GUID=\\(A=(?<a>-?\\d+),B=(?<b>-?\\d+),C=(?<c>-?\\d+),D=(?<d>-?\\d+)\\),m_bCurValue=(?<value>\\w+)")]
    private static partial Regex EntryPattern();

    private readonly record struct FlagGuid(int A, int B, int C, int D);

    /// <summary>Flag names by GUID, from the embedded table extracted from the game's packages.</summary>
    private sealed class FlagCatalog
    {
        private readonly Dictionary<(string Set, FlagGuid Guid), string> _names = [];
        private const string NeverSet = "(never set)";

        // Special-action flags that stay set, so the end screen keeps showing progress (user decision, 2026-11-22).
        private static readonly HashSet<string> KeptAcrossReplays =
        [
            "SF_Global_PlyrMercyCampbell", "Ovrsr_CurnowEscaped", "SF_Global_PlyrMercyPendletons", "TheArtoftheSteal_True",
            "PistolWinHonor", "Pylon Fired", "Killed Manually", "FoundEmilyDrawingNote", "ReadHavlockesJournal",
        ];

        private readonly HashSet<(string Set, string Flag)> _known = [];
        private readonly HashSet<string> _sets = new(StringComparer.OrdinalIgnoreCase);  // the engine ignores case in names
        private readonly Dictionary<(string Set, string Flag), string> _setters = [];

        public static FlagCatalog Load()
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dishonored.Modding.story_flags.csv")
                ?? throw new InvalidOperationException("the story flag table is missing from the assembly");
            using var reader = new StreamReader(stream);
            reader.ReadLine();  // header: flag_set,flag,guid_hex,A,B,C,D

            var catalog = new FlagCatalog();
            while (reader.ReadLine() is { Length: > 0 } line)
            {
                string[] f = line.Split(',');
                if (f.Length != 7) throw new InvalidDataException($"bad story flag row: {line}");
                var guid = new FlagGuid(ParseInt(f[3]), ParseInt(f[4]), ParseInt(f[5]), ParseInt(f[6]));
                catalog._names[(f[0], guid)] = f[1];
                catalog._known.Add((f[0], f[1]));
                catalog._sets.Add(f[0]);
            }

            using Stream owners = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dishonored.Modding.story_flag_missions.csv")
                ?? throw new InvalidOperationException("the flag ownership table is missing from the assembly");
            using var ownerReader = new StreamReader(owners);
            ownerReader.ReadLine();  // header: flag_set,flag,missions
            while (ownerReader.ReadLine() is { Length: > 0 } line)
            {
                string[] f = line.Split(',');
                if (f.Length != 3) throw new InvalidDataException($"bad flag ownership row: {line}");
                catalog._setters[(f[0], f[1])] = f[2];
            }
            return catalog;
        }

        public bool HasSet(string flagSet) => _sets.Contains(flagSet);

        public bool Contains(string flagSet, string flag) => _known.Contains((flagSet, flag));

        /// <summary>
        /// A flag belongs to a mission when that mission is the only one that sets it. "persistent" means a travel chain
        /// sets it too. Flags in the mission's own set that nothing sets also count. Sets shared between missions must
        /// name this mission exactly.
        /// </summary>
        public bool BelongsToMission(string flagSet, string flag, string ownSet, string missionToken)
        {
            if (flagSet == "SF_GriffShop" || KeptAcrossReplays.Contains(flag)) return false;
            string setters = _setters.GetValueOrDefault((flagSet, flag), "");
            if (setters.Length == 0) setters = NeverSet;
            var tokens = setters.Split('/').Where(token => token != "persistent").ToHashSet();

            // Hub visit 7 is Mission 7's own map, so what it sets belongs to that mission.
            bool IsOwn(string token) => token == missionToken || (missionToken == "M7" && token == "Hub7");

            if (flagSet == ownSet) return tokens.Count == 0 || tokens.All(token => IsOwn(token) || token == NeverSet);
            if (flagSet is "SF_Streets" or "SF_Global") return tokens.Count >= 1 && tokens.All(IsOwn);
            return false;
        }

        public string? NameOf(string flagSet, FlagGuid guid) => _names.GetValueOrDefault((flagSet, guid));

        private static int ParseInt(string text) => int.Parse(text, CultureInfo.InvariantCulture);
    }
}
