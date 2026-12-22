namespace XRay.Cgm.Internal;

internal enum FontEncoding
{
    Text,
    Symbol,
    Dingbats,
}

/// <summary>A font of the FONT LIST as something SVG can ask for: families with fallbacks, weight and slant.</summary>
internal sealed record FontInfo(string Name, string Families, bool Bold, bool Italic, FontMetrics Metrics, FontEncoding Encoding)
{
    public static readonly FontInfo Default = Parse("Helvetica");

    public static FontInfo Parse(string name)
    {
        name = name.Trim();
        var key = name.Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
        var bold = Has("bold") || Has("heavy") || Has("black") || Has("demi");
        var italic = Has("italic") || Has("oblique");

        if (key.StartsWith("Symbol", StringComparison.OrdinalIgnoreCase))
        {
            return new FontInfo(name, "'Times New Roman', Times, 'Liberation Serif', serif", bold, italic, FontMetrics.Serif, FontEncoding.Symbol);
        }

        if (Has("dingbats"))
        {
            return new FontInfo(name, "'Zapf Dingbats', 'Segoe UI Symbol', 'DejaVu Sans', sans-serif", bold, italic, FontMetrics.Sans, FontEncoding.Dingbats);
        }

        // The basic sans faces come first with the metric-compatible names other platforms have.
        if (Has("helvetica") || Has("arial") || Has("swiss"))
        {
            return Has("narrow") || Has("condensed")
                ? new FontInfo(name, "'Arial Narrow', 'Liberation Sans Narrow', Arial, Helvetica, sans-serif", bold, italic, FontMetrics.SansNarrow, FontEncoding.Text)
                : new FontInfo(name, "Arial, Helvetica, 'Liberation Sans', sans-serif", bold, italic, bold ? FontMetrics.SansBold : FontMetrics.Sans, FontEncoding.Text);
        }

        if (Has("courier") || Has("mono") || Has("typewriter"))
        {
            return new FontInfo(name, Quote(Family(name), "'Courier New', Courier, 'Liberation Mono', monospace"), bold, italic, FontMetrics.Mono, FontEncoding.Text);
        }

        if (Has("times") || Has("serif") && !Has("sans") || Has("roman") || Has("garamond") || Has("palatino") || Has("bookman") || Has("schoolbook"))
        {
            var generic = "'Times New Roman', Times, 'Liberation Serif', serif";
            return new FontInfo(name, Has("times") ? generic : Quote(Family(name), generic), bold, italic, bold ? FontMetrics.SerifBold : FontMetrics.Serif, FontEncoding.Text);
        }

        return new FontInfo(name, name.Length == 0 ? "Arial, Helvetica, 'Liberation Sans', sans-serif" : Quote(Family(name), "Arial, Helvetica, 'Liberation Sans', sans-serif"), bold, italic, bold ? FontMetrics.SansBold : FontMetrics.Sans, FontEncoding.Text);

        bool Has(string word) => key.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"Futura-BoldItalic" and "FUTURA:BOLD" name the family Futura.</summary>
    private static string Family(string name)
    {
        var end = name.AsSpan().IndexOfAny("-:,");
        var family = end > 0 ? name[..end] : name;
        foreach (var style in (string[])[" Bold", " Italic", " Oblique", " Regular"])
        {
            var at = family.IndexOf(style, StringComparison.OrdinalIgnoreCase);
            if (at > 0)
            {
                family = family[..at];
            }
        }

        return family.Trim();
    }

    private static string Quote(string family, string fallback)
    {
        // Only what a CSS string can hold as it is.
        var clean = new string([.. family.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '&')]);
        return clean.Length == 0 ? fallback : $"'{clean}', {fallback}";
    }
}

/// <summary>
/// Advance widths, in thousandths of the em, of the standard faces most metafiles name. They decide how much restricted text has to shrink
/// and where text written up, down or along a path goes; the renderer's own font does the rest.
/// </summary>
internal sealed class FontMetrics(string widths, int other, double capHeight, double ascent, double descent)
{
    private readonly short[] _widths = [.. widths.Split(' ').Select(w => short.Parse(w, System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>Heights as fractions of the em: capital letters, and the top and bottom of the character body.</summary>
    public double CapHeight { get; } = capHeight;

    public double Ascent { get; } = ascent;

    public double Descent { get; } = descent;

    public double Width(string text)
    {
        double total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            total += Width(rune);
        }

        return total;
    }

    public double Width(System.Text.Rune rune)
    {
        var c = rune.Value;
        if (c >= 32 && c - 32 < _widths.Length)
        {
            return _widths[c - 32] / 1000.0;
        }

        // Ideographs, kana, Hangul and full-width forms are one em wide.
        return c is >= 0x2E80 and < 0xD7B0 or >= 0xF900 and < 0xFB00 or >= 0xFF00 and < 0xFF61 or >= 0x20000 ? 1 : c < 32 ? 0 : other / 1000.0;
    }

    private const string SansWidths =
        "278 278 355 556 556 889 667 191 333 333 389 584 278 333 278 278 556 556 556 556 556 556 556 556 556 556 278 278 584 584 584 556 1015 667 667 722 722 667 611 778 722 278 "
        + "500 667 556 833 722 778 667 778 722 667 611 722 667 944 667 667 611 278 278 278 469 556 333 556 556 500 556 556 278 556 556 222 222 500 222 833 556 556 556 556 333 500 "
        + "278 556 500 722 500 500 500 334 260 334 584";

    private const string SansBoldWidths =
        "278 333 474 556 556 889 722 238 333 333 389 584 278 333 278 278 556 556 556 556 556 556 556 556 556 556 333 333 584 584 584 611 975 722 722 722 722 667 611 778 722 278 "
        + "556 722 611 833 722 778 667 778 722 667 611 722 667 944 667 667 611 333 278 333 584 556 333 556 611 556 611 556 333 611 611 278 278 556 278 889 611 611 611 611 389 556 "
        + "333 611 556 778 556 556 500 389 280 389 584";

    private const string SansNarrowWidths =
        "228 228 291 456 456 729 547 157 273 273 319 479 228 273 228 228 456 456 456 456 456 456 456 456 456 456 228 228 479 479 479 456 832 547 547 592 592 547 501 638 592 228 "
        + "410 547 456 683 592 638 547 638 592 547 501 592 547 774 547 547 501 228 228 228 385 456 273 456 456 410 456 456 228 456 456 182 182 410 182 683 456 456 456 456 273 410 "
        + "228 456 410 592 410 410 410 274 213 274 479";

    private const string SerifWidths =
        "250 333 408 500 500 833 778 180 333 333 500 564 250 333 250 278 500 500 500 500 500 500 500 500 500 500 278 278 564 564 564 444 921 722 667 667 722 611 556 722 722 333 "
        + "389 722 611 889 722 722 556 722 667 556 611 722 722 944 722 722 611 333 278 333 469 500 333 444 500 444 500 444 333 500 500 278 278 500 278 778 500 500 500 500 333 389 "
        + "278 500 500 722 500 500 444 480 200 480 541";

    private const string SerifBoldWidths =
        "250 333 555 500 500 1000 833 278 333 333 500 570 250 333 250 278 500 500 500 500 500 500 500 500 500 500 333 333 570 570 570 500 930 722 667 722 722 667 611 778 778 389 "
        + "500 778 667 944 722 778 611 778 722 556 667 722 722 1000 722 722 667 333 278 333 581 500 333 500 556 444 556 444 333 500 556 278 333 556 278 833 556 500 556 556 444 389 "
        + "333 556 500 722 500 500 444 394 220 394 520";

    public static readonly FontMetrics Sans = new(SansWidths, 556, 0.716, 0.905, 0.212);
    public static readonly FontMetrics SansBold = new(SansBoldWidths, 580, 0.716, 0.905, 0.212);
    public static readonly FontMetrics SansNarrow = new(SansNarrowWidths, 456, 0.716, 0.905, 0.212);
    public static readonly FontMetrics Serif = new(SerifWidths, 500, 0.662, 0.891, 0.216);
    public static readonly FontMetrics SerifBold = new(SerifBoldWidths, 520, 0.662, 0.891, 0.216);
    public static readonly FontMetrics Mono = new("600", 600, 0.571, 0.833, 0.300);
}
