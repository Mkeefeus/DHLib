namespace Dishonored.Modding;

/// <summary>Names of the game's item icons, for popups.</summary>
/// <remarks>
/// Most of these are the small item icons in the game's startup package, which are always loaded. Of those, only
/// <see cref="Coin"/>, <see cref="Rune"/> and <see cref="Book"/> have been tried in the game. The power icons come from
/// the power menu, and popups load them when needed. All ten have been tried in the game. To add icons of your own, use
/// <see cref="Icons.AddAsync"/>.
/// </remarks>
public static class GameIcons
{
    /// <summary>Coins.</summary>
    public const string Coin = "Money";

    /// <summary>A rune.</summary>
    public const string Rune = "Rune";

    /// <summary>A bone charm.</summary>
    public const string BoneCharm = "BoneCharms";

    /// <summary>A level II bone charm.</summary>
    public const string BoneCharmLevel2 = "CharmLevel2";

    /// <summary>Sokolov's Health Elixir.</summary>
    public const string HealthElixir = "HealthElixir";

    /// <summary>Piero's Spiritual Remedy.</summary>
    public const string ManaElixir = "ManaElixir";

    /// <summary>King Street Brandy.</summary>
    public const string KingStreetBrandy = "KingStreetBrandy";

    /// <summary>A white drink.</summary>
    public const string WhiteDrink = "White_Drink";

    /// <summary>Rat viscera.</summary>
    public const string RatViscera = "RatViscera";

    /// <summary>Poison.</summary>
    public const string Poison = "Poison";

    /// <summary>Pistol bullets.</summary>
    public const string Bullets = "RegularBullets";

    /// <summary>Explosive bullets.</summary>
    public const string ExplosiveBullets = "ExplosiveBullets";

    /// <summary>Crossbow bolts.</summary>
    public const string Bolts = "CrossbowRegularBolt";

    /// <summary>Sleep darts.</summary>
    public const string SleepDarts = "CrossbowSleepDart";

    /// <summary>Incendiary bolts.</summary>
    public const string IncendiaryBolts = "CrossbowFlareBolt";

    /// <summary>An explosive charge.</summary>
    public const string ExplosiveCharge = "ExplosiveCharge";

    /// <summary>Corvo's sword.</summary>
    public const string Sword = "CorvoSword";

    /// <summary>The crossbow.</summary>
    public const string Crossbow = "Crossbow";

    /// <summary>The pistol.</summary>
    public const string Pistol = "Gun";

    /// <summary>The elite guard's pistol.</summary>
    public const string EliteGun = "EliteGun";

    /// <summary>Grenades.</summary>
    public const string Grenade = "CorvoGrenade";

    /// <summary>Sticky grenades.</summary>
    public const string StickyGrenade = "CorvoStickyGrenade";

    /// <summary>Spring razors.</summary>
    public const string SpringRazor = "SpringRazor";

    /// <summary>Corvo's mask.</summary>
    public const string Mask = "CorvoMask";

    /// <summary>The Heart.</summary>
    public const string Heart = "CorvoHeart";

    /// <summary>The rewire tool.</summary>
    public const string RewireTool = "RewireTool";

    /// <summary>A city watch sword.</summary>
    public const string CitySword = "City_Sword";

    /// <summary>An assassin's sword.</summary>
    public const string AssassinsSword = "Assassins_Sword";

    /// <summary>An overseer's sabre.</summary>
    public const string OverseerSabre = "Overseer_sabre";

    /// <summary>A thug's sword.</summary>
    public const string ThugSword = "ThugSword";

    /// <summary>A blueprint.</summary>
    public const string Blueprint = "BluePrint";

    /// <summary>A key.</summary>
    public const string Key = "Key";

    /// <summary>A book.</summary>
    public const string Book = "ReadableNote_Book";

    /// <summary>A note.</summary>
    public const string Note = "ReadableNote_Sheet";

    /// <summary>An audiograph.</summary>
    public const string Audiograph = "Audiograph";

    /// <summary>A black journal.</summary>
    public const string BlackJournal = "BlackJournal";

    /// <summary>The invitation to the Boyle party.</summary>
    public const string BoyleInvitation = "BoyleInvitation";

    /// <summary>Granny Rags's cameo.</summary>
    public const string GrannyCameo = "GrannyCameo";

    /// <summary>The heretic's brand.</summary>
    public const string HereticBrand = "HereticBrand";

    /// <summary>Armor upgrade.</summary>
    public const string UpgradeArmor = "Upg_Armor";

    /// <summary>Bolt capacity upgrade 1.</summary>
    public const string UpgradeBoltCapacity1 = "Upg_BoltCapacity1";

    /// <summary>Bolt capacity upgrade 2.</summary>
    public const string UpgradeBoltCapacity2 = "Upg_BoltCapacity2";

    /// <summary>Bullet capacity upgrade 1.</summary>
    public const string UpgradeBulletCapacity1 = "Upg_BulletCapacity1";

    /// <summary>Bullet capacity upgrade 2.</summary>
    public const string UpgradeBulletCapacity2 = "Upg_BulletCapacity2";

    /// <summary>Bone charm capacity upgrade 1.</summary>
    public const string UpgradeBoneCharmCapacity1 = "Upg_BoneCharms_Capacity1";

    /// <summary>Bone charm capacity upgrade 2.</summary>
    public const string UpgradeBoneCharmCapacity2 = "Upg_BoneCharms_Capacity2";

    /// <summary>Boot stealth upgrade 1.</summary>
    public const string UpgradeBootStealth1 = "Upg_BootStealth1";

    /// <summary>Boot stealth upgrade 2.</summary>
    public const string UpgradeBootStealth2 = "Upg_BootStealth2";

    /// <summary>Crossbow accuracy upgrade.</summary>
    public const string UpgradeCrossbowAccuracy = "Upg_CROSSBOW_Accuracy";

    /// <summary>Crossbow reload upgrade.</summary>
    public const string UpgradeCrossbowReload = "Upg_CROSSBOW_FastReload";

    /// <summary>Crossbow range upgrade.</summary>
    public const string UpgradeCrossbowRange = "Upg_CROSSBOW_Range";

    /// <summary>The pistol, as an upgrade.</summary>
    public const string UpgradePistol = "Upg_GUN";

    /// <summary>Pistol accuracy upgrade 1.</summary>
    public const string UpgradePistolAccuracy1 = "Upg_GUN_Accuracy1";

    /// <summary>Pistol accuracy upgrade 2.</summary>
    public const string UpgradePistolAccuracy2 = "Upg_GUN_Accuracy2";

    /// <summary>Explosive bullets upgrade.</summary>
    public const string UpgradePistolExplosiveBullets = "Upg_GUN_ExplosiveBullets";

    /// <summary>Pistol reload upgrade 1.</summary>
    public const string UpgradePistolReload1 = "Upg_GUN_FastReload1";

    /// <summary>Pistol reload upgrade 2.</summary>
    public const string UpgradePistolReload2 = "Upg_GUN_FastReload2";

    /// <summary>Pistol magazine upgrade 1.</summary>
    public const string UpgradePistolMagazine1 = "Upg_GUN_Magazine1";

    /// <summary>Pistol magazine upgrade 2.</summary>
    public const string UpgradePistolMagazine2 = "Upg_GUN_Magazine2";

    /// <summary>Pistol magazine upgrade 3.</summary>
    public const string UpgradePistolMagazine3 = "Upg_GUN_Magazine3";

    /// <summary>Grenade capacity upgrade.</summary>
    public const string UpgradeGrenadeCapacity = "Upg_GrenadeCapacity";

    /// <summary>Instant sleep dart upgrade.</summary>
    public const string UpgradeInstantSleepDart = "Upg_InstantSleepDart";

    /// <summary>Mask optics upgrade 1.</summary>
    public const string UpgradeOptics1 = "Upg_MASK_Optics1";

    /// <summary>Mask optics upgrade 2.</summary>
    public const string UpgradeOptics2 = "Upg_MASK_Optics2";

    /// <summary>Spring razor capacity upgrade.</summary>
    public const string UpgradeSpringRazorQuantity = "Upg_SpringrazorQuantity";

    /// <summary>Spring razor radius upgrade.</summary>
    public const string UpgradeSpringRazorRadius = "Upg_SpringrazorRadius";

    /// <summary>Sticky grenades upgrade.</summary>
    public const string UpgradeStickyGrenades = "Upg_StickyGrenades";

    /// <summary>Sword upgrade.</summary>
    public const string UpgradeSwordCrossing = "Upg_SwordCrossing";

    /// <summary>The Blink power.</summary>
    public const string Blink = "Power_Blink";

    /// <summary>The Dark Vision power.</summary>
    public const string DarkVision = "Power_DarkVision";

    /// <summary>The Bend Time power.</summary>
    public const string BendTime = "Power_BendTime";

    /// <summary>The Possession power.</summary>
    public const string Possession = "Power_Possession";

    /// <summary>The Devouring Swarm power.</summary>
    public const string DevouringSwarm = "Power_DevouringSwarm";

    /// <summary>The Windblast power.</summary>
    public const string Windblast = "Power_Windblast";

    /// <summary>The Vitality power.</summary>
    public const string Vitality = "Power_Vitality";

    /// <summary>The Blood Thirsty power.</summary>
    public const string BloodThirsty = "Power_BloodThirsty";

    /// <summary>The Shadow Kill power.</summary>
    public const string ShadowKill = "Power_ShadowKill";

    /// <summary>The Agility power.</summary>
    public const string Agility = "Power_Agility";

    // The textures in UI_Powers_Large.upk. The icon names are the library's own.
    internal static readonly IReadOnlyDictionary<string, string> PowerTextures = new Dictionary<string, string>
    {
        [Blink] = "BlinkBig",
        [DarkVision] = "DarkVisionBig",
        [BendTime] = "BendTimeBig",
        [Possession] = "PossessionBig",
        [DevouringSwarm] = "RatSwarmBig",
        [Windblast] = "WindblastBig",
        [Vitality] = "VitalityBig",
        [BloodThirsty] = "BloodThirstyBig",
        [ShadowKill] = "ShadowKillBig",
        [Agility] = "AgilityBig",
    };

    /// <summary>The icon of a power.</summary>
    /// <param name="power">The power.</param>
    /// <exception cref="ArgumentOutOfRangeException">There is no such power.</exception>
    public static string ForPower(Power power) => power switch
    {
        Power.Blink => Blink,
        Power.DarkVision => DarkVision,
        Power.BendTime => BendTime,
        Power.Possession => Possession,
        Power.DevouringSwarm => DevouringSwarm,
        Power.Windblast => Windblast,
        Power.Vitality => Vitality,
        Power.BloodThirsty => BloodThirsty,
        Power.ShadowKill => ShadowKill,
        Power.Agility => Agility,
        _ => throw new ArgumentOutOfRangeException(nameof(power), power, null),
    };
}
