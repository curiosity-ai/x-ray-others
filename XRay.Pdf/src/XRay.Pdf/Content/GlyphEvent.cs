using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Content;

/// <summary>
/// One glyph shown by a text-showing operator, with everything needed to place it: the single source of glyph positions for
/// rendering, extraction and hit testing. Valid only during the callback that received it.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.4.3 (Table 107) and §9.4.4. The glyph is drawn in text space mapped by <see cref="TextMatrix"/> and then
/// <see cref="Ctm"/>: <c>T_rm = [T_fs·T_h 0 0 T_fs 0 T_rise] × T_m × CTM</c>.
/// </para>
/// <para>
/// Declared with the content interpreter's processor surface; text showing reports it from issue 56 upstream, which adds the
/// resolved font. Members are added, never changed.
/// </para>
/// <para>ISO 32000-2 §9.2.2, §9.2.3, §9.2.4, §9.3.2, §9.3.3, §9.3.6, §9.3.7 and §9.10.1.</para>
/// </remarks>
public readonly ref struct GlyphEvent
{
    /// <summary>The per-thread buffer <see cref="Unicode"/> writes into.</summary>
    [ThreadStatic]
    private static char[]? _unicodeBuffer;

    /// <summary>Gets the font dictionary named by <c>Tf</c>.</summary>
    /// <remarks>ISO 32000-2 §9.5, Table 109.</remarks>
    public CosDictionary? FontDictionary { get; internal init; }

    /// <summary>
    /// Gets the font the glyph is shown in: the one <c>Tf</c> (or the <c>Font</c> entry of a graphics state parameter dictionary)
    /// selected; Helvetica's Standard 14 metrics when text is shown before any font is selected or the font is missing.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.3.1 and §9.5. Glyph selection and Unicode mapping are the font's, on demand.</remarks>
    public PdfFont? Font { get; internal init; }

    /// <summary>Gets the character code (§9.4.3): one byte for a simple font, one to four for a composite font's CMap.</summary>
    public uint CharacterCode { get; internal init; }

    /// <summary>Gets the bytes of the string the code was read from.</summary>
    public ReadOnlySpan<byte> SourceBytes { get; internal init; }

    /// <summary>Gets the offset of the code's first byte in <see cref="SourceBytes"/>.</summary>
    public int SourceIndex { get; internal init; }

    /// <summary>Gets the number of bytes the code takes.</summary>
    public int CodeLength { get; internal init; }

    /// <summary>Gets the matrix from text space to user space for this glyph: <c>[T_fs·T_h 0 0 T_fs 0 T_rise] × T_m</c>.</summary>
    public Matrix TextMatrix { get; internal init; }

    /// <summary>Gets the CTM.</summary>
    public Matrix Ctm { get; internal init; }

    /// <summary>Gets the glyph's horizontal displacement w0, in text space units (§9.2.4).</summary>
    public double HorizontalDisplacement { get; internal init; }

    /// <summary>Gets the glyph's vertical displacement w1, in text space units (§9.2.4).</summary>
    public double VerticalDisplacement { get; internal init; }

    /// <summary>Gets the horizontal advance t_x applied to the text matrix after the glyph, spacing included (§9.4.4).</summary>
    public double AdvanceX { get; internal init; }

    /// <summary>Gets the vertical advance t_y applied to the text matrix after the glyph, spacing included (§9.4.4).</summary>
    public double AdvanceY { get; internal init; }

    /// <summary>
    /// Gets the glyph's origin in device space, the space the CTM maps to: text space's origin mapped by <see cref="TextMatrix"/>
    /// and then <see cref="Ctm"/>. For a page run, whose initial CTM is the identity, this is default user space (device-independent).
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §9.4.4 and §8.3.2.3: <c>(0, 0) × T_rm × CTM</c>. For vertical writing the text matrix already places the glyph at
    /// the current point minus its position vector (§9.7.4.3).
    /// </remarks>
    public PathPoint DeviceOrigin => Ctm.Transform(TextMatrix.Transform(0, 0));

    /// <summary>
    /// Gets the horizontal component of the glyph's advance in device space: the text-space advance (<see cref="AdvanceX"/>,
    /// <see cref="AdvanceY"/>) mapped by the text matrix <c>T_m</c> and the CTM, so the next glyph's <see cref="DeviceOrigin"/> is this
    /// one's plus the advance (when no <c>TJ</c> number, spacing change or text positioning comes between them).
    /// </summary>
    /// <remarks>ISO 32000-2 §9.4.4: the advance translates <c>T_m</c>; §8.3.2.3: the CTM maps user space to device space.</remarks>
    public double DeviceAdvanceX => DeviceAdvance.X;

    /// <summary>Gets the vertical component of the glyph's advance in device space; see <see cref="DeviceAdvanceX"/>.</summary>
    /// <remarks>ISO 32000-2 §9.4.4 and §8.3.2.3.</remarks>
    public double DeviceAdvanceY => DeviceAdvance.Y;

    /// <summary>Gets the text matrix <c>T_m</c> before the glyph's advance, without the font size, scaling and rise.</summary>
    internal Matrix LineTextMatrix { get; init; }

    /// <summary>Gets the <c>TJ</c> number that came right before the glyph, in thousandths of text space units; 0 when none (§9.4.3).</summary>
    public double Adjustment { get; internal init; }

    /// <summary>Gets a value indicating whether word spacing was applied (a single-byte code 32, §9.3.3).</summary>
    public bool WordSpacingApplied { get; internal init; }

    /// <summary>Gets a value indicating whether the font writes vertically (§9.7.4.3).</summary>
    public bool IsVertical { get; internal init; }

    /// <summary>Gets the text rendering mode (§9.3.6).</summary>
    public TextRenderingMode RenderingMode { get; internal init; }

    /// <summary>Gets a value indicating whether optional content hides the glyph (§8.11.3.1).</summary>
    public bool IsHidden { get; internal init; }

    /// <summary>
    /// Gets what the glyph's description declares when <see cref="Font"/> is a Type 3 font: whether it began with <c>d0</c> (shape
    /// and colour) or <c>d1</c> (shape only, painted in the text's colour), the width it gives and the <c>d1</c> bounding box, in glyph
    /// space (<see cref="PdfType3Font.FontMatrix"/> maps it to text space). Kind <see cref="Type3GlyphKind.None"/> for other fonts and
    /// for a code with no description.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §9.6.4, Table 111. Read from the description's first operator without running it, so it is the same when the glyph
    /// is shown, when its description is entered (<see cref="ContentProcessor.BeginType3Glyph"/>) and after it ran, and for a glyph
    /// whose description is not run (text rendering modes 3 and 7); a processor can decide how to cache the glyph before entering it.
    /// A description that begins with neither operator is <see cref="Type3GlyphKind.Undeclared"/> and runs as <c>d0</c>. Allocates
    /// nothing once the description was read.
    /// </remarks>
    public Type3GlyphMetrics Type3Metrics => Font is PdfType3Font font ? font.GetGlyphMetrics((byte)CharacterCode) : default;

    /// <summary>
    /// Gets the Unicode text the character code stands for, worked out by <see cref="Font"/> when read: one or more UTF-16 units
    /// (a ligature, a surrogate pair), empty for a code mapped to no text, U+FFFD when nothing maps it.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §9.10.2; see <see cref="PdfFont.GetUnicode(Fonts.CharacterCode, Span{char}, out Fonts.UnicodeSource)"/>. The
    /// span lives in a buffer of the calling thread: it is valid until <see cref="Unicode"/> is read again on that thread, so copy it
    /// to keep it. Allocates nothing once the font's tables are built.
    /// </remarks>
    public ReadOnlySpan<char> Unicode
    {
        get
        {
            Span<char> buffer = UnicodeBuffer;
            int written = MapUnicode(buffer, out _);
            return buffer[..written];
        }
    }

    /// <summary>Gets which method of ISO 32000-2 §9.10.2 mapped the character code to <see cref="Unicode"/>.</summary>
    public UnicodeSource UnicodeSource
    {
        get
        {
            MapUnicode(UnicodeBuffer, out UnicodeSource source);
            return source;
        }
    }

    private PathPoint DeviceAdvance
    {
        get
        {
            PathPoint user = LineTextMatrix.TransformVector(AdvanceX, AdvanceY);
            return Ctm.TransformVector(user.X, user.Y);
        }
    }

    private static Span<char> UnicodeBuffer => _unicodeBuffer ??= new char[Fonts.FontUnicode.MaxLength];

    internal int MapUnicode(Span<char> buffer, out UnicodeSource source)
    {
        if (Font is null || SourceIndex < 0 || SourceIndex >= SourceBytes.Length)
        {
            source = UnicodeSource.Unmapped;
            return 0;
        }

        return Font.ReadUnicode(SourceBytes[SourceIndex..], buffer, out source);
    }
}
