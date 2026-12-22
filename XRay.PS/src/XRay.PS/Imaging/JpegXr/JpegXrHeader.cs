// The headers of a JPEG XR codestream: ITU-T T.832, 8.3 (IMAGE_HEADER) and 8.4 (IMAGE_PLANE_HEADER), and the
// index table (8.5). Ported from jxrlib 1.2, image/decode/strdec.c, whose licence is next to this file.

using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

internal enum JpegXrColor
{
    Gray = 0,
    Yuv420 = 1,
    Yuv422 = 2,
    Yuv444 = 3,
    Cmyk = 4,
    Channels = 6,

    // Of the picture only, never of a plane.
    Rgb = 7,
    Rgbe = 8,
}

internal enum JpegXrDepth
{
    BlackWhite = 0,
    U8 = 1,
    U16 = 2,
    S16 = 3,
    F16 = 4,
    U32 = 5,
    S32 = 6,
    F32 = 7,
    Rgb555 = 8,
    Rgb101010 = 9,
    Rgb565 = 10,
    WhiteBlack = 15,
}

/// <summary>What a tile needs to undo the quantisation of its three bands. The low-pass and high-pass
/// bands may have several sets, one of which every macroblock names.</summary>
internal sealed class JpegXrQuantizers
{
    public int[]? Dc;
    public int[][]? Lowpass;
    public int[][]? Highpass;
    public int LowpassBits;
    public int HighpassBits;

    public JpegXrQuantizers Copy() => (JpegXrQuantizers)MemberwiseClone();
}

/// <summary>One image plane: the picture itself, or its alpha channel.</summary>
internal sealed class JpegXrPlaneHeader
{
    public JpegXrColor Color;
    public bool Scaled;

    /// <summary>3 all bands, 2 no flexbits, 1 no high-pass, 0 DC only.</summary>
    public int Bands;
    public int Channels;

    /// <summary>The shift of a 16 or 32 bit sample, or the mantissa length of a float.</summary>
    public int Shift;
    public int ExponentBias;

    /// <summary>What applies to all tiles; a band that is null here has its quantisers in the tile headers.</summary>
    public readonly JpegXrQuantizers Quantizers = new();

    public bool Subsampled => Color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422;

    public static JpegXrPlaneHeader Read(JpegXrBitReader reader, JpegXrDepth depth)
    {
        var plane = new JpegXrPlaneHeader
        {
            Color = (JpegXrColor)reader.Read(3),
            Scaled = reader.Bit(),
            Bands = 3 - reader.Read(4),
        };
        if (plane.Bands < 0)
            throw JpegXrBitReader.Damaged("unknown bands");
        switch (plane.Color)
        {
            case JpegXrColor.Gray:
                plane.Channels = 1;
                break;
            case JpegXrColor.Yuv420:
            case JpegXrColor.Yuv422:
            case JpegXrColor.Yuv444:
                // Where the chroma samples are, which drawing does not need.
                plane.Channels = 3;
                reader.Skip(8);
                break;
            case JpegXrColor.Cmyk:
                plane.Channels = 4;
                break;
            case JpegXrColor.Channels:
                plane.Channels = reader.Read(4) + 1;
                reader.Skip(4);
                break;
            default:
                throw JpegXrBitReader.Damaged("unknown internal color format");
        }
        if (depth is JpegXrDepth.U16 or JpegXrDepth.S16 or JpegXrDepth.U32 or JpegXrDepth.S32)
        {
            plane.Shift = reader.Read(8);
        }
        else if (depth == JpegXrDepth.F32)
        {
            plane.Shift = reader.Read(8);
            plane.ExponentBias = (sbyte)reader.Read(8);
        }
        if (plane.Shift > (depth is JpegXrDepth.U16 or JpegXrDepth.S16 ? 15 : depth == JpegXrDepth.F32 ? 23 : 31))
            throw JpegXrBitReader.Damaged("the sample shift is out of range");

        var quantizers = plane.Quantizers;
        if (reader.Bit())
            quantizers.Dc = plane.ReadQuantizers(reader, false);
        if (plane.Bands > 0)
        {
            // A band that takes over the quantisers of the one below takes over where they are, too.
            if (reader.Bit())
                quantizers.Lowpass = quantizers.Dc is { } dc ? [dc] : null;
            else if (reader.Bit())
                quantizers.Lowpass = [plane.ReadQuantizers(reader, false)];
        }
        if (plane.Bands > 1)
        {
            if (reader.Bit())
                quantizers.Highpass = quantizers.Lowpass;
            else if (reader.Bit())
                quantizers.Highpass = [plane.ReadQuantizers(reader, true)];
        }
        reader.AlignToByte();
        return plane;
    }

    /// <summary>One quantiser for every channel (8.6.2).</summary>
    public int[] ReadQuantizers(JpegXrBitReader reader, bool highpass)
    {
        var steps = new int[Channels];
        int mode = Channels > 1 ? reader.Read(2) : 0;
        int index = reader.Read(8);
        steps[0] = Step(index, 1);
        for (int channel = 1; channel < Channels; channel++)
        {
            if (mode > 1 || (mode == 1 && channel == 1))
                index = reader.Read(8);
            steps[channel] = Step(index, highpass ? 1 : 0);
        }
        return steps;
    }

    /// <summary>The step a quantisation index stands for (9.3).</summary>
    private int Step(int index, int shift)
    {
        if (index == 0)
            return 1;
        if (Scaled)
            return index < 16 ? index << shift : (16 + (index & 15)) << ((index >> 4) - 1 + shift);
        if (index < 32)
            return (index + 3) >> 2;
        if (index < 48)
            return (16 + (index & 15) + 1) >> 1 << ((index >> 4) - 2);
        return (16 + (index & 15)) << ((index >> 4) - 3);
    }

    /// <summary>The bits an index into so many quantiser sets takes.</summary>
    public static int IndexBits(int sets) => sets < 2 ? 0 : sets < 4 ? 1 : sets < 6 ? 2 : sets < 10 ? 3 : 4;
}

internal sealed class JpegXrHeader
{
    public int Subversion;
    public bool Frequency;
    public int Orientation;
    public int Overlap;
    public bool TrimFlexbits;
    /// <summary>Of a packed pixel (5, 6 or 10 bits a channel): the channel coded as red is the one in the low
    /// bits, which is blue in every format there is.</summary>
    public bool RedIsLow;
    public bool Premultiplied;
    public JpegXrColor Color;
    public JpegXrDepth Depth;

    /// <summary>The picture, and where it lies in the macroblocks that are coded.</summary>
    public int Width, Height, Left, Top;
    public int MacroblockColumns, MacroblockRows;

    /// <summary>The first macroblock of every tile, and the end of the last.</summary>
    public int[] TileColumns = [], TileRows = [];
    public JpegXrPlaneHeader Primary = null!;
    public JpegXrPlaneHeader? Alpha;

    /// <summary>Where each stream of each tile starts in the data: by tile row, tile column and band.</summary>
    public long[] Streams = [];
    public int StreamsPerTile = 1;

    public bool HardTiles => Subversion == 9;

    /// <summary>The filters of the first codec version, which the standard replaced.</summary>
    public bool OldFilters => Subversion == 0;

    public static JpegXrHeader Read(byte[] padded, long start)
    {
        var reader = new JpegXrBitReader(padded, start);
        foreach (byte c in "WMPHOTO\0"u8)
        {
            if (reader.Read(8) != c)
                throw JpegXrBitReader.Damaged("no codestream");
        }
        if (reader.Read(4) != 1)
            throw JpegXrBitReader.Damaged("unknown codec version");
        var header = new JpegXrHeader { Subversion = reader.Read(4) };
        if (header.Subversion is not (0 or 1 or 9))
            throw JpegXrBitReader.Damaged("unknown codec subversion");
        bool tiles = reader.Bit();
        header.Frequency = reader.Bit();
        header.Orientation = reader.Read(3);
        bool indexed = reader.Bit();
        header.Overlap = reader.Read(2);
        if (header.Overlap == 3)
            throw JpegXrBitReader.Damaged("unknown overlap mode");
        bool shortForm = reader.Bit();
        reader.Skip(1);
        bool window = reader.Bit();
        header.TrimFlexbits = reader.Bit();
        bool stretch = reader.Bit();
        header.RedIsLow = !reader.Bit();
        header.Premultiplied = reader.Bit();
        bool alpha = reader.Bit();
        header.Color = (JpegXrColor)reader.Read(4);
        header.Depth = (JpegXrDepth)reader.Read(4);
        if (header.Color > JpegXrColor.Rgbe || (header.Depth > JpegXrDepth.Rgb565 && header.Depth != JpegXrDepth.WhiteBlack))
            throw JpegXrBitReader.Damaged("unknown color format");
        if ((header.Depth is JpegXrDepth.Rgb555 or JpegXrDepth.Rgb101010 or JpegXrDepth.Rgb565 && header.Color != JpegXrColor.Rgb) ||
            (header.Color == JpegXrColor.Rgbe && header.Depth != JpegXrDepth.U8))
        {
            throw JpegXrBitReader.Damaged("a sample depth its color format does not have");
        }

        long width = (uint)reader.Read(shortForm ? 16 : 32) + 1L;
        long height = (uint)reader.Read(shortForm ? 16 : 32) + 1L;
        int columns = 1, rows = 1;
        if (tiles)
        {
            columns = reader.Read(12) + 1;
            rows = reader.Read(12) + 1;
        }
        if (!indexed && (header.Frequency || columns * rows > 1))
            throw JpegXrBitReader.Damaged("no index table");
        header.TileColumns = ReadTiles(reader, columns, shortForm);
        header.TileRows = ReadTiles(reader, rows, shortForm);
        if (stretch)
        {
            for (int i = 0; i < columns * rows; i++)
                reader.Skip(8);
        }

        long right = -width & 15, bottom = -height & 15;
        if (window)
        {
            header.Top = reader.Read(6);
            header.Left = reader.Read(6);
            bottom = reader.Read(6);
            right = reader.Read(6);
            if (((width + header.Left + right) & 15) != 0 || ((height + header.Top + bottom) & 15) != 0)
            {
                // Files of an early encoder, whose size already includes the margins.
                if ((width & 15) != 0 || (height & 15) != 0 || header.Left != 0 || header.Top != 0 || width <= right || height <= bottom)
                    throw JpegXrBitReader.Damaged("the window does not fit the macroblocks");
                width -= right;
                height -= bottom;
            }
        }
        long mbColumns = (width + header.Left + right) >> 4, mbRows = (height + header.Top + bottom) >> 4;
        // Every macroblock takes a bit of the data at the very least.
        long most = (padded.Length - JpegXrBitReader.Padding - start) * 8;
        if (mbColumns > most || mbRows > most || mbColumns * mbRows > most)
            throw JpegXrBitReader.Damaged("the picture is larger than the data can hold");
        if (width * height > JpegXrDecoder.MaxPixels || mbColumns * mbRows > JpegXrDecoder.MaxPixels / 256 + mbColumns + mbRows)
            throw Py.ValueError($"JPEG XR of {width} x {height} pixels is too large");
        header.Width = (int)width;
        header.Height = (int)height;
        header.MacroblockColumns = header.TileColumns[^1] = (int)mbColumns;
        header.MacroblockRows = header.TileRows[^1] = (int)mbRows;
        if (header.TileColumns[^2] >= mbColumns || header.TileRows[^2] >= mbRows)
            throw JpegXrBitReader.Damaged("a tile lies outside of the picture");

        reader.AlignToByte();
        header.Primary = JpegXrPlaneHeader.Read(reader, header.Depth);
        if (alpha)
        {
            header.Alpha = JpegXrPlaneHeader.Read(reader, header.Depth);
            if (header.Alpha.Color != JpegXrColor.Gray)
                throw JpegXrBitReader.Damaged("the alpha plane has more than one channel");
        }
        header.ReadIndex(reader, indexed, padded.Length - JpegXrBitReader.Padding);
        return header;
    }

    private static int[] ReadTiles(JpegXrBitReader reader, int count, bool shortForm)
    {
        var starts = new int[count + 1];
        for (int i = 1; i < count; i++)
        {
            int size = reader.Read(shortForm ? 8 : 16);
            if (size == 0)
                throw JpegXrBitReader.Damaged("an empty tile");
            starts[i] = starts[i - 1] + size;
        }
        return starts;
    }

    private void ReadIndex(JpegXrBitReader reader, bool indexed, long length)
    {
        StreamsPerTile = Frequency ? Primary.Bands + 1 : 1;
        // An entry takes two bytes or more.
        if (2L * (TileColumns.Length - 1) * (TileRows.Length - 1) * StreamsPerTile > length)
            throw JpegXrBitReader.Damaged("more tiles than the data can hold");
        Streams = new long[(TileColumns.Length - 1) * (TileRows.Length - 1) * StreamsPerTile];
        if (indexed)
        {
            if (reader.Read(16) != 1)
                throw JpegXrBitReader.Damaged("no index table where one is announced");
            for (int i = 0; i < Streams.Length; i++)
            {
                Streams[i] = ReadLength(reader);
                if (Streams[i] > length)
                    throw JpegXrBitReader.Damaged("a tile lies outside of the data");
            }
        }
        // The profile and level information, which is skipped.
        long skip = ReadLength(reader);
        reader.AlignToByte();
        if (skip > length)
            throw JpegXrBitReader.Damaged("the tiles lie outside of the data");
        long first = reader.BytePosition + skip;
        for (int i = 0; i < Streams.Length; i++)
            Streams[i] += first;
    }

    /// <summary>A length of 16, 32 or 64 bits (8.2.2).</summary>
    private static long ReadLength(JpegXrBitReader reader)
    {
        int first = reader.Read(8);
        if (first > 0xFC)
            return 0;
        if (first < 0xFB)
            return (first << 8) | reader.Read(8);
        ulong value = first == 0xFC ? (ulong)(uint)reader.Read(32) << 32 : 0;
        value |= (uint)reader.Read(32);
        return value > int.MaxValue ? throw JpegXrBitReader.Damaged("a length is out of range") : (long)value;
    }
}
