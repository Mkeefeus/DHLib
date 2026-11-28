namespace Dishonored.Modding;

/// <summary>Paths of objects that exist for the whole game session, for use with the raw bridge.</summary>
public static class GamePaths
{
    /// <summary>The persistent level that holds the player, the game info and the main Kismet sequence.</summary>
    public const string PersistentLevel = "DishonoredGameFull_P.TheWorld:PersistentLevel";

    /// <summary>The world info. <c>CommittedPersistentLevelName</c> is the current map and <c>TimeSeconds</c> the game time.</summary>
    public const string WorldInfo = PersistentLevel + ".WorldInfo_0";

    /// <summary>The player pawn.</summary>
    public const string PlayerPawn = PersistentLevel + ".DishonoredPlayerPawn";

    /// <summary>The player controller. The game re-creates it on every load.</summary>
    public const string PlayerController = PersistentLevel + ".DishonoredPlayerController";

    /// <summary>The main Kismet sequence, which holds the travel chains between missions and hubs.</summary>
    public const string MainSequence = PersistentLevel + ".Main_Sequence";

    /// <summary>The persistent level inside a streamed level package.</summary>
    /// <param name="package">The package, such as <c>L_Pub_Day_Script</c>.</param>
    public static string LevelOf(string package) => $"{package}.TheWorld:PersistentLevel";

    /// <summary>The main Kismet sequence of a streamed level package.</summary>
    /// <param name="package">The package, such as <c>L_Pub_FromBoyle_Script</c>.</param>
    public static string SequenceOf(string package) => $"{LevelOf(package)}.Main_Sequence";
}
