using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>A visit to the Hound Pits pub, the hub between missions.</summary>
/// <param name="Number">The visit, 1 to 7. Visit 7 is Mission 7 itself.</param>
/// <param name="After">The mission that leads into this visit: <see cref="Mission.Prison"/> for visit 1, up to
/// <see cref="Mission.FloodedDistrict"/> for visit 7.</param>
/// <param name="IsSleepPart">True if the player is in the part of the visit after the bedroom scene. Only some visits have one.</param>
/// <param name="MainLevel">The hub map, such as <c>L_Pub_Day_P</c>.</param>
/// <param name="ScriptLevel">The visit's script level the player is in, such as <c>L_Pub_FromPrison_Script_Sleep</c>.</param>
public sealed record HubVisit(int Number, Mission After, bool IsSleepPart, string MainLevel, string ScriptLevel);

/// <summary>Reads which hub visit the player is in.</summary>
public sealed class Hub
{
    private const string VisitFlagSet = "SF_BearPits_Conspiracy";

    // Each visit's script level. The part after the bedroom scene, where there is one, adds "_Sleep".
    private static readonly string[] VisitScripts =
    [
        "L_Pub_FromPrison_Script", "L_Pub_FromOvrsr_Script", "L_Pub_FromBrothel_Script", "L_Pub_FromBridge_Script",
        "L_Pub_FromBoyle_Script", "L_Pub_FromTwrReturn_Script", "L_Pub_FromFlooded_Script",
    ];

    private readonly StoryFlags _storyFlags;
    private readonly Player _player;

    internal Hub(StoryFlags storyFlags, Player player)
    {
        _storyFlags = storyFlags;
        _player = player;
    }

    /// <summary>
    /// The hub maps. <c>L_Pub_Assault_P</c> is the hub during Mission 7, full of enemies; the others are the friendly visits.
    /// </summary>
    public static IReadOnlySet<string> Maps { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "L_Pub_Day_P", "L_Pub_Dusk_P", "L_Pub_Morning_P", "L_Pub_Night_P", "L_Pub_Assault_P" };

    /// <summary>
    /// Reads the hub visit the player is in, from the visit's story flags, the map and the loaded script level. Read it
    /// before starting a mission from the hub, because the start changes the flags it reads.
    /// </summary>
    /// <returns>The visit, or null if the player is not in a hub map or no visit's script level is loaded.</returns>
    /// <exception cref="BridgeException">The game did not answer, for example during a load.</exception>
    public async Task<HubVisit?> ReadVisitAsync()
    {
        string map = await _player.CurrentMapAsync();
        if (!Maps.Contains(map)) return null;

        for (int visit = 1; visit <= VisitScripts.Length; visit++)
        {
            foreach (bool sleepPart in new[] { false, true })
            {
                // Only some visits have a "_Sleep" flag, so a missing one is not an error.
                bool? on;
                try
                {
                    on = await _storyFlags.GetAsync(VisitFlagSet, $"IsVisit{visit:D2}{(sleepPart ? "_Sleep" : "")}");
                }
                catch (StoryFlagNotFoundException)
                {
                    continue;
                }
                if (on != true) continue;

                // The flag says which part; the loaded script level is the reliable answer when they disagree.
                string script = VisitScripts[visit - 1];
                string[] candidates = sleepPart ? [script + "_Sleep", script] : [script, script + "_Sleep"];
                foreach (string candidate in candidates)
                {
                    if (await _player.IsLevelLoadedAsync(candidate))
                        return new HubVisit(visit, (Mission)(visit - 1), candidate.EndsWith("_Sleep", StringComparison.Ordinal), map, candidate);
                }
                return null;
            }
        }
        return null;
    }
}
