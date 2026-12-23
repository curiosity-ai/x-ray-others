using XRay.Pdf.Graphics;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// Draws a <c>COLR</c> paint graph on a canvas in font units: layers and outlines as filled or clipping paths, solid colors as fill
/// colors with constant opacity, linear and radial gradients as axial and radial shadings (their stops' varying alpha as a luminosity
/// soft mask), composite modes as blend modes in an isolated transparency group.
/// </summary>
/// <remarks>
/// <para>
/// OpenType specification, "COLR — Color Table" version 1 (paint formats and the gradient and composite algorithms) and version 0;
/// ISO 32000-2 §9.6.4 (the Type 3 glyph procedure the drawing belongs to), §8.5 (paths, clipping), §8.7.4.5.3 and §8.7.4.5.4 (axial and radial shadings, <c>sh</c>), §11.3.5 (blend modes),
/// §11.6.4.4 (constant opacity), §11.6.5 (soft masks) and §11.6.6 (isolated groups). Palette colors are sRGB, written as
/// <c>DeviceRGB</c>.
/// </para>
/// <para>
/// What PDF cannot express exactly is drawn as close as it allows and reported as approximated: a sweep gradient as wedges of
/// interpolated color, the Porter-Duff composite modes (in, out, atop, xor, plus) as source over, the foreground color inside a
/// gradient as black. Repeat and reflect color lines are expanded into periods that cover the area painted.
/// </para>
/// </remarks>
internal sealed class ColrPainter
{
    private const int MaxPeriods = 64;
    private const double SweepStep = 2;
    private static readonly BlendMode?[] Blends =
    [
        null, null, null, null, null, null, null, null, null, null, null, null, null,
        BlendMode.Screen, BlendMode.Overlay, BlendMode.Darken, BlendMode.Lighten, BlendMode.ColorDodge, BlendMode.ColorBurn, BlendMode.HardLight,
        BlendMode.SoftLight, BlendMode.Difference, BlendMode.Exclusion, BlendMode.Multiply, BlendMode.Hue, BlendMode.Saturation, BlendMode.Color,
        BlendMode.Luminosity,
    ];

    private readonly PdfDocument _document;
    private readonly CpalTable? _palette;
    private readonly FontProgram _program;
    private readonly PdfRectangle _area;
    private readonly GlyphOutline _outline = new();
    private Matrix _ctm = Matrix.Identity;

    /// <summary>Initializes a painter for one glyph.</summary>
    /// <param name="document">The document the shadings, masks and groups are added to.</param>
    /// <param name="palette">The palettes (palette 0 is used), or <see langword="null"/> when the program has none.</param>
    /// <param name="program">The program whose outlines the glyph paints clip to.</param>
    /// <param name="area">The area the glyph is drawn in, in font units: its clip box, or the font's bounding box.</param>
    public ColrPainter(PdfDocument document, CpalTable? palette, FontProgram program, PdfRectangle area)
    {
        _document = document;
        _palette = palette;
        _program = program;
        _area = area;
    }

    /// <summary>Gets a value indicating whether something was drawn only approximately.</summary>
    public bool Approximated { get; private set; }

    /// <summary>Draws <paramref name="paint"/> on <paramref name="canvas"/>, whose space is font units.</summary>
    public void Paint(PdfCanvas canvas, ColrPaint paint)
    {
        switch (paint)
        {
            case ColrLayersPaint layers:
                foreach (ColrPaint layer in layers.Layers)
                {
                    canvas.SaveState();
                    Paint(canvas, layer);
                    canvas.RestoreState();
                }

                break;
            case ColrGlyphPaint glyph:
                PaintGlyph(canvas, glyph);
                break;
            case ColrSolidPaint solid:
                if (SetSolid(canvas, solid.PaletteIndex, solid.Alpha))
                {
                    PdfRectangle area = CurrentArea();
                    canvas.Rectangle(area.Left, area.Bottom, area.Right - area.Left, area.Top - area.Bottom);
                    canvas.Fill();
                }

                break;
            case ColrTransformPaint transform when transform.Matrix.Determinant != 0:
                {
                    Matrix saved = _ctm;
                    canvas.SaveState();
                    canvas.Transform(transform.Matrix);
                    _ctm = transform.Matrix * _ctm;
                    Paint(canvas, transform.Paint);
                    canvas.RestoreState();
                    _ctm = saved;
                    break;
                }

            case ColrLinearGradientPaint linear:
                PaintLinear(canvas, linear);
                break;
            case ColrRadialGradientPaint radial:
                PaintRadial(canvas, radial);
                break;
            case ColrSweepGradientPaint sweep:
                PaintSweep(canvas, sweep);
                break;
            case ColrCompositePaint composite:
                PaintComposite(canvas, composite);
                break;
        }
    }

    private void PaintGlyph(PdfCanvas canvas, ColrGlyphPaint glyph)
    {
        if (_program.GetOutline(glyph.GlyphId, _outline) != GlyphOutlineStatus.Complete || _outline.IsEmpty)
        {
            return;
        }

        canvas.SaveState();
        if (glyph.Paint is ColrSolidPaint solid)
        {
            if (SetSolid(canvas, solid.PaletteIndex, solid.Alpha))
            {
                AppendOutline(canvas);
                canvas.Fill();
            }
        }
        else
        {
            AppendOutline(canvas);
            canvas.Clip();
            canvas.EndPath();
            Paint(canvas, glyph.Paint);
        }

        canvas.RestoreState();
    }

    /// <summary>Writes the outline in <see cref="_outline"/> as path construction operators, its quadratic curves as cubic ones.</summary>
    private void AppendOutline(PdfCanvas canvas)
    {
        PathView path = _outline.Path;
        ReadOnlySpan<PathPoint> points = path.Points;
        int point = 0;
        PathPoint current = default;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    current = points[point++];
                    canvas.MoveTo(current.X, current.Y);
                    break;
                case PathVerb.LineTo:
                    current = points[point++];
                    canvas.LineTo(current.X, current.Y);
                    break;
                case PathVerb.QuadTo:
                    {
                        PathPoint control = points[point++], end = points[point++];
                        canvas.CurveTo(
                            current.X + (2.0 / 3 * (control.X - current.X)), current.Y + (2.0 / 3 * (control.Y - current.Y)),
                            end.X + (2.0 / 3 * (control.X - end.X)), end.Y + (2.0 / 3 * (control.Y - end.Y)),
                            end.X, end.Y);
                        current = end;
                        break;
                    }

                case PathVerb.CubicTo:
                    {
                        PathPoint first = points[point++], second = points[point++];
                        current = points[point++];
                        canvas.CurveTo(first.X, first.Y, second.X, second.Y, current.X, current.Y);
                        break;
                    }

                case PathVerb.Close:
                    canvas.ClosePath();
                    break;
            }
        }
    }

    /// <summary>Sets a palette color and its opacity as the fill; <see langword="false"/> when it is fully transparent (nothing to paint).</summary>
    private bool SetSolid(PdfCanvas canvas, int paletteIndex, double alpha)
    {
        (PdfColor? color, double opacity) = Resolve(paletteIndex, alpha);
        if (!(opacity > 0))
        {
            return false;
        }

        if (color is { } fill)
        {
            canvas.SetFillColor(fill);
        }

        if (opacity < 1)
        {
            canvas.SetFillAlpha(opacity);
        }

        return true;
    }

    /// <summary>A palette entry as a color (<see langword="null"/> for the text's fill color) and its opacity times <paramref name="alpha"/>.</summary>
    private (PdfColor? Color, double Alpha) Resolve(int paletteIndex, double alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        if (paletteIndex == ColrTable.Foreground)
        {
            return (null, alpha);
        }

        if (_palette is not null && _palette.TryGetColor(0, paletteIndex, out ColorRecord record))
        {
            return (PdfColor.FromRgb(record.Red / 255f, record.Green / 255f, record.Blue / 255f), alpha * record.Alpha / 255);
        }

        return (PdfColor.FromRgb(0, 0, 0), alpha);
    }

    /// <summary>The area the glyph is drawn in, in the current space of the paint graph (the clip box mapped back through its transforms).</summary>
    private PdfRectangle CurrentArea()
    {
        if (!_ctm.TryInvert(out Matrix inverse))
        {
            return _area;
        }

        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        foreach (PathPoint corner in Corners(_area))
        {
            PathPoint mapped = inverse.Transform(corner);
            (left, bottom, right, top) = (Math.Min(left, mapped.X), Math.Min(bottom, mapped.Y), Math.Max(right, mapped.X), Math.Max(top, mapped.Y));
        }

        return new PdfRectangle(left, bottom, right, top);
    }

    private static PathPoint[] Corners(PdfRectangle area) =>
        [new(area.Left, area.Bottom), new(area.Right, area.Bottom), new(area.Left, area.Top), new(area.Right, area.Top)];

    /// <summary>The stops sorted by offset (stable), with their colors and opacities resolved.</summary>
    private List<(double Offset, PdfColor Color, double Alpha)> Stops(ColrColorLine line)
    {
        var stops = new List<(double Offset, PdfColor Color, double Alpha)>(line.Stops.Length);
        foreach (ColrColorStop stop in line.Stops.OrderBy(static stop => stop.Offset))
        {
            (PdfColor? color, double alpha) = Resolve(stop.PaletteIndex, stop.Alpha);
            if (color is null)
            {
                Approximated = true;
            }

            stops.Add((stop.Offset, color ?? PdfColor.FromRgb(0, 0, 0), alpha));
        }

        return stops;
    }

    private void PaintLinear(PdfCanvas canvas, ColrLinearGradientPaint paint)
    {
        List<(double Offset, PdfColor Color, double Alpha)> stops = Stops(paint.Line);
        if (stops.Count == 0)
        {
            return;
        }

        // The gradient runs from p0 to p3, the foot of p1 on the line through p0 perpendicular to p0p2.
        double nx = paint.P2.Y - paint.P0.Y, ny = -(paint.P2.X - paint.P0.X);
        double squared = (nx * nx) + (ny * ny);
        PathPoint p3 = paint.P1;
        if (squared > 0)
        {
            double along = (((paint.P1.X - paint.P0.X) * nx) + ((paint.P1.Y - paint.P0.Y) * ny)) / squared;
            p3 = new PathPoint(paint.P0.X + (nx * along), paint.P0.Y + (ny * along));
        }

        double dx = p3.X - paint.P0.X, dy = p3.Y - paint.P0.Y;
        double length = (dx * dx) + (dy * dy);
        double first = stops[0].Offset, last = stops[^1].Offset;
        if (!(length > 0) || !(last > first))
        {
            PaintFlat(canvas, stops[^1]);
            return;
        }

        (int from, int to) = (0, 1);
        if (paint.Line.Extend is 1 or 2)
        {
            double low = double.MaxValue, high = double.MinValue;
            foreach (PathPoint corner in Corners(CurrentArea()))
            {
                double t = (((corner.X - paint.P0.X) * dx) + ((corner.Y - paint.P0.Y) * dy)) / length;
                (low, high) = (Math.Min(low, t), Math.Max(high, t));
            }

            double span = last - first;
            from = (int)Math.Clamp(Math.Floor((low - first) / span), -MaxPeriods, MaxPeriods);
            to = (int)Math.Clamp(Math.Ceiling((high - first) / span), from + 1, from + MaxPeriods);
        }

        double start = first + (from * (last - first)), end = first + (to * (last - first));
        var a = new PathPoint(paint.P0.X + (dx * start), paint.P0.Y + (dy * start));
        var b = new PathPoint(paint.P0.X + (dx * end), paint.P0.Y + (dy * end));
        PdfShadingOptions extend = new PdfShadingOptions().WithExtend(true, true);
        PaintShaded(canvas, Expand(stops, paint.Line.Extend, from, to), list => _document.CreateAxialShading(a, b, list, extend));
    }

    private void PaintRadial(PdfCanvas canvas, ColrRadialGradientPaint paint)
    {
        List<(double Offset, PdfColor Color, double Alpha)> stops = Stops(paint.Line);
        if (stops.Count == 0)
        {
            return;
        }

        double first = stops[0].Offset, last = stops[^1].Offset;
        if (!(last > first))
        {
            PaintFlat(canvas, stops[^1]);
            return;
        }

        int periods = 1;
        if (paint.Line.Extend is 1 or 2)
        {
            double growth = Math.Abs(paint.Radius1 - paint.Radius0) * (last - first);
            double farthest = 0;
            foreach (PathPoint corner in Corners(CurrentArea()))
            {
                farthest = Math.Max(farthest, Math.Max(Distance(corner, paint.Center0), Distance(corner, paint.Center1)));
            }

            periods = growth > 0 ? (int)Math.Clamp(Math.Ceiling(farthest / growth) + 1, 1, MaxPeriods) : 1;
        }

        double startT = first, endT = first + (periods * (last - first));
        PathPoint c0 = Along(paint.Center0, paint.Center1, startT), c1 = Along(paint.Center0, paint.Center1, endT);
        double r0 = paint.Radius0 + ((paint.Radius1 - paint.Radius0) * startT), r1 = paint.Radius0 + ((paint.Radius1 - paint.Radius0) * endT);
        if (r0 < 0 || r1 < 0)
        {
            // A circle of negative radius is not drawn (OpenType, "Radial gradients"); PDF needs radii of 0 or more.
            Approximated = true;
            (r0, r1) = (Math.Max(r0, 0), Math.Max(r1, 0));
        }

        if (r0 == r1 && c0 == c1)
        {
            PaintFlat(canvas, stops[^1]);
            return;
        }

        PdfShadingOptions extend = new PdfShadingOptions().WithExtend(true, true);
        PaintShaded(canvas, Expand(stops, periods == 1 ? 0 : paint.Line.Extend, 0, periods), list => _document.CreateRadialShading(c0, r0, c1, r1, list, extend));
    }

    private static double Distance(PathPoint a, PathPoint b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static PathPoint Along(PathPoint a, PathPoint b, double t) => new(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t));

    /// <summary>
    /// Expands sorted stops over the periods <paramref name="from"/> to <paramref name="to"/> of a repeat (1) or reflect (2) color
    /// line into offsets 0 to 1; a pad line over one period is only renormalized.
    /// </summary>
    private static List<(double Offset, PdfColor Color, double Alpha)> Expand(List<(double Offset, PdfColor Color, double Alpha)> stops, int extend, int from, int to)
    {
        double first = stops[0].Offset, span = stops[^1].Offset - first, periods = to - from;
        var expanded = new List<(double Offset, PdfColor Color, double Alpha)>(stops.Count * (to - from));
        for (int period = from; period < to; period++)
        {
            bool mirrored = extend == 2 && ((period % 2) + 2) % 2 == 1;
            for (int index = 0; index < stops.Count; index++)
            {
                (double offset, PdfColor color, double alpha) = mirrored ? stops[stops.Count - 1 - index] : stops[index];
                double local = (offset - first) / span;
                double value = (period - from + (mirrored ? 1 - local : local)) / periods;
                if (expanded.Count > 0 && value < expanded[^1].Offset)
                {
                    value = expanded[^1].Offset;
                }

                expanded.Add((Math.Clamp(value, 0, 1), color, alpha));
            }
        }

        return expanded;
    }

    /// <summary>Fills the current clip with one stop's color, as a degenerate gradient draws.</summary>
    private void PaintFlat(PdfCanvas canvas, (double Offset, PdfColor Color, double Alpha) stop)
    {
        if (!(stop.Alpha > 0))
        {
            return;
        }

        canvas.SaveState();
        canvas.SetFillColor(stop.Color);
        if (stop.Alpha < 1)
        {
            canvas.SetFillAlpha(stop.Alpha);
        }

        PdfRectangle area = CurrentArea();
        canvas.Rectangle(area.Left, area.Bottom, area.Right - area.Left, area.Top - area.Bottom);
        canvas.Fill();
        canvas.RestoreState();
    }

    /// <summary>
    /// Paints a shading over the current clip (<c>sh</c>): one constant opacity when every stop has the same alpha, else a luminosity
    /// soft mask drawn with a grey shading of the same geometry whose stops are the alphas.
    /// </summary>
    private void PaintShaded(PdfCanvas canvas, List<(double Offset, PdfColor Color, double Alpha)> stops, Func<IReadOnlyList<PdfGradientStop>, PdfShading> create)
    {
        double alpha = stops[0].Alpha;
        bool uniform = stops.TrueForAll(stop => stop.Alpha == alpha);
        if (uniform && !(alpha > 0))
        {
            return;
        }

        PdfShading color = create([.. stops.Select(static stop => new PdfGradientStop(stop.Offset, stop.Color))]);
        PdfSoftMask? mask = null;
        if (!uniform)
        {
            PdfShading opacity = create([.. stops.Select(static stop => new PdfGradientStop(stop.Offset, PdfColor.FromGray((float)stop.Alpha)))]);
            PdfFormXObject group = _document.CreateFormXObject(CurrentArea());
            group.CreateTransparencyGroup().ColorSpace = PdfDeviceGrayColorSpace.Instance;
            using (PdfCanvas maskCanvas = group.CreateCanvas())
            {
                maskCanvas.PaintShading(opacity);
            }

            mask = _document.CreateSoftMask(PdfSoftMaskType.Luminosity, group);
        }

        canvas.SaveState();
        if (mask is not null)
        {
            canvas.SetSoftMask(mask);
        }
        else if (alpha < 1)
        {
            canvas.SetFillAlpha(alpha);
        }

        canvas.PaintShading(color);
        canvas.RestoreState();
    }

    /// <summary>Draws a sweep gradient as wedges of <see cref="SweepStep"/> degrees around its centre, each in its interpolated color.</summary>
    private void PaintSweep(PdfCanvas canvas, ColrSweepGradientPaint paint)
    {
        List<(double Offset, PdfColor Color, double Alpha)> stops = Stops(paint.Line);
        if (stops.Count == 0)
        {
            return;
        }

        Approximated = true;
        double radius = 1;
        foreach (PathPoint corner in Corners(CurrentArea()))
        {
            radius = Math.Max(radius, 2 * Distance(corner, paint.Center));
        }

        double span = paint.EndAngle - paint.StartAngle;
        for (double angle = 0; angle < 360; angle += SweepStep)
        {
            double middle = angle + (SweepStep / 2);
            double t = span == 0 ? (middle < paint.StartAngle ? 0 : 1) : (middle - paint.StartAngle) / span;
            (PdfColor color, double alpha) = Sample(stops, paint.Line.Extend, t);
            if (!(alpha > 0))
            {
                continue;
            }

            canvas.SaveState();
            canvas.SetFillColor(color);
            if (alpha < 1)
            {
                canvas.SetFillAlpha(alpha);
            }

            // A hair of overlap so neighbouring wedges leave no seam.
            (double sin0, double cos0) = Math.SinCos((angle - 0.1) * Math.PI / 180);
            (double sin1, double cos1) = Math.SinCos((angle + SweepStep + 0.1) * Math.PI / 180);
            canvas.MoveTo(paint.Center.X, paint.Center.Y);
            canvas.LineTo(paint.Center.X + (radius * cos0), paint.Center.Y + (radius * sin0));
            canvas.LineTo(paint.Center.X + (radius * cos1), paint.Center.Y + (radius * sin1));
            canvas.ClosePath();
            canvas.Fill();
            canvas.RestoreState();
        }
    }

    /// <summary>The color and alpha of a color line at <paramref name="t"/>, after its extend mode.</summary>
    private static (PdfColor Color, double Alpha) Sample(List<(double Offset, PdfColor Color, double Alpha)> stops, int extend, double t)
    {
        double first = stops[0].Offset, last = stops[^1].Offset, span = last - first;
        if (span > 0 && extend is 1 or 2)
        {
            double local = (t - first) / span;
            double whole = Math.Floor(local);
            double fraction = local - whole;
            if (extend == 2 && ((long)whole & 1) != 0)
            {
                fraction = 1 - fraction;
            }

            t = first + (fraction * span);
        }

        if (t <= first)
        {
            return (stops[0].Color, stops[0].Alpha);
        }

        for (int index = 1; index < stops.Count; index++)
        {
            if (t <= stops[index].Offset)
            {
                (double offset0, PdfColor color0, double alpha0) = stops[index - 1];
                (double offset1, PdfColor color1, double alpha1) = stops[index];
                double mix = offset1 > offset0 ? (t - offset0) / (offset1 - offset0) : 1;
                var components = new float[color0.Components.Length];
                for (int component = 0; component < components.Length; component++)
                {
                    components[component] = (float)(color0.Components[component] + ((color1.Components[component] - color0.Components[component]) * mix));
                }

                return (new PdfColor(color0.ColorSpace, components), alpha0 + ((alpha1 - alpha0) * mix));
            }
        }

        return (stops[^1].Color, stops[^1].Alpha);
    }

    private void PaintComposite(PdfCanvas canvas, ColrCompositePaint paint)
    {
        switch (paint.Mode)
        {
            case 0:
                return;
            case 1:
                Paint(canvas, paint.Source);
                return;
            case 2:
                Paint(canvas, paint.Backdrop);
                return;
            case 3:
                Paint(canvas, paint.Backdrop);
                Paint(canvas, paint.Source);
                return;
            case 4:
                Paint(canvas, paint.Source);
                Paint(canvas, paint.Backdrop);
                return;
        }

        if (paint.Mode >= Blends.Length || Blends[paint.Mode] is not { } blend)
        {
            Approximated = true;
            Paint(canvas, paint.Backdrop);
            Paint(canvas, paint.Source);
            return;
        }

        // The source blends with the backdrop only: both are drawn in an isolated group, which then composites normally.
        PdfFormXObject group = _document.CreateFormXObject(CurrentArea());
        group.CreateTransparencyGroup().IsIsolated = true;
        using (PdfCanvas inner = group.CreateCanvas())
        {
            Paint(inner, paint.Backdrop);
            inner.SaveState();
            inner.SetBlendMode(blend);
            Paint(inner, paint.Source);
            inner.RestoreState();
        }

        canvas.DrawForm(group);
    }
}
