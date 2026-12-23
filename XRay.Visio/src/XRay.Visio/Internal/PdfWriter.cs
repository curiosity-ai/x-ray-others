using System.Globalization;
using System.Text;
using XRay.Pdf;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Text;

namespace XRay.Visio.Internal;

/// <summary>Draws drawings as pages of a PDF document.</summary>
internal sealed class PdfWriter(PdfDocument document, ReadContext context)
{
    /// <summary>The largest page that PDF viewers open.</summary>
    private const double MaxSide = 14_400;

    private readonly Dictionary<object, PdfImage?> _images = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, PdfTilingPattern> _tiles = new(StringComparer.Ordinal);
    private readonly List<(PdfPage From, PdfRectangle Area, int To)> _links = [];
    private readonly Dictionary<int, PdfPage> _pages = [];
    private int _items;

    public void AddPage(Drawing drawing, int id)
    {
        var scale = Math.Min(1, MaxSide / Math.Max(drawing.Width, drawing.Height));
        double width = Math.Max(1, drawing.Width * scale), height = Math.Max(1, drawing.Height * scale);
        var page = document.Pages.Add(new PdfRectangle(0, 0, width, height));
        _pages.TryAdd(id, page);
        var sheet = new Sheet(page, new Matrix(scale, 0, 0, -scale, 0, height), new Box(0, 0, drawing.Width, drawing.Height));
        using (var canvas = page.CreateCanvas())
        {
            canvas.SaveState();
            canvas.Transform(sheet.Base);
            canvas.SetLineJoin(LineJoin.Round);
            Items(drawing.Items, canvas, sheet);
            canvas.RestoreState();
        }

        if (sheet.Hidden.Count > 0)
        {
            context.Warn("No installed font has some of the characters; the PDF holds them as text that can be searched but not seen.");
            page.AddTextLayer(new OcrPage(drawing.Width, drawing.Height, sheet.Hidden));
        }
    }

    /// <summary>Links between pages wait until all pages are there.</summary>
    public void Finish()
    {
        foreach (var (from, area, to) in _links)
        {
            if (_pages.TryGetValue(to, out var target))
            {
                from.AddLinkAnnotation(area, target);
            }
        }
    }

    private static PdfColor Colour(Rgba colour) => PdfColor.FromRgb(colour.R / 255f, colour.G / 255f, colour.B / 255f);

    private static void Trace(PathData path, PdfCanvas canvas)
    {
        var at = 0;
        var open = false;
        foreach (var op in path.Ops)
        {
            var p = path.Points;
            switch (op)
            {
                case PathOp.Move:
                    canvas.MoveTo(p[at].X, p[at].Y);
                    at++;
                    open = true;
                    break;
                case PathOp.Line:
                    canvas.LineTo(p[at].X, p[at].Y);
                    at++;
                    break;
                case PathOp.Curve:
                    canvas.CurveTo(p[at].X, p[at].Y, p[at + 1].X, p[at + 1].Y, p[at + 2].X, p[at + 2].Y);
                    at += 3;
                    break;
                case PathOp.Close when open:
                    canvas.ClosePath();
                    break;
            }
        }
    }

    private void Items(List<DrawItem> items, PdfCanvas canvas, Sheet sheet)
    {
        foreach (var item in items)
        {
            if ((++_items & 0xFF) == 0)
            {
                context.Token.ThrowIfCancellationRequested();
            }

            switch (item)
            {
                case PathItem path when path.Path.Points.Count > 0:
                    Path(path, canvas, sheet);
                    break;
                case TextItem text:
                    Text(text, canvas, sheet);
                    break;
                case ImageItem image:
                    Image(image, canvas);
                    break;
                case GroupItem { Items.Count: > 0 } group:
                    Group(group, canvas, sheet);
                    break;
            }
        }
    }

    private void Group(GroupItem group, PdfCanvas canvas, Sheet sheet)
    {
        if (group.Clip is { } clip)
        {
            canvas.SaveState();
            Trace(clip, canvas);
            canvas.Clip(FillRule.EvenOdd);
            canvas.EndPath();
        }

        Items(group.Items, canvas, sheet);
        if (group.Clip is not null)
        {
            canvas.RestoreState();
        }

        if (group.Area is { } area)
        {
            var low = sheet.Base.Transform(Math.Max(area.Left, 0), Math.Min(area.Bottom, sheet.Area.Bottom));
            var high = sheet.Base.Transform(Math.Min(area.Right, sheet.Area.Right), Math.Max(area.Top, 0));
            var box = new PdfRectangle(low.X, low.Y, high.X, high.Y);
            if (high.X <= low.X || high.Y <= low.Y)
            {
                return;
            }

            if (group.Link is { } link && Uri.TryCreate(link, UriKind.Absolute, out var uri))
            {
                sheet.Page.AddLinkAnnotation(box, uri);
            }
            else if (group.LinkPage is { } to)
            {
                _links.Add((sheet.Page, box, to));
            }
        }
    }

    private void Path(PathItem item, PdfCanvas canvas, Sheet sheet)
    {
        var fill = item.Fill;
        var stroke = item.Stroke;
        var simple = (fill is null or SolidPaint { Colour.A: >= 1 }) && stroke is null or { Colour.A: >= 1, Dashes: null };
        if (!simple)
        {
            canvas.SaveState();
        }

        if (fill is not null)
        {
            SetFill(fill, item, canvas, sheet);
        }

        if (stroke is not null)
        {
            canvas.SetStrokeColor(Colour(stroke.Colour));
            canvas.SetLineWidth(stroke.Width);
            canvas.SetLineCap(stroke.Cap switch { Cap.Round => LineCap.Round, Cap.Square => LineCap.ProjectingSquare, _ => LineCap.Butt });
            if (stroke.Colour.A < 1)
            {
                canvas.SetStrokeAlpha(stroke.Colour.A);
            }

            if (stroke.Dashes is { } dashes)
            {
                canvas.SetDashPattern(dashes, 0);
            }
        }

        Trace(item.Path, canvas);
        var rule = item.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero;
        if (fill is not null && stroke is not null)
        {
            canvas.FillAndStroke(rule);
        }
        else if (fill is not null)
        {
            canvas.Fill(rule);
        }
        else if (stroke is not null)
        {
            canvas.Stroke();
        }
        else
        {
            canvas.EndPath();
        }

        if (!simple)
        {
            canvas.RestoreState();
        }
    }

    private void SetFill(Paint paint, PathItem item, PdfCanvas canvas, Sheet sheet)
    {
        switch (paint)
        {
            case SolidPaint solid:
                canvas.SetFillColor(Colour(solid.Colour));
                if (solid.Colour.A < 1)
                {
                    canvas.SetFillAlpha(solid.Colour.A);
                }

                break;
            case LinearPaint linear:
                SetGradient(linear.Stops, Matrix.Identity, stops => document.CreateAxialShading(linear.From, linear.To, stops, new PdfShadingOptions().WithExtend(true, true)));
                break;
            case RadialPaint radial:
                SetGradient(radial.Stops, radial.Matrix, stops => document.CreateRadialShading(new PathPoint(0, 0), 0, new PathPoint(0, 0), 1, stops, new PdfShadingOptions().WithExtend(true, true)));
                break;
            case TilePaint tile:
                canvas.SetFillPattern(Tile(tile, sheet));
                break;
        }

        void SetGradient(IReadOnlyList<GradientStop> stops, Matrix matrix, Func<IReadOnlyList<PdfGradientStop>, PdfShading> create)
        {
            var (colours, alphas) = Normalize(stops);
            if (paint is LinearPaint axis && Math.Abs(axis.From.X - axis.To.X) + Math.Abs(axis.From.Y - axis.To.Y) < 1e-6)
            {
                canvas.SetFillColor(Colour(stops[^1].Colour));
                return;
            }

            var opaque = stops.All(s => s.Colour.A >= 1);
            if (!opaque)
            {
                if (stops.All(s => Math.Abs(s.Colour.A - stops[0].Colour.A) < 1e-3))
                {
                    canvas.SetFillAlpha(stops[0].Colour.A);
                }
                else
                {
                    // A shading has no alpha: its opacity becomes a mask with the same gradient in grey.
                    var form = document.CreateFormXObject(new PdfRectangle(0, 0, sheet.Area.Right, sheet.Area.Bottom));
                    form.CreateTransparencyGroup().ColorSpace = PdfColor.FromGray(0).ColorSpace;
                    using (var mask = form.CreateCanvas())
                    {
                        mask.SetFillPattern(document.CreateShadingPattern(create(alphas), matrix));
                        Trace(item.Path, mask);
                        mask.Fill(FillRule.EvenOdd);
                    }

                    canvas.SetSoftMask(document.CreateSoftMask(PdfSoftMaskType.Luminosity, form));
                }
            }

            canvas.SetFillPattern(document.CreateShadingPattern(create(colours), matrix * sheet.Base));
        }
    }

    /// <summary>Stops from 0 to 1 in rising order, as colours and as the grey of their opacity.</summary>
    private static (List<PdfGradientStop> Colours, List<PdfGradientStop> Alphas) Normalize(IReadOnlyList<GradientStop> stops)
    {
        var colours = new List<PdfGradientStop>();
        var alphas = new List<PdfGradientStop>();
        var last = 0.0;
        for (var i = 0; i < stops.Count; i++)
        {
            var at = Math.Clamp(Math.Max(stops[i].Position, last), 0, 1);
            if (i == 0 && at > 0)
            {
                Add(0, stops[i].Colour);
            }

            Add(at, stops[i].Colour);
            last = at;
        }

        if (last < 1)
        {
            Add(1, stops[^1].Colour);
        }

        return (colours, alphas);

        void Add(double at, Rgba colour)
        {
            colours.Add(new PdfGradientStop(at, Colour(colour)));
            alphas.Add(new PdfGradientStop(at, PdfColor.FromGray((float)colour.A)));
        }
    }

    private PdfTilingPattern Tile(TilePaint tile, Sheet sheet)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"{tile.Size}|{tile.Weight}|{tile.Lines.Points.Count}|{string.Join(',', tile.Lines.Points)}|{string.Join(',', tile.Dots.Points)}|{tile.Foreground}|{tile.Background}|{sheet.Base}");
        if (_tiles.TryGetValue(key, out var pattern))
        {
            return pattern;
        }

        pattern = document.CreateTilingPattern(new PdfRectangle(0, 0, tile.Size, tile.Size), tile.Size, tile.Size, PdfTilingPaintType.Colored, sheet.Base);
        using (var canvas = pattern.CreateCanvas())
        {
            if (tile.Background.A > 0)
            {
                canvas.SetFillColor(Colour(tile.Background));
                canvas.SetFillAlpha(tile.Background.A);
                canvas.Rectangle(0, 0, tile.Size, tile.Size);
                canvas.Fill();
            }

            if (tile.Lines.Points.Count > 0)
            {
                canvas.SetStrokeColor(Colour(tile.Foreground));
                canvas.SetStrokeAlpha(tile.Foreground.A);
                canvas.SetLineWidth(tile.Weight);
                Trace(tile.Lines, canvas);
                canvas.Stroke();
            }

            if (tile.Dots.Points.Count > 0)
            {
                canvas.SetFillColor(Colour(tile.Foreground));
                canvas.SetFillAlpha(tile.Foreground.A);
                Trace(tile.Dots, canvas);
                canvas.Fill();
            }
        }

        return _tiles[key] = pattern;
    }

    private void Text(TextItem item, PdfCanvas canvas, Sheet sheet)
    {
        if (item.Face.Font is not { } font)
        {
            var box = Box.Of(new Matrix(1, 0, 0, 1, 0, -item.Size) * item.Matrix, item.Width * item.Stretch, item.Size * 1.2);
            sheet.Hidden.Add(new OcrLine([new OcrWord(item.Text, new PdfRectangle(box.Left, box.Top, box.Right, box.Bottom))]));
            return;
        }

        var matrix = new Matrix(1, 0, 0, -1, 0, 0) * item.Matrix;
        if (Math.Abs(matrix.Determinant) < 1e-12)
        {
            return;
        }

        var text = Showable(font, item.Text);
        if (text.Length == 0)
        {
            return;
        }

        if (item.Colour.A < 1)
        {
            canvas.SaveState();
            canvas.SetFillAlpha(item.Colour.A);
        }

        canvas.SetFillColor(Colour(item.Colour));
        if (item.Face.NeedsItalic)
        {
            matrix = new Matrix(1, 0, 0.21, 1, 0, 0) * matrix;
        }

        canvas.BeginText();
        if (item.Face.NeedsBold)
        {
            canvas.SetTextRenderingMode(TextRenderingMode.FillStroke);
            canvas.SetStrokeColor(Colour(item.Colour));
            canvas.SetLineWidth(item.Size / 30);
        }

        canvas.SetFont(font, item.Size);
        canvas.SetCharacterSpacing(item.LetterSpacing);
        canvas.SetHorizontalScaling(item.Stretch * 100);
        canvas.SetTextMatrix(matrix);
        if (FontSet.NeedsShaping(text))
        {
            canvas.ShowText(font.Shape(text, item.RightToLeft ? TextShaping.Default.WithRightToLeft(true) : TextShaping.Default));
        }
        else
        {
            canvas.ShowText(text);
        }

        if (item.Face.NeedsBold)
        {
            canvas.SetTextRenderingMode(TextRenderingMode.Fill);
        }

        canvas.EndText();
        if (item.Colour.A < 1)
        {
            canvas.RestoreState();
        }
    }

    /// <summary>The text without the joiners and selectors that the font has no glyph for.</summary>
    private static string Showable(PdfCanvasFont font, string text)
    {
        if (font.CanEncode(text))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var one = rune.ToString();
            if (font.CanEncode(one))
            {
                result.Append(one);
            }
        }

        return result.ToString();
    }

    private void Image(ImageItem item, PdfCanvas canvas)
    {
        if (!_images.TryGetValue(item.Image.Bytes, out var image))
        {
            _images[item.Image.Bytes] = image = item.Image.ToPdf(document);
            if (image is null)
            {
                context.Warn("A picture is damaged or too large and was not drawn.");
            }
        }

        if (image is null || Math.Abs(item.Matrix.Determinant) < 1e-12)
        {
            return;
        }

        canvas.SaveState();
        if (item.Opacity < 1)
        {
            canvas.SetFillAlpha(item.Opacity);
        }

        // An image fills the unit square with its top at y = 1.
        canvas.Transform(new Matrix(1, 0, 0, -1, 0, 1) * item.Matrix);
        canvas.DrawImage(image);
        canvas.RestoreState();
    }

    private sealed record Sheet(PdfPage Page, Matrix Base, Box Area)
    {
        public List<OcrLine> Hidden { get; } = [];
    }
}
