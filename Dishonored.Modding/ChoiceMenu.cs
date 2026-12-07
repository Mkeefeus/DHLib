using System.Globalization;
using System.Threading.Channels;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>One row of a <see cref="ChoiceMenu"/>.</summary>
/// <param name="Key">What <see cref="ChoiceMenu.ShowAsync"/> returns when the row is chosen.</param>
/// <param name="Title">The name shown.</param>
/// <param name="Detail">Short text at the right of the row, such as "12 checks left".</param>
/// <param name="Enabled">False shows the row grayed out, and it cannot be selected.</param>
public sealed record MenuEntry(string Key, string Title, string Detail = "", bool Enabled = true);

/// <summary>
/// A list menu drawn over the game in the style of its pause menu. It knows nothing about what the rows mean or how it was
/// opened: the caller decides when to show it and what a choice does.
/// </summary>
/// <remarks>
/// While open the world keeps running and the menu takes the player's keyboard, mouse buttons, movement and look. If the
/// client dies, the menu disappears and the controls come back by themselves within a few seconds. Keys come from
/// <see cref="GameInput.Keys"/>, so nothing else may read them while <see cref="ShowAsync"/> runs.
/// </remarks>
public sealed class ChoiceMenu
{
    private const string Controller = GamePaths.PersistentLevel + ".DishonoredPlayerController";
    private const string TitleFontPath = "UI_Loading.Emerge_BF";
    private const string BodyFontPath = "UI_Loading.ChaletComprime-CologneEighty";
    // The loading screen's localized package: fonts are localized, so they are here and not in UI_Loading_SF.
    private const string FontPackageFile = "UI_Loading_SF_LOC_INT";
    private const string SelectionTexturePath = "UI_OptionsMenu.OptionsMenu_I4A";
    private const string TitleBarTexturePath = "UI_PauseMenu.p_pauseMenu_titleBar";  // in memory once the pause menu has been opened
    private const string CursorTexturePath = "UI_Global.Global_I1A";

    // Menu layout, as fractions of the screen. Like the pause menu: one torn bar per option, slightly staggered.
    private const float MenuLeft = 0.315f, RowWidth = 0.37f, RowsTop = 0.195f, RowStep = 0.0675f, RowHeight = 0.062f;
    // Animation values from the game's own pause menu (PauseMenu and p_pauseMenu_item in UI_PauseMenu). Its stage is 1280x720.
    private const float StageWidth = 1280, StageHeight = 720;
    private const float PerspectiveFocal = 1229;           // Flash's default 55 degree field of view on that stage
    private const float RowHoverSeconds = 0.25f;
    private const float RowHoverX = 30 / StageWidth;
    private const float RowRestZ = -20, RowHoverZ = -50;
    private const int RowColorSteps = 6, RowColorRate = 30;  // the color change is six timeline frames at 30 fps
    private const float ListShiftSeconds = 0.25f, ListZoomSeconds = 0.35f;
    private const float ListShiftX = 30 / StageWidth, ListShiftY = -8.5f / StageHeight;   // at the last row
    private const float ListRestZ = -10, ListNearZ = -71.5f;  // the pause menu's range over its seven rows

    private const float TextInset = 0.05f;  // space between a bar's left end and its text

    private const float CursorWidth = 0.016f, CursorHeight = 0.0284f;
    private const float MouseMoveThreshold = 0.0004f;

    private static readonly float[] RowStagger = [0, 0.007f, -0.003f, 0.009f, 0.002f, 0.011f, 0.004f, 0.008f, 0.001f];

    private static readonly OverlayColor BarDark = new(0x15, 0x13, 0x0F, 0xEC);
    private static readonly OverlayColor BarSelected = new(227, 242, 214);
    private static readonly OverlayColor BarFooter = new(0x15, 0x13, 0x0F, 0xD8);
    private static readonly OverlayColor Cream = new(0xED, 0xE3, 0xCC);
    private static readonly OverlayColor Body = new(0xD8, 0xCF, 0xBA);
    private static readonly OverlayColor Dim = new(0x8E, 0x86, 0x72);
    private static readonly OverlayColor Disabled = new(0x5C, 0x57, 0x4C);
    private static readonly OverlayColor Ink = new(23, 25, 28);
    private static readonly OverlayColor InkDim = new(0x3A, 0x32, 0x26);
    private static readonly OverlayColor Hint = new(0xA7, 0x9E, 0x89);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan AnimationInterval = TimeSpan.FromMilliseconds(12);
    private static readonly TimeSpan FadeOutTime = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan FadeInTime = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan BlackHoldTime = TimeSpan.FromMilliseconds(900);   // extra black once the scene is ready
    private static readonly TimeSpan SceneReadyInterval = TimeSpan.FromMilliseconds(150);
    private const int ReadyPolls = 4;   // the game's own fade-in must stay finished for this many polls in a row
    private static readonly TimeSpan RenewInterval = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(3);

    private readonly BridgeClient _bridge;
    private readonly ScreenOverlay _overlay;
    private readonly GameInput _input;

    private IReadOnlyList<MenuEntry> _rows = [];
    private string _title = "", _footer = "";
    private int _selected;
    private bool _open;
    private bool _done;       // a row was chosen, or the player closed the menu
    private string? _chosen;
    private DateTime _lastRenew;

    private string? _titleFont, _bodyFont, _selectionTexture, _titleBarTexture, _cursorTexture;
    private (float X, float Y) _mouse;
    private RowMotion[] _rowMotion = [];
    private readonly Tween _listShift = new(), _listZoom = new();
    private int _animatedSelection;
    private bool _wasAnimating;
    private bool _redraw;

    internal ChoiceMenu(BridgeClient bridge, ScreenOverlay overlay, GameInput input)
    {
        _bridge = bridge;
        _overlay = overlay;
        _input = input;
    }

    /// <summary>The last error the menu loop saw and carried on from, for diagnostics.</summary>
    public string? LastError { get; private set; }

    /// <summary>True while the menu is on screen.</summary>
    public bool IsOpen => _open;

    /// <summary>True if some of the game's fonts or textures the menu draws with are not held yet. The menu still works, with plain drawing.</summary>
    public bool AssetsMissing =>
        _titleFont is null || _bodyFont is null || _selectionTexture is null || _titleBarTexture is null || _cursorTexture is null;

    /// <summary>
    /// Holds on to the game's fonts and textures. They exist only briefly after a level load, so call this regularly while
    /// <see cref="AssetsMissing"/> is true and the menu is closed.
    /// </summary>
    public Task PreloadAssetsAsync() => LoadAssetsAsync();

    /// <summary>
    /// Shows the menu and returns once the player chooses a row or closes it. When a row is chosen the screen is left black
    /// for the caller to fade back in, for example with <see cref="FadeInWhenReadyAsync"/>.
    /// </summary>
    /// <param name="rows">The rows. At least one must be enabled.</param>
    /// <param name="title">The heading.</param>
    /// <param name="footer">The hint line under the list.</param>
    /// <param name="cancellation">Closes the menu and ends the call with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>The chosen row's key, or null if the player closed the menu.</returns>
    public async Task<string?> ShowAsync(IReadOnlyList<MenuEntry> rows, string title = "SELECT",
        string footer = "CLICK OR ENTER   SELECT          ESC   CLOSE", CancellationToken cancellation = default)
    {
        if (rows.Count == 0 || !rows.Any(row => row.Enabled)) return null;
        await LoadAssetsAsync();
        _rows = rows;
        _title = title;
        _footer = footer;
        _selected %= _rows.Count;
        if (!_rows[_selected].Enabled) _selected = _rows.ToList().FindIndex(row => row.Enabled);
        _done = false;
        _chosen = null;

        await SetControlsHeldAsync(true);
        ResetAnimation();
        ListView openView = CurrentView(DateTime.UtcNow);
        _mouse = (openView.ScreenX(RowX(_selected) + RowWidth * 0.8f), openView.ScreenY(RowsTop + _selected * RowStep + 0.03f));
        _input.MoveMouse(_mouse.X, _mouse.Y);
        _input.PrimaryButtonClicked();  // forget clicks from before the menu opened
        _open = true;
        bool chosen = false;
        try
        {
            await _input.CaptureAllAsync();
            await _overlay.HoldAsync(HoldTime, releaseControlsOnExpiry: true);
            await ShowMenuAsync(DateTime.UtcNow);

            while (!_done)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    while (!_done && _input.Keys.TryRead(out KeyPress key)) HandleKey(key);
                    if (!_done) UpdateMouse();
                    if (!_done) await AnimateAsync();
                    if (!_done && DateTime.UtcNow - _lastRenew >= RenewInterval)
                    {
                        _lastRenew = DateTime.UtcNow;
                        await _input.CaptureAllAsync();
                        await _overlay.HoldAsync(HoldTime, releaseControlsOnExpiry: true);
                    }
                    LastError = null;
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    LastError = failure.Message;  // usually a level load: try again, so one bad frame never ends the menu
                    await Task.Delay(RetryDelay, cancellation);
                }
                await Task.Delay(AnimationInterval, cancellation);
            }
            chosen = _chosen is not null;
            if (chosen) await _overlay.FadeOutAsync(FadeOutTime, MenuElements(DateTime.UtcNow));
        }
        finally
        {
            await CloseAsync(keepScreen: chosen);
        }
        return _chosen;
    }

    private void HandleKey(KeyPress key)
    {
        if (key.IsRelease) return;
        switch (key.VirtualKey)
        {
            case GameKeys.Up or GameKeys.W:
                MoveSelection(-1);
                break;
            case GameKeys.Down or GameKeys.S:
                MoveSelection(1);
                break;
            case GameKeys.Enter when !key.IsRepeat:
                Choose();
                break;
            case GameKeys.Escape when !key.IsRepeat:
                _done = true;
                break;
        }
    }

    private void Choose()
    {
        if (!_rows[_selected].Enabled) return;
        _chosen = _rows[_selected].Key;
        _done = true;
    }

    private async Task CloseAsync(bool keepScreen)
    {
        _open = false;
        try
        {
            if (!keepScreen)
            {
                await _overlay.HoldAsync(TimeSpan.Zero);
                await _overlay.ClearAsync();
            }
            await _input.ReleaseAsync();
            await SetControlsHeldAsync(false);
        }
        catch (BridgeException)
        {
            // The game is gone. The bridge's leases clean up by themselves.
        }
    }
    /// <summary>
    /// Waits for the scene the game has just loaded to be set up, then fades the screen back in. Call it after the level has
    /// loaded and anything the caller does behind the black screen is done. It never waits longer than <paramref name="timeout"/>.
    /// </summary>
    /// <remarks>
    /// "Set up" means the game has finished its own fade-in at the start of the level, which it does once the opening scene is
    /// ready. Nothing is shown before that, so there is no flash of an unfinished scene.
    /// </remarks>
    /// <param name="timeout">The longest wait for the scene. Defaults to 20 seconds.</param>
    /// <param name="cancellation">Cancels the wait. The screen is faded back in anyway.</param>
    /// <returns>How long the game's own fade-in took to finish, or the wait if it was cut short. Useful for finding missions whose opening is slow.</returns>
    public async Task<TimeSpan> FadeInWhenReadyAsync(TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        DateTime begun = DateTime.UtcNow;
        DateTime deadline = begun + (timeout ?? TimeSpan.FromSeconds(20));
        int ready = 0;
        try
        {
            while (DateTime.UtcNow < deadline && ready < ReadyPolls)
            {
                ready = await SceneIsFadedInAsync() ? ready + 1 : 0;
                await Task.Delay(SceneReadyInterval, cancellation);
            }
        }
        catch (OperationCanceledException)
        {
            // Fade in anyway: never leave the player looking at black.
        }
        TimeSpan waited = DateTime.UtcNow - begun;
        // Stay black a moment after the scene is ready, so the fade-in starts on a settled scene rather than at the first frame.
        try
        {
            await Task.Delay(BlackHoldTime, cancellation);
        }
        catch (OperationCanceledException)
        {
            // Fade in anyway.
        }
        await _overlay.FadeInAsync(FadeInTime);
        return waited;
    }

    private async Task<bool> SceneIsFadedInAsync()
    {
        var camera = await _bridge.RunAsync("property.get", Controller, "PlayerCamera");
        if (!camera.IsOk || camera.Output == "None") return false;
        var fade = await _bridge.RunAsync("property.get", camera.Output, "FadeAmount");
        return fade.IsOk && float.TryParse(fade.Output, NumberStyles.Float, CultureInfo.InvariantCulture, out float amount) && amount < 0.05f;
    }

    private void UpdateMouse()
    {
        bool clicked = _input.PrimaryButtonClicked();
        if (_input.ReadMouse() is not { } mouse) return;

        bool moved = MathF.Abs(mouse.X - _mouse.X) > MouseMoveThreshold || MathF.Abs(mouse.Y - _mouse.Y) > MouseMoveThreshold;
        int row = RowAt(mouse);
        if (moved)
        {
            _mouse = mouse;
            if (row >= 0 && _rows[row].Enabled) _selected = row;  // only a real move, so the keyboard keeps working
        }
        if (clicked && row >= 0 && _rows[row].Enabled)
        {
            _selected = row;
            Choose();
            return;
        }
        _redraw |= moved;
    }

    private async Task AnimateAsync()
    {
        DateTime now = DateTime.UtcNow;
        if (_selected != _animatedSelection) ApplySelection(now);

        bool animating = _listShift.IsRunning(now) || _listZoom.IsRunning(now);
        foreach (RowMotion row in _rowMotion) animating |= row.IsRunning(now);

        if (!animating && !_wasAnimating && !_redraw) return;
        _wasAnimating = animating;  // one more draw after the last step, so everything lands exactly
        _redraw = false;
        await ShowMenuAsync(now);
    }

    // An asset that has gone away is looked up again, and the menu falls back to plain drawing until it is back.
    private async Task ShowMenuAsync(DateTime now)
    {
        try
        {
            await _overlay.ShowAsync(MenuElements(now));
        }
        catch (BridgeException failure) when (failure.Message.Contains("not found", StringComparison.Ordinal))
        {
            _titleFont = _bodyFont = _selectionTexture = _titleBarTexture = _cursorTexture = null;
            await LoadAssetsAsync();
            await _overlay.ShowAsync(MenuElements(now));
        }
    }

    // What the pause menu does in playSelectionOn, playSelectionOut and onSelectionUpdated.
    private void ApplySelection(DateTime now)
    {
        if (_animatedSelection < _rowMotion.Length) _rowMotion[_animatedSelection].Deselect(now);
        _rowMotion[_selected].Select(now);
        _animatedSelection = _selected;
        float progress = SelectionProgress();
        _listShift.Start(progress, ListShiftSeconds, Easing.StrongOut, now);
        _listZoom.Start(progress, ListZoomSeconds, Easing.StrongOut, now);
    }

    private float SelectionProgress() => _rows.Count > 1 ? _selected / (float)(_rows.Count - 1) : 0;

    private void ResetAnimation()
    {
        _rowMotion = new RowMotion[_rows.Count];
        for (int i = 0; i < _rowMotion.Length; i++) _rowMotion[i] = new RowMotion(i == _selected);
        _animatedSelection = _selected;
        _listShift.Set(SelectionProgress());
        _listZoom.Set(SelectionProgress());
        _wasAnimating = false;
    }

    private ListView CurrentView(DateTime now)
    {
        float shift = _listShift.Value(now);
        float z = ListRestZ + (ListNearZ - ListRestZ) * _listZoom.Value(now);
        return new ListView(shift * ListShiftX, shift * ListShiftY, (PerspectiveFocal + ListRestZ) / (PerspectiveFocal + z), shift);
    }

    private static float RowX(int row) => MenuLeft + RowStagger[row % RowStagger.Length];

    private int RowAt((float X, float Y) point)
    {
        ListView view = CurrentView(DateTime.UtcNow);
        float x = view.LayoutX(point.X), y = view.LayoutY(point.Y);
        if (y < RowsTop) return -1;
        int row = (int)MathF.Floor((y - RowsTop) / RowStep);
        if (row >= _rows.Count) return -1;
        return x >= RowX(row) && x <= RowX(row) + RowWidth + RowHoverX ? row : -1;
    }

    private void MoveSelection(int direction)
    {
        for (int step = 1; step <= _rows.Count; step++)
        {
            int candidate = ((_selected + direction * step) % _rows.Count + _rows.Count) % _rows.Count;
            if (!_rows[candidate].Enabled) continue;
            _selected = candidate;
            break;
        }
        _redraw = true;
    }

    // These are counters in the game, so every "held" is matched by exactly one "released".
    private async Task SetControlsHeldAsync(bool held)
    {
        string value = held ? "True" : "False";
        var results = await _bridge.RunBatchAsync(
        [
            new BridgeCommand("function.call", Controller, "IgnoreMoveInput", value),
            new BridgeCommand("function.call", Controller, "IgnoreLookInput", value),
        ]);
        foreach (var result in results) result.RequireOk();
    }

    // Missing assets are retried each time, and the menu falls back to plain ones meanwhile. The fonts are loaded from
    // their package when the game has already freed them, so a client that starts after a level load still gets them.
    private async Task LoadAssetsAsync()
    {
        _titleFont ??= await _overlay.KeepLoadedAsync(TitleFontPath, FontPackageFile);
        _bodyFont ??= await _overlay.KeepLoadedAsync(BodyFontPath, FontPackageFile);
        _selectionTexture ??= await _overlay.KeepLoadedAsync(SelectionTexturePath);
        _titleBarTexture ??= await _overlay.KeepLoadedAsync(TitleBarTexturePath);
        _cursorTexture ??= await _overlay.KeepLoadedAsync(CursorTexturePath);
    }

    private List<OverlayElement> MenuElements(DateTime now)
    {
        var elements = new List<OverlayElement>();
        ListView view = CurrentView(now);

        // The title stays where it is while the list moves.
        const float titleX = MenuLeft, titleY = 0;
        elements.Add(_titleBarTexture is { } titleBar
            ? new OverlayImage(titleX - 0.012f, titleY + 0.075f, RowWidth + 0.03f, 0.085f, titleBar, new OverlayColor(255, 255, 255, 0xF0), 0, 0.1f, 1, 0.25f)
            : Bar(titleX - 0.012f, titleY + 0.075f, RowWidth + 0.03f, 0.085f, BarDark));
        elements.Add(new OverlayText(titleX + 0.022f, titleY + 0.088f, _title, 1.05f, Cream, _titleFont));

        float hoverScale = (PerspectiveFocal + RowRestZ) / (PerspectiveFocal + RowHoverZ) - 1;
        for (int i = 0; i < _rows.Count; i++)
        {
            MenuEntry row = _rows[i];
            float hover = _rowMotion[i].Position(now), color = _rowMotion[i].Color(now);
            float scale = 1 + hover * hoverScale;
            float width = RowWidth * scale, height = RowHeight * scale;
            float left = RowX(i) + hover * RowHoverX - (width - RowWidth) / 2;
            float top = RowsTop + i * RowStep - (height - RowHeight) / 2;

            elements.Add(Bar(view.ScreenX(left), view.ScreenY(top), width * view.Zoom, height * view.Zoom, Mix(BarDark, BarSelected, color)));

            OverlayColor title = row.Enabled ? Mix(Body, Ink, color) : Disabled;
            OverlayColor detail = row.Enabled ? Mix(Dim, InkDim, color) : Disabled;
            elements.Add(new OverlayText(view.ScreenX(left + TextInset * scale), view.ScreenY(top + 0.012f * scale), row.Title.ToUpperInvariant(),
                0.66f * scale * view.Zoom, title, _titleFont));
            if (row.Detail.Length > 0)
                elements.Add(new OverlayText(view.ScreenX(left + width - 0.1f * scale), view.ScreenY(top + 0.02f * scale), row.Detail,
                    0.6f * scale * view.Zoom, detail, _bodyFont));
        }

        float footerY = RowsTop + _rows.Count * RowStep + 0.006f;
        // Like the title, the footer stays where it is while the list moves.
        elements.Add(Bar(MenuLeft + 0.03f, footerY, RowWidth - 0.06f, 0.036f, BarFooter));
        elements.Add(new OverlayText(MenuLeft + 0.058f, footerY + 0.008f, _footer, 0.56f, Hint, _bodyFont));

        elements.Add(_cursorTexture is { } cursor
            ? new OverlayImage(_mouse.X, _mouse.Y, CursorWidth, CursorHeight, cursor, Cream)
            : new OverlayRect(_mouse.X, _mouse.Y, 0.006f, 0.0107f, Cream));
        return elements;
    }

    private static OverlayColor Mix(OverlayColor from, OverlayColor to, float amount)
    {
        static byte Channel(byte a, byte b, float t) => (byte)MathF.Round(a + (b - a) * t);
        amount = Math.Clamp(amount, 0, 1);
        return new OverlayColor(Channel(from.R, to.R, amount), Channel(from.G, to.G, amount), Channel(from.B, to.B, amount), Channel(from.A, to.A, amount));
    }

    private OverlayElement Bar(float x, float y, float width, float height, OverlayColor color) =>
        _selectionTexture is { } bar
            ? new OverlayImage(x, y, width, height, bar, color, 0.04f, 0.12f, 0.80f, 0.76f)
            : new OverlayRect(x, y, width, height, color);

    // Where the whole list is right now. Positions in the layout are zoomed around the list's center, then shifted.
    private readonly record struct ListView(float ShiftX, float ShiftY, float Zoom, float Progress)
    {
        private const float CenterX = MenuLeft + RowWidth / 2, CenterY = RowsTop + 4.5f * RowStep;

        public float ScreenX(float x) => CenterX + (x - CenterX) * Zoom + ShiftX;

        public float ScreenY(float y) => CenterY + (y - CenterY) * Zoom + ShiftY;

        public float LayoutX(float x) => CenterX + (x - ShiftX - CenterX) / Zoom;

        public float LayoutY(float y) => CenterY + (y - ShiftY - CenterY) / Zoom;
    }

    // One row: its slide toward the camera, and its color, which runs on the game's six-frame timeline.
    private sealed class RowMotion
    {
        private readonly Tween _slide = new();
        private bool _selected;
        private DateTime _colorStarted = DateTime.MinValue;

        public RowMotion(bool selected)
        {
            _selected = selected;
            _slide.Set(selected ? 1 : 0);
        }

        public void Select(DateTime now)
        {
            _selected = true;
            _colorStarted = now;
            _slide.Start(1, RowHoverSeconds, Easing.BackOut, now);
        }

        public void Deselect(DateTime now)
        {
            _selected = false;
            _colorStarted = now;
            _slide.Start(0, RowHoverSeconds, Easing.StrongOut, now);
        }

        public bool IsRunning(DateTime now) => _slide.IsRunning(now) || (now - _colorStarted).TotalSeconds * RowColorRate < RowColorSteps + 1;

        public float Position(DateTime now) => _slide.Value(now);

        public float Color(DateTime now)
        {
            int step = (int)Math.Min(RowColorSteps, Math.Floor((now - _colorStarted).TotalSeconds * RowColorRate));
            float amount = step / (float)RowColorSteps;
            return _selected ? amount : 1 - amount;
        }
    }
}
