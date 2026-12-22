using System.Globalization;
using System.Text;

namespace XRay.Cgm.Internal;

/// <summary>
/// Writes a display list as SVG 1.1. Coordinates are transformed here, copies of segments included, so the file has no transform a reader
/// of its geometry would have to follow, except on text, images and patterns.
/// </summary>
internal sealed class SvgWriter
{
    private const string IdPrefix = "cgm-";
    private const int MaxDepth = 80;

    private readonly CgmPicture _picture;
    private readonly CgmSvgOptions _options;
    private readonly TextWriter _output;
    private readonly CancellationToken _token;
    private readonly string _format;
    private readonly Dictionary<string, string> _definitions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private long _written;
    private int _depth;

    public SvgWriter(CgmPicture picture, CgmSvgOptions options, TextWriter output, CancellationToken token)
    {
        _picture = picture;
        _options = options;
        _output = output;
        _token = token;
        _format = "0." + new string('#', Math.Clamp(options.Decimals, 0, 9));
    }

    public void Write()
    {
        var (a, b) = (_picture.Extent1, _picture.Extent2);
        var longest = Math.Max(_picture.Width, _picture.Height);
        var scale = longest > 0 && double.IsFinite(longest) && _options.ViewBoxSize > 0 ? _options.ViewBoxSize / longest : 1;
        var (width, height) = (_picture.Width * scale, _picture.Height * scale);

        // The first corner of the extent is the lower left one of the picture, wherever the axes point.
        var (sx, sy) = (b.X >= a.X ? scale : -scale, b.Y >= a.Y ? -scale : scale);
        var view = new Affine(sx, 0, 0, sy, -a.X * sx, height - (a.Y * sy));

        _output.Write("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" version=\"1.1\"");
        if (_options.IncludePhysicalSize && _picture.MillimetresPerUnit is { } mm && _picture.Width * mm is > 1 and < 100_000 && _picture.Height * mm is > 1 and < 100_000)
        {
            _output.Write($" width=\"{N(_picture.Width * mm)}mm\" height=\"{N(_picture.Height * mm)}mm\"");
        }

        _output.Write($" viewBox=\"0 0 {N(width)} {N(height)}\">\n");
        if (_picture.Name.Length > 0)
        {
            _output.Write($"<title>{Escape(_picture.Name)}</title>\n");
        }

        if (_options.IncludeBackground)
        {
            _output.Write($"<rect width=\"{N(width)}\" height=\"{N(height)}\" fill=\"{Colour(_picture.BackgroundColour ?? Rgba.White)}\"/>\n");
        }

        Items(_output, _picture.Items, view);
        _output.Write("</svg>\n");
        _output.Flush();
    }

    private void Items(TextWriter output, List<DisplayItem> items, Affine view)
    {
        if (++_depth > MaxDepth || !view.IsFinite)
        {
            _depth--;
            return;
        }

        ClipState? clip = null;
        foreach (var item in items)
        {
            if ((++_written & 0xFF) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            if (_written > _picture.MaxItems)
            {
                throw new CgmFormatException("The picture draws more items, copies of segments included, than CgmLoadOptions.MaxItems allows.");
            }

            // A structure is a container; its items carry their own clips.
            if (!ReferenceEquals(item.Clip, clip))
            {
                if (clip is not null)
                {
                    output.Write("</g>\n");
                }

                clip = item.Clip;
                if (clip is not null)
                {
                    output.Write($"<g clip-path=\"url(#{ClipPath(output, clip, view)})\">\n");
                }
            }

            switch (item)
            {
                case ShapeItem shape: Shape(output, shape, view); break;
                case TextItem text: Text(output, text, view); break;
                case ImageItem image: Image(output, image, view); break;
                case GroupItem group: Group(output, group, view); break;
                case SegmentItem segment: Items(output, segment.Segment.Items, view.After(segment.Transform)); break;
            }
        }

        if (clip is not null)
        {
            output.Write("</g>\n");
        }

        _depth--;
    }

    private void Group(TextWriter output, GroupItem group, Affine view)
    {
        var s = group.Structure;
        var hidden = !s.IsVisible && !_options.ShowHidden;
        if (!_options.IncludeStructures)
        {
            if (hidden)
            {
                output.Write("<g display=\"none\">\n");
            }

            Items(output, group.Items, view);
            if (hidden)
            {
                output.Write("</g>\n");
            }

            return;
        }

        var link = _options.IncludeLinks ? s.Links.FirstOrDefault(l => IsSafe(l.Uri)) : null;
        if (link is not null)
        {
            output.Write($"<a xlink:href=\"{Escape(link.Uri)}\"{(link.Title.Length > 0 ? $" xlink:title=\"{Escape(link.Title)}\"" : "")}>\n");
        }

        output.Write("<g");
        if (IsId(s.Id) && !s.Id.StartsWith(IdPrefix, StringComparison.Ordinal) && _ids.Add(s.Id))
        {
            output.Write($" id=\"{Escape(s.Id)}\"");
        }

        if (s.Type.Length > 0)
        {
            output.Write($" class=\"{Escape(s.Type)}\"");
        }

        if (s.Name is { Length: > 0 } name)
        {
            output.Write($" data-name=\"{Escape(name)}\"");
        }

        output.Write(hidden ? " display=\"none\">\n" : ">\n");
        if (s.ScreenTip is { Length: > 0 } tip)
        {
            output.Write($"<title>{Escape(tip)}</title>\n");
        }

        Items(output, group.Items, view);
        output.Write(link is null ? "</g>\n" : "</g>\n</a>\n");
    }

    /// <summary>An address that cannot run anything: relative, or with one of the ordinary schemes.</summary>
    private static bool IsSafe(string uri)
    {
        var colon = uri.IndexOf(':', StringComparison.Ordinal);
        if (uri.Length == 0 || uri.Any(char.IsControl))
        {
            return false;
        }

        if (colon < 0 || uri.AsSpan(0, colon).IndexOfAny("/?#") >= 0)
        {
            return true;
        }

        return uri.AsSpan(0, colon).ToString().Trim().ToUpperInvariant() is "HTTP" or "HTTPS" or "MAILTO";
    }

    private static bool IsId(string id)
    {
        if (id.Length == 0 || !(char.IsLetter(id[0]) || id[0] == '_'))
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':'))
            {
                return false;
            }
        }

        return true;
    }

    private void Shape(TextWriter output, ShapeItem shape, Affine view)
    {
        _written += shape.Path.Segments.Count / 1000;
        var d = PathOf(shape.Path, view);
        if (d.Length == 0)
        {
            return;
        }

        var opacity = Opacity(shape.Opacity);
        var stroke = shape.Stroke;
        var strokeAttributes = stroke is null ? "" : Stroke(stroke, view);
        switch (shape.Fill)
        {
            case null when stroke is null:
                return;
            case null or SolidPaint:
                Gaps();
                output.Write($"<path d=\"{d}\" {(shape.Fill is SolidPaint solid ? Fill(solid.Colour) : "fill=\"none\"")}{strokeAttributes}{opacity}/>\n");
                return;
            case HatchPaint hatch:
                if (hatch.Background is { } background)
                {
                    output.Write($"<path d=\"{d}\" {Fill(background)}{opacity}/>\n");
                }

                foreach (var lines in hatch.Lines)
                {
                    output.Write($"<path d=\"{d}\" fill=\"url(#{Hatch(output, hatch, lines, view)})\" fill-rule=\"evenodd\"{opacity}/>\n");
                }

                break;
            case GradientPaint { Style: 3 } triangle:
                Triangle(output, triangle, d, view, opacity);
                break;
            default:
                var id = shape.Fill switch
                {
                    PatternPaint pattern => Pattern(output, pattern, view),
                    PicturePatternPaint pattern => Pattern(output, pattern, view),
                    _ => Gradient(output, (GradientPaint)shape.Fill, view),
                };
                output.Write($"<path d=\"{d}\" fill=\"url(#{id})\" fill-rule=\"evenodd\"{opacity}/>\n");
                break;
        }

        if (stroke is not null)
        {
            Gaps();
            output.Write($"<path d=\"{d}\" fill=\"none\"{strokeAttributes}{opacity}/>\n");
        }

        void Gaps()
        {
            if (stroke is { Dashes.Length: > 0, Gaps: { } gaps })
            {
                output.Write($"<path d=\"{d}\" fill=\"none\"{Stroke(stroke with { Dashes = [], Colour = gaps }, view)}{opacity}/>\n");
            }
        }
    }

    private static string Fill(Rgba colour) => colour.A == 255
        ? $"fill=\"{Colour(colour)}\" fill-rule=\"evenodd\""
        : $"fill=\"{Colour(colour)}\" fill-opacity=\"{(colour.A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)}\" fill-rule=\"evenodd\"";

    private static string Opacity(double opacity) => opacity >= 1 ? "" : $" opacity=\"{opacity.ToString("0.###", CultureInfo.InvariantCulture)}\"";

    private string Stroke(StrokeStyle stroke, Affine view)
    {
        var scale = view.Scale;
        var width = Math.Max(stroke.Width * scale, _options.MinimumStrokeWidth);
        var text = new StringBuilder($" stroke=\"{Colour(stroke.Colour)}\" stroke-width=\"{N(width)}\"");
        if (stroke.Cap != LineCapStyle.Butt)
        {
            text.Append(stroke.Cap == LineCapStyle.Round ? " stroke-linecap=\"round\"" : " stroke-linecap=\"square\"");
        }

        if (stroke.Join != LineJoinStyle.Mitre)
        {
            text.Append(stroke.Join == LineJoinStyle.Round ? " stroke-linejoin=\"round\"" : " stroke-linejoin=\"bevel\"");
        }
        else if (stroke.MitreLimit is { } limit && limit >= 1)
        {
            text.Append(CultureInfo.InvariantCulture, $" stroke-miterlimit=\"{limit:0.##}\"");
        }

        if (stroke.Dashes.Length > 0)
        {
            var dashes = stroke.Dashes.Select(d => N(d * scale)).ToList();
            if (dashes.Any(d => d != "0"))
            {
                text.Append($" stroke-dasharray=\"{string.Join(' ', dashes)}\"");
                if (stroke.DashOffset != 0)
                {
                    text.Append($" stroke-dashoffset=\"{N(stroke.DashOffset * scale)}\"");
                }
            }
        }

        return text.ToString();
    }

    private string PathOf(PathData path, Affine view)
    {
        var d = new StringBuilder();
        Pt current = default;
        var last = ' ';
        foreach (var s in path.Segments)
        {
            switch (s.Kind)
            {
                case SegmentKind.Move:
                    Command('M');
                    Point(s.P1);
                    break;
                case SegmentKind.Line:
                    // The points of a dense polyline that fall on one another add nothing, but a line of no length is a dot.
                    if (last == 'L' && s.P1 == current)
                    {
                        break;
                    }

                    Command('L');
                    Point(s.P1);
                    break;
                case SegmentKind.Cubic:
                    Command('C');
                    Point(s.P1);
                    d.Append(' ');
                    Point(s.P2);
                    d.Append(' ');
                    Point(s.P3);
                    break;
                case SegmentKind.Arc:
                    Arc(s);
                    break;
                case SegmentKind.Close:
                    d.Append('Z');
                    last = 'Z';
                    break;
            }

            current = s.End;
        }

        return d.ToString();

        void Command(char c)
        {
            d.Append(c == last ? ' ' : c);
            last = c;
        }

        void Point(Pt p)
        {
            var q = view.Apply(p);
            d.Append(N(q.X)).Append(' ').Append(N(q.Y));
        }

        // The axes of the ellipse are the singular vectors of the matrix whose columns are the conjugate radii.
        void Arc(PathSegment s)
        {
            var (a, b) = (view.ApplyVector(s.P2), view.ApplyVector(s.P3));
            var (e, f, g, h) = ((a.X + b.Y) / 2, (a.X - b.Y) / 2, (a.Y + b.X) / 2, (a.Y - b.X) / 2);
            var (q, r) = (Math.Sqrt((e * e) + (h * h)), Math.Sqrt((f * f) + (g * g)));
            var (rx, ry) = (q + r, Math.Abs(q - r));
            var angle = (Math.Atan2(g, f) + Math.Atan2(h, e)) / 2 * 180 / Math.PI;
            var clockwise = Pt.Cross(a, b) > 0 == s.Sweep > 0 ? 1 : 0;
            var steps = Math.Abs(s.Sweep) > Math.PI * 0.99 ? 2 : 1;
            var circle = rx - ry < 1e-6 * rx;
            for (var i = 1; i <= steps; i++)
            {
                var end = s.ArcPoint(s.T0 + (s.Sweep * i / steps));
                if (N(ry) == "0")
                {
                    Command('L');
                    Point(end);
                    continue;
                }

                Command('A');
                d.Append(N(rx)).Append(' ').Append(N(ry)).Append(' ').Append(circle ? "0" : N(angle)).Append(" 0 ").Append(clockwise).Append(' ');
                Point(end);
            }
        }
    }

    /// <summary>Writes a definition the first time it is needed and returns its id. The body is what tells one from another.</summary>
    private string Define(TextWriter output, string element, string body)
    {
        var key = element + body;
        if (!_definitions.TryGetValue(key, out var id))
        {
            id = $"{IdPrefix}{_definitions.Count + 1}";
            _definitions.Add(key, id);
            output.Write($"<defs><{element} id=\"{id}\"{body}</{element}></defs>\n");
        }

        return id;
    }

    private string ClipPath(TextWriter output, ClipState clip, Affine view)
    {
        string? id = null;
        if (clip.Rectangle is { } r)
        {
            var path = new PathData();
            path.Polyline([r.A, new Pt(r.B.X, r.A.Y), r.B, new Pt(r.A.X, r.B.Y)], close: true);
            id = Define(output, "clipPath", $"><path d=\"{PathOf(path, view)}\"/>");
        }

        foreach (var (region, shield) in clip.Regions)
        {
            var d = PathOf(region, view);
            if (shield)
            {
                d = "M-1e5 -1e5L1e5 -1e5 1e5 1e5 -1e5 1e5Z" + d;
            }

            id = Define(output, "clipPath", $"{(id is null ? "" : $" clip-path=\"url(#{id})\"")}><path d=\"{d}\" clip-rule=\"evenodd\"/>");
        }

        return id!;
    }

    private string Hatch(TextWriter output, HatchPaint hatch, HatchLines lines, Affine view)
    {
        var scale = view.Scale > 0 ? view.Scale : 1;
        var u = lines.Direction;
        var v = new Pt(-u.Y, u.X);
        var frame = view.After(new Affine(u.X / scale, u.Y / scale, v.X / scale, v.Y / scale, hatch.Reference.X, hatch.Reference.Y));

        // Below half a unit lines merge into a tint, and each would cost as much to draw as one that can be seen.
        var cycle = Math.Max(lines.Cycle * scale, 0.5);
        var width = Math.Max(lines.Width * scale, Math.Min(_options.MinimumStrokeWidth, cycle / 2));
        var length = Math.Max(cycle, lines.Dashes.Max(d => d.Sum()) * scale);
        var top = -(lines.Cycle - lines.Offsets[^1]) * scale / 2;
        var body = new StringBuilder(
            $" patternUnits=\"userSpaceOnUse\" x=\"0\" y=\"{N(top)}\" width=\"{N(length)}\" height=\"{N(cycle)}\" patternTransform=\"{Matrix(frame)}\"><g fill=\"none\" stroke=\"{Colour(hatch.Colour)}\" stroke-width=\"{N(width)}\">");
        for (var i = 0; i < lines.Offsets.Length; i++)
        {
            var y = N(lines.Offsets[i] * scale);
            var dashes = lines.Dashes[i].Length > 0 ? $" stroke-dasharray=\"{string.Join(' ', lines.Dashes[i].Select(d => N(d * scale)))}\"" : "";
            body.Append($"<path d=\"M0 {y}H{N(length)}\"{dashes}/>");
        }

        return Define(output, "pattern", body.Append("</g>").ToString());
    }

    // The first cell lies at the end of the height vector, and rows go down from there.
    private string Pattern(TextWriter output, PatternPaint pattern, Affine view)
    {
        var (frame, width, height) = Box(pattern.Reference + pattern.HeightVector, pattern.WidthVector, pattern.HeightVector * -1, view);
        var body = new StringBuilder(PatternStart(frame, width, height));
        if ((long)pattern.Cells.Width * pattern.Cells.Height <= 1024)
        {
            Cells(body, pattern.Cells, width, height);
        }
        else
        {
            body.Append($"<image width=\"{N(width)}\" height=\"{N(height)}\" preserveAspectRatio=\"none\" image-rendering=\"pixelated\" xlink:href=\"data:image/png;base64,{Convert.ToBase64String(Png.Rgba(pattern.Cells, _token))}\"/>");
        }

        return Define(output, "pattern", body.ToString());
    }

    private string Pattern(TextWriter output, PicturePatternPaint pattern, Affine view)
    {
        var (frame, width, height) = Box(pattern.Reference + pattern.HeightVector, pattern.WidthVector, pattern.HeightVector * -1, view);
        var (a, b) = (pattern.Corner1, pattern.Corner2);
        var (sx, sy) = (width / (b.X - a.X), height / (a.Y - b.Y));
        using var content = new StringWriter(CultureInfo.InvariantCulture);
        Items(content, pattern.Segment.Items, new Affine(sx, 0, 0, sy, -a.X * sx, -b.Y * sy));
        return Define(output, "pattern", PatternStart(frame, width, height) + content);
    }

    private static (Affine Frame, double Width, double Height) Box(Pt origin, Pt u, Pt v, Affine view)
    {
        var (width, height) = (Math.Max(view.ApplyVector(u).Length, 1e-3), Math.Max(view.ApplyVector(v).Length, 1e-3));
        return (view.After(new Affine(u.X / width, u.Y / width, v.X / height, v.Y / height, origin.X, origin.Y)), width, height);
    }

    private string PatternStart(Affine frame, double width, double height) =>
        $" patternUnits=\"userSpaceOnUse\" width=\"{Fine(width)}\" height=\"{Fine(height)}\" patternTransform=\"{Matrix(frame)}\">";

    private void Cells(StringBuilder output, CellImage image, double width, double height)
    {
        var (w, h) = (width / image.Width, height / image.Height);
        var paths = new Dictionary<Rgba, StringBuilder>();
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width;)
            {
                var colour = image.Get((y * image.Width) + x);
                var from = x++;
                while (x < image.Width && image.Get((y * image.Width) + x) == colour)
                {
                    x++;
                }

                if (colour.A == 0)
                {
                    continue;
                }

                if (!paths.TryGetValue(colour, out var path))
                {
                    paths.Add(colour, path = new StringBuilder());
                }

                path.Append($"M{N(from * w)} {N(y * h)}H{N(x * w)}V{N((y + 1) * h)}H{N(from * w)}Z");
            }
        }

        output.Append("<g shape-rendering=\"crispEdges\">");
        foreach (var (colour, path) in paths)
        {
            output.Append($"<path d=\"{path}\" fill=\"{Colour(colour)}\"/>");
        }

        output.Append("</g>");
    }

    private string Gradient(TextWriter output, GradientPaint gradient, Affine view)
    {
        var last = gradient.Stages[^1] > 0 ? gradient.Stages[^1] : 1;
        var stops = new StringBuilder();
        for (var i = 0; i < gradient.Colours.Length && i <= gradient.Stages.Length; i++)
        {
            var offset = i == 0 ? 0 : Math.Clamp(gradient.Stages[i - 1] / last, 0, 1);
            stops.Append(CultureInfo.InvariantCulture, $"<stop offset=\"{offset:0.####}\" stop-color=\"{Colour(gradient.Colours[i])}\"/>");
        }

        if (gradient.Style == 1)
        {
            var from = view.Apply(gradient.Reference);
            var to = view.Apply(gradient.Reference + (gradient.First * last));
            return Define(output, "linearGradient", $" gradientUnits=\"userSpaceOnUse\" x1=\"{N(from.X)}\" y1=\"{N(from.Y)}\" x2=\"{N(to.X)}\" y2=\"{N(to.Y)}\">{stops}");
        }

        var (u, v) = (gradient.First * (last / 100), gradient.Second * (last / 100));
        var frame = view.After(new Affine(u.X, u.Y, v.X, v.Y, gradient.Reference.X, gradient.Reference.Y));
        return Define(output, "radialGradient", $" gradientUnits=\"userSpaceOnUse\" cx=\"0\" cy=\"0\" r=\"100\" gradientTransform=\"{Matrix(frame)}\">{stops}");
    }

    // SVG has no gradient between three points, so the triangle is an image of it, clipped to the area.
    private void Triangle(TextWriter output, GradientPaint gradient, string d, Affine view, string opacity)
    {
        const int Size = 64;
        var image = new CellImage(Size, Size);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var (s, t) = ((x + 0.5) / Size, (y + 0.5) / Size);
                var r = Math.Max(0, 1 - s - t);
                var total = r + s + t;
                image.Set((y * Size) + x, new Rgba(Mix(c => c.R), Mix(c => c.G), Mix(c => c.B), s + t > 1 + (1.5 / Size) ? (byte)0 : (byte)255));

                byte Mix(Func<Rgba, byte> channel) =>
                    (byte)Math.Round(((channel(gradient.Colours[0]) * r) + (channel(gradient.Colours[1]) * s) + (channel(gradient.Colours[2]) * t)) / total);
            }
        }

        var clip = Define(output, "clipPath", $"><path d=\"{d}\" clip-rule=\"evenodd\"/>");
        output.Write($"<g clip-path=\"url(#{clip})\"{opacity}>");
        Picture(output, gradient.Reference, gradient.First, gradient.Second, Png.Rgba(image, _token), Png.MediaType, "", view);
        output.Write("</g>\n");
    }

    private void Image(TextWriter output, ImageItem image, Affine view)
    {
        _written += image.Data.Length / 1000;
        var opacity = Opacity(image.Opacity);
        if (image.Cells is { } cells)
        {
            var (frame, width, height) = Box(image.Origin, image.U, image.V, view);
            var body = new StringBuilder($"<g transform=\"{Matrix(frame)}\"{opacity}>");
            Cells(body, cells, width, height);
            output.Write(body.Append("</g>\n"));
            return;
        }

        Picture(output, image.Origin, image.U, image.V, image.Data, image.MediaType, (image.IsCells ? " image-rendering=\"pixelated\"" : "") + opacity, view);
    }

    private void Picture(TextWriter output, Pt origin, Pt u, Pt v, byte[] data, string mediaType, string attributes, Affine view)
    {
        var (frame, width, height) = Box(origin, u, v, view);
        var place = frame.B == 0 && frame.C == 0 && frame.A > 0 && frame.D > 0
            ? $" x=\"{N(frame.E)}\" y=\"{N(frame.F)}\""
            : $" transform=\"{Matrix(frame)}\"";
        output.Write($"<image{place} width=\"{Fine(width)}\" height=\"{Fine(height)}\" preserveAspectRatio=\"none\"{attributes} xlink:href=\"data:{mediaType};base64,");
        const int Block = 3 * 16 * 1024;
        for (var i = 0; i < data.Length; i += Block)
        {
            _token.ThrowIfCancellationRequested();
            output.Write(Convert.ToBase64String(data, i, Math.Min(Block, data.Length - i)));
        }

        output.Write("\"/>\n");
    }

    private void Text(TextWriter output, TextItem text, Affine view)
    {
        var layout = TextLayout.Measure(text);
        var scale = view.Scale;
        if (!(scale > 0))
        {
            return;
        }

        if (text.Along is not null || text.Direction != 0)
        {
            Glyphs(output, text, layout, view);
            return;
        }

        // One element when all runs share their expansion, which is a scale of the whole element; otherwise one for each run.
        var position = text.Position + (text.Up * layout.Baseline);
        if (text.Runs.TrueForAll(r => r.Expansion == text.Runs[0].Expansion))
        {
            var anchor = text.Horizontal switch { 2 => " text-anchor=\"middle\"", 3 => " text-anchor=\"end\"", 4 => null, _ => "" };
            if (anchor is null || layout.FitWidth is not null)
            {
                (position, anchor) = (position + (text.Base * layout.Left), "");
            }

            Line(output, text, text.Runs, position, anchor, layout, view, layout.FitWidth);
            return;
        }

        position += text.Base * layout.Left;
        var natural = text.Runs.Sum(TextLayout.NaturalWidth);
        foreach (var run in text.Runs)
        {
            var width = TextLayout.NaturalWidth(run) * (natural > 0 ? layout.Width / natural : 1);
            Line(output, text, [run], position, "", layout, view, width);
            position += text.Base * width;
        }
    }

    private void Line(TextWriter output, TextItem text, List<TextRun> runs, Pt position, string anchor, TextLayout.Layout layout, Affine view, double? fit)
    {
        var expansion = runs[0].Expansion > 0 ? runs[0].Expansion : 1;
        var scale = view.Scale;
        var (place, _) = Place(position, text.Base * expansion, text.Up, view);
        output.Write($"<text{place}{anchor}{Font(runs[0], layout.HeightScale, scale, null)}{Opacity(text.Opacity)}");
        if (fit is { } width)
        {
            output.Write($" textLength=\"{N(width * scale / expansion)}\"{(layout.FitSpacing ? "" : " lengthAdjust=\"spacingAndGlyphs\"")}");
        }

        output.Write(Space(runs) + ">");
        output.Write(Escape(runs[0].Text));
        for (var i = 1; i < runs.Count; i++)
        {
            output.Write($"<tspan{Font(runs[i], layout.HeightScale, scale, runs[i - 1])}>{Escape(runs[i].Text)}</tspan>");
        }

        output.Write("</text>\n");
    }

    /// <summary>x and y for upright text, a matrix for text that is turned, slanted or stretched.</summary>
    private (string Attributes, Affine Frame) Place(Pt position, Pt right, Pt up, Affine view)
    {
        var scale = view.Scale;
        var origin = view.Apply(position);
        var (x, y) = (view.ApplyVector(right) * (1 / scale), view.ApplyVector(up) * (-1 / scale));
        var frame = new Affine(x.X, x.Y, y.X, y.Y, origin.X, origin.Y);
        return Math.Abs(x.X - 1) < 1e-4 && Math.Abs(x.Y) < 1e-4 && Math.Abs(y.X) < 1e-4 && Math.Abs(y.Y - 1) < 1e-4
            ? ($" x=\"{N(origin.X)}\" y=\"{N(origin.Y)}\"", frame)
            : ($" transform=\"{Matrix(frame)}\"", frame);
    }

    /// <summary>The font attributes of a run; those a run shares with the one its element is written for are left out.</summary>
    private string Font(TextRun run, double heightScale, double scale, TextRun? outer)
    {
        var text = new StringBuilder();
        if (outer?.Font.Families != run.Font.Families)
        {
            text.Append($" font-family=\"{Escape(run.Font.Families)}\"");
        }

        if (outer?.Height != run.Height || outer.Font.Metrics != run.Font.Metrics)
        {
            text.Append($" font-size=\"{N(TextLayout.EmSize(run) * heightScale * scale)}\"");
        }

        if (run.Font.Bold != (outer?.Font.Bold ?? false))
        {
            text.Append(run.Font.Bold ? " font-weight=\"bold\"" : " font-weight=\"normal\"");
        }

        if (run.Font.Italic != (outer?.Font.Italic ?? false))
        {
            text.Append(run.Font.Italic ? " font-style=\"italic\"" : " font-style=\"normal\"");
        }

        var spacing = N(run.Spacing * run.Height * heightScale * scale / (run.Expansion > 0 ? run.Expansion : 1));
        if (spacing != "0" || (outer is not null && outer.Spacing != run.Spacing))
        {
            text.Append($" letter-spacing=\"{spacing}\"");
        }

        if (outer?.Colour != run.Colour)
        {
            text.Append($" fill=\"{Colour(run.Colour)}\"");
        }

        if (run.Score != TextScore.None)
        {
            text.Append($" text-decoration=\"{string.Join(' ', Scores(run.Score))}\"");
        }

        return text.ToString();
    }

    private static IEnumerable<string> Scores(TextScore score)
    {
        if (score.HasFlag(TextScore.Under))
        {
            yield return "underline";
        }

        if (score.HasFlag(TextScore.Over))
        {
            yield return "overline";
        }

        if (score.HasFlag(TextScore.Through))
        {
            yield return "line-through";
        }
    }

    private static string Space(List<TextRun> runs) =>
        runs.Exists(r => r.Text.StartsWith(' ') || r.Text.EndsWith(' ') || r.Text.Contains("  ", StringComparison.Ordinal)) ? " xml:space=\"preserve\"" : "";

    // Text that runs left, up or down, or along a path: each character has a position of its own.
    private void Glyphs(TextWriter output, TextItem text, TextLayout.Layout layout, Affine view)
    {
        var glyphs = new List<(string Text, TextRun Run, double Width, double Body)>();
        foreach (var run in text.Runs)
        {
            var em = TextLayout.EmSize(run) * layout.HeightScale;
            foreach (var rune in run.Text.EnumerateRunes())
            {
                glyphs.Add((rune.ToString(), run, run.Font.Metrics.Width(rune) * em * run.Expansion, run.Font.Metrics.CapHeight * 1.1 * em));
            }
        }

        var up = text.Direction >= 2;
        var spacing = text.Runs[0].Spacing * text.Runs[0].Height;
        var total = glyphs.Sum(g => (up && text.Along is null ? g.Body : g.Width) + spacing) - spacing;
        var squeeze = layout.FitWidth is { } fit && total > 0 ? fit / total : 1;
        var places = new List<(Pt Position, double Turn)>();
        if (text.Along is { } path)
        {
            Follow(path.Flatten(), glyphs.ConvertAll(g => g.Width), spacing, text, layout, places);
        }
        else if (up)
        {
            var body = glyphs.Max(g => g.Body);
            var alignment = text.Vertical == 0 ? text.Direction == 3 ? 1 : 4 : text.Vertical;

            // From the text position to the baseline of the lowest character. Rows are a little higher than a capital letter.
            var bottom = alignment switch
            {
                1 or 2 => -total,
                3 => -total / 2,
                4 => 0,
                6 => -text.ContinuousVertical * total,
                _ => 0,
            };
            var left = text.Horizontal switch { 1 => 0, 3 => -1, 4 => -text.ContinuousHorizontal, _ => -0.5 };
            var widest = glyphs.Max(g => g.Width);
            for (var i = 0; i < glyphs.Count; i++)
            {
                var row = text.Direction == 2 ? i : glyphs.Count - 1 - i;
                var x = (left * widest) + ((widest - glyphs[i].Width) / 2);
                places.Add((text.Position + (text.Base * x) + (text.Up * (bottom + (row * (body + spacing)))), 0));
            }
        }
        else
        {
            var x = layout.Left + (total * squeeze);
            foreach (var glyph in glyphs)
            {
                x -= glyph.Width * squeeze;
                places.Add((text.Position + (text.Base * x) + (text.Up * layout.Baseline), 0));
                x -= spacing * squeeze;
            }
        }

        for (var i = 0; i < places.Count; i++)
        {
            var run = glyphs[i].Run;
            var (sin, cos) = Math.SinCos(places[i].Turn);
            var turn = new Affine(cos, sin, -sin, cos, 0, 0);
            var expansion = (run.Expansion > 0 ? run.Expansion : 1) * squeeze;
            var (place, _) = Place(places[i].Position, turn.Apply(text.Base) * expansion, turn.Apply(text.Up), view);
            if (glyphs[i].Text != " ")
            {
                output.Write($"<text{place}{Font(run with { Spacing = 0 }, layout.HeightScale, view.Scale, null)}{Opacity(text.Opacity)}>{Escape(glyphs[i].Text)}</text>\n");
            }
        }
    }

    private static void Follow(List<Pt> points, List<double> widths, double spacing, TextItem text, TextLayout.Layout layout, List<(Pt Position, double Turn)> places)
    {
        double length = 0;
        for (var i = 1; i < points.Count; i++)
        {
            length += (points[i] - points[i - 1]).Length;
        }

        var total = widths.Sum() + (spacing * (widths.Count - 1));
        var at = text.Horizontal switch { 2 => (length - total) / 2, 3 => length - total, 4 => text.ContinuousHorizontal * (length - total), _ => 0 };
        var segment = 1;
        double passed = 0;
        foreach (var width in widths)
        {
            // The middle of the character stands on the path.
            var middle = Math.Max(0, at + (width / 2));
            while (segment < points.Count && passed + (points[segment] - points[segment - 1]).Length < middle)
            {
                passed += (points[segment] - points[segment - 1]).Length;
                segment++;
            }

            if (segment >= points.Count)
            {
                break; // what does not fit on the path is not drawn
            }

            var direction = (points[segment] - points[segment - 1]).Unit();
            var angle = text.TurnWithPath ? Math.Atan2(direction.Y, direction.X) : 0;
            var (sin, cos) = Math.SinCos(angle);
            var turn = new Affine(cos, sin, -sin, cos, 0, 0);
            var on = points[segment - 1] + (direction * (middle - passed));
            places.Add((on - (turn.Apply(text.Base) * (width / 2)) + (turn.Apply(text.Up) * layout.Baseline), angle));
            at += width + spacing;
        }
    }

    private string N(double value)
    {
        var text = value.ToString(_format, CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    /// <summary>Sizes and matrices multiply what they apply to, and so do their rounding errors.</summary>
    private static string Fine(double value)
    {
        var text = value.ToString("0.######", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    private string Matrix(Affine m) => $"matrix({Fine(m.A)} {Fine(m.B)} {Fine(m.C)} {Fine(m.D)} {N(m.E)} {N(m.F)})";

    private static string Colour(Rgba c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    private static string Escape(string text)
    {
        if (text.AsSpan().IndexOfAny("&<>\"") < 0)
        {
            return text;
        }

        return text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
