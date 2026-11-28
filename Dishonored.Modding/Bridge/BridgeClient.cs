using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Threading.Channels;

namespace Dishonored.Modding.Bridge;

/// <summary>
/// A connection to the native bridge inside the game. Safe to use from several tasks at once.
/// </summary>
public sealed class BridgeClient : IAsyncDisposable
{
    private const string PipeName = "DishonoredBridge";
    private const int MaxBufferedEvents = 4096;

    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<IReadOnlyList<BridgeResult>>> _pending = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Channel<GameEvent> _events = Channel.CreateBounded<GameEvent>(
        new BoundedChannelOptions(MaxBufferedEvents) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = false });
    private Task _readLoop = Task.CompletedTask;
    private int _nextRequestId;

    private BridgeClient(NamedPipeClientStream pipe, BridgeInfo info)
    {
        _pipe = pipe;
        Info = info;
    }

    /// <summary>What the bridge reported when connecting.</summary>
    public BridgeInfo Info { get; }

    /// <summary>Script events from active watches. See <c>events.watch</c> in the protocol document.</summary>
    public ChannelReader<GameEvent> Events => _events.Reader;

    /// <summary>Connects to the bridge and performs the version handshake.</summary>
    /// <param name="timeout">How long to wait for the pipe. Defaults to 5 seconds.</param>
    /// <param name="cancellation">Cancels the attempt.</param>
    /// <exception cref="BridgeException">The bridge is not running or speaks another protocol version.</exception>
    public static async Task<BridgeClient> ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(timeout ?? TimeSpan.FromSeconds(5), cancellation);
            await pipe.WriteAsync(ProtocolCodec.EncodeFrame(FrameType.Hello, 0, ProtocolCodec.EncodeHello()), cancellation);
            await pipe.FlushAsync(cancellation);

            Frame reply = await ProtocolCodec.ReadFrameAsync(pipe, cancellation);
            if (reply.Type == FrameType.Error) throw new BridgeException(ProtocolCodec.DecodeError(reply.Body));
            if (reply.Type != FrameType.HelloReply) throw new BridgeException($"unexpected handshake frame {reply.Type}");

            var client = new BridgeClient(pipe, ProtocolCodec.DecodeHelloReply(reply.Body));
            client._readLoop = Task.Run(client.ReadLoopAsync, CancellationToken.None);
            return client;
        }
        catch (TimeoutException)
        {
            await pipe.DisposeAsync();
            throw new BridgeException("the bridge is not running (is the game open and the DLL injected?)");
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs one command.</summary>
    /// <param name="name">Command name.</param>
    /// <param name="arguments">Command arguments.</param>
    public async Task<BridgeResult> RunAsync(string name, params string[] arguments)
    {
        var results = await RunBatchAsync([new BridgeCommand(name, arguments)]);
        return results[0];
    }

    /// <summary>
    /// Runs commands in one game frame, in order. Results are in the same order as the commands.
    /// </summary>
    /// <param name="commands">The commands to run.</param>
    /// <param name="stopOnError">After a failure, skip the remaining commands.</param>
    /// <param name="cancellation">Stops waiting. The commands may still run.</param>
    public async Task<IReadOnlyList<BridgeResult>> RunBatchAsync(
        IReadOnlyList<BridgeCommand> commands, bool stopOnError = false, CancellationToken cancellation = default)
    {
        if (commands.Count == 0) return [];
        uint requestId = (uint)Interlocked.Increment(ref _nextRequestId);
        var completion = new TaskCompletionSource<IReadOnlyList<BridgeResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = completion;

        try
        {
            byte[] frame = ProtocolCodec.EncodeFrame(FrameType.Request, requestId, ProtocolCodec.EncodeRequest(commands, stopOnError));
            await _writeLock.WaitAsync(cancellation);
            try
            {
                await _pipe.WriteAsync(frame, cancellation);
                await _pipe.FlushAsync(cancellation);
            }
            finally
            {
                _writeLock.Release();
            }
            return await completion.Task.WaitAsync(cancellation);
        }
        catch (IOException exception)
        {
            throw new BridgeException($"connection lost: {exception.Message}");
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    /// <summary>Closes the connection.</summary>
    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        await _pipe.DisposeAsync();
        try
        {
            await _readLoop;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Expected while closing.
        }
        _writeLock.Dispose();
        _shutdown.Dispose();
    }

    private async Task ReadLoopAsync()
    {
        Exception failure = new BridgeException("connection closed");
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                Frame frame = await ProtocolCodec.ReadFrameAsync(_pipe, _shutdown.Token);
                switch (frame.Type)
                {
                    case FrameType.Response:
                        if (_pending.TryRemove(frame.RequestId, out var completion))
                            completion.TrySetResult(ProtocolCodec.DecodeResponse(frame.Body));
                        break;
                    case FrameType.Event:
                        _events.Writer.TryWrite(ProtocolCodec.DecodeEvent(frame.Body));
                        break;
                    case FrameType.Error:
                        throw new BridgeException(ProtocolCodec.DecodeError(frame.Body));
                }
            }
        }
        catch (EndOfStreamException)
        {
            // The bridge closed the pipe.
        }
        catch (Exception exception) when (exception is BridgeException or IOException)
        {
            failure = exception is BridgeException ? exception : new BridgeException($"connection lost: {exception.Message}");
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // Closing.
        }
        finally
        {
            _events.Writer.TryComplete();
            foreach (var pending in _pending.Values) pending.TrySetException(failure);
        }
    }
}
