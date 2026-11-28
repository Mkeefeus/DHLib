using System.Globalization;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>The player's chaos at one moment.</summary>
/// <param name="Score">The game's running score. It only rises over a playthrough.</param>
/// <param name="Level">The level from 0 to 10 that the score falls in.</param>
public sealed record ChaosStatus(float Score, int Level);

/// <summary>Reads the player's chaos and applies the game's chaos rules.</summary>
public sealed class Chaos
{
    // From Twk_Pawn_Corvo.m_DarknessLevels: the score at which each level starts.
    private static readonly int[] LevelStarts = [0, 12, 48, 72, 96, 114, 138, 162, 168, 200, 390];

    // The level at which each mission's end screen shows High, for Missions 0 to 8.
    private static readonly int[] EndScreenThresholds = [1, 2, 3, 4, 5, 6, 7, 8, 8];

    private readonly BridgeClient _bridge;
    private string? _manager;

    internal Chaos(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Reads the current chaos score and level.</summary>
    public async Task<ChaosStatus> ReadAsync()
    {
        float value = await ReadScoreAsync();
        return new ChaosStatus(value, LevelFor(value));
    }

    private async Task<float> ReadScoreAsync()
    {
        if (_manager is not null)
        {
            var cached = await _bridge.RunAsync("property.get", _manager, "m_DarknessScore");
            if (cached.IsOk) return float.Parse(cached.Output, CultureInfo.InvariantCulture);
        }

        // Finding the manager scans every object, so its path is kept until it stops working.
        string found = (await _bridge.RunAsync("object.find", "*", "DisDarknessManager", "8")).RequireOk();
        string line = found.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .FirstOrDefault(entry => !entry.Contains("Default__", StringComparison.Ordinal))
                      ?? throw new BridgeException("the chaos manager was not found");
        _manager = line[(line.IndexOf(' ') + 1)..];
        string score = (await _bridge.RunAsync("property.get", _manager, "m_DarknessScore")).RequireOk();
        return float.Parse(score, CultureInfo.InvariantCulture);
    }

    /// <summary>The chaos level for a score.</summary>
    /// <param name="score">The chaos score.</param>
    public static int LevelFor(float score)
    {
        int level = 0;
        for (int i = 1; i < LevelStarts.Length && score >= LevelStarts[i]; i++) level = i;
        return level;
    }

    /// <summary>True if a mission's end screen would show High chaos at this level.</summary>
    /// <param name="missionNumber">The mission, from 0 (Prison) to 8 (Kingsparrow).</param>
    /// <param name="level">The chaos level.</param>
    public static bool IsHighOnEndScreen(int missionNumber, int level)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(missionNumber);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(missionNumber, EndScreenThresholds.Length);
        return level >= EndScreenThresholds[missionNumber];
    }
}
