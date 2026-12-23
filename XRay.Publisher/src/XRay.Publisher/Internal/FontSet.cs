using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using XRay.Pdf;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cmaps;
using XRay.Pdf.Fonts.Standard14;

namespace XRay.Publisher.Internal;

/// <summary>A font as the publication asks for it, and the installed or built-in font that stands for it.</summary>
/// <param name="Family">The family the publication names; SVG asks for it first.</param>
/// <param name="Bold">Whether bold is wanted.</param>
/// <param name="Italic">Whether italic is wanted.</param>
/// <param name="Font">The font found; null when none has the characters.</param>
/// <param name="Substitute">The family of the font found, when it is another.</param>
internal sealed record Face(string Family, bool Bold, bool Italic, PdfCanvasFont? Font, string? Substitute)
{
    /// <summary>The font found has no bold cut: the writer thickens its letters, as browsers do.</summary>
    public bool NeedsBold { get; } = Bold && Font is { HasColorGlyphs: false } && !Has(Font.Name, "Bold", "Black", "Heavy", "Demi");

    /// <summary>The font found has no italic cut: the writer slants its letters.</summary>
    public bool NeedsItalic { get; } = Italic && Font is { HasColorGlyphs: false } && !Has(Font.Name, "Italic", "Oblique", "Slanted", "Kursiv");

    public double Ascent => Font is null ? 0.9 : Math.Clamp(Font.Ascent / 1000, 0.4, 2);

    public double Descent => Font is null ? 0.22 : Math.Clamp(Math.Abs(Font.Descent) / 1000, 0.05, 1);

    private static bool Has(string name, params ReadOnlySpan<string> words)
    {
        foreach (var word in words)
        {
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Finds fonts with X-Ray.Pdf, so that text takes the same room in SVG and in PDF. A character that a font lacks goes to the next font
/// that has it: a metric twin, one for its script, then the built-in Liberation fonts.
/// </summary>
internal sealed class FontSet
{
    private const int MaxFonts = 512;

    private static readonly Standard14FontResolver BuiltIn = new();

    /// <summary>Resolvers index a directory once; they are shared by all drawings of the process.</summary>
    private static readonly ConcurrentDictionary<string, IFontResolver> Resolvers = new(StringComparer.Ordinal);

    /// <summary>Fonts with the same widths, then fonts of the same kind.</summary>
    private static readonly Dictionary<string, string[]> Twins = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Calibri"] = ["Carlito"],
        ["Calibri Light"] = ["Calibri", "Carlito"],
        ["Cambria"] = ["Caladea"],
        ["Arial"] = ["Liberation Sans", "Arimo"],
        ["Helvetica"] = ["Arial", "Liberation Sans", "Arimo"],
        ["Arial Narrow"] = ["Liberation Sans Narrow"],
        ["Times New Roman"] = ["Liberation Serif", "Tinos"],
        ["Times"] = ["Times New Roman", "Liberation Serif", "Tinos"],
        ["Courier New"] = ["Liberation Mono", "Cousine"],
        ["Consolas"] = ["Inconsolata", "DejaVu Sans Mono", "Liberation Mono"],
        ["Verdana"] = ["DejaVu Sans"],
        ["Segoe UI"] = ["Selawik", "Open Sans", "Noto Sans"],
        ["Aptos"] = ["Calibri", "Carlito"],
        ["Georgia"] = ["Gelasio"],
        ["Comic Sans MS"] = ["Comic Neue"],
    };

    /// <summary>Families whose first twins are made to take the same room.</summary>
    private static readonly HashSet<string> Metric = new(StringComparer.OrdinalIgnoreCase) { "Calibri", "Cambria", "Arial", "Helvetica", "Arial Narrow", "Times New Roman", "Times", "Courier New", "Georgia" };

    /// <summary>Fonts with many characters, for scripts the wanted font does not have.</summary>
    private static readonly string[] Wide =
    [
        "Arial", "Tahoma", "Segoe UI", "DejaVu Sans", "Noto Sans", "Noto Sans Arabic", "Noto Sans Hebrew", "Noto Sans Thai", "Loma", "Nirmala UI",
        "Noto Sans Devanagari", "Noto Sans Bengali", "Noto Sans Tamil", "Leelawadee UI", "FreeSans", "FreeSerif", "Arial Unicode MS",
        "Segoe UI Symbol", "Noto Sans Symbols2", "Noto Sans Symbols", "Noto Sans Math", "Apple Symbols", "Segoe UI Emoji", "Noto Color Emoji", "Apple Color Emoji", "Unifont",
    ];

    private readonly PdfDocument _document;
    private readonly Dictionary<(string Name, bool Bold, bool Italic, string? Ordering), PdfCanvasFont?> _fonts = [];
    private readonly Dictionary<(string Name, bool Bold, bool Italic, string Text), Face> _faces = [];
    private readonly HashSet<string> _substituted = new(StringComparer.OrdinalIgnoreCase);

    public FontSet(PdfDocument document) => _document = document;

    /// <summary>The fonts that were asked for and not found.</summary>
    public IReadOnlyCollection<string> Missing => _substituted;

    /// <summary>Whether text in the font found is as wide as in the one asked for.</summary>
    public static bool HasSameWidths(Face face) => face.Substitute is null || (Metric.Contains(face.Family) && Twins[face.Family].Contains(face.Substitute, StringComparer.OrdinalIgnoreCase));

    /// <summary>An engine whose documents find fonts in the given directories, or among the system's when there are none.</summary>
    public static PdfEngine CreateEngine(IReadOnlyList<string>? directories)
    {
        var key = directories is null ? "" : string.Join('\n', directories);
        var resolver = Resolvers.GetOrAdd(key, _ => directories is null ? new SystemFontResolver() : new SystemFontResolver(directories));
        return new PdfEngine(new PdfOptions().UseSystemFontResolver(null).UseFontResolver(resolver).UsePredefinedCMaps());
    }

    /// <summary>Cuts text into stretches of one font each.</summary>
    /// <param name="text">The text, of one format.</param>
    /// <param name="latin">The font of the format.</param>
    /// <param name="asian">Its font for East Asian characters.</param>
    /// <param name="complex">Its font for the scripts that need shaping.</param>
    /// <param name="bold">Whether the text is bold.</param>
    /// <param name="italic">Whether it is italic.</param>
    public IEnumerable<(string Text, Face Face)> Split(string text, string latin, string? asian, string? complex, bool bold, bool italic)
    {
        var kana = Any(text, static c => c is >= '\u3040' and <= '\u30FF');
        var start = 0;
        var at = 0;
        Face? current = null;
        foreach (var cluster in Clusters(text))
        {
            var rune = Rune.GetRuneAt(text, cluster.Start.Value);
            Face face;
            if (current is not null && IsNeutral(rune) && Encodes(current, text[cluster]))
            {
                face = current;
            }
            else
            {
                var ordering = Ordering(rune, kana);
                var name = ordering is not null ? asian ?? latin : IsComplex(rune) ? complex ?? latin : latin;
                face = Find(text[cluster], name, latin, ordering, bold, italic);
            }

            if (current is not null && !ReferenceEquals(face, current) && face != current)
            {
                yield return (text[start..at], current);
                start = at;
            }

            current = face;
            at = cluster.End.Value;
        }

        if (current is not null && at > start)
        {
            yield return (text[start..at], current);
        }
    }

    /// <summary>The width of text in points.</summary>
    public static double Measure(Face face, string text, double size)
    {
        if (face.Font is null)
        {
            // Nothing will show; the hidden text needs some room.
            var info = new StringInfo(text);
            return info.LengthInTextElements * size * (Ordering(Rune.GetRuneAt(text, 0), false) is null ? 0.5 : 1);
        }

        try
        {
            return NeedsShaping(text) ? face.Font.MeasureWidth(text, size, TextShaping.Default) : face.Font.MeasureWidth(text, size);
        }
        catch (ArgumentException)
        {
            return text.Length * size * 0.5;
        }
    }

    public static bool NeedsShaping(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsComplex(rune) || rune.Value is 0x200D or >= 0x1F000)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Scripts that are written from the right, or whose letters change shape or place.</summary>
    public static bool IsComplex(Rune rune) => rune.Value is (>= 0x0590 and <= 0x109F) or (>= 0x1780 and <= 0x18AF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF);

    private static IEnumerable<Range> Clusters(string text)
    {
        var at = 0;
        while (at < text.Length)
        {
            var length = Math.Max(1, StringInfo.GetNextTextElementLength(text, at));
            yield return new Range(at, at + length);
            at += length;
        }
    }

    private static bool Any(string text, Func<char, bool> test)
    {
        foreach (var c in text)
        {
            if (test(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNeutral(Rune rune) => rune.Value is ' ' or 0xA0 || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format;

    /// <summary>The character collection of an East Asian character; null for other characters.</summary>
    private static string? Ordering(Rune rune, bool kana) => rune.Value switch
    {
        >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9F => "Japan1",
        >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or >= 0xAC00 and <= 0xD7FF => "Korea1",
        >= 0x3100 and <= 0x312F => "CNS1",
        >= 0x2E80 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF => kana ? "Japan1" : "GB1",
        _ => null,
    };

    private static bool Encodes(Face face, string text) => face.Font is null || CanShow(face.Font, text);

    private static bool CanShow(PdfCanvasFont font, string text)
    {
        if (font.CanEncode(text))
        {
            return true;
        }

        // Joiners and variation selectors are not drawn.
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format && rune.Value is not (>= 0xFE00 and <= 0xFE0F) && !font.CanEncode(rune.ToString()))
            {
                return false;
            }
        }

        return true;
    }

    private Face Find(string cluster, string name, string latin, string? ordering, bool bold, bool italic)
    {
        if (_faces.TryGetValue((name, bold, italic, cluster), out var known))
        {
            return known;
        }

        Face? found = null;
        foreach (var (family, font) in Candidates(name, latin, ordering, bold, italic))
        {
            if (font is not null && CanShow(font, cluster))
            {
                found = new Face(name, bold, italic, font, family == name ? null : family);
                break;
            }
        }

        found ??= new Face(name, bold, italic, null, null);
        if (found.Substitute is not null && Load(name, bold, italic, null) is null)
        {
            _substituted.Add(name);
        }

        if (_faces.Count < 100_000)
        {
            _faces[(name, bold, italic, cluster)] = found;
        }

        return found;
    }

    private IEnumerable<(string Family, PdfCanvasFont? Font)> Candidates(string name, string latin, string? ordering, bool bold, bool italic)
    {
        yield return (name, Load(name, bold, italic, null));
        foreach (var twin in Twins.GetValueOrDefault(name, []))
        {
            yield return (twin, Load(twin, bold, italic, null));
        }

        if (ordering is not null)
        {
            var asian = Load(name, bold, italic, ordering);
            yield return (asian?.Name ?? name, asian);
        }
        else if (latin != name)
        {
            yield return (latin, Load(latin, bold, italic, null));
        }

        var builtIn = LoadBuiltIn(name, bold, italic);
        yield return (builtIn.Family, builtIn.Font);
        foreach (var wide in Wide)
        {
            yield return (wide, Load(wide, bold, italic, null));
        }

        foreach (var other in new[] { "GB1", "Japan1", "Korea1" })
        {
            var asian = Load(name, bold, italic, other);
            yield return (asian?.Name ?? name, asian);
        }
    }

    private PdfCanvasFont? Load(string name, bool bold, bool italic, string? ordering)
    {
        var key = (name, bold, italic, ordering);
        if (_fonts.TryGetValue(key, out var font))
        {
            return font;
        }

        if (_fonts.Count >= MaxFonts || string.IsNullOrWhiteSpace(name) || name.Length > 200)
        {
            return null;
        }

        // The style is part of the name: the name alone is the full name of the upright font of the family, which would win.
        var query = new FontQuery((bold, italic) switch { (true, true) => name + ",BoldItalic", (true, false) => name + ",Bold", (false, true) => name + ",Italic", _ => name })
        {
            FontType = ordering is null ? PdfFontType.TrueType : PdfFontType.Type0,
            CidFontType = ordering is null ? null : PdfCidFontType.CidFontType2,
            SystemInfo = ordering is null ? null : new CidSystemInfo("Adobe", ordering, 0),
            FontFamily = name,
            FontWeight = bold ? 700 : 400,
            ItalicAngle = italic ? -12 : 0,
        };
        return _fonts[key] = Guard(() => _document.EmbedFont(query));
    }

    private (string Family, PdfCanvasFont? Font) LoadBuiltIn(string name, bool bold, bool italic)
    {
        var query = new FontQuery(name);
        var family = query.IsFixedPitch ? "Liberation Mono" : query.IsSerif ? "Liberation Serif" : "Liberation Sans";
        var key = ("\0" + family, bold, italic, (string?)null);
        if (!_fonts.TryGetValue(key, out var font))
        {
            var first = query.IsFixedPitch ? Standard14Font.Courier : query.IsSerif ? Standard14Font.TimesRoman : Standard14Font.Helvetica;
            var style = first + (bold ? 1 : 0) + (italic ? 2 : 0);
            _fonts[key] = font = Guard(() => BuiltIn.ResolveFont(new FontQuery(style.ToString()) { Standard14 = style }) is { } program ? _document.EmbedFont(program.Data, program.FaceIndex) : null);
        }

        return (family, font);
    }

    /// <summary>A font file that is damaged, or whose licence forbids embedding, is as good as none.</summary>
    private static PdfCanvasFont? Guard(Func<PdfCanvasFont?> load)
    {
        try
        {
            return load();
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
