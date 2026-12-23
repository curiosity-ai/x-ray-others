using System.Globalization;
using System.Text;
using XRay.Pdf.Internal;

namespace XRay.Pdf;

/// <summary>
/// A TrueType or OpenType font embedded in a document. The file carries only the glyphs that were used.
/// Characters are drawn one after the other; there is no shaping, so scripts that join or stack their letters
/// (Arabic, the Indic scripts) need text that is already shaped.
/// </summary>
public sealed class PdfFont
{
    private readonly SfntFont _font;
    private readonly SortedDictionary<int, int> _characterOfGlyph = [];

    internal PdfFont(PdfDocumentWriter document, int number, SfntFont font)
    {
        Document     = document;
        ObjectNumber = number;
        _font        = font;
    }

    internal PdfDocumentWriter Document { get; }
    internal int ObjectNumber { get; }

    /// <summary>The font's PostScript name.</summary>
    public string Name => _font.Name;

    /// <summary>The height above the baseline, as a fraction of the font size.</summary>
    public double Ascent => _font.Ascent / 1000.0;

    /// <summary>The depth below the baseline, as a negative fraction of the font size.</summary>
    public double Descent => _font.Descent / 1000.0;

    /// <summary>True when the font has a glyph for the character. One it lacks is drawn as the font's empty box.</summary>
    public bool Contains(Rune character) => _font.GlyphOf(character.Value) != 0;

    /// <summary>The width of a line of text, in points.</summary>
    public double Measure(string text, double size)
    {
        ArgumentNullException.ThrowIfNull(text);
        long width = 0;
        foreach (Rune rune in text.EnumerateRunes()) width += _font.WidthOf(_font.GlyphOf(rune.Value));
        return width * size / 1000;
    }

    internal void Encode(string text, StringBuilder hex)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            int glyph = _font.GlyphOf(rune.Value);
            _characterOfGlyph.TryAdd(glyph, rune.Value);
            hex.Append(glyph.ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    internal void Write(PdfOutput output, CancellationToken cancellationToken)
    {
        string name = _font.Name;
        string file;
        if (_font.IsCff)
        {
            file = $"/FontFile3 {output.WriteCompressed("/Subtype /OpenType", _font.Data, cancellationToken)} 0 R";
        }
        else
        {
            byte[] subset = TrueTypeSubsetter.Subset(_font, _characterOfGlyph.Keys);
            file = $"/FontFile2 {output.WriteCompressed($"/Length1 {subset.Length}", subset, cancellationToken)} 0 R";
            name = SubsetTag() + "+" + name;
        }

        int flags = 4 | (_font.FixedPitch ? 1 : 0) | (_font.ItalicAngle != 0 ? 64 : 0);
        int descriptor = output.WriteObject(
            $"<< /Type /FontDescriptor /FontName /{name} /Flags {flags} /FontBBox [{string.Join(' ', _font.Bounds)}] " +
            $"/ItalicAngle {PdfOutput.Number(_font.ItalicAngle)} /Ascent {_font.Ascent} /Descent {_font.Descent} /CapHeight {_font.CapHeight} /StemV 80 {file} >>");

        var widths = new StringBuilder();
        foreach (int glyph in _characterOfGlyph.Keys) widths.Append(CultureInfo.InvariantCulture, $"{glyph} [{_font.WidthOf(glyph)}] ");

        int descendant = output.WriteObject(
            $"<< /Type /Font /Subtype /{(_font.IsCff ? "CIDFontType0" : "CIDFontType2 /CIDToGIDMap /Identity")} /BaseFont /{name} " +
            $"/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descriptor} 0 R /W [{widths}] >>");

        int toUnicode = ToUnicodeMap.Write(output, _characterOfGlyph.Where(pair => pair.Key != 0));
        output.WriteObject(ObjectNumber,
            $"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {toUnicode} 0 R >>");
    }

    // Six letters that tell subsets of one font apart: taken from the glyphs, so that the same document gives the same bytes.
    private string SubsetTag()
    {
        ulong hash = 14695981039346656037;
        foreach (int glyph in _characterOfGlyph.Keys) hash = unchecked((hash ^ (uint)glyph) * 1099511628211);
        return string.Create(6, hash, (tag, value) =>
        {
            for (int i = 0; i < tag.Length; i++, value /= 26) tag[i] = (char)('A' + value % 26);
        });
    }
}
