using System.Globalization;
using System.Text.RegularExpressions;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>Adds icons for popups: your own images, and the game's power icons.</summary>
/// <remarks>
/// An added icon is kept until the game quits. Adding it again is safe, but does not change it: a new image for the same
/// name only shows after the game restarts. No game files are changed.
/// </remarks>
public sealed partial class Icons
{
    /// <summary>The width and height of an icon in pixels. Other images are scaled to it.</summary>
    public const int Size = 96;

    // The popup looks up an icon named "X" as the texture "X_Small" in this package, which is always loaded.
    private const string IconPackage = "UI_ItemIcons_Small";
    private const string PowerPackageFile = "UI_Powers_Large.upk";

    private readonly BridgeClient _bridge;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly HashSet<string> _loaded = [];

    internal Icons(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Adds an icon from a PNG image. Popups can then use its name as their icon.</summary>
    /// <param name="name">
    /// The icon's name, of letters, digits and underscores. Give it a prefix of your own, so it does not match one of the
    /// game's icons.
    /// </param>
    /// <param name="png">
    /// The contents of a PNG file, with 8 bits per channel and no interlacing. A square image with a transparent background
    /// works best.
    /// </param>
    /// <returns>True if the icon was added, or false if the name was taken. An existing icon is not changed.</returns>
    /// <exception cref="ArgumentException">The name is empty or has other characters.</exception>
    /// <exception cref="InvalidDataException">The image is not a supported PNG.</exception>
    /// <exception cref="BridgeException">The icon could not be added, or the bridge is too old to create textures.</exception>
    public async Task<bool> AddAsync(string name, byte[] png)
    {
        if (!NamePattern().IsMatch(name))
            throw new ArgumentException("an icon name needs letters, digits or underscores, and nothing else", nameof(name));
        return await CreateAsync(name, BgraImage.FromPng(png));
    }

    /// <summary>
    /// Loads a power icon from <see cref="GameIcons"/>, so popups can use it. It is read from the game's installed files.
    /// Other icons are left alone, because the game always has its own and <see cref="AddAsync"/> keeps yours.
    /// </summary>
    /// <param name="icon">The icon, such as <see cref="GameIcons.Blink"/>.</param>
    /// <remarks>Showing a popup with a power icon does this by itself.</remarks>
    /// <exception cref="IOException">The game's file could not be opened.</exception>
    /// <exception cref="InvalidDataException">The game's file could not be read, or does not have the icon.</exception>
    /// <exception cref="BridgeException">The icon could not be added, or the bridge is too old to create textures.</exception>
    public async Task LoadAsync(string icon)
    {
        if (!GameIcons.PowerTextures.TryGetValue(icon, out string? texture)) return;

        await _lock.WaitAsync();
        try
        {
            if (_loaded.Contains(icon)) return;
            GamePackage package = GamePackage.Read(await FindGameFileAsync(PowerPackageFile));
            await CreateAsync(icon, package.ReadTexture(texture));
            _loaded.Add(icon);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<bool> CreateAsync(string name, BgraImage image)
    {
        string size = Size.ToString(CultureInfo.InvariantCulture);
        string pixels = Convert.ToHexString(image.FitSquare(Size).Pixels);
        var result = await _bridge.RunAsync("texture.create", $"{IconPackage}.{name}_Small", size, size, pixels);
        return result.RequireOk() == "created";
    }

    private async Task<string> FindGameFileAsync(string name)
    {
        // The game's folder holds Binaries\Win32\Dishonored.exe.
        string executable = (await _bridge.RunAsync("system.executable")).RequireOk();
        return Path.GetFullPath(Path.Combine(executable, "..", "..", "..", "DishonoredGame", "CookedPCConsole", name));
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_]+\z")]
    private static partial Regex NamePattern();
}
