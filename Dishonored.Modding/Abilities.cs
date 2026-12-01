using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>One bone charm.</summary>
/// <param name="Index">
/// The library's charm number: 0 to 28 for the random charms, <see cref="FixedBase"/> + n for the
/// 12 fixed charms (the Void Walker's Arsenal ones and any other charm a script gives with a set effect).
/// </param>
/// <param name="Level">1, or 2 for the "II" version of a random charm that has one.</param>
public readonly record struct BoneCharm(int Index, int Level = 1)
{
    /// <summary>The fixed charms' ids start here.</summary>
    public const int FixedBase = 10000000;

    /// <summary>How many fixed charms there are.</summary>
    public const int FixedCount = 12;

    /// <summary>The fixed charm with this number, 0 to 11 (<c>kind=scripted</c>, <c>index</c> in the CSV).</summary>
    public static BoneCharm Fixed(int number) => new(FixedBase + number);

    /// <summary>True for a fixed charm. Those never come from the random pool.</summary>
    public bool IsFixed => Index >= FixedBase;

    /// <summary>True if this charm has a level II. Only six of the random charms do.</summary>
    public bool HasLevelTwo => Index is 2 or 5 or 6 or 7 or 8 or 18;
}

/// <summary>The player's powers, upgrades and bone charms at one moment.</summary>
/// <param name="Powers">Level of each power. 0 or less means not owned.</param>
/// <param name="Upgrades">Owned upgrades, without the <c>Twk_Upgrade_</c> prefix.</param>
/// <param name="BoneCharms">The charm number of each owned charm.</param>
/// <param name="Charms">Each owned charm with its level.</param>
public sealed record PlayerAbilities(
    IReadOnlyDictionary<Power, int> Powers,
    IReadOnlyList<string> Upgrades,
    IReadOnlyList<int> BoneCharms,
    IReadOnlyList<BoneCharm> Charms);

/// <summary>Reads the player's powers, upgrades and bone charms.</summary>
public sealed partial class Abilities
{
    private const string PassivePowers = GamePaths.PlayerPawn + ".PowersComp";

    // Component name for active powers, m_Name for passive ones, and the name the addpower console command takes.
    private static readonly Dictionary<Power, (string GameName, bool IsActive, string Console)> Table = new()
    {
        [Power.Blink] = ("PowerBlink", true, "blink"),
        [Power.DarkVision] = ("PowerDarkVision", true, "darkvision"),
        [Power.BendTime] = ("PowerBendTime", true, "bendtime"),
        [Power.Possession] = ("PowerPossession", true, "possess"),
        [Power.DevouringSwarm] = ("PowerDevouringSwarm", true, "devouringswarm"),
        [Power.Windblast] = ("PowerWindBlast", true, "windblast"),
        [Power.Vitality] = ("Vitality", false, "vitality"),
        [Power.BloodThirsty] = ("BloodThirsty", false, "bloodthirsty"),
        [Power.ShadowKill] = ("ShadowKill", false, "shadowkill"),
        [Power.Agility] = ("Celerity", false, "celerity"),
    };

    private readonly BridgeClient _bridge;

    internal Abilities(BridgeClient bridge) => _bridge = bridge;

    internal static string ConsoleName(Power power) => Table[power].Console;

    /// <summary>Reads the player's powers, upgrades and bone charms.</summary>
    public async Task<PlayerAbilities> ReadAsync()
    {
        var powers = new Dictionary<Power, int>();

        var active = Table.Where(entry => entry.Value.IsActive).ToList();
        var levels = await _bridge.RunBatchAsync(active
            .Select(entry => new BridgeCommand("property.get", $"{GamePaths.PlayerPawn}.{entry.Value.GameName}", "m_CurrentLevel"))
            .ToList(), stopOnError: true);
        for (int i = 0; i < active.Count; i++)
            powers[active[i].Key] = int.Parse(levels[i].RequireOk(), CultureInfo.InvariantCulture);

        var passive = (await BridgeArrays.ReadElementsAsync(_bridge, PassivePowers, "m_Powers"))
            .Select(element => (Name: PowerNamePattern().Match(element).Groups[1].Value,
                                Level: PowerLevelPattern().Match(element).Groups[1].Value))
            .ToDictionary(entry => entry.Name, entry => entry.Level);
        foreach (var entry in Table.Where(entry => !entry.Value.IsActive))
            powers[entry.Key] = passive.TryGetValue(entry.Value.GameName, out string? level)
                ? int.Parse(level, CultureInfo.InvariantCulture)
                : 0;

        var upgrades = (await BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn, "m_Upgrades"))
            .Select(path => path[(path.LastIndexOf("Twk_Upgrade_", StringComparison.Ordinal) + "Twk_Upgrade_".Length)..])
            .ToList();
        var charms = await ReadCharmsAsync(_bridge);
        return new PlayerAbilities(powers, upgrades, charms.Select(charm => charm.Index).ToList(), charms);
    }

    // m_Level is 0 for level I and 1 for level II.
    internal static async Task<IReadOnlyList<BoneCharm>> ReadCharmsAsync(BridgeClient bridge) =>
        (await BridgeArrays.ReadElementsAsync(bridge, GamePaths.PlayerPawn, "m_WhaleBoneCharms"))
            .Select(element => new BoneCharm(
                int.Parse(CharmPattern().Match(element).Groups[1].Value, CultureInfo.InvariantCulture),
                CharmLevelPattern().Match(element) is { Success: true } level
                    ? int.Parse(level.Groups[1].Value, CultureInfo.InvariantCulture) + 1
                    : 1))
            .ToList();

    [GeneratedRegex(@"^\(m_Name=(\w+)")]
    private static partial Regex PowerNamePattern();

    [GeneratedRegex(@"m_CurrentLevel=(-?\d+)\)$")]
    private static partial Regex PowerLevelPattern();

    [GeneratedRegex(@"m_CharmInfoIndex=(\d+)")]
    private static partial Regex CharmPattern();

    [GeneratedRegex(@"m_Level=(\d+)")]
    private static partial Regex CharmLevelPattern();
}
