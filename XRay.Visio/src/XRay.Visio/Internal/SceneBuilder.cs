using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>Turns the shapes of a page into the drawing that both writers draw.</summary>
internal sealed class SceneBuilder(DrawingData data, FontSet fonts, ReadContext context)
{
    private readonly Dictionary<string, int> _pagesByName = data.Pages.Where(p => p.Name is not null || p.NameU is not null)
        .GroupBy(p => (p.Name ?? p.NameU)!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

    private int _count;

    /// <summary>The size of a page in points, and the points that an inch of the drawing takes on it.</summary>
    public static (double Width, double Height, double Scale) Measure(DrawingData data, PageSheet page)
    {
        double Cell(string name, double fallback)
        {
            var value = page.Number(name, double.NaN);
            if (double.IsNaN(value) && page.LineStyle is { } style && data.Styles.TryGetValue(style, out var sheet))
            {
                value = sheet.Number(name, double.NaN);
            }

            return double.IsNaN(value) ? fallback : value;
        }

        double pageScale = Cell("PageScale", 1), drawingScale = Cell("DrawingScale", 1);
        var scale = pageScale > 0 && drawingScale > 0 ? Math.Clamp(pageScale / drawingScale, 1e-7, 1e7) : 1;
        double width = Cell("PageWidth", 8.5) * scale * 72, height = Cell("PageHeight", 11) * scale * 72;
        return (width is > 0.01 and < 1e7 ? width : 612, height is > 0.01 and < 1e7 ? height : 792, scale * 72);
    }

    /// <summary>Draws a page over its background pages.</summary>
    /// <param name="page">The page.</param>
    /// <param name="shapes">The shapes of a page.</param>
    /// <param name="withBackgrounds">Whether to draw the background pages.</param>
    public Drawing Build(PageSheet page, Func<PageSheet, List<ShapeNode>> shapes, bool withBackgrounds)
    {
        var (width, height, _) = Measure(data, page);
        var drawing = new Drawing(width, height);
        var pages = new List<PageSheet> { page };
        var next = page.BackPage;
        while (withBackgrounds && next is { } id && pages.Count < 100 && data.Pages.Find(p => p.Id == id) is { } background)
        {
            if (pages.Contains(background))
            {
                context.Warn($"The background pages of \"{page.Name}\" refer to each other.");
                break;
            }

            pages.Add(background);
            next = background.BackPage;
        }

        _count = 0;
        for (var i = pages.Count - 1; i >= 0; i--)
        {
            var (_, _, scale) = Measure(data, pages[i]);

            // Pages of different sizes share their lower left corner.
            var toPage = new Matrix(scale, 0, 0, -scale, 0, height);
            var layers = new Layers(pages[i]);
            foreach (var shape in shapes(pages[i]))
            {
                Add(shape, toPage, layers, null, drawing.Items, 1);
            }
        }

        return drawing;
    }

    /// <summary>Draws the shapes of a master, in a drawing that fits them.</summary>
    public Drawing BuildMaster(PageSheet master, List<ShapeNode> shapes)
    {
        var (_, _, scale) = Measure(data, master);
        var items = new List<DrawItem>();
        _count = 0;
        foreach (var shape in shapes)
        {
            Add(shape, new Matrix(scale, 0, 0, -scale, 0, 0), new Layers(master), null, items, 1);
        }

        var box = Bounds(items) ?? new Box(0, 0, 72, 72);
        const double Margin = 4;
        double width = Math.Clamp(box.Width, 1, 1e6) + (2 * Margin), height = Math.Clamp(box.Height, 1, 1e6) + (2 * Margin);
        var drawing = new Drawing(width, height);

        // Built again where it belongs: the paints of the items hold page coordinates.
        _count = 0;
        foreach (var shape in shapes)
        {
            Add(shape, new Matrix(scale, 0, 0, -scale, Margin - box.Left, Margin - box.Top), new Layers(master), null, drawing.Items, 1);
        }

        return drawing;
    }

    /// <summary>The coordinates of a shape in those of its group or page ([MS-VSDX] 2.2.3.3).</summary>
    public static Matrix ToParent(ShapeNode shape)
    {
        double w = shape.Width, h = shape.Height;
        double pinX, pinY, angle;
        if (shape.Get("PinX") is null && shape.Is1D)
        {
            double bx = shape.Number("BeginX", 0), by = shape.Number("BeginY", 0), ex = shape.Number("EndX", 0), ey = shape.Number("EndY", 0);
            (pinX, pinY, angle) = ((bx + ex) / 2, (by + ey) / 2, Math.Atan2(ey - by, ex - bx));
        }
        else
        {
            (pinX, pinY, angle) = (shape.Number("PinX", 0), shape.Number("PinY", 0), shape.Number("Angle", 0));
        }

        var matrix = Matrix.CreateTranslation(-ShapeNode.Limit(shape.Number("LocPinX", w / 2)), -ShapeNode.Limit(shape.Number("LocPinY", h / 2)));
        matrix *= Matrix.CreateScale(shape.Flag("FlipX") ? -1 : 1, shape.Flag("FlipY") ? -1 : 1);
        return matrix * Rotation(angle) * Matrix.CreateTranslation(ShapeNode.Limit(pinX), ShapeNode.Limit(pinY));
    }

    private static Matrix Rotation(double angle)
    {
        angle = ShapeNode.Limit(angle);
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        return new Matrix(cos, sin, -sin, cos, 0, 0);
    }

    private static Box? Bounds(List<DrawItem> items)
    {
        Box? box = null;
        var stack = new Stack<DrawItem>(items);
        while (stack.TryPop(out var item))
        {
            Box? own = item switch
            {
                PathItem path => path.Path.Bounds() is { } b && path.Stroke is { } stroke ? new Box(b.Left - (stroke.Width / 2), b.Top - (stroke.Width / 2), b.Right + (stroke.Width / 2), b.Bottom + (stroke.Width / 2)) : path.Path.Bounds(),
                ImageItem image => Box.Of(image.Matrix, 1, 1),
                TextItem text => Box.Of(new Matrix(1, 0, 0, 1, 0, -text.Size) * text.Matrix, text.Width * text.Stretch, text.Size * 1.25),
                GroupItem { Clip: { } clip } => clip.Bounds(),
                _ => null,
            };
            if (own is { } found && double.IsFinite(found.Width + found.Height))
            {
                box = box?.Union(found) ?? found;
            }

            if (item is GroupItem { Clip: null } group)
            {
                foreach (var child in group.Items)
                {
                    stack.Push(child);
                }
            }
        }

        return box;
    }

    private bool Count()
    {
        if (++_count > context.Options.MaxDrawItems)
        {
            context.Warn("A page draws more than VisioLoadOptions.MaxDrawItems items; the rest were left out.");
            return false;
        }

        return true;
    }

    private void Add(ShapeNode shape, Matrix parentToPage, Layers layers, Rgba? groupColour, List<DrawItem> output, int depth)
    {
        context.Token.ThrowIfCancellationRequested();
        if (shape.Type == "Guide" || !Count())
        {
            return;
        }

        var (visible, colour) = layers.Of(shape);
        if (!visible)
        {
            return;
        }

        colour ??= groupColour;
        var toPage = ToParent(shape) * parentToPage;
        var target = output;
        GroupItem? link = Link(shape, toPage);
        if (link is not null)
        {
            output.Add(link);
            target = link.Items;
        }

        var mode = shape.IsGroup ? shape.Integer("DisplayMode", 2) : 1;
        if (mode == 1)
        {
            AddOwn(shape, toPage, parentToPage, colour, target);
        }

        foreach (var child in shape.Children)
        {
            Add(child, toPage, layers, colour, target, depth + 1);
        }

        if (mode == 2)
        {
            AddOwn(shape, toPage, parentToPage, colour, target);
        }
    }

    private GroupItem? Link(ShapeNode shape, Matrix toPage)
    {
        foreach (var row in shape.Rows("Hyperlink"))
        {
            string address = row.Text("Address").Trim(), anchor = row.Text("SubAddress").Trim();
            var title = row.Text("Description");
            var area = Box.Of(toPage, shape.Width, shape.Height);
            if (address.Length == 0 && anchor.Length > 0)
            {
                var slash = anchor.IndexOf('/', StringComparison.Ordinal);
                if (_pagesByName.TryGetValue(slash > 0 ? anchor[..slash] : anchor, out var id))
                {
                    return new GroupItem { LinkPage = id, LinkTitle = title, Area = area };
                }
            }
            else if (Links.Safe(address, anchor) is { } uri)
            {
                return new GroupItem { Link = uri, LinkTitle = title, Area = area };
            }
        }

        return null;
    }

    private void AddOwn(ShapeNode shape, Matrix toPage, Matrix parentToPage, Rgba? colour, List<DrawItem> output)
    {
        var before = output.Count;
        AddPicture(shape, toPage, output);
        AddGeometry(shape, toPage, parentToPage, colour, output);
        if (output.Count == before && IsUnexpectedlyEmpty(shape))
        {
            context.Warn("Some shapes draw nothing: they have no text, and no outline or neither a line nor a fill for it.");
        }

        if (!shape.Flag("HideText"))
        {
            AddText(shape, toPage, colour, output);
        }
    }

    /// <summary>A shape without text or a picture that no Geometry section hides. A group shows its members instead.</summary>
    private static bool IsUnexpectedlyEmpty(ShapeNode shape)
    {
        if (shape.IsGroup || shape.First(l => l.Foreign) is not null || shape.First(l => l.Text) is { } text && text.Exists(p => !string.IsNullOrWhiteSpace(p.Text)))
        {
            return false;
        }

        var sections = shape.GeometrySections();
        return sections.Count == 0 || sections.Exists(i => !IsSet(shape, i, "NoShow"));
    }

    private static bool IsSet(ShapeNode shape, int section, string name) => shape.SectionCell("Geometry", section, name) is { Number: not (0 or double.NaN) };

    /// <summary>The straight line between the ends of a 1-D shape that states no geometry, not even a deleted one. In the units of its parent.</summary>
    private static PathData? LineBetweenEnds(ShapeNode shape)
    {
        if (shape.IsGroup || shape.First(l => l.Foreign) is not null || shape.Levels.Any(l => l.Sections.Exists(s => s.Name == "Geometry")))
        {
            return null;
        }

        double bx = shape.Number("BeginX", double.NaN), by = shape.Number("BeginY", double.NaN), ex = shape.Number("EndX", double.NaN), ey = shape.Number("EndY", double.NaN);
        if (!double.IsFinite(bx + by + ex + ey) || (bx == ex && by == ey))
        {
            return null;
        }

        var line = new PathData();
        line.MoveTo(ShapeNode.Limit(bx), ShapeNode.Limit(by));
        line.LineTo(ShapeNode.Limit(ex), ShapeNode.Limit(ey));
        return line;
    }

    private void AddText(ShapeNode shape, Matrix toPage, Rgba? colour, List<DrawItem> output)
    {
        if (shape.First(l => l.Text) is not { Count: > 0 } text)
        {
            return;
        }

        var pieces = TextLayout.Clean(text);
        if (pieces.Count == 0 || pieces.TrueForAll(p => string.IsNullOrWhiteSpace(p.Text)))
        {
            return;
        }

        double w = Math.Abs(ShapeNode.Limit(shape.Number("TxtWidth", shape.Width))), h = Math.Abs(ShapeNode.Limit(shape.Number("TxtHeight", shape.Height)));
        var block = Matrix.CreateTranslation(-ShapeNode.Limit(shape.Number("TxtLocPinX", w / 2)), -ShapeNode.Limit(shape.Number("TxtLocPinY", h / 2)))
            * Rotation(shape.Number("TxtAngle", 0))
            * Matrix.CreateTranslation(ShapeNode.Limit(shape.Number("TxtPinX", shape.Width / 2)), ShapeNode.Limit(shape.Number("TxtPinY", shape.Height / 2)))
            * toPage;

        // The matrix takes inches; text is measured in points, which the scale of the page does not change.
        var scale = Math.Sqrt(Math.Abs(block.Determinant));
        if (scale is not (> 1e-9 and < 1e9))
        {
            return;
        }

        var corner = new Matrix(1 / scale, 0, 0, -1 / scale, 0, h) * block;
        if (corner.Determinant < 0)
        {
            // Text in a shape that is turned over is not mirrored.
            corner = new Matrix(-1, 0, 0, 1, w * scale, 0) * corner;
        }

        new TextLayout(shape, fonts, 1, context.Token) { ColourOverride = colour }.Layout(pieces, w * scale, h * scale, corner, output);
        _count += pieces.Count;
    }

    private void AddPicture(ShapeNode shape, Matrix toPage, List<DrawItem> output)
    {
        if (shape.First(l => l.Foreign) is not { Data: { } bytes })
        {
            return;
        }

        double x = ShapeNode.Limit(shape.Number("ImgOffsetX", 0)), y = ShapeNode.Limit(shape.Number("ImgOffsetY", 0));
        double w = ShapeNode.Limit(shape.Number("ImgWidth", shape.Width)), h = ShapeNode.Limit(shape.Number("ImgHeight", shape.Height));
        if (w == 0 || h == 0)
        {
            (x, y, w, h) = (0, 0, shape.Width, shape.Height);
        }

        if (w == 0 || h == 0)
        {
            return;
        }

        var place = new Matrix(w, 0, 0, -h, x, y + h) * toPage;
        var kind = ImageData.Sniff(bytes);
        DrawItem? item = null;
        if (kind is ImageKind.Emf or ImageKind.Wmf)
        {
            var items = new List<DrawItem>();
            if (Metafile.Play(bytes, kind, place, fonts, context, items))
            {
                item = new GroupItem { Items = items };
                _count += items.Count;
            }
        }
        else if (kind != ImageKind.Unknown)
        {
            item = new ImageItem(new ImageData(bytes, kind), place, 1 - Math.Clamp(shape.Number("Transparency", 0), 0, 1));
        }
        else
        {
            context.Warn("A picture is in a format this library does not read.");
        }

        if (item is null)
        {
            return;
        }

        const double Slack = 1e-3;
        var cropped = x < -Slack || y < -Slack || x + w > shape.Width + Slack || y + h > shape.Height + Slack;
        output.Add(cropped ? new GroupItem { Items = [item], Clip = PathData.Rectangle(0, 0, shape.Width, shape.Height).Transform(toPage) } : item);
    }

    private void AddGeometry(ShapeNode shape, Matrix toPage, Matrix parentToPage, Rgba? colour, List<DrawItem> output)
    {
        var sections = shape.GeometrySections();
        var straight = sections.Count == 0 ? LineBetweenEnds(shape) : null;
        if (sections.Count == 0 && straight is null)
        {
            return;
        }

        var linePattern = shape.Integer("LinePattern", 1);
        var fillPattern = shape.Integer("FillPattern", 1);
        var rounding = Math.Clamp(shape.Number("Rounding", 0), 0, 1e6);
        var filled = new PathData();
        var lined = new List<Geometry.Subpath>();
        if (straight is not null)
        {
            lined.AddRange(Geometry.Subpaths(straight));
            toPage = parentToPage;
        }

        foreach (var index in sections)
        {
            if (Flag("NoShow"))
            {
                continue;
            }

            bool noFill = Flag("NoFill"), noLine = Flag("NoLine");
            if (noFill && noLine)
            {
                continue;
            }

            var path = Geometry.Round(Geometry.Build(shape, shape.Rows("Geometry", index), context.Token), rounding);
            foreach (var part in Geometry.Subpaths(path))
            {
                if (!noFill && part.IsClosed)
                {
                    Geometry.Append(filled, part, true);
                }

                if (!noLine)
                {
                    lined.Add(part);
                }
            }

            bool Flag(string name) => IsSet(shape, index, name);
        }

        var fill = fillPattern == 0 || filled.IsEmpty ? null : filled.Transform(toPage);
        var weight = Math.Clamp(shape.Number("LineWeight", 0.01) * 72, 0, 1000);
        var lineColour = (colour ?? shape.Colour("LineColor") ?? Rgba.Black).WithTransparency(shape.Number("LineColorTrans", 0));
        var hasLine = linePattern != 0 && lined.Count > 0 && lineColour.A > 0;
        AddShadow(shape, toPage, fill, hasLine && fill is null ? lined : null, weight, output);

        var line = new PathData();
        var heads = new List<DrawItem>();
        if (hasLine)
        {
            BuildLines(shape, lined, toPage, weight, lineColour, line, heads);
        }

        var cap = shape.Integer("LineCap", 0) switch { 0 => Cap.Round, 2 => Cap.Square, _ => Cap.Butt };
        var dashes = Patterns.Dashes(linePattern, weight);
        var stroke = hasLine ? new Stroke(lineColour, Math.Max(weight, 0.24), dashes is null ? cap : Cap.Butt, dashes) : null;
        if (linePattern > 23)
        {
            context.Warn("Custom line patterns are drawn as solid lines.");
        }

        if (fill is not null)
        {
            // One path for both keeps the output small, as long as neither needs the other apart.
            var paint = FillPaint(shape, fillPattern, filled, toPage, colour, out var steps);
            if (steps is not null)
            {
                output.Add(new GroupItem { Items = steps, Clip = fill });
                _count += steps.Count;
            }
            else if (paint is not null)
            {
                output.Add(new PathItem(fill, paint, null));
            }
        }

        if (stroke is not null && !line.IsEmpty)
        {
            output.Add(new PathItem(line, null, stroke));
        }

        output.AddRange(heads);
        _count += heads.Count + 2;
    }

    /// <summary>The lines on the page, cut back where an arrowhead covers their end, and the arrowheads.</summary>
    private void BuildLines(ShapeNode shape, List<Geometry.Subpath> parts, Matrix toPage, double weight, Rgba colour, PathData line, List<DrawItem> heads)
    {
        int begin = shape.Integer("BeginArrow", 0), end = shape.Integer("EndArrow", 0);
        int beginSize = shape.Integer("BeginArrowSize", 2), endSize = shape.Integer("EndArrowSize", 2);
        if (begin == 254 || end == 254)
        {
            context.Warn("Custom arrowheads are drawn as plain ones.");
        }

        foreach (var part in parts)
        {
            var path = new PathData();
            Geometry.Append(path, part, part.IsClosed);
            path = path.Transform(toPage);
            if (!part.IsClosed && (begin > 0 || end > 0) && path.Ops.Count > 1)
            {
                Head(path, true, begin, beginSize);
                Head(path, false, end, endSize);
            }

            line.Append(path, Matrix.Identity);
        }

        void Head(PathData path, bool atStart, int kind, int size)
        {
            if (kind <= 0)
            {
                return;
            }

            var points = path.Points;
            int tip = atStart ? 0 : points.Count - 1, step = atStart ? 1 : -1;
            var point = points[tip];

            // The direction is that of the line at the distance of the head, not of a tiny last piece.
            var reach = 0.6 * (4 + (3 * weight));
            var at = tip + step;
            while (at + step >= 0 && at + step < points.Count && Distance(points[at], point) < reach)
            {
                at += step;
            }

            double dx = point.X - points[at].X, dy = point.Y - points[at].Y, length = Math.Sqrt((dx * dx) + (dy * dy));
            if (length < 1e-9)
            {
                return;
            }

            (dx, dy) = (dx / length, dy / length);
            Arrows.Draw(kind, size, weight, colour, point, dx, dy, heads);
            var inset = Arrows.Inset(kind, size, weight);
            var op = atStart ? path.Ops[1] : path.Ops[^1];
            if (inset > 0 && op == PathOp.Line)
            {
                var next = points[tip + step];
                var room = Distance(next, point);
                if (room > inset)
                {
                    points[tip] = new PathPoint(point.X - (dx * inset), point.Y - (dy * inset));
                }
            }
        }

        static double Distance(PathPoint a, PathPoint b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
    }

    private void AddShadow(ShapeNode shape, Matrix toPage, PathData? fill, List<Geometry.Subpath>? lines, double weight, List<DrawItem> output)
    {
        if (shape.Integer("ShdwPattern", 0) == 0 || (fill is null && lines is null) || (shape.Parent is not null && shape.Integer("ShapeShdwShow", 0) == 1))
        {
            return;
        }

        var type = shape.Integer("ShapeShdwType", 0);
        double x, y, blur = 0;
        if (type == 0)
        {
            (x, y) = (shape.Page.Number("ShdwOffsetX", 0.125), shape.Page.Number("ShdwOffsetY", -0.125));
        }
        else
        {
            (x, y, blur) = (shape.Number("ShapeShdwOffsetX", 0), shape.Number("ShapeShdwOffsetY", 0), Math.Clamp(shape.Number("ShapeShdwBlur", 0) * 72, 0, 200));
        }

        if (type == 3)
        {
            context.Warn("Inner shadows are not drawn.");
            return;
        }

        var colour = (shape.Colour("ShdwForegnd") ?? new Rgba(128, 128, 128)).WithTransparency(shape.Number("ShdwForegndTrans", 0));
        if (colour.A <= 0 || (Math.Abs(x) < 1e-6 && Math.Abs(y) < 1e-6 && blur < 0.1))
        {
            return;
        }

        var path = fill;
        if (path is null)
        {
            var line = new PathData();
            foreach (var part in lines!)
            {
                Geometry.Append(line, part, part.IsClosed);
            }

            path = line.Transform(toPage);
        }

        (x, y) = (Math.Clamp(x * 72, -1e5, 1e5), Math.Clamp(-y * 72, -1e5, 1e5));

        // A blurred edge is made of copies around the place of the shadow.
        var copies = blur > 0.5 ? 9 : 1;
        var layer = colour.WithAlpha(copies == 1 ? colour.A : 1 - Math.Pow(1 - Math.Min(colour.A, 0.99), 1.0 / copies));
        for (var i = 0; i < copies; i++)
        {
            double dx = i == 0 ? 0 : Math.Cos(i * Math.PI / 4) * blur * 0.35, dy = i == 0 ? 0 : Math.Sin(i * Math.PI / 4) * blur * 0.35;
            var moved = path.Transform(Matrix.CreateTranslation(x + dx, y + dy));
            output.Add(fill is null ? new PathItem(moved, null, new Stroke(layer, Math.Max(weight, 0.24), Cap.Round, null)) : new PathItem(moved, new SolidPaint(layer), null));
        }
    }

    /// <summary>The paint of a fill. A rectangular gradient has none: it comes as rectangles to draw inside the shape.</summary>
    private Paint? FillPaint(ShapeNode shape, int pattern, PathData local, Matrix toPage, Rgba? layerColour, out List<DrawItem>? steps)
    {
        steps = null;
        var foreground = (layerColour ?? shape.Colour("FillForegnd") ?? Rgba.White).WithTransparency(shape.Number("FillForegndTrans", 0));
        var background = (layerColour is null ? shape.Colour("FillBkgnd") ?? Rgba.White : Rgba.White).WithTransparency(shape.Number("FillBkgndTrans", 0));
        if (layerColour is null && shape.Flag("FillGradientEnabled") && GradientStops(shape) is { Count: > 0 } stops)
        {
            return Gradient(shape.Integer("FillGradientDir", 0), shape.Number("FillGradientAngle", 0), stops, shape.Flag("RotateGradientWithShape", true), local, toPage, out steps);
        }

        switch (pattern)
        {
            case <= 1:
                return Solid(foreground);
            case <= 24:
                return Patterns.Tile(pattern, foreground, background) is { } tile ? tile : Solid(foreground);
            case <= 40:
                GradientStop[] forward = [new(0, foreground), new(1, background)], backward = [new(0, background), new(1, foreground)];
                GradientStop[] middle = [new(0, background), new(0.5, foreground), new(1, background)];
                var (direction, angle, colours) = pattern switch
                {
                    25 => (0, 0, forward),
                    26 => (0, 0, middle),
                    27 => (0, 0, backward),
                    28 => (0, 270, forward),
                    29 => (0, 270, middle),
                    30 => (0, 270, backward),
                    31 => (12, 0, forward),
                    32 => (11, 0, forward),
                    33 => (9, 0, forward),
                    34 => (8, 0, forward),
                    35 => (10, 0, forward),
                    36 => (7, 0, forward),
                    37 => (6, 0, forward),
                    38 => (2, 0, forward),
                    39 => (1, 0, forward),
                    _ => (3, 0, forward),
                };
                return Gradient(direction, angle * Math.PI / 180, colours, true, local, toPage, out steps);
            default:
                context.Warn("Custom fill patterns are drawn as plain fills.");
                return Solid(foreground);
        }

        static Paint? Solid(Rgba colour) => colour.A > 0 ? new SolidPaint(colour) : null;
    }

    private static List<GradientStop>? GradientStops(ShapeNode shape)
    {
        var rows = shape.Rows("FillGradient");
        if (rows.Count == 0)
        {
            var section = shape.FromStyles(StyleKind.Fill, sheet => sheet.Find("FillGradient"));
            if (section is null || section.Rows.Exists(r => r["GradientStopColor"] is { IsThemed: true }))
            {
                return shape.Theme.GradientStops();
            }

            rows = [.. section.Rows.Where(r => !r.IsDeleted).Select(r => new MergedRow(shape, r, null, 0))];
        }

        var stops = new List<GradientStop>();
        foreach (var row in rows)
        {
            var cell = row["GradientStopColor"];
            if (cell is { IsThemed: true })
            {
                return shape.Theme.GradientStops();
            }

            if (shape.Colour(cell) is { } colour)
            {
                stops.Add(new GradientStop(Math.Clamp(row.Unlimited("GradientStopPosition"), 0, 1), colour.WithTransparency(row.Unlimited("GradientStopColorTrans"))));
            }
        }

        return [.. stops.OrderBy(s => s.Position).Take(100)];
    }

    /// <summary>A gradient over the box of a path ([MS-VSDX] 2.4.4.135 for the directions).</summary>
    private static Paint? Gradient(int direction, double angle, IReadOnlyList<GradientStop> stops, bool rotates, PathData local, Matrix toPage, out List<DrawItem>? steps)
    {
        steps = null;
        if (stops.Count == 1)
        {
            return new SolidPaint(stops[0].Colour);
        }

        // Page coordinates run down; turned over, they are the shape's own of an upright shape.
        var place = rotates ? toPage : new Matrix(1, 0, 0, -1, 0, 0);
        var box = (rotates ? local : local.Transform(toPage).Transform(place)).Bounds()!.Value;
        double w = box.Width, h = box.Height, cx = box.Left + (w / 2), cy = box.Top + (h / 2);
        if (w < 1e-9 || h < 1e-9)
        {
            return new SolidPaint(stops[0].Colour);
        }

        if (direction is < 1 or > 12)
        {
            double cos = Math.Cos(angle), sin = Math.Sin(angle), half = ((w * Math.Abs(cos)) + (h * Math.Abs(sin))) / 2;
            return new LinearPaint(place.Transform(cx - (cos * half), cy - (sin * half)), place.Transform(cx + (cos * half), cy + (sin * half)), stops);
        }

        // The focus of the gradient, 0 to 1 from the left and from the bottom.
        var (fx, fy) = direction switch
        {
            1 or 8 => (1.0, 0.0),
            2 or 9 => (0.0, 0.0),
            4 => (0.5, 0.0),
            5 => (0.5, 1.0),
            6 or 11 => (1.0, 1.0),
            7 or 12 => (0.0, 1.0),
            _ => (0.5, 0.5),
        };
        double x = box.Left + (fx * w), y = box.Top + (fy * h);
        double rx = Math.Max(fx, 1 - fx) * w, ry = Math.Max(fy, 1 - fy) * h;
        if (direction <= 7)
        {
            return new RadialPaint(new Matrix(rx * Math.Sqrt(2), 0, 0, ry * Math.Sqrt(2), x, y) * place, stops);
        }

        const int Steps = 48;
        steps = [];
        for (var i = Steps; i > 0; i--)
        {
            var t = i / (double)Steps;
            double left = Math.Max(box.Left, x - (rx * t)), right = Math.Min(box.Right, x + (rx * t)), bottom = Math.Max(box.Top, y - (ry * t)), top = Math.Min(box.Bottom, y + (ry * t));
            var colour = At(stops, (i - 0.5) / Steps);
            var path = PathData.Rectangle(left, bottom, right - left, top - bottom);
            if (i > 1 && colour.A < 1)
            {
                // Rings, so that translucent steps do not lie over each other.
                t = (i - 1) / (double)Steps;
                (left, right, bottom, top) = (Math.Max(box.Left, x - (rx * t)), Math.Min(box.Right, x + (rx * t)), Math.Max(box.Top, y - (ry * t)), Math.Min(box.Bottom, y + (ry * t)));
                path.Append(PathData.Rectangle(left, bottom, right - left, top - bottom), Matrix.Identity);
            }

            steps.Add(new PathItem(path.Transform(place), new SolidPaint(colour), null));
        }

        return null;
    }

    public static Rgba At(IReadOnlyList<GradientStop> stops, double position)
    {
        if (position <= stops[0].Position)
        {
            return stops[0].Colour;
        }

        for (var i = 1; i < stops.Count; i++)
        {
            if (position <= stops[i].Position)
            {
                var width = stops[i].Position - stops[i - 1].Position;
                return width <= 0 ? stops[i].Colour : Rgba.Mix(stops[i - 1].Colour, stops[i].Colour, (position - stops[i - 1].Position) / width);
            }
        }

        return stops[^1].Colour;
    }

    /// <summary>The layers of a page, by number.</summary>
    private sealed class Layers
    {
        private readonly Dictionary<int, (bool Visible, Rgba? Colour)> _layers = [];

        public Layers(PageSheet page)
        {
            foreach (var row in page.Find("Layer")?.Rows ?? [])
            {
                var colour = row["Color"];
                Rgba? own = colour is null || colour.Text.Length == 0 || colour.Number == 255 ? null
                    : colour.Text[0] == '#' ? Rgba.ParseHex(colour.Text)
                    : colour.Number is >= 0 and < 255 ? Rgba.FromIndex((int)colour.Number, new Dictionary<int, Rgba>()) : null;
                _layers[row.Index] = (row["Visible"] is not { Number: 0 }, own?.WithTransparency(row["ColorTrans"]?.Number is { } t && !double.IsNaN(t) ? t : 0));
            }
        }

        public (bool Visible, Rgba? Colour) Of(ShapeNode shape)
        {
            if (_layers.Count == 0 || shape.Get("LayerMember")?.Text is not { Length: > 0 } members)
            {
                return (true, null);
            }

            bool any = false, visible = false;
            Rgba? colour = null;
            var one = true;
            foreach (var id in LayerIds(members))
            {
                if (_layers.TryGetValue(id, out var layer))
                {
                    one = !any;
                    any = true;
                    visible |= layer.Visible;
                    colour = layer.Colour;
                }
            }

            // A shape on several layers keeps its own colours.
            return (!any || visible, one ? colour : null);
        }
    }

    public static IEnumerable<int> LayerIds(string members)
    {
        foreach (var part in members.Split(';', 256, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out var id))
            {
                yield return id;
            }
        }
    }
}
