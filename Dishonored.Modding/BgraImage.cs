using System.Buffers.Binary;
using System.IO.Compression;

namespace Dishonored.Modding;

/// <summary>An image as rows of pixels from the top, four bytes each: blue, green, red, alpha.</summary>
internal sealed record BgraImage(int Width, int Height, byte[] Pixels)
{
    private const int MaxSize = 4096;

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Reads a PNG with 8 bits per channel and no interlacing.</summary>
    /// <exception cref="InvalidDataException">The data is not a PNG, is damaged, or uses another format.</exception>
    public static BgraImage FromPng(ReadOnlySpan<byte> png)
    {
        if (!png.StartsWith(PngSignature)) throw new InvalidDataException("the image is not a PNG");
        try
        {
            return DecodePng(png[PngSignature.Length..]);
        }
        catch (Exception exception) when (exception is ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        {
            throw new InvalidDataException("the PNG is damaged", exception);
        }
    }

    /// <summary>Decodes the game's DXT5 (BC3) texture format. Both sizes must be multiples of 4.</summary>
    /// <exception cref="InvalidDataException">The size is not supported, or does not match the data.</exception>
    public static BgraImage FromDxt5(int width, int height, ReadOnlySpan<byte> data)
    {
        if (width is < 4 or > MaxSize || height is < 4 or > MaxSize || width % 4 != 0 || height % 4 != 0
            || data.Length != width * height)
            throw new InvalidDataException($"not a {width}x{height} DXT5 texture");

        var pixels = new byte[width * height * 4];
        Span<int> alphas = stackalloc int[8];
        Span<int> colors = stackalloc int[4 * 3];
        for (int blockY = 0; blockY < height; blockY += 4)
        {
            for (int blockX = 0; blockX < width; blockX += 4)
            {
                // Each 4x4 block holds two alphas, 3-bit alpha indexes, two colors and 2-bit color indexes.
                ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(data) >> 16;
                uint colorBits = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
                FillAlphas(alphas, data[0], data[1]);
                FillColors(colors, BinaryPrimitives.ReadUInt16LittleEndian(data[8..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(data[10..]));
                data = data[16..];

                for (int i = 0; i < 16; i++)
                {
                    int pixel = ((blockY + i / 4) * width + blockX + i % 4) * 4;
                    int color = (int)((colorBits >> (2 * i)) & 3) * 3;
                    for (int channel = 0; channel < 3; channel++) pixels[pixel + channel] = (byte)colors[color + channel];
                    pixels[pixel + 3] = (byte)alphas[(int)((alphaBits >> (3 * i)) & 7)];
                }
            }
        }
        return new BgraImage(width, height, pixels);
    }

    /// <summary>Scales the image to fit a square, centered, with transparent space around it if it is not square.</summary>
    public BgraImage FitSquare(int size)
    {
        double scale = Math.Max(Width, Height) / (double)size;  // source pixels per new pixel
        double left = (Width - size * scale) / 2;
        double top = (Height - size * scale) / 2;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                AverageArea(left + x * scale, top + y * scale, scale, pixels.AsSpan((y * size + x) * 4, 4));
        }
        return new BgraImage(size, size, pixels);
    }

    // Colors are weighted by alpha, so the hidden color of transparent pixels does not bleed into the edges.
    private void AverageArea(double left, double top, double size, Span<byte> result)
    {
        double blue = 0, green = 0, red = 0, alpha = 0;
        for (int y = Math.Max(0, (int)Math.Floor(top)); y < Math.Min(Height, top + size); y++)
        {
            double rowWeight = Math.Min(y + 1, top + size) - Math.Max(y, top);
            for (int x = Math.Max(0, (int)Math.Floor(left)); x < Math.Min(Width, left + size); x++)
            {
                int pixel = (y * Width + x) * 4;
                double weight = rowWeight * (Math.Min(x + 1, left + size) - Math.Max(x, left)) * Pixels[pixel + 3];
                blue += Pixels[pixel] * weight;
                green += Pixels[pixel + 1] * weight;
                red += Pixels[pixel + 2] * weight;
                alpha += weight;
            }
        }
        if (alpha <= 0) return;
        result[0] = ToByte(blue / alpha);
        result[1] = ToByte(green / alpha);
        result[2] = ToByte(red / alpha);
        result[3] = ToByte(alpha / (size * size));
    }

    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    private static void FillAlphas(Span<int> alphas, int first, int second)
    {
        alphas[0] = first;
        alphas[1] = second;
        int steps = first > second ? 7 : 5;
        for (int i = 1; i < steps; i++) alphas[i + 1] = ((steps - i) * first + i * second) / steps;
        if (steps == 7) return;
        alphas[6] = 0;
        alphas[7] = 255;
    }

    // Four colors of three channels each. The last two are blends of the first two.
    private static void FillColors(Span<int> colors, int first, int second)
    {
        ReadOnlySpan<int> packed = [first, second];
        for (int i = 0; i < 2; i++)
        {
            int blue = packed[i] & 31, green = (packed[i] >> 5) & 63, red = packed[i] >> 11;
            colors[i * 3] = (blue << 3) | (blue >> 2);
            colors[i * 3 + 1] = (green << 2) | (green >> 4);
            colors[i * 3 + 2] = (red << 3) | (red >> 2);
        }
        for (int channel = 0; channel < 3; channel++)
        {
            colors[6 + channel] = (2 * colors[channel] + colors[3 + channel]) / 3;
            colors[9 + channel] = (colors[channel] + 2 * colors[3 + channel]) / 3;
        }
    }

    private static BgraImage DecodePng(ReadOnlySpan<byte> chunks)
    {
        int width = 0, height = 0, colorType = -1;
        ReadOnlySpan<byte> palette = [], transparency = [];
        using var compressed = new MemoryStream();
        while (true)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(chunks);
            ReadOnlySpan<byte> type = chunks[4..8];
            ReadOnlySpan<byte> body = chunks.Slice(8, length);
            if (type.SequenceEqual("IEND"u8)) break;
            if (type.SequenceEqual("IHDR"u8))
            {
                width = BinaryPrimitives.ReadInt32BigEndian(body);
                height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                colorType = body[9];
                if (width is < 1 or > MaxSize || height is < 1 or > MaxSize)
                    throw new InvalidDataException($"the PNG must be at most {MaxSize} pixels wide and high");
                if (body[8] != 8 || body[12] != 0)
                    throw new InvalidDataException("the PNG must have 8 bits per channel and no interlacing");
            }
            else if (type.SequenceEqual("PLTE"u8)) palette = body;
            else if (type.SequenceEqual("tRNS"u8)) transparency = body;
            else if (type.SequenceEqual("IDAT"u8)) compressed.Write(body);
            chunks = chunks[(12 + length)..];  // length, type, body and checksum
        }

        int channels = colorType switch
        {
            0 or 3 => 1,  // gray, or palette
            4 => 2,       // gray and alpha
            2 => 3,       // red, green and blue
            6 => 4,       // red, green, blue and alpha
            _ => throw new InvalidDataException("the PNG has no valid header"),
        };
        if (colorType is 0 or 2 && transparency.Length > 0)
            throw new InvalidDataException("a PNG with one transparent color is not supported, use an alpha channel");

        compressed.Position = 0;
        byte[] data = Unfilter(compressed, width * channels, height, channels);
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            ReadOnlySpan<byte> source = data.AsSpan(i * channels, channels);
            Span<byte> target = pixels.AsSpan(i * 4, 4);
            switch (colorType)
            {
                case 0 or 4:
                    target[..3].Fill(source[0]);
                    target[3] = colorType == 4 ? source[1] : (byte)255;
                    break;
                case 3:
                    ReadOnlySpan<byte> color = palette.Slice(source[0] * 3, 3);
                    (target[0], target[1], target[2]) = (color[2], color[1], color[0]);
                    target[3] = source[0] < transparency.Length ? transparency[source[0]] : (byte)255;
                    break;
                default:
                    (target[0], target[1], target[2]) = (source[2], source[1], source[0]);
                    target[3] = colorType == 6 ? source[3] : (byte)255;
                    break;
            }
        }
        return new BgraImage(width, height, pixels);
    }

    // Each row starts with a filter type, and its bytes are stored as differences from their neighbors.
    private static byte[] Unfilter(Stream compressed, int rowBytes, int rows, int channels)
    {
        using var stream = new ZLibStream(compressed, CompressionMode.Decompress);
        var data = new byte[rowBytes * rows];
        for (int start = 0; start < data.Length; start += rowBytes)
        {
            int filter = stream.ReadByte();
            stream.ReadExactly(data, start, rowBytes);
            for (int i = start; i < start + rowBytes; i++)
            {
                bool hasLeft = i - start >= channels;
                int left = hasLeft ? data[i - channels] : 0;
                int above = start > 0 ? data[i - rowBytes] : 0;
                int corner = hasLeft && start > 0 ? data[i - rowBytes - channels] : 0;
                int predicted = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => above,
                    3 => (left + above) / 2,
                    4 => Paeth(left, above, corner),
                    _ => throw new InvalidDataException("the PNG is damaged"),
                };
                data[i] = unchecked((byte)(data[i] + predicted));
            }
        }
        return data;
    }

    // The neighbor closest to left + above - corner, as the PNG format defines it.
    private static int Paeth(int left, int above, int corner)
    {
        int estimate = left + above - corner;
        int toLeft = Math.Abs(estimate - left), toAbove = Math.Abs(estimate - above), toCorner = Math.Abs(estimate - corner);
        if (toLeft <= toAbove && toLeft <= toCorner) return left;
        return toAbove <= toCorner ? above : corner;
    }
}
