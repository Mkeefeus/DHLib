namespace Dishonored.Modding;

/// <summary>Paths of some of the game's interface sound events, for popups.</summary>
/// <remarks>
/// Where an icon in <see cref="GameIcons"/> has a matching sound, both have the same name.
/// A sound has to be loaded to be used, and using one that is not loaded fails. <see cref="Sounds.LoadAsync(string)"/>
/// loads one that the level does not have. Where each one is comes from the game's packages. Only <see cref="Coin"/>,
/// <see cref="Rune"/> and <see cref="Book"/> have been heard in popups.
/// </remarks>
public static class GameSounds
{
    /// <summary>Picking up ammo. In the startup package.</summary>
    public const string Ammo = "Snd_UI_Ingame.Snd_UI_Ingame_Ammo_Pickup";

    /// <summary>Ammo already full. In the startup package.</summary>
    public const string MaxAmmo = "Snd_UI_Ingame.Snd_UI_Ingame_Max_Ammo";

    /// <summary>Health restored. In the startup package.</summary>
    public const string RegenLife = "Snd_UI_Ingame.Snd_UI_Ingame_Regen_Life";

    /// <summary>Mana restored. In the startup package.</summary>
    public const string RegenMana = "Snd_UI_Ingame.Snd_UI_Ingame_Regen_Mana";

    /// <summary>A notification window. In the game's script package, so expected to be loaded in every level.</summary>
    public const string Notification = "Snd_UI_Ingame.UI_H_windowNotification";

    /// <summary>A new objective. In the game's script package, so expected to be loaded in every level.</summary>
    public const string NewObjective = "Snd_UI_Ingame.UI_Objective_New_Task";

    /// <summary>An objective completed. In the game's script package, so expected to be loaded in every level.</summary>
    public const string ObjectiveSuccess = "Snd_UI_Ingame.UI_Objective_Task_Succes";

    /// <summary>Buying a power. In the game's script package, so expected to be loaded in every level.</summary>
    public const string BuyPower = "Snd_UI_Ingame.UI_J_BuyPower";

    /// <summary>A target rescued. In the game's script package, so expected to be loaded in every level.</summary>
    public const string TargetRescued = "Snd_UI_Ingame.UI_H_targetRescued";

    /// <summary>A menu confirmation. In the game's script package, so expected to be loaded in every level.</summary>
    public const string Confirmation = "Snd_UI_Ingame.UI_Confirmation";

    /// <summary>A menu failure. In the game's script package, so expected to be loaded in every level.</summary>
    public const string Failure = "Snd_UI_Ingame.UI_Failure";

    /// <summary>Picking up coins. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string Coin = "Snd_UI_Ingame.Snd_UI_Ingame_Gold_Pickup";

    /// <summary>Picking up a rune. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string Rune = "Snd_UI_Ingame.Snd_UI_Rune_Pickup";

    /// <summary>Picking up a bone charm. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string BoneCharm = "Snd_UI_Ingame.Snd_UI_Ingame_Charms_Pickup";

    /// <summary>Picking up an elixir. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string Elixir = "Snd_UI_Ingame.Snd_UI_Ingame_Elixir_Pickup";

    /// <summary>Picking up a key. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string Key = "Snd_UI_Ingame.Snd_UI_Ingame_Key_Pickup";

    /// <summary>Picking up a book. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string Book = "Snd_UI_Ingame.Snd_UI_Ingame_Book_Pickup";

    /// <summary>Picking up an item. Only in some levels. Load it with <see cref="Sounds.LoadAsync(string)"/> first.</summary>
    public const string Generic = "Snd_UI_Ingame.Snd_UI_Ingame_Generic_Pickup";

    private const string UiBank = "Snd_UI_Ingame.Bank_UI";
    private const string ObjectiveBank = "Snd_UI_Ingame.Bank_UI_Objective";
    private const string PickupBank = "Snd_UI_Ingame.Bank_UI_Ingame_Pickup";
    private const string RegenBank = "Snd_UI_Ingame.Bank_UI_Regen";

    // The bank that holds each sound's audio, from the events in the game's packages. A missing event cannot say.
    internal static readonly IReadOnlyDictionary<string, string> Banks = new Dictionary<string, string>
    {
        [Ammo] = PickupBank,
        [MaxAmmo] = PickupBank,
        [RegenLife] = RegenBank,
        [RegenMana] = RegenBank,
        [Notification] = UiBank,
        [NewObjective] = ObjectiveBank,
        [ObjectiveSuccess] = ObjectiveBank,
        [BuyPower] = UiBank,
        [TargetRescued] = UiBank,
        [Confirmation] = UiBank,
        [Failure] = UiBank,
        [Coin] = PickupBank,
        [Rune] = "Snd_UI_Ingame.Bank_UI_Ingame_Rune",
        [BoneCharm] = PickupBank,
        [Elixir] = PickupBank,
        [Key] = PickupBank,
        [Book] = "Snd_UI_Ingame.Bank_UI_Ingame_Pickup_Book",
        [Generic] = PickupBank,
    };
}
