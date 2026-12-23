using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Fonts.WebFonts;

/// <summary>
/// Rebuilds the "glyf" and "loca" tables from a WOFF2 transformed "glyf" table: the glyph header and contour, point, flag, coordinate
/// (triplet), composite, bounding box, instruction and overlap streams.
/// </summary>
/// <remarks>
/// WOFF File Format 2.0 §5.1 (transformed "glyf" table format), §5.2 (decoding of variable-length X and Y coordinates), §5.3
/// (transformed "loca" table format). Simple glyphs are written with short and repeated flags (OpenType "glyf" table); composite
/// glyphs keep their component records as stored. Each glyph is padded to four bytes. A glyph whose data is damaged or cut short is
/// written empty, with one <see cref="WebFontDiagnostics.WebFontTransformInvalid"/> for the table.
/// </remarks>
internal static class Woff2GlyfTransform
{
    private const int HeaderLength = 36;
    private const short CompositeContours = -1;

    // Composite component flags (OpenType "glyf" table).
    private const ushort ArgWords = 0x0001;
    private const ushort HaveScale = 0x0008;
    private const ushort MoreComponents = 0x0020;
    private const ushort HaveXAndYScale = 0x0040;
    private const ushort HaveTwoByTwo = 0x0080;
    private const ushort HaveInstructions = 0x0100;

    // Simple glyph flags (OpenType "glyf" table).
    private const byte OnCurve = 0x01;
    private const byte XShort = 0x02;
    private const byte YShort = 0x04;
    private const byte Repeat = 0x08;
    private const byte XSameOrPositive = 0x10;
    private const byte YSameOrPositive = 0x20;
    private const byte OverlapSimple = 0x40;

    /// <summary>The rebuilt tables.</summary>
    /// <param name="Glyf">The "glyf" table.</param>
    /// <param name="Loca">The "loca" table, in <paramref name="LongOffsets"/> format.</param>
    /// <param name="LongOffsets">Whether "loca" holds 32-bit offsets (<c>head.indexToLocFormat</c> 1).</param>
    /// <param name="XMins">Each glyph's <c>xMin</c> (0 for an empty glyph), for the "hmtx" transform.</param>
    internal sealed record Result(byte[] Glyf, byte[] Loca, bool LongOffsets, short[] XMins);

    /// <summary>Rebuilds "glyf" and "loca".</summary>
    /// <param name="data">The transformed "glyf" table.</param>
    /// <param name="headIndexFormat">The font's <c>head.indexToLocFormat</c>, or <see langword="null"/> without "head".</param>
    /// <param name="context">The limits and the diagnostics sink.</param>
    /// <param name="tooLarge">Set when the output exceeds <see cref="FontProgramContext.MaxDecodedWebFontLength"/>.</param>
    /// <returns>The tables, or <see langword="null"/> when the header is unreadable or the output exceeds the limit.</returns>
    public static Result? Reconstruct(ReadOnlySpan<byte> data, int? headIndexFormat, FontProgramContext context, out bool tooLarge)
    {
        tooLarge = false;
        if (data.Length < HeaderLength)
        {
            Report(context, string.Create(CultureInfo.InvariantCulture, $"The transformed glyf table is {data.Length} bytes, shorter than its 36-byte header; glyf and loca are left out"));
            return null;
        }

        ushort optionFlags = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        int numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        int indexFormat = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (indexFormat > 1)
        {
            Report(context, string.Create(CultureInfo.InvariantCulture, $"The transformed glyf table's indexFormat is {indexFormat}, neither 0 nor 1; long offsets are written"));
            indexFormat = 1;
        }

        if (headIndexFormat is { } head && head != indexFormat)
        {
            Report(context, string.Create(CultureInfo.InvariantCulture, $"The transformed glyf table's indexFormat is {indexFormat}, but head.indexToLocFormat is {head}; head is set to the format of the rebuilt loca"));
        }

        int bitmapLength = 4 * ((numGlyphs + 31) / 32);
        int overlapLength = (optionFlags & 1) != 0 ? (numGlyphs + 7) / 8 : 0;
        Span<long> sizes = stackalloc long[7];
        for (int i = 0; i < 7; i++)
        {
            sizes[i] = BinaryPrimitives.ReadUInt32BigEndian(data[(8 + (4 * i))..]);
        }

        long declared = overlapLength;
        foreach (long size in sizes)
        {
            declared += size;
        }

        if (declared > data.Length - HeaderLength)
        {
            Report(context, string.Create(CultureInfo.InvariantCulture, $"The transformed glyf table's streams declare {declared} bytes, but {data.Length - HeaderLength} follow its header; each stream is cut to the bytes present"));
        }

        if (sizes[5] < bitmapLength)
        {
            Report(context, string.Create(CultureInfo.InvariantCulture, $"The transformed glyf table's bboxStreamSize is {sizes[5]}, smaller than its {bitmapLength}-byte bboxBitmap; the missing bits are read as 0"));
        }

        ReadOnlySpan<byte> rest = data[HeaderLength..];
        ReadOnlySpan<byte> nContours = Take(ref rest, sizes[0]);
        ReadOnlySpan<byte> nPoints = Take(ref rest, sizes[1]);
        ReadOnlySpan<byte> flags = Take(ref rest, sizes[2]);
        ReadOnlySpan<byte> glyphs = Take(ref rest, sizes[3]);
        ReadOnlySpan<byte> composites = Take(ref rest, sizes[4]);
        ReadOnlySpan<byte> bboxes = Take(ref rest, sizes[5]);
        ReadOnlySpan<byte> instructions = Take(ref rest, sizes[6]);
        ReadOnlySpan<byte> overlap = Take(ref rest, overlapLength);
        ReadOnlySpan<byte> bitmap = bboxes[..Math.Min(bitmapLength, bboxes.Length)];
        var streams = new Streams(
            new Woff2Reader(nContours),
            new Woff2Reader(nPoints),
            new Woff2Reader(flags),
            new Woff2Reader(glyphs),
            new Woff2Reader(composites),
            new Woff2Reader(bboxes[bitmap.Length..]),
            new Woff2Reader(instructions));

        var output = new ArrayBufferWriter<byte>(Math.Min(data.Length * 2, 1 << 20) + 64);
        var offsets = new long[numGlyphs + 1];
        var xMins = new short[numGlyphs];
        var points = new List<Point>();
        string? damage = null;
        for (int glyph = 0; glyph < numGlyphs; glyph++)
        {
            offsets[glyph] = output.WrittenCount;
            bool hasBox = Bit(bitmap, glyph);
            bool overlaps = Bit(overlap, glyph);
            int start = output.WrittenCount;
            string? problem = WriteGlyph(ref streams, output, glyph, hasBox, overlaps, points, context, out short xMin);
            if (problem is not null)
            {
                damage ??= string.Create(CultureInfo.InvariantCulture, $"glyph {glyph} {problem}");
                Truncate(output, start);
                xMin = 0;
            }

            xMins[glyph] = xMin;
            int padding = (-output.WrittenCount) & 3;
            output.GetSpan(padding)[..padding].Clear();
            output.Advance(padding);
            if (output.WrittenCount > context.MaxDecodedWebFontLength)
            {
                context.Report(WebFontDiagnostics.WebFontTooLarge, DiagnosticSeverity.Error,
                    string.Create(CultureInfo.InvariantCulture, $"The rebuilt glyf table would be larger than the limit of {context.MaxDecodedWebFontLength} bytes (FontProgramContext.MaxDecodedWebFontLength); the font is not decoded."));
                tooLarge = true;
                return null;
            }
        }

        offsets[numGlyphs] = output.WrittenCount;
        if (damage is not null)
        {
            Report(context, $"In the transformed glyf table, {damage}; damaged glyphs are left empty");
        }

        bool longOffsets = indexFormat == 1;
        if (!longOffsets && output.WrittenCount > 0x1FFFE)
        {
            context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Information,
                string.Create(CultureInfo.InvariantCulture, $"The rebuilt glyf table is {output.WrittenCount} bytes, too long for the short loca format its indexFormat asks for (WOFF File Format 2.0 §5.3); long offsets are written and head is set to match."));
            longOffsets = true;
        }

        var loca = new byte[(numGlyphs + 1) * (longOffsets ? 4 : 2)];
        for (int i = 0; i <= numGlyphs; i++)
        {
            if (longOffsets)
            {
                BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(4 * i), (uint)offsets[i]);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(loca.AsSpan(2 * i), (ushort)(offsets[i] / 2));
            }
        }

        return new Result(output.WrittenSpan.ToArray(), loca, longOffsets, xMins);
    }

    /// <summary>Reads each glyph's <c>xMin</c> from an untransformed "glyf" and "loca" pair, for an "hmtx" transform over them.</summary>
    /// <param name="glyf">The "glyf" table.</param>
    /// <param name="loca">The "loca" table.</param>
    /// <param name="longOffsets">Whether "loca" holds 32-bit offsets.</param>
    /// <param name="numGlyphs">The glyph count.</param>
    /// <returns>The values; 0 for an empty or unreadable glyph.</returns>
    public static short[] ReadXMins(ReadOnlySpan<byte> glyf, ReadOnlySpan<byte> loca, bool longOffsets, int numGlyphs)
    {
        var xMins = new short[numGlyphs];
        int width = longOffsets ? 4 : 2;
        for (int i = 0; i < numGlyphs && ((i + 2) * width) <= loca.Length; i++)
        {
            long start = longOffsets ? BinaryPrimitives.ReadUInt32BigEndian(loca[(i * 4)..]) : 2L * BinaryPrimitives.ReadUInt16BigEndian(loca[(i * 2)..]);
            long end = longOffsets ? BinaryPrimitives.ReadUInt32BigEndian(loca[((i + 1) * 4)..]) : 2L * BinaryPrimitives.ReadUInt16BigEndian(loca[((i + 1) * 2)..]);
            if (end - start >= 10 && end <= glyf.Length)
            {
                xMins[i] = BinaryPrimitives.ReadInt16BigEndian(glyf[(int)(start + 2)..]);
            }
        }

        return xMins;
    }

    /// <summary>Writes one glyph, or returns what is wrong with it.</summary>
    private static string? WriteGlyph(ref Streams streams, ArrayBufferWriter<byte> output, int glyph, bool hasBox, bool overlaps, List<Point> points, FontProgramContext context, out short xMin)
    {
        xMin = 0;
        if (!streams.Contours.TryReadInt16(out short contours))
        {
            return "has no entry in nContourStream";
        }

        if (contours == 0)
        {
            if (hasBox)
            {
                _ = streams.Boxes.TryReadBytes(8, out _);
                return "is empty but has an explicit bounding box";
            }

            return null;
        }

        if (contours == CompositeContours)
        {
            return WriteComposite(ref streams, output, hasBox, out xMin);
        }

        if (contours < 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"has {contours} contours");
        }

        return WriteSimple(ref streams, output, contours, hasBox, overlaps, points, context, out xMin);
    }

    private static string? WriteSimple(ref Streams streams, ArrayBufferWriter<byte> output, int contours, bool hasBox, bool overlaps, List<Point> points, FontProgramContext context, out short xMin)
    {
        xMin = 0;
        Span<byte> header = output.GetSpan(10 + (2 * contours));
        int total = 0;
        for (int c = 0; c < contours; c++)
        {
            if (!streams.Points.TryRead255UInt16(out ushort count))
            {
                return "has no entry in nPointsStream";
            }

            total += count;
            if (total > context.MaxGlyphPoints || total > streams.Flags.Remaining)
            {
                return string.Create(CultureInfo.InvariantCulture, $"has {total} points or more, more than the flag stream or the point limit allows");
            }

            BinaryPrimitives.WriteUInt16BigEndian(header[(10 + (2 * c))..], (ushort)(total - 1));
        }

        if (!streams.Flags.TryReadBytes(total, out ReadOnlySpan<byte> pointFlags))
        {
            return "runs past the end of flagStream";
        }

        points.Clear();
        int x = 0, y = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (byte flag in pointFlags)
        {
            if (!TryReadTriplet(ref streams.Glyphs, flag, out int dx, out int dy))
            {
                return "runs past the end of glyphStream";
            }

            if (dx is < short.MinValue or > short.MaxValue || dy is < short.MinValue or > short.MaxValue)
            {
                return "has a coordinate step outside the 16-bit range";
            }

            x += dx;
            y += dy;
            points.Add(new Point(dx, dy, (flag & 0x80) == 0));
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        if (!streams.Glyphs.TryRead255UInt16(out ushort instructionLength))
        {
            return "has no instruction length in glyphStream";
        }

        if (!streams.Instructions.TryReadBytes(instructionLength, out ReadOnlySpan<byte> instructions))
        {
            return "runs past the end of instructionStream";
        }

        if (hasBox)
        {
            if (!TryReadBox(ref streams.Boxes, out minX, out minY, out maxX, out maxY))
            {
                return "runs past the end of bboxStream";
            }
        }
        else if (total == 0)
        {
            minX = minY = maxX = maxY = 0;
        }
        else if (minX < short.MinValue || minY < short.MinValue || maxX > short.MaxValue || maxY > short.MaxValue)
        {
            return "has a point outside the 16-bit coordinate range";
        }

        xMin = (short)minX;
        BinaryPrimitives.WriteInt16BigEndian(header, (short)contours);
        BinaryPrimitives.WriteInt16BigEndian(header[2..], (short)minX);
        BinaryPrimitives.WriteInt16BigEndian(header[4..], (short)minY);
        BinaryPrimitives.WriteInt16BigEndian(header[6..], (short)maxX);
        BinaryPrimitives.WriteInt16BigEndian(header[8..], (short)maxY);
        output.Advance(10 + (2 * contours));
        Write16(output, instructionLength);
        output.Write(instructions);
        WritePoints(output, points, overlaps);
        return null;
    }

    private static string? WriteComposite(ref Streams streams, ArrayBufferWriter<byte> output, bool hasBox, out short xMin)
    {
        xMin = 0;
        int start = streams.Composites.Position;
        bool instructed = false;
        ushort flags;
        do
        {
            if (!streams.Composites.TryReadUInt16(out flags) || !streams.Composites.TryReadUInt16(out _))
            {
                return "runs past the end of compositeStream";
            }

            int arguments = (flags & ArgWords) != 0 ? 4 : 2;
            int transform = (flags & HaveScale) != 0 ? 2 : (flags & HaveXAndYScale) != 0 ? 4 : (flags & HaveTwoByTwo) != 0 ? 8 : 0;
            if (!streams.Composites.TryReadBytes(arguments + transform, out _))
            {
                return "runs past the end of compositeStream";
            }

            instructed |= (flags & HaveInstructions) != 0;
        }
        while ((flags & MoreComponents) != 0);

        int end = streams.Composites.Position;
        streams.Composites.Position = start;
        _ = streams.Composites.TryReadBytes(end - start, out ReadOnlySpan<byte> components);
        if (!hasBox)
        {
            return "is a composite glyph without an explicit bounding box";
        }

        if (!TryReadBox(ref streams.Boxes, out int minX, out int minY, out int maxX, out int maxY))
        {
            return "runs past the end of bboxStream";
        }

        ushort instructionLength = 0;
        ReadOnlySpan<byte> instructions = default;
        if (instructed)
        {
            if (!streams.Glyphs.TryRead255UInt16(out instructionLength))
            {
                return "has no instruction length in glyphStream";
            }

            if (!streams.Instructions.TryReadBytes(instructionLength, out instructions))
            {
                return "runs past the end of instructionStream";
            }
        }

        xMin = (short)minX;
        Write16(output, unchecked((ushort)CompositeContours));
        Write16(output, (ushort)minX);
        Write16(output, (ushort)minY);
        Write16(output, (ushort)maxX);
        Write16(output, (ushort)maxY);
        output.Write(components);
        if (instructed)
        {
            Write16(output, instructionLength);
            output.Write(instructions);
        }

        return null;
    }

    /// <summary>
    /// Decodes one point's coordinate step from its flag byte (§5.2, Table "Triplet Encoding"): the low seven bits select how many
    /// bytes follow and how they split into dx and dy; bit 7 is set for an off-curve point.
    /// </summary>
    private static bool TryReadTriplet(ref Woff2Reader glyphs, byte flag, out int dx, out int dy)
    {
        dx = dy = 0;
        int index = flag & 0x7F;
        int length = index < 84 ? 1 : index < 120 ? 2 : index < 124 ? 3 : 4;
        if (!glyphs.TryReadBytes(length, out ReadOnlySpan<byte> b))
        {
            return false;
        }

        if (index < 10)
        {
            dy = WithSign(index, ((index & 14) << 7) + b[0]);
        }
        else if (index < 20)
        {
            dx = WithSign(index, (((index - 10) & 14) << 7) + b[0]);
        }
        else if (index < 84)
        {
            int b0 = index - 20;
            dx = WithSign(index, 1 + (b0 & 0x30) + (b[0] >> 4));
            dy = WithSign(index >> 1, 1 + ((b0 & 0x0C) << 2) + (b[0] & 0x0F));
        }
        else if (index < 120)
        {
            int b0 = index - 84;
            dx = WithSign(index, 1 + ((b0 / 12) << 8) + b[0]);
            dy = WithSign(index >> 1, 1 + (((b0 % 12) >> 2) << 8) + b[1]);
        }
        else if (index < 124)
        {
            dx = WithSign(index, (b[0] << 4) + (b[1] >> 4));
            dy = WithSign(index >> 1, ((b[1] & 0x0F) << 8) + b[2]);
        }
        else
        {
            dx = WithSign(index, (b[0] << 8) + b[1]);
            dy = WithSign(index >> 1, (b[2] << 8) + b[3]);
        }

        return true;
    }

    private static int WithSign(int flag, int value) => (flag & 1) != 0 ? value : -value;

    private static bool TryReadBox(ref Woff2Reader boxes, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = maxX = maxY = 0;
        if (!boxes.TryReadInt16(out short a) || !boxes.TryReadInt16(out short b) || !boxes.TryReadInt16(out short c) || !boxes.TryReadInt16(out short d))
        {
            return false;
        }

        (minX, minY, maxX, maxY) = (a, b, c, d);
        return true;
    }

    /// <summary>Writes the flags (runs compressed with REPEAT), then the x and y steps, short where they fit.</summary>
    private static void WritePoints(ArrayBufferWriter<byte> output, List<Point> points, bool overlaps)
    {
        int count = points.Count;
        byte[] flags = ArrayPool<byte>.Shared.Rent(Math.Max(count, 1));
        try
        {
            for (int i = 0; i < count; i++)
            {
                Point p = points[i];
                byte f = p.OnCurve ? OnCurve : (byte)0;
                f |= p.Dx == 0 ? XSameOrPositive : (p.Dx is >= -255 and <= 255 ? (byte)(XShort | (p.Dx > 0 ? XSameOrPositive : 0)) : (byte)0);
                f |= p.Dy == 0 ? YSameOrPositive : (p.Dy is >= -255 and <= 255 ? (byte)(YShort | (p.Dy > 0 ? YSameOrPositive : 0)) : (byte)0);
                if (i == 0 && overlaps)
                {
                    f |= OverlapSimple;
                }

                flags[i] = f;
            }

            for (int i = 0; i < count;)
            {
                int run = 1;
                while (i + run < count && flags[i + run] == flags[i] && run < 256)
                {
                    run++;
                }

                if (run > 1)
                {
                    WriteByte(output, (byte)(flags[i] | Repeat));
                    WriteByte(output, (byte)(run - 1));
                }
                else
                {
                    WriteByte(output, flags[i]);
                }

                i += run;
            }

            for (int axis = 0; axis < 2; axis++)
            {
                foreach (Point p in points)
                {
                    int step = axis == 0 ? p.Dx : p.Dy;
                    if (step == 0)
                    {
                        continue;
                    }

                    if (step is >= -255 and <= 255)
                    {
                        WriteByte(output, (byte)Math.Abs(step));
                    }
                    else
                    {
                        Write16(output, (ushort)(short)step);
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(flags);
        }
    }

    private static void WriteByte(ArrayBufferWriter<byte> output, byte value)
    {
        output.GetSpan(1)[0] = value;
        output.Advance(1);
    }

    private static void Write16(ArrayBufferWriter<byte> output, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(output.GetSpan(2), value);
        output.Advance(2);
    }

    /// <summary>Drops what a damaged glyph wrote, back to <paramref name="length"/>.</summary>
    private static void Truncate(ArrayBufferWriter<byte> output, int length)
    {
        if (output.WrittenCount == length)
        {
            return;
        }

        byte[] kept = output.WrittenSpan[..length].ToArray();
        output.ResetWrittenCount();
        output.Write(kept);
    }

    private static bool Bit(ReadOnlySpan<byte> bitmap, int index) => (index >> 3) < bitmap.Length && (bitmap[index >> 3] & (0x80 >> (index & 7))) != 0;

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> rest, long size)
    {
        int length = (int)Math.Min(size, rest.Length);
        ReadOnlySpan<byte> taken = rest[..length];
        rest = rest[length..];
        return taken;
    }

    private static void Report(FontProgramContext context, string message) =>
        context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning, $"{message} (WOFF File Format 2.0 §5.1).");

    private readonly record struct Point(int Dx, int Dy, bool OnCurve);

    /// <summary>The eight streams of a transformed "glyf" table, each read in step with the glyphs.</summary>
    private ref struct Streams(Woff2Reader contours, Woff2Reader points, Woff2Reader flags, Woff2Reader glyphs, Woff2Reader composites, Woff2Reader boxes, Woff2Reader instructions)
    {
        public Woff2Reader Contours = contours;
        public Woff2Reader Points = points;
        public Woff2Reader Flags = flags;
        public Woff2Reader Glyphs = glyphs;
        public Woff2Reader Composites = composites;
        public Woff2Reader Boxes = boxes;
        public Woff2Reader Instructions = instructions;
    }
}
