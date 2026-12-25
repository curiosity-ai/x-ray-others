// Not in the original, which modelled one file, `currentfile`, read a decode filter with a count
// of encoded bytes and ran no other file.
//
// Deviation from the original. A file object reads the program, a string, a procedure or another
// file through a filter (PLRM 3.8.4 and 3.13), and any of them can be executed. A filter decodes
// the whole of its data the first time it is read, taking exactly the bytes up to and including
// its end-of-data mark from the file below it, so what follows that mark (usually more program) is
// read by whoever reads next.

using XRay.PS.Imaging;
using XRay.PS.Internal;

namespace XRay.PS.PostScript;

/// <summary>What a <see cref="PsFile"/> reads.</summary>
internal abstract class PsFileSource
{
    private PsTokenizer? _reader;

    /// <summary>The object <c>currentfile</c> returns while this is the file being executed.</summary>
    public PsFile AsCurrentFile => field ??= new PsFile("currentfile", null, PsFile.NoFilters) { Source = this };

    /// <summary>The bytes that can be read, and how far they have been.</summary>
    public PsTokenizer Reader => _reader ??= Load();

    /// <summary>True once the file has been read from.</summary>
    protected bool Started => _reader is not null;

    public bool Closed { get; private set; }

    /// <summary>The next byte, or -1 at the end.</summary>
    public virtual int ReadByte() => Closed ? -1 : Reader.ReadByte();

    /// <summary>Reads up to <paramref name="count"/> bytes; 0 at the end.</summary>
    public virtual int ReadSome(byte[] into, int offset, int count)
    {
        int read = 0;
        for (int b; read < count && (b = ReadByte()) >= 0; read++)
            into[offset + read] = (byte)b;
        return read;
    }

    public void Close()
    {
        Closed = true;
        _reader?.Position = _reader.Length;
    }

    protected abstract PsTokenizer Load();

    /// <summary>The still encoded data of an image filter nothing has been read from yet.</summary>
    public virtual FilterResult? TakeEncoded() => null;

    /// <summary>Reads what the filter needs from the file below it, now.</summary>
    public virtual void Prepare() => _ = Reader;
}

/// <summary>Bytes in memory: the program itself, or a string used as a file.</summary>
internal sealed class PsBytesSource(PsTokenizer reader) : PsFileSource
{
    protected override PsTokenizer Load() => reader;
}

/// <summary>A string used as image data, which starts again when it is used up.</summary>
internal sealed class PsRepeatedSource(byte[] data) : PsFileSource
{
    private int _pos;

    public override int ReadByte()
    {
        if (data.Length == 0 || Closed)
            return -1;
        if (_pos == data.Length)
            _pos = 0;
        return data[_pos++];
    }

    protected override PsTokenizer Load() => new(data);
}

/// <summary>A procedure that returns the data a string at a time, and an empty one at its end.</summary>
internal sealed class PsProcedureSource(PsExecutionContext ctx, PsInterpreter interpreter, PsProcedure procedure) : PsFileSource
{
    // The string is copied, for the procedure usually fills the same one again for its next call.
    private byte[] _chunk = [];
    private int _length;
    private int _pos;
    private bool _ended;

    public override int ReadByte()
    {
        if (_pos >= _length)
        {
            if (_ended || Closed)
                return -1;
            var next = interpreter.CallDataSource(procedure, ctx).Span;
            if (next.Length > _chunk.Length)
                _chunk = new byte[next.Length];
            next.CopyTo(_chunk);
            _length = next.Length;
            _pos = 0;
            if (_length == 0)
            {
                _ended = true;
                return -1;
            }
        }
        return _chunk[_pos++];
    }

    // One call's worth, so that procedures sharing a file are called in turn.
    public override int ReadSome(byte[] into, int offset, int count)
    {
        if (count <= 0)
            return 0;
        int b = ReadByte();
        if (b < 0)
            return 0;
        into[offset] = (byte)b;
        int more = Math.Min(count - 1, _length - _pos);
        Array.Copy(_chunk, _pos, into, offset + 1, more);
        _pos += more;
        return more + 1;
    }

    protected override PsTokenizer Load() => new(PsFilterSource.ReadAll(ReadByte));
}

/// <summary>A decode filter over another source.</summary>
internal sealed class PsFilterSource(PsFileSource below, string filter, Dictionary<string, object?>? parameters) : PsFileSource
{
    // Reading the top of a chain reads all of it, one call inside the other, and a file object lists
    // the filters below it. No program needs more than a handful.
    internal const int MaxChain = 64;

    private readonly int _depth = below is PsFilterSource { _depth: var depth } ? depth < MaxChain ? depth + 1 : throw ChainTooLong() : 1;

    private byte[]? _encoded;

    internal static PsRangeError ChainTooLong() => new($"more than {MaxChain} filters on top of each other");

    public bool IsImageFilter => filter is "DCTDecode" or "CCITTFaxDecode";

    public override void Prepare()
    {
        if (IsImageFilter)
            Encoded();
        else
            base.Prepare();
    }

    public override FilterResult? TakeEncoded() =>
        IsImageFilter && !Started && !Closed ? new FilterResult(Encoded(), filter, parameters) : null;

    private byte[] Encoded() => _encoded ??= filter == "DCTDecode" ? ReadJpeg(below.ReadByte) : ReadFax(below.ReadByte, IsGroup4);

    private bool IsGroup4 => Number("K", 0) < 0;

    private double Number(string key, double fallback) =>
        parameters is not null && parameters.TryGetValue(key, out var v) && PsOps.IsNumeric(v) ? PsOps.ToDouble(v) : fallback;

    private int Whole(string key, int fallback) => (int)Math.Clamp(Number(key, fallback), int.MinValue, int.MaxValue);

    protected override PsTokenizer Load()
    {
        byte[] data = filter switch
        {
            "ASCIIHexDecode" => ReadHex(below),
            "ASCII85Decode" => ReadAscii85(below.ReadByte),
            "RunLengthDecode" => ReadRunLength(below.ReadByte),
            "LZWDecode" => Unpredict(ReadLzw(below.ReadByte, Whole("EarlyChange", 1) != 0)),
            "FlateDecode" => Unpredict(Zlib.DecompressFrom(below.ReadByte)),
            "SubFileDecode" => ReadSubFile(below.ReadByte, Whole("EODCount", 0), parameters?.GetValueOrDefault("EODString") as byte[] ?? []),
            "DCTDecode" => DecodeJpeg(Encoded()),
            "CCITTFaxDecode" => DecodeFax(Encoded()),
            _ => throw new PsUndefinedError($"unsupported filter {filter}"),
        };
        return new PsTokenizer(data);
    }

    public static bool IsKnown(string filter) => filter is "ASCIIHexDecode" or "ASCII85Decode" or "RunLengthDecode" or "LZWDecode"
        or "FlateDecode" or "SubFileDecode" or "DCTDecode" or "CCITTFaxDecode";

    private static void Poll(List<byte> output, ref int polls)
    {
        if ((++polls & 0xFFFF) != 0)
            return;
        Guard.Check();
        Guard.Charge(output.Count, "filter output");
    }

    public static byte[] ReadAll(Func<int> read)
    {
        var output = new List<byte>();
        int polls = 0;
        for (int b = read(); b >= 0; b = read())
        {
            Poll(output, ref polls);
            output.Add((byte)b);
        }
        return [.. output];
    }

    private static bool IsWhite(int b) => b is ' ' or '\t' or '\r' or '\n' or '\f' or 0;

    private static byte[] ReadHex(PsFileSource below)
    {
        var output = new List<byte>();
        int polls = 0;
        int high = -1;
        for (int b = below.ReadByte(); b is >= 0 and not '>'; b = below.ReadByte())
        {
            Poll(output, ref polls);
            if (IsWhite(b))
                continue;
            if (!char.IsAsciiHexDigit((char)b))
            {
                // Data without its end mark, followed by the program: leave that character to it.
                if (below is not PsProcedureSource)
                    below.Reader.Position--;
                break;
            }
            int digit = PsTokenizer.HexValue((byte)b);
            if (high < 0)
            {
                high = digit;
                continue;
            }
            output.Add((byte)(high << 4 | digit));
            high = -1;
        }
        if (high >= 0)
            output.Add((byte)(high << 4));
        return [.. output];
    }

    private static byte[] ReadAscii85(Func<int> read)
    {
        var output = new List<byte>();
        int polls = 0;
        ulong group = 0;
        int count = 0;
        bool damaged = false;
        int b;
        for (b = read(); b is >= 0 and not '~'; b = read())
        {
            Poll(output, ref polls);
            if (IsWhite(b) || damaged)
                continue;
            if (b == 'z' && count == 0)
            {
                output.AddRange([0, 0, 0, 0]);
                continue;
            }
            if (b is < '!' or > 'u')
            {
                damaged = true;
                continue;
            }
            group = group * 85 + (ulong)(b - '!');
            if (++count < 5)
                continue;
            if (group > uint.MaxValue)
                damaged = true;
            else
                output.AddRange([(byte)(group >> 24), (byte)(group >> 16), (byte)(group >> 8), (byte)group]);
            group = 0;
            count = 0;
        }
        while (b >= 0 && b != '>')
            b = read();
        if (count > 1 && !damaged)
        {
            for (int i = count; i < 5; i++)
                group = group * 85 + 84;
            for (int i = 0; i < count - 1; i++)
                output.Add((byte)(group >> (24 - 8 * i)));
        }
        return [.. output];
    }

    private static byte[] ReadRunLength(Func<int> read)
    {
        var output = new List<byte>();
        int polls = 0;
        for (int length = read(); length is >= 0 and not 128; length = read())
        {
            if ((++polls & 0x3FF) == 0)
            {
                Guard.Check();
                Guard.Charge(output.Count, "RunLengthDecode output");
            }
            if (length < 128)
            {
                for (int i = 0; i <= length; i++)
                {
                    int b = read();
                    if (b < 0)
                        return [.. output];
                    output.Add((byte)b);
                }
                continue;
            }
            int value = read();
            if (value < 0)
                break;
            for (int i = length; i < 257; i++)
                output.Add((byte)value);
        }
        return [.. output];
    }

    private static byte[] ReadLzw(Func<int> read, bool earlyChange)
    {
        var output = new List<byte>();
        // Every code is a run already written: where it starts and how long it is.
        var start = new int[4097];
        var length = new int[4097];
        int next = 258, size = 9, buffer = 0, bits = 0, polls = 0;
        int previousStart = -1, previousLength = 0;
        int early = earlyChange ? 1 : 0;
        while (true)
        {
            if ((++polls & 0x3FF) == 0)
            {
                Guard.Check();
                Guard.Charge(output.Count, "LZWDecode output");
            }
            while (bits < size)
            {
                int b = read();
                if (b < 0)
                    return [.. output];
                buffer = (buffer << 8 | b) & 0xFFFFFF;
                bits += 8;
            }
            int code = buffer >> (bits - size) & ((1 << size) - 1);
            bits -= size;
            if (code == 257)
                return [.. output];
            if (code == 256)
            {
                next = 258;
                size = 9;
                previousStart = -1;
                continue;
            }
            int at = output.Count;
            int count;
            if (code < 256)
            {
                output.Add((byte)code);
                count = 1;
            }
            else if (code < next)
            {
                count = length[code];
                for (int i = 0; i < count; i++)
                    output.Add(output[start[code] + i]);
            }
            else if (code == next && previousStart >= 0)
            {
                count = previousLength + 1;
                for (int i = 0; i < previousLength; i++)
                    output.Add(output[previousStart + i]);
                output.Add(output[previousStart]);
            }
            else
            {
                // Damaged data: keep what was decoded.
                return [.. output];
            }
            if (previousStart >= 0 && next < 4096)
            {
                // The previous run and the character after it, which is the first of this one.
                start[next] = previousStart;
                length[next] = previousLength + 1;
                next++;
                if (size < 12 && next + early >= 1 << size)
                    size++;
            }
            previousStart = at;
            previousLength = count;
        }
    }

    private static byte[] ReadSubFile(Func<int> read, int count, byte[] eod)
    {
        var output = new List<byte>();
        int polls = 0;
        if (eod.Length == 0)
        {
            for (int b = 0; (count <= 0 || output.Count < count) && (b = read()) >= 0;)
            {
                Poll(output, ref polls);
                output.Add((byte)b);
            }
            return [.. output];
        }
        int since = 0;
        for (int b = read(); b >= 0; b = read())
        {
            Poll(output, ref polls);
            output.Add((byte)b);
            since++;
            if (b != eod[^1] || since < eod.Length
                || !System.Runtime.InteropServices.CollectionsMarshal.AsSpan(output)[^eod.Length..].SequenceEqual(eod))
                continue;
            // The string that ends the data is part of it when the count said to pass it on.
            if (count <= 0)
                output.RemoveRange(output.Count - eod.Length, eod.Length);
            if (--count <= 0)
                break;
            since = 0;
        }
        return [.. output];
    }

    private static byte[] ReadJpeg(Func<int> read)
    {
        var data = new List<byte>();
        int polls = 0;
        int Next()
        {
            Poll(data, ref polls);
            int b = read();
            if (b >= 0)
                data.Add((byte)b);
            return b;
        }

        if (Next() != 0xFF || Next() != 0xD8)
        {
            while (Next() >= 0)
            {
            }
            return [.. data];
        }
        while (true)
        {
            int b = Next();
            if (b < 0)
                break;
            if (b != 0xFF)
                continue;
            int marker = Next();
            while (marker == 0xFF)
                marker = Next();
            if (marker is < 0 or 0xD9)
                break;
            if (marker is 0 or 1 or >= 0xD0 and <= 0xD8)
                continue;
            int high = Next();
            int low = Next();
            if (low < 0)
                break;
            for (int i = (high << 8 | low) - 2; i > 0 && Next() >= 0; i--)
            {
            }
        }
        return [.. data];
    }

    // Up to the end-of-block code: two EOL codes for Group 4, six for Group 3.
    private static byte[] ReadFax(Func<int> read, bool group4)
    {
        var data = new List<byte>();
        int polls = 0;
        ulong window = 0;
        int seen = 0, zeros = 0, eols = 0;
        for (int b = read(); b >= 0; b = read())
        {
            Poll(data, ref polls);
            data.Add((byte)b);
            for (int bit = 7; bit >= 0; bit--)
            {
                int value = b >> bit & 1;
                seen++;
                if (group4)
                {
                    window = window << 1 | (uint)value;
                    if (seen >= 24 && (window & 0xFFFFFF) == 0x001001)
                        return [.. data];
                    continue;
                }
                if (value == 0)
                {
                    zeros++;
                    continue;
                }
                if (zeros >= 11)
                {
                    // Six EOL codes in a row, each with a tag bit in the two-dimensional coding.
                    eols = seen <= 13 ? eols + 1 : 1;
                    if (eols == 6)
                        return [.. data];
                    seen = 0;
                }
                zeros = 0;
            }
        }
        return [.. data];
    }

    private static byte[] DecodeJpeg(byte[] encoded)
    {
        var image = JpegDecoder.DecodeImage(encoded);
        if (image is null)
            return [];
        if (image.Mode != "CMYK")
            return image.Pixels;
        // The decoder follows the imaging convention of inverted CMYK; PostScript reads the samples
        // as they are stored.
        var samples = new byte[image.Pixels.Length];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (byte)~image.Pixels[i];
        return samples;
    }

    private byte[] DecodeFax(byte[] encoded)
    {
        int columns = Whole("Columns", 1728);
        int rows = Whole("Rows", 0);
        if (rows <= 0)
        {
            // Unknown height: no more rows than one per byte's eight bits.
            rows = (int)Math.Min(65500, Math.Max(1, (long)encoded.Length * 8));
        }
        Guard.Charge((columns + 7L) / 8 * rows, "CCITTFaxDecode output");
        bool blackIs1 = parameters?.GetValueOrDefault("BlackIs1") is true;
        var mode = IsGroup4 ? CcittDecoder.Mode.Group4 : Number("K", 0) == 0 ? CcittDecoder.Mode.Group3OneD : CcittDecoder.Mode.ModifiedHuffman;
        return CcittDecoder.Decode(encoded, columns, rows, mode, blackIs1) ?? [];
    }

    // The Predictor parameter of LZWDecode and FlateDecode (PLRM 3.13.3).
    private byte[] Unpredict(byte[] data)
    {
        int predictor = Whole("Predictor", 1);
        if (predictor < 2)
            return data;
        int colors = Math.Clamp(Whole("Colors", 1), 1, 64);
        int bits = Whole("BitsPerComponent", 8);
        int columns = Math.Clamp(Whole("Columns", 1), 1, 10_000_000);
        if (bits is not (1 or 2 or 4 or 8 or 16))
            return data;
        long rowLength = ((long)colors * bits * columns + 7) / 8;
        if (rowLength > int.MaxValue / 2)
            return data;
        int row = (int)rowLength;
        int pixel = Math.Max(1, colors * bits / 8);
        if (predictor == 2)
        {
            if (bits == 8)
            {
                for (int at = 0; at < data.Length; at += row)
                {
                    int end = Math.Min(at + row, data.Length);
                    for (int i = at + pixel; i < end; i++)
                        data[i] += data[i - pixel];
                }
            }
            return data;
        }
        int rows = (data.Length + row) / (row + 1);
        var output = new byte[(long)rows * row];
        int written = 0;
        for (int r = 0; r < rows; r++)
        {
            Guard.Check();
            int from = r * (row + 1);
            int type = data[from++];
            int count = Math.Min(row, data.Length - from);
            int at = r * row;
            for (int i = 0; i < count; i++)
            {
                int left = i >= pixel ? output[at + i - pixel] : 0;
                int up = r > 0 ? output[at - row + i] : 0;
                int corner = r > 0 && i >= pixel ? output[at - row + i - pixel] : 0;
                int predicted = type switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, corner),
                    _ => 0,
                };
                output[at + i] = (byte)(data[from + i] + predicted);
            }
            written = at + Math.Max(0, count);
        }
        return written == output.Length ? output : output[..written];
    }

    private static int Paeth(int left, int up, int corner)
    {
        int estimate = left + up - corner;
        int dl = Math.Abs(estimate - left), du = Math.Abs(estimate - up), dc = Math.Abs(estimate - corner);
        return dl <= du && dl <= dc ? left : du <= dc ? up : corner;
    }
}

/// <summary>The decrypted text of an <c>eexec</c> section (Adobe Type 1 Font Format, chapter 7),
/// read up to the <c>closefile</c> that ends it.</summary>
internal static class PsEexec
{
    private static readonly byte[] CloseFile = "closefile"u8.ToArray();

    public static byte[] Decrypt(PsFileSource below)
    {
        // The section is binary unless its first four characters are all hexadecimal digits.
        var head = new List<int>(4);
        int b = below.ReadByte();
        while (b is ' ' or '\t' or '\r' or '\n')
            b = below.ReadByte();
        for (; b >= 0; b = below.ReadByte())
        {
            head.Add(b);
            if (head.Count == 4)
                break;
        }
        bool hex = head.Count == 4 && head.TrueForAll(c => char.IsAsciiHexDigit((char)c));
        int used = 0;
        int Raw() => used < head.Count ? head[used++] : below.ReadByte();
        int Cipher()
        {
            if (!hex)
                return Raw();
            int value = 0;
            for (int digits = 0; digits < 2;)
            {
                int c = Raw();
                if (IsBlank(c))
                    continue;
                if (c < 0 || !char.IsAsciiHexDigit((char)c))
                    return -1;
                value = value << 4 | PsTokenizer.HexValue((byte)c);
                digits++;
            }
            return value;
        }

        ushort key = 55665;

        // The line that ends in closefile has an encrypted line end, which would otherwise be left in
        // the program below as two hexadecimal digits or a stray byte.
        void SkipBlanks()
        {
            while (true)
            {
                int at = below.Reader.Position;
                int c = Cipher();
                if (c < 0 || !IsBlank((byte)(c ^ key >> 8)))
                {
                    below.Reader.Position = at;
                    return;
                }
                key = unchecked((ushort)((c + key) * 52845 + 22719));
            }
        }

        var plain = new List<byte>();
        int polls = 0;
        for (int i = 0, c = Cipher(); c >= 0; c = Cipher(), i++)
        {
            Guard.Every(ref polls, 0xFFFF);
            byte p = (byte)(c ^ key >> 8);
            key = unchecked((ushort)((c + key) * 52845 + 22719));
            if (i < 4)
                continue;
            plain.Add(p);
            if (p == (byte)'e' && plain.Count >= CloseFile.Length
                && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(plain)[^CloseFile.Length..].SequenceEqual(CloseFile))
            {
                SkipBlanks();
                break;
            }
        }
        return [.. plain];
    }

    private static bool IsBlank(int c) => c is ' ' or '\t' or '\r' or '\n' or '\f' or 0;
}
