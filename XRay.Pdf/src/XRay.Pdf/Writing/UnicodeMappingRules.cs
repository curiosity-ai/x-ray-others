using System.Collections.Frozen;
using XRay.Pdf.Fonts;

namespace XRay.Pdf.Writing;

/// <summary>
/// How PDF/A and PDF/UA decide that a shown glyph maps to Unicode. A ToUnicode CMap entry and a predefined CJK collection
/// count. Without a ToUnicode entry, a simple font's glyph counts only by a glyph name the Adobe Glyph List lists or the Symbol font
/// names: the name, not what the Adobe Glyph List specification's algorithm makes of it (<c>uni0049</c>, <c>H.sc</c>, <c>f_i</c> and
/// the ZapfDingbats names <c>a1</c> to <c>a191</c> do not), and never a name that StandardEncoding gives in place of a built-in
/// encoding nobody knows. A code whose encoding names <c>.notdef</c> is a reference to the .notdef glyph, which its own rule forbids
/// (ISO 14289-1 §7.21.8, ISO 19005-2 §6.2.11.8), not a glyph without Unicode.
/// </summary>
/// <remarks>
/// ISO 14289-1 §7.21.7 and ISO 19005-2 §6.2.11.7.2: "Type 1 and Type 3 fonts where the glyph names of the glyphs referenced are all
/// contained in the Adobe Glyph List or the set of named characters in the Symbol font, as defined in ISO 32000-1:2008, Annex D".
/// veraPDF rules 7.21.7-1 and 6.2.11.7.2-1 (<c>toUnicode != null</c>) read the names the same way.
/// </remarks>
internal static class UnicodeMappingRules
{
    /// <summary>The glyph names of the Symbol font's built-in encoding (ISO 32000-2 Annex D.5).</summary>
    private static readonly FrozenSet<string> SymbolNames = BuildSymbolNames();

    /// <summary>Whether the first code of <paramref name="text"/> shows the .notdef glyph by its simple font's encoding (not a guessed one).</summary>
    public static bool ShowsNotdefByName(PdfFont font, ReadOnlySpan<byte> text) =>
        font is PdfSimpleFont simple && !text.IsEmpty
        && simple.Metrics.Names[text[0]] == GlyphNameTable.NotDef && !simple.Metrics.IsNameGuessed(text[0]);

    /// <summary>
    /// Whether a code that <see cref="PdfFont.ReadUnicode(ReadOnlySpan{byte}, Span{char}, out UnicodeSource)"/> mapped through
    /// <paramref name="source"/> maps to Unicode as the standards count it.
    /// </summary>
    public static bool CountsAsMapped(PdfFont font, ReadOnlySpan<byte> text, UnicodeSource source)
    {
        if (source is UnicodeSource.Unmapped or UnicodeSource.FontProgram)
        {
            return false;
        }

        if (source != UnicodeSource.GlyphName || font is not PdfSimpleFont simple || text.IsEmpty)
        {
            return true;
        }

        SimpleFontMetrics metrics = simple.Metrics;
        string name = metrics.Names[text[0]];
        return !metrics.IsNameGuessed(text[0]) && (AdobeGlyphList.TryGetUnicode(name, zapfDingbats: false, out _) || SymbolNames.Contains(name));
    }

    private static FrozenSet<string> BuildSymbolNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (short index in GlyphNameTable.Table(BuiltInEncoding.Symbol))
        {
            if (index >= 0)
            {
                names.Add(GlyphNameTable.Names[index]);
            }
        }

        return names.ToFrozenSet(StringComparer.Ordinal);
    }
}
