using System.Globalization;
using System.Text;
using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>Writes a drawing as SVG 1.1. Everything that comes from the file is escaped or checked.</summary>
internal sealed class SvgWriter(TextWriter writer, VisioSvgOptions options, int maxImagePixels, ReadContext context)
{
    private readonly Dictionary<object, string> _definitions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _tiles = new(StringComparer.Ordinal);
    private int _next;
    private int _items;

    public void Write(Drawing drawing, string? title, Func<int, string?> pageLink)
    {
        writer.Write("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 ");
        writer.Write($"{N(drawing.Width)} {N(drawing.Height)}\"");
        if (options.IncludeSize)
        {
            writer.Write($" width=\"{N(drawing.Width)}pt\" height=\"{N(drawing.Height)}pt\"");
        }

        writer.Write(">\n");
        if (!string.IsNullOrEmpty(title))
        {
            writer.Write($"<title>{Escape(title)}</title>\n");
        }

        if (options.Background is { } background && Rgba.ParseHex(background) is { } colour)
        {
            writer.Write($"<rect width=\"{N(drawing.Width)}\" height=\"{N(drawing.Height)}\" fill=\"{colour.Hex}\"/>\n");
        }

        Items(drawing.Items, pageLink);
        writer.Write("</svg>\n");
    }

    private static string N(double value)
    {
        value = Math.Round(double.IsFinite(value) ? value : 0, 3);
        return (value == 0 ? 0 : value).ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>A factor of a matrix, which needs more digits than a coordinate.</summary>
    private static string F(double value)
    {
        value = double.IsFinite(value) ? value : 0;
        return (value == 0 ? 0 : value).ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string M(Matrix m) => $"matrix({F(m.A)} {F(m.B)} {F(m.C)} {F(m.D)} {N(m.E)} {N(m.F)})";

    /// <summary>Text for element content and attribute values, without the characters XML does not allow.</summary>
    public static string Escape(string text)
    {
        if (text.AsSpan().IndexOfAny("&<>\"'") < 0 && !text.AsSpan().ContainsAnyInRange('\0', '\u001F') && !text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF') && !text.AsSpan().ContainsAnyInRange('\uFFFE', '\uFFFF'))
        {
            return text;
        }

        var result = new StringBuilder(text.Length + 16);
        foreach (var rune in text.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '&':
                    result.Append("&amp;");
                    break;
                case '<':
                    result.Append("&lt;");
                    break;
                case '>':
                    result.Append("&gt;");
                    break;
                case '"':
                    result.Append("&quot;");
                    break;
                case '\'':
                    result.Append("&#39;");
                    break;
                case >= ' ' and not (0xFFFE or 0xFFFF) or '\t' or '\n':
                    result.Append(rune.ToString());
                    break;
            }
        }

        return result.ToString();
    }

    private static string PathText(PathData path)
    {
        var text = new StringBuilder(path.Points.Count * 14);
        var at = 0;
        foreach (var op in path.Ops)
        {
            switch (op)
            {
                case PathOp.Move:
                    Point('M', 1);
                    break;
                case PathOp.Line:
                    Point('L', 1);
                    break;
                case PathOp.Curve:
                    Point('C', 3);
                    break;
                default:
                    text.Append('Z');
                    break;
            }
        }

        return text.ToString();

        void Point(char letter, int count)
        {
            text.Append(letter);
            for (var i = 0; i < count; i++, at++)
            {
                text.Append(i > 0 ? " " : "").Append(N(path.Points[at].X)).Append(' ').Append(N(path.Points[at].Y));
            }
        }
    }

    private string NewId() => $"{options.IdPrefix}{(++_next).ToString(CultureInfo.InvariantCulture)}";

    private void Items(List<DrawItem> items, Func<int, string?> pageLink)
    {
        foreach (var item in items)
        {
            if ((++_items & 0xFF) == 0)
            {
                context.Token.ThrowIfCancellationRequested();
            }

            switch (item)
            {
                case PathItem path:
                    Path(path);
                    break;
                case TextItem text:
                    Text(text);
                    break;
                case ImageItem image:
                    Image(image);
                    break;
                case GroupItem group:
                    Group(group, pageLink);
                    break;
            }
        }
    }

    private void Group(GroupItem group, Func<int, string?> pageLink)
    {
        if (group.Items.Count == 0)
        {
            return;
        }

        if (group.Clip is { } clip)
        {
            if (!_definitions.TryGetValue(clip, out var id))
            {
                _definitions[clip] = id = NewId();
                writer.Write($"<clipPath id=\"{id}\"><path clip-rule=\"evenodd\" d=\"{PathText(clip)}\"/></clipPath>\n");
            }

            writer.Write($"<g clip-path=\"url(#{id})\">\n");
        }

        var link = group.Link ?? (group.LinkPage is { } page ? pageLink(page) : null);
        if (link is not null)
        {
            var escaped = Escape(link);
            writer.Write($"<a href=\"{escaped}\" xlink:href=\"{escaped}\"{(group.Link is null ? "" : " target=\"_blank\" rel=\"noopener noreferrer\"")}>\n");
            if (!string.IsNullOrWhiteSpace(group.LinkTitle))
            {
                writer.Write($"<title>{Escape(group.LinkTitle)}</title>\n");
            }
        }

        Items(group.Items, pageLink);
        writer.Write(link is not null ? "</a>\n" : "");
        writer.Write(group.Clip is not null ? "</g>\n" : "");
    }

    private void Path(PathItem item)
    {
        var fill = item.Fill is null ? " fill=\"none\"" : $" {Paint("fill", item.Fill)}{(item.EvenOdd ? " fill-rule=\"evenodd\"" : "")}";
        writer.Write($"<path d=\"{PathText(item.Path)}\"{fill}");
        if (item.Stroke is { } stroke)
        {
            writer.Write($" stroke=\"{stroke.Colour.Hex}\" stroke-width=\"{N(stroke.Width)}\"");
            writer.Write(stroke.Colour.A < 1 ? $" stroke-opacity=\"{N(stroke.Colour.A)}\"" : "");
            writer.Write(stroke.Cap switch { Cap.Round => " stroke-linecap=\"round\"", Cap.Square => " stroke-linecap=\"square\"", _ => "" });
            writer.Write(stroke.RoundJoin ? " stroke-linejoin=\"round\"" : "");
            if (stroke.Dashes is { } dashes)
            {
                writer.Write($" stroke-dasharray=\"{string.Join(' ', dashes.Select(N))}\"");
            }
        }

        writer.Write("/>\n");
    }

    /// <summary>The attributes for a paint; what it refers to is written before the element that uses it.</summary>
    private string Paint(string attribute, Paint paint)
    {
        switch (paint)
        {
            case SolidPaint solid:
                return $"{attribute}=\"{solid.Colour.Hex}\"{(solid.Colour.A < 1 ? $" {attribute}-opacity=\"{F(solid.Colour.A)}\"" : "")}";
            case LinearPaint linear:
                var id = NewId();
                writer.Write($"<linearGradient id=\"{id}\" gradientUnits=\"userSpaceOnUse\" x1=\"{N(linear.From.X)}\" y1=\"{N(linear.From.Y)}\" x2=\"{N(linear.To.X)}\" y2=\"{N(linear.To.Y)}\">");
                Stops(linear.Stops);
                writer.Write("</linearGradient>\n");
                return $"{attribute}=\"url(#{id})\"";
            case RadialPaint radial:
                id = NewId();
                writer.Write($"<radialGradient id=\"{id}\" gradientUnits=\"userSpaceOnUse\" cx=\"0\" cy=\"0\" r=\"1\" gradientTransform=\"{M(radial.Matrix)}\">");
                Stops(radial.Stops);
                writer.Write("</radialGradient>\n");
                return $"{attribute}=\"url(#{id})\"";
            case TilePaint tile:
                return $"{attribute}=\"url(#{Tile(tile)})\"";
            default:
                return $"{attribute}=\"none\"";
        }
    }

    private void Stops(IReadOnlyList<GradientStop> stops)
    {
        foreach (var stop in stops)
        {
            writer.Write($"<stop offset=\"{F(stop.Position)}\" stop-color=\"{stop.Colour.Hex}\"{(stop.Colour.A < 1 ? $" stop-opacity=\"{N(stop.Colour.A)}\"" : "")}/>");
        }
    }

    private string Tile(TilePaint tile)
    {
        string lines = PathText(tile.Lines), dots = PathText(tile.Dots);
        var key = $"{tile.Size}|{tile.Weight}|{lines}|{dots}|{tile.Foreground}|{tile.Background}";
        if (_tiles.TryGetValue(key, out var id))
        {
            return id;
        }

        _tiles[key] = id = NewId();
        var size = N(tile.Size);
        writer.Write($"<pattern id=\"{id}\" patternUnits=\"userSpaceOnUse\" width=\"{size}\" height=\"{size}\">");
        if (tile.Background.A > 0)
        {
            writer.Write($"<rect width=\"{size}\" height=\"{size}\" {Paint("fill", new SolidPaint(tile.Background))}/>");
        }

        var foreground = tile.Foreground;
        if (lines.Length > 0)
        {
            writer.Write($"<path d=\"{lines}\" fill=\"none\" stroke=\"{foreground.Hex}\" stroke-width=\"{N(tile.Weight)}\"{(foreground.A < 1 ? $" stroke-opacity=\"{N(foreground.A)}\"" : "")}/>");
        }

        if (dots.Length > 0)
        {
            writer.Write($"<path d=\"{dots}\" {Paint("fill", new SolidPaint(foreground))}/>");
        }

        writer.Write("</pattern>\n");
        return id;
    }

    private void Text(TextItem item)
    {
        var family = new StringBuilder();
        foreach (var name in new[] { item.Face.Family, item.Face.Substitute })
        {
            if (!string.IsNullOrEmpty(name))
            {
                // In a CSS string a quote and a backslash would end it or start an escape.
                family.Append(family.Length > 0 ? "," : "").Append('\'').Append(new string([.. name.Where(c => c is not ('\'' or '"' or '\\' or ';' or '<') && !char.IsControl(c))])).Append('\'');
            }
        }

        var width = item.Width * item.Stretch;
        var matrix = item.RightToLeft ? Matrix.CreateTranslation(width, 0) * item.Matrix : item.Matrix;
        var upright = matrix is { A: 1, B: 0, C: 0, D: 1 };
        writer.Write(upright ? $"<text x=\"{N(matrix.E)}\" y=\"{N(matrix.F)}\"" : $"<text transform=\"{M(matrix)}\"");
        writer.Write($" font-family=\"{Escape(family.ToString())},sans-serif\" font-size=\"{N(item.Size)}\"");
        writer.Write(item.Face.Bold ? " font-weight=\"bold\"" : "");
        writer.Write(item.Face.Italic ? " font-style=\"italic\"" : "");
        writer.Write(item.Colour is { R: 0, G: 0, B: 0, A: 1 } ? "" : $" {Paint("fill", new SolidPaint(item.Colour))}");
        writer.Write(item.RightToLeft ? " direction=\"rtl\"" : "");
        writer.Write(width > 0 ? $" textLength=\"{N(width)}\" lengthAdjust=\"spacingAndGlyphs\"" : "");
        writer.Write($" xml:space=\"preserve\">{Escape(item.Text)}</text>\n");
    }

    private void Image(ImageItem item)
    {
        var image = item.Image;
        if (!_definitions.TryGetValue(image.Bytes, out var id))
        {
            var (bytes, type) = image.Kind switch
            {
                ImageKind.Png => (image.Bytes, "image/png"),
                ImageKind.Jpeg => (image.Bytes, "image/jpeg"),
                ImageKind.Gif => (image.Bytes, "image/gif"),
                _ => (image.ToPng(maxImagePixels, context.Token), "image/png"),
            };
            if (bytes is null)
            {
                context.Warn("A picture is damaged or too large and was not drawn.");
                _definitions[image.Bytes] = "";
                return;
            }

            // The picture is a square of 100 units here, which its matrix brings to its place.
            _definitions[image.Bytes] = id = NewId();
            writer.Write($"<defs><image id=\"{id}\" width=\"100\" height=\"100\" preserveAspectRatio=\"none\" xlink:href=\"data:{type};base64,");
            const int Chunk = 3 * 16_384;
            for (var at = 0; at < bytes.Length; at += Chunk)
            {
                context.Token.ThrowIfCancellationRequested();
                writer.Write(Convert.ToBase64String(bytes, at, Math.Min(Chunk, bytes.Length - at)));
            }

            writer.Write("\"/></defs>\n");
        }

        if (id.Length > 0)
        {
            writer.Write($"<use xlink:href=\"#{id}\" transform=\"{M(Matrix.CreateScale(0.01, 0.01) * item.Matrix)}\"{(item.Opacity < 1 ? $" opacity=\"{N(item.Opacity)}\"" : "")}/>\n");
        }
    }
}
