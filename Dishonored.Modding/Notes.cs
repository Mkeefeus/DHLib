using System.Threading.Channels;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>The three kinds of note the game has.</summary>
public enum NoteKind
{
    /// <summary>A written note. The game takes it into the journal after it is read, so it leaves the world.</summary>
    Letter,

    /// <summary>A book, ledger, plaque or map. It stays in the world and can be read again.</summary>
    Book,

    /// <summary>An audiograph, played from a player in the world.</summary>
    Audiograph,
}

/// <summary>The player started reading or playing a note.</summary>
/// <param name="Kind">Which kind of note.</param>
/// <param name="Name">The note's name, such as <c>WhaleOilProcessing</c> or <c>AG_Pub04a_Pendleton</c>. For a few DLC notes, the tweak's name.</param>
/// <param name="Source">The actor that was read or played. A script-spawned one has a new name on every load.</param>
/// <param name="Tweak">The note's tweak path. Null for an audiograph.</param>
/// <param name="Position">Where the note was. Null for an audiograph.</param>
/// <param name="FirstRead">True if the note was not in the player's journal before this read, false if it was, and null if
/// that is not known (the watch has only just started, or the note has no journal item).</param>
public sealed record NoteRead(NoteKind Kind, string Name, PickupId Source, string? Tweak, WorldPosition? Position, bool? FirstRead = null);

/// <summary>
/// Reports notes being read: letters and books from the world, and audiographs. It reports every read, first or repeat,
/// and says which it is by checking the player's journal, which holds a note once it has been read. A read from the
/// journal is not reported.
/// </summary>
/// <remarks>
/// <para>
/// Letters and books come from the bridge's <c>PickupUsed</c> event. The game opens the reading screen from inside the
/// pickup's give function and returns "nothing given", so <see cref="GameEvents.Pickups"/> never sees a read. A letter is
/// taken into the journal after the screen closes. When that happens, this class also reports it in
/// <see cref="GameEvents.Pickups"/>, as if the player had picked it up.
/// </para>
/// <para>Audiographs have no script function to watch, so their players are polled and a start is a player's playing flag turning on.</para>
/// </remarks>
public sealed class Notes
{
    private const string NoteClass = "DisAbstractItemPickupNote";
    private const string AudioClass = "DisAudioLogPlayer";
    private const string LetterTweakPrefix = "Twk_Letter_";

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan FindInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TakeTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan TakeInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan JournalInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan JournalSettle = TimeSpan.FromMilliseconds(1500);

    private readonly BridgeClient _bridge;
    private readonly GameEvents _events;
    private readonly Inventory _inventory;
    private readonly Channel<NoteRead> _reads = Channel.CreateUnbounded<NoteRead>();
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private CancellationTokenSource? _stop;
    private Task? _audioLoop;

    // The journal as it was before the read being handled. A read adds its note, so it is only refreshed when none is in progress.
    private HashSet<string>? _journal;
    private int _handling;
    private DateTime _nextJournalRefresh = DateTime.MinValue;

    internal Notes(BridgeClient bridge, GameEvents events, Inventory inventory)
    {
        _bridge = bridge;
        _events = events;
        _inventory = inventory;
    }

    /// <summary>Notes read, in order.</summary>
    public ChannelReader<NoteRead> Reads => _reads.Reader;

    /// <summary>Starts watching, including the pickup events. Safe to call more than once.</summary>
    public async Task StartAsync()
    {
        await _startLock.WaitAsync();
        try
        {
            if (_audioLoop is not null) return;
            await _events.StartAsync();
            await RefreshJournalAsync();
            _events.ScriptEvent += OnScriptEvent;
            _stop = new CancellationTokenSource();
            _audioLoop = Task.Run(() => WatchAudiographsAsync(_stop.Token));
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>Stops watching.</summary>
    public async Task StopAsync()
    {
        if (_audioLoop is null || _stop is null) return;
        _events.ScriptEvent -= OnScriptEvent;
        await _stop.CancelAsync();
        await _audioLoop;
        _audioLoop = null;
        _stop.Dispose();
        _stop = null;
    }

    private void OnScriptEvent(GameEvent gameEvent)
    {
        if (gameEvent.FunctionName != "PickupUsed" || gameEvent.ClassName != NoteClass) return;
        if (GameEvents.Parse(gameEvent) is not { } pickup) return;
        bool given = gameEvent.Detail.EndsWith("given=1", StringComparison.Ordinal);
        CancellationToken stop = _stop?.Token ?? CancellationToken.None;
        Interlocked.Increment(ref _handling);  // before anything else, so the journal is not refreshed while this read adds its note
        _ = Task.Run(() => HandleNoteAsync(pickup, given, stop));  // handlers must be quick: the reads happen off this thread
    }

    private async Task RefreshJournalAsync()
    {
        if (Volatile.Read(ref _handling) > 0) return;
        _journal = await _inventory.ReadJournalItemPathsAsync();
        _nextJournalRefresh = DateTime.UtcNow + JournalInterval;
    }

    // A read adds its note to the journal, so look again a moment after it.
    private void RefreshJournalSoon() => _nextJournalRefresh = DateTime.UtcNow + JournalSettle;

    private async Task HandleNoteAsync(PickupCollected pickup, bool given, CancellationToken stop)
    {
        try
        {
            string path = pickup.Pickup.ObjectPath;
            string tweakName = pickup.Tweak is { } tweak ? tweak[(tweak.LastIndexOf('.') + 1)..] : "";
            NoteKind kind = tweakName.StartsWith(LetterTweakPrefix, StringComparison.Ordinal) ? NoteKind.Letter : NoteKind.Book;
            string? itemPath = await ReadPathAsync(path, "m_pAbstractItem");
            string name = itemPath is null ? tweakName : itemPath[(itemPath.LastIndexOf('.') + 1)..];
            bool? first = itemPath is null || _journal is null ? null : !_journal.Contains(itemPath);
            _reads.Writer.TryWrite(new NoteRead(kind, name, pickup.Pickup, pickup.Tweak, pickup.Position, first));

            // When the game gave it, the bridge has already reported the pickup. Otherwise a letter is taken after the screen closes.
            if (kind == NoteKind.Letter && !given && await WaitUntilRemovedAsync(path, stop)) _events.ReportCollected(pickup);
        }
        catch (Exception failure) when (failure is BridgeException or OperationCanceledException)
        {
            // The game is loading or the watch was stopped. Nothing more to report for this read.
        }
        finally
        {
            Interlocked.Decrement(ref _handling);
            RefreshJournalSoon();
        }
    }

    private async Task<bool> WaitUntilRemovedAsync(string path, CancellationToken stop)
    {
        DateTime deadline = DateTime.UtcNow + TakeTimeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TakeInterval, stop);
            var deleted = await _bridge.RunAsync("property.get", path, "bDeleteMe");
            if (!deleted.IsOk || deleted.Output == "True") return true;  // gone, or its level was unloaded: a missing actor reads as an error
        }
        return false;
    }

    // The full path of the object a property points to, or null if it points to nothing.
    private async Task<string?> ReadPathAsync(string path, string property)
    {
        var result = await _bridge.RunAsync("property.get", path, property);
        if (!result.IsOk || result.Output is "None" or "") return null;
        return result.Output.Trim('"');
    }

    private async Task WatchAudiographsAsync(CancellationToken stop)
    {
        var players = new List<string>();
        var wasPlaying = new Dictionary<string, bool>();
        DateTime nextFind = DateTime.MinValue;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (DateTime.UtcNow >= nextFind || players.Count == 0)
                    {
                        nextFind = DateTime.UtcNow + FindInterval;
                        players = await FindPlayersAsync();
                        foreach (string gone in wasPlaying.Keys.Where(path => !players.Contains(path)).ToList()) wasPlaying.Remove(gone);
                    }
                    if (players.Count > 0) await CheckPlayersAsync(players, wasPlaying);
                    if (DateTime.UtcNow >= _nextJournalRefresh) await RefreshJournalAsync();
                }
                catch (BridgeException)
                {
                    nextFind = DateTime.MinValue;  // a load: look for the players again
                }
                await Task.Delay(PollInterval, stop);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal way to stop.
        }
    }

    private async Task<List<string>> FindPlayersAsync()
    {
        string found = (await _bridge.RunAsync("object.find", "*", AudioClass, "100")).RequireOk();
        return found.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(AudioClass + " ", StringComparison.Ordinal) && !line.Contains("Default__", StringComparison.Ordinal))
            .Select(line => line[(AudioClass.Length + 1)..].Trim())
            .ToList();
    }

    private async Task CheckPlayersAsync(List<string> players, Dictionary<string, bool> wasPlaying)
    {
        var results = await _bridge.RunBatchAsync(players.Select(path => new BridgeCommand("property.get", path, "m_bIsPlaying")).ToList());
        for (int i = 0; i < players.Count; i++)
        {
            if (!results[i].IsOk)
            {
                wasPlaying.Remove(players[i]);  // its level is gone
                continue;
            }
            bool playing = results[i].Output == "True";
            // The first look only sets the baseline, so one that is already playing when the watch starts is not a new read.
            if (playing && wasPlaying.TryGetValue(players[i], out bool before) && !before) await ReportAudiographAsync(players[i]);
            wasPlaying[players[i]] = playing;
        }
    }

    private async Task ReportAudiographAsync(string path)
    {
        const string Marker = ".TheWorld:PersistentLevel.";
        int split = path.IndexOf(Marker, StringComparison.Ordinal);
        if (split < 0) return;
        var source = new PickupId(path[..split], path[(split + Marker.Length)..]);
        string? itemPath = await ReadPathAsync(path, "m_pAudioLog");
        string name = itemPath is null ? source.Name : itemPath[(itemPath.LastIndexOf('.') + 1)..];
        bool? first = itemPath is null || _journal is null ? null : !_journal.Contains(itemPath);
        _reads.Writer.TryWrite(new NoteRead(NoteKind.Audiograph, name, source, null, null, first));
        RefreshJournalSoon();
    }
}
