using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>One mission's statistics, as the end screen counts them.</summary>
/// <param name="HostileKills">Hostile kills.</param>
/// <param name="CivilianKills">Civilian kills.</param>
/// <param name="Alarms">Alarms triggered.</param>
/// <param name="BodiesFound">Bodies discovered.</param>
/// <param name="NpcsAlerted">NPCs that noticed the player.</param>
public sealed record MissionStats(int HostileKills, int CivilianKills, int Alarms, int BodiesFound, int NpcsAlerted);

/// <summary>A mission reached its end screen.</summary>
/// <param name="MissionNumber">The mission, from 0 (Prison) to 8 (Kingsparrow).</param>
/// <param name="Stats">The last statistics read before the end screen cleared them.</param>
/// <param name="EmilyRescued">For Mission 8, true if Emily survived. Null for every other mission.</param>
public sealed record MissionCompleted(int MissionNumber, MissionStats Stats, bool? EmilyRescued);

/// <summary>A story flag turned on during play.</summary>
/// <param name="FlagSet">The flag set.</param>
/// <param name="Flag">The flag.</param>
public sealed record StoryFlagRaised(string FlagSet, string Flag);

/// <summary>One look at the game, handed to <see cref="MissionMonitor.Ticked"/>.</summary>
/// <param name="Previous">The story flags at the last look, or null at the first. Keys are (flag set, flag).</param>
/// <param name="Current">The story flags now.</param>
/// <param name="Loaded">True if a save was loaded since the last look, so the two can differ without anything happening in play.</param>
/// <param name="Map">The map the game is in.</param>
/// <param name="EndScreenOpen">True while a mission's end screen is open (not when opened from the menu).</param>
/// <param name="Completed">The mission whose end screen opened since the last look, or null. Also queued on <see cref="MissionMonitor.Completions"/>.</param>
public sealed record MonitorTick(
    IReadOnlyDictionary<(string FlagSet, string Flag), bool>? Previous,
    IReadOnlyDictionary<(string FlagSet, string Flag), bool> Current,
    bool Loaded,
    string Map,
    bool EndScreenOpen,
    MissionCompleted? Completed);

/// <summary>
/// Watches the game for mission completions and story flags turning on. A save load is detected and is never reported as
/// a change, even though it can turn flags on.
/// </summary>
/// <remarks>
/// A flag can turn on again on a replay, and one that a replay does not reset never rises again, so the caller must keep
/// its own record of what it has already handled.
/// </remarks>
public sealed partial class MissionMonitor
{
    private const string MissionStatsScreen = GamePaths.PersistentLevel + ".DishonoredGameInfo.pGlobalUIManager.pMissionStats";
    private const string WorldInfo = GamePaths.WorldInfo;

    // ePlayerStat values.
    private const int StatAlarms = 3, StatBodies = 4, StatAlerted = 10, StatHostileKills = 28, StatCivilianKills = 30;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private const double LoadJumpSeconds = 3;  // game time moving this much more than real time means a save was loaded

    private static readonly Dictionary<string, int> ScreenMissions = new(StringComparer.Ordinal)
    {
        // From each mission's Twk_MissionStats tweak (m_BackgroundImagePath).
        ["Prison"] = 0,
        ["Overseer"] = 1,
        ["Brothel"] = 2,
        ["Bridge"] = 3,
        ["Boyle"] = 4,
        ["TowerRet"] = 5,
        ["Flooded"] = 6,
        ["Hub"] = 7,
        ["LightH"] = 8,
    };


    private readonly BridgeClient _bridge;
    private readonly StoryFlags _storyFlags;
    private readonly Channel<MissionCompleted> _completions = Channel.CreateUnbounded<MissionCompleted>();
    private readonly Channel<StoryFlagRaised> _flags = Channel.CreateUnbounded<StoryFlagRaised>();
    private CancellationTokenSource? _stop;

    private Task? _loop;

    private Dictionary<(string, string), bool>? _lastFlags;
    private MissionStats? _lastStats;
    private double? _lastGameTime;
    private DateTime _lastGameTimeAt;
    private bool _screenWasOpen;
    private MissionCompleted? _completedNotTicked;  // kept until a tick has carried it, so a failed look cannot lose it

    internal MissionMonitor(BridgeClient bridge, StoryFlags storyFlags)
    {
        _bridge = bridge;
        _storyFlags = storyFlags;
    }

    /// <summary>Missions that have reached their end screen.</summary>
    public ChannelReader<MissionCompleted> Completions => _completions.Reader;

    /// <summary>Story flags that turned on during play.</summary>
    public ChannelReader<StoryFlagRaised> FlagsRaised => _flags.Reader;

    /// <summary>
    /// Raised after every look at the game (about twice a second), with the story flags, the map, the end screen and any
    /// completion. Handlers run in order, one at a time, and a slow one delays the next look. An exception that is not a
    /// <see cref="BridgeException"/> stops the monitor.
    /// </summary>
    public event Func<MonitorTick, Task>? Ticked;

    /// <summary>Starts watching. Safe to call more than once.</summary>
    public void Start()
    {
        if (_loop is not null) return;
        _stop = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Stops watching.</summary>
    public async Task StopAsync()
    {
        if (_loop is null || _stop is null) return;
        await _stop.CancelAsync();
        await _loop;
        _loop = null;
        _stop.Dispose();
        _stop = null;
    }

    private async Task RunAsync(CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    await TickAsync();
                }
                catch (Exception exception) when (exception is BridgeException or FormatException)
                {
                    // Expected during loads, when the game thread does not answer. The next tick tries again.
                }
                await Task.Delay(PollInterval, cancellation);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal way to stop.
        }
    }

    private async Task TickAsync()
    {
        var state = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("property.get", WorldInfo, "TimeSeconds"),
            new BridgeCommand("property.get", MissionStatsScreen, "bMovieIsOpen"),
            new BridgeCommand("property.get", MissionStatsScreen, "m_bOpenedFromMenu"),
            new BridgeCommand("property.get", MissionStatsScreen, "m_BackgroundPackageName"),
            new BridgeCommand("property.get", GamePaths.PlayerPawn, "m_MissionStatValues"),
            new BridgeCommand("property.get", WorldInfo, "CommittedPersistentLevelName"),
        ], stopOnError: true);
        foreach (var result in state) result.RequireOk();

        bool loaded = DetectLoad(double.Parse(state[0].Output, CultureInfo.InvariantCulture));
        bool screenOpen = state[1].Output == "True" && state[2].Output == "False";
        string map = state[5].Output;

        if (!screenOpen && ParseStats(state[4].Output) is { } stats) _lastStats = stats;

        if (screenOpen && !_screenWasOpen && await ReportCompletionAsync(state[3].Output.Trim('"')) is { } done) _completedNotTicked = done;
        _screenWasOpen = screenOpen;

        await CheckFlagsAsync(loaded, map, screenOpen);
    }

    // A load puts game time back to the value in the save, so it jumps relative to real time.
    private bool DetectLoad(double gameTime)
    {
        DateTime now = DateTime.UtcNow;
        bool loaded = false;
        if (_lastGameTime is { } last)
        {
            double elapsed = (now - _lastGameTimeAt).TotalSeconds;
            loaded = gameTime < last - 0.01 || gameTime - last > elapsed + LoadJumpSeconds;
        }
        _lastGameTime = gameTime;
        _lastGameTimeAt = now;
        return loaded;
    }

    private async Task<MissionCompleted?> ReportCompletionAsync(string background)
    {
        string name = background.Replace("UI_MissionStatsBg_", "", StringComparison.Ordinal);
        if (!ScreenMissions.TryGetValue(name, out int mission) || _lastStats is null) return null;

        // The flag is off by default and only turns on if Emily dies.
        bool? emilyRescued = mission == 8 ? await _storyFlags.GetAsync("SF_Lighthouse", "isEmilyDead") != true : null;

        var done = new MissionCompleted(mission, _lastStats, emilyRescued);
        _completions.Writer.TryWrite(done);
        return done;
    }

    private async Task CheckFlagsAsync(bool loaded, string map, bool screenOpen)
    {
        var entries = await _storyFlags.ReadAllAsync();

        // A load can land between the two reads, so game time is checked again before anything is reported. If the game
        // stopped answering, a load is likely starting: report nothing as raised.
        var after = await _bridge.RunAsync("property.get", WorldInfo, "TimeSeconds");
        loaded |= !after.IsOk || DetectLoad(double.Parse(after.Output, CultureInfo.InvariantCulture));

        var current = new Dictionary<(string, string), bool>();
        foreach (var entry in entries.Where(entry => entry.Flag is not null)) current[(entry.FlagSet, entry.Flag!)] = entry.Value;

        if (_lastFlags is not null && !loaded)
        {
            foreach (var (key, value) in current)
            {
                if (!value || _lastFlags.GetValueOrDefault(key)) continue;
                _flags.Writer.TryWrite(new StoryFlagRaised(key.Item1, key.Item2));
            }
        }
        var previous = _lastFlags;
        _lastFlags = current;
        var completed = _completedNotTicked;
        _completedNotTicked = null;
        if (Ticked is { } handlers)
        {
            var tick = new MonitorTick(previous, current, loaded, map, screenOpen, completed);
            foreach (Func<MonitorTick, Task> handler in handlers.GetInvocationList()) await handler(tick);
        }
    }

    private static MissionStats? ParseStats(string text)
    {
        var values = new Dictionary<int, int>();
        foreach (Match match in StatPattern().Matches(text))
            values[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] =
                (int)float.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (values.Count == 0) return null;
        return new MissionStats(values.GetValueOrDefault(StatHostileKills), values.GetValueOrDefault(StatCivilianKills),
            values.GetValueOrDefault(StatAlarms), values.GetValueOrDefault(StatBodies), values.GetValueOrDefault(StatAlerted));
    }

    [GeneratedRegex(@"m_Stat=(\d+),m_fValue=(-?[\d.e+]+)")]
    private static partial Regex StatPattern();
}
