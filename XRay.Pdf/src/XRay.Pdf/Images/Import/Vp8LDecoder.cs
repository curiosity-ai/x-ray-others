using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace XRay.Pdf.Images.Import;

/// <summary>
/// Decodes the WebP lossless bitstream (VP8L, RFC 9649 §3) into ARGB pixels: the header (§3.4), the four transforms (§3.5),
/// prefix-coded literals, LZ77 backward references with the distance map and the color cache (§3.6), and the canonical prefix codes
/// with meta prefix codes (§3.7). The same image stream, without the header, carries the compressed alpha of a lossy image
/// (§2.7.1.2).
/// </summary>
/// <remarks>
/// Pixels are <c>0xAARRGGBB</c>. Prefix codes are two-level lookup tables (8 bits, then the rest) in one pooled buffer, built per
/// image stream; the image and its transforms' sub-images are pooled. Nothing is allocated per pixel. A malformed or truncated
/// stream throws <see cref="InvalidDataException"/>.
/// <para>ISO 32000-2 §8.9.5 (the image XObject the pixels become).</para>
/// </remarks>
internal ref struct Vp8LDecoder
{
    private const int RootBits = 8;
    private const int Literals = 256;
    private const int LengthCodes = 24;
    private const int DistanceCodes = 40;
    private const int MaxCacheBits = 11;

    private readonly ReadOnlySpan<byte> _data;
    private int _position;
    private ulong _bits;
    private int _count;
    private int _padding;
    private int[] _tables;
    private int _used;
    private byte[] _lengths;

    private Vp8LDecoder(ReadOnlySpan<byte> data)
    {
        _data = data;
        _tables = ArrayPool<int>.Shared.Rent(4096);
        _lengths = ArrayPool<byte>.Shared.Rent(Literals + LengthCodes + (1 << MaxCacheBits));
    }

    private static ReadOnlySpan<byte> CodeLengthOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    private static ReadOnlySpan<sbyte> DistanceMap =>
    [
        0, 1, 1, 0, 1, 1, -1, 1, 0, 2, 2, 0, 1, 2, -1, 2, 2, 1, -2, 1, 2, 2, -2, 2, 0, 3, 3, 0, 1, 3, -1, 3, 3, 1, -3, 1, 2, 3, -2, 3,
        3, 2, -3, 2, 0, 4, 4, 0, 1, 4, -1, 4, 4, 1, -4, 1, 3, 3, -3, 3, 2, 4, -2, 4, 4, 2, -4, 2, 0, 5, 3, 4, -3, 4, 4, 3, -4, 3, 5, 0,
        1, 5, -1, 5, 5, 1, -5, 1, 2, 5, -2, 5, 5, 2, -5, 2, 4, 4, -4, 4, 3, 5, -3, 5, 5, 3, -5, 3, 0, 6, 6, 0, 1, 6, -1, 6, 6, 1, -6, 1,
        2, 6, -2, 6, 6, 2, -6, 2, 4, 5, -4, 5, 5, 4, -5, 4, 3, 6, -3, 6, 6, 3, -6, 3, 0, 7, 7, 0, 1, 7, -1, 7, 5, 5, -5, 5, 7, 1, -7, 1,
        4, 6, -4, 6, 6, 4, -6, 4, 2, 7, -2, 7, 7, 2, -7, 2, 3, 7, -3, 7, 7, 3, -7, 3, 5, 6, -5, 6, 6, 5, -6, 5, 8, 0, 4, 7, -4, 7, 7, 4,
        -7, 4, 8, 1, 8, 2, 6, 6, -6, 6, 8, 3, 5, 7, -5, 7, 7, 5, -7, 5, 8, 4, 6, 7, -6, 7, 7, 6, -7, 6, 8, 5, 7, 7, -7, 7, 8, 6, 8, 7,
    ];

    /// <summary>Reads the VP8L header (RFC 9649 §3.4): the signature, the size and the version.</summary>
    /// <exception cref="InvalidDataException">The data does not start with a VP8L header of version 0.</exception>
    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> vp8l)
    {
        if (vp8l.Length < 5 || vp8l[0] != 0x2F)
        {
            throw new InvalidDataException("The VP8L data does not start with the signature 0x2F (RFC 9649 §3.4).");
        }

        uint header = (uint)(vp8l[1] | (vp8l[2] << 8) | (vp8l[3] << 16) | (vp8l[4] << 24));
        if ((header >> 29) != 0)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The VP8L version is {header >> 29}; it shall be 0 (RFC 9649 §3.4)."));
        }

        return ((int)(header & 0x3FFF) + 1, (int)((header >> 14) & 0x3FFF) + 1);
    }

    /// <summary>Decodes a VP8L bitstream (with its header) into <paramref name="argb"/>, at the size <see cref="ReadSize"/> returns.</summary>
    /// <exception cref="InvalidDataException">The stream is malformed or truncated.</exception>
    public static void Decode(ReadOnlySpan<byte> vp8l, Span<uint> argb)
    {
        (int width, int height) = ReadSize(vp8l);
        var decoder = new Vp8LDecoder(vp8l[5..]);
        try
        {
            decoder.DecodeImageStream(width, height, argb);
        }
        finally
        {
            decoder.Dispose();
        }
    }

    /// <summary>Decodes a headerless image stream of <paramref name="width"/> x <paramref name="height"/> pixels (compressed alpha, RFC 9649 §2.7.1.2) into its green channel.</summary>
    /// <exception cref="InvalidDataException">The stream is malformed or truncated.</exception>
    public static void DecodeGreen(ReadOnlySpan<byte> stream, int width, int height, Span<byte> green)
    {
        int count = width * height;
        uint[] pixels = ArrayPool<uint>.Shared.Rent(count);
        var decoder = new Vp8LDecoder(stream);
        try
        {
            decoder.DecodeImageStream(width, height, pixels.AsSpan(0, count));
            for (int i = 0; i < count; i++)
            {
                green[i] = (byte)(pixels[i] >> 8);
            }
        }
        finally
        {
            decoder.Dispose();
            ArrayPool<uint>.Shared.Return(pixels);
        }
    }

    /// <summary>Returns the pooled buffers.</summary>
    public void Dispose()
    {
        if (_tables.Length > 0)
        {
            ArrayPool<int>.Shared.Return(_tables);
            _tables = [];
        }

        if (_lengths.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_lengths);
            _lengths = [];
        }
    }

    private static int Subsample(int size, int bits) => (size + (1 << bits) - 1) >> bits;

    /// <summary>The image stream of the ARGB image (RFC 9649 §3.8.1): transforms, then the spatially coded image, then the inverse transforms.</summary>
    private void DecodeImageStream(int width, int height, Span<uint> output)
    {
        TransformList list = default;
        Span<Transform> transforms = list;
        int count = 0;
        int seen = 0;
        int xsize = width;
        uint[]? image = null;
        try
        {
            while (ReadBits(1) != 0)
            {
                int type = (int)ReadBits(2);
                if ((seen & (1 << type)) != 0)
                {
                    throw new InvalidDataException("A VP8L transform is used twice (RFC 9649 §3.5).");
                }

                seen |= 1 << type;
                ref Transform t = ref transforms[count++];
                t = new Transform { Type = type, Width = xsize };
                switch (type)
                {
                    case 0:
                    case 1:
                        t.Bits = (int)ReadBits(3) + 2;
                        t.Data = DecodeSubImage(Subsample(xsize, t.Bits), Subsample(height, t.Bits));
                        break;
                    case 3:
                        int colors = (int)ReadBits(8) + 1;
                        t.Bits = colors > 16 ? 0 : colors > 4 ? 1 : colors > 2 ? 2 : 3;
                        uint[] table = DecodeSubImage(colors, 1);
                        uint[] palette = ArrayPool<uint>.Shared.Rent(256);
                        palette.AsSpan(0, 256).Clear();
                        palette[0] = table[0];
                        for (int i = 1; i < colors; i++)
                        {
                            palette[i] = AddPixels(table[i], palette[i - 1]);
                        }

                        ArrayPool<uint>.Shared.Return(table);
                        t.Data = palette;
                        xsize = Subsample(xsize, t.Bits);
                        break;
                }
            }

            image = ArrayPool<uint>.Shared.Rent(Math.Max(xsize * height, 1));
            DecodeSpatiallyCodedImage(image.AsSpan(0, xsize * height), xsize, height);
            for (int i = count - 1; i >= 0; i--)
            {
                ref Transform t = ref transforms[i];
                switch (t.Type)
                {
                    case 0:
                        InversePredictor(image.AsSpan(0, t.Width * height), t.Width, height, t.Bits, t.Data!);
                        break;
                    case 1:
                        InverseColor(image.AsSpan(0, t.Width * height), t.Width, height, t.Bits, t.Data!);
                        break;
                    case 2:
                        AddGreen(image.AsSpan(0, t.Width * height));
                        break;
                    default:
                        uint[] expanded = ArrayPool<uint>.Shared.Rent(t.Width * height);
                        InverseColorIndexing(image, expanded, t.Width, height, t.Bits, t.Data!);
                        ArrayPool<uint>.Shared.Return(image);
                        image = expanded;
                        break;
                }
            }

            image.AsSpan(0, width * height).CopyTo(output);
        }
        finally
        {
            for (int i = 0; i < count; i++)
            {
                if (transforms[i].Data is { } data)
                {
                    ArrayPool<uint>.Shared.Return(data);
                }
            }

            if (image is not null)
            {
                ArrayPool<uint>.Shared.Return(image);
            }
        }
    }

    /// <summary>An entropy-coded sub-image (RFC 9649 §3.8.3): a color cache and one prefix code group, no transforms, no meta codes.</summary>
    private uint[] DecodeSubImage(int width, int height)
    {
        uint[] image = ArrayPool<uint>.Shared.Rent(width * height);
        try
        {
            int cacheBits = ReadCacheBits();
            _used = 0;
            Span<int> group = stackalloc int[5];
            ReadGroup(group, cacheBits);
            DecodePixels(image.AsSpan(0, width * height), width, cacheBits, group, 0, [], 0, 1);
            return image;
        }
        catch
        {
            ArrayPool<uint>.Shared.Return(image);
            throw;
        }
    }

    private int ReadCacheBits()
    {
        if (ReadBits(1) == 0)
        {
            return 0;
        }

        int bits = (int)ReadBits(4);
        if (bits is < 1 or > MaxCacheBits)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The color cache has {bits} bits; it shall have 1 to 11 (RFC 9649 §3.6.2.3)."));
        }

        return bits;
    }

    /// <summary>The ARGB image: the color cache, the meta prefix codes (an entropy image), the prefix code groups and the pixels (RFC 9649 §3.7.2).</summary>
    private void DecodeSpatiallyCodedImage(Span<uint> image, int width, int height)
    {
        int cacheBits = ReadCacheBits();
        int metaBits = 0;
        int metaWidth = 0;
        uint[]? meta = null;
        int[]? groups = null;
        int[]? map = null;
        try
        {
            int groupCount = 1;
            int used = 1;
            if (ReadBits(1) != 0)
            {
                metaBits = (int)ReadBits(3) + 2;
                metaWidth = Subsample(width, metaBits);
                meta = DecodeSubImage(metaWidth, Subsample(height, metaBits));
                int metaCount = metaWidth * Subsample(height, metaBits);
                groupCount = 0;
                for (int i = 0; i < metaCount; i++)
                {
                    groupCount = Math.Max(groupCount, (int)((meta[i] >> 8) & 0xFFFF) + 1);
                }

                // Groups the entropy image never names are read but not kept (a stream may list up to 65536 of them).
                map = ArrayPool<int>.Shared.Rent(groupCount);
                map.AsSpan(0, groupCount).Fill(-1);
                used = 0;
                for (int i = 0; i < metaCount; i++)
                {
                    int g = (int)((meta[i] >> 8) & 0xFFFF);
                    if (map[g] < 0)
                    {
                        map[g] = used++;
                    }

                    meta[i] = (uint)map[g];
                }
            }

            groups = ArrayPool<int>.Shared.Rent(used * 5);
            _used = 0;
            Span<int> scratch = stackalloc int[5];
            for (int g = 0; g < groupCount; g++)
            {
                int index = map is null ? g : map[g];
                if (index < 0)
                {
                    int mark = _used;
                    ReadGroup(scratch, cacheBits);
                    _used = mark;
                    continue;
                }

                ReadGroup(groups.AsSpan(index * 5, 5), cacheBits);
            }

            DecodePixels(image, width, cacheBits, groups, metaBits, meta is null ? [] : meta.AsSpan(), metaWidth, height);
        }
        finally
        {
            if (meta is not null)
            {
                ArrayPool<uint>.Shared.Return(meta);
            }

            if (groups is not null)
            {
                ArrayPool<int>.Shared.Return(groups);
            }

            if (map is not null)
            {
                ArrayPool<int>.Shared.Return(map);
            }
        }
    }

    /// <summary>Reads the five prefix codes of a group: green with lengths and cache codes, red, blue, alpha, distance.</summary>
    private void ReadGroup(scoped Span<int> group, int cacheBits)
    {
        group[0] = ReadPrefixCode(Literals + LengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0));
        group[1] = ReadPrefixCode(Literals);
        group[2] = ReadPrefixCode(Literals);
        group[3] = ReadPrefixCode(Literals);
        group[4] = ReadPrefixCode(DistanceCodes);
    }

    /// <summary>Reads a simple or normal code length code and builds its table (RFC 9649 §3.7.2.1); returns the table's offset.</summary>
    private int ReadPrefixCode(int alphabet)
    {
        Span<byte> lengths = _lengths.AsSpan(0, alphabet);
        lengths.Clear();
        if (ReadBits(1) != 0)
        {
            int symbols = (int)ReadBits(1) + 1;
            int first = (int)ReadBits(ReadBits(1) == 0 ? 1 : 8);
            if (first < alphabet)
            {
                lengths[first] = 1;
            }

            if (symbols == 2)
            {
                int second = (int)ReadBits(8);
                if (second < alphabet)
                {
                    lengths[second] = 1;
                }
            }
        }
        else
        {
            Span<byte> codeLengths = stackalloc byte[19];
            codeLengths.Clear();
            int codes = (int)ReadBits(4) + 4;
            for (int i = 0; i < codes; i++)
            {
                codeLengths[CodeLengthOrder[i]] = (byte)ReadBits(3);
            }

            int mark = _used;
            int table = Build(codeLengths);
            int max = alphabet;
            if (ReadBits(1) != 0)
            {
                int bits = 2 + (2 * (int)ReadBits(3));
                max = 2 + (int)ReadBits(bits);
                if (max > alphabet)
                {
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A prefix code reads {max} code lengths for an alphabet of {alphabet} (RFC 9649 §3.7.2.1.2)."));
                }
            }

            int symbol = 0;
            int previous = 8;
            while (symbol < alphabet && max-- > 0)
            {
                int length = ReadSymbol(table);
                if (length < 16)
                {
                    lengths[symbol++] = (byte)length;
                    if (length != 0)
                    {
                        previous = length;
                    }

                    continue;
                }

                int repeat = length switch
                {
                    16 => 3 + (int)ReadBits(2),
                    17 => 3 + (int)ReadBits(3),
                    _ => 11 + (int)ReadBits(7),
                };
                if (symbol + repeat > alphabet)
                {
                    throw new InvalidDataException("A repeated code length runs past the end of the alphabet (RFC 9649 §3.7.2.1.2).");
                }

                lengths.Slice(symbol, repeat).Fill((byte)(length == 16 ? previous : 0));
                symbol += repeat;
            }

            _used = mark;
        }

        if (Overrun)
        {
            throw Truncated();
        }

        return Build(lengths);
    }

    /// <summary>
    /// Builds the two-level table of a canonical prefix code from its code lengths; returns its offset in the table buffer. An entry
    /// is <c>bits &lt;&lt; 16 | symbol</c>, or for a root entry with longer codes <c>(0x80 | sub-table bits) &lt;&lt; 16 | sub-table offset</c>.
    /// </summary>
    /// <exception cref="InvalidDataException">The code is empty, over-subscribed or incomplete (RFC 9649 §3.7.2.1).</exception>
    private int Build(scoped ReadOnlySpan<byte> lengths)
    {
        Span<int> count = stackalloc int[16];
        count.Clear();
        int symbols = 0;
        int last = 0;
        for (int s = 0; s < lengths.Length; s++)
        {
            int length = lengths[s];
            count[length]++;
            if (length != 0)
            {
                symbols++;
                last = s;
            }
        }

        int offset = _used;
        if (symbols == 0)
        {
            throw new InvalidDataException("A prefix code has no symbol (RFC 9649 §3.7.2.1).");
        }

        if (symbols == 1)
        {
            Reserve(1 << RootBits).Fill(last);
            return offset;
        }

        int left = 1;
        for (int length = 1; length < 16; length++)
        {
            left = (left << 1) - count[length];
            if (left < 0)
            {
                throw new InvalidDataException("A prefix code is over-subscribed (RFC 9649 §3.7.2.1).");
            }
        }

        if (left != 0)
        {
            throw new InvalidDataException("A prefix code is incomplete (RFC 9649 §3.7.2.1).");
        }

        Span<int> first = stackalloc int[16];
        Span<int> next = stackalloc int[16];
        int code = 0;
        count[0] = 0;
        for (int length = 1; length < 16; length++)
        {
            code = (code + count[length - 1]) << 1;
            first[length] = code;
        }

        Span<byte> subBits = stackalloc byte[1 << RootBits];
        subBits.Clear();
        first.CopyTo(next);
        for (int s = 0; s < lengths.Length; s++)
        {
            int length = lengths[s];
            if (length > RootBits)
            {
                int reversed = Reverse(next[length]++, length);
                int root = reversed & ((1 << RootBits) - 1);
                subBits[root] = (byte)Math.Max(subBits[root], length - RootBits);
            }
        }

        int size = 1 << RootBits;
        for (int r = 0; r < subBits.Length; r++)
        {
            if (subBits[r] > 0)
            {
                size += 1 << subBits[r];
            }
        }

        Span<int> table = Reserve(size);
        int sub = 1 << RootBits;
        for (int r = 0; r < subBits.Length; r++)
        {
            if (subBits[r] > 0)
            {
                table[r] = ((0x80 | subBits[r]) << 16) | sub;
                sub += 1 << subBits[r];
            }
        }

        first.CopyTo(next);
        for (int s = 0; s < lengths.Length; s++)
        {
            int length = lengths[s];
            if (length == 0)
            {
                continue;
            }

            int reversed = Reverse(next[length]++, length);
            if (length <= RootBits)
            {
                for (int k = reversed; k < (1 << RootBits); k += 1 << length)
                {
                    table[k] = (length << 16) | s;
                }

                continue;
            }

            int link = table[reversed & ((1 << RootBits) - 1)];
            int bits = (link >> 16) & 0x7F;
            int at = link & 0xFFFF;
            for (int k = reversed >> RootBits; k < (1 << bits); k += 1 << (length - RootBits))
            {
                table[at + k] = ((length - RootBits) << 16) | s;
            }
        }

        return offset;
    }

    private static int Reverse(int code, int length)
    {
        int reversed = 0;
        for (int i = 0; i < length; i++)
        {
            reversed = (reversed << 1) | ((code >> i) & 1);
        }

        return reversed;
    }

    private Span<int> Reserve(int size)
    {
        if (_used + size > _tables.Length)
        {
            int[] larger = ArrayPool<int>.Shared.Rent(Math.Max(_used + size, _tables.Length * 2));
            _tables.AsSpan(0, _used).CopyTo(larger);
            ArrayPool<int>.Shared.Return(_tables);
            _tables = larger;
        }

        Span<int> span = _tables.AsSpan(_used, size);
        _used += size;
        return span;
    }

    /// <summary>Decodes the entropy-coded pixels (RFC 9649 §3.7.2.3) of a <paramref name="width"/>-wide image into <paramref name="image"/>.</summary>
    private void DecodePixels(scoped Span<uint> image, int width, int cacheBits, scoped ReadOnlySpan<int> groups, int metaBits, scoped ReadOnlySpan<uint> meta, int metaWidth, int height)
    {
        int cacheSize = cacheBits > 0 ? 1 << cacheBits : 0;
        uint[]? cache = cacheSize > 0 ? ArrayPool<uint>.Shared.Rent(cacheSize) : null;
        try
        {
            cache?.AsSpan(0, cacheSize).Clear();
            int shift = 32 - cacheBits;
            int mask = metaBits == 0 ? -1 : (1 << metaBits) - 1;
            int total = image.Length;
            int position = 0;
            int x = 0;
            int y = 0;
            int g = 0;
            while (position < total)
            {
                if ((x & mask) == 0)
                {
                    g = metaBits == 0 ? 0 : (int)meta[((y >> metaBits) * metaWidth) + (x >> metaBits)] * 5;
                }

                if (_count < 32)
                {
                    Fill();
                }

                int code = ReadSymbol(groups[g]);
                uint pixel;
                if (code < Literals)
                {
                    int red = ReadSymbol(groups[g + 1]);
                    int blue = ReadSymbol(groups[g + 2]);
                    int alpha = ReadSymbol(groups[g + 3]);
                    pixel = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)code << 8) | (uint)blue;
                }
                else if (code < Literals + LengthCodes)
                {
                    int length = CopyValue(code - Literals);
                    int distance = Distance(width, CopyValue(ReadSymbol(groups[g + 4])));
                    if (Overrun)
                    {
                        throw Truncated();
                    }

                    if (distance > position || length > total - position)
                    {
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A backward reference of {length} pixels at distance {distance} leaves the image at pixel {position} (RFC 9649 §3.6.2.2)."));
                    }

                    for (int i = 0; i < length; i++)
                    {
                        uint copied = image[position - distance];
                        image[position++] = copied;
                        cache?[(0x1E35A7BDu * copied) >> shift] = copied;
                    }

                    x += length;
                    while (x >= width)
                    {
                        x -= width;
                        y++;
                    }

                    if (metaBits != 0 && position < total && (x & mask) != 0)
                    {
                        g = (int)meta[((y >> metaBits) * metaWidth) + (x >> metaBits)] * 5;
                    }

                    continue;
                }
                else if (code - Literals - LengthCodes < cacheSize)
                {
                    pixel = cache![code - Literals - LengthCodes];
                }
                else
                {
                    throw new InvalidDataException("A green symbol names a color cache entry the cache does not have (RFC 9649 §3.6.2.3).");
                }

                image[position++] = pixel;
                cache?[(0x1E35A7BDu * pixel) >> shift] = pixel;

                if (++x == width)
                {
                    x = 0;
                    y++;
                }
            }

            if (Overrun)
            {
                throw Truncated();
            }
        }
        finally
        {
            if (cache is not null)
            {
                ArrayPool<uint>.Shared.Return(cache);
            }
        }
    }

    /// <summary>A length or distance from its prefix code and extra bits (RFC 9649 §3.6.2.2).</summary>
    private int CopyValue(int prefix)
    {
        if (prefix < 4)
        {
            return prefix + 1;
        }

        int extra = (prefix - 2) >> 1;
        int offset = (2 + (prefix & 1)) << extra;
        return offset + (int)ReadBits(extra) + 1;
    }

    /// <summary>The scan-line distance of a distance code (RFC 9649 §3.6.2.2.1).</summary>
    private static int Distance(int width, int code)
    {
        if (code > 120)
        {
            return code - 120;
        }

        int xi = DistanceMap[2 * (code - 1)];
        int yi = DistanceMap[(2 * (code - 1)) + 1];
        return Math.Max(xi + (yi * width), 1);
    }

    private static InvalidDataException Truncated() => new InvalidDataException("The VP8L stream ends before the image does (RFC 9649 §3.8).");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddPixels(uint a, uint b) =>
        (((a & 0xFF00FF00u) + (b & 0xFF00FF00u)) & 0xFF00FF00u) | (((a & 0x00FF00FFu) + (b & 0x00FF00FFu)) & 0x00FF00FFu);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Average2(uint a, uint b) => (((a ^ b) & 0xFEFEFEFEu) >> 1) + (a & b);

    /// <summary>The inverse predictor transform (RFC 9649 §3.5.1), in place, in scan-line order.</summary>
    private static void InversePredictor(Span<uint> image, int width, int height, int bits, uint[] modes)
    {
        int tiles = Subsample(width, bits);
        image[0] = AddPixels(image[0], 0xFF000000u);
        for (int x = 1; x < width; x++)
        {
            image[x] = AddPixels(image[x], image[x - 1]);
        }

        for (int y = 1; y < height; y++)
        {
            int row = y * width;
            image[row] = AddPixels(image[row], image[row - width]);
            int tileRow = (y >> bits) * tiles;
            for (int x = 1; x < width; x++)
            {
                int at = row + x;
                uint l = image[at - 1];
                uint t = image[at - width];
                uint predicted = ((modes[tileRow + (x >> bits)] >> 8) & 0xF) switch
                {
                    1 => l,
                    2 => t,
                    3 => image[at - width + 1],
                    4 => image[at - width - 1],
                    5 => Average2(Average2(l, image[at - width + 1]), t),
                    6 => Average2(l, image[at - width - 1]),
                    7 => Average2(l, t),
                    8 => Average2(image[at - width - 1], t),
                    9 => Average2(t, image[at - width + 1]),
                    10 => Average2(Average2(l, image[at - width - 1]), Average2(t, image[at - width + 1])),
                    11 => Select(l, t, image[at - width - 1]),
                    12 => ClampAddSubtractFull(l, t, image[at - width - 1]),
                    13 => ClampAddSubtractHalf(Average2(l, t), image[at - width - 1]),
                    _ => 0xFF000000u,
                };
                image[at] = AddPixels(image[at], predicted);
            }
        }
    }

    private static uint Select(uint l, uint t, uint tl)
    {
        int distanceToLeft = 0;
        int distanceToTop = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int a = (int)((l >> shift) & 0xFF);
            int b = (int)((t >> shift) & 0xFF);
            int c = (int)((tl >> shift) & 0xFF);
            distanceToLeft += Math.Abs(b - c);
            distanceToTop += Math.Abs(a - c);
        }

        return distanceToLeft < distanceToTop ? l : t;
    }

    private static uint ClampAddSubtractFull(uint a, uint b, uint c)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int v = (int)((a >> shift) & 0xFF) + (int)((b >> shift) & 0xFF) - (int)((c >> shift) & 0xFF);
            result |= (uint)Math.Clamp(v, 0, 255) << shift;
        }

        return result;
    }

    private static uint ClampAddSubtractHalf(uint a, uint b)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int x = (int)((a >> shift) & 0xFF);
            int y = (int)((b >> shift) & 0xFF);
            result |= (uint)Math.Clamp(x + ((x - y) / 2), 0, 255) << shift;
        }

        return result;
    }

    /// <summary>The inverse color transform (RFC 9649 §3.5.2), in place.</summary>
    private static void InverseColor(Span<uint> image, int width, int height, int bits, uint[] elements)
    {
        int tiles = Subsample(width, bits);
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int tileRow = (y >> bits) * tiles;
            for (int x = 0; x < width; x++)
            {
                uint element = elements[tileRow + (x >> bits)];
                sbyte greenToRed = (sbyte)element;
                sbyte greenToBlue = (sbyte)(element >> 8);
                sbyte redToBlue = (sbyte)(element >> 16);
                uint argb = image[row + x];
                sbyte green = (sbyte)(argb >> 8);
                int red = (int)((argb >> 16) & 0xFF);
                int blue = (int)(argb & 0xFF);
                red = (red + ((greenToRed * green) >> 5)) & 0xFF;
                blue += (greenToBlue * green) >> 5;
                blue = (blue + ((redToBlue * (sbyte)red) >> 5)) & 0xFF;
                image[row + x] = (argb & 0xFF00FF00u) | ((uint)red << 16) | (uint)blue;
            }
        }
    }

    /// <summary>The inverse subtract green transform (RFC 9649 §3.5.3), in place.</summary>
    private static void AddGreen(Span<uint> image)
    {
        for (int i = 0; i < image.Length; i++)
        {
            uint argb = image[i];
            uint green = (argb >> 8) & 0xFF;
            uint redBlue = (argb & 0x00FF00FFu) + ((green << 16) | green);
            image[i] = (argb & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
        }
    }

    /// <summary>The inverse color indexing transform (RFC 9649 §3.5.4): unbundles the indices and looks them up.</summary>
    private static void InverseColorIndexing(uint[] packed, uint[] output, int width, int height, int bits, uint[] palette)
    {
        int packedWidth = Subsample(width, bits);
        int perPixel = 8 >> bits;
        int countMask = (1 << bits) - 1;
        uint indexMask = (1u << perPixel) - 1;
        for (int y = 0; y < height; y++)
        {
            int source = y * packedWidth;
            int target = y * width;
            uint bundle = 0;
            for (int x = 0; x < width; x++)
            {
                if ((x & countMask) == 0)
                {
                    bundle = (packed[source++] >> 8) & 0xFF;
                }

                output[target + x] = palette[bundle & indexMask];
                bundle >>= perPixel;
            }
        }
    }

    private readonly bool Overrun => _count < _padding;

    private void Fill()
    {
        while (_count <= 56)
        {
            if (_position < _data.Length)
            {
                _bits |= (ulong)_data[_position++] << _count;
            }
            else
            {
                _padding += 8;
            }

            _count += 8;
        }
    }

    private uint ReadBits(int n)
    {
        if (n == 0)
        {
            return 0;
        }

        if (_count < n)
        {
            Fill();
        }

        uint value = (uint)(_bits & ((1ul << n) - 1));
        _bits >>= n;
        _count -= n;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ReadSymbol(int table)
    {
        if (_count < 15)
        {
            Fill();
        }

        int entry = _tables[table + (int)(_bits & 0xFF)];
        int bits = entry >> 16;
        if ((bits & 0x80) != 0)
        {
            _bits >>= RootBits;
            _count -= RootBits;
            entry = _tables[table + (entry & 0xFFFF) + (int)(_bits & ((1u << (bits & 0x7F)) - 1))];
            bits = entry >> 16;
        }

        _bits >>= bits;
        _count -= bits;
        return entry & 0xFFFF;
    }

    /// <summary>The (at most four) transforms of an image stream.</summary>
    [InlineArray(4)]
    private struct TransformList
    {
        private Transform _first;
    }

    /// <summary>A transform read from the stream, applied in reverse order.</summary>
    private struct Transform
    {
        public int Type;
        public int Width;
        public int Bits;
        public uint[]? Data;
    }
}
