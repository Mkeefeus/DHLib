using System.Buffers.Binary;
using System.Text;

namespace Dishonored.Modding;

/// <summary>
/// Reads textures from one of the game's package files (.upk). Compressed packages, which most of them are, are not
/// supported.
/// </summary>
internal sealed class GamePackage
{
    private const uint Signature = 0x9E2A83C1;
    private const int SupportedVersion = 801;

    private readonly byte[] _data;
    private readonly string[] _names;
    private readonly string[] _importNames;
    private readonly List<Export> _exports = [];
    private int _position;

    private GamePackage(byte[] data)
    {
        _data = data;
        if (unchecked((uint)ReadInt32()) != Signature || (ReadInt32() & 0xFFFF) != SupportedVersion)
            throw new InvalidDataException("not a package of this game");
        Skip(4);       // header size
        ReadString();  // folder
        Skip(4);       // flags
        int nameCount = ReadInt32(), nameOffset = ReadInt32();
        int exportCount = ReadInt32(), exportOffset = ReadInt32();
        int importCount = ReadInt32(), importOffset = ReadInt32();
        Skip(5 * 4 + 16);  // the offsets and counts of other tables, and the package's GUID
        int generations = ReadInt32();
        Skip(checked(generations * 12) + 2 * 4);  // generations, and the engine and cooker versions
        if (ReadInt32() != 0) throw new InvalidDataException("compressed packages are not supported");

        _position = nameOffset;
        _names = new string[nameCount];
        for (int i = 0; i < nameCount; i++)
        {
            _names[i] = ReadString();
            Skip(8);  // flags
        }

        _position = importOffset;
        _importNames = new string[importCount];
        for (int i = 0; i < importCount; i++)
        {
            Skip(8 + 8 + 4);  // class package, class and outer
            _importNames[i] = ReadName();
        }

        _position = exportOffset;
        for (int i = 0; i < exportCount; i++)
        {
            int classIndex = ReadInt32();
            Skip(4 + 4);  // super and outer
            string name = ReadName();
            Skip(4 + 8 + 4);  // archetype, flags and size
            int offset = ReadInt32();
            Skip(4);  // export flags
            int netObjects = ReadInt32();
            Skip(checked(netObjects * 4) + 16 + 4);  // net object counts, GUID and package flags
            _exports.Add(new Export(name, classIndex, offset));
        }
    }

    /// <summary>Reads a package file.</summary>
    /// <exception cref="IOException">The file could not be opened.</exception>
    /// <exception cref="InvalidDataException">The file is damaged, compressed, or of another game version.</exception>
    public static GamePackage Read(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        return Guard(path, () => new GamePackage(data));
    }

    /// <summary>Reads the largest size of a DXT5 texture that is stored in the package itself.</summary>
    /// <exception cref="InvalidDataException">The texture is missing, damaged, or stored another way.</exception>
    public BgraImage ReadTexture(string name) => Guard(name, () =>
    {
        Export export = _exports.FirstOrDefault(entry => entry.Name == name && IsTexture(entry))
            ?? throw new InvalidDataException("there is no such texture");

        _position = export.Offset + 4;  // past the net index
        if (ReadFormat() != "PF_DXT5") throw new InvalidDataException("the texture is not DXT5");
        ReadBulkData();  // source art, which is empty in the released game
        if (ReadInt32() < 1) throw new InvalidDataException("the texture has no pixels");
        ReadOnlySpan<byte> pixels = ReadBulkData();
        int width = ReadInt32(), height = ReadInt32();
        return BgraImage.FromDxt5(width, height, pixels);
    });

    // A negative class index is an import, where -1 is the first one.
    private bool IsTexture(Export export) =>
        export.ClassIndex < 0 && _importNames[-export.ClassIndex - 1] == "Texture2D";

    // Reads past all of the texture's properties, so the position ends at the data after them.
    private string? ReadFormat()
    {
        string? format = null;
        for (string property = ReadName(); property != "None"; property = ReadName())
        {
            string type = ReadName();
            int size = ReadInt32();
            Skip(4);  // array index
            if (type is "StructProperty" or "ByteProperty") Skip(8);  // the struct's or enum's name
            if (type == "BoolProperty") size = 1;  // the stored size is 0, but the value is one byte
            int end = checked(_position + size);
            if (property == "Format" && size == 8) format = ReadName();
            _position = end;
        }
        return format;
    }

    private ReadOnlySpan<byte> ReadBulkData()
    {
        if (ReadInt32() != 0) throw new InvalidDataException("the texture is compressed or stored in another file");
        Skip(4);  // element count
        int size = ReadInt32();
        Skip(4);  // offset in the file
        ReadOnlySpan<byte> bytes = _data.AsSpan(_position, size);
        Skip(size);
        return bytes;
    }

    private int ReadInt32()
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_position));
        Skip(4);
        return value;
    }

    // An index into the name table and a number, where 0 means no suffix and N means a suffix of N - 1.
    private string ReadName()
    {
        string text = _names[ReadInt32()];
        int number = ReadInt32();
        return number == 0 ? text : $"{text}_{number - 1}";
    }

    // The length includes the terminating null. A negative one counts UTF-16 characters.
    private string ReadString()
    {
        int length = ReadInt32();
        int size = checked(length < 0 ? length * -2 : length);
        Encoding encoding = length < 0 ? Encoding.Unicode : Encoding.Latin1;
        string text = encoding.GetString(_data, _position, size).TrimEnd('\0');
        Skip(size);
        return text;
    }

    private void Skip(int bytes) => _position = checked(_position + bytes);

    // Damaged data shows up as positions, sizes or indexes outside the file.
    private static T Guard<T>(string subject, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException
            or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException($"could not read {subject}: {exception.Message}", exception);
        }
    }

    private sealed record Export(string Name, int ClassIndex, int Offset);
}
