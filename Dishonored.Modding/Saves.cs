using System.Globalization;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Saves and loads numbered save slots, as the game's own save menu does. For the files themselves, see <see cref="SaveFiles"/>.</summary>
public sealed class Saves
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(100);

    private readonly BridgeClient _bridge;
    private readonly Player _player;
    private readonly Func<CancellationToken, Task<bool>> _isDrawingFrames;

    internal Saves(BridgeClient bridge, Player player, Func<CancellationToken, Task<bool>> isDrawingFrames)
    {
        _bridge = bridge;
        _player = player;
        _isDrawingFrames = isDrawingFrames;
    }

    /// <summary>
    /// Saves the game to a slot and waits for the file to be written, so nothing can change the world before the save is taken.
    /// The game keeps slot 16 and up as <c>Dishonored0.sav</c> and so on.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="wait">How long to wait for the file. Defaults to 4 seconds.</param>
    /// <returns>The file written, or null if the save folder is unknown or no file changed in time.</returns>
    public async Task<string?> SaveAsync(int slot, TimeSpan? wait = null)
    {
        string? folder = SaveFiles.FindDirectory();
        // The game's slot numbers do not map to file names in a way worth relying on (slot 99 did not give the file the
        // formula predicted), so find the file by what changed in the folder.
        var before = folder is null ? [] : FileTimes(folder);
        (await _bridge.RunAsync("console.run", $"dis_save {slot}")).RequireOk();
        if (folder is null) return null;

        DateTime deadline = DateTime.UtcNow + (wait ?? DefaultWait);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(CheckInterval);
            string? written = FileTimes(folder)
                .Where(file => !before.TryGetValue(file.Key, out DateTime was) || file.Value != was)
                .Select(file => file.Key)
                .FirstOrDefault();
            if (written is not null) return written;
        }
        return null;
    }

    /// <summary>
    /// Asks the game to load a slot. Returns at once: the load follows over the next seconds and blocks the game thread.
    /// A load asked for while the game is already changing maps is ignored, so check that it happened.
    /// </summary>
    /// <param name="slot">The slot.</param>
    public async Task LoadAsync(int slot) => (await _bridge.RunAsync("console.run", $"dis_load {slot}")).RequireOk();

    /// <summary>
    /// Saves to a slot, trying again while the game refuses. The game refuses a save during its own autosave and in some
    /// scenes where the player already has control (Mission 1's boat ride, for most of a minute), and a refused save writes
    /// no file.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="timeout">How long to keep trying. Defaults to 3 minutes.</param>
    /// <param name="stillWanted">
    /// Asked before every try. False gives up, for example because the player has loaded another save in the meantime and
    /// this save would capture the wrong game. Null keeps trying until the timeout.
    /// </param>
    /// <param name="cancellation">Stops trying.</param>
    /// <returns>The file written, or null if no save was made.</returns>
    public async Task<string?> SaveWhenAllowedAsync(int slot, TimeSpan? timeout = null, Func<Task<bool>>? stillWanted = null,
        CancellationToken cancellation = default)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? DefaultSaveRetryTime);
        while (DateTime.UtcNow < deadline)
        {
            if (stillWanted is not null && !await stillWanted()) return null;
            if (!await IsPlayableAsync(cancellation))
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellation);  // loading or "Press any key"
                continue;
            }
            if (await SaveAsync(slot) is { } file) return file;
            await Task.Delay(SaveRetryInterval, cancellation);
        }
        return null;
    }

    /// <summary>
    /// Loads a slot and waits until the loaded game is ready. If no load starts, the load is asked for again: the game
    /// ignores a load asked for while it is already changing maps or has just closed the end screen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A load counts as done when the map differs from the map before, when game time jumps (a load puts game time back to the
    /// value in the save), or when <see cref="LoadWaitOptions.HasLoaded"/> says so. Game time alone can miss a load into the same
    /// map at almost the same game time, so pass <see cref="LoadWaitOptions.HasLoaded"/> when there is a better sign, such as a
    /// save marker that differs between the two games.
    /// </para>
    /// <para>
    /// The load is asked for again only while the game has kept drawing frames and nothing shows a load, so a load in progress
    /// is not asked for twice. The "Press any key" screen after a load waits for the player, so a long wait is normal.
    /// </para>
    /// </remarks>
    /// <param name="slot">The slot.</param>
    /// <param name="options">How to wait. Null uses the defaults.</param>
    /// <param name="cancellation">Stops waiting. A load already asked for still happens.</param>
    /// <returns>True when the loaded game is ready, false if the timeout ran out first.</returns>
    /// <exception cref="BridgeException">The load could not be asked for.</exception>
    public async Task<bool> LoadAndWaitAsync(int slot, LoadWaitOptions? options = null, CancellationToken cancellation = default)
    {
        options ??= new LoadWaitOptions();
        var before = await TryReadWorldAsync();
        string? mapBefore = before?.Map;
        double? lastTime = before?.Time;
        DateTime lastTimeAt = DateTime.UtcNow;

        await LoadAsync(slot);
        DateTime deadline = DateTime.UtcNow + options.Timeout;
        DateTime lastRequest = DateTime.UtcNow;
        int requests = 1;
        bool busySinceRequest = false;
        bool loaded = false;
        DateTime? readySince = null;

        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(LoadPollInterval, cancellation);
            var world = await IsDrawingAsync(cancellation) ? await TryReadWorldAsync() : null;
            if (world is null)
            {
                busySinceRequest = true;  // loading, or "Press any key"
                readySince = null;
                continue;
            }

            DateTime now = DateTime.UtcNow;
            if (!loaded)
            {
                bool timeJumped = lastTime is { } last && (world.Time < last - 0.01 || world.Time - last > (now - lastTimeAt).TotalSeconds + LoadJumpSeconds);
                loaded = (mapBefore is not null && world.Map != mapBefore) || timeJumped
                    || (options.HasLoaded is { } hasLoaded && await hasLoaded());
            }
            lastTime = world.Time;
            lastTimeAt = now;

            if (!loaded)
            {
                if (!busySinceRequest && requests < options.MaxRequests && now - lastRequest > options.RequestAgainAfter)
                {
                    await LoadAsync(slot);
                    requests++;
                    lastRequest = DateTime.UtcNow;
                }
                continue;
            }

            if (options.WaitFor == LoadReadiness.Playable)
            {
                if (await IsPlayerReadableAsync()) return true;
                continue;
            }
            if (await _player.HasControlAsync())
            {
                readySince ??= now;
                if (now - readySince >= options.ControlSettle) return true;
            }
            else readySince = null;
        }
        return false;
    }

    private static readonly TimeSpan DefaultSaveRetryTime = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan SaveRetryInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LoadPollInterval = TimeSpan.FromMilliseconds(300);
    private const double LoadJumpSeconds = 3;

    private sealed record WorldRead(string Map, double Time);

    private async Task<WorldRead?> TryReadWorldAsync()
    {
        try
        {
            var read = await _bridge.RunBatchAsync(
            [
                new BridgeCommand("property.get", GamePaths.WorldInfo, "CommittedPersistentLevelName"),
                new BridgeCommand("property.get", GamePaths.WorldInfo, "TimeSeconds"),
            ], stopOnError: true);
            if (read.Any(result => !result.IsOk)) return null;
            return double.TryParse(read[1].Output, NumberStyles.Float, CultureInfo.InvariantCulture, out double time)
                ? new WorldRead(read[0].Output, time)
                : null;
        }
        catch (BridgeException)
        {
            return null;
        }
    }

    private async Task<bool> IsDrawingAsync(CancellationToken cancellation)
    {
        try
        {
            return await _isDrawingFrames(cancellation);
        }
        catch (BridgeException)
        {
            return false;
        }
    }

    // Drawing frames and the player's inventory can be read: a load is over, even if the level's fade-in still runs.
    private async Task<bool> IsPlayableAsync(CancellationToken cancellation) =>
        await IsDrawingAsync(cancellation) && await IsPlayerReadableAsync();

    private async Task<bool> IsPlayerReadableAsync()
    {
        try
        {
            return (await _bridge.RunAsync("property.get", GamePaths.PlayerPawn + ".pInventory", "m_bBackupIsValid")).IsOk;
        }
        catch (BridgeException)
        {
            return false;
        }
    }

    private static Dictionary<string, DateTime> FileTimes(string folder) =>
        Directory.GetFiles(folder, "Dishonored*.sav").ToDictionary(file => file, File.GetLastWriteTimeUtc);
}

/// <summary>What <see cref="Saves.LoadAndWaitAsync"/> waits for once the load has happened.</summary>
public enum LoadReadiness
{
    /// <summary>The game draws frames and the player can be read and changed. The level's own fade-in may still run.</summary>
    Playable,

    /// <summary>The player has had control (<see cref="Player.HasControlAsync"/>) for <see cref="LoadWaitOptions.ControlSettle"/>.</summary>
    Control,
}

/// <summary>Options for <see cref="Saves.LoadAndWaitAsync"/>.</summary>
public sealed record LoadWaitOptions
{
    /// <summary>What to wait for after the load. Default <see cref="LoadReadiness.Playable"/>.</summary>
    public LoadReadiness WaitFor { get; init; } = LoadReadiness.Playable;

    /// <summary>How long to wait in all. Default 3 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>For <see cref="LoadReadiness.Control"/>: how long control must last. Default 3 seconds.</summary>
    public TimeSpan ControlSettle { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// An extra sign that the load has happened, asked while the game is running, such as a save marker that differs. Null
    /// uses only the map and game time.
    /// </summary>
    public Func<Task<bool>>? HasLoaded { get; init; }

    /// <summary>How many times to ask for the load in all. Default 4.</summary>
    public int MaxRequests { get; init; } = 4;

    /// <summary>How long to wait for a sign of the load before asking again. Default 8 seconds.</summary>
    public TimeSpan RequestAgainAfter { get; init; } = TimeSpan.FromSeconds(8);
}
