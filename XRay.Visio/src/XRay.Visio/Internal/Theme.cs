using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace XRay.Visio.Internal;

/// <summary>A stop of a gradient; the position runs from 0 to 1.</summary>
internal readonly record struct GradientStop(double Position, Rgba Colour);

/// <summary>What a theme says about a line that DrawingML has no attributes for.</summary>
internal readonly record struct ThemeLine(double Rounding, int Begin, int BeginSize, int End, int EndSize, int Pattern);

/// <summary>A variant of a theme: which style of each matrix it takes.</summary>
internal readonly record struct ThemeVariation(int Fill, int Line, int Effect, int Font);

/// <summary>
/// A theme part: DrawingML with the extensions of [MS-VSDX] 2.3.4.2. Only the parts that a 'Themed' cell can ask for are kept.
/// </summary>
internal sealed class Theme
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly string[] SchemeNames = ["dk1", "lt1", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6"];

    private readonly Dictionary<string, Rgba> _colours = new(StringComparer.Ordinal);
    private readonly List<Rgba[]> _variationColours = [];
    private readonly List<ThemeVariation[]> _variationStyles = [];

    /// <summary>The numbers by which ColorSchemeIndex, EffectSchemeIndex, ConnectorSchemeIndex and FontSchemeIndex refer to the theme.</summary>
    public int ColourScheme { get; private set; } = -1;

    public int EffectScheme { get; private set; } = -1;

    public int ConnectorScheme { get; private set; } = -1;

    public int FontScheme { get; private set; } = -1;

    public List<XElement> Fills { get; } = [];

    public List<XElement> Lines { get; } = [];

    public List<XElement> Effects { get; } = [];

    public List<XElement> ConnectorFills { get; } = [];

    public List<XElement> ConnectorLines { get; } = [];

    public List<XElement> ConnectorEffects { get; } = [];

    public List<ThemeLine> LineExtras { get; } = [];

    public List<ThemeLine> ConnectorLineExtras { get; } = [];

    public List<int> FillPatterns { get; } = [];

    /// <summary>The style bits and the colour of the text of each style.</summary>
    public List<(int Style, XElement? Colour)> Fonts { get; } = [];

    public List<(int Style, XElement? Colour)> ConnectorFonts { get; } = [];

    public string? LatinFont { get; private set; }

    public string? AsianFont { get; private set; }

    public string? ComplexFont { get; private set; }

    public Rgba Background { get; private set; } = Rgba.White;

    public static Theme Read(XmlReader reader)
    {
        var theme = new Theme();
        var root = LoadShallow(reader);
        if (root is null)
        {
            return theme;
        }

        foreach (var element in root.Descendants())
        {
            switch (element.Name.LocalName)
            {
                case "clrScheme":
                    theme.ColourScheme = SchemeId(element);
                    foreach (var colour in element.Elements().Where(e => e.Name.LocalName != "extLst"))
                    {
                        theme._colours.TryAdd(colour.Name.LocalName, theme.Colour(colour, null) ?? Rgba.Black);
                    }

                    break;
                case "bkgnd" when element.Name.Namespace != A:
                    theme.Background = theme.Colour(element, null) ?? Rgba.White;
                    break;
                case "variationClrScheme":
                    theme._variationColours.Add([.. element.Elements().Where(e => e.Name.LocalName.StartsWith("varColor", StringComparison.Ordinal)).Select(e => theme.Colour(e, null) ?? Rgba.Black)]);
                    break;
                case "variationStyleScheme":
                    theme._variationStyles.Add([.. element.Elements().Where(e => e.Name.LocalName == "varStyle").Select(e =>
                        new ThemeVariation(Attribute(e, "fillIdx"), Attribute(e, "lineIdx"), Attribute(e, "effectIdx"), Attribute(e, "fontIdx")))]);
                    break;
                case "fontScheme":
                    theme.FontScheme = SchemeId(element);
                    var minor = element.Element(A + "minorFont");
                    theme.LatinFont = Typeface(minor, "latin");
                    theme.AsianFont = Typeface(minor, "ea");
                    theme.ComplexFont = Typeface(minor, "cs");
                    break;
                case "fmtScheme":
                    AddStyles(element, theme.Fills, theme.Lines, theme.Effects);
                    break;
                case "fmtConnectorScheme":
                    AddStyles(element, theme.ConnectorFills, theme.ConnectorLines, theme.ConnectorEffects);
                    break;
                case "fmtSchemeEx":
                    theme.EffectScheme = SchemeId(element);
                    break;
                case "fmtConnectorSchemeEx":
                    theme.ConnectorScheme = SchemeId(element);
                    break;
                case "fillProps":
                    theme.FillPatterns.Add(Attribute(element, "pattern", 1));
                    break;
                case "lineEx":
                    var target = element.Parent?.Parent?.Name.LocalName == "fmtConnectorSchemeLineStyles" ? theme.ConnectorLineExtras : theme.LineExtras;
                    target.Add(new ThemeLine(
                        Attribute(element, "rndg") / 914400.0,
                        Attribute(element, "start"),
                        Attribute(element, "startSize", 2),
                        Attribute(element, "end"),
                        Attribute(element, "endSize", 2),
                        Attribute(element, "pattern", 1)));
                    break;
                case "fontProps":
                    var fonts = element.Parent?.Name.LocalName == "connectorFontStyles" ? theme.ConnectorFonts : theme.Fonts;
                    fonts.Add((Attribute(element, "style"), element.Elements().FirstOrDefault(e => e.Name.LocalName == "color")));
                    break;
            }
        }

        return theme;
    }

    /// <summary>The colour that a QuickStyle colour index stands for ([MS-VSDX] 2.4.4.270).</summary>
    public Rgba SchemeColour(int index, int variation)
    {
        // Visio also writes 200 to 206; the values it caches show the same colours.
        if (index is >= 200 and <= 206)
        {
            index -= 100;
        }

        if (index is >= 100 and <= 106)
        {
            var colours = (uint)variation < (uint)_variationColours.Count ? _variationColours[variation] : _variationColours.Count > 0 ? _variationColours[0] : [];
            return index - 100 < colours.Length ? colours[index - 100] : Named("accent1");
        }

        return index == 8 ? Background : (uint)index < (uint)SchemeNames.Length ? Named(SchemeNames[index]) : Rgba.Black;
    }

    /// <summary>The style a QuickStyle matrix index of 100 to 103 stands for.</summary>
    public ThemeVariation? Variation(int index, int variation)
    {
        var styles = (uint)variation < (uint)_variationStyles.Count ? _variationStyles[variation] : _variationStyles.Count > 0 ? _variationStyles[0] : [];
        return (uint)(index - 100) < (uint)styles.Length ? styles[index - 100] : null;
    }

    /// <summary>The colour an element holds, "phClr" standing for the shape's own; null when it holds none.</summary>
    public Rgba? Colour(XElement? holder, Rgba? placeholder)
    {
        var element = holder?.Elements().FirstOrDefault(e => e.Name.LocalName is "srgbClr" or "schemeClr" or "sysClr" or "prstClr" or "scrgbClr" or "hslClr");
        if (element is null)
        {
            return null;
        }

        var value = (string?)element.Attribute("val") ?? "";
        Rgba? found = element.Name.LocalName switch
        {
            "srgbClr" => Rgba.ParseHex(value),
            "sysClr" => Rgba.ParseHex((string?)element.Attribute("lastClr")) ?? (value == "window" ? Rgba.White : Rgba.Black),
            "schemeClr" => value == "phClr" ? placeholder ?? Rgba.Black : Named(value),
            "prstClr" => value == "white" ? Rgba.White : Rgba.Black,
            "scrgbClr" => new Rgba(FromLinear(Attribute(element, "r") / 1e5), FromLinear(Attribute(element, "g") / 1e5), FromLinear(Attribute(element, "b") / 1e5)),
            _ => null,
        };
        return found is { } colour ? Transform(colour, element) : null;
    }

    private Rgba Named(string name)
    {
        name = name switch
        {
            "tx1" => "dk1",
            "bg1" => "lt1",
            "tx2" => "dk2",
            "bg2" => "lt2",
            _ => name,
        };
        return _colours.GetValueOrDefault(name, Rgba.Black);
    }

    /// <summary>The colour transforms of ECMA-376 part 1, 20.1.2.3, in the order they are written.</summary>
    private static Rgba Transform(Rgba colour, XElement element)
    {
        foreach (var step in element.Elements().Take(32))
        {
            var value = Attribute(step, "val") / 100000.0;
            switch (step.Name.LocalName)
            {
                case "tint":
                    colour = Linear(colour, c => (c * value) + (1 - value));
                    break;
                case "shade":
                    colour = Linear(colour, c => c * value);
                    break;
                case "alpha":
                    colour = colour.WithAlpha(value);
                    break;
                case "alphaMod":
                    colour = colour.WithAlpha(colour.A * value);
                    break;
                case "alphaOff":
                    colour = colour.WithAlpha(colour.A + value);
                    break;
                case "lumMod":
                    colour = Hsl(colour, (h, s, l) => (h, s, l * value));
                    break;
                case "lumOff":
                    colour = Hsl(colour, (h, s, l) => (h, s, l + value));
                    break;
                case "lum":
                    colour = Hsl(colour, (h, s, _) => (h, s, value));
                    break;
                case "satMod":
                    colour = Hsl(colour, (h, s, l) => (h, s * value, l));
                    break;
                case "satOff":
                    colour = Hsl(colour, (h, s, l) => (h, s + value, l));
                    break;
                case "sat":
                    colour = Hsl(colour, (h, _, l) => (h, value, l));
                    break;
                case "hueMod":
                    colour = Hsl(colour, (h, s, l) => (h * value, s, l));
                    break;
                case "hueOff":
                    colour = Hsl(colour, (h, s, l) => (h + (Attribute(step, "val") / 21600000.0), s, l));
                    break;
            }
        }

        return colour;
    }

    private static Rgba Linear(Rgba colour, Func<double, double> change) => new(
        FromLinear(change(ToLinear(colour.R))),
        FromLinear(change(ToLinear(colour.G))),
        FromLinear(change(ToLinear(colour.B))),
        colour.A);

    private static double ToLinear(byte value)
    {
        var v = value / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static byte FromLinear(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return (byte)Math.Round(255 * (value <= 0.0031308 ? value * 12.92 : (1.055 * Math.Pow(value, 1 / 2.4)) - 0.055));
    }

    private static Rgba Hsl(Rgba colour, Func<double, double, double, (double H, double S, double L)> change)
    {
        double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        double l = (max + min) / 2, s = 0, h = 0;
        if (delta > 0)
        {
            s = l > 0.5 ? delta / (2 - max - min) : delta / (max + min);
            h = max == r ? ((g - b) / delta) + (g < b ? 6 : 0) : max == g ? ((b - r) / delta) + 2 : ((r - g) / delta) + 4;
            h /= 6;
        }

        (h, s, l) = change(h, s, l);
        h -= Math.Floor(h);
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        var q = l < 0.5 ? l * (1 + s) : l + s - (l * s);
        var p = (2 * l) - q;
        return new Rgba(Channel(h + (1 / 3.0)), Channel(h), Channel(h - (1 / 3.0)), colour.A);

        byte Channel(double t)
        {
            t -= Math.Floor(t);
            var v = t < 1 / 6.0 ? p + ((q - p) * 6 * t) : t < 0.5 ? q : t < 2 / 3.0 ? p + ((q - p) * ((2 / 3.0) - t) * 6) : p;
            return (byte)Math.Round(255 * Math.Clamp(v, 0, 1));
        }
    }

    private static void AddStyles(XElement scheme, List<XElement> fills, List<XElement> lines, List<XElement> effects)
    {
        foreach (var list in scheme.Elements())
        {
            switch (list.Name.LocalName)
            {
                case "fillStyleLst":
                    fills.AddRange(list.Elements());
                    break;
                case "lnStyleLst":
                    lines.AddRange(list.Elements());
                    break;
                case "effectStyleLst":
                    effects.AddRange(list.Elements());
                    break;
            }
        }
    }

    private static int SchemeId(XElement element) => element.Descendants().FirstOrDefault(e => e.Name.LocalName == "schemeID") is { } id ? Attribute(id, "schemeEnum", -1) : -1;

    private static string? Typeface(XElement? font, string name) => (string?)font?.Element(A + name)?.Attribute("typeface") is { Length: > 0 } typeface ? typeface : null;

    public static int Attribute(XElement element, string name, int fallback = 0) =>
        int.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>Loads the tree without elements nested absurdly deep: XElement disposes and searches by recursion in places.</summary>
    private static XElement? LoadShallow(XmlReader reader)
    {
        XElement? root = null;
        var stack = new Stack<XElement>();
        var count = 0;
        reader.Read();
        while (!reader.EOF && count < 200_000)
        {
            if (reader.NodeType == XmlNodeType.EndElement && stack.Count > 0)
            {
                stack.Pop();
            }
            else if (reader.NodeType == XmlNodeType.Element)
            {
                if (stack.Count >= 32)
                {
                    reader.Skip();
                    continue;
                }

                count++;
                var element = new XElement((XNamespace)reader.NamespaceURI + reader.LocalName);
                var empty = reader.IsEmptyElement;
                while (reader.MoveToNextAttribute())
                {
                    if (reader.NamespaceURI.Length == 0)
                    {
                        element.SetAttributeValue(reader.LocalName, reader.Value);
                    }
                }

                if (stack.TryPeek(out var parent))
                {
                    parent.Add(element);
                }
                else
                {
                    root ??= element;
                }

                if (!empty)
                {
                    stack.Push(element);
                }
            }

            reader.Read();
        }

        return root;
    }
}
