// JPEG XR pictures (.wdp, .jxr, .hdp; also called HD Photo and Windows Media Photo), as XPS documents use
// them. The container is read after ITU-T T.832, Annex A; the codestream in the files next to this one.

using System.Buffers.Binary;
using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

/// <summary>A decoded picture: 8 bit sRGB, three bytes a pixel, with its straight alpha beside it.</summary>
internal sealed record JpegXrPicture(int Width, int Height, double XDpi, double YDpi, byte[] Rgb, byte[]? Alpha);

/// <summary>Decodes JPEG XR pictures. This is the only class of the folder others need.</summary>
internal static class JpegXrDecoder
{
    /// <summary>The largest picture that is read, the same as for PNG.</summary>
    public const long MaxPixels = 400_000_000;

    /// <summary>Whether the data starts as a JPEG XR file does.</summary>
    public static bool IsJpegXr(ReadOnlySpan<byte> data) =>
        data.Length > 4 && data[0] == (byte)'I' && data[1] == (byte)'I' && data[2] == 0xBC && data[3] <= 1;

    /// <summary>Decodes a file.</summary>
    /// <exception cref="HostErrorException">The data is damaged, or too large.</exception>
    public static JpegXrPicture Decode(byte[] data)
    {
        var file = JpegXrContainer.Read(data);
        // The bit readers look ahead.
        var padded = new byte[data.Length + JpegXrBitReader.Padding];
        data.CopyTo(padded, 0);
        var header = JpegXrHeader.Read(padded, file.Image);
        var target = new JpegXrTarget(header.Width, header.Height, file.Orientation);
        long pixels = (long)header.Width * header.Height;
        Guard.Charge(pixels * 3, "JPEG XR picture");

        byte[]? alpha = null;
        bool hasAlpha = file.HasAlpha ?? (header.Alpha is not null || file.Alpha is not null);
        if (hasAlpha && file.Alpha is { } start)
        {
            // The alpha channel is a gray picture of its own.
            var alphaHeader = JpegXrHeader.Read(padded, start);
            if (alphaHeader.Width != header.Width || alphaHeader.Height != header.Height || alphaHeader.Primary.Channels != 1)
                throw JpegXrBitReader.Damaged("the alpha picture does not fit the picture");
            alpha = new byte[pixels];
            var pixelsOfAlpha = new JpegXrDisplay(alphaHeader, false);
            JpegXrCodestream.Decode(padded, alphaHeader, (y, line) => pixelsOfAlpha.WriteAlpha(line[0], alpha, target, y));
        }

        var rgb = new byte[pixels * 3];
        var display = new JpegXrDisplay(header, file.Premultiplied ?? header.Premultiplied);
        bool interleaved = hasAlpha && alpha is null && header.Alpha is not null;
        if (interleaved)
            alpha = new byte[pixels];
        JpegXrCodestream.Decode(padded, header, (y, line) =>
        {
            if (interleaved)
                display.WriteAlpha(line[^1], alpha!, target, y);
            display.WriteColor(line, rgb, alpha, target, y);
        });
        return new JpegXrPicture(target.Width, target.Height, target.Rotated ? file.YDpi : file.XDpi, target.Rotated ? file.XDpi : file.YDpi, rgb, alpha);
    }

    /// <summary>Hands over the lines of the picture, or of its alpha picture, as the pixel format of the file
    /// has them, for the tests.</summary>
    public static JpegXrHeader DecodeLines(byte[] data, bool alpha, JpegXrLine line)
    {
        var file = JpegXrContainer.Read(data);
        var padded = new byte[data.Length + JpegXrBitReader.Padding];
        data.CopyTo(padded, 0);
        var header = JpegXrHeader.Read(padded, alpha ? file.Alpha ?? 0 : file.Image);
        JpegXrCodestream.Decode(padded, header, line);
        return header;
    }
}

/// <summary>Where the pixels of a picture go when it is turned or mirrored.</summary>
internal readonly struct JpegXrTarget
{
    private readonly int _origin, _right, _down;

    public readonly int Width, Height;
    public readonly bool Rotated;

    /// <param name="width">The width of the picture as it is coded.</param>
    /// <param name="height">The height of the picture as it is coded.</param>
    /// <param name="orientation">Annex A.7.8: a quarter turn clockwise (4), then mirrored from left to
    /// right (2) and from top to bottom (1).</param>
    public JpegXrTarget(int width, int height, int orientation)
    {
        Rotated = (orientation & 4) != 0;
        (Width, Height) = Rotated ? (height, width) : (width, height);
        bool mirrored = (orientation & 2) != 0, flipped = (orientation & 1) != 0;
        if (Rotated)
        {
            // A line becomes a column, the first line the last column.
            _right = flipped ? -Width : Width;
            _down = mirrored ? 1 : -1;
            _origin = (mirrored ? 0 : Width - 1) + (flipped ? (Height - 1) * Width : 0);
        }
        else
        {
            _right = mirrored ? -1 : 1;
            _down = flipped ? -Width : Width;
            _origin = (mirrored ? Width - 1 : 0) + (flipped ? (Height - 1) * Width : 0);
        }
    }

    /// <summary>The first pixel of a line, and the way to the next one.</summary>
    public (int Start, int Step) Line(int y) => (_origin + y * _down, _right);
}

/// <summary>The tags of a JPEG XR file (Annex A).</summary>
internal sealed class JpegXrContainer
{
    public long Image;

    /// <summary>The start of the alpha picture, when there is one.</summary>
    public long? Alpha;
    public int Orientation;
    public double XDpi = 96.0, YDpi = 96.0;

    /// <summary>What the pixel format says of alpha; null when it is not a known one.</summary>
    public bool? HasAlpha, Premultiplied;

    public static JpegXrContainer Read(byte[] data)
    {
        if (!JpegXrDecoder.IsJpegXr(data) || data.Length < 10)
            throw Py.ValueError("invalid JPEG XR signature");
        var file = new JpegXrContainer();
        long directory = U32(data, 4);
        if (directory < 8 || directory + 2 > data.Length)
            throw JpegXrBitReader.Damaged("no directory");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)directory));
        if (count == 0 || directory + 2 + 12L * count > data.Length)
            throw JpegXrBitReader.Damaged("the directory is cut off");
        uint alpha = 0, alphaLength = 0;
        for (int i = 0; i < count; i++)
        {
            int entry = (int)directory + 2 + 12 * i;
            int type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(entry + 2));
            // A byte or a short stands in front of a field of four bytes.
            uint value = type switch { 1 or 7 => data[entry + 8], 3 => (uint)(data[entry + 8] | (data[entry + 9] << 8)), _ => U32(data, entry + 8) };
            switch (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(entry)))
            {
                case 0xBC01 when value + 16L <= data.Length:
                    file.SetPixelFormat(data.AsSpan((int)value, 16));
                    break;
                case 0xBC02 when value < 8:
                    file.Orientation = (int)value;
                    break;
                case 0xBC82:
                    file.XDpi = Resolution(value);
                    break;
                case 0xBC83:
                    file.YDpi = Resolution(value);
                    break;
                case 0xBCC0:
                    file.Image = value;
                    break;
                case 0xBCC2:
                    alpha = value;
                    break;
                case 0xBCC3:
                    alphaLength = value;
                    break;
            }
        }
        if (file.Image == 0)
            throw JpegXrBitReader.Damaged("no picture in the directory");
        if (alpha != 0 && alphaLength != 0)
            file.Alpha = alpha;
        return file;
    }

    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    private static double Resolution(uint bits)
    {
        float value = BitConverter.UInt32BitsToSingle(bits);
        return value is >= 1e-3f and <= 1e6f ? value : 96.0;
    }

    // 6FDDC324-4E03-4BFE-B185-3D77768DC9xx, and three later ones of another form (A.7.18).
    private void SetPixelFormat(ReadOnlySpan<byte> guid)
    {
        ReadOnlySpan<byte> family = [0x24, 0xC3, 0xDD, 0x6F, 0x03, 0x4E, 0xFE, 0x4B, 0xB1, 0x85, 0x3D, 0x77, 0x76, 0x8D, 0xC9];
        if (guid.StartsWith(family))
        {
            int format = guid[15];
            Premultiplied = format is 0x10 or 0x17 or 0x1A;
            HasAlpha = Premultiplied.Value || format is 0x0F or 0x16 or 0x19 or 0x1D or 0x1E or 0x2C or 0x2D or (>= 0x2E and <= 0x3A);
            return;
        }
        switch (BinaryPrimitives.ReadUInt32LittleEndian(guid))
        {
            case 0xF5C7AD2D:
                (HasAlpha, Premultiplied) = (true, false);
                break;
            case 0x3CC4A650:
                (HasAlpha, Premultiplied) = (true, true);
                break;
            case 0xD98C6B95 or 0xE3FED78F:
                (HasAlpha, Premultiplied) = (false, false);
                break;
        }
    }
}
