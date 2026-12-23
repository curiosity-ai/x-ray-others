using System.Xml.Linq;

namespace XRay.Visio.Internal;

/// <summary>
/// Works out the cells whose value is "Themed": the quick style cells of the shape choose a colour and a style of the theme
/// ([MS-VSDX] 2.2.7.4 and 2.4.4.268 to 2.4.4.278).
/// </summary>
internal sealed class ThemeValues
{
    private readonly DrawingData _data;
    private readonly ShapeNode _shape;
    private readonly bool _connector;
    private readonly Theme? _colours;
    private readonly Theme? _styles;
    private readonly Theme? _fonts;
    private readonly int _variationColour;
    private readonly int _variationStyle;

    public ThemeValues(DrawingData data, ShapeNode shape)
    {
        _data = data;
        _shape = shape;
        _connector = Raw("QuickStyleType", 0) switch
        {
            0 => shape.Is1D,
            3 => true,
            _ => false,
        };
        _colours = Find("ColorSchemeIndex", t => t.ColourScheme);
        _styles = _connector ? Find("ConnectorSchemeIndex", t => t.ConnectorScheme) : Find("EffectSchemeIndex", t => t.EffectScheme);
        _fonts = Find("FontSchemeIndex", t => t.FontScheme);
        _variationColour = Scheme("VariationColorIndex");
        _variationStyle = Scheme("VariationStyleIndex");
    }

    private Rgba Accent(string cell) => _colours?.SchemeColour(Raw(cell, 100), _variationColour) ?? Rgba.Black;

    /// <summary>The value of a cell, or null when the root style sheet holds it.</summary>
    public Cell? Evaluate(string name)
    {
        switch (name)
        {
            case "FillForegnd" or "FillBkgnd":
                return Hex(FillColour(name == "FillBkgnd"));
            case "FillForegndTrans" or "FillBkgndTrans":
                return FillColour(name == "FillBkgndTrans") is { } fill ? new Cell(1 - fill.A) : null;
            case "FillPattern":
                return Fill() is { } style ? new Cell(style.Name.LocalName == "noFill" ? 0 : Pattern()) : null;
            case "FillGradientEnabled":
                return Fill() is { } gradient ? new Cell(gradient.Name.LocalName == "gradFill" ? 1 : 0) : null;
            case "FillGradientDir":
                return Fill() is { } direction ? new Cell(GradientDirection(direction)) : null;
            case "FillGradientAngle":
                return Fill() is { } angle ? new Cell(GradientAngle(angle)) : null;
            case "RotateGradientWithShape":
                return Fill() is { } rotate ? new Cell((string?)rotate.Attribute("rotWithShape") is "0" or "false" ? 0 : 1) : null;
            case "LineColor":
                return Hex(LineColour());
            case "LineColorTrans":
                return LineColour() is { } line ? new Cell(1 - line.A) : null;
            case "LineWeight":
                return Line() is { } weight ? new Cell(Theme.Attribute(weight, "w", 9525) / 914400.0) : null;
            case "LineCap":
                return Line() is { } cap ? new Cell((string?)cap.Attribute("cap") switch { "rnd" => 0, "sq" => 2, _ => 1 }) : null;
            case "LinePattern":
                return Line() is { } pattern ? new Cell(pattern.Elements().Any(e => e.Name.LocalName == "noFill") ? 0 : LineExtra()?.Pattern ?? 1) : null;
            case "LineGradientEnabled":
                return new Cell(0);
            case "Rounding":
                return LineExtra() is { } rounding ? new Cell(rounding.Rounding) : null;
            case "BeginArrow":
                return LineExtra() is { } begin ? new Cell(begin.Begin) : null;
            case "BeginArrowSize":
                return LineExtra() is { } beginSize ? new Cell(beginSize.BeginSize) : null;
            case "EndArrow":
                return LineExtra() is { } end ? new Cell(end.End) : null;
            case "EndArrowSize":
                return LineExtra() is { } endSize ? new Cell(endSize.EndSize) : null;
            case "ShdwPattern":
                return Effects() is null ? null : new Cell(Shadow() is null ? 0 : 1);
            case "ShapeShdwType":
                return Shadow() is { } type ? new Cell(type.Name.LocalName == "innerShdw" ? 3 : 1) : null;
            case "ShdwForegnd":
                return Hex(ShadowColour());
            case "ShdwForegndTrans":
                return ShadowColour() is { } shadow ? new Cell(1 - shadow.A) : null;
            case "ShapeShdwBlur":
                return Shadow() is { } blur ? new Cell(Theme.Attribute(blur, "blurRad") / 914400.0) : null;
            case "ShapeShdwOffsetX":
                return Shadow() is { } x ? new Cell(Theme.Attribute(x, "dist") / 914400.0 * Math.Cos(Theme.Attribute(x, "dir") / 60000.0 * Math.PI / 180)) : null;
            case "ShapeShdwOffsetY":
                return Shadow() is { } y ? new Cell(-Theme.Attribute(y, "dist") / 914400.0 * Math.Sin(Theme.Attribute(y, "dir") / 60000.0 * Math.PI / 180)) : null;
            case "ShapeShdwScaleFactor":
                return Shadow() is { } scale ? new Cell(Theme.Attribute(scale, "sx", 100000) / 100000.0) : null;
            case "Color":
                return Hex(TextColour());
            case "Style":
                return Font() is { } font ? new Cell(font.Style) : null;
            case "Font":
                return _fonts?.LatinFont is { } latin && Raw("QuickStyleFontMatrix", 0) != 0 ? new Cell(latin) : null;
            case "AsianFont":
                return _fonts?.AsianFont is { } asian ? new Cell(asian) : null;
            case "ComplexScriptFont":
                return _fonts?.ComplexFont is { } complex ? new Cell(complex) : null;
            default:
                return null;
        }
    }

    /// <summary>The stops of the theme's gradient; null when the style is not one.</summary>
    public List<GradientStop>? GradientStops()
    {
        if (Fill() is not { Name.LocalName: "gradFill" } gradient || _colours is null)
        {
            return null;
        }

        var accent = Accent("QuickStyleFillColor");
        var stops = new List<GradientStop>();
        foreach (var stop in gradient.Descendants().Where(e => e.Name.LocalName == "gs").Take(100))
        {
            stops.Add(new GradientStop(Theme.Attribute(stop, "pos") / 100000.0, _colours.Colour(stop, accent) ?? accent));
        }

        return stops.Count > 0 ? stops : null;
    }

    private static Cell? Hex(Rgba? colour) => colour is { } value ? new Cell(value.Hex) : null;

    private Rgba? FillColour(bool second)
    {
        if (Fill() is not { } fill || _colours is null)
        {
            return null;
        }

        var accent = Accent("QuickStyleFillColor");
        var colour = fill.Name.LocalName == "gradFill"
            ? _colours.Colour(second ? fill.Descendants().LastOrDefault(e => e.Name.LocalName == "gs") : fill.Descendants().FirstOrDefault(e => e.Name.LocalName == "gs"), accent)
            : _colours.Colour(fill, accent);
        return colour is { } value ? Contrast(value, 8, () => [value, LineColour(false) ?? value]) : null;
    }

    private Rgba? LineColour(bool contrast = true)
    {
        if (Line() is not { } line || _colours is null)
        {
            return null;
        }

        var accent = Accent("QuickStyleLineColor");
        var colour = _colours.Colour(line.Elements().FirstOrDefault(e => e.Name.LocalName == "solidFill"), accent) ?? accent;
        return contrast ? Contrast(colour, 4, () => [colour, FillColour(false) ?? colour]) : colour;
    }

    private Rgba? ShadowColour() => Shadow() is { } shadow && _colours is not null ? _colours.Colour(shadow, Accent("QuickStyleShadowColor")) : null;

    private Rgba? TextColour()
    {
        if (Font() is not { } font || _colours is null)
        {
            return null;
        }

        var accent = Accent("QuickStyleFontColor");
        var colour = _colours.Colour(font.Colour, accent) ?? accent;
        return Contrast(colour, 2, () => [colour, FillColour(false) ?? colour, LineColour(false) ?? colour]);
    }

    /// <summary>Keeps a colour visible on the page's background where QuickStyleVariation asks for it.</summary>
    private Rgba Contrast(Rgba colour, int bit, Func<Rgba[]> alternatives)
    {
        if ((Raw("QuickStyleVariation", 0) & bit) == 0 || _colours is null)
        {
            return colour;
        }

        var background = _colours.Background.Luminance;
        if (Math.Abs(background - colour.Luminance) >= 0.1666)
        {
            return colour;
        }

        return background <= 0.7292 ? Rgba.White : alternatives().MaxBy(c => Math.Abs(background - c.Luminance));
    }

    private int Pattern()
    {
        var index = Matrix("QuickStyleFillMatrix", v => v.Fill) - 1;
        return _styles is not null && !_connector && (uint)index < (uint)_styles.FillPatterns.Count ? _styles.FillPatterns[index] : 1;
    }

    private XElement? Fill() => Style(Matrix("QuickStyleFillMatrix", v => v.Fill), _connector ? _styles?.ConnectorFills : _styles?.Fills);

    private XElement? Line() => Style(Matrix("QuickStyleLineMatrix", v => v.Line), _connector ? _styles?.ConnectorLines : _styles?.Lines);

    private XElement? Effects() => Style(Matrix("QuickStyleEffectsMatrix", v => v.Effect), _connector ? _styles?.ConnectorEffects : _styles?.Effects);

    private XElement? Shadow() => Effects()?.Descendants().FirstOrDefault(e => e.Name.LocalName is "outerShdw" or "innerShdw");

    private ThemeLine? LineExtra()
    {
        // The first entry is that of the root style, so the index is not shifted.
        var index = Matrix("QuickStyleLineMatrix", v => v.Line);
        var extras = _connector ? _styles?.ConnectorLineExtras : _styles?.LineExtras;
        return index > 0 && extras is { Count: > 0 } ? extras[Math.Min(index, extras.Count - 1)] : null;
    }

    private (int Style, XElement? Colour)? Font()
    {
        var index = Matrix("QuickStyleFontMatrix", v => v.Font);
        var fonts = _connector ? _styles?.ConnectorFonts : _styles?.Fonts;
        return index > 0 && fonts is { Count: > 0 } ? fonts[Math.Min(index, fonts.Count) - 1] : null;
    }

    private static XElement? Style(int index, List<XElement>? styles) => index > 0 && styles is { Count: > 0 } ? styles[Math.Min(index, styles.Count) - 1] : null;

    /// <summary>The number of the style, from 1; 0 for the root style sheet.</summary>
    private int Matrix(string cell, Func<ThemeVariation, int> part)
    {
        var index = Raw(cell, 0);
        return index >= 100 ? _styles?.Variation(index, _variationStyle) is { } variation ? part(variation) : 1 : index;
    }

    private Theme? Find(string cell, Func<Theme, int> number)
    {
        if (_data.Themes.Count == 0)
        {
            return null;
        }

        var index = Scheme(cell);
        return index == 0 ? null : _data.Themes.Find(t => number(t) == index) ?? _data.Themes[0];
    }

    /// <summary>
    /// A scheme index. 65534 on a shape means that of the page; for a member of a group the group comes first, because Visio writes the
    /// index of a group pasted from another page on the group alone.
    /// </summary>
    private int Scheme(string cell)
    {
        for (var shape = _shape; shape is not null; shape = shape.Parent)
        {
            var found = shape.Raw(cell, out _);
            if (found is { Number: >= 0 and < 65534 })
            {
                return (int)found.Number;
            }
        }

        return (int)Math.Clamp(_shape.Page.Number(cell, 0), 0, 65535);
    }

    private int Raw(string cell, int fallback)
    {
        var found = _shape.Raw(cell, out _);
        return found is null || double.IsNaN(found.Number) || found.Number is < 0 or > 65535 ? fallback : (int)found.Number;
    }

    private static double GradientAngle(XElement fill)
    {
        var angle = fill.Elements().FirstOrDefault(e => e.Name.LocalName == "lin") is { } linear ? Theme.Attribute(linear, "ang") / 60000.0 : 0;
        return (360 - (angle % 360)) % 360 * Math.PI / 180;
    }

    /// <summary>The FillGradientDir that matches a path gradient: radial or rectangular, by where its focus is.</summary>
    private static int GradientDirection(XElement fill)
    {
        if (fill.Elements().FirstOrDefault(e => e.Name.LocalName == "path") is not { } path)
        {
            return 0;
        }

        var focus = path.Elements().FirstOrDefault(e => e.Name.LocalName == "fillToRect");
        int left = focus is null ? 50000 : Theme.Attribute(focus, "l"), top = focus is null ? 50000 : Theme.Attribute(focus, "t");
        int right = focus is null ? 50000 : Theme.Attribute(focus, "r"), bottom = focus is null ? 50000 : Theme.Attribute(focus, "b");
        var x = left > right ? 1 : left < right ? -1 : 0;
        var y = top > bottom ? 1 : top < bottom ? -1 : 0;
        var radial = (string?)path.Attribute("path") == "circle";
        return (x, y) switch
        {
            (1, 1) => radial ? 1 : 8,
            (-1, 1) => radial ? 2 : 9,
            (0, 1) => radial ? 4 : 10,
            (0, -1) => radial ? 5 : 10,
            (1, -1) => radial ? 6 : 11,
            (-1, -1) => radial ? 7 : 12,
            _ => radial ? 3 : 10,
        };
    }
}
