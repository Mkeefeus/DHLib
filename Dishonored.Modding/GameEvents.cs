using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Dishonored.Modding.Bridge;

namespace Dishonored.Modding;

/// <summary>A position in the game world.</summary>
/// <param name="X">X coordinate.</param>
/// <param name="Y">Y coordinate.</param>
/// <param name="Z">Z coordinate.</param>
public readonly record struct WorldPosition(float X, float Y, float Z);

/// <summary>The player took a pickup.</summary>
/// <param name="Pickup">The actor. A script-spawned pickup gets a new name on every load, so use its tweak and position to
/// identify it.</param>
/// <param name="ClassName">The actor's class.</param>
/// <param name="Tweak">The pickup's tweak path, if it has one.</param>
/// <param name="Position">Where the pickup was.</param>
/// <param name="WasRedirected">True if the pickup was marked, so it showed a display item and granted nothing.</param>
public sealed record PickupCollected(PickupId Pickup, string ClassName, string? Tweak, WorldPosition? Position, bool WasRedirected);

/// <summary>Typed events pushed from the game, so nothing has to poll for them.</summary>
public sealed partial class GameEvents
{
    private const string Collected = "PickupCollected";
    private const string Redirected = "PickupRedirected";
    private const int MaxBuffered = 4096;

    // Each class has its own "give" function, so each is hooked.
    internal static readonly string[] PickupClasses =
    [
        "DisWhaleBoneCharm", "DisStatPickup", "DisKey_Base", "DisElixirMana", "DisElixirHealth", "DisAbstractItemPickup",
        "DisAbstractItemPickupNote", "DisAbstractItemPickupAudioLog", "DisGenericPickup", "DishonoredInventoryPickup",
    ];

    private readonly BridgeClient _bridge;
    private readonly Channel<PickupCollected> _pickups = Channel.CreateBounded<PickupCollected>(
        new BoundedChannelOptions(MaxBuffered) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private Task? _pump;

    private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the connection to the game ends, for example because the game closed. Only after <see cref="StartAsync"/>.</summary>
    public Task Disconnected => _disconnected.Task;

    /// <summary>
    /// Raised when the bridge reports that events were lost because the client was too slow. The argument is how many.
    /// Lost pickup events mean missed checks, so a client that cares should resynchronize when this happens.
    /// </summary>
    public event Action<uint>? EventsDropped;

    /// <summary>
    /// Raised for every watched script event that is not a pickup. Watch more with <c>events.watch</c> on the raw bridge.
    /// Handlers must be quick.
    /// </summary>
    public event Action<GameEvent>? ScriptEvent;

    /// <summary>Raised when the player takes a pickup, as well as being queued on <see cref="Pickups"/>. Handlers must be quick.</summary>
    public event Action<PickupCollected>? PickupTaken;

    internal GameEvents(BridgeClient bridge) => _bridge = bridge;

    /// <summary>
    /// Pickups the player has taken, in order. Unlike watching for destroyed actors, this does not fire when a script
    /// removes a pickup or a save load restores a level. It does not fire for notes that stay in the world: reading one raises the bridge's raw
    /// <c>PickupUsed</c> event (detail ending <c>|given=0</c>) on <see cref="ScriptEvent"/> instead.
    /// </summary>
    public ChannelReader<PickupCollected> Pickups => _pickups.Reader;

    /// <summary>Starts delivering events. Safe to call more than once. The hooks survive save loads.</summary>
    /// <remarks>After this, <see cref="BridgeClient.Events"/> is consumed here and should not be read directly.</remarks>
    public async Task StartAsync()
    {
        await _startLock.WaitAsync();
        try
        {
            if (_pump is not null) return;
            (await _bridge.RunAsync("pickup.hook", PickupClasses)).RequireOk();
            _pump = Task.Run(PumpAsync);
        }
        finally
        {
            _startLock.Release();
        }
    }

    private async Task PumpAsync()
    {
        await foreach (GameEvent gameEvent in _bridge.Events.ReadAllAsync())
        {
            if (gameEvent.DroppedBefore > 0) EventsDropped?.Invoke(gameEvent.DroppedBefore);
            if (gameEvent.FunctionName is Collected or Redirected && Parse(gameEvent) is { } pickup)
            {
                _pickups.Writer.TryWrite(pickup);
                PickupTaken?.Invoke(pickup);
            }
            else
            {
                ScriptEvent?.Invoke(gameEvent);
            }
        }
        _pickups.Writer.TryComplete();
        _disconnected.TrySetResult();
    }

    /// <summary>Reports a pickup the bridge could not see being taken, such as a letter the game removes after it is read.</summary>
    internal void ReportCollected(PickupCollected pickup)
    {
        _pickups.Writer.TryWrite(pickup);
        PickupTaken?.Invoke(pickup);
    }

    internal static PickupCollected? Parse(GameEvent gameEvent)
    {
        // A script-spawned pickup lives in the persistent level, so its path is shorter than a placed one's only by package.
        Match path = ActorPathPattern().Match(gameEvent.ObjectPath);
        if (!path.Success) return null;

        string[] detail = gameEvent.Detail.Split('|');  // tweak|(X=..,Y=..,Z=..)
        string? tweak = detail[0] is "" or "None" ? null : detail[0];
        WorldPosition? position = null;
        if (detail.Length > 1 && PositionPattern().Match(detail[1]) is { Success: true } p)
            position = new WorldPosition(Float(p, "x"), Float(p, "y"), Float(p, "z"));

        return new PickupCollected(new PickupId(path.Groups[1].Value, path.Groups[2].Value), gameEvent.ClassName, tweak, position,
            gameEvent.FunctionName == Redirected);
    }

    private static float Float(Match match, string group) => float.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(\w+)\.TheWorld:PersistentLevel\.(\w+)$")]
    private static partial Regex ActorPathPattern();

    [GeneratedRegex(@"X=(?<x>[-\d.e+]+),Y=(?<y>[-\d.e+]+),Z=(?<z>[-\d.e+]+)")]
    private static partial Regex PositionPattern();
}
