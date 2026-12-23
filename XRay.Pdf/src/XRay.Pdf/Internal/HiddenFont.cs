using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace XRay.Pdf.Internal;

/// <summary>
/// The font of hidden text. It draws nothing: a code is given to each character as it is first used, and only the
/// ToUnicode table says what it is. So any script can be written, and no font has to be found, licensed or embedded.
/// </summary>
internal sealed class HiddenFont(int objectNumber)
{
    /// <summary>The width of every character, in thousandths of the font size.</summary>
    public const int Width = 500;

    private readonly Dictionary<int, int> _codeOfCharacter = [];

    public int ObjectNumber { get; } = objectNumber;

    /// <summary>True when the codes are used up and the next line needs another font.</summary>
    public bool IsFull(int moreCharacters) => _codeOfCharacter.Count + moreCharacters >= ushort.MaxValue;

    public void Encode(ReadOnlySpan<Rune> text, StringBuilder hex)
    {
        foreach (Rune rune in text)
        {
            if (!_codeOfCharacter.TryGetValue(rune.Value, out int code)) _codeOfCharacter[rune.Value] = code = _codeOfCharacter.Count + 1;
            hex.Append(code.ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    public void Write(PdfOutput output)
    {
        const string name = "XRAYAA+Hidden";
        byte[] font = Build();
        int file = output.WriteCompressed($"/Length1 {font.Length}", font);

        // Every code is glyph 1. Glyph 0 stands for a missing character, and MuPDF leaves those out of the text.
        var map = new byte[(_codeOfCharacter.Count + 1) * 2];
        for (int code = 1; code <= _codeOfCharacter.Count; code++) map[code * 2 + 1] = 1;
        int glyphs = output.WriteCompressed("", map);
        int descriptor = output.WriteObject(
            $"<< /Type /FontDescriptor /FontName /{name} /Flags 5 /FontBBox [0 -200 {Width} 800] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 {file} 0 R >>");
        int descendant = output.WriteObject(
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
            $"/FontDescriptor {descriptor} 0 R /DW {Width} /CIDToGIDMap {glyphs} 0 R >>");
        int toUnicode = ToUnicodeMap.Write(output, _codeOfCharacter.Select(pair => KeyValuePair.Create(pair.Value, pair.Key)));
        output.WriteObject(ObjectNumber,
            $"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {toUnicode} 0 R >>");
    }

    /// <summary>A TrueType font with two glyphs: an empty one for missing characters, and the one all text uses.</summary>
    private static byte[] Build()
    {
        var head = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(head, 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5); // magic number
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), 1000);       // units per em
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(38), -200);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(40), Width);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(42), 800);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(46), 8);          // smallest readable size

        var hhea = new byte[36];
        BinaryPrimitives.WriteUInt32BigEndian(hhea, 0x00010000);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(4), 800);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(6), -200);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(10), Width);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), 1);          // widths in hmtx

        var hmtx = new byte[6];                                             // the second glyph has the first one's width
        BinaryPrimitives.WriteUInt16BigEndian(hmtx, Width);

        var maxp = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(maxp, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), 2);           // glyphs
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(6), 3);           // points
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(8), 1);           // contours
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(14), 1);          // zones

        // The outline is a line there and back: it has a size, without which PDFium loses text turned by 90 degrees,
        // but no area, so that nothing shows even in a viewer that ignores that the text is hidden.
        byte[] outline =
        [
            0, 1, 0, 0, 0xFF, 0x38, Width >> 8, Width & 0xFF, 0x03, 0x20,   // one contour, from (0, -200) to (500, 800)
            0, 2, 0, 0,                                                     // three points, no instructions
            1, 1, 1,                                                        // all on the curve, coordinates in two bytes
            0, 0, Width >> 8, Width & 0xFF, 0xFF, 0x06,                     // x: 0, +500, -250
            0xFF, 0x38, 0x03, 0xE8, 0xFE, 0x0C,                             // y: -200, +1000, -500
            0,
        ];

        return TrueTypeSubsetter.Assemble(new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["glyf"] = outline, ["head"] = head, ["hhea"] = hhea, ["hmtx"] = hmtx, ["loca"] = [0, 0, 0, 0, 0, (byte)(outline.Length / 2)], ["maxp"] = maxp,
        });
    }
}
