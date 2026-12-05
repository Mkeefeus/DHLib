using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Everything the player carries and owns at one moment: inventory, powers, upgrades and bone charms.</summary>
/// <param name="Inventory">What the player carries.</param>
/// <param name="Abilities">The player's powers, upgrades and bone charms.</param>
public sealed record PlayerSnapshot(PlayerInventory Inventory, PlayerAbilities Abilities);

/// <summary>How the player differs from an expected snapshot. Each entry is a short description, for a log.</summary>
/// <param name="Counts">Coins, runes, elixirs and ammo that differ.</param>
/// <param name="Abilities">Powers, upgrades and bone charms that differ.</param>
/// <param name="Equipment">Weapons, gadgets and keys that differ.</param>
/// <param name="Items">
/// Other journal and abstract items that differ: notes, readings, blueprints and mission items. Many of them exist only while
/// their mission is loaded, so they cannot be given anywhere else.
/// </param>
public sealed record SnapshotDifferences(
    IReadOnlyList<string> Counts,
    IReadOnlyList<string> Abilities,
    IReadOnlyList<string> Equipment,
    IReadOnlyList<string> Items)
{
    /// <summary>True if nothing differs.</summary>
    public bool IsMatch => Counts.Count == 0 && Abilities.Count == 0 && Equipment.Count == 0 && Items.Count == 0;

    /// <inheritdoc/>
    public override string ToString() =>
        IsMatch ? "everything matches" : string.Join("; ", Counts.Concat(Abilities).Concat(Equipment).Concat(Items));
}

/// <summary>Reads what the player has as one snapshot, compares snapshots, and makes the player match one.</summary>
/// <remarks>
/// Which snapshot the player should have, for example after a replay, is the mod's decision. This only reads, compares and
/// applies.
/// </remarks>
public sealed class PlayerSnapshots
{
    private const string HeartSlot = "DisGadget_Heart";

    // Slot classes as PlayerInventory.Equipment lists them. The Heart has its own grant.
    private static readonly Dictionary<string, Weapon> Weapons = new(StringComparer.Ordinal)
    {
        ["DishonoredWepSword"] = Weapon.Sword,
        ["DisWepCrossbow"] = Weapon.Crossbow,
        ["DishonoredWepPistol"] = Weapon.Pistol,
        ["DisGadget_SpringRazor"] = Weapon.SpringRazor,
        ["DisWepGrenade"] = Weapon.Grenade,
    };

    private readonly Inventory _inventory;
    private readonly Abilities _abilities;
    private readonly Grants _grants;

    internal PlayerSnapshots(Inventory inventory, Abilities abilities, Grants grants)
    {
        _inventory = inventory;
        _abilities = abilities;
        _grants = grants;
    }

    /// <summary>Reads the player's inventory and abilities.</summary>
    /// <exception cref="BridgeException">The game did not answer, for example during a load.</exception>
    public async Task<PlayerSnapshot> ReadAsync() => new(await _inventory.ReadAsync(), await _abilities.ReadAsync());

    /// <summary>
    /// Makes the player match <paramref name="target"/> as far as the game allows, without popups. Adds the powers, upgrades,
    /// bone charms, weapons, gadgets, keys and items the player lacks, then sets every count and item quantity to the
    /// target's. It never takes away a power, upgrade, charm, weapon, gadget or key.
    /// </summary>
    /// <remarks>
    /// A failure to give one thing does not stop the rest. Compare the result with <see cref="Compare"/> afterwards, and apply
    /// again if needed: applying is safe to repeat. An item with quantity 0 in the target is set to 0 if the player has it.
    /// Giving an item fails when its object is not loaded, which is the case for many mission notes outside their mission.
    /// </remarks>
    /// <param name="target">The snapshot to match.</param>
    /// <returns>What could not be given, one entry per failure, for a log.</returns>
    /// <exception cref="BridgeException">The player could not be read.</exception>
    public async Task<IReadOnlyList<string>> ApplyAsync(PlayerSnapshot target)
    {
        var failures = new List<string>();
        async Task TryAsync(string what, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (BridgeException failure)
            {
                failures.Add($"{what}: {failure.Message}");
            }
        }

        var now = await ReadAsync();
        foreach (string upgrade in target.Abilities.Upgrades.Except(now.Abilities.Upgrades))
            await TryAsync($"upgrade {upgrade}", () => _grants.GiveUpgradeAsync(upgrade));
        foreach (var (power, level) in target.Abilities.Powers)
        {
            if (level is 1 or 2 && level > now.Abilities.Powers.GetValueOrDefault(power))
                await TryAsync($"{power} {level}", () => _grants.GivePowerAsync(power, level));
        }
        foreach (var charm in target.Abilities.Charms.Except(now.Abilities.Charms))
        {
            // Each level takes one copy out of the game's pool, so a level II charm the player lacks entirely is given in two steps.
            bool hasLevelOne = now.Abilities.Charms.Contains(charm with { Level = 1 });
            if (charm.Level == 2 && !hasLevelOne)
                await TryAsync($"charm {charm.Index} level 1", () => _grants.GiveBoneCharmAsync(charm with { Level = 1 }, false));
            await TryAsync($"charm {charm.Index} level {charm.Level}", () => _grants.GiveBoneCharmAsync(charm, false));
        }
        foreach (string slot in target.Inventory.Equipment.Except(now.Inventory.Equipment))
        {
            if (slot == HeartSlot) await TryAsync(slot, () => _grants.GiveHeartAsync());
            else if (Weapons.TryGetValue(slot, out var weapon)) await TryAsync(slot, () => _grants.GiveWeaponAsync(weapon));
            else failures.Add($"{slot}: no grant for this slot");
        }

        // SetCountsAsync can only change entries that exist, so add the missing ones first.
        var owned = now.Inventory.Items.Select(item => item.Item).ToHashSet(StringComparer.Ordinal);
        foreach (var item in target.Inventory.Items.Where(item => item.Quantity > 0 && !owned.Contains(item.Item)))
            await TryAsync(item.Item, () => GiveNewItemAsync(item));
        foreach (string key in target.Inventory.Keys.Except(now.Inventory.Keys))
            await TryAsync($"key {key}", () => _grants.GiveKeyAsync(key, showPopup: false));

        // Counts go last, because giving a weapon or an upgrade can change them. They are exact values.
        await TryAsync("counts", async () => await _inventory.SetCountsAsync(target.Inventory));
        return failures;
    }

    private Task GiveNewItemAsync(InventoryItem item) =>
        IsCoins(item.Item) ? _grants.GiveCoinsAsync(item.Quantity, false)
        : IsRunes(item.Item) ? _grants.GiveRunesAsync(item.Quantity, false)
        : _grants.GiveItemAsync(item.Item, item.Quantity);

    /// <summary>Compares two snapshots. Items that are not in <paramref name="expected"/> are ignored.</summary>
    /// <param name="expected">What the player should have.</param>
    /// <param name="actual">What the player has.</param>
    /// <param name="allowMore">
    /// True accepts more than expected: extra equipment, keys, upgrades, charms, higher power levels and larger item
    /// quantities, such as a note the game adds when a mission starts. Counts (coins, runes, elixirs, ammo) must always be equal.
    /// </param>
    public static SnapshotDifferences Compare(PlayerSnapshot expected, PlayerSnapshot actual, bool allowMore = false)
    {
        List<string> counts = [], abilities = [], equipment = [], items = [];
        void Count(string name, int want, int have)
        {
            if (want != have) counts.Add($"{name}: expected {want}, has {have}");
        }
        void Set<T>(List<string> differences, string name, IEnumerable<T> want, IEnumerable<T> have)
        {
            List<T> wanted = [.. want], present = [.. have];
            differences.AddRange(wanted.Except(present).Select(value => $"{name} {value} is missing"));
            if (!allowMore) differences.AddRange(present.Except(wanted).Select(value => $"{name} {value} is extra"));
        }

        var (a, b) = (expected.Inventory, actual.Inventory);
        Count("coins", a.Coins, b.Coins);
        Count("runes", a.Runes, b.Runes);
        Count("health elixirs", a.HealthElixirs, b.HealthElixirs);
        Count("mana elixirs", a.ManaElixirs, b.ManaElixirs);
        for (int type = 0; type < Math.Max(a.Ammo.Count, b.Ammo.Count); type++)
            Count($"ammo {(AmmoType)type}", a.Ammo.ElementAtOrDefault(type), b.Ammo.ElementAtOrDefault(type));

        foreach (Power power in Enum.GetValues<Power>())
        {
            int want = Math.Max(0, expected.Abilities.Powers.GetValueOrDefault(power));
            int have = Math.Max(0, actual.Abilities.Powers.GetValueOrDefault(power));
            if (allowMore ? have < want : have != want) abilities.Add($"{power}: expected level {want}, has {have}");
        }
        Set(abilities, "upgrade", expected.Abilities.Upgrades, actual.Abilities.Upgrades);
        Set(abilities, "charm", expected.Abilities.Charms.Select(Describe), actual.Abilities.Charms.Select(Describe));

        Set(equipment, "equipment", a.Equipment, b.Equipment);
        Set(equipment, "key", a.Keys, b.Keys);
        foreach (var item in a.Items.Where(item => !IsCoins(item.Item) && !IsRunes(item.Item)))
        {
            int want = Math.Max(0, item.Quantity);
            int have = Math.Max(0, b.Items.FirstOrDefault(other => other.Item == item.Item)?.Quantity ?? 0);
            if (allowMore ? have < want : have != want) items.Add($"{item.Item}: expected {want}, has {have}");
        }
        return new SnapshotDifferences(counts, abilities, equipment, items);
    }

    private static string Describe(BoneCharm charm) => $"{charm.Index} level {charm.Level}";

    private static bool IsCoins(string item) => item.EndsWith(".Coins_AbsItm", StringComparison.Ordinal);

    private static bool IsRunes(string item) => item.EndsWith(".Rune_AbsItm", StringComparison.Ordinal);
}
