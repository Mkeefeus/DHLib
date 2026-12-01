using System.Globalization;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Ammo types. The value is the game's index into the player's ammo table.</summary>
public enum AmmoType
{
    /// <summary>Pistol bullets.</summary>
    Bullet = 0,

    /// <summary>Explosive bullets.</summary>
    ExplosiveBullet = 1,

    /// <summary>Crossbow bolts.</summary>
    Bolt = 2,

    /// <summary>Sleep darts.</summary>
    SleepDart = 3,

    /// <summary>Incendiary bolts.</summary>
    IncendiaryBolt = 4,

    /// <summary>Spring razors.</summary>
    SpringRazor = 5,

    /// <summary>Grenades.</summary>
    Grenade = 6,

    /// <summary>Sticky grenades.</summary>
    StickyGrenade = 7,
}

/// <summary>Elixir types. The value is the game's index.</summary>
public enum ElixirType
{
    /// <summary>Sokolov's Health Elixir.</summary>
    Health = 0,

    /// <summary>Piero's Spiritual Remedy.</summary>
    Mana = 1,
}

/// <summary>Weapons and gadgets that can be added to the player's slots.</summary>
public enum Weapon
{
    /// <summary>Corvo's folding sword.</summary>
    Sword,

    /// <summary>The crossbow.</summary>
    Crossbow,

    /// <summary>The pistol.</summary>
    Pistol,

    /// <summary>Grenades.</summary>
    Grenade,

    /// <summary>Spring razors.</summary>
    SpringRazor,
}

/// <summary>Supernatural powers, active and passive.</summary>
public enum Power
{
    /// <summary>Blink.</summary>
    Blink,

    /// <summary>Dark Vision.</summary>
    DarkVision,

    /// <summary>Bend Time.</summary>
    BendTime,

    /// <summary>Possession.</summary>
    Possession,

    /// <summary>Devouring Swarm.</summary>
    DevouringSwarm,

    /// <summary>Windblast.</summary>
    Windblast,

    /// <summary>Vitality (passive).</summary>
    Vitality,

    /// <summary>Blood Thirsty (passive).</summary>
    BloodThirsty,

    /// <summary>Shadow Kill (passive).</summary>
    ShadowKill,

    /// <summary>Agility (passive). The game calls it Celerity.</summary>
    Agility,
}

/// <summary>Gives the player items, using the game's own handlers wherever one exists.</summary>
/// <remarks>
/// <para>A save load rolls back everything since that save, including grants. The caller must keep its own record of what
/// it has given and top up after each load.</para>
/// <para>Coins, runes, ammo, elixirs, bone charms and keys show the pickup popup with their icon and sound, unless
/// <c>showPopup</c> is false. If the popup fails, the call throws, but the item has already been given. The other calls
/// show nothing of their own.</para>
/// <para>While <see cref="Inventory.HasBackupAsync"/> is true, the game holds the player's real gear and will overwrite the
/// current inventory when it restores it. Hold coins, ammo, elixirs, keys and items until then.</para>
/// </remarks>
public sealed class Grants
{
    private const string DefaultKeyTweak = "pickups_twk_Keys.Objects.Key_PhysicsOn_twk";

    // The charm numbers the game can still draw, with one entry for each level.
    private const string CharmPool = "m_AvailableBoneCharmInfoIndexes";

    private static readonly Dictionary<Weapon, string> WeaponTweaks = new()
    {
        [Weapon.Sword] = "Twk_Inv_PlayerSpecific.Twk_Inv_SwordCorvo",
        [Weapon.Crossbow] = "Twk_Inv_PlayerSpecific.Twk_Inv_CrossbowCorvo",
        [Weapon.Pistol] = "Twk_Inv_PlayerSpecific.Twk_Inv_PistolEliteGuard_Player",
        [Weapon.Grenade] = "Twk_Inv_GrenadeCorvo.Twk_Inv_GrenadeCorvo",
        [Weapon.SpringRazor] = "Twk_Inv_PlayerSpecific.Twk_Inv_SpringRazorCorvo",
    };

    private static readonly Dictionary<AmmoType, (string Name, string Icon)> AmmoDisplays = new()
    {
        [AmmoType.Bullet] = ("Bullets", GameIcons.Bullets),
        [AmmoType.ExplosiveBullet] = ("Explosive Bullets", GameIcons.ExplosiveBullets),
        [AmmoType.Bolt] = ("Crossbow Bolts", GameIcons.Bolts),
        [AmmoType.SleepDart] = ("Sleep Darts", GameIcons.SleepDarts),
        [AmmoType.IncendiaryBolt] = ("Incendiary Bolts", GameIcons.IncendiaryBolts),
        [AmmoType.SpringRazor] = ("Spring Razors", GameIcons.SpringRazor),
        [AmmoType.Grenade] = ("Grenades", GameIcons.Grenade),
        [AmmoType.StickyGrenade] = ("Sticky Grenades", GameIcons.StickyGrenade),
    };

    private readonly BridgeClient _bridge;
    private readonly CheatConsole _console;
    private readonly PickupDisplays _displays;

    internal Grants(BridgeClient bridge, CheatConsole console, PickupDisplays displays)
    {
        _bridge = bridge;
        _console = console;
        _displays = displays;
    }

    /// <summary>Gives coins.</summary>
    /// <param name="amount">How many. Must be positive.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    public async Task GiveCoinsAsync(int amount, bool showPopup = true)
    {
        await _console.RunAsync($"GiveMoney {Positive(amount)}");
        if (showPopup)
            await _displays.ShowPopupAsync(amount == 1 ? "1 Coin" : $"{amount} Coins", GameIcons.Coin, GameSounds.Coin);
    }

    /// <summary>Gives runes.</summary>
    /// <param name="amount">How many. Must be positive.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    public async Task GiveRunesAsync(int amount, bool showPopup = true)
    {
        await _console.RunAsync($"GiveRunes {Positive(amount)}");
        if (showPopup)
            await _displays.ShowPopupAsync(amount == 1 ? "Rune" : $"{amount} Runes", GameIcons.Rune, GameSounds.Rune);
    }

    /// <summary>Sets a power to a level.</summary>
    /// <param name="power">The power.</param>
    /// <param name="level">1 or 2.</param>
    public Task GivePowerAsync(Power power, int level)
    {
        if (level is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(level), level, "power level must be 1 or 2");
        return _console.RunAsync($"addpower {Abilities.ConsoleName(power)} {level}");
    }

    /// <summary>Gives one of Piero's or Sokolov's upgrades.</summary>
    /// <param name="upgrade">Upgrade name without its prefix, such as <c>SilentRunning</c> for <c>Twk_Upgrade_SilentRunning</c>.</param>
    public Task GiveUpgradeAsync(string upgrade) =>
        RunActionAsync("OnGiveUpgrade", "DisSeqAct_GiveUpgrade", $"m_pUpgrade=Twk_Upgrades.Twk_Upgrade_{upgrade}");

    /// <summary>Gives a random bone charm from the game's own pool.</summary>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    /// <param name="includeFixed">
    /// True also draws from the fixed charms the player does not have, which the game's pool never gives. Each of them is
    /// as likely as one entry of the pool. Whether the player owns the DLC they come with is not checked.
    /// </param>
    public async Task GiveRandomBoneCharmAsync(bool showPopup = true, bool includeFixed = false)
    {
        if (includeFixed && await PickFixedCharmAsync() is { } charm)
        {
            await GiveBoneCharmAsync(charm, showPopup);
            return;
        }

        await _console.RunAsync("givebonecharm");
        if (showPopup) await _displays.ShowPopupAsync("Bone Charm", GameIcons.BoneCharm, GameSounds.BoneCharm);
    }

    // Draws once across the pool's entries and the missing fixed charms. Null means the draw fell to the pool, or no
    // fixed charm is missing, so the game should pick.
    private async Task<BoneCharm?> PickFixedCharmAsync()
    {
        var owned = await Abilities.ReadCharmsAsync(_bridge);
        var missing = Enumerable.Range(0, BoneCharm.FixedCount)
            .Select(BoneCharm.Fixed)
            .Where(charm => !owned.Any(have => have.Index == charm.Index))
            .ToList();
        if (missing.Count == 0) return null;

        int poolSize = (await ReadCharmPoolAsync()).Count;
        int draw = Random.Shared.Next(poolSize + missing.Count);
        return draw < missing.Count ? missing[draw] : null;
    }

    /// <summary>
    /// Gives one specific bone charm, random or fixed. If the player has level I and this is level II, the game upgrades
    /// their charm, as it does with a second copy. One entry of a random charm is also taken out of the game's pool, so
    /// the game cannot roll that copy for a charm placed in a level.
    /// </summary>
    /// <param name="charm">The charm, by the numbering described on its "Index" parameter.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    /// <returns>False if the player already had it at this level or higher, in which case nothing is shown.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The level is not 1 or 2, or the charm has no level II.</exception>
    /// <exception cref="BridgeException">A step failed, or the game did not upgrade the charm.</exception>
    public async Task<bool> GiveBoneCharmAsync(BoneCharm charm, bool showPopup = true)
    {
        if (charm.Level is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(charm), charm.Level, "charm level must be 1 or 2");
        if (charm.Level == 2 && !charm.HasLevelTwo)
            throw new ArgumentOutOfRangeException(nameof(charm), charm.Index, "this charm has no level 2");

        var owned = await Abilities.ReadCharmsAsync(_bridge);
        if (owned.Any(have => have.Index == charm.Index && have.Level >= charm.Level)) return false;

        if (owned.Any(have => have.Index == charm.Index)) await UpgradeBoneCharmAsync(charm);
        else await AddBoneCharmAsync(charm, owned.Count);

        if (showPopup)
        {
            string icon = charm.Level == 2 ? GameIcons.BoneCharmLevel2 : GameIcons.BoneCharm;
            await _displays.ShowPopupAsync("Bone Charm", icon, GameSounds.BoneCharm);
        }
        return true;
    }

    private async Task AddBoneCharmAsync(BoneCharm charm, int slot)
    {
        string pawn = GamePaths.PlayerPawn;
        var commands = new List<BridgeCommand>
        {
            new("array.resize", pawn, "m_WhaleBoneCharms", (slot + 1).ToString(CultureInfo.InvariantCulture)),
            new("property.set", pawn, $"m_WhaleBoneCharms[{slot}].m_CharmInfoIndex", charm.Index.ToString(CultureInfo.InvariantCulture)),
            new("property.set", pawn, $"m_WhaleBoneCharms[{slot}].m_Level", (charm.Level - 1).ToString(CultureInfo.InvariantCulture)),
        };
        if (!charm.IsFixed)
        {
            var pool = await ReadCharmPoolAsync();
            if (pool.Contains(charm.Index)) commands.AddRange(SetCharmPool(WithoutOne(pool, charm.Index)));
        }
        foreach (var result in await _bridge.RunBatchAsync(commands, stopOnError: true)) result.RequireOk();
    }

    // The game does the upgrade, because writing the level would leave an equipped charm's bonus at the old level. Its
    // command draws from the pool, so the pool holds only this charm while the command runs, all within one frame.
    private async Task UpgradeBoneCharmAsync(BoneCharm charm)
    {
        var pool = await ReadCharmPoolAsync();
        var rest = WithoutOne(pool, charm.Index);
        await _console.PrepareAsync();

        bool restored = false, upgraded = false;
        try
        {
            // This stops at an error, so the command never draws from the full pool.
            var results = await _bridge.RunBatchAsync(
                [.. SetCharmPool([charm.Index]), new("console.run", "givebonecharm"), .. SetCharmPool(rest)],
                stopOnError: true);
            restored = results.All(result => result.IsOk);
        }
        finally
        {
            // After a failure the pool may still hold only this charm, so it has to be put back here.
            upgraded = (await Abilities.ReadCharmsAsync(_bridge)).Contains(charm);
            if (!restored || !upgraded)
            {
                foreach (var result in await _bridge.RunBatchAsync([.. SetCharmPool(upgraded ? rest : pool)], stopOnError: true))
                    result.RequireOk();
            }
        }
        if (!upgraded) throw new BridgeException($"the game did not upgrade bone charm {charm.Index}");
    }

    private async Task<IReadOnlyList<int>> ReadCharmPoolAsync() =>
        (await BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn, CharmPool))
            .Select(element => int.Parse(element, CultureInfo.InvariantCulture))
            .ToList();

    private static IEnumerable<BridgeCommand> SetCharmPool(IReadOnlyList<int> pool) =>
        pool.Select((index, i) => new BridgeCommand(
                "property.set", GamePaths.PlayerPawn, $"{CharmPool}[{i}]", index.ToString(CultureInfo.InvariantCulture)))
            .Prepend(new BridgeCommand(
                "array.resize", GamePaths.PlayerPawn, CharmPool, pool.Count.ToString(CultureInfo.InvariantCulture)));

    // The pool without one entry of this charm, or all of it if the charm is not there.
    private static IReadOnlyList<int> WithoutOne(IReadOnlyList<int> pool, int index)
    {
        var rest = pool.ToList();
        rest.Remove(index);
        return rest;
    }

    /// <summary>Gives a journal or abstract item, such as a blueprint or note.</summary>
    /// <param name="itemPath">The item's tweak path. Its package must be loaded.</param>
    /// <param name="quantity">How many.</param>
    public Task GiveItemAsync(string itemPath, int quantity = 1) =>
        RunActionAsync("OnAddAbstractItem", "DisSeqAct_AddAbstractItem", $"m_pItemToAdd={itemPath}", $"m_Quantity={Positive(quantity)}");

    /// <summary>Adds a weapon or gadget to the player's slots.</summary>
    /// <param name="weapon">The weapon.</param>
    public Task GiveWeaponAsync(Weapon weapon) =>
        RunActionAsync("OnAddInventoryItem", "DisSeqAct_AddInventoryItem", $"m_pItemToAdd={WeaponTweaks[weapon]}");

    /// <summary>
    /// Gives the Heart, which the Outsider dream normally does. Check <see cref="Inventory.ReadAsync"/> first: giving a
    /// second one has not been tried.
    /// </summary>
    public Task GiveHeartAsync() =>
        RunActionAsync("OnAddInventoryItem", "DisSeqAct_AddInventoryItem", "m_pItemToAdd=Twk_Inv_HeartCorvo.Twk_Inv_HeartCorvo");

    /// <summary>Adds ammo. The game clamps it to the player's capacity. Works before the weapon is owned.</summary>
    /// <param name="type">The ammo type.</param>
    /// <param name="amount">How many. The popup shows this number, even if the player had room for fewer.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    public async Task GiveAmmoAsync(AmmoType type, int amount, bool showPopup = true)
    {
        await RunActionAsync("OnModifyAmmo", "DisSeqAct_ModifyAmmo",
            "m_AmmoOp=0",  // add
            "m_Ammo[]=1",
            $"m_Ammo[0].m_AmmoType={(int)type}",
            $"m_Ammo[0].m_AmmoAmount={Positive(amount)}");
        if (!showPopup) return;
        var (name, icon) = AmmoDisplays[type];
        await _displays.ShowPopupAsync(Counted(name, amount), icon, GameSounds.Ammo);
    }

    /// <summary>Adds elixirs.</summary>
    /// <param name="type">Health or mana.</param>
    /// <param name="amount">How many.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    public async Task GiveElixirAsync(ElixirType type, int amount, bool showPopup = true)
    {
        await RunActionAsync("OnModifyElixirCount", "DisSeqAct_ModifyElixirCount",
            $"m_ElixirType={(int)type}", "m_ElixirOp=0", $"m_Value={Positive(amount)}");
        if (!showPopup) return;
        var (name, icon) = type == ElixirType.Health
            ? ("Sokolov's Health Elixir", GameIcons.HealthElixir)
            : ("Piero's Spiritual Remedy", GameIcons.ManaElixir);
        await _displays.ShowPopupAsync(Counted(name, amount), icon, GameSounds.Elixir);
    }

    /// <summary>Adds a key to the player's key ring.</summary>
    /// <param name="name">The key's name string, as the level's key actor has it, such as <c>Piero's Workshop Key</c>.</param>
    /// <param name="keyTweak">The key's tweak path. Defaults to the common key.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    public async Task GiveKeyAsync(string name, string keyTweak = DefaultKeyTweak, bool showPopup = true)
    {
        await RunActionAsync("OnAddKey", "DisSeqAct_AddKey", $"m_Name={name}", $"m_KeyTweaks={keyTweak}");
        if (showPopup) await _displays.ShowPopupAsync(name, GameIcons.Key, GameSounds.Key);
    }

    // The native command creates the action, fills it and calls the handler in one game-thread step, so the garbage
    // collector cannot free the new action partway through.
    private async Task RunActionAsync(string handler, string actionClass, params string[] fields)
    {
        string[] arguments = [GamePaths.PlayerPawn, handler, $"DishonoredGame.{actionClass}", .. fields];
        (await _bridge.RunAsync("action.run", arguments)).RequireOk();
    }

    private static string Counted(string name, int amount) => amount == 1 ? name : $"{name} x{amount}";

    private static string Positive(int amount) =>
        amount > 0
            ? amount.ToString(CultureInfo.InvariantCulture)
            : throw new ArgumentOutOfRangeException(nameof(amount), amount, "must be positive");
}
