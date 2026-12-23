using System.Buffers.Binary;
using System.Globalization;
using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Fonts.WebFonts;

/// <summary>
/// Writes the sfnt file a web font decodes to: one font's table directory and tables, or a TrueType collection whose fonts share
/// tables. Tables go in ascending tag order, each at a four-byte boundary and zero-padded, with their checksums and
/// <c>head.checkSumAdjustment</c> computed.
/// </summary>
/// <remarks>
/// WOFF File Format 1.0 §5 (the sfnt table directory rebuilt in ascending tag order, tables padded to four bytes) and WOFF File Format
/// 2.0 §4.1, §4.2 and §5 (the same, a collection written as a version 1.0 TTC header); the OpenType specification, "OpenType font
/// file", for the offset table, <c>searchRange</c>, <c>entrySelector</c>, <c>rangeShift</c> and the checksums.
/// </remarks>
internal static class SfntWriter
{
    private const uint HeadTag = 0x68656164;
    private const uint CollectionTag = 0x74746366;
    private const uint ChecksumMagic = 0xB1B0AFBA;

    /// <summary>One table of a decoded font. Fonts of a collection that share a table share its <see cref="Data"/> array.</summary>
    internal readonly record struct Table(uint Tag, byte[] Data);

    /// <summary>One font of the decoded file: its sfnt version and its tables.</summary>
    internal sealed record Font(uint Flavor, List<Table> Tables);

    /// <summary>Writes one font, or a collection when there is more than one.</summary>
    /// <param name="fonts">The fonts; a "head" table's array is written to (its <c>checkSumAdjustment</c>), so it must be the decoder's own.</param>
    /// <param name="context">The limit and the diagnostics sink.</param>
    /// <returns>The file, or <see langword="null"/> when it would exceed the limit.</returns>
    public static byte[]? Write(IReadOnlyList<Font> fonts, FontProgramContext context)
    {
        bool collection = fonts.Count > 1;
        long length = collection ? 12 + (4L * fonts.Count) : 0;
        var offsets = new Dictionary<byte[], long>(ReferenceEqualityComparer.Instance);
        foreach (Font font in fonts)
        {
            font.Tables.Sort(static (a, b) => a.Tag.CompareTo(b.Tag));
            length += 12 + (16L * font.Tables.Count);
        }

        foreach (Font font in fonts)
        {
            foreach (Table table in font.Tables)
            {
                if (!offsets.ContainsKey(table.Data))
                {
                    offsets[table.Data] = length;
                    length += Padded(table.Data.Length);
                }
            }
        }

        if (length > context.MaxDecodedWebFontLength || length > Array.MaxLength)
        {
            context.Report(WebFontDiagnostics.WebFontTooLarge, DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"The decoded font would be {length} bytes, more than the limit of {context.MaxDecodedWebFontLength} (FontProgramContext.MaxDecodedWebFontLength); it is not decoded."));
            return null;
        }

        var output = new byte[length];
        foreach (Font font in fonts)
        {
            foreach (Table table in font.Tables)
            {
                if (table.Tag == HeadTag && table.Data.Length >= 12)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(table.Data.AsSpan(8), 0);
                }
            }
        }

        foreach ((byte[] data, long offset) in offsets)
        {
            data.CopyTo(output.AsSpan((int)offset));
        }

        int directory = collection ? 12 + (4 * fonts.Count) : 0;
        if (collection)
        {
            BinaryPrimitives.WriteUInt32BigEndian(output, CollectionTag);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), 0x00010000);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(8), (uint)fonts.Count);
        }

        var adjusted = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        for (int f = 0; f < fonts.Count; f++)
        {
            Font font = fonts[f];
            if (collection)
            {
                BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(12 + (4 * f)), (uint)directory);
            }

            Span<byte> header = output.AsSpan(directory, 12 + (16 * font.Tables.Count));
            int count = font.Tables.Count;
            int selector = count == 0 ? 0 : 31 - int.LeadingZeroCount(count);
            int searchRange = 16 << selector;
            BinaryPrimitives.WriteUInt32BigEndian(header, font.Flavor);
            BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)count);
            BinaryPrimitives.WriteUInt16BigEndian(header[6..], (ushort)searchRange);
            BinaryPrimitives.WriteUInt16BigEndian(header[8..], (ushort)selector);
            BinaryPrimitives.WriteUInt16BigEndian(header[10..], (ushort)((16 * count) - searchRange));
            uint sum = 0;
            long headOffset = -1;
            byte[]? head = null;
            for (int i = 0; i < count; i++)
            {
                Table table = font.Tables[i];
                long offset = offsets[table.Data];
                uint checksum = Checksum(output.AsSpan((int)offset, Padded(table.Data.Length)));
                Span<byte> record = header.Slice(12 + (16 * i), 16);
                BinaryPrimitives.WriteUInt32BigEndian(record, table.Tag);
                BinaryPrimitives.WriteUInt32BigEndian(record[4..], checksum);
                BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)offset);
                BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)table.Data.Length);
                sum += checksum;
                if (table.Tag == HeadTag && table.Data.Length >= 12)
                {
                    headOffset = offset;
                    head = table.Data;
                }
            }

            sum += Checksum(header);
            if (head is not null && adjusted.Add(head))
            {
                BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan((int)headOffset + 8), ChecksumMagic - sum);
            }

            directory += header.Length;
        }

        return output;
    }

    /// <summary>The OpenType table checksum: the sum of the big-endian 32-bit words, the last one zero-padded.</summary>
    /// <param name="data">The table.</param>
    /// <returns>The checksum.</returns>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        int i = 0;
        for (; i + 4 <= data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        }

        if (i < data.Length)
        {
            Span<byte> last = stackalloc byte[4];
            last.Clear();
            data[i..].CopyTo(last);
            sum += BinaryPrimitives.ReadUInt32BigEndian(last);
        }

        return sum;
    }

    /// <summary>A length rounded up to a multiple of four.</summary>
    /// <param name="length">The length.</param>
    /// <returns>The padded length.</returns>
    public static int Padded(int length) => (length + 3) & ~3;
}
