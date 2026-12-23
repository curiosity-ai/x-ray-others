using XRay.Pdf.Graphics;

namespace XRay.Publisher.Internal;

/// <summary>Turns a page into what is to be drawn: paths, pictures and text in points.</summary>
internal sealed class SceneBuilder(Publication publication, FontSet fonts, ReadContext context)
{
    private readonly TextFlow _flow = new(fonts, publication.DefaultTab, context);
    private readonly Dictionary<(Story Story, int Page), Dictionary<int, List<DrawItem>>> _stories = [];
    private int _page;
    private int _count;

    public Drawing Build(PageModel page, bool withMaster)
    {
        var drawing = new Drawing(page.Width, page.Height);
        var sheet = PathData.Rectangle(0, 0, page.Width, page.Height);
        var items = new List<DrawItem>();
        _count = 0;
        _page = page.Number;
        var master = withMaster ? page.Master : null;
        if ((page.Background ?? master?.Background) is { } background)
        {
            AddFill(background, [new OutlinePart(sheet, true, false)], page.Width, page.Height, Matrix.Identity, items);
        }

        if (master is not null)
        {
            // A master is drawn where its own middle falls on that of the page.
            var shift = new Matrix(1, 0, 0, 1, page.OriginX - master.OriginX, 0);
            foreach (var node in master.Nodes)
            {
                Add(node, shift, items);
            }
        }

        foreach (var node in page.Nodes)
        {
            Add(node, Matrix.Identity, items);
        }

        drawing.Items.Add(new GroupItem { Items = items, Clip = sheet });
        return drawing;
    }

    private void Add(Node node, Matrix shift, List<DrawItem> output)
    {
        context.Token.ThrowIfCancellationRequested();
        if (_count > context.Options.MaxDrawItems)
        {
            context.Warn("A page has more to draw than PublisherLoadOptions.MaxDrawItems allows; it was cut.");
            return;
        }

        var before = output.Count;
        var toPage = node.ToPage * shift;
        var outline = node.Outline ?? [];
        if (node.Shadow is { } shadow && (node.Fill is not null || node.Picture is not null))
        {
            var moved = toPage * new Matrix(1, 0, 0, 1, shadow.X, shadow.Y);
            foreach (var part in outline.Where(static p => p.IsFilled))
            {
                output.Add(new PathItem(part.Path.Transform(moved), new SolidPaint(shadow.Colour), null));
            }
        }

        if (node.Fill is { } fill)
        {
            AddFill(fill, outline, node.Width, node.Height, toPage, output);
        }

        if (node.Picture is { } picture)
        {
            AddPicture(node, picture, toPage, output);
        }

        AddLines(node, toPage, output);
        if (node.WordArt is { } art)
        {
            AddWordArt(node, art, toPage, output);
        }

        if (node.Table is { } table)
        {
            AddTable(table, node.TextToPage * shift, output);
        }

        if (node.Frame is { } frame && Texts(frame.Story).TryGetValue(frame.Story.Frames.IndexOf(node), out var texts) && texts.Count > 0)
        {
            Append(texts, shift, output);
        }

        _count += Math.Max(1, output.Count - before);
    }

    private static void Append(List<DrawItem> items, Matrix shift, List<DrawItem> output)
    {
        foreach (var item in items)
        {
            output.Add(shift.Equals(Matrix.Identity) ? item : item switch
            {
                TextItem text => new TextItem { Text = text.Text, Face = text.Face, Size = text.Size, Colour = text.Colour, Matrix = text.Matrix * shift, Width = text.Width, RightToLeft = text.RightToLeft },
                PathItem path => new PathItem(path.Path.Transform(shift), path.Fill, path.Stroke, path.EvenOdd),
                _ => item,
            });
        }
    }

    /// <summary>Lays a story out in all its frames, once.</summary>
    private Dictionary<int, List<DrawItem>> Texts(Story story)
    {
        var key = (story, story.Paragraphs.Exists(static p => p.HasPageNumber) ? _page : 0);
        if (_stories.TryGetValue(key, out var known))
        {
            return known;
        }

        var areas = new List<TextFlow.Area>();
        for (var i = 0; i < story.Frames.Count; i++)
        {
            var node = story.Frames[i];
            if (node.Frame is not { } frame)
            {
                continue;
            }

            var (left, top, right, bottom) = frame.Insets;
            double width = node.Width - left - right, height = node.Height - top - bottom;
            var columns = frame.Columns;
            var gap = columns > 1 ? Math.Min(frame.ColumnGap, Math.Max(0, width) / (2 * columns)) : 0;
            var column = (width - (gap * (columns - 1))) / columns;
            if (!(column > 0.5))
            {
                continue;
            }

            var obstacles = new List<(Box, WrapSide)>();
            if (node.Obstacles.Count > 0 && node.TextToPage.TryInvert(out var toFrame))
            {
                foreach (var obstacle in node.Obstacles)
                {
                    var wrap = obstacle.Wrap;
                    var place = new Matrix(1, 0, 0, 1, -wrap.Left, -wrap.Top) * obstacle.ToPage * toFrame;
                    obstacles.Add((Box.Of(place, obstacle.Width + wrap.Left + wrap.Right, obstacle.Height + wrap.Top + wrap.Bottom), wrap.Side));
                }
            }

            for (var c = 0; c < columns; c++)
            {
                var x = left + (c * (column + gap));
                areas.Add(new TextFlow.Area(i, new Box(x, top, x + column, top + Math.Max(0, height)), obstacles, frame.VerticalAlignment, node.TextToPage));
            }
        }

        var (items, hasOverflow) = _flow.Layout([.. story.Paragraphs.Select(p => p.On(_page))], areas, false, story.IsHyphenated);
        if (hasOverflow)
        {
            context.Warn("The text of a story is longer than its frames; what does not fit is not drawn, as in Publisher.");
        }

        return _stories[key] = items;
    }

    private void AddTable(TableContent table, Matrix toPage, List<DrawItem> output)
    {
        double[] xs = Edges(table.Columns), ys = Edges(table.Rows);
        foreach (var cell in table.Cells)
        {
            if (cell.Fill is { } colour)
            {
                output.Add(new PathItem(PathData.Rectangle(xs[cell.Column], ys[cell.Row], xs[cell.LastColumn + 1] - xs[cell.Column], ys[cell.LastRow + 1] - ys[cell.Row]).Transform(toPage), new SolidPaint(colour), null));
            }
        }

        foreach (var line in table.Lines.OrderBy(static l => l.IsHorizontal))
        {
            // The lines of the outer edge lie inside the table.
            var half = line.Width / 2;
            double x1 = xs[line.Column], x2 = xs[line.EndColumn], y1 = ys[line.Row], y2 = ys[line.EndRow];
            var box = line.IsHorizontal
                ? new Box(Math.Min(x1, x2), Inside(y1, ys[^1], half) - half, Math.Max(x1, x2), Inside(y1, ys[^1], half) + half)
                : new Box(Inside(x1, xs[^1], half) - half, Math.Min(y1, y2), Inside(x1, xs[^1], half) + half, Math.Max(y1, y2));
            output.Add(new PathItem(PathData.Rectangle(box.Left, box.Top, box.Width, box.Height).Transform(toPage), new SolidPaint(line.Colour), null));
        }

        // Text keeps clear of the inner half of the lines around its cell.
        var beside = new Dictionary<(bool IsHorizontal, int At, int Along), double>();
        foreach (var line in table.Lines)
        {
            var (at, from, to) = line.IsHorizontal ? (line.Row, line.Column, line.EndColumn) : (line.Column, line.Row, line.EndRow);
            for (var i = from; i < to; i++)
            {
                context.CountRecord();
                beside[(line.IsHorizontal, at, i)] = Math.Max(line.Width / 2, beside.GetValueOrDefault((line.IsHorizontal, at, i)));
            }
        }

        double Beside(bool isHorizontal, int at, int along) => beside.GetValueOrDefault((isHorizontal, at, along));

        foreach (var cell in table.Cells)
        {
            var own = cell.Insets;
            double left = Math.Max(own.Left, Beside(false, cell.Column, cell.Row)), right = Math.Max(own.Right, Beside(false, cell.LastColumn + 1, cell.Row));
            double top = Math.Max(own.Top, Beside(true, cell.Row, cell.Column)), bottom = Math.Max(own.Bottom, Beside(true, cell.LastRow + 1, cell.Column));
            var box = new Box(xs[cell.Column] + left, ys[cell.Row] + top, xs[cell.LastColumn + 1] - right, ys[cell.LastRow + 1] - bottom);
            if (cell.Paragraphs.Count > 0 && box.Width > 0.5)
            {
                foreach (var items in _flow.Layout([.. cell.Paragraphs.Select(p => p.On(_page))], [new TextFlow.Area(0, box, [], 0, toPage)], true, table.Story?.IsHyphenated ?? false).Items.Values)
                {
                    output.AddRange(items);
                }
            }
        }

        static double Inside(double at, double end, double half) => at <= 0 ? half : at >= end ? end - half : at;

        static double[] Edges(double[] sizes)
        {
            var result = new double[sizes.Length + 1];
            for (var i = 0; i < sizes.Length; i++)
            {
                result[i + 1] = result[i] + sizes[i];
            }

            return result;
        }
    }

    private void AddFill(FillStyle fill, List<OutlinePart> outline, double width, double height, Matrix toPage, List<DrawItem> output)
    {
        var parts = outline.Where(static p => p.IsFilled).Select(p => p.Path.Transform(toPage)).ToList();
        if (parts.Count == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        Paint paint = new SolidPaint(fill.Colour);
        switch (fill.Kind)
        {
            case FillKind.Pattern:
                context.Warn("A pattern of two colours was drawn in the colour between them.");
                paint = new SolidPaint(Rgba.Mix(fill.Colour, fill.Back, 0.5));
                break;
            case FillKind.Linear:
                // The direction is that of the frame, or one that is stretched with it.
                var (sin, cos) = Math.SinCos(fill.Angle % 360 * Math.PI / 180);
                double nx = -sin, ny = -cos;
                if (fill.Scaled)
                {
                    (nx, ny) = (nx * height, ny * width);
                }

                var length = Math.Sqrt((nx * nx) + (ny * ny));
                (nx, ny) = (nx / length, ny / length);
                var half = ((Math.Abs(nx) * width) + (Math.Abs(ny) * height)) / 2;
                paint = new LinearPaint(
                    toPage.Transform((width / 2) - (nx * half), (height / 2) - (ny * half)),
                    toPage.Transform((width / 2) + (nx * half), (height / 2) + (ny * half)),
                    fill.Stops);
                break;
            case FillKind.Radial:
                double x = fill.Middle.X, y = fill.Middle.Y;
                double rx = Math.Max(x, 1 - x) * width * Math.Sqrt(2), ry = Math.Max(y, 1 - y) * height * Math.Sqrt(2);
                paint = new RadialPaint(new Matrix(rx, 0, 0, ry, x * width, y * height) * toPage, fill.Stops);
                break;
            case FillKind.Texture or FillKind.Picture when fill.Image is { } image:
                var clip = new PathData();
                foreach (var part in parts)
                {
                    clip.Append(part, Matrix.Identity);
                }

                AddImageFill(image, fill.Kind == FillKind.Texture, clip, width, height, toPage, output);
                return;
        }

        foreach (var part in parts)
        {
            output.Add(new PathItem(part, paint, null));
        }
    }

    private void AddImageFill(ImageData image, bool isTexture, PathData clip, double width, double height, Matrix toPage, List<DrawItem> output)
    {
        double tileWidth = width, tileHeight = height;
        if (isTexture && Size(image) is { } size)
        {
            // A texture has 96 dots an inch.
            (tileWidth, tileHeight) = (size.Width * 0.75, size.Height * 0.75);
            if (Math.Ceiling(width / tileWidth) * Math.Ceiling(height / tileHeight) > 4000)
            {
                (tileWidth, tileHeight) = (width, height);
            }
        }

        var items = new List<DrawItem>();
        for (double y = 0; y < height; y += tileHeight)
        {
            for (double x = 0; x < width; x += tileWidth)
            {
                AddImage(image, new Matrix(tileWidth, 0, 0, tileHeight, x, y) * toPage, 1, items);
            }
        }

        output.Add(new GroupItem { Items = items, Clip = clip });
    }

    private (int Width, int Height)? Size(ImageData image)
    {
        using var pdf = FontSet.CreateEngine([]).Create();
        return image.Kind is ImageKind.Emf or ImageKind.Wmf || image.ToPdf(pdf) is not { Width: > 0, Height: > 0 } known ? null : (known.Width, known.Height);
    }

    private void AddImage(ImageData image, Matrix place, double opacity, List<DrawItem> output)
    {
        if (image.Kind is ImageKind.Emf or ImageKind.Wmf)
        {
            Metafile.Play(image.Bytes, image.Kind, place, fonts, context, output);
        }
        else
        {
            output.Add(new ImageItem(image, place, opacity));
        }
    }

    private void AddPicture(Node node, PictureContent picture, Matrix toPage, List<DrawItem> output)
    {
        double width = node.Width / (1 - picture.Left - picture.Right), height = node.Height / (1 - picture.Top - picture.Bottom);
        var items = new List<DrawItem>();
        AddImage(picture.Image, new Matrix(width, 0, 0, height, -picture.Left * width, -picture.Top * height) * toPage, picture.Opacity, items);
        if (items.Count == 0)
        {
            return;
        }

        var clip = new PathData();
        foreach (var part in node.Outline ?? [])
        {
            clip.Append(part.Path, toPage);
        }

        output.Add(new GroupItem { Items = items, Clip = clip.IsEmpty ? PathData.Rectangle(0, 0, node.Width, node.Height).Transform(toPage) : clip });
    }

    private static void AddLines(Node node, Matrix toPage, List<DrawItem> output)
    {
        if (node.Edges is { } edges)
        {
            for (var i = 0; i < 4; i++)
            {
                if (edges[i] is not { Width: > 0 } edge)
                {
                    continue;
                }

                var w = edge.Width;
                var box = i switch
                {
                    0 => new Box(0, 0, node.Width, w),
                    1 => new Box(node.Width - w, 0, node.Width, node.Height),
                    2 => new Box(0, node.Height - w, node.Width, node.Height),
                    _ => new Box(0, 0, w, node.Height),
                };
                output.Add(new PathItem(PathData.Rectangle(box.Left, box.Top, box.Width, box.Height).Transform(toPage), new SolidPaint(edge.Colour), null));
            }

            return;
        }

        if (node.Line is not { } line || node.Table is not null)
        {
            return;
        }

        var width = Math.Max(line.Width, 0.05);
        double[]? dashes = line.Dash switch
        {
            1 => [3, 1],
            2 => [1, 1],
            3 => [3, 1, 1, 1],
            4 => [3, 1, 1, 1, 1, 1],
            5 => [1, 3],
            6 => [4, 3],
            7 => [8, 3],
            8 => [4, 3, 1, 3],
            9 => [8, 3, 1, 3],
            10 => [8, 3, 1, 3, 1, 3],
            _ => null,
        };
        var stroke = new Stroke(line.Colour, width, line.Cap switch { 0 => Cap.Round, 1 => Cap.Square, _ => Cap.Butt }, dashes?.Select(d => d * width).ToArray(), line.Join != 1);
        foreach (var part in node.Outline ?? [])
        {
            if (!part.IsStroked)
            {
                continue;
            }

            output.Add(new PathItem(part.Path.Transform(toPage), null, stroke));
            if ((line.Start.Kind != 0 || line.End.Kind != 0) && !part.Path.Ops.Contains(PathOp.Close) && part.Path.Points.Count >= 2)
            {
                var points = part.Path.Points;
                AddArrow(line.Start, points[0], points[1], width, line.Colour, toPage, output);
                AddArrow(line.End, points[^1], points[^2], width, line.Colour, toPage, output);
            }
        }
    }

    private static void AddArrow(ArrowStyle arrow, PathPoint tip, PathPoint from, double width, Rgba colour, Matrix toPage, List<DrawItem> output)
    {
        double dx = from.X - tip.X, dy = from.Y - tip.Y, distance = Math.Sqrt((dx * dx) + (dy * dy));
        if (arrow.Kind == 0 || !(distance > 0))
        {
            return;
        }

        var size = Math.Max(width, 0.75);
        double length = size * (arrow.Length switch { 0 => 2, 2 => 5, _ => 3 }), half = size * (arrow.Width switch { 0 => 1, 2 => 2.5, _ => 1.5 });
        var place = new Matrix(dx / distance, dy / distance, -dy / distance, dx / distance, tip.X, tip.Y) * toPage;
        var path = new PathData();
        switch (arrow.Kind)
        {
            case 3 or 4:
                if (arrow.Kind == 4)
                {
                    path = PathData.Ellipse(new Matrix(length / 2, 0, 0, half, 0, 0));
                    break;
                }

                path.MoveTo(-length / 2, 0);
                path.LineTo(0, half);
                path.LineTo(length / 2, 0);
                path.LineTo(0, -half);
                path.Close();
                break;
            default:
                path.MoveTo(length, half);
                path.LineTo(0, 0);
                path.LineTo(length, -half);
                if (arrow.Kind == 5)
                {
                    output.Add(new PathItem(path.Transform(place), null, new Stroke(colour, width, Cap.Round, null)));
                    return;
                }

                if (arrow.Kind == 2)
                {
                    path.LineTo(length * 0.65, 0);
                }

                path.Close();
                break;
        }

        output.Add(new PathItem(path.Transform(place), new SolidPaint(colour), null));
    }

    /// <summary>Stretches the lines of a WordArt text over its frame. Its curves and effects are not drawn.</summary>
    private void AddWordArt(Node node, WordArtContent art, Matrix toPage, List<DrawItem> output)
    {
        const double Top = 0.74, Height = 0.95;
        var lines = art.Text.Split('\u2028');
        if (lines.Length > 200 || node.Width <= 0 || node.Height <= 0)
        {
            return;
        }

        context.Warn("WordArt is drawn as straight text stretched over its frame, without its curves and effects.");
        var colour = node.Fill?.Colour ?? node.Line?.Colour ?? Rgba.Black;
        var band = node.Height / lines.Length;
        var size = band / Height;
        var parts = lines.Select(l => fonts.Split(TextRules.Symbols(l, art.Font), art.Font, null, null, art.Bold, art.Italic).Select(p => (p.Text, p.Face, Width: FontSet.Measure(p.Face, p.Text, size))).ToList()).ToList();
        for (var i = 0; i < parts.Count; i++)
        {
            var total = parts[i].Sum(static p => p.Width);
            if (!(total > 0))
            {
                continue;
            }

            var stretch = node.Width / total;
            double x = 0;
            foreach (var (text, face, width) in parts[i])
            {
                output.Add(new TextItem
                {
                    Text = text,
                    Face = face,
                    Size = size,
                    Colour = colour,
                    Matrix = new Matrix(stretch, 0, 0, 1, x * stretch, (i * band) + (Top / Height * band)) * toPage,
                    Width = width,
                });
                x += width;
            }
        }
    }
}
