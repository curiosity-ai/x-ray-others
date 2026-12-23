using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace XRay.Publisher.Internal;

/// <summary>Reads the two property sets of a compound file ([MS-OLEPS]): title, author, dates and custom properties.</summary>
internal static class PropertySets
{
    private const int MaxProperties = 10_000;

    public static void Read(CompoundFile file, PublisherProperties target, ReadContext context)
    {
        foreach (var (name, isSummary) in ((string, bool)[])[("\u0005SummaryInformation", true), ("\u0005DocumentSummaryInformation", false)])
        {
            try
            {
                if (file.Read(name, context.Token, 1 << 24) is { } data)
                {
                    Read(data, isSummary, target);
                }
            }
            catch (PublisherFormatException)
            {
                context.Warn("The document properties are damaged and were not read.");
            }
        }
    }

    private static void Read(ReadOnlySpan<byte> data, bool isSummary, PublisherProperties target)
    {
        var sections = Math.Min(U32(data, 24), 2);
        for (var i = 0; i < sections; i++)
        {
            var offset = U32(data, 28 + (20 * i) + 16);
            if (offset >= data.Length)
            {
                continue;
            }

            var section = data[(int)offset..];
            var count = Math.Min(U32(section, 4), MaxProperties);
            var encoding = Encoding.Latin1;
            for (var pass = 0; pass < 2; pass++)
            {
                Dictionary<uint, string>? names = null;
                for (var p = 0L; p < count; p++)
                {
                    uint id = U32(section, 8 + (8 * p)), at = U32(section, 12 + (8 * p));
                    if (at >= section.Length)
                    {
                        continue;
                    }

                    var value = section[(int)at..];
                    if (pass == 0)
                    {
                        // The code page of strings may stand after them.
                        if (id == 1 && U32(value, 0) == 2)
                        {
                            encoding = EncodingOf((ushort)U32(value, 4));
                        }

                        continue;
                    }

                    if (isSummary)
                    {
                        Summary(id, value, encoding, target);
                    }
                    else if (i == 0)
                    {
                        Document(id, value, encoding, target);
                    }
                    else if (id > 1 && Text(value, encoding) is { } text)
                    {
                        names ??= Names(section, count, encoding);
                        if (names.TryGetValue(id, out var name))
                        {
                            target.AddCustom(name, text);
                        }
                    }
                }
            }
        }
    }

    private static void Summary(uint id, ReadOnlySpan<byte> value, Encoding encoding, PublisherProperties target)
    {
        switch (id)
        {
            case 2:
                target.Title = Text(value, encoding);
                break;
            case 3:
                target.Subject = Text(value, encoding);
                break;
            case 4:
                target.Author = Text(value, encoding);
                break;
            case 5:
                target.Keywords = Text(value, encoding);
                break;
            case 6:
                target.Description = Text(value, encoding);
                break;
            case 7:
                target.Template = Text(value, encoding);
                break;
            case 8:
                target.LastModifiedBy = Text(value, encoding);
                break;
            case 12:
                target.Created = Date(value);
                break;
            case 13:
                target.Modified = Date(value);
                break;
            case 18:
                target.Application = Text(value, encoding);
                break;
        }
    }

    private static void Document(uint id, ReadOnlySpan<byte> value, Encoding encoding, PublisherProperties target)
    {
        switch (id)
        {
            case 2:
                target.Category = Text(value, encoding);
                break;
            case 14:
                target.Manager = Text(value, encoding);
                break;
            case 15:
                target.Company = Text(value, encoding);
                break;
        }
    }

    /// <summary>The dictionary, property 0, which names the custom properties.</summary>
    private static Dictionary<uint, string> Names(ReadOnlySpan<byte> section, long count, Encoding encoding)
    {
        var names = new Dictionary<uint, string>();
        for (var p = 0L; p < count; p++)
        {
            var at = U32(section, 12 + (8 * p));
            if (U32(section, 8 + (8 * p)) != 0 || at >= section.Length)
            {
                continue;
            }

            var isWide = encoding.CodePage == 1200;
            var entries = Math.Min(U32(section, at), MaxProperties);
            long position = at + 4L;
            for (var i = 0; i < entries && position + 8 <= section.Length; i++)
            {
                var id = U32(section, position);
                var length = U32(section, position + 4) * (isWide ? 2L : 1);
                position += 8;
                if (length > section.Length - position)
                {
                    break;
                }

                names.TryAdd(id, encoding.GetString(section.Slice((int)position, (int)length)).TrimEnd('\0'));
                position += isWide ? (length + 3) & ~3 : length;
            }

            break;
        }

        return names;
    }

    /// <summary>A value as text; null for a type that has none.</summary>
    private static string? Text(ReadOnlySpan<byte> value, Encoding encoding)
    {
        switch (U32(value, 0) & 0xFFFF)
        {
            case 2:
                return ((short)U32(value, 4)).ToString(CultureInfo.InvariantCulture);
            case 3 or 22:
                return ((int)U32(value, 4)).ToString(CultureInfo.InvariantCulture);
            case 5 when value.Length >= 12:
                return BinaryPrimitives.ReadDoubleLittleEndian(value[4..]).ToString("R", CultureInfo.InvariantCulture);
            case 11:
                return (ushort)U32(value, 4) != 0 ? "true" : "false";
            case 30:
                return String(value, U32(value, 4), encoding);
            case 31:
                return String(value, U32(value, 4) * 2L, Encoding.Unicode);
            case 64:
                return Date(value)?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            default:
                return null;
        }

        static string String(ReadOnlySpan<byte> value, long length, Encoding encoding)
        {
            var text = value.Length <= 8 ? "" : encoding.GetString(value.Slice(8, (int)Math.Min(length, value.Length - 8)));
            var end = text.IndexOf('\0');
            return end < 0 ? text : text[..end];
        }
    }

    private static DateTimeOffset? Date(ReadOnlySpan<byte> value)
    {
        if (value.Length < 12 || U32(value, 0) != 64)
        {
            return null;
        }

        // The number of 100 nanoseconds since 1601. A small one is a length of time, or no date at all.
        var ticks = BinaryPrimitives.ReadInt64LittleEndian(value[4..]);
        return ticks > TimeSpan.TicksPerDay * 366 && ticks < DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks ? DateTimeOffset.FromFileTime(ticks).ToUniversalTime() : null;
    }

    private static Encoding EncodingOf(int codePage) => codePage switch
    {
        1200 => Encoding.Unicode,
        65001 => Encoding.UTF8,
        _ => CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1,
    };

    private static uint U32(ReadOnlySpan<byte> data, long offset) =>
        offset >= 0 && offset + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[(int)offset..]) : 0;
}
