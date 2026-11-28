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
/// <para>While <see cref="Inventory.HasBackupAsync"/> is true, the game holds the player's real gear and will overwrite the
/// current inventory when it restores it. Hold coins, ammo, elixirs, keys and items until then.</para>
/// </remarks>
public sealed class Grants
{
    private const string DefaultKeyTweak = "pickups_twk_Keys.Objects.Key_PhysicsOn_twk";

    private static readonly Dictionary<Weapon, string> WeaponTweaks = new()
    {
        [Weapon.Sword] = "Twk_Inv_PlayerSpecific.Twk_Inv_SwordCorvo",
        [Weapon.Crossbow] = "Twk_Inv_PlayerSpecific.Twk_Inv_CrossbowCorvo",
        [Weapon.Pistol] = "Twk_Inv_PlayerSpecific.Twk_Inv_PistolEliteGuard_Player",
        [Weapon.Grenade] = "Twk_Inv_GrenadeCorvo.Twk_Inv_GrenadeCorvo",
        [Weapon.SpringRazor] = "Twk_Inv_PlayerSpecific.Twk_Inv_SpringRazorCorvo",
    };

    private readonly BridgeClient _bridge;
    private readonly CheatConsole _console;

    internal Grants(BridgeClient bridge, CheatConsole console)
    {
        _bridge = bridge;
        _console = console;
    }

    /// <summary>Gives coins.</summary>
    /// <param name="amount">How many. Must be positive.</param>
    public Task GiveCoinsAsync(int amount) => _console.RunAsync($"GiveMoney {Positive(amount)}");

    /// <summary>Gives runes.</summary>
    /// <param name="amount">How many. Must be positive.</param>
    public Task GiveRunesAsync(int amount) => _console.RunAsync($"GiveRunes {Positive(amount)}");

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
    public Task GiveRandomBoneCharmAsync() => _console.RunAsync("givebonecharm");

    /// <summary>
    /// Gives one specific bone charm, random or fixed. A random charm is also taken out of the game's pool, so the game
    /// cannot roll it again for a charm placed in a level.
    /// </summary>
    /// <param name="charm">The charm, by the numbering described on its "Index" parameter.</param>
    /// <returns>False if the player already had it.</returns>
    public async Task<bool> GiveBoneCharmAsync(BoneCharm charm)
    {
        if (charm.Level is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(charm), charm.Level, "charm level must be 1 or 2");
        var owned = await Abilities.ReadCharmsAsync(_bridge);
        if (owned.Contains(charm)) return false;

        string pawn = GamePaths.PlayerPawn;
        int slot = owned.Count;
        var commands = new List<BridgeCommand>
        {
            new("array.resize", pawn, "m_WhaleBoneCharms", (slot + 1).ToString(CultureInfo.InvariantCulture)),
            new("property.set", pawn, $"m_WhaleBoneCharms[{slot}].m_CharmInfoIndex", charm.Index.ToString(CultureInfo.InvariantCulture)),
            new("property.set", pawn, $"m_WhaleBoneCharms[{slot}].m_Level", (charm.Level - 1).ToString(CultureInfo.InvariantCulture)),
        };

        if (!charm.IsFixed)
        {
            // The pool holds one entry per charm level still to roll. Take one entry of this charm out: shift the rest down, then shrink.
            var pool = (await BridgeArrays.ReadElementsAsync(_bridge, pawn, "m_AvailableBoneCharmInfoIndexes"))
                .Select(element => int.Parse(element, CultureInfo.InvariantCulture))
                .ToList();
            int found = pool.IndexOf(charm.Index);
            if (found >= 0)
            {
                pool.RemoveAt(found);
                for (int i = found; i < pool.Count; i++)
                    commands.Add(new("property.set", pawn, $"m_AvailableBoneCharmInfoIndexes[{i}]", pool[i].ToString(CultureInfo.InvariantCulture)));
                commands.Add(new("array.resize", pawn, "m_AvailableBoneCharmInfoIndexes", pool.Count.ToString(CultureInfo.InvariantCulture)));
            }
        }

        foreach (var result in await _bridge.RunBatchAsync(commands, stopOnError: true)) result.RequireOk();
        return true;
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
    /// <param name="amount">How many.</param>
    public Task GiveAmmoAsync(AmmoType type, int amount) =>
        RunActionAsync("OnModifyAmmo", "DisSeqAct_ModifyAmmo",
            "m_AmmoOp=0",  // add
            "m_Ammo[]=1",
            $"m_Ammo[0].m_AmmoType={(int)type}",
            $"m_Ammo[0].m_AmmoAmount={Positive(amount)}");

    /// <summary>Adds elixirs.</summary>
    /// <param name="type">Health or mana.</param>
    /// <param name="amount">How many.</param>
    public Task GiveElixirAsync(ElixirType type, int amount) =>
        RunActionAsync("OnModifyElixirCount", "DisSeqAct_ModifyElixirCount",
            $"m_ElixirType={(int)type}", "m_ElixirOp=0", $"m_Value={Positive(amount)}");

    /// <summary>Adds a key to the player's key ring.</summary>
    /// <param name="name">The key's name string, as the level's key actor has it, such as <c>Piero's Workshop Key</c>.</param>
    /// <param name="keyTweak">The key's tweak path. Defaults to the common key.</param>
    public Task GiveKeyAsync(string name, string keyTweak = DefaultKeyTweak) =>
        RunActionAsync("OnAddKey", "DisSeqAct_AddKey", $"m_Name={name}", $"m_KeyTweaks={keyTweak}");

    // The native command creates the action, fills it and calls the handler in one game-thread step, so the garbage
    // collector cannot free the new action partway through.
    private async Task RunActionAsync(string handler, string actionClass, params string[] fields)
    {
        string[] arguments = [GamePaths.PlayerPawn, handler, $"DishonoredGame.{actionClass}", .. fields];
        (await _bridge.RunAsync("action.run", arguments)).RequireOk();
    }

    private static string Positive(int amount) =>
        amount > 0
            ? amount.ToString(CultureInfo.InvariantCulture)
            : throw new ArgumentOutOfRangeException(nameof(amount), amount, "must be positive");
}
