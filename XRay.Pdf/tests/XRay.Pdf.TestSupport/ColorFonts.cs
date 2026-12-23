using System.Buffers.Binary;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// The color font subsets of <c>tests/Corpus/color-fonts/</c>, licensed under the SIL Open Font License 1.1 (the
/// license texts are beside them): Bungee Color with COLR version 0 and CPAL, and Noto Color Emoji with COLR version 1, CBDT/CBLC
/// and sbix (the CBDT strike rewritten as an sbix strike over empty glyf outlines).
/// </summary>
public static class ColorFonts
{
    /// <summary>Gets Bungee Color, <c>H</c> and <c>I</c>: COLR version 0, two layers each, CPAL with nine palettes.</summary>
    public static ReadOnlyMemory<byte> BungeeColor { get; } = Load("bungee-color-colrv0.ttf");

    /// <summary>Gets Noto Color Emoji (COLR version 1): U+1F600, U+2764, the family ZWJ sequences, space and ZWJ.</summary>
    public static ReadOnlyMemory<byte> NotoColrV1 { get; } = Load("noto-color-emoji-colrv1.ttf");

    /// <summary>Gets Noto Color Emoji (CBDT/CBLC, no outlines), the same characters: one 109 ppem strike of PNG images.</summary>
    public static ReadOnlyMemory<byte> NotoCbdt { get; } = Load("noto-color-emoji-cbdt.ttf");

    /// <summary>Gets the CBDT subset with its strike as an sbix strike and empty glyf outlines, as Apple's color fonts are built.</summary>
    public static ReadOnlyMemory<byte> NotoSbix { get; } = Load("noto-color-emoji-sbix.ttf");

    /// <summary>The font of a kind: <c>colrv0</c>, <c>colrv1</c>, <c>cbdt</c> or <c>sbix</c>.</summary>
    public static ReadOnlyMemory<byte> Get(string kind) => kind switch
    {
        "colrv0" => BungeeColor,
        "colrv1" => NotoColrV1,
        "cbdt" => NotoCbdt,
        "sbix" => NotoSbix,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a color font kind."),
    };

    /// <summary>The bytes of one table of <paramref name="font"/>.</summary>
    public static ReadOnlyMemory<byte> Table(ReadOnlyMemory<byte> font, string tag)
    {
        (int offset, int length) = Locate(font.Span, tag);
        return font.Slice(offset, length);
    }

    /// <summary>A copy of <paramref name="font"/> with one table's bytes changed in place by <paramref name="change"/>.</summary>
    public static byte[] WithTable(ReadOnlyMemory<byte> font, string tag, Action<byte[]> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        byte[] copy = font.ToArray();
        (int offset, int length) = Locate(copy, tag);
        byte[] table = copy.AsSpan(offset, length).ToArray();
        change(table);
        table.CopyTo(copy.AsSpan(offset));
        return copy;
    }

    private static (int Offset, int Length) Locate(ReadOnlySpan<byte> font, string tag)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
        for (int index = 0; index < count; index++)
        {
            ReadOnlySpan<byte> record = font.Slice(12 + (index * 16), 16);
            if (System.Text.Encoding.ASCII.GetString(record[..4]) == tag)
            {
                return ((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
            }
        }

        throw new ArgumentException($"The font has no {tag} table.", nameof(tag));
    }

    private static byte[] Load(string name) => File.ReadAllBytes(Path.Combine(CorpusLocator.CorpusDirectory, "color-fonts", name));
}
