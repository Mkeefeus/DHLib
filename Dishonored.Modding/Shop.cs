using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>One entry of a shop.</summary>
/// <param name="Index">Its position in the shop's list, used to change it.</param>
/// <param name="Name">The name shown.</param>
/// <param name="Description">The description shown. It can hold the game's markup.</param>
/// <param name="Item">The path of what it sells, such as <c>Twk_Upgrades.Twk_Upgrade_Spyglass1</c>.</param>
/// <param name="AdditionalItem">Something sold along with it, or null.</param>
/// <param name="Section">The tab: for Piero 0 is supplies, 1 weapon upgrades and 2 gear upgrades.</param>
/// <param name="Cost">The price in coins.</param>
/// <param name="Prerequisites">Paths of what the player must own to buy it.</param>
public sealed record ShopEntry(int Index, string Name, string Description, string Item, string? AdditionalItem, int Section, int Cost,
    IReadOnlyList<string> Prerequisites);

/// <summary>A renamed copy of a pickup that a shop can sell.</summary>
/// <param name="Pickup">What the entry sells: pass it to <see cref="Shop.SetItemAsync"/>.</param>
/// <param name="Item">What the player receives on buying it: watch for it with <see cref="Shop.HoldsItemAsync"/>.</param>
public sealed record ShopDisplayItem(string Pickup, string Item);

/// <summary>Reads and changes the shops' lists, makes stand-ins for them to sell, and reads or removes what a purchase gave.</summary>
/// <remarks>
/// <para>Piero's shop sells upgrades and hides an upgrade entry once the player owns what it sells: use
/// <see cref="CreateStandInAsync"/>. Griff's shop lists no upgrades at all (pointing an entry at one hides it): use
/// <see cref="CreateDisplayItemAsync"/>.</para>
/// <para>Changes live in the running game only: loading a save, or loading the shop's level again, puts the original entries
/// back and blanks a stand-in's name, so the caller applies its changes again. A shop can only be read or changed while the
/// level that holds it is loaded.</para>
/// </remarks>
public sealed partial class Shop
{
    /// <summary>Piero's shop, loaded in the hub.</summary>
    public const string Piero = "Stores_Twk.Stores.Twk_Store_Craftsman";

    /// <summary>Griff's shop, loaded with the Mission 1 and 2 street levels.</summary>
    public const string Griff = "Stores_Twk.Stores.Twk_Store_GriffShop";

    /// <summary>The upgrade a stand-in is copied from unless the caller names another.</summary>
    public const string DefaultStandInTemplate = "Twk_Upgrades.Twk_Upgrade_AmmoPouch2";

    private const string StoreScreen = "DisGFxMoviePlayerStore";
    private const string BuyFunction = "Req_BuyItem";

    private readonly BridgeClient _bridge;
    private readonly GameEvents _events;
    private bool _started;

    internal Shop(BridgeClient bridge, GameEvents events)
    {
        _bridge = bridge;
        _events = events;
    }

    /// <summary>
    /// Raised when the player clicks Buy in a shop, after <see cref="StartAsync"/>. The game does not say which entry, and the
    /// click may be handled a moment later, so compare <see cref="ReadOwnedUpgradesAsync"/> to see what changed. Handlers
    /// must be quick.
    /// </summary>
    public event Action? BuyClicked;

    /// <summary>Starts watching for <see cref="BuyClicked"/>. Safe to call more than once. The watch survives save loads.</summary>
    public async Task StartAsync()
    {
        if (_started) return;
        await _events.StartAsync();
        (await _bridge.RunAsync("events.watch", StoreScreen, BuyFunction)).RequireOk();
        _events.ScriptEvent += OnScriptEvent;
        _started = true;
    }

    /// <summary>True if the shop's level is loaded.</summary>
    /// <param name="shop">The shop's path, such as <see cref="Piero"/>.</param>
    public async Task<bool> IsLoadedAsync(string shop) => (await _bridge.RunAsync("property.get", shop, "m_StoreItems")).IsOk;

    /// <summary>Reads every entry of a shop.</summary>
    /// <param name="shop">The shop's path.</param>
    /// <exception cref="BridgeException">The shop is not loaded, or an entry could not be read.</exception>
    public async Task<IReadOnlyList<ShopEntry>> ReadEntriesAsync(string shop) =>
        (await BridgeArrays.ReadElementsAsync(_bridge, shop, "m_StoreItems")).Select(Parse).ToList();

    /// <summary>Changes what an entry sells.</summary>
    /// <param name="shop">The shop's path.</param>
    /// <param name="index">The entry.</param>
    /// <param name="item">The path of an upgrade or other sellable object.</param>
    public Task SetItemAsync(string shop, int index, string item) => SetAsync(shop, $"{Entry(index)}.m_Item", item);

    /// <summary>Changes what is sold along with an entry. Null removes it.</summary>
    /// <param name="shop">The shop's path.</param>
    /// <param name="index">The entry.</param>
    /// <param name="item">The path, or null for nothing.</param>
    public Task SetAdditionalItemAsync(string shop, int index, string? item) =>
        SetAsync(shop, $"{Entry(index)}.m_AdditionalItem", item ?? "None");

    /// <summary>Changes the name and description an entry shows.</summary>
    /// <param name="shop">The shop's path.</param>
    /// <param name="index">The entry.</param>
    /// <param name="name">The name.</param>
    /// <param name="description">The description.</param>
    public async Task SetTextAsync(string shop, int index, string name, string description)
    {
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", shop, $"{Entry(index)}.m_Name", name),
            new BridgeCommand("property.set", shop, $"{Entry(index)}.m_Description", description),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
    }

    /// <summary>Changes one thing the player must own before buying an entry. It cannot add or remove requirements.</summary>
    /// <param name="shop">The shop's path.</param>
    /// <param name="index">The entry.</param>
    /// <param name="prerequisite">Which of the entry's prerequisites, as listed in <see cref="ShopEntry.Prerequisites"/>.</param>
    /// <param name="item">The path to require instead.</param>
    public Task SetPrerequisiteAsync(string shop, int index, int prerequisite, string item)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(prerequisite);
        return SetAsync(shop, $"{Entry(index)}.m_Prerequisites[{prerequisite.ToString(CultureInfo.InvariantCulture)}]", item);
    }

    /// <summary>The path of the stand-in upgrade with this number, whether or not it exists.</summary>
    /// <param name="number">The caller's number for it.</param>
    public static string StandInPath(int number) => string.Create(CultureInfo.InvariantCulture, $"Transient.DisTweaks_Upgrade_{number}");

    /// <summary>
    /// Makes an upgrade with no effect that a shop can sell, or takes over the one with this number if it exists (a save that
    /// refers to it creates a blank one on load). It has the same path every session, so saves and the caller can rely on it.
    /// </summary>
    /// <param name="number">A number of the caller's choosing. Use large ones (1000 and up): the game numbers its own objects from 0.</param>
    /// <param name="name">The upgrade's name.</param>
    /// <param name="description">The upgrade's description.</param>
    /// <param name="template">The upgrade to copy, which gives the icon. It must be loaded.</param>
    /// <returns>The stand-in's path.</returns>
    public async Task<string> CreateStandInAsync(int number, string name, string description = "", string template = DefaultStandInTemplate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1000);
        string path = StandInPath(number);
        if (!(await _bridge.RunAsync("property.get", path, "m_Name")).IsOk)
        {
            (await _bridge.RunAsync("object.construct", "DishonoredGame.DisTweaks_Upgrade", "-",
                string.Create(CultureInfo.InvariantCulture, $"DisTweaks_Upgrade_{number}"), template, "pin")).RequireOk();
        }
        else
        {
            (await _bridge.RunAsync("object.pin", path)).RequireOk();
        }

        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("array.resize", path, "m_Attributes", "0"),
            new BridgeCommand("array.resize", path, "m_RevertedUpgrades", "0"),
            new BridgeCommand("property.set", path, "m_pParentUpgrade", "None"),
            new BridgeCommand("property.set", path, "m_pHostItemType", "None"),
            new BridgeCommand("property.set", path, "m_pAddItemIfMissing", "None"),
            new BridgeCommand("property.set", path, "m_Name", name),
            new BridgeCommand("property.set", path, "m_Description", description),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
        return path;
    }

    /// <summary>The full paths of the upgrades the player owns, stand-ins included.</summary>
    public Task<IReadOnlyList<string>> ReadOwnedUpgradesAsync() => BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn, "m_Upgrades");

    /// <summary>
    /// Takes an upgrade off the player's list. Meant for stand-ins, which have no effect. A real upgrade's effect may stay
    /// until the next load.
    /// </summary>
    /// <param name="path">The upgrade's full path.</param>
    /// <returns>False if the player did not own it.</returns>
    public async Task<bool> RemoveOwnedUpgradeAsync(string path)
    {
        var owned = (await ReadOwnedUpgradesAsync()).ToList();
        int found = owned.IndexOf(path);
        if (found < 0) return false;
        owned.RemoveAt(found);

        // One batch, so the list is rewritten within a single game frame.
        var commands = new List<BridgeCommand>();
        for (int i = found; i < owned.Count; i++)
            commands.Add(new("property.set", GamePaths.PlayerPawn, $"m_Upgrades[{i.ToString(CultureInfo.InvariantCulture)}]", owned[i]));
        commands.Add(new("array.resize", GamePaths.PlayerPawn, "m_Upgrades", owned.Count.ToString(CultureInfo.InvariantCulture)));
        foreach (var result in await _bridge.RunBatchAsync(commands, stopOnError: true)) result.RequireOk();
        return true;
    }

    private void OnScriptEvent(GameEvent gameEvent)
    {
        if (gameEvent.ClassName == StoreScreen && gameEvent.FunctionName == BuyFunction) BuyClicked?.Invoke();
    }

    /// <summary>
    /// Makes a renamed copy of a pickup that sells a journal item, such as a blueprint, with a copy of that item. The player
    /// receives the copy and nothing else. Takes over the objects with this number if they exist. Their paths are the same
    /// every session.
    /// </summary>
    /// <remarks>
    /// Create it before changing the entry: the template must be loaded, and the game can unload an entry's original pickup
    /// once nothing sells it (this call pins the template so that does not happen).
    /// </remarks>
    /// <param name="number">A number of the caller's choosing, 1000 or more.</param>
    /// <param name="name">The item's name.</param>
    /// <param name="description">The item's description.</param>
    /// <param name="pickupTemplate">The pickup to copy, normally the entry's own <see cref="ShopEntry.Item"/>.</param>
    /// <exception cref="BridgeException">The template is not loaded or sells no journal item, or a step failed.</exception>
    public async Task<ShopDisplayItem> CreateDisplayItemAsync(int number, string name, string description, string pickupTemplate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1000);
        var display = new ShopDisplayItem(
            string.Create(CultureInfo.InvariantCulture, $"Transient.DisTweaks_AbstractItemPickup_{number}"),
            string.Create(CultureInfo.InvariantCulture, $"Transient.DisAbstractItem_{number}"));
        string itemTemplate = (await _bridge.RunAsync("property.get", pickupTemplate, "m_pAbstractItem")).RequireOk();
        if (itemTemplate == "None") throw new BridgeException($"{pickupTemplate} sells no journal item");
        (await _bridge.RunAsync("object.pin", pickupTemplate)).RequireOk();

        await CreateOrPinAsync("DisAbstractItem", number, display.Item, itemTemplate);
        await CreateOrPinAsync("DisTweaks_AbstractItemPickup", number, display.Pickup, pickupTemplate);

        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", display.Item, "m_ItemName", name),
            new BridgeCommand("property.set", display.Item, "m_Description", description),
            new BridgeCommand("property.set", display.Item, "m_bRemoveAtZeroQuantity", "True"),
            new BridgeCommand("property.set", display.Pickup, "m_pAbstractItem", display.Item),
            new BridgeCommand("property.set", display.Pickup, "m_SingleItemPickupMessage", ""),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
        return display;
    }

    /// <summary>True if the player has this journal item, such as a bought display item.</summary>
    /// <param name="item">The item's full path.</param>
    public async Task<bool> HoldsItemAsync(string item) =>
        (await BridgeArrays.ReadElementsAsync(_bridge, GamePaths.PlayerPawn + ".pInventory", "m_AbstractItem"))
            .Any(element => element.Contains($"m_pItem={item},", StringComparison.Ordinal));

    /// <summary>Takes one of a journal item from the player, with the game's own remove action. Meant for display items.</summary>
    /// <param name="item">The item's full path.</param>
    /// <returns>False if the player did not have it.</returns>
    public async Task<bool> RemoveItemAsync(string item)
    {
        if (!await HoldsItemAsync(item)) return false;
        (await _bridge.RunAsync("action.run", GamePaths.PlayerPawn, "OnRemoveAbstractItem", "DishonoredGame.DisSeqAct_RemoveAbstractItem",
            $"m_pItemToRemove={item}", "m_Quantity=1")).RequireOk();
        return true;
    }

    private async Task CreateOrPinAsync(string className, int number, string path, string template)
    {
        if ((await _bridge.RunAsync("object.pin", path)).IsOk) return;  // it exists already
        (await _bridge.RunAsync("object.construct", $"DishonoredGame.{className}", "-",
            string.Create(CultureInfo.InvariantCulture, $"{className}_{number}"), template, "pin")).RequireOk();
    }

    private async Task SetAsync(string target, string property, string value) =>
        (await _bridge.RunAsync("property.set", target, property, value)).RequireOk();

    private static string Entry(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return $"m_StoreItems[{index.ToString(CultureInfo.InvariantCulture)}]";
    }

    private static ShopEntry Parse(string text, int index)
    {
        Match entry = EntryPattern().Match(text);
        if (!entry.Success) throw new BridgeException($"unexpected shop entry: {text[..Math.Min(80, text.Length)]}");
        string additional = entry.Groups["additional"].Value;
        return new ShopEntry(index, entry.Groups["name"].Value, entry.Groups["description"].Value, entry.Groups["item"].Value,
            additional == "None" ? null : additional,
            int.Parse(entry.Groups["section"].Value, CultureInfo.InvariantCulture),
            CostPattern().Match(entry.Groups["cost"].Value) is { Success: true } cost
                ? int.Parse(cost.Groups[1].Value, CultureInfo.InvariantCulture)
                : 0,
            PrerequisitePattern().Matches(entry.Groups["prerequisites"].Value).Select(match => match.Groups[1].Value).ToList());
    }

    [GeneratedRegex("""^\(m_Name="(?<name>.*?)",m_Description="(?<description>.*?)",m_StoreIconName=".*?",m_SubSectionIndex=(?<section>\d+),m_Cost=(?<cost>.*?),m_Prerequisites=\[\d+\]\{(?<prerequisites>.*?)\},m_VisibilityPrereqIdx=.*?,m_Item=(?<item>[^,]+),m_AdditionalItem=(?<additional>[^,]+),""", RegexOptions.Singleline)]
    private static partial Regex EntryPattern();

    [GeneratedRegex(@"m_Quantity=(\d+)")]
    private static partial Regex CostPattern();

    [GeneratedRegex(@"\d+: ([^,}]+)")]
    private static partial Regex PrerequisitePattern();
}
