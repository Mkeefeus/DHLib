using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Saves and loads numbered save slots, as the game's own save menu does. For the files themselves, see <see cref="SaveFiles"/>.</summary>
public sealed class Saves
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(100);

    private readonly BridgeClient _bridge;

    internal Saves(BridgeClient bridge) => _bridge = bridge;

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

    private static Dictionary<string, DateTime> FileTimes(string folder) =>
        Directory.GetFiles(folder, "Dishonored*.sav").ToDictionary(file => file, File.GetLastWriteTimeUtc);
}
