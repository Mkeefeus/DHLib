using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>One journal or abstract item, such as coins, runes, notes and blueprints.</summary>
/// <param name="Item">The item's tweak path.</param>
/// <param name="Quantity">How many the player has.</param>
public sealed record InventoryItem(string Item, int Quantity);

/// <summary>What the player is carrying at one moment.</summary>
/// <param name="Coins">Coins.</param>
/// <param name="Runes">Runes.</param>
/// <param name="HealthElixirs">Health elixirs.</param>
/// <param name="ManaElixirs">Mana elixirs.</param>
/// <param name="Ammo">Ammo count by type: 0 bullet, 1 explosive bullet, 2 bolt, 3 sleep dart, 4 incendiary bolt,
/// 5 spring razor, 6 grenade, 7 sticky grenade.</param>
/// <param name="Equipment">Types of the equipped weapons and gadgets, such as <c>DishonoredWepSword</c>.</param>
/// <param name="Keys">Key names.</param>
/// <param name="Items">Every journal and abstract item.</param>
public sealed record PlayerInventory(
    int Coins,
    int Runes,
    int HealthElixirs,
    int ManaElixirs,
    IReadOnlyList<int> Ammo,
    IReadOnlyList<string> Equipment,
    IReadOnlyList<string> Keys,
    IReadOnlyList<InventoryItem> Items);

/// <summary>Reads and sets the player's inventory, and uses the game's own gear backup.</summary>
/// <remarks>
/// Mission 6 and the Outsider dream take the player's gear and keep a backup of it. The backup can hold weapons, ammo,
/// elixirs, keys, coins, runes and notes, but not every script takes all of them: the dream left the player's coins alone.
/// Upgrades have a separate backup, see <see cref="HasUpgradeBackupAsync"/>. The Prison's script takes weapons and changes
/// ammo without making a gear backup.
/// </remarks>
public sealed partial class Inventory
{
    private const string Component = GamePaths.PlayerPawn + ".pInventory";
    private const string KeyRing = GamePaths.PlayerPawn + ".pKeyRing";
    private const string RestoreAction = "DishonoredGame.DisSeqAct_RestoreInventoryFromBackup";
    private const string BackupAction = "DishonoredGame.DisSeqAct_BackupAndClearInventory";
    private const int RestoreChecks = 50;
    private static readonly TimeSpan RestoreCheckInterval = TimeSpan.FromMilliseconds(100);

    private readonly BridgeClient _bridge;

    internal Inventory(BridgeClient bridge) => _bridge = bridge;

    /// <summary>The paths of every journal and abstract item the player has, such as books, letters and audiographs they have read.</summary>
    internal async Task<HashSet<string>> ReadJournalItemPathsAsync() =>
        (await BridgeArrays.ReadElementsAsync(_bridge, Component, "m_AbstractItem"))
            .Select(element => ItemPattern().Match(element))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .ToHashSet();

    /// <summary>Reads everything the player is carrying.</summary>
    public async Task<PlayerInventory> ReadAsync()
    {
        var items = (await BridgeArrays.ReadElementsAsync(_bridge, Component, "m_AbstractItem"))
            .Select(element => ItemPattern().Match(element))
            .Where(match => match.Success)
            .Select(match => new InventoryItem(match.Groups[1].Value, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)))
            .ToList();
        var ammo = (await BridgeArrays.ReadElementsAsync(_bridge, Component, "m_AmmoInfo"))
            .Select(element => int.Parse(AmmoPattern().Match(element).Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();
        var equipment = (await BridgeArrays.ReadElementsAsync(_bridge, Component, "m_Slots"))
            .Select(element => SlotPattern().Match(element))
            .Where(match => match.Success && match.Groups[1].Value != "None" && match.Groups[2].Value != "DishonoredItemEmpty")
            .Select(match => match.Groups[2].Value)
            .ToList();
        var keys = (await BridgeArrays.ReadElementsAsync(_bridge, KeyRing, "m_Keys"))
            .Select(element => KeyPattern().Match(element).Groups[1].Value)
            .ToList();
        var elixirs = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", Component, "m_ElixirCounts[0]"),
            new BridgeCommand("property.get", Component, "m_ElixirCounts[1]"),
        ], stopOnError: true);

        return new PlayerInventory(
            QuantityOf(items, ".Coins_AbsItm"),
            QuantityOf(items, ".Rune_AbsItm"),
            int.Parse(elixirs[0].RequireOk(), CultureInfo.InvariantCulture),
            int.Parse(elixirs[1].RequireOk(), CultureInfo.InvariantCulture),
            ammo, equipment, keys, items);
    }

    /// <summary>
    /// Sets the counts of what the player carries to the given inventory: coins, runes, elixirs, ammo and the quantity of every
    /// journal or abstract item the player already has. Returns the items and keys the player does not have at all yet, which
    /// the caller adds with <see cref="Grants"/>. Equipment and keys the player already has are not touched. Useful for
    /// carrying a state across a save load.
    /// </summary>
    /// <param name="target">The inventory to match.</param>
    public async Task<(IReadOnlyList<InventoryItem> MissingItems, IReadOnlyList<string> MissingKeys)> SetCountsAsync(PlayerInventory target)
    {
        var current = await ReadAsync();
        var commands = new List<BridgeCommand>
        {
            new("property.set", Component, "m_ElixirCounts[0]", target.HealthElixirs.ToString(CultureInfo.InvariantCulture)),
            new("property.set", Component, "m_ElixirCounts[1]", target.ManaElixirs.ToString(CultureInfo.InvariantCulture)),
        };
        for (int type = 0; type < Math.Min(target.Ammo.Count, current.Ammo.Count); type++)
            commands.Add(new("property.set", Component, $"m_AmmoInfo[{type}].m_AmmoCount", target.Ammo[type].ToString(CultureInfo.InvariantCulture)));

        var missing = new List<InventoryItem>();
        foreach (var item in target.Items)
        {
            int index = current.Items.ToList().FindIndex(other => other.Item == item.Item);
            if (index < 0) missing.Add(item);
            else if (current.Items[index].Quantity != item.Quantity)
                commands.Add(new("property.set", Component, $"m_AbstractItem[{index}].m_Quantity", item.Quantity.ToString(CultureInfo.InvariantCulture)));
        }
        foreach (var result in await _bridge.RunBatchAsync(commands)) result.RequireOk();
        return (missing, target.Keys.Except(current.Keys).ToList());
    }

    /// <summary>
    /// True if the game is holding a backup of the player's gear. This does not cover upgrades, see
    /// <see cref="HasUpgradeBackupAsync"/>.
    /// </summary>
    public async Task<bool> HasBackupAsync() =>
        (await _bridge.RunAsync("property.get", Component, "m_bBackupIsValid")).RequireOk() == "True";

    /// <summary>
    /// True if the game is holding a backup of the player's upgrades. The Outsider dream makes one as well as the gear
    /// backup. Whether <see cref="BackupAndClearAsync"/> and <see cref="RestoreFromBackupAsync"/> affect it has not been
    /// checked.
    /// </summary>
    public async Task<bool> HasUpgradeBackupAsync() =>
        (await _bridge.RunAsync("property.get", GamePaths.PlayerPawn, "m_bIsUpgradeBackupValid")).RequireOk() == "True";

    /// <summary>Gives the player back everything in the game's gear backup, using the game's own restore action.</summary>
    /// <returns>True if a backup was restored, false if there was none.</returns>
    /// <exception cref="BridgeException">The restore did not finish.</exception>
    public async Task<bool> RestoreFromBackupAsync()
    {
        if (!await HasBackupAsync()) return false;

        await FireOnPlayerAsync(RestoreAction);
        for (int check = 0; check < RestoreChecks; check++)
        {
            await Task.Delay(RestoreCheckInterval);
            if (!await HasBackupAsync()) return true;
        }
        throw new BridgeException("the game did not finish restoring the inventory backup");
    }

    /// <summary>
    /// Moves the player's gear into the game's backup, using the game's own action (the one Mission 6 uses). The backup is
    /// stored in saves. <see cref="RestoreFromBackupAsync"/> gives it back.
    /// </summary>
    /// <exception cref="BridgeException">The backup did not finish.</exception>
    public async Task BackupAndClearAsync()
    {
        await FireOnPlayerAsync(BackupAction);
        for (int check = 0; check < RestoreChecks; check++)
        {
            await Task.Delay(RestoreCheckInterval);
            if (await HasBackupAsync()) return;
        }
        throw new BridgeException("the game did not finish backing up the inventory");
    }

    /// <summary>
    /// Strips the player exactly as the travel to Mission 6 does, into the game's gear backup. A new action is made with
    /// the game's own Mission 6 node as its template, so it has the same lists, and its outputs (which lead to the travel)
    /// are emptied before it fires. <see cref="RestoreFromBackupAsync"/> gives it back, and so does Mission 6's gear pile.
    /// </summary>
    /// <remarks>
    /// Seen in game: it takes weapons (the spring razor and grenade too, through the node's force-remove list), ammo, elixirs,
    /// coins, keys, written notes and the upgrades not in its skip list. It leaves the Heart, runes, chapter notes,
    /// blueprints, the 20 upgrades in its skip list (the Mask, Spyglass, pouches and others), powers and bone charms.
    /// The default <see cref="BackupAndClearAsync"/> uses a fresh action without those lists.
    /// </remarks>
    /// <exception cref="BridgeException">The backup did not finish.</exception>
    public async Task BackupAndClearAsMission6Async()
    {
        string created = (await _bridge.RunAsync("object.construct", BackupAction, "-", "-", Mission6StripNode)).RequireOk();
        string node = created[(created.IndexOf(' ') + 1)..];
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("array.resize", node, "OutputLinks[0].Links", "0"),
            new BridgeCommand("array.resize", node, "OutputLinks[1].Links", "0"),
            new BridgeCommand("property.expect", node, "OutputLinks[1].Links", "[0]{}"),
            KismetAction.Attach(node),
            KismetAction.Activate(node),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
        for (int check = 0; check < RestoreChecks; check++)
        {
            await Task.Delay(RestoreCheckInterval);
            if (await HasBackupAsync()) return;
        }
        throw new BridgeException("the game did not finish backing up the inventory");
    }

    // The travel to Mission 6's strip node, in the always-loaded persistent map.
    private const string Mission6StripNode = GamePaths.MainSequence + ".fromHub_toFloodedDistrict.DisSeqAct_BackupAndClearInventory_0";

    private async Task FireOnPlayerAsync(string actionClass)
    {
        string node = await KismetAction.CreateAsync(_bridge, actionClass);
        string player = await KismetAction.CreateAsync(_bridge, "Engine.SeqVar_Object");
        var results = await _bridge.RunBatchAsync(
        [
            KismetAction.Attach(node),
            KismetAction.Attach(player),
            new BridgeCommand("property.set", player, "ObjValue", GamePaths.PlayerPawn),
            new BridgeCommand("array.append", node, "VariableLinks[0].LinkedVariables", player),  // the action's "Target"
            KismetAction.Activate(node),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
    }

    private static int QuantityOf(IEnumerable<InventoryItem> items, string suffix) =>
        items.Where(item => item.Item.EndsWith(suffix, StringComparison.Ordinal)).Sum(item => item.Quantity);

    [GeneratedRegex(@"m_pItem=([^,]+),m_Quantity=(-?\d+)")]
    private static partial Regex ItemPattern();

    [GeneratedRegex(@"m_AmmoCount=(-?\d+)")]
    private static partial Regex AmmoPattern();

    [GeneratedRegex(@"m_pItem=([^,]+),m_pRequiredType=\w+\.(\w+)")]
    private static partial Regex SlotPattern();

    [GeneratedRegex("m_Name=\"([^\"]*)\"")]
    private static partial Regex KeyPattern();
}
