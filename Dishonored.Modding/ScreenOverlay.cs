using System.Globalization;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>An overlay color.</summary>
/// <param name="R">Red.</param>
/// <param name="G">Green.</param>
/// <param name="B">Blue.</param>
/// <param name="A">Opacity. 255 is solid.</param>
public readonly record struct OverlayColor(byte R, byte G, byte B, byte A = 255)
{
    internal string Hex => $"{R:X2}{G:X2}{B:X2}{A:X2}";
}

/// <summary>Something drawn on the overlay. Positions and sizes are fractions of the screen, from 0 to 1.</summary>
public abstract record OverlayElement
{
    internal abstract string Spec { get; }

    private protected static string F(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}

/// <summary>A solid rectangle.</summary>
public sealed record OverlayRect(float X, float Y, float Width, float Height, OverlayColor Color) : OverlayElement
{
    internal override string Spec => $"rect|{F(X)}|{F(Y)}|{F(Width)}|{F(Height)}|{Color.Hex}";
}

/// <summary>A line of text.</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Text">The text.</param>
/// <param name="Scale">1 is the font's own size at 1080p.</param>
/// <param name="Color">Text color.</param>
/// <param name="Font">Font object path. Null uses the default font.</param>
public sealed record OverlayText(float X, float Y, string Text, float Scale, OverlayColor Color, string? Font = null) : OverlayElement
{
    internal override string Spec => $"text|{F(X)}|{F(Y)}|{F(Scale)}|{Color.Hex}|{Font ?? "-"}|{Text}";
}

/// <summary>A texture, or part of one. The U and V values are fractions of the texture.</summary>
public sealed record OverlayImage(float X, float Y, float Width, float Height, string Texture, OverlayColor Color,
    float U = 0, float V = 0, float UWidth = 1, float VHeight = 1) : OverlayElement
{
    internal override string Spec =>
        $"image|{F(X)}|{F(Y)}|{F(Width)}|{F(Height)}|{Color.Hex}|{Texture}|{F(U)}|{F(V)}|{F(UWidth)}|{F(VHeight)}";
}

/// <summary>Draws rectangles, text and images over the game. See <c>overlay.set</c> in the protocol document.</summary>
public sealed class ScreenOverlay
{
    private static readonly TimeSpan FadeHold = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan FadeTick = TimeSpan.FromMilliseconds(8);

    private const string HolderClass = "ObjectReferencer";
    private const string HolderArray = "ReferencedObjects";

    private readonly BridgeClient _bridge;
    private string? _holder;
    private CancellationTokenSource? _blackKeeper;

    internal ScreenOverlay(BridgeClient bridge) => _bridge = bridge;

    /// <summary>Replaces everything on the overlay.</summary>
    /// <param name="elements">What to draw, back to front.</param>
    public async Task ShowAsync(IEnumerable<OverlayElement> elements)
    {
        string[] specs = elements.Select(element => element.Spec).ToArray();
        if (specs.Length == 0) await ClearAsync();
        else (await _bridge.RunAsync("overlay.set", specs)).RequireOk();
    }

    /// <summary>
    /// Fades the whole screen to black, over whatever the overlay is showing, and keeps it black until
    /// <see cref="FadeInAsync"/>. The black survives level loads. If the client dies it ends by itself within seconds of the
    /// game running again.
    /// </summary>
    /// <param name="duration">How long the fade takes.</param>
    /// <param name="under">Overlay elements that fade out with the screen. They are removed once the screen is black.</param>
    public async Task FadeOutAsync(TimeSpan duration, IReadOnlyList<OverlayElement>? under = null)
    {
        await StopBlackKeeperAsync();
        under ??= [];
        await HoldAsync(FadeHold);
        DateTime started = DateTime.UtcNow;
        for (TimeSpan elapsed = TimeSpan.Zero; elapsed < duration; elapsed = DateTime.UtcNow - started)
        {
            await ShowAsync(Black(under, Smooth((float)(elapsed / duration))));
            await Task.Delay(FadeTick);
        }
        await ShowAsync(Black([], 1));

        _blackKeeper = new CancellationTokenSource();
        _ = Task.Run(() => KeepBlackAsync(_blackKeeper.Token));
    }

    /// <summary>Fades the screen back in from black, then clears the overlay.</summary>
    /// <param name="duration">How long the fade takes.</param>
    public async Task FadeInAsync(TimeSpan duration)
    {
        await StopBlackKeeperAsync();
        await HoldAsync(FadeHold);
        DateTime started = DateTime.UtcNow;
        for (TimeSpan elapsed = TimeSpan.Zero; elapsed < duration; elapsed = DateTime.UtcNow - started)
        {
            await ShowAsync(Black([], 1 - Smooth((float)(elapsed / duration))));
            await Task.Delay(FadeTick);
        }
        await HoldAsync(TimeSpan.Zero);
        await ClearAsync();
    }

    private static float Smooth(float t) => t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - 2 * t);

    private static List<OverlayElement> Black(IReadOnlyList<OverlayElement> under, float amount)
    {
        var elements = new List<OverlayElement>(under) { new OverlayRect(0, 0, 1, 1, new OverlayColor(0, 0, 0, (byte)Math.Round(amount * 255))) };
        return elements;
    }

    // A black screen is a lease like everything else, renewed for as long as this client is alive.
    private async Task KeepBlackAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await HoldAsync(FadeHold);
                await Task.Delay(TimeSpan.FromMilliseconds(700), stop);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), stop);  // the game is busy loading: the hold waits by itself
            }
        }
    }

    private async Task StopBlackKeeperAsync()
    {
        if (_blackKeeper is null) return;
        await _blackKeeper.CancelAsync();
        _blackKeeper = null;
    }

    /// <summary>Removes everything from the overlay.</summary>
    public async Task ClearAsync() => (await _bridge.RunAsync("overlay.clear")).RequireOk();

    /// <summary>
    /// Makes the overlay disappear by itself unless this is called again in time, so a client that dies leaves nothing behind.
    /// </summary>
    /// <param name="time">How long the overlay stays without another call.</param>
    /// <param name="releaseControlsOnExpiry">Also give the player back one level of ignored move and look input when it runs out.</param>
    public async Task HoldAsync(TimeSpan time, bool releaseControlsOnExpiry = false)
    {
        string milliseconds = ((int)time.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        var result = releaseControlsOnExpiry
            ? await _bridge.RunAsync("overlay.hold", milliseconds, "release-controls")
            : await _bridge.RunAsync("overlay.hold", milliseconds);
        result.RequireOk();
    }

    /// <summary>
    /// Keeps a font or texture in memory for the rest of the session. The game's nicest fonts exist only just after a level load.
    /// </summary>
    /// <remarks>
    /// The game releases its loading-screen assets after each load, even if they are flagged as root objects, so they are held
    /// by a real reference from one pinned <c>ObjectReferencer</c> that the game knows nothing about.
    /// </remarks>
    /// <param name="path">Object path. A name ending in <c> -nopack</c> is tried automatically.</param>
    /// <param name="packageFile">
    /// The standalone package file that holds the object, such as <c>UI_Loading_SF_LOC_INT</c>. If the object is not in memory, this
    /// file is loaded and the object held in the same frame, before the engine can free it again. Null only looks in memory.
    /// </param>
    /// <returns>The object's full path, or null if it is not in memory right now and could not be loaded.</returns>
    public async Task<string?> KeepLoadedAsync(string path, string? packageFile = null)
    {
        foreach (string candidate in new[] { path, path + " -nopack" })
        {
            if (!(await _bridge.RunAsync("object.pin", candidate)).IsOk) continue;
            string holder = await HolderAsync();
            string held = (await _bridge.RunAsync("property.get", holder, HolderArray)).RequireOk();
            if (!held.Contains(candidate, StringComparison.Ordinal))
                (await _bridge.RunAsync("array.append", holder, HolderArray, candidate)).RequireOk();
            return candidate;
        }
        if (packageFile is null) return null;
        return await LoadAndKeepAsync(path, packageFile);
    }

    // Not in memory: load its package, pin it and hold it in one frame. A loaded object nothing refers to is freed at the
    // next garbage collection.
    private async Task<string?> LoadAndKeepAsync(string path, string packageFile)
    {
        string holder = await HolderAsync();
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("package.load", packageFile),
            new BridgeCommand("object.pin", path),
            new BridgeCommand("array.append", holder, HolderArray, path),
        ], stopOnError: true);
        return results.All(result => result.IsOk) ? path : null;
    }

    private async Task<string> HolderAsync()
    {
        if (_holder is not null && (await _bridge.RunAsync("property.get", _holder, HolderArray)).IsOk) return _holder;

        string found = (await _bridge.RunAsync("object.find", "*", HolderClass, "50")).RequireOk();
        _holder = found.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', 2))
            .Where(parts => parts.Length == 2 && parts[1].StartsWith("Transient.", StringComparison.Ordinal))
            .Select(parts => parts[1].Trim())
            .FirstOrDefault();
        if (_holder is null)
        {
            string created = (await _bridge.RunAsync("object.construct", "Engine." + HolderClass, "-", "-", "-", "pin")).RequireOk();
            _holder = created[(created.IndexOf(' ') + 1)..].Trim();
        }
        (await _bridge.RunAsync("object.pin", _holder)).RequireOk();
        return _holder;
    }
}
