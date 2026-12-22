using C = XRay.Cgm.Internal.ElementCode;

namespace XRay.Cgm.Internal;

internal sealed partial class Interpreter
{
    private const double FullTurn = 2 * Math.PI;
    private const int MaxSplineOrder = 32;

    private void Primitive(int code, ParameterReader p)
    {
        if (_picture is null && _segments.Count == 0)
        {
            throw new ParameterException("It is outside a picture.");
        }

        switch (code)
        {
            case C.Polyline:
                Line(Open(p.Points(_token)));
                break;
            case C.DisjointPolyline:
                var disjoint = new PathData();
                var points = p.Points(_token);
                for (var i = 0; i + 1 < points.Count; i += 2)
                {
                    disjoint.MoveTo(points[i]);
                    disjoint.LineTo(points[i + 1]);
                }

                Line(disjoint);
                break;
            case C.Polymarker: Markers(p.Points(_token)); break;
            case C.Text or C.RestrictedText or C.AppendText: TextElement(code, p); break;
            case C.Polygon:
                var polygon = new PathData();
                polygon.Polyline(p.Points(_token), close: true);
                Area(polygon);
                break;
            case C.PolygonSet: PolygonSet(p); break;
            case C.CellArray: CellArray(p); break;
            case C.Rectangle:
                var (a, b) = (p.Point(), p.Point());
                var rectangle = new PathData();
                rectangle.Polyline([a, new Pt(b.X, a.Y), b, new Pt(a.X, b.Y)], close: true);
                Area(rectangle);
                break;
            case C.Circle:
                var centre = p.Point();
                var radius = Math.Abs(p.Vdc());
                Area(Conic(centre, new Pt(radius, 0), new Pt(0, radius), 0, FullTurn, closed: true));
                break;
            case C.CircularArc3Point: Line(ThreePointArc(p.Point(), p.Point(), p.Point(), out _)); break;
            case C.CircularArc3PointClose:
                var arc = ThreePointArc(p.Point(), p.Point(), p.Point(), out var arcCentre);
                Area(CloseArc(arc, arcCentre, p.Enum(EnumWords.ArcClose)));
                break;
            case C.CircularArcCentre: Line(CentreArc(p, reversed: false, out _)); break;
            case C.CircularArcCentreReversed: Line(CentreArc(p, reversed: true, out _)); break;
            case C.CircularArcCentreClose:
                var pie = CentreArc(p, reversed: false, out var pieCentre);
                Area(CloseArc(pie, pieCentre, p.Enum(EnumWords.ArcClose)));
                break;
            case C.Ellipse:
                var middle = p.Point();
                Area(Conic(middle, p.Point() - middle, p.Point() - middle, 0, FullTurn, closed: true));
                break;
            case C.EllipticalArc: Line(EllipticalArc(p, out _)); break;
            case C.EllipticalArcClose:
                var slice = EllipticalArc(p, out var sliceCentre);
                Area(CloseArc(slice, sliceCentre, p.Enum(EnumWords.ArcClose)));
                break;
            case C.ConnectingEdge: _connectingEdge = true; break;
            case C.HyperbolicArc: Line(Hyperbola(p)); break;
            case C.ParabolicArc:
                var (corner, start, end) = (p.Point(), p.Point(), p.Point());
                var parabola = new PathData();
                parabola.MoveTo(start);
                parabola.CubicTo(start + ((corner - start) * (2.0 / 3)), end + ((corner - end) * (2.0 / 3)), end);
                Line(parabola);
                break;
            case C.NonUniformBSpline: Line(Spline(p, rational: false)); break;
            case C.NonUniformRationalBSpline: Line(Spline(p, rational: true)); break;
            case C.Polybezier: Line(Bezier(p)); break;
            case C.BitonalTile or C.Tile: Tile(code, p); break;
            case C.GeneralizedDrawingPrimitive: Warn($"Generalized drawing primitive {p.Integer()} is not supported."); break;
            case C.Polysymbol: Warn("Symbols of an external symbol library are not drawn."); break;
        }
    }

    private void Emit(DisplayItem item, List<DisplayItem>? into = null)
    {
        if (++_itemCount > _options.MaxItems)
        {
            throw new CgmFormatException("The metafile draws more items than CgmLoadOptions.MaxItems allows.");
        }

        into ??= _sinks.TryPeek(out var sink) ? sink : null;
        into?.Add(item);
    }

    private static PathData Open(List<Pt> points)
    {
        var path = new PathData();
        path.Polyline(points, close: false);
        return path;
    }

    private static PathData Conic(Pt centre, Pt a, Pt b, double t0, double sweep, bool closed)
    {
        var path = new PathData();
        path.MoveTo(centre + (a * Math.Cos(t0)) + (b * Math.Sin(t0)));
        path.Arc(centre, a, b, t0, sweep);
        if (closed)
        {
            path.Close();
        }

        return path;
    }

    private static PathData CloseArc(PathData arc, Pt centre, int type)
    {
        if (type == 0)
        {
            arc.LineTo(centre);
        }

        arc.Close();
        return arc;
    }

    private static PathData CentreArc(ParameterReader p, bool reversed, out Pt centre)
    {
        centre = p.Point();
        var (from, to) = (p.Point(), p.Point());
        var radius = Math.Abs(p.Vdc());
        if (from == default || to == default)
        {
            throw new ParameterException("An arc has a zero vector for its start or its end.");
        }

        var start = Math.Atan2(from.Y, from.X);
        var sweep = Positive(Math.Atan2(to.Y, to.X) - start);
        return Conic(centre, new Pt(radius, 0), new Pt(0, radius), start, reversed ? Positive(-sweep) * -1 : sweep, closed: false);
    }

    // The arc runs from the first conjugate radius towards the second one.
    private static PathData EllipticalArc(ParameterReader p, out Pt centre)
    {
        centre = p.Point();
        var a = p.Point() - centre;
        var b = p.Point() - centre;
        var (from, to) = (p.Point(), p.Point());
        var determinant = Pt.Cross(a, b);
        if (determinant == 0 || from == default || to == default)
        {
            throw new ParameterException("An elliptical arc has no area or a zero vector for its start or its end.");
        }

        var start = Angle(from);
        return Conic(centre, a, b, start, Positive(Angle(to) - start), closed: false);

        double Angle(Pt v) => Math.Atan2(Pt.Cross(a, v) / determinant, Pt.Cross(v, b) / determinant);
    }

    /// <summary>An angle as (0, 2 pi]: rays that coincide make a full turn.</summary>
    private static double Positive(double angle)
    {
        angle %= FullTurn;
        if (angle < 0)
        {
            angle += FullTurn;
        }

        return angle is < 1e-9 or > FullTurn - 1e-9 ? FullTurn : angle;
    }

    private static PathData ThreePointArc(Pt start, Pt via, Pt end, out Pt centre)
    {
        var path = new PathData();
        var (u, v) = (via - start, end - start);
        var cross = 2 * Pt.Cross(u, v);
        if (Math.Abs(cross) <= 1e-9 * u.Length * v.Length)
        {
            // Collinear points are a line; when the ends coincide they are a circle whose diameter is given.
            if (start == end && via != start)
            {
                centre = (start + via) * 0.5;
                var r = start - centre;
                return Conic(centre, r, new Pt(-r.Y, r.X), 0, FullTurn, closed: false);
            }

            centre = (start + end) * 0.5;
            path.MoveTo(start);
            path.LineTo(via);
            path.LineTo(end);
            return path;
        }

        var (uu, vv) = (Pt.Dot(u, u), Pt.Dot(v, v));
        centre = start + new Pt(((v.Y * uu) - (u.Y * vv)) / cross, ((u.X * vv) - (v.X * uu)) / cross);
        var radius = (start - centre).Length;
        var from = Math.Atan2(start.Y - centre.Y, start.X - centre.X);
        var sweep = Positive(Math.Atan2(end.Y - centre.Y, end.X - centre.X) - from);
        if (cross < 0)
        {
            sweep -= FullTurn;
        }

        return Conic(centre, new Pt(radius, 0), new Pt(0, radius), from, sweep, closed: false);
    }

    // p = c + a cosh t + b sinh t, where a is the transverse radius and b the conjugate one.
    private static PathData Hyperbola(ParameterReader p)
    {
        var centre = p.Point();
        var a = p.Point() - centre;
        var b = p.Point() - centre;
        var (from, to) = (Parameter(p.Point()), Parameter(p.Point()));
        var path = new PathData();
        path.MoveTo(At(from));
        const int Steps = 16;
        var step = (to - from) / Steps;
        for (var i = 0; i < Steps; i++)
        {
            var (t0, t1) = (from + (i * step), from + ((i + 1) * step));
            path.CubicTo(At(t0) + (Tangent(t0) * (step / 3)), At(t1) - (Tangent(t1) * (step / 3)), At(t1));
        }

        return path;

        double Parameter(Pt v)
        {
            var determinant = Pt.Cross(a, b);
            var (alpha, beta) = (Pt.Cross(v, b) / determinant, Pt.Cross(a, v) / determinant);
            var ratio = beta / alpha;
            return double.IsFinite(ratio) && Math.Abs(ratio) < 1 ? Math.Atanh(ratio) : throw new ParameterException("A hyperbolic arc has a start or an end that does not meet it.");
        }

        Pt At(double t) => centre + (a * Math.Cosh(t)) + (b * Math.Sinh(t));
        Pt Tangent(double t) => (a * Math.Sinh(t)) + (b * Math.Cosh(t));
    }

    private PathData Spline(ParameterReader p, bool rational)
    {
        var order = p.Integer();
        var count = p.Integer();
        if (order is < 1 or > MaxSplineOrder || count < order)
        {
            throw new ParameterException("A B-spline has an invalid order or too few control points.");
        }

        var points = new List<Pt>();
        for (var i = 0; i < count; i++)
        {
            points.Add(p.NextPoint(points));
        }

        var knots = new double[count + order];
        for (var i = 0; i < knots.Length; i++)
        {
            knots[i] = p.Real();
            if (i > 0 && knots[i] < knots[i - 1])
            {
                throw new ParameterException("The knots of a B-spline are not in increasing order.");
            }
        }

        var (from, to) = (p.Real(), p.Real());
        var weights = new double[count];
        for (var i = 0; i < count; i++)
        {
            weights[i] = rational ? p.Real() : 1;
        }

        from = Math.Clamp(from, knots[order - 1], knots[count]);
        to = Math.Clamp(to, knots[order - 1], knots[count]);
        var path = new PathData();
        if (order == 1 || to <= from)
        {
            return Open(points);
        }

        const int Samples = 12;
        var work = new (Pt P, double W)[order];
        path.MoveTo(At(order - 1, from));
        for (var span = order - 1; span < count; span++)
        {
            _token.ThrowIfCancellationRequested();
            var (low, high) = (Math.Max(from, knots[span]), Math.Min(to, knots[span + 1]));
            if (high <= low)
            {
                continue;
            }

            for (var i = 1; i <= (order == 2 ? 1 : Samples); i++)
            {
                path.LineTo(At(span, low + ((high - low) * i / (order == 2 ? 1 : Samples))));
            }
        }

        return path;

        // De Boor's algorithm in homogeneous coordinates.
        Pt At(int span, double t)
        {
            while (span < count - 1 && knots[span + 1] <= t && knots[span + 1] <= from)
            {
                span++;
            }

            var degree = order - 1;
            for (var j = 0; j <= degree; j++)
            {
                var k = span - degree + j;
                work[j] = (points[k] * weights[k], weights[k]);
            }

            for (var r = 1; r <= degree; r++)
            {
                for (var j = degree; j >= r; j--)
                {
                    var left = knots[span - degree + j];
                    var width = knots[span + 1 + j - r] - left;
                    var alpha = width > 0 ? (t - left) / width : 0;
                    work[j] = ((work[j - 1].P * (1 - alpha)) + (work[j].P * alpha), (work[j - 1].W * (1 - alpha)) + (work[j].W * alpha));
                }
            }

            var (point, weight) = work[degree];
            var result = weight != 0 ? point * (1 / weight) : point;
            return result.IsFinite ? result : throw new ParameterException("A B-spline has weights that cancel out.");
        }
    }

    private PathData Bezier(ParameterReader p)
    {
        var continuous = p.Index() == 2;
        var points = p.Points(_token);
        var path = new PathData();
        if (continuous)
        {
            for (var i = 0; i + 3 < points.Count; i += 3)
            {
                if (i == 0)
                {
                    path.MoveTo(points[0]);
                }

                path.CubicTo(points[i + 1], points[i + 2], points[i + 3]);
            }

            return path;
        }

        for (var i = 0; i + 3 < points.Count; i += 4)
        {
            if (i == 0 || points[i] != path.Current)
            {
                path.MoveTo(points[i]);
            }

            path.CubicTo(points[i + 1], points[i + 2], points[i + 3]);
        }

        return path;
    }

    private void PolygonSet(ParameterReader p)
    {
        var fill = new PathData();
        var edges = new PathData();
        var points = new List<Pt>();
        var start = 0;
        var edgeOpen = false;
        while (p.HasMore)
        {
            if ((points.Count & 0xFFF) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            var point = p.NextPoint(points);
            var flag = p.Enum(EnumWords.EdgeFlag);
            points.Add(point);
            if (points.Count - 1 == start)
            {
                fill.MoveTo(point);
                edgeOpen = false;
            }
            else
            {
                fill.LineTo(point);
                if (edgeOpen)
                {
                    edges.LineTo(point);
                }
            }

            // The flag is about the edge that leaves this vertex.
            var visible = (flag & 1) != 0;
            if (visible && !edgeOpen)
            {
                edges.MoveTo(point);
            }

            edgeOpen = visible;
            if (flag >= 2)
            {
                fill.Close();
                if (visible)
                {
                    edges.LineTo(points[start]);
                }

                start = points.Count;
            }
        }

        if (start < points.Count)
        {
            fill.Close();
        }

        Area(fill, edges);
    }

    /// <summary>A line primitive: stroked, or part of the figure, compound line, text path or protection region being defined.</summary>
    private void Line(PathData path)
    {
        if (path.IsEmpty)
        {
            return;
        }

        if (_compoundLine is not null)
        {
            _compoundLine.Append(path, connect: true);
        }
        else if (_compoundTextPath is not null)
        {
            _compoundTextPath.Append(path, connect: true);
        }
        else
        {
            EmitLine(path);
        }
    }

    private void EmitLine(PathData path)
    {
        if (path.IsEmpty)
        {
            return;
        }

        if (_figure is not null)
        {
            _figure.Append(path, connect: _figureContinues);
            _figureEdges!.Append(path, connect: _figureContinues && (_connectingEdge || path.Segments[0].P1 == _figureEdges.Current));
            _figureContinues = true;
            _connectingEdge = false;
            return;
        }

        if (_protection is not null)
        {
            _protection.Append(path, connect: false);
            return;
        }

        var cap = _state.LineCap;
        if (cap < 3 && path.Segments.All(s => s.Kind is SegmentKind.Move or SegmentKind.Line && s.P1 == path.Segments[0].P1))
        {
            cap = 3; // a line of no length is a dot, which SVG draws only with a cap
        }

        var bundle = _tables.LineBundles.GetValueOrDefault(_state.LineBundle);
        var stroke = Stroke(
            Choose(Asf.LineType, _state.LineType, bundle?.Type),
            Choose(Asf.LineWidth, _state.LineWidth, bundle?.Width),
            _tables.LineWidthMode,
            Choose(Asf.LineColour, _state.LineColour, bundle?.Colour),
            cap,
            _state.DashCap,
            _state.LineJoin,
            _state.LineOffset);
        Emit(new ShapeItem(path) { Stroke = stroke, Clip = Clip, Opacity = _state.Opacity });
    }

    /// <summary>A filled area with the edges to draw over it; without <paramref name="edges"/> they are its whole boundary.</summary>
    private void Area(PathData path, PathData? edges = null)
    {
        if (path.IsEmpty)
        {
            return;
        }

        if (_figure is not null)
        {
            _figure.Append(path, connect: false);
            _figureEdges!.Append(edges ?? path, connect: false);
            _figureContinues = false;
            return;
        }

        if (_protection is not null)
        {
            _protection.Append(path, connect: false);
            return;
        }

        EmitArea(path, edges ?? path);
    }

    private void EndFigure()
    {
        if (_figure is not { } figure || _figureEdges is not { } edges)
        {
            return;
        }

        _figure = null;
        _figureEdges = null;
        if (_connectingEdge && !edges.IsEmpty)
        {
            edges.Close();
        }

        if (!figure.IsEmpty)
        {
            EmitArea(figure, edges);
        }
    }

    private void EmitArea(PathData path, PathData edges)
    {
        var fill = _tables.FillBundles.GetValueOrDefault(_state.FillBundle);
        var style = Choose(Asf.InteriorStyle, _state.InteriorStyle, fill?.Style);
        var colour = Resolve(Choose(Asf.FillColour, _state.FillColour, fill?.Colour), Rgba.Black);
        var bundle = _tables.EdgeBundles.GetValueOrDefault(_state.EdgeBundle);
        var edge = _state.EdgeVisible && !edges.IsEmpty
            ? Stroke(
                Choose(Asf.EdgeType, _state.EdgeType, bundle?.Type),
                Choose(Asf.EdgeWidth, _state.EdgeWidth, bundle?.Width),
                _tables.EdgeWidthMode,
                Choose(Asf.EdgeColour, _state.EdgeColour, bundle?.Colour),
                _state.EdgeCap,
                _state.EdgeDashCap,
                _state.EdgeJoin,
                _state.EdgeOffset)
            : null;

        // A hollow area is its boundary in the fill colour, which an edge then covers.
        if (style == 0)
        {
            if (edge is null || !ReferenceEquals(path, edges) || edge.Dashes.Length > 0)
            {
                Emit(new ShapeItem(path) { Stroke = new StrokeStyle(colour, 0), Clip = Clip, Opacity = _state.Opacity });
            }
        }

        var paint = Interior(style, colour, fill);
        if (paint is null && edge is null)
        {
            return;
        }

        if (ReferenceEquals(path, edges) || paint is null || edge is null)
        {
            Emit(new ShapeItem(paint is null ? edges : path) { Fill = paint, Stroke = edge, Clip = Clip, Opacity = _state.Opacity });
            return;
        }

        Emit(new ShapeItem(path) { Fill = paint, Clip = Clip, Opacity = _state.Opacity });
        Emit(new ShapeItem(edges) { Stroke = edge, Clip = Clip, Opacity = _state.Opacity });
    }

    private void Markers(List<Pt> points)
    {
        var bundle = _tables.MarkerBundles.GetValueOrDefault(_state.MarkerBundle);
        var type = Choose(Asf.MarkerType, _state.MarkerType, bundle?.Type);
        var colour = Resolve(Choose(Asf.MarkerColour, _state.MarkerColour, bundle?.Colour), Rgba.Black);
        var size = Length(Choose(Asf.MarkerSize, _state.MarkerSize, bundle?.Size), _tables.MarkerSizeMode, 0.01, 2.5);
        var h = size / 2;
        var path = new PathData();
        foreach (var p in points)
        {
            switch (type)
            {
                case 1:
                    var dot = Math.Max(size * 0.05, LongestSide * 0.0007);
                    path.Append(Conic(p, new Pt(dot, 0), new Pt(0, dot), 0, FullTurn, closed: true), connect: false);
                    break;
                case 2:
                    Stroke(p, h, 0);
                    Stroke(p, 0, h);
                    break;
                case 4:
                    path.Append(Conic(p, new Pt(h, 0), new Pt(0, h), 0, FullTurn, closed: true), connect: false);
                    break;
                case 5:
                    Stroke(p, h, h);
                    Stroke(p, h, -h);
                    break;
                default:
                    Stroke(p, h, 0);
                    Stroke(p, 0, h);
                    Stroke(p, h * 0.7071, h * 0.7071);
                    Stroke(p, h * 0.7071, -h * 0.7071);
                    break;
            }
        }

        if (!path.IsEmpty)
        {
            Emit(new ShapeItem(path)
            {
                Fill = type == 1 ? new SolidPaint(colour) : null,
                Stroke = type == 1 ? null : new StrokeStyle(colour, 0),
                Clip = Clip,
                Opacity = _state.Opacity,
            });
        }

        void Stroke(Pt centre, double dx, double dy)
        {
            path.MoveTo(centre - new Pt(dx, dy));
            path.LineTo(centre + new Pt(dx, dy));
        }
    }

    private void CellArray(ParameterReader p)
    {
        var (corner, opposite, third) = (p.Point(), p.Point(), p.Point());
        var (nx, ny) = (p.Integer(), p.Integer());
        CheckCells(nx, ny, bytesPerCell: 4);
        Spend((long)nx * ny * 4);
        var image = new CellImage(nx, ny);
        p.Cells((i, c) => image.Set(i, CellColour(c)), nx, ny, p.LocalColourPrecision(), hasRepresentationMode: true, _token);
        var small = nx * ny <= 1024;
        Emit(new ImageItem
        {
            Origin = corner,
            U = third - corner,
            V = opposite - third,
            Data = small ? [] : Png.Rgba(image, _token),
            Cells = small ? image : null,
            MediaType = Png.MediaType,
            IsCells = true,
            Clip = Clip,
            Opacity = _state.Opacity,
        });
    }

    private Rgba CellColour(ColourSpec c) => _state.TransparentCell is { } none && none == c ? default : Resolve(c, Rgba.Black);

    // A few bytes can declare an array of any size, so the cells of a whole metafile are limited too, not only those of one array.
    private void Spend(long bytes)
    {
        _cellBytes += bytes;
        if (_cellBytes > 10L * _options.MaxCells)
        {
            throw new CgmFormatException("The cell arrays and tiles of the metafile have more cells than CgmLoadOptions.MaxCells allows.");
        }
    }

    private long _cellBytes;

    private (Pt A, Pt B) Extent => _tables is { Extent1: { } a, Extent2: { } b }
        ? (a, b)
        : _format.RealIsVdc ? (default, new Pt(1, 1)) : (default, new Pt(32767, 32767));

    /// <summary>The defaults of lengths in VDC follow from the default extent, whatever extent the picture then sets.</summary>
    private double DefaultLongestSide => _format.RealIsVdc ? 1 : 32767;

    private double LongestSide
    {
        get
        {
            var (a, b) = Extent;
            return Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        }
    }

    private ClipState? Clip
    {
        get
        {
            if (_clipValid)
            {
                return _clip;
            }

            var regions = new List<(PathData, bool)>();
            foreach (var (index, indicator) in _state.Protection)
            {
                if (indicator is 2 or 3 && _regions.TryGetValue(index, out var region))
                {
                    regions.Add((region, indicator == 3));
                }
            }

            // The default rectangle is the VDC extent, which the edge of the SVG clips to anyway.
            var rectangle = _state.ClipOn ? _state.ClipRectangle : null;
            var (a, b) = Extent;
            if (rectangle is { } r && Covers(r.A, r.B, a, b))
            {
                rectangle = null;
            }

            _clip = rectangle is null && regions.Count == 0 ? null : new ClipState { Rectangle = rectangle, Regions = regions };
            _clipValid = true;
            return _clip;
        }
    }

    private static bool Covers(Pt a, Pt b, Pt c, Pt d) =>
        Math.Min(a.X, b.X) <= Math.Min(c.X, d.X) && Math.Max(a.X, b.X) >= Math.Max(c.X, d.X)
        && Math.Min(a.Y, b.Y) <= Math.Min(c.Y, d.Y) && Math.Max(a.Y, b.Y) >= Math.Max(c.Y, d.Y);

    private T Choose<T>(int flag, T individual, T? bundled)
        where T : struct => _state.Bundled[flag] && bundled is { } value ? value : individual;

    private T? Choose<T>(int flag, T? individual, T? bundled)
        where T : struct => _state.Bundled[flag] ? bundled ?? individual : individual;

    private Rgba Resolve(ColourSpec? colour, Rgba fallback)
    {
        if (colour is not { } c)
        {
            // Colour index 1 is the default of every colour attribute when colours are indexed.
            return !_format.DirectColour && _tables.Colours.TryGetValue(1, out var foreground) ? foreground : fallback;
        }

        if (!c.Indexed)
        {
            return _metafile.Colours.Convert(c);
        }

        return _tables.Colours.TryGetValue(c.Index, out var found) ? found : c.Index == 0 ? _tables.Background ?? Rgba.White : Rgba.Black;
    }

    /// <summary>A size in VDC. The defaults are the fraction of the longest side and the millimetres that the standard gives for them.</summary>
    private double Length(SizeValue? size, SizeMode defaultMode, double nominal, double millimetres)
    {
        var (value, mode) = size is { } s ? (Math.Abs(s.Value), s.Mode) : defaultMode switch
        {
            SizeMode.Absolute => (DefaultLongestSide * nominal, SizeMode.Absolute),
            SizeMode.Fractional => (nominal, SizeMode.Fractional),
            SizeMode.Millimetres => (millimetres, SizeMode.Millimetres),
            _ => (1, SizeMode.Scaled),
        };
        return mode == SizeMode.Scaled ? value * LongestSide * nominal : ToVdc(value, mode);
    }

    private double ToVdc(double value, SizeMode mode)
    {
        var (a, b) = Extent;
        return mode switch
        {
            SizeMode.Scaled => value * LongestSide / 1000,
            SizeMode.Fractional => value * Math.Abs(b.X - a.X),
            SizeMode.Millimetres => _tables.Metric && _tables.MetricScale > 0 ? value / _tables.MetricScale : value * LongestSide / 350,
            _ => value,
        };
    }

    // Dashes and gaps in line widths. Types 2 to 5 are the standard's, 9 to 15 registered; 6 to 8 are arrows, drawn without their heads.
    private static readonly Dictionary<int, double[]> Dashes = new()
    {
        [2] = [6, 2],
        [3] = [1, 1.2],
        [4] = [6, 1.25, 0.85, 1.25],
        [5] = [6, 1.25, 0.85, 1.25, 0.85, 1.25],
        [9] = [2, 3],
        [10] = [10, 3, 3, 3],
        [11] = [15, 5, 3, 5],
        [12] = [6, 4],
        [13] = [15, 5, 3, 5, 3, 5],
        [14] = [10, 2, 2, 2],
        [15] = [15, 2, 2, 2],
    };

    private double[] DashesOf(int type, double width)
    {
        if (_tables.LineTypes.TryGetValue(type, out var definition))
        {
            double total = definition.Elements.Sum(e => (long)e);
            var cycle = definition.Cycle.Mode == SizeMode.Scaled ? total * Math.Max(width, LongestSide / 1000) : ToVdc(Math.Abs(definition.Cycle.Value), definition.Cycle.Mode);
            return definition.Elements.Length < 2 || total <= 0 || cycle <= 0 ? [] : [.. definition.Elements.Select(e => e * cycle / total)];
        }

        if (!Dashes.TryGetValue(type, out var dashes))
        {
            return [];
        }

        var unit = Math.Max(width, LongestSide * 0.002);
        return [.. dashes.Select(d => d * unit)];
    }

    private StrokeStyle Stroke(int type, SizeValue? width, SizeMode mode, ColourSpec? colour, int cap, int dashCap, int join, double offset)
    {
        var w = Length(width, mode, 0.001, 0.35);
        var dashes = DashesOf(type, w);
        var style = cap switch { 3 => LineCapStyle.Round, 4 or 5 => LineCapStyle.Square, _ => LineCapStyle.Butt };
        if (dashes.Length > 0)
        {
            // SVG has one cap for the ends of a line and those of its dashes; a dash of length 0 is a dot, which needs a round one.
            style = dashes.Where((d, i) => (i & 1) == 0 && d == 0).Any() ? LineCapStyle.Round
                : dashCap switch { 2 => LineCapStyle.Butt, 3 => LineCapStyle.Round, 4 => LineCapStyle.Square, _ => style };
        }

        return new StrokeStyle(Resolve(colour, Rgba.Black), w)
        {
            Cap = style,
            Join = join switch { 3 => LineJoinStyle.Round, 4 => LineJoinStyle.Bevel, _ => LineJoinStyle.Mitre },
            MitreLimit = join == 2 ? _state.MitreLimit : null,
            Dashes = dashes,
            DashOffset = offset * dashes.Sum(),
            Gaps = Auxiliary,
        };
    }

    /// <summary>With transparency off, gaps in lines and hatches are painted in the auxiliary colour.</summary>
    private Rgba? Auxiliary => _state.Transparent ? null : Resolve(_state.AuxiliaryColour ?? ColourSpec.FromIndex(0), Rgba.White);

    private Paint? Interior(int style, Rgba colour, FillBundle? bundle)
    {
        switch (style)
        {
            case 1: return new SolidPaint(colour);
            case 2: return Pattern(Choose(Asf.PatternIndex, _state.PatternIndex, bundle?.Pattern), colour);
            case 3: return Hatch(Choose(Asf.HatchIndex, _state.HatchIndex, bundle?.Hatch), colour);
            case 5: return GeometricPattern(Choose(Asf.PatternIndex, _state.PatternIndex, bundle?.Pattern), colour);
            case 6: return Gradient(colour);
            default: return null;
        }
    }

    private Pt FillReference
    {
        get
        {
            var (a, b) = Extent;
            return _state.FillReference ?? new Pt(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        }
    }

    private (Pt Height, Pt Width) PatternBox()
    {
        if (_state.PatternSize is { } size)
        {
            var height = new Pt(Signed(size[0]), Signed(size[1]));
            var width = new Pt(Signed(size[2]), Signed(size[3]));
            if (Math.Abs(Pt.Cross(height, width)) > 0)
            {
                return (height, width);
            }
        }

        var (a, b) = Extent;
        return (new Pt(0, Math.Abs(b.Y - a.Y)), new Pt(Math.Abs(b.X - a.X), 0));

        double Signed(SizeValue s) => ToVdc(s.Value, s.Mode);
    }

    private Paint Pattern(int index, Rgba colour)
    {
        if (!_tables.Patterns.TryGetValue(index, out var pattern))
        {
            return new SolidPaint(colour);
        }

        Spend(pattern.Cells.Length * 4L);
        var image = new CellImage(pattern.Nx, pattern.Ny);
        for (var i = 0; i < pattern.Cells.Length; i++)
        {
            image.Set(i, CellColour(pattern.Cells[i]));
        }

        var (height, width) = PatternBox();
        return new PatternPaint(image, FillReference, height, width);
    }

    private Paint GeometricPattern(int index, Rgba colour)
    {
        if (!_tables.GeometricPatterns.TryGetValue(index, out var pattern) || !_metafile.Segments.TryGetValue(pattern.Segment, out var segment)
            || _segments.Contains(segment) || pattern.Corner1.X == pattern.Corner2.X || pattern.Corner1.Y == pattern.Corner2.Y)
        {
            return new SolidPaint(colour);
        }

        var (height, width) = PatternBox();
        return new PicturePatternPaint(segment, pattern.Corner1, pattern.Corner2, FillReference, height, width);
    }

    private Paint Gradient(Rgba colour)
    {
        if (_state.Interpolation is not { } i || i.Colours.Length < 2 || i.Style is < 1 or > 3)
        {
            return new SolidPaint(colour);
        }

        var first = Scaled(i.Geometry[0]);
        var second = i.Geometry.Length > 1 ? Scaled(i.Geometry[1]) : default;
        if (first.Length <= 0 || (i.Style != 1 && Pt.Cross(first, second) == 0) || (i.Style == 3 && i.Colours.Length < 3) || (i.Style != 3 && i.Stages.Length == 0))
        {
            return new SolidPaint(colour);
        }

        return new GradientPaint(i.Style, FillReference, first, second, i.Stages, [.. i.Colours.Select(c => Resolve(c, Rgba.Black))]);

        Pt Scaled(Pt p) => new(ToVdc(p.X, i.Mode), ToVdc(p.Y, i.Mode));
    }

    private HatchPaint Hatch(int index, Rgba colour)
    {
        var lines = new List<HatchLines>();
        if (_tables.Hatches.TryGetValue(index, out var definition) && definition.Gaps.Length > 0)
        {
            double units = definition.Gaps.Sum(g => (long)g);
            var cycle = definition.Mode == SizeMode.Scaled ? units * LongestSide / 1000 : ToVdc(Math.Abs(definition.DutyCycle), definition.Mode);
            if (units > 0 && cycle > 0)
            {
                var width = cycle / units;
                var offsets = new double[definition.Gaps.Length];
                var dashes = new double[definition.Gaps.Length][];
                double at = 0;
                for (var i = 0; i < offsets.Length; i++)
                {
                    offsets[i] = at;
                    at += definition.Gaps[i] * width;
                    dashes[i] = i < definition.Types.Length ? DashesOf(definition.Types[i], width) : [];
                }

                Add(definition.First);
                if (definition.Cross)
                {
                    Add(definition.Second);
                }

                void Add(Pt direction)
                {
                    if (direction.Length > 0)
                    {
                        lines.Add(new HatchLines(direction.Unit(), cycle, width, offsets, dashes));
                    }
                }
            }
        }

        if (lines.Count == 0)
        {
            foreach (var direction in index switch
                     {
                         2 => (Pt[])[new(0, 1)],
                         3 => [new(1, 1)],
                         4 => [new(1, -1)],
                         5 => [new(1, 0), new(0, 1)],
                         6 => [new(1, 1), new(1, -1)],
                         _ => [new(1, 0)],
                     })
            {
                lines.Add(new HatchLines(direction.Unit(), LongestSide * HatchSpacing, LongestSide * HatchWidth, [0], [[]]));
            }
        }

        return new HatchPaint(colour, Auxiliary, FillReference, lines);
    }

    /// <summary>The distance between the lines of the standard hatch styles and their width, which the standard leaves open, as fractions of the longest side.</summary>
    private const double HatchSpacing = 0.015;
    private const double HatchWidth = 0.001;
}
