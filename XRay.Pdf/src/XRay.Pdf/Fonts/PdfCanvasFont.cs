using System.Globalization;
using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Fonts;

/// <summary>
/// A font of a document that a <see cref="PdfCanvas"/> shows text with: how text encodes in it, how wide it is, and its vertical
/// metrics. Get one with <see cref="PdfDocument.GetStandard14Font"/> or
/// <see cref="PdfDocument.EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/>.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.2.4 (glyph positioning and metrics: widths in thousandths of text space), §9.3 (text state) and §9.4.3 (text
/// space displacement). A canvas font owns one font dictionary of its document (<see cref="Font"/> is the read view over it); the
/// canvas names it in the <c>Font</c> resources and writes each character of shown text as the font's character code.
/// </para>
/// <para>
/// Metrics are in glyph space units, thousandths of text space: multiply by the font size and divide by 1000 for text space units.
/// <see cref="MeasureWidth(ReadOnlySpan{char}, double, bool)"/> gives the advance of text without character spacing, word spacing or horizontal scaling, which the
/// canvas's text state adds when the text is shown (§9.4.4: <c>tx = ((w0 − Tj/1000) × Tfs + Tc + Tw) × Th</c>).
/// </para>
/// <para>ISO 32000-2 §9.2.2 and §9.6.2.2.</para>
/// </remarks>
public abstract class PdfCanvasFont
{
    private protected PdfCanvasFont(PdfDocument document, CosReference reference)
    {
        Document = document;
        Reference = reference;
    }

    /// <summary>Gets the document-model view of the font dictionary the canvas names (§9.5).</summary>
    /// <exception cref="InvalidOperationException">The font dictionary was removed from the document.</exception>
    public PdfFont Font => Document.GetFont(Reference) ?? throw new InvalidOperationException("The font dictionary was removed from the document.");

    /// <summary>Gets the font's PostScript name, the <c>BaseFont</c> it is written with (without a subset tag).</summary>
    public abstract string Name { get; }

    /// <summary>Gets the maximum height above the baseline of the font's accented capitals, in glyph space units (§9.8.1, <c>Ascent</c>).</summary>
    public abstract double Ascent { get; }

    /// <summary>Gets the maximum depth below the baseline of the font's descenders, a negative number in glyph space units (§9.8.1, <c>Descent</c>).</summary>
    public abstract double Descent { get; }

    /// <summary>Gets the top of flat capital letters above the baseline, in glyph space units (§9.8.1, <c>CapHeight</c>).</summary>
    public abstract double CapHeight { get; }

    /// <summary>Gets the top of flat lowercase letters above the baseline, in glyph space units, or 0 when unknown (§9.8.1, <c>XHeight</c>).</summary>
    public abstract double XHeight { get; }

    /// <summary>Gets the smallest rectangle enclosing every glyph of the font drawn at the origin, in glyph space units (§9.8.1, <c>FontBBox</c>).</summary>
    public abstract PdfRectangle FontBBox { get; }

    /// <summary>
    /// Gets a value indicating whether word spacing (<see cref="PdfCanvas.SetWordSpacing"/>) widens this font's spaces: true for
    /// one-byte encodings, where the space character is code 32 (§9.3.3).
    /// </summary>
    public bool AppliesWordSpacing => CodeLength == 1;

    /// <summary>
    /// Gets the writing mode the font shows text in: <see cref="WritingMode.Horizontal"/> for every font but the vertical variant of an
    /// embedded font (<see cref="GetVerticalFont"/>), whose glyphs advance down the page and whose metrics are vertical advances.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.2.4 and §9.7.5.1 (the CMap's <c>WMode</c>).</remarks>
    public virtual WritingMode WritingMode => WritingMode.Horizontal;

    /// <summary>
    /// Gets the vertical variant of this font: for an embedded TrueType, OpenType or CFF font, a Type 0 font with <c>Identity-V</c>
    /// over the same subset, whose glyphs advance down the page by their vertical advances; this font when it is already vertical;
    /// <see langword="null"/> for a font with no vertical form (a Standard 14 font).
    /// </summary>
    /// <returns>The vertical font, or <see langword="null"/>.</returns>
    /// <remarks>
    /// ISO 32000-2 §9.7.5.2 (<c>Identity-V</c>), §9.7.6 (Type 0 fonts) and §9.7.4.3 (<c>W2</c> and <c>DW2</c> from the program's
    /// <c>vhea</c> and <c>vmtx</c> tables, else the clause's defaults: ascent minus descent down, v.x half the width). Shape vertical
    /// text with the <c>vert</c> and <c>vrt2</c> features (<see cref="TextShaping.WithFeature"/>) so punctuation takes its vertical
    /// forms; <see cref="Shape"/> turns them on for a vertical font unless the shaping sets them. A save raises the document to PDF 1.2.
    /// A mutation the first time: the font dictionary is added to the document.
    /// </remarks>
    public virtual PdfCanvasFont? GetVerticalFont() => null;

    /// <summary>
    /// Gets a value indicating whether the font draws the glyphs that have color data in its program (<c>COLR</c>/<c>CPAL</c>,
    /// <c>sbix</c>, <c>CBDT</c>/<c>CBLC</c>) from that data, through companion Type 3 fonts the canvas switches to inside a run.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.6.4. True for a font from <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte}, ColorGlyphs)"/> with <see cref="ColorGlyphs.Auto"/> over a program with usable color data.</remarks>
    public bool HasColorGlyphs => HasCompanionFonts;

    /// <summary>Gets a value indicating whether some glyphs are written in companion fonts (<see cref="GetCompanion"/>) rather than this one.</summary>
    internal virtual bool HasCompanionFonts => false;

    /// <summary>Gets the document the font belongs to.</summary>
    internal PdfDocument Document { get; }

    /// <summary>Gets the indirect reference of the font dictionary.</summary>
    internal CosReference Reference { get; }

    /// <summary>Gets the number of bytes of each character code: 1 for a simple font, 2 for an <c>Identity-H</c> composite font.</summary>
    internal abstract int CodeLength { get; }

    /// <summary>Gets a value indicating whether every character of <paramref name="text"/> has a character code and a glyph in this font.</summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="false"/> when <see cref="PdfCanvas.ShowText(ReadOnlySpan{char}, bool)"/> would refuse it.</returns>
    public bool CanEncode(ReadOnlySpan<char> text) => FindUnencodable(text) < 0;

    /// <summary>Measures the advance of <paramref name="text"/> shown at <paramref name="fontSize"/> without kerning: the sum of its glyph widths.</summary>
    /// <param name="text">The text.</param>
    /// <param name="fontSize">The font size (<c>Tf</c>'s size operand).</param>
    /// <returns>The advance in unscaled text space units, without character spacing, word spacing or horizontal scaling.</returns>
    /// <exception cref="ArgumentException">A character of <paramref name="text"/> has no code in this font (the message names it).</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fontSize"/> is not finite.</exception>
    /// <remarks>ISO 32000-2 §9.2.4 and §9.4.4, as <see cref="MeasureWidth(ReadOnlySpan{char}, double, bool)"/> without kerning.</remarks>
    public double MeasureWidth(ReadOnlySpan<char> text, double fontSize) => MeasureWidth(text, fontSize, kerning: false);

    /// <summary>Measures the advance of <paramref name="text"/> shown at <paramref name="fontSize"/>: the sum of its glyph widths, and of the font's kerning between neighbouring glyphs when <paramref name="kerning"/>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="fontSize">The font size (<c>Tf</c>'s size operand).</param>
    /// <param name="kerning">Whether to add the font's kerning, as <see cref="PdfCanvas.ShowText(ReadOnlySpan{char}, bool)"/> with kerning shows it.</param>
    /// <returns>The advance in unscaled text space units, without character spacing, word spacing or horizontal scaling.</returns>
    /// <exception cref="ArgumentException">A character of <paramref name="text"/> has no code in this font (the message names it).</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fontSize"/> is not finite.</exception>
    /// <exception cref="Diagnostics.DiagnosticException">The document is strict and shaping ran out of its work budget (<see cref="Diagnostics.FontDiagnostics.ShapingBudgetExhausted"/>).</exception>
    /// <remarks>ISO 32000-2 §9.2.4 and §9.4.4 (with <c>Tc</c> = <c>Tw</c> = 0 and <c>Th</c> = 1); the kerning is the font's own (for a Standard 14 font, the AFM <c>KPX</c> pairs).</remarks>
    public double MeasureWidth(ReadOnlySpan<char> text, double fontSize, bool kerning)
    {
        if (!double.IsFinite(fontSize))
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "The font size shall be a finite number.");
        }

        double units = 0;
        CanvasGlyph previous = default;
        bool first = true;
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            CanvasGlyph glyph = GlyphOrThrow(rune, index, nameof(text));
            if (kerning && !first)
            {
                units += GetKerning(previous, glyph);
            }

            units += glyph.Width;
            previous = glyph;
            first = false;
            index += rune.Utf16SequenceLength;
        }

        return units * fontSize / 1000;
    }

    /// <summary>Measures the advance of <paramref name="text"/> shaped by <paramref name="shaping"/> at <paramref name="fontSize"/>, as <see cref="Shape"/> then <see cref="ShapedText.MeasureWidth"/> would, without keeping the glyphs.</summary>
    /// <param name="text">The text.</param>
    /// <param name="fontSize">The font size (<c>Tf</c>'s size operand).</param>
    /// <param name="shaping">How the text is shaped.</param>
    /// <returns>The advance in unscaled text space units, without character spacing, word spacing or horizontal scaling.</returns>
    /// <exception cref="ArgumentException">A character of <paramref name="text"/> has no glyph in this font (the message names it).</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fontSize"/> is not finite.</exception>
    /// <exception cref="Diagnostics.DiagnosticException">The document is strict and shaping ran out of its work budget (<see cref="Diagnostics.FontDiagnostics.ShapingBudgetExhausted"/>).</exception>
    /// <remarks>OpenType specification, GSUB; ISO 32000-2 §9.2.4 and §9.4.4.</remarks>
    public double MeasureWidth(ReadOnlySpan<char> text, double fontSize, TextShaping shaping)
    {
        ArgumentNullException.ThrowIfNull(shaping);
        if (!double.IsFinite(fontSize))
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "The font size shall be a finite number.");
        }

        return OpenType.OpenTypeShaper.Measure(this, text, shaping) * fontSize / 1000;
    }

    /// <summary>
    /// Shapes text into the glyphs this font shows for it: for an embedded OpenType or TrueType program, its <c>GSUB</c> lookups
    /// for the features <paramref name="shaping"/> turns on (ligatures, contextual and localised forms, Arabic joining forms), then its
    /// <c>GPOS</c> lookups (pair kerning, marks on their bases, cursive attachment; its legacy <c>kern</c> table when GPOS has no
    /// kerning); for other fonts, one glyph per character and pair kerning. A right-to-left run shows each character that has a
    /// Bidi_Mirroring_Glyph (parentheses, brackets, less-than) with the glyph of its mirror when the font has one.
    /// </summary>
    /// <param name="text">The text, one script in one direction.</param>
    /// <param name="shaping">How the text is shaped (<see cref="TextShaping.Default"/> for the defaults).</param>
    /// <returns>The shaped text, to show with <see cref="PdfCanvas.ShowText(ShapedText)"/> while this font is the canvas's font.</returns>
    /// <exception cref="ArgumentException">A character of <paramref name="text"/> has no glyph in this font (the message names it).</exception>
    /// <exception cref="Diagnostics.DiagnosticException">The document is strict and shaping ran out of its work budget (<see cref="Diagnostics.FontDiagnostics.ShapingBudgetExhausted"/>).</exception>
    /// <remarks>
    /// OpenType specification, "GSUB — Glyph Substitution Table" (lookup types 1–8), "GPOS — Glyph Positioning Table" (lookup types
    /// 1–9), "kern" and "Developing OpenType Fonts for Arabic Script"; Unicode §9.2 (cursive joining); UAX #9 rule L4 (mirroring). Shown glyphs map back to their text through the font's <c>ToUnicode</c> CMap
    /// (ISO 32000-2 §9.10.3; a ligature maps to all its characters) or, where it cannot, an <c>ActualText</c> span (§14.9.4).
    /// </remarks>
    public ShapedText Shape(string text, TextShaping shaping)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(shaping);
        return OpenType.OpenTypeShaper.Shape(this, text, shaping);
    }

    /// <summary>Gets the OpenType layout tables of the font's program, or <see langword="null"/> when it has none (shaping maps one glyph per character).</summary>
    internal virtual OpenType.OpenTypeLayout? OpenTypeLayout => null;

    /// <summary>Finds a glyph by its id in the font program (a font with <see cref="OpenTypeLayout"/>): its code, width and key.</summary>
    internal virtual bool TryGetGlyphById(int glyphId, out CanvasGlyph glyph)
    {
        glyph = default;
        return false;
    }

    /// <summary>Finds the glyph that shows a Unicode scalar value: its character code and width.</summary>
    /// <param name="scalar">The Unicode scalar value.</param>
    /// <param name="glyph">The glyph.</param>
    /// <returns><see langword="false"/> when the font has no code for it.</returns>
    internal abstract bool TryGetGlyph(int scalar, out CanvasGlyph glyph);

    /// <summary>The kerning between two glyphs, in glyph space units (negative brings them closer); 0 by default.</summary>
    internal virtual int GetKerning(in CanvasGlyph left, in CanvasGlyph right) => 0;

    /// <summary>
    /// Called for every glyph a canvas writes, with the text it shows (empty for a glyph that shows no text of its own); an embedding
    /// font records the glyphs its subset needs and maps a new glyph to its text in <c>ToUnicode</c>.
    /// </summary>
    /// <returns>Whether the font's <c>ToUnicode</c> maps the glyph to exactly <paramref name="text"/>; when not, the canvas adds <c>ActualText</c>.</returns>
    internal virtual bool OnShown(in CanvasGlyph glyph, ReadOnlySpan<char> text) => true;

    /// <summary>As <see cref="OnShown(in CanvasGlyph, ReadOnlySpan{char})"/>, for a glyph shown at <paramref name="fontSize"/> (a color font picks a bitmap strike by it).</summary>
    internal virtual bool OnShown(in CanvasGlyph glyph, ReadOnlySpan<char> text, double fontSize) => OnShown(glyph, text);

    /// <summary>
    /// The companion font a shown glyph is written in, with its one-byte code, or <see langword="null"/> when it is written in this
    /// font with <see cref="CanvasGlyph.Code"/> (issue 685 upstream: a color glyph's Type 3 font).
    /// </summary>
    internal virtual CosReference? GetCompanion(in CanvasGlyph glyph, double fontSize, out byte code)
    {
        code = 0;
        return null;
    }

    /// <summary>The message of the exception for a character the font cannot show, naming it and the alternative.</summary>
    internal abstract string DescribeUnencodable(Rune character, int index);

    /// <summary>The glyph of <paramref name="rune"/>, or an <see cref="ArgumentException"/> naming it.</summary>
    internal CanvasGlyph GlyphOrThrow(Rune rune, int index, string parameterName) =>
        TryGetGlyph(rune.Value, out CanvasGlyph glyph) ? glyph : throw new ArgumentException(DescribeUnencodable(rune, index), parameterName);

    /// <summary>The UTF-16 index of the first character the font cannot show, or -1.</summary>
    internal int FindUnencodable(ReadOnlySpan<char> text)
    {
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!TryGetGlyph(rune.Value, out _))
            {
                return index;
            }

            index += rune.Utf16SequenceLength;
        }

        return -1;
    }

    /// <summary>A character as a message shows it: <c>'Ж' (U+0416)</c>, or only the code point for a control or invisible character.</summary>
    private protected static string Describe(Rune character)
    {
        string code = string.Create(CultureInfo.InvariantCulture, $"U+{character.Value:X4}");
        UnicodeCategory category = Rune.GetUnicodeCategory(character);
        bool printable = category is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
        return printable ? $"'{character}' ({code})" : code;
    }
}

/// <summary>One glyph of a canvas font: the character code that shows it, its width, and a font-specific key for kerning lookups.</summary>
/// <param name="Code">The character code, written in <see cref="PdfCanvasFont.CodeLength"/> bytes, high byte first.</param>
/// <param name="Width">The glyph's horizontal displacement in glyph space units (§9.2.4).</param>
/// <param name="Key">What the font identifies the glyph by (a Standard 14 font: its glyph name's index; an embedded font: its glyph id).</param>
/// <param name="Scalar">The Unicode scalar value the glyph was found for (an embedded font maps the glyph back to it in <c>ToUnicode</c>); 0 when the font does not say.</param>
internal readonly record struct CanvasGlyph(uint Code, double Width, int Key, int Scalar = 0);
