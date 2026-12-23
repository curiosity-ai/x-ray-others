using XRay.Pdf.Content;
using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>
/// The glyph and width facts of an embedded simple font that PDF/A checks for each code the content shows: the glyph
/// must be in the program (veraPDF rule 6.2.11.4.1-2, never .notdef, 6.2.11.8-1) and its width the font dictionary's (6.2.11.5-1).
/// </summary>
/// <remarks>ISO 19005-2 §6.2.11.</remarks>
internal static class PdfAFontGlyphs
{
    private static readonly CosName CharProcs = new("CharProcs");

    /// <summary>The difference, in thousandths of text space, beyond which veraPDF finds a width inconsistent (6.2.11.5-1).</summary>
    public const double WidthTolerance = 1;

    /// <summary>The glyph the embedded program gives <paramref name="code"/> (0: none), or <see langword="null"/> when the font is not checked.</summary>
    public static int? Find(PdfSimpleFont font, byte code) => font.Program is null ? null : font switch
    {
        PdfTrueTypeFont trueType => trueType.GetStandardGlyphId(code),
        PdfType1Font type1 => type1.GetGlyphId(code),
        _ => null,
    };

    /// <summary>The advance width of a glyph of the embedded program, in thousandths of text space.</summary>
    public static double ProgramWidth(PdfSimpleFont font, int glyph) =>
        font.Program!.GetMetrics(glyph).AdvanceWidth * font.Program.FontMatrix.A * 1000;

    /// <summary>The width a Type 3 glyph procedure sets with <c>d0</c> or <c>d1</c> (§9.6.4, Table 111), in glyph space; 0 without either.</summary>
    public static double Type3Width(PdfDocument document, PdfType3Font font, byte code)
    {
        if (document.Resolve(font.Dictionary.GetValueOrDefault(CharProcs)) is not CosDictionary procedures
            || document.Resolve(procedures.GetValueOrDefault(new CosName(font.GetGlyphName(code)))) is not CosStream procedure)
        {
            return font.GetWidth(code);
        }

        ReadOnlyMemory<byte> data;
        try
        {
            data = document.DecodeStream(procedure);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return font.GetWidth(code);
        }

        var arena = new OperandArena();
        var reader = new ContentReader(data.Span, arena);
        return reader.Next(out ReadOperator op)
            && op.Code is ContentOperatorCode.SetGlyphWidth or ContentOperatorCode.SetGlyphWidthAndBoundingBox
            && arena.Operands.Count > 0 && arena.Operands[0].IsNumber
            ? arena.Operands[0].Number
            : 0;
    }
}
