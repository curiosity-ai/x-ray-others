using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

namespace XRay.Cgm.Internal;

/// <summary>Writes the two kinds of PNG a metafile needs: RGBA cells, and two colours at one bit a cell.</summary>
internal static class Png
{
    public const string MediaType = "image/png";

    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Rgba(CellImage image, CancellationToken token) =>
        Encode(image.Width, image.Height, 8, 6, image.Pixels, image.Width * 4, null, token);

    /// <summary>Rows of packed bits; 0 is the background, 1 the foreground.</summary>
    public static byte[] Bitonal(byte[] rows, int width, int height, Rgba background, Rgba foreground, CancellationToken token) =>
        Encode(width, height, 1, 3, rows, (width + 7) / 8, [background, foreground], token);

    public static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    /// <summary>A PNG file from its header chunk and the chunks that follow, either of which may already be the start of a file.</summary>
    public static byte[] Assemble(byte[] header, byte[] chunks)
    {
        if (IsPng(chunks))
        {
            return chunks;
        }

        // A header chunk has 25 bytes; the bitstream that holds it is padded to 16-bit words.
        const int HeaderChunk = 25;
        var start = IsPng(header) ? Signature.Length : 0;
        return header.Length < start + HeaderChunk ? [] : [.. Signature, .. header.AsSpan(start, HeaderChunk), .. chunks];
    }

    private static byte[] Encode(int width, int height, byte depth, byte type, byte[] rows, int stride, Rgba[]? palette, CancellationToken token)
    {
        using var png = new MemoryStream();
        png.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = depth;
        header[9] = type;
        Chunk(png, "IHDR"u8, header);
        if (palette is not null)
        {
            Chunk(png, "PLTE"u8, [.. palette.SelectMany(c => (byte[])[c.R, c.G, c.B])]);
            if (palette.Any(c => c.A < 255))
            {
                Chunk(png, "tRNS"u8, [.. palette.Select(c => c.A)]);
            }
        }

        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                if ((y & 0xFF) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                zlib.WriteByte(0);
                zlib.Write(rows, y * stride, stride);
            }
        }

        Chunk(png, "IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
        Chunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, type), data));
        png.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
        }

        return crc;
    }

    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }

        return c;
    })];
}

/// <summary>ITU-T T.4 (one- and two-dimensional) and T.6 fax compression, to rows of packed bits with 1 for black.</summary>
internal sealed class FaxDecoder
{
    private const string WhiteTerminating =
        "00110101 000111 0111 1000 1011 1100 1110 1111 10011 10100 00111 01000 001000 000011 110100 110101 101010 101011 0100111 0001100 0001000 0010111 "
        + "0000011 0000100 0101000 0101011 0010011 0100100 0011000 00000010 00000011 00011010 00011011 00010010 00010011 00010100 00010101 00010110 00010111 "
        + "00101000 00101001 00101010 00101011 00101100 00101101 00000100 00000101 00001010 00001011 01010010 01010011 01010100 01010101 00100100 00100101 "
        + "01011000 01011001 01011010 01011011 01001010 01001011 00110010 00110011 00110100";

    private const string WhiteMakeUp =
        "11011 10010 010111 0110111 00110110 00110111 01100100 01100101 01101000 01100111 011001100 011001101 011010010 011010011 011010100 011010101 "
        + "011010110 011010111 011011000 011011001 011011010 011011011 010011000 010011001 010011010 011000 010011011";

    private const string BlackTerminating =
        "0000110111 010 11 10 011 0011 0010 00011 000101 000100 0000100 0000101 0000111 00000100 00000111 000011000 0000010111 0000011000 0000001000 "
        + "00001100111 00001101000 00001101100 00000110111 00000101000 00000010111 00000011000 000011001010 000011001011 000011001100 000011001101 000001101000 "
        + "000001101001 000001101010 000001101011 000011010010 000011010011 000011010100 000011010101 000011010110 000011010111 000001101100 000001101101 "
        + "000011011010 000011011011 000001010100 000001010101 000001010110 000001010111 000001100100 000001100101 000001010010 000001010011 000000100100 "
        + "000000110111 000000111000 000000100111 000000101000 000001011000 000001011001 000000101011 000000101100 000001011010 000001100110 000001100111";

    private const string BlackMakeUp =
        "0000001111 000011001000 000011001001 000001011011 000000110011 000000110100 000000110101 0000001101100 0000001101101 0000001001010 0000001001011 "
        + "0000001001100 0000001001101 0000001110010 0000001110011 0000001110100 0000001110101 0000001110110 0000001110111 0000001010010 0000001010011 "
        + "0000001010100 0000001010101 0000001011010 0000001011011 0000001100100 0000001100101";

    private const string ExtendedMakeUp =
        "00000001000 00000001100 00000001101 000000010010 000000010011 000000010100 000000010101 000000010110 000000010111 000000011100 000000011101 "
        + "000000011110 000000011111";

    private const int TableBits = 13;

    // The run (low 16 bits) and code length (high bits) for each 13-bit prefix; 0 when no code starts that way.
    private static readonly int[] White = Table(WhiteTerminating, WhiteMakeUp);
    private static readonly int[] Black = Table(BlackTerminating, BlackMakeUp);

    private readonly byte[] _data;
    private readonly int _width;
    private long _bit;

    private FaxDecoder(byte[] data, int width)
    {
        _data = data;
        _width = width;
    }

    /// <summary>The codes of one colour and their runs, for tests.</summary>
    internal static IEnumerable<(string Code, int Run)> Codes(bool black)
    {
        var terminating = (black ? BlackTerminating : WhiteTerminating).Split(' ');
        var makeUp = (black ? BlackMakeUp : WhiteMakeUp).Split(' ');
        return terminating.Select((c, i) => (c, i))
            .Concat(makeUp.Select((c, i) => (c, (i + 1) * 64)))
            .Concat(ExtendedMakeUp.Split(' ').Select((c, i) => (c, 1792 + (i * 64))));
    }

    /// <summary>Decodes an image. Rows the data does not hold, or holds damaged, stay white. The mode is a number of the TILE
    /// element: 2 for T.6, 3 for one-dimensional T.4, 4 for two-dimensional T.4.</summary>
    public static byte[] Decode(byte[] data, int width, int height, int mode, CancellationToken token)
    {
        var stride = (width + 7) / 8;
        var rows = new byte[checked(stride * height)];
        var decoder = new FaxDecoder(data, width);

        // The columns where the colour changes, ended by the width repeated.
        var reference = new List<int> { width, width };
        for (var y = 0; y < height; y++)
        {
            if ((y & 0xFF) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var row = decoder.Row(reference, mode);
            if (row is null)
            {
                break;
            }

            for (var i = 0; i + 1 < row.Count && row[i] < width; i += 2)
            {
                Fill(rows, y * stride, row[i], Math.Min(row[i + 1], width));
            }

            reference = row;
        }

        return rows;
    }

    private static void Fill(byte[] rows, int offset, int from, int to)
    {
        for (var x = from; x < to; x++)
        {
            if ((x & 7) == 0 && x + 8 <= to)
            {
                rows[offset + (x >> 3)] = 0xFF;
                x += 7;
            }
            else
            {
                rows[offset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }
    }

    private List<int>? Row(List<int> reference, int mode)
    {
        if (_bit >= (long)_data.Length * 8)
        {
            return null;
        }

        var twoDimensional = mode == 2;
        if (mode != 2 && !StartOfRow(mode == 4, out twoDimensional))
        {
            return null;
        }

        return twoDimensional ? TwoDimensional(reference) : OneDimensional();
    }

    // T.4 rows may start with an end-of-line code (eleven zeros or more and a one), followed in two-dimensional data by a tag bit.
    private bool StartOfRow(bool tagged, out bool twoDimensional)
    {
        twoDimensional = false;
        var ends = 0;
        while (Peek(11) == 0)
        {
            var at = _bit + 11;
            while (at < (long)_data.Length * 8 && Bit(at) == 0)
            {
                at++;
            }

            if (at >= (long)_data.Length * 8)
            {
                return false;
            }

            _bit = at + 1;
            if (tagged)
            {
                twoDimensional = Take(1) == 0;
            }

            if (++ends == 6)
            {
                return false; // return to control: the end of the image
            }
        }

        return true;
    }

    private List<int> OneDimensional()
    {
        var row = new List<int>();
        var x = 0;
        var black = false;
        while (x < _width)
        {
            var run = Run(black);
            if (run < 0)
            {
                break;
            }

            x = Math.Min(_width, x + run);
            row.Add(x);
            black = !black;
        }

        row.Add(_width);
        row.Add(_width);
        return row;
    }

    private List<int>? TwoDimensional(List<int> reference)
    {
        var row = new List<int>();
        var x = -1;
        var black = false;
        var at = 0;
        while (x < _width)
        {
            // b1 is the first change on the reference row right of x and to the colour opposite to the current one; b2 is the next change.
            while (at > 0 && reference[at - 1] > x)
            {
                at--;
            }

            while (at < reference.Count && (reference[at] <= x || ((at & 1) == 1) != black) && reference[at] < _width)
            {
                at++;
            }

            var b1 = at < reference.Count ? reference[at] : _width;
            var b2 = at + 1 < reference.Count ? reference[at + 1] : _width;
            if (Take1(1))
            {
                x = Change(b1);
            }
            else if (Peek(3) == 0b011)
            {
                _bit += 3;
                x = Change(b1 + 1);
            }
            else if (Peek(3) == 0b010)
            {
                _bit += 3;
                x = Change(b1 - 1);
            }
            else if (Peek(3) == 0b001)
            {
                _bit += 3;
                var first = Run(black);
                var second = first < 0 ? -1 : Run(!black);
                if (second < 0)
                {
                    break;
                }

                x = Math.Min(_width, Math.Max(x, 0) + first);
                row.Add(x);
                x = Math.Min(_width, x + second);
                row.Add(x);
            }
            else if (Peek(4) == 0b0001)
            {
                _bit += 4;
                x = b2; // pass mode: the colour goes on
            }
            else if (Peek(6) is 0b000011 or 0b000010)
            {
                x = Change(b1 + (Take(6) == 0b000011 ? 2 : -2));
            }
            else if (Peek(7) is 0b0000011 or 0b0000010)
            {
                x = Change(b1 + (Take(7) == 0b0000011 ? 3 : -3));
            }
            else
            {
                if (row.Count == 0)
                {
                    return null; // end of the data, or an extension nothing here reads
                }

                break;
            }
        }

        row.Add(_width);
        row.Add(_width);
        return row;

        int Change(int column)
        {
            column = Math.Clamp(column, Math.Max(x, 0), _width);
            row.Add(column);
            black = !black;
            return column;
        }
    }

    private bool Take1(uint expected)
    {
        if (Peek(1) != expected)
        {
            return false;
        }

        _bit++;
        return true;
    }

    private int Run(bool black)
    {
        var total = 0;
        while (true)
        {
            var entry = (black ? Black : White)[Peek(TableBits)];
            if (entry == 0)
            {
                return -1;
            }

            _bit += entry >> 16;
            var run = entry & 0xFFFF;
            total += run;
            if (run < 64)
            {
                return total;
            }

            if (_bit >= (long)_data.Length * 8)
            {
                return -1;
            }
        }
    }

    private uint Take(int bits)
    {
        var value = Peek(bits);
        _bit += bits;
        return value;
    }

    private uint Peek(int bits)
    {
        var index = (int)(_bit >> 3);
        uint window = 0;
        for (var i = 0; i < 4; i++)
        {
            window = (window << 8) | (index + i < _data.Length ? _data[index + i] : 0u);
        }

        return BitOperations.RotateLeft(window, (int)(_bit & 7) + bits) & ((1u << bits) - 1);
    }

    private int Bit(long at) => (_data[at >> 3] >> (7 - (int)(at & 7))) & 1;

    private static int[] Table(string terminating, string makeUp)
    {
        var table = new int[1 << TableBits];
        Add(terminating, 0, 1);
        Add(makeUp, 64, 64);
        Add(ExtendedMakeUp, 1792, 64);
        return table;

        void Add(string codes, int first, int step)
        {
            var run = first;
            foreach (var code in codes.Split(' '))
            {
                var free = TableBits - code.Length;
                var start = Convert.ToInt32(code, 2) << free;
                for (var i = 0; i < 1 << free; i++)
                {
                    table[start + i] = (code.Length << 16) | run;
                }

                run += step;
            }
        }
    }
}
