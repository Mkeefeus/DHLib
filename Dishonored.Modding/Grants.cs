using System.Globalization;
using System.Text.RegularExpressions;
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
/// <para>Grants made while <see cref="Inventory.HasBackupAsync"/> or <see cref="Inventory.HasUpgradeBackupAsync"/> is true
/// are kept: in a game test, the game's restore added the backup to them for counts, upgrades, weapons and keys. Until the
/// restore, the player has only what was given. The Prison's script takes weapons and changes ammo without making a gear
/// backup, so this does not cover it.</para>
/// <para>Keys given silently are written to the key ring directly, because the game's key handler always shows a
/// notification. See <see cref="GiveKeyAsync"/>.</para>
/// <para>Every call can also change a <see cref="SaveMarker"/>. In one frame, it checks that the marker still has the
/// expected ID, gives the item, and then changes the marker. If the marker has another ID, nothing is given and the call
/// throws <see cref="SaveMarkerChangedException"/>. After any other exception, read the marker before retrying. The new ID
/// means the grant ran. The old ID usually means it did not, but a call that failed partway can give the item without
/// changing the marker. The marker cannot show whether the player had room for the item.</para>
/// </remarks>
public sealed partial class Grants
{
    private const string KeyRing = GamePaths.PlayerPawn + ".pKeyRing";
    private const string DefaultKeyTweak = "pickups_twk_Keys.Objects.Key_PhysicsOn_twk";

    // The charm numbers the game can still draw, with one entry for each level.
    private const string CharmPool = "m_AvailableBoneCharmInfoIndexes";

    private const string OwnedCharms = "m_WhaleBoneCharms";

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
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public async Task GiveCoinsAsync(int amount, bool showPopup = true, SaveMarkerChange? marker = null)
    {
        await RunConsoleAsync(marker, $"GiveMoney {Positive(amount)}");
        if (showPopup)
            await _displays.ShowPopupAsync(amount == 1 ? "1 Coin" : $"{amount} Coins", GameIcons.Coin, GameSounds.Coin);
    }

    /// <summary>Gives runes.</summary>
    /// <param name="amount">How many. Must be positive.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public async Task GiveRunesAsync(int amount, bool showPopup = true, SaveMarkerChange? marker = null)
    {
        await RunConsoleAsync(marker, $"GiveRunes {Positive(amount)}");
        if (showPopup)
            await _displays.ShowPopupAsync(amount == 1 ? "Rune" : $"{amount} Runes", GameIcons.Rune, GameSounds.Rune);
    }

    /// <summary>Sets a power to a level.</summary>
    /// <param name="power">The power.</param>
    /// <param name="level">1 or 2.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public Task GivePowerAsync(Power power, int level, SaveMarkerChange? marker = null)
    {
        if (level is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(level), level, "power level must be 1 or 2");
        return RunConsoleAsync(marker, $"addpower {Abilities.ConsoleName(power)} {level}");
    }

    /// <summary>Gives one of Piero's or Sokolov's upgrades.</summary>
    /// <param name="upgrade">Upgrade name without its prefix, such as <c>SilentRunning</c> for <c>Twk_Upgrade_SilentRunning</c>.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public Task GiveUpgradeAsync(string upgrade, SaveMarkerChange? marker = null) =>
        RunActionAsync(marker, "OnGiveUpgrade", "DisSeqAct_GiveUpgrade", $"m_pUpgrade=Twk_Upgrades.Twk_Upgrade_{upgrade}");

    /// <summary>Gives a random bone charm from the game's own pool.</summary>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    /// <param name="includeFixed">
    /// True also draws from the fixed charms the player does not have, which the game's pool never gives. Each of them is
    /// as likely as one entry of the pool. Whether the player owns the DLC they come with is not checked.
    /// </param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public async Task GiveRandomBoneCharmAsync(
        bool showPopup = true, bool includeFixed = false, SaveMarkerChange? marker = null)
    {
        // False means the player got that charm after it was picked, so the game picks one instead.
        if (includeFixed && await PickFixedCharmAsync() is { } charm && await GiveBoneCharmAsync(charm, showPopup, marker))
            return;

        await RunConsoleAsync(marker, "givebonecharm");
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
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    /// <returns>
    /// False if the player already had it at this level or higher. Nothing is shown then, and the marker is neither checked
    /// nor changed, so use <see cref="SaveMarker.ChangeAsync"/> if it should change anyway.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The level is not 1 or 2, or the charm has no level II.</exception>
    /// <exception cref="SaveMarkerChangedException">The marker did not have the expected ID. Nothing was given.</exception>
    /// <exception cref="BridgeException">
    /// A step failed, the game did not upgrade the charm, or the charms the player has or can still draw changed during
    /// the call.
    /// </exception>
    public async Task<bool> GiveBoneCharmAsync(BoneCharm charm, bool showPopup = true, SaveMarkerChange? marker = null)
    {
        if (charm.Level is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(charm), charm.Level, "charm level must be 1 or 2");
        if (charm.Level == 2 && !charm.HasLevelTwo)
            throw new ArgumentOutOfRangeException(nameof(charm), charm.Index, "this charm has no level 2");

        // Made before the other reads, so the checks also catch a change between those reads.
        BridgeCommand[] unchanged = [await ExpectUnchangedAsync(OwnedCharms), await ExpectUnchangedAsync(CharmPool)];
        var owned = (await Abilities.ReadCharmsAsync(_bridge)).ToList();
        if (owned.Any(have => have.Index == charm.Index && have.Level >= charm.Level)) return false;

        int slot = owned.FindIndex(have => have.Index == charm.Index);
        if (slot >= 0) await UpgradeBoneCharmAsync(charm, slot, unchanged, marker);
        else await AddBoneCharmAsync(charm, owned.Count, unchanged, marker);

        if (showPopup)
        {
            string icon = charm.Level == 2 ? GameIcons.BoneCharmLevel2 : GameIcons.BoneCharm;
            await _displays.ShowPopupAsync("Bone Charm", icon, GameSounds.BoneCharm);
        }
        return true;
    }

    private async Task AddBoneCharmAsync(
        BoneCharm charm, int slot, IReadOnlyList<BridgeCommand> unchanged, SaveMarkerChange? marker)
    {
        string pawn = GamePaths.PlayerPawn;
        var commands = new List<BridgeCommand>(unchanged)
        {
            new("array.resize", pawn, OwnedCharms, (slot + 1).ToString(CultureInfo.InvariantCulture)),
            new("property.set", pawn, $"{OwnedCharms}[{slot}].m_CharmInfoIndex", charm.Index.ToString(CultureInfo.InvariantCulture)),
            new("property.set", pawn, LevelOf(slot), RawLevel(charm)),
        };
        if (!charm.IsFixed)
        {
            var pool = await ReadCharmPoolAsync();
            if (pool.Contains(charm.Index)) commands.AddRange(SetCharmPool(WithoutOne(pool, charm.Index)));
        }
        await RunAsync(marker, commands);
    }

    // The game does the upgrade, because writing the level would leave an equipped charm's bonus at the old level. Its
    // command draws from the pool, so the pool holds only this charm while the command runs, all within one frame.
    private async Task UpgradeBoneCharmAsync(
        BoneCharm charm, int slot, IReadOnlyList<BridgeCommand> unchanged, SaveMarkerChange? marker)
    {
        var pool = await ReadCharmPoolAsync();
        var rest = WithoutOne(pool, charm.Index);
        BridgeCommand[] checks = [.. unchanged, await _console.PrepareAsync()];

        // This stops at an error, so the command never draws from the full pool, and the marker only changes if the
        // game upgraded the charm.
        var results = await SaveMarkerChange.RunAsync(_bridge,
            [
                .. checks,
                .. SetCharmPool([charm.Index]),
                new("console.run", "givebonecharm"),
                new("property.expect", GamePaths.PlayerPawn, LevelOf(slot), RawLevel(charm)),
                .. SetCharmPool(rest),
            ], marker);
        if (results.All(result => result.IsOk)) return;

        // Until the first write to the pool runs, there is nothing to put back. After a timeout, it may have run.
        if (results[checks.Length].Status is BridgeStatus.Ok or BridgeStatus.TimedOut)
            await RestoreCharmPoolAsync(charm, pool, rest);
        foreach (var result in results) result.RequireOk();
    }

    // Puts the pool back after a failed upgrade. A pool that does not look like the upgrade's is left alone, because a
    // save may have been loaded since.
    private async Task RestoreCharmPoolAsync(BoneCharm charm, IReadOnlyList<int> pool, IReadOnlyList<int> rest)
    {
        BridgeCommand[] unchanged = [await ExpectUnchangedAsync(OwnedCharms), await ExpectUnchangedAsync(CharmPool)];
        var current = await ReadCharmPoolAsync();
        if (current.Count > 1 || current.Any(index => index != charm.Index)) return;

        bool upgraded = (await Abilities.ReadCharmsAsync(_bridge)).Contains(charm);
        await RunAsync(null, [.. unchanged, .. SetCharmPool(upgraded ? rest : pool)]);
    }

    private static string LevelOf(int slot) => $"{OwnedCharms}[{slot}].m_Level";

    // The game counts levels from 0.
    private static string RawLevel(BoneCharm charm) => (charm.Level - 1).ToString(CultureInfo.InvariantCulture);

    // A check that fails if the list has changed since this call. It compares up to 200 elements, which is more than
    // either charm list holds.
    private async Task<BridgeCommand> ExpectUnchangedAsync(string list)
    {
        string current = (await _bridge.RunAsync("property.get", GamePaths.PlayerPawn, list)).RequireOk();
        return new BridgeCommand("property.expect", GamePaths.PlayerPawn, list, current);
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
    /// <param name="itemPath">The item's tweak path. Its package must be loaded, unless <paramref name="loadPackage"/> is true.</param>
    /// <param name="quantity">How many.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    /// <param name="loadPackage">
    /// True first loads the item's standalone package file (<see cref="Packages.SeekFreeFileOf"/>) in the same frame, so
    /// the item can be given where the level did not load it. The bridge must support <c>package.load</c>.
    /// </param>
    public Task GiveItemAsync(string itemPath, int quantity = 1, SaveMarkerChange? marker = null, bool loadPackage = false)
    {
        var give = ActionCommand("OnAddAbstractItem", "DisSeqAct_AddAbstractItem", $"m_pItemToAdd={itemPath}", $"m_Quantity={Positive(quantity)}");
        return RunAsync(marker, loadPackage
            ? [new("package.load", Packages.SeekFreeFileOf(itemPath)), give]
            : [give]);
    }

    /// <summary>Adds a weapon or gadget to the player's slots.</summary>
    /// <param name="weapon">The weapon.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public Task GiveWeaponAsync(Weapon weapon, SaveMarkerChange? marker = null) =>
        RunActionAsync(marker, "OnAddInventoryItem", "DisSeqAct_AddInventoryItem", $"m_pItemToAdd={WeaponTweaks[weapon]}");

    /// <summary>
    /// Gives the Heart, which the Outsider dream normally does. Check <see cref="Inventory.ReadAsync"/> first: giving a
    /// second one has not been tried.
    /// </summary>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public Task GiveHeartAsync(SaveMarkerChange? marker = null) =>
        RunActionAsync(marker, "OnAddInventoryItem", "DisSeqAct_AddInventoryItem", "m_pItemToAdd=Twk_Inv_HeartCorvo.Twk_Inv_HeartCorvo");

    /// <summary>Adds ammo. The game clamps it to the player's capacity. Works before the weapon is owned.</summary>
    /// <param name="type">The ammo type.</param>
    /// <param name="amount">How many. The popup shows this number, even if the player had room for fewer.</param>
    /// <param name="showPopup">False gives silently. By default the pickup popup and sound follow.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public async Task GiveAmmoAsync(AmmoType type, int amount, bool showPopup = true, SaveMarkerChange? marker = null)
    {
        await RunActionAsync(marker, "OnModifyAmmo", "DisSeqAct_ModifyAmmo",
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
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    public async Task GiveElixirAsync(ElixirType type, int amount, bool showPopup = true, SaveMarkerChange? marker = null)
    {
        await RunActionAsync(marker, "OnModifyElixirCount", "DisSeqAct_ModifyElixirCount",
            $"m_ElixirType={(int)type}", "m_ElixirOp=0", $"m_Value={Positive(amount)}");
        if (!showPopup) return;
        var (name, icon) = type == ElixirType.Health
            ? ("Sokolov's Health Elixir", GameIcons.HealthElixir)
            : ("Piero's Spiritual Remedy", GameIcons.ManaElixir);
        await _displays.ShowPopupAsync(Counted(name, amount), icon, GameSounds.Elixir);
    }

    /// <summary>Adds a key to the player's key ring.</summary>
    /// <remarks>
    /// The game's own handler (<c>OnAddKey</c>) always shows the game's key notification, so a silent grant does not use it.
    /// It writes the key ring entry directly instead: the name, the tweak and the display name from the game's
    /// <c>RPG.DisKeyNames</c> text, in one frame. Like the handler, it does not check for a key with the same name.
    /// </remarks>
    /// <param name="name">The key's name string, as the level's key actor has it, such as <c>Piero's Workshop Key</c>.
    /// A name the game has no text for shows as <c>?INT?RPG.DisKeyNames.name?</c>.</param>
    /// <param name="keyTweak">The key's tweak path. Defaults to the common key.</param>
    /// <param name="showPopup">False gives silently, with no notification. By default the pickup popup and sound follow.</param>
    /// <param name="marker">A marker change to make in the same frame. By default no marker is checked or changed.</param>
    /// <exception cref="BridgeException">For a silent grant: the key ring changed while the key was being added. Nothing was
    /// given; try again.</exception>
    public async Task GiveKeyAsync(
        string name, string keyTweak = DefaultKeyTweak, bool showPopup = true, SaveMarkerChange? marker = null)
    {
        if (!showPopup)
        {
            await AddKeyEntryAsync(name, keyTweak, marker);
            return;
        }
        await RunActionAsync(marker, "OnAddKey", "DisSeqAct_AddKey", $"m_Name={name}", $"m_KeyTweaks={keyTweak}");
        await _displays.ShowPopupAsync(name, GameIcons.Key, GameSounds.Key);
    }

    private async Task AddKeyEntryAsync(string name, string keyTweak, SaveMarkerChange? marker)
    {
        string localized = (await _bridge.RunAsync("function.call", GamePaths.PlayerPawn, "Localize", "DisKeyNames", name, "RPG")).RequireOk();
        Match text = LocalizedPattern().Match(localized);
        if (!text.Success) throw new BridgeException($"unexpected text lookup result: {localized}");

        // The check makes the batch stop if the ring changed since it was read, such as by a pickup or a load.
        string ring = (await _bridge.RunAsync("property.get", KeyRing, "m_Keys")).RequireOk();
        Match count = KeyCountPattern().Match(ring);
        if (!count.Success) throw new BridgeException($"unexpected key ring: {ring[..Math.Min(60, ring.Length)]}");
        int index = int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture);
        string entry = $"m_Keys[{index}]";
        await RunAsync(marker,
        [
            new("property.expect", KeyRing, "m_Keys", ring),
            new("array.resize", KeyRing, "m_Keys", (index + 1).ToString(CultureInfo.InvariantCulture)),
            new("property.set", KeyRing, $"{entry}.m_Name", name),
            new("property.set", KeyRing, $"{entry}.m_pTweaks", keyTweak),
            new("property.set", KeyRing, $"{entry}.m_LocalizedName", text.Groups[1].Value),
        ]);
    }

    // The native command creates the action, fills it and calls the handler in one game-thread step, so the garbage
    // collector cannot free the new action partway through.
    private Task RunActionAsync(SaveMarkerChange? marker, string handler, string actionClass, params string[] fields) =>
        RunAsync(marker, [ActionCommand(handler, actionClass, fields)]);

    private static BridgeCommand ActionCommand(string handler, string actionClass, params string[] fields) =>
        new("action.run", [GamePaths.PlayerPawn, handler, $"DishonoredGame.{actionClass}", .. fields]);

    private async Task RunConsoleAsync(SaveMarkerChange? marker, string command) =>
        await RunAsync(marker, [await _console.PrepareAsync(), new("console.run", command)]);

    private async Task RunAsync(SaveMarkerChange? marker, IReadOnlyList<BridgeCommand> commands)
    {
        foreach (var result in await SaveMarkerChange.RunAsync(_bridge, commands, marker)) result.RequireOk();
    }

    private static string Counted(string name, int amount) => amount == 1 ? name : $"{name} x{amount}";

    [GeneratedRegex(@"^ReturnValue = ""(.*)""$", RegexOptions.Singleline)]
    private static partial Regex LocalizedPattern();

    [GeneratedRegex(@"^\[(\d+)\]")]
    private static partial Regex KeyCountPattern();

    private static string Positive(int amount) =>
        amount > 0
            ? amount.ToString(CultureInfo.InvariantCulture)
            : throw new ArgumentOutOfRangeException(nameof(amount), amount, "must be positive");
}
