namespace Dishonored.Modding;

/// <summary>Finds and copies the game's save files.</summary>
public static class SaveFiles
{
    /// <summary>
    /// The folder with the game's save files (<c>DisMission0.sav</c> and the others), or null if it cannot be found.
    /// Steam keeps one per account, so the most recently used one wins.
    /// </summary>
    /// <param name="steamRoot">The Steam folder. Defaults to the standard 32-bit program files location.</param>
    public static string? FindDirectory(string? steamRoot = null)
    {
        steamRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        string users = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(users)) return null;
        return Directory.GetDirectories(users)
            .Select(user => Path.Combine(user, "205100", "remote"))
            .Where(Directory.Exists)
            .OrderByDescending(folder => Directory.GetFiles(folder, "*.sav").Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max())
            .FirstOrDefault();
    }

    /// <summary>The file for a numbered save slot. The game keeps slots 16 and up as <c>Dishonored0.sav</c> and so on.</summary>
    public static string SlotFile(string saveDirectory, int slot) => Path.Combine(saveDirectory, $"Dishonored{slot - 16}.sav");

    /// <summary>When a slot's save file was last written, or the minimum date if it does not exist.</summary>
    public static DateTime SlotWriteTime(string saveDirectory, int slot) =>
        File.Exists(SlotFile(saveDirectory, slot)) ? File.GetLastWriteTimeUtc(SlotFile(saveDirectory, slot)) : DateTime.MinValue;

    /// <summary>Deletes a slot's save file if it exists.</summary>
    public static void DeleteSlot(string saveDirectory, int slot)
    {
        try
        {
            File.Delete(SlotFile(saveDirectory, slot));
        }
        catch (IOException)
        {
            // Still in use. It is only a spare save.
        }
    }

    /// <summary>Copies every save file into a folder, even while the game has them open.</summary>
    /// <param name="saveDirectory">The save folder.</param>
    /// <param name="destination">The folder to copy into. It is created.</param>
    /// <returns>How many files were copied.</returns>
    public static int Backup(string saveDirectory, string destination)
    {
        Directory.CreateDirectory(destination);
        int copied = 0;
        foreach (string file in Directory.GetFiles(saveDirectory, "*.sav"))
        {
            try
            {
                using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var target = new FileStream(Path.Combine(destination, Path.GetFileName(file)), FileMode.Create, FileAccess.Write);
                source.CopyTo(target);
                copied++;
            }
            catch (IOException)
            {
                // The game is writing this file right now. The next backup gets it.
            }
        }
        return copied;
    }
}
