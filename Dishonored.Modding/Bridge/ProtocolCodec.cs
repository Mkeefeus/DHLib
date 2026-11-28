using System.Buffers.Binary;
using System.Text;

namespace Dishonored.Modding.Bridge;

/// <summary>Frame types. The format is documented in docs/protocol.md.</summary>
internal enum FrameType : byte
{
    Hello = 1,
    HelloReply = 2,
    Request = 3,
    Response = 4,
    Event = 5,
    Error = 6,
}

internal readonly record struct Frame(FrameType Type, uint RequestId, byte[] Body);

/// <summary>Encodes and decodes protocol frames.</summary>
internal static class ProtocolCodec
{
    public const uint Version = 1;
    public const int MaxFrameBytes = 16 * 1024 * 1024;
    private const int FrameHeaderBytes = 5;  // type + requestId
    private const byte FlagStopOnError = 0x01;

    public static byte[] EncodeFrame(FrameType type, uint requestId, ReadOnlySpan<byte> body)
    {
        var frame = new byte[4 + FrameHeaderBytes + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)(FrameHeaderBytes + body.Length));
        frame[4] = (byte)type;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(5), requestId);
        body.CopyTo(frame.AsSpan(4 + FrameHeaderBytes));
        return frame;
    }

    public static async Task<Frame> ReadFrameAsync(Stream stream, CancellationToken cancellation)
    {
        var lengthBytes = new byte[4];
        await stream.ReadExactlyAsync(lengthBytes, cancellation);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(lengthBytes);
        if (length < FrameHeaderBytes || length > MaxFrameBytes)
            throw new BridgeException($"invalid frame length {length}");

        var data = new byte[length];
        await stream.ReadExactlyAsync(data, cancellation);
        uint requestId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1));
        return new Frame((FrameType)data[0], requestId, data[FrameHeaderBytes..]);
    }

    public static byte[] EncodeHello()
    {
        var body = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(body, Version);
        return body;
    }

    public static byte[] EncodeRequest(IReadOnlyList<BridgeCommand> commands, bool stopOnError)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);  // BinaryWriter is little-endian
        writer.Write(stopOnError ? FlagStopOnError : (byte)0);
        writer.Write((uint)commands.Count);
        foreach (var command in commands)
        {
            writer.Write((uint)(command.Arguments.Length + 1));
            WriteString(writer, command.Name);
            foreach (var argument in command.Arguments) WriteString(writer, argument);
        }
        writer.Flush();
        return stream.ToArray();
    }

    public static BridgeInfo DecodeHelloReply(byte[] body)
    {
        var reader = new BodyReader(body);
        uint version = reader.U32();
        string build = reader.String();
        string flavor = reader.String();
        return new BridgeInfo(version, build, flavor, reader.U8() != 0);
    }

    public static IReadOnlyList<BridgeResult> DecodeResponse(byte[] body)
    {
        var reader = new BodyReader(body);
        uint count = reader.U32();
        var results = new List<BridgeResult>((int)Math.Min(count, 4096));
        for (uint i = 0; i < count; i++)
        {
            var status = (BridgeStatus)reader.U8();
            results.Add(new BridgeResult(status, reader.String()));
        }
        return results;
    }

    public static GameEvent DecodeEvent(byte[] body)
    {
        var reader = new BodyReader(body);
        uint dropped = reader.U32();
        string className = reader.String();
        string objectPath = reader.String();
        string functionName = reader.String();
        return new GameEvent(dropped, className, objectPath, functionName, reader.String());
    }

    public static string DecodeError(byte[] body) => new BodyReader(body).String();

    private static void WriteString(BinaryWriter writer, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        writer.Write((uint)bytes.Length);
        writer.Write(bytes);
    }

    private sealed class BodyReader(byte[] bytes)
    {
        private int _position;

        public byte U8()
        {
            Require(1);
            return bytes[_position++];
        }

        public uint U32()
        {
            Require(4);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(_position));
            _position += 4;
            return value;
        }

        public string String()
        {
            uint length = U32();
            if (length > int.MaxValue) throw new BridgeException("truncated frame");
            Require((int)length);
            string text = Encoding.UTF8.GetString(bytes, _position, (int)length);
            _position += (int)length;
            return text;
        }

        private void Require(int count)
        {
            if (count > bytes.Length - _position) throw new BridgeException("truncated frame");
        }
    }
}
