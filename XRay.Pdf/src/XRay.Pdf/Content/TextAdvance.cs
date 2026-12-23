using System.Globalization;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Content;

/// <summary>
/// Writes the replacement of a text-showing operator that shows nothing and moves as far as it did: a <c>TJ</c> of one adjustment,
/// after the line move of <c>'</c> and the spacing and line move of <c>"</c>. Redaction and sanitizing use it so that the glyphs
/// after a removed operator stay where they were; the helpers that name the current font for a move at a size of 1 are shared with
/// the editors that replace single glyphs (redaction, text replacement).
/// </summary>
/// <remarks>
/// ISO 32000-2 §9.4.3 and §9.4.4: a number in a <c>TJ</c> array moves the text matrix by <c>-n / 1000 × T<sub>fs</sub> × T<sub>h</sub></c>
/// horizontally (<c>-n / 1000 × T<sub>fs</sub></c> vertically), and changes nothing else; <c>T*</c>, <c>Tw</c> and <c>Tc</c> keep
/// the effects <c>'</c> and <c>"</c> have on the line matrix and the spacing (§9.4.2, Table 106; §9.3.1, Table 102).
/// </remarks>
internal static class TextAdvance
{
    /// <summary>
    /// Writes the replacement into <paramref name="writer"/>, which is cleared first. Called after the operator ran: the move is read
    /// from the text matrix it started from and the one it left in <paramref name="context"/>.
    /// </summary>
    /// <param name="writer">The writer the replacement goes to.</param>
    /// <param name="code">The text-showing operator replaced.</param>
    /// <param name="start">The text matrix before the operator (for <c>'</c> and <c>"</c>, the line matrix it moves to is used).</param>
    /// <param name="vertical">Whether the font writes vertically.</param>
    /// <param name="context">The run, after the operator.</param>
    /// <param name="unitFont">
    /// The resource name of the current font, when its size is 0: a <c>TJ</c> number then moves nothing (Table 107) though the
    /// spacing moved the glyphs, so the move is written at a size of 1, between <c>Tf</c> operators that select the font at 1 and set
    /// it back. <see langword="null"/> writes the move at the current size only.
    /// </param>
    public static void Write(ContentWriter writer, ContentOperatorCode code, Matrix start, bool vertical, ContentContext context, CosName? unitFont = null)
    {
        ref readonly GraphicsState state = ref context.State;
        writer.Clear();
        if (code is ContentOperatorCode.NextLineShowText or ContentOperatorCode.NextLineShowTextWithSpacing)
        {
            if (code == ContentOperatorCode.NextLineShowTextWithSpacing)
            {
                writer.Number(state.WordSpacing).Operator("Tw").Number(state.CharacterSpacing).Operator("Tc");
            }

            writer.Operator("T*");
        }

        double size = state.FontSize;
        bool unit = Measure(Start(code, start, context), vertical, context, out double adjustment, out double unitAdjustment) && unitFont is not null;
        if (unit)
        {
            adjustment = unitAdjustment;
            writer.Name(unitFont!).Number(1).Operator("Tf");
        }

        writer.Write((byte)'[');
        writer.Number(adjustment);
        writer.Write((byte)']');
        writer.Write((byte)' ');
        writer.Operator("TJ");
        if (unit)
        {
            writer.Name(unitFont!).Number(size).Operator("Tf");
        }
    }

    /// <summary>
    /// Whether the replacement of an operator has to be written at a size of 1: the operator moved the text matrix, and no
    /// <c>TJ</c> number moves at the current size (0) and scaling. The caller then names the current font
    /// (<see cref="FindFontName"/>, <see cref="AddFontName"/>) and passes the name to <see cref="Write"/>.
    /// </summary>
    /// <param name="code">The text-showing operator replaced.</param>
    /// <param name="start">The text matrix before the operator.</param>
    /// <param name="vertical">Whether the font writes vertically.</param>
    /// <param name="context">The run, after the operator.</param>
    public static bool NeedsUnitFont(ContentOperatorCode code, Matrix start, bool vertical, ContentContext context) =>
        Measure(Start(code, start, context), vertical, context, out _, out _);

    /// <summary>
    /// The <c>TJ</c> number that moves the text matrix as far as <paramref name="advance"/>, the displacement of removed glyphs
    /// along the writing direction (t<sub>x</sub> or t<sub>y</sub> of §9.4.4, spacing and scaling included).
    /// </summary>
    /// <param name="advance">The displacement to move by.</param>
    /// <param name="size">The font size.</param>
    /// <param name="scaling">The horizontal scaling, as a fraction.</param>
    /// <param name="vertical">Whether the font writes vertically.</param>
    /// <param name="unit">
    /// Whether the number is for a font size of 1: at <paramref name="size"/> (0) no number moves (Table 107) though the spacing
    /// advanced the glyphs, so the number has to be written between <c>Tf</c> operators that select the font at 1 and set it back.
    /// </param>
    /// <returns>The number; 0 when nothing moved, or when no number can move that far (a horizontal scaling of 0).</returns>
    public static double Adjustment(double advance, double size, double scaling, bool vertical, out bool unit)
    {
        unit = false;
        double scale = vertical ? size : size * scaling;
        double adjustment = scale == 0 ? double.NaN : -advance * 1000 / scale;
        if (double.IsFinite(adjustment))
        {
            return adjustment;
        }

        double unitScale = vertical ? 1 : scaling;
        if (advance == 0 || unitScale == 0)
        {
            return 0;
        }

        adjustment = -advance * 1000 / unitScale;
        unit = double.IsFinite(adjustment);
        return unit ? adjustment : 0;
    }

    /// <summary>
    /// Finds the name a <c>Font</c> resource dictionary gives <paramref name="font"/> (the entry that resolves to its dictionary), or
    /// <see langword="null"/> when it has none: a font set by <c>gs</c>, or one a form inherited (§7.8.3, §8.4.5 Table 57).
    /// </summary>
    public static CosName? FindFontName(PdfDocument document, CosDictionary? fonts, PdfFont font)
    {
        if (fonts is not null)
        {
            foreach (KeyValuePair<CosName, CosObject> pair in fonts)
            {
                if (ReferenceEquals(document.Resolve(pair.Value), font.Dictionary))
                {
                    return pair.Key;
                }
            }
        }

        return null;
    }

    /// <summary>Names <paramref name="font"/> in <paramref name="fonts"/> under the first free <paramref name="prefix"/> and number.</summary>
    public static CosName AddFontName(CosDictionary fonts, string prefix, PdfFont font)
    {
        CosName name;
        for (int suffix = 0; fonts.ContainsKey(name = new CosName(prefix + suffix.ToString(CultureInfo.InvariantCulture))); suffix++)
        {
        }

        fonts[name] = font.Reference is { } reference ? reference : font.Dictionary;
        return name;
    }

    /// <summary>The matrix the shown text started from: for <c>'</c> and <c>"</c>, the line matrix they moved to.</summary>
    private static Matrix Start(ContentOperatorCode code, Matrix start, ContentContext context) =>
        code is ContentOperatorCode.NextLineShowText or ContentOperatorCode.NextLineShowTextWithSpacing ? context.TextLineMatrix : start;

    /// <summary>
    /// Reads the move from <paramref name="start"/> to the text matrix as a <c>TJ</c> number at the current size
    /// (<paramref name="adjustment"/>, 0 when no number moves that far) and, when the result is <see langword="true"/>, at a size of 1
    /// (<paramref name="unitAdjustment"/>).
    /// </summary>
    private static bool Measure(Matrix start, bool vertical, ContentContext context, out double adjustment, out double unitAdjustment)
    {
        ref readonly GraphicsState state = ref context.State;
        adjustment = 0;
        unitAdjustment = 0;
        if (!start.TryInvert(out Matrix inverse))
        {
            return false;
        }

        Matrix move = context.TextMatrix * inverse;
        adjustment = Adjustment(vertical ? move.F : move.E, state.FontSize, state.HorizontalScaling, vertical, out bool unit);
        if (unit)
        {
            unitAdjustment = adjustment;
            adjustment = 0;
        }

        return unit;
    }
}
