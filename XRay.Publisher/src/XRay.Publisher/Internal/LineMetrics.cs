namespace XRay.Publisher.Internal;

/// <summary>How much room Publisher gives a line, in parts of the font size.</summary>
internal static class LineMetrics
{
    /// <summary>
    /// The height above the baseline and the whole line at single spacing, measured on PDF files that Publisher wrote. They do not follow from
    /// one table of the fonts, so fonts that were not measured get nearly their own height.
    /// </summary>
    private static readonly Dictionary<string, (double Ascent, double Line)> Measured = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arial"] = (0.88, 1.087),
        ["Calibri"] = (0.972, 1.22),
        ["Comic Sans MS"] = (0.802, 1.072),
        ["Consolas"] = (0.914, 1.169),
        ["Courier New"] = (0.795, 1.133),
        ["Lucida Console"] = (0.792, 1),
        ["Lucida Sans Unicode"] = (1.002, 1.537),
        ["Segoe UI"] = (0.858, 1.073),
        ["Tahoma"] = (0.796, 1),
        ["Times New Roman"] = (0.842, 1.06),
    };

    public static (double Ascent, double Descent) Of(string family, Face? face) =>
        Measured.TryGetValue(family, out var known) ? (known.Ascent, known.Line - known.Ascent)
        : face is null ? (0.88, 0.21)
        : (face.Ascent * 0.97, face.Descent * 0.97);
}
