using System.Globalization;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>End-screen "Found" counters. The value is the game's stat index.</summary>
public enum FoundStat
{
    /// <summary>Coins found.</summary>
    Coins = 33,

    /// <summary>Runes found.</summary>
    Runes = 34,

    /// <summary>Bone charms found.</summary>
    BoneCharms = 35,
}

/// <summary>
/// Makes a pickup show a different item. The crosshair and the pickup popup use the display name, the player receives
/// nothing, and the game removes the pickup as usual. Useful for items that belong to something outside the game.
/// </summary>
/// <remarks>
/// A save load restores every pickup, so apply displays again after each load. The display objects are kept for the whole
/// game session and reused. A redirected pickup does not count toward the end screen's Found totals, so call
/// <see cref="AddFoundAsync"/> if it should.
/// </remarks>
public sealed class PickupDisplays
{
    private const string PickupSound = GameSounds.Ammo;
    private const string CoinItem = "Money_twk_Abs.AbstractItems.Coins_AbsItm";

    // Pickup classes keep their tweak in differently named fields.
    private static readonly string[] TweakFields =
        ["m_pTweaks", "m_pStatPickupTweaks", "m_pPickupTweaks", "m_pKeyTweaks", "m_pInvPickupTweaks", "m_pGenericPickupTweaks"];

    // Extra text some pickup classes show, such as a blueprint's "New upgrade available at Piero's".
    private static readonly string[] ExtraMessages = ["m_SingleItemPickupMessage", "m_OnPickupMessage", "m_SingleAmmoPickupMessage"];

    private readonly BridgeClient _bridge;
    private readonly Sounds _sounds;
    private readonly Icons _icons;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<(string Name, string? Icon, string Sound), DisplayKit> _kits = [];
    private readonly Dictionary<(string Tweak, string Name), string> _clones = [];
    private readonly Dictionary<string, string> _cloneOrigins = [];
    private readonly Dictionary<PickupId, (string Field, string Original)> _replaced = [];
    private bool _hooked;

    internal PickupDisplays(BridgeClient bridge, Sounds sounds, Icons icons)
    {
        _bridge = bridge;
        _sounds = sounds;
        _icons = icons;
    }

    /// <summary>Makes the pickup's next collection show this item and grant nothing.</summary>
    /// <param name="pickup">The pickup. Its level must be loaded.</param>
    /// <param name="displayName">The name to show.</param>
    /// <param name="icon">
    /// An icon name, such as one from <see cref="GameIcons"/> or added with <see cref="Icons.AddAsync"/>. Null keeps the
    /// coin icon.
    /// </param>
    /// <exception cref="BridgeException">The pickup is not loaded, or a step failed.</exception>
    /// <exception cref="IOException">The game's file with the power icons could not be opened.</exception>
    /// <exception cref="InvalidDataException">The game's file with the power icons could not be read.</exception>
    public async Task ShowAsync(PickupId pickup, string displayName, string? icon = null)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_hooked)
            {
                (await _bridge.RunAsync("pickup.hook", GameEvents.PickupClasses)).RequireOk();
                _hooked = true;
            }

            DisplayKit kit = await GetKitAsync(displayName, icon, PickupSound);
            var (field, current) = await FindTweakAsync(pickup);
            string original = _cloneOrigins.GetValueOrDefault(current, current);  // already showing something else
            string clone = await GetCloneAsync(original, displayName);

            (await _bridge.RunBatchAsync(
            [
                new BridgeCommand("property.set", pickup.ObjectPath, field, clone),
                new BridgeCommand("pickup.mark", pickup.ObjectPath, kit.GiveAction, kit.RemoveAction),
            ], stopOnError: true)).ToList().ForEach(result => result.RequireOk());
            _replaced[pickup] = (field, original);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Puts the pickup's own name back. Use it for notes, which stay in the world after being taken.
    /// </summary>
    /// <param name="pickup">The pickup.</param>
    public async Task RestoreAsync(PickupId pickup)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_replaced.Remove(pickup, out var entry)) return;
            (await _bridge.RunAsync("property.set", pickup.ObjectPath, entry.Field, entry.Original)).RequireOk();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Shows the game's pickup popup now, without a pickup in the world. The player receives nothing: a display item is
    /// given to raise the popup and removed again.
    /// </summary>
    /// <param name="text">The name to show.</param>
    /// <param name="icon">
    /// An icon name, such as one from <see cref="GameIcons"/> or added with <see cref="Icons.AddAsync"/>. Null shows the
    /// coin icon.
    /// </param>
    /// <param name="sound">
    /// The path of a sound event, such as one from <see cref="GameSounds"/>. Null plays the ammo pickup sound. Any other
    /// sound than those in <see cref="GameSounds"/> must already be loaded.
    /// </param>
    /// <remarks>
    /// A sound from <see cref="GameSounds"/> is loaded first if the game does not have it, and is then kept until the game
    /// quits, as with <see cref="Sounds.LoadAsync(string)"/>. Power icons are loaded and kept the same way, as with
    /// <see cref="Icons.LoadAsync"/>. Each new combination of text, icon and sound also keeps a set of display objects for
    /// the rest of the game session.
    /// </remarks>
    /// <exception cref="BridgeException">
    /// A step failed, or the bridge is too old to load sounds or create textures.
    /// </exception>
    /// <exception cref="IOException">The game's file with the power icons could not be opened.</exception>
    /// <exception cref="InvalidDataException">The game's file with the power icons could not be read.</exception>
    public async Task ShowPopupAsync(string text, string? icon = null, string? sound = null)
    {
        await _lock.WaitAsync();
        try
        {
            string popupSound = sound ?? PickupSound;
            // Asked every time, because only the game knows whether the sound is still there, such as after a restart.
            if (GameSounds.Banks.ContainsKey(popupSound)) await _sounds.LoadAsync(popupSound);

            DisplayKit kit = await GetKitAsync(text, icon, popupSound);
            var results = await _bridge.RunBatchAsync(
            [
                new BridgeCommand("action.run", GamePaths.PlayerPawn, "OnGivePickup",
                    "DishonoredGame.DisSeqAct_GivePickup", $"m_pPickup={kit.Tweak}"),
                new BridgeCommand("action.run", GamePaths.PlayerPawn, "OnRemoveAbstractItem",
                    "DishonoredGame.DisSeqAct_RemoveAbstractItem", $"m_pItemToRemove={kit.Item}", "m_Quantity=1"),
            ], stopOnError: true);
            foreach (var result in results) result.RequireOk();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Adds to an end-screen Found counter for the current mission.</summary>
    /// <param name="stat">The counter.</param>
    /// <param name="amount">How much to add.</param>
    public async Task AddFoundAsync(FoundStat stat, int amount = 1)
    {
        string node = await KismetAction.CreateAsync(_bridge, "DishonoredGame.DisSeqAct_IncrementPlayerStat");
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", node, "m_StatToIncrement", ((int)stat).ToString(CultureInfo.InvariantCulture)),
            new BridgeCommand("property.set", node, "m_fNumToIncrementBy", amount.ToString(CultureInfo.InvariantCulture)),
            KismetAction.Attach(node),
            KismetAction.Activate(node),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
    }

    /// <summary>Shows a short status message on the HUD, such as what the player just received.</summary>
    /// <param name="message">The text.</param>
    public async Task ShowMessageAsync(string message)
    {
        string node = await KismetAction.CreateAsync(_bridge, "DishonoredGame.DisSeqAct_ShowHUDMessage");
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", node, "m_Message", message),
            KismetAction.Attach(node),
            KismetAction.Activate(node),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();
    }

    private async Task<(string Field, string Tweak)> FindTweakAsync(PickupId pickup)
    {
        var values = await _bridge.RunBatchAsync(
            TweakFields.Select(field => new BridgeCommand("property.get", pickup.ObjectPath, field)).ToList());
        for (int i = 0; i < TweakFields.Length; i++)
            if (values[i].IsOk && values[i].Output != "None") return (TweakFields[i], values[i].Output);
        throw new BridgeException($"no tweak found on {pickup} (is its level loaded?)");
    }

    // One set of display objects per name, icon and sound, pinned so the garbage collector keeps them across loads.
    private async Task<DisplayKit> GetKitAsync(string name, string? icon, string sound)
    {
        if (_kits.TryGetValue((name, icon, sound), out var kit)) return kit;
        if (icon is not null) await _icons.LoadAsync(icon);

        string item = await CreatePinnedAsync("DishonoredGame.DisAbstractItem", CoinItem);
        string tweak = await CreatePinnedAsync("DishonoredGame.DisTweaks_AbstractItemPickup");
        string interactable = (await _bridge.RunAsync("property.get", tweak, "m_pInteractableTweaks")).RequireOk();
        (await _bridge.RunAsync("object.pin", interactable)).RequireOk();
        string give = await CreatePinnedAsync("DishonoredGame.DisSeqAct_GivePickup");
        string remove = await CreatePinnedAsync("DishonoredGame.DisSeqAct_RemoveAbstractItem");

        // The item is a copy of the coin item, so it already has a working icon.
        if (icon is not null) (await _bridge.RunAsync("property.set", item, "m_JournalIconName", icon)).RequireOk();

        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.set", item, "m_ItemName", name),
            new BridgeCommand("property.set", item, "m_PluralItemName", name),
            new BridgeCommand("property.set", item, "m_bRemoveAtZeroQuantity", "True"),
            new BridgeCommand("property.set", tweak, "m_pAbstractItem", item),
            new BridgeCommand("property.set", tweak, "m_Quantity", "1"),
            new BridgeCommand("property.set", tweak, "m_pPickupSoundEvent", sound),
            new BridgeCommand("property.set", tweak, "m_bIsKeyItem", "True"),
            new BridgeCommand("property.set", tweak, "m_bNoPhysics", "True"),
            new BridgeCommand("property.set", tweak, "m_bFixupDefaultsCalled", "True"),
            new BridgeCommand("property.set", tweak, "m_bBeenLocalized", "True"),
            new BridgeCommand("property.set", interactable, "m_Name", name),
            new BridgeCommand("property.set", give, "m_pPickup", tweak),
            new BridgeCommand("property.set", remove, "m_pItemToRemove", item),
            new BridgeCommand("property.set", remove, "m_Quantity", "1"),
        ], stopOnError: true);
        foreach (var result in results) result.RequireOk();

        kit = new DisplayKit(item, tweak, give, remove);
        _kits[(name, icon, sound)] = kit;
        return kit;
    }

    // A copy of the pickup's own tweak keeps its model and effects, with only the crosshair name changed.
    private async Task<string> GetCloneAsync(string original, string name)
    {
        if (_clones.TryGetValue((original, name), out string? existing)) return existing;

        string found = (await _bridge.RunAsync("object.find", original[(original.LastIndexOf('.') + 1)..], "Object", "50")).RequireOk();
        string line = found.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .FirstOrDefault(entry => entry.EndsWith(" " + original, StringComparison.Ordinal))
                      ?? throw new BridgeException($"tweak not found: {original}");
        string className = line[..line.IndexOf(' ')];

        string clone = await CreatePinnedAsync($"DishonoredGame.{className}", original);
        string interactable = (await _bridge.RunAsync("property.get", clone, "m_pInteractableTweaks")).RequireOk();
        if (interactable != "None")
        {
            (await _bridge.RunAsync("object.pin", interactable)).RequireOk();
            (await _bridge.RunAsync("property.set", interactable, "m_Name", name)).RequireOk();
        }
        // Not every class has every message field, so failures here are expected.
        await _bridge.RunBatchAsync(ExtraMessages.Select(field => new BridgeCommand("property.set", clone, field, "")).ToList());

        _clones[(original, name)] = clone;
        _cloneOrigins[clone] = original;
        return clone;
    }

    private async Task<string> CreatePinnedAsync(string classPath, string objectTemplate = "-")
    {
        string created = (await _bridge.RunAsync("object.construct", classPath, "-", "-", objectTemplate, "pin")).RequireOk();
        return created[(created.IndexOf(' ') + 1)..];
    }

    private sealed record DisplayKit(string Item, string Tweak, string GiveAction, string RemoveAction);
}
