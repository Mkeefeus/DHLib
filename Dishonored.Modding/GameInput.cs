using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>A key pressed or released while it was captured.</summary>
/// <param name="VirtualKey">Windows virtual-key code. See <see cref="GameKeys"/>.</param>
/// <param name="IsRepeat">True if this is auto-repeat from holding the key.</param>
/// <param name="IsRelease">True if the key was let go.</param>
public readonly record struct KeyPress(int VirtualKey, bool IsRepeat, bool IsRelease = false);

/// <summary>Common Windows virtual-key codes.</summary>
public static class GameKeys
{
    /// <summary>The Enter key.</summary>
    public const int Enter = 0x0D;

    /// <summary>The Escape key.</summary>
    public const int Escape = 0x1B;

    /// <summary>The Space key.</summary>
    public const int Space = 0x20;

    /// <summary>The Up key.</summary>
    public const int Up = 0x26;

    /// <summary>The Down key.</summary>
    public const int Down = 0x28;

    /// <summary>The F key, the default Use key.</summary>
    public const int F = 0x46;

    /// <summary>The M key.</summary>
    public const int M = 0x4D;

    /// <summary>The S key.</summary>
    public const int S = 0x53;

    /// <summary>The W key.</summary>
    public const int W = 0x57;
}

/// <summary>Takes keys away from the game for a moment, for menus.</summary>
/// <remarks>
/// A capture lasts 3 seconds unless renewed, so call the capture method again regularly while it should stay on.
/// A client that dies therefore cannot leave the keyboard dead.
/// </remarks>
public sealed partial class GameInput
{
    private const string GameWindowClass = "LaunchUnrealUWindowsClient";
    private const int LeftButton = 0x01, RightButton = 0x02, SwapButtonMetric = 23;

    private static readonly TimeSpan TapLength = TimeSpan.FromMilliseconds(70);  // long enough for the game to see it

    private readonly BridgeClient _bridge;
    private readonly GameEvents _events;
    private readonly Channel<KeyPress> _keys = Channel.CreateBounded<KeyPress>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private bool _started;
    private nint _window;

    internal GameInput(BridgeClient bridge, GameEvents events)
    {
        _bridge = bridge;
        _events = events;
    }

    /// <summary>Captured key presses, in order.</summary>
    public ChannelReader<KeyPress> Keys => _keys.Reader;

    /// <summary>Starts receiving key presses. Safe to call more than once.</summary>
    public async Task StartAsync()
    {
        if (_started) return;
        await _events.StartAsync();
        _events.ScriptEvent += OnEvent;
        _started = true;
    }

    /// <summary>Captures these keys only.</summary>
    /// <param name="virtualKeys">Windows virtual-key codes.</param>
    public async Task CaptureAsync(params int[] virtualKeys) =>
        (await _bridge.RunAsync("input.capture", virtualKeys.Select(key => key.ToString("X2", CultureInfo.InvariantCulture)).ToArray())).RequireOk();

    /// <summary>Captures the whole keyboard.</summary>
    public async Task CaptureAllAsync() => (await _bridge.RunAsync("input.capture", "all")).RequireOk();

    /// <summary>Gives every key back to the game.</summary>
    public async Task ReleaseAsync() => (await _bridge.RunAsync("input.capture", "none")).RequireOk();

    /// <summary>
    /// Gives a key press back to the game after it was captured, for example a tap that turned out not to be a hold.
    /// Captures are released first and not restored, so call <see cref="CaptureAsync"/> again afterwards.
    /// </summary>
    /// <remarks>
    /// The game acts on a real keyboard event but ignores a message the bridge posts, so when the game window is in front this
    /// sends a real key press through Windows. Otherwise it falls back to the posted message.
    /// </remarks>
    /// <param name="virtualKey">Windows virtual-key code.</param>
    public async Task TapAsync(int virtualKey)
    {
        await ReleaseAsync();
        if (TryGetClientArea(out _, out _) && GetForegroundWindow() == _window)
        {
            byte code = (byte)virtualKey;
            byte scan = (byte)MapVirtualKeyW(code, 0);
            keybd_event(code, scan, 0, 0);
            await Task.Delay(TapLength);
            keybd_event(code, scan, KeyUp, 0);
            return;
        }
        string key = virtualKey.ToString("X2", CultureInfo.InvariantCulture);
        (await _bridge.RunAsync("input.send", key, "down")).RequireOk();
        await Task.Delay(TapLength);
        (await _bridge.RunAsync("input.send", key, "up")).RequireOk();
    }
    /// <summary>
    /// Where the mouse is, as fractions of the game window, or null if the game is not the active window.
    /// Windows keeps moving its hidden cursor inside the game window during play, so this works without the game's help.
    /// </summary>
    public (float X, float Y)? ReadMouse()
    {
        if (!TryGetClientArea(out Point origin, out Rect area) || GetForegroundWindow() != _window) return null;
        if (!GetCursorPos(out Point cursor)) return null;
        return ((cursor.X - origin.X) / (float)area.Right, (cursor.Y - origin.Y) / (float)area.Bottom);
    }

    /// <summary>Moves the mouse to a position given as fractions of the game window.</summary>
    /// <param name="x">Horizontal position.</param>
    /// <param name="y">Vertical position.</param>
    public void MoveMouse(float x, float y)
    {
        if (TryGetClientArea(out Point origin, out Rect area))
            SetCursorPos(origin.X + (int)(x * area.Right), origin.Y + (int)(y * area.Bottom));
    }

    /// <summary>True if the primary mouse button was pressed since the last call.</summary>
    public bool PrimaryButtonClicked()
    {
        int button = GetSystemMetrics(SwapButtonMetric) != 0 ? RightButton : LeftButton;
        return (GetAsyncKeyState(button) & 1) != 0;
    }

    private bool TryGetClientArea(out Point origin, out Rect area)
    {
        origin = default;
        area = default;
        if (_window == 0 || !IsWindow(_window)) _window = FindWindowW(GameWindowClass, null);
        if (_window == 0 || !GetClientRect(_window, out area) || area.Right <= 0 || area.Bottom <= 0) return false;
        return ClientToScreen(_window, ref origin);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect area);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    private const uint KeyUp = 2;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private void OnEvent(GameEvent gameEvent)
    {
        if (gameEvent.ClassName != "Input" || gameEvent.FunctionName is not ("KeyPressed" or "KeyReleased")) return;
        string[] parts = gameEvent.Detail.Split('|');
        if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int key))
            _keys.Writer.TryWrite(new KeyPress(key, parts[1] == "1", gameEvent.FunctionName == "KeyReleased"));
    }
}
