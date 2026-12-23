using System.Diagnostics.CodeAnalysis;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// A vector rendering backend that writes one page as an SVG document: paths, clips, glyph outlines, gradients, images and transparency
/// as SVG elements, with what SVG cannot express (other shadings, tiling patterns, knockout groups) rasterized by the
/// <see cref="SoftwareRasterizer"/> for its bounds and embedded as an image.
/// </summary>
/// <remarks>
/// <para>
/// It consumes display lists only, never content-stream operators: replay a list into it (<see cref="DisplayList.Replay(IRenderingBackend)"/>), then call
/// <see cref="Complete"/>; <see cref="PdfPageSvgExtensions"/> does both for a page. Coordinates are written in SVG user units, one per
/// point of the page (72 per inch): the page's default user space mapped with y down and its origin at the crop box's top-left corner
/// (ISO 32000-2 §8.3.2.3, §14.11.2). Elements carry their own transform and effects, so a change of state costs no nested group:
/// fills and clips are written in SVG units, strokes and glyphs under a <c>transform</c>, so a non-uniform transform keeps its
/// elliptical pen (§8.4.3.2).
/// </para>
/// <para>
/// Colours convert to sRGB through <see cref="PdfDocument.GetColorConverter(PdfColorSpace, ColorConversion, PdfDefaultColorSpaces?)"/>
/// (§8.6, §10), quantized to 8 bits as the rasterizer paints them. Overprint and halftones (<see cref="SetDeviceParameters"/>) are
/// ignored: SVG is a composite RGB format (§8.6.7, §10.6.1).
/// </para>
/// <para>
/// One backend writes one page; it is not thread-safe. When it rasterizes anything it records <c>SvgRasterFallback</c>
/// (Information) once, in <see cref="Diagnostics"/> and on the document.
/// </para>
/// </remarks>
[SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The document is borrowed from the caller.")]
public sealed partial class SvgBackend : IRenderingBackend, IDisposable
{
    /// <summary>The diagnostic code recorded when part of the page was rasterized because SVG cannot express it.</summary>
    public const string RasterFallbackCode = "SvgRasterFallback";

    private static readonly Diagnostic RasterFallback = new(
        RasterFallbackCode,
        DiagnosticSeverity.Information,
        "Part of the page that SVG cannot express (a shading other than axial or radial, a tiling pattern, a knockout group or a soft mask with a transfer function; ISO 32000-2 §8.7, §11.4.6, §11.5) was rasterized and embedded as an image.");

    private static readonly string[] BlendNames =
    [
        "normal", "multiply", "screen", "overlay", "darken", "lighten", "color-dodge", "color-burn", "hard-light", "soft-light",
        "difference", "exclusion", "hue", "saturation", "color", "luminosity",
    ];

    private readonly SvgWriter _w;
    private readonly PdfDocument _document;
    private readonly SvgOptions _options;
    private readonly int _p;
    private readonly double _width;
    private readonly double _height;
    private readonly Matrix _rootDevice;
    private readonly List<Diagnostic> _diagnostics = [];

    private State[] _stack = new State[16];
    private int _depth;
    private Matrix _device;
    private Matrix _ctm = Matrix.Identity;
    private Matrix _toDevice;
    private int _clip;
    private Bounds _clipBounds;
    private int _mask;
    private double _strokeAlpha = 1;
    private double _fillAlpha = 1;
    private BlendMode _blend = BlendMode.Normal;
    private int _ids;
    private bool _completed;
    private bool _disposed;

    private PdfColorSpace? _space;
    private PdfDefaultColorSpaces? _defaults;
    private ColorConversion _conversion;
    private PdfColorConverter? _converter;

    /// <summary>
    /// Initializes a new instance of the <see cref="SvgBackend"/> class that writes an SVG document of <paramref name="pageBox"/> (in
    /// default user space, usually the page's crop box) to <paramref name="writer"/>, and writes its root element now.
    /// </summary>
    /// <param name="writer">The output; the backend does not dispose it.</param>
    /// <param name="document">The document of the display lists replayed into the backend, whose colour management converts colours.</param>
    /// <param name="pageBox">The area of default user space the SVG shows; its top-left corner becomes the SVG origin.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <remarks>ISO 32000-2 §8.3.2.3 and §14.11.2. To honour a page's <c>Rotate</c> and <c>UserUnit</c>, use <see cref="PdfPageSvgExtensions"/>.</remarks>
    public SvgBackend(TextWriter writer, PdfDocument document, PdfRectangle pageBox, SvgOptions? options = null)
        : this(writer, document, new Matrix(1, 0, 0, -1, -pageBox.Left, pageBox.Top), pageBox.Width, pageBox.Height, options)
    {
    }

    internal SvgBackend(TextWriter writer, PdfDocument document, in Matrix device, double width, double height, SvgOptions? options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(document);
        _w = new SvgWriter(writer);
        _document = document;
        _options = options ?? new SvgOptions();
        _p = _options.Precision;
        _width = Math.Max(0, width);
        _height = Math.Max(0, height);
        _rootDevice = device;
        _device = device;
        _toDevice = device;
        _clipBounds = new Bounds(0, 0, _width, _height);
        WriteRoot();
    }

    /// <summary>Gets what the backend could not write as vectors (<c>SvgRasterFallback</c>), once each.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>Closes the root element and flushes the output; nothing is written after this.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            return;
        }

        _completed = true;
        _w.Write("</svg>\n");
        _w.Flush();
    }

    /// <summary>Returns the backend's buffers and its rasterizer, completing the document first if <see cref="Complete"/> was not called.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Complete();
        _disposed = true;
        _w.Dispose();
        ReturnClipText();
        _rasterizer?.Dispose();
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.4.2 (<c>q</c>): saves the transform, clip, soft mask and compositing state.</remarks>
    public void SaveState()
    {
        if (_depth == _stack.Length)
        {
            Array.Resize(ref _stack, _depth * 2);
        }

        _stack[_depth++] = Capture();
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.4.2 (<c>Q</c>).</remarks>
    public void RestoreState()
    {
        if (_depth > 0)
        {
            Apply(_stack[--_depth]);
        }
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.3.4 (the CTM): applied to the elements that follow, never as a nested group.</remarks>
    public void SetTransform(in Matrix transform)
    {
        _ctm = transform;
        _toDevice = transform * _device;
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.5.3.3: a <c>&lt;path&gt;</c> with <c>fill-rule</c> nonzero or evenodd (§8.5.3.3.2, §8.5.3.3.3).</remarks>
    public void FillPath(PathView path, FillRule rule, in DisplayColor color)
    {
        if (path.IsEmpty || !TryGetColor(color, out byte r, out byte g, out byte b))
        {
            return;
        }

        _w.Write("<path d=\"");
        WritePathData(path, _toDevice, _p);
        _w.Write("\" fill=\"");
        _w.WriteColor(r, g, b);
        _w.Write('"');
        WriteOpacity(" fill-opacity=\"", _fillAlpha);
        WriteFillRule(rule, "fill-rule");
        WriteEffects();
        _w.Write("/>\n");
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.5.3.2 and §8.4.3: a <c>&lt;path&gt;</c> under the CTM with the line width, cap, join, miter limit and dash pattern.</remarks>
    public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
    {
        if (path.IsEmpty || !TryGetColor(color, out byte r, out byte g, out byte b))
        {
            return;
        }

        if (style.StrokeAdjustment && style.LineWidth > 0 && TryWriteAdjustedStroke(path, style, r, g, b))
        {
            return;
        }

        bool wrapped = BeginWrap();
        _w.Write("<path");
        if (!WriteStrokeGeometry(path, Matrix.Identity, style))
        {
            _w.Write(" d=\"\"/>\n");
            EndWrap(wrapped);
            return;
        }

        _w.Write(" fill=\"none\" stroke=\"");
        _w.WriteColor(r, g, b);
        _w.Write('"');
        WriteOpacity(" stroke-opacity=\"", _strokeAlpha);
        if (!wrapped)
        {
            WriteEffects();
        }

        _w.Write("/>\n");
        EndWrap(wrapped);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §8.5.4: a <c>&lt;clipPath&gt;</c> in SVG units, chained to the current clip through its own <c>clip-path</c> so
    /// that one reference intersects them all; equal clips (same path, rule and parent) are written once.
    /// </remarks>
    public void IntersectClip(PathView path, FillRule rule)
    {
        _clipBounds = _clipBounds.Intersect(DeviceBounds(path, _toDevice));
        _w.BeginCapture();
        WritePathData(path, _toDevice, _p);
        IntersectCapturedClip(rule);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §11.6.4.4 and §11.6.3: <c>fill-opacity</c>/<c>stroke-opacity</c> (or <c>opacity</c>) and
    /// <c>mix-blend-mode</c>, whose sixteen keywords are the PDF blend modes (§11.3.5, Tables 134 and 135).
    /// </remarks>
    public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode)
    {
        _strokeAlpha = double.IsFinite(strokeAlpha) ? Math.Clamp(strokeAlpha, 0, 1) : 1;
        _fillAlpha = double.IsFinite(fillAlpha) ? Math.Clamp(fillAlpha, 0, 1) : 1;
        _blend = (uint)blendMode < (uint)BlendNames.Length ? blendMode : BlendMode.Normal;
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.6.7 and §10.6: ignored, as by any composite device that does not overprint or halftone.</remarks>
    public void SetDeviceParameters(in DisplayDeviceParameters parameters)
    {
    }

    /// <summary>Writes the root element and the page's background.</summary>
    private void WriteRoot()
    {
        _w.Write("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" version=\"1.1\" width=\"");
        _w.Write(_width, _p);
        _w.Write("\" height=\"");
        _w.Write(_height, _p);
        _w.Write("\" viewBox=\"0 0 ");
        _w.Write(_width, _p);
        _w.Write(' ');
        _w.Write(_height, _p);
        _w.Write("\">\n");
        if (!_options.TransparentBackground)
        {
            _w.Write("<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>\n");
        }
    }

    private State Capture() => new(_ctm, _device, _clip, _clipBounds, _mask, _strokeAlpha, _fillAlpha, _blend);

    private void Apply(in State state)
    {
        _ctm = state.Ctm;
        _device = state.Device;
        _toDevice = _ctm * _device;
        _clip = state.Clip;
        _clipBounds = state.ClipBounds;
        _mask = state.Mask;
        _strokeAlpha = state.StrokeAlpha;
        _fillAlpha = state.FillAlpha;
        _blend = state.Blend;
    }

    private int NextId() => ++_ids;

    /// <summary>Writes the clip, mask and blend mode of the current state as attributes of the element being written.</summary>
    private void WriteEffects()
    {
        if (_clip != 0)
        {
            _w.Write(" clip-path=\"url(#c");
            _w.Write(_clip);
            _w.Write(")\"");
        }

        if (_mask != 0)
        {
            _w.Write(" mask=\"url(#m");
            _w.Write(_mask);
            _w.Write(")\"");
        }

        if (_blend != BlendMode.Normal)
        {
            _w.Write(" style=\"mix-blend-mode:");
            _w.Write(BlendNames[(int)_blend]);
            _w.Write('"');
        }
    }

    private bool HasEffects => _clip != 0 || _mask != 0 || _blend != BlendMode.Normal;

    /// <summary>
    /// Opens a <c>&lt;g&gt;</c> with the current effects for an element that has a <c>transform</c>: its own <c>clip-path</c> and
    /// <c>mask</c> would be read in its transformed coordinates, while clips and masks are written in SVG units.
    /// </summary>
    private bool BeginWrap()
    {
        if (!HasEffects)
        {
            return false;
        }

        _w.Write("<g");
        WriteEffects();
        _w.Write('>');
        return true;
    }

    private void EndWrap(bool wrapped)
    {
        if (wrapped)
        {
            _w.Write("</g>\n");
        }
    }

    private void WriteOpacity(ReadOnlySpan<char> attribute, double alpha)
    {
        if (alpha < 1)
        {
            _w.Write(attribute);
            _w.Write(alpha, 4);
            _w.Write('"');
        }
    }

    private void WriteFillRule(FillRule rule, ReadOnlySpan<char> attribute)
    {
        if (rule == FillRule.EvenOdd)
        {
            _w.Write(' ');
            _w.Write(attribute);
            _w.Write("=\"evenodd\"");
        }
    }

    private void WriteMatrix(in Matrix m)
    {
        _w.Write("matrix(");
        _w.WriteSignificant(m.A);
        _w.Write(' ');
        _w.WriteSignificant(m.B);
        _w.Write(' ');
        _w.WriteSignificant(m.C);
        _w.Write(' ');
        _w.WriteSignificant(m.D);
        _w.Write(' ');
        _w.Write(m.E, _p);
        _w.Write(' ');
        _w.Write(m.F, _p);
        _w.Write(')');
    }

    /// <summary>
    /// Writes <c>transform</c>, <c>d</c> and the stroke parameters for <paramref name="path"/>, whose points
    /// <paramref name="toUser"/> maps to user space; false (nothing written) when the CTM is singular.
    /// </summary>
    private bool WriteStrokeGeometry(PathView path, in Matrix toUser, in StrokeStyle style)
    {
        Matrix m = _toDevice;
        double scale = Math.Sqrt(Math.Abs(m.Determinant));
        if (!(scale > 0) || !double.IsFinite(scale))
        {
            return false;
        }

        _w.Write(" transform=\"");
        WriteMatrix(m);
        _w.Write("\" d=\"");
        int decimals = Math.Clamp(_p + (int)Math.Ceiling(Math.Log10(Math.Max(scale, 1e-12))), 0, 10);
        WritePathData(path, toUser, decimals);
        _w.Write('"');
        WriteStrokeStyle(style, scale, decimals);
        return true;
    }

    /// <summary>Writes the stroke attributes of §8.4.3 in the coordinates of an element whose transform scales by <paramref name="scale"/>.</summary>
    private void WriteStrokeStyle(in StrokeStyle style, double scale, int decimals) =>
        WriteStrokeStyle(style, style.LineWidth, !(style.LineWidth > 0) || (style.StrokeAdjustment && style.LineWidth * scale < 0.5), 1, decimals);

    private void WriteStrokeStyle(in StrokeStyle style, double width, bool thinnest, double dashScale, int decimals)
    {
        if (thinnest)
        {
            // §8.4.3.2, §10.7.5: the thinnest line the device can render, one pixel wide whatever the transform.
            _w.Write(" stroke-width=\"1\" vector-effect=\"non-scaling-stroke\"");
        }
        else if (width != 1)
        {
            _w.Write(" stroke-width=\"");
            _w.Write(width, decimals);
            _w.Write('"');
        }

        switch (style.LineCap)
        {
            case LineCap.Round:
                _w.Write(" stroke-linecap=\"round\"");
                break;
            case LineCap.ProjectingSquare:
                _w.Write(" stroke-linecap=\"square\"");
                break;
        }

        switch (style.LineJoin)
        {
            case LineJoin.Round:
                _w.Write(" stroke-linejoin=\"round\"");
                break;
            case LineJoin.Bevel:
                _w.Write(" stroke-linejoin=\"bevel\"");
                break;
            default:
                if (style.MiterLimit != 4)
                {
                    _w.Write(" stroke-miterlimit=\"");
                    _w.Write(Math.Max(1, style.MiterLimit), 4);
                    _w.Write('"');
                }

                break;
        }

        ReadOnlySpan<double> dashes = style.DashArray;
        if (!dashes.IsEmpty)
        {
            _w.Write(" stroke-dasharray=\"");
            for (int i = 0; i < dashes.Length; i++)
            {
                if (i > 0)
                {
                    _w.Write(' ');
                }

                _w.Write(Math.Max(0, dashes[i]) * dashScale, decimals);
            }

            _w.Write('"');
            if (style.DashPhase > 0)
            {
                _w.Write(" stroke-dashoffset=\"");
                _w.Write(style.DashPhase * dashScale, decimals);
                _w.Write('"');
            }
        }
    }

    /// <summary>
    /// Writes path data for <paramref name="path"/> mapped by <paramref name="m"/>: an absolute first moveto, then relative commands
    /// between coordinates rounded to <paramref name="decimals"/>, so rounding errors do not accumulate. Streams; buffers nothing.
    /// </summary>
    private void WritePathData(PathView path, in Matrix m, int decimals)
    {
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<PathPoint> points = path.Points;
        double unit = Math.Pow(10, decimals);
        long cx = 0;
        long cy = 0;
        long sx = 0;
        long sy = 0;
        bool first = true;
        int p = 0;
        foreach (PathVerb verb in verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    {
                        (long x, long y) = Round(m, points[p++], unit);
                        if (first)
                        {
                            _w.Write('M');
                            WriteCoordinate(x, unit, decimals, leading: false);
                            WriteCoordinate(y, unit, decimals, leading: true);
                            first = false;
                        }
                        else
                        {
                            _w.Write('m');
                            WriteCoordinate(x - cx, unit, decimals, leading: false);
                            WriteCoordinate(y - cy, unit, decimals, leading: true);
                        }

                        (cx, cy, sx, sy) = (x, y, x, y);
                        break;
                    }

                case PathVerb.LineTo:
                    {
                        (long x, long y) = Round(m, points[p++], unit);
                        if (first)
                        {
                            break;
                        }

                        if (y == cy && x != cx)
                        {
                            _w.Write('h');
                            WriteCoordinate(x - cx, unit, decimals, leading: false);
                        }
                        else if (x == cx && y != cy)
                        {
                            _w.Write('v');
                            WriteCoordinate(y - cy, unit, decimals, leading: false);
                        }
                        else
                        {
                            _w.Write('l');
                            WriteCoordinate(x - cx, unit, decimals, leading: false);
                            WriteCoordinate(y - cy, unit, decimals, leading: true);
                        }

                        (cx, cy) = (x, y);
                        break;
                    }

                case PathVerb.QuadTo:
                    {
                        (long x1, long y1) = Round(m, points[p], unit);
                        (long x, long y) = Round(m, points[p + 1], unit);
                        p += 2;
                        if (first)
                        {
                            break;
                        }

                        _w.Write('q');
                        WriteCoordinate(x1 - cx, unit, decimals, leading: false);
                        WriteCoordinate(y1 - cy, unit, decimals, leading: true);
                        WriteCoordinate(x - cx, unit, decimals, leading: true);
                        WriteCoordinate(y - cy, unit, decimals, leading: true);
                        (cx, cy) = (x, y);
                        break;
                    }

                case PathVerb.CubicTo:
                    {
                        (long x1, long y1) = Round(m, points[p], unit);
                        (long x2, long y2) = Round(m, points[p + 1], unit);
                        (long x, long y) = Round(m, points[p + 2], unit);
                        p += 3;
                        if (first)
                        {
                            break;
                        }

                        _w.Write('c');
                        WriteCoordinate(x1 - cx, unit, decimals, leading: false);
                        WriteCoordinate(y1 - cy, unit, decimals, leading: true);
                        WriteCoordinate(x2 - cx, unit, decimals, leading: true);
                        WriteCoordinate(y2 - cy, unit, decimals, leading: true);
                        WriteCoordinate(x - cx, unit, decimals, leading: true);
                        WriteCoordinate(y - cy, unit, decimals, leading: true);
                        (cx, cy) = (x, y);
                        break;
                    }

                case PathVerb.Close:
                    if (!first)
                    {
                        _w.Write('z');
                        (cx, cy) = (sx, sy);
                    }

                    break;
            }
        }
    }

    private static (long X, long Y) Round(in Matrix m, PathPoint point, double unit)
    {
        double x = (m.A * point.X) + (m.C * point.Y) + m.E;
        double y = (m.B * point.X) + (m.D * point.Y) + m.F;
        return (Quantize(x * unit), Quantize(y * unit));
    }

    /// <summary>
    /// Writes a straight-sided path mapped by <paramref name="m"/> with stroke adjustment's snapping (§10.7.5), as the rasterizer's
    /// stroker does: the coordinate across each horizontal or vertical segment moves to a pixel centre or boundary.
    /// </summary>
    private void WriteSnappedLines(PathView path, in Matrix m, double offset)
    {
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<PathPoint> source = path.Points;
        PathPoint[] rented = System.Buffers.ArrayPool<PathPoint>.Shared.Rent(source.Length);
        bool[] snapX = System.Buffers.ArrayPool<bool>.Shared.Rent(source.Length);
        bool[] snapY = System.Buffers.ArrayPool<bool>.Shared.Rent(source.Length);
        try
        {
            Span<PathPoint> device = rented.AsSpan(0, source.Length);
            for (int i = 0; i < source.Length; i++)
            {
                device[i] = m.Transform(source[i].X, source[i].Y);
                snapX[i] = false;
                snapY[i] = false;
            }

            // Segments in point order: a lineto joins the previous point; a close joins the subpath's start.
            int p = 0;
            int start = 0;
            foreach (PathVerb verb in verbs)
            {
                if (verb == PathVerb.MoveTo)
                {
                    start = p++;
                    continue;
                }

                int a = p - 1;
                int b = verb == PathVerb.Close ? start : p;
                if (verb == PathVerb.LineTo)
                {
                    p++;
                }

                if (a < 0 || b >= source.Length)
                {
                    continue;
                }

                if (Math.Abs(device[a].Y - device[b].Y) < 1e-9)
                {
                    snapY[a] = snapY[b] = true;
                }

                if (Math.Abs(device[a].X - device[b].X) < 1e-9)
                {
                    snapX[a] = snapX[b] = true;
                }
            }

            for (int i = 0; i < source.Length; i++)
            {
                device[i] = new PathPoint(snapX[i] ? Snap(device[i].X, offset) : device[i].X, snapY[i] ? Snap(device[i].Y, offset) : device[i].Y);
            }

            WritePathData(new PathView(verbs, device), Matrix.Identity, _p);
        }
        finally
        {
            System.Buffers.ArrayPool<PathPoint>.Shared.Return(rented);
            System.Buffers.ArrayPool<bool>.Shared.Return(snapX);
            System.Buffers.ArrayPool<bool>.Shared.Return(snapY);
        }
    }

    /// <summary>Moves a device coordinate to a pixel centre (<paramref name="offset"/> 0.5, an odd width) or boundary (0, an even width).</summary>
    private static double Snap(double value, double offset) => offset > 0 ? Math.Floor(value) + offset : Math.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Writes a stroke with stroke adjustment (§10.7.5) as the software rasterizer draws it at one SVG unit per pixel: a whole number of
    /// pixels wide and its vertices on the pixel grid, in SVG units. Only for straight-sided paths under a transform that keeps axes
    /// and scales them alike; false otherwise (the stroke is then written unadjusted).
    /// </summary>
    private bool TryWriteAdjustedStroke(PathView path, in StrokeStyle style, byte r, byte g, byte b)
    {
        Matrix m = _toDevice;
        bool axes = (m.B == 0 && m.C == 0) || (m.A == 0 && m.D == 0);
        double sx = Math.Abs(m.A) + Math.Abs(m.B);
        double sy = Math.Abs(m.C) + Math.Abs(m.D);
        if (!axes || !(sx > 0) || Math.Abs(sx - sy) > 1e-9 * sx || path.Verbs.ContainsAny(PathVerb.QuadTo, PathVerb.CubicTo))
        {
            return false;
        }

        double pixels = Math.Max(1, Math.Round(style.LineWidth * sx, MidpointRounding.AwayFromZero));
        if (!double.IsFinite(pixels))
        {
            return false;
        }

        _w.Write("<path d=\"");
        WriteSnappedLines(path, m, pixels % 2 == 1 ? 0.5 : 0);
        _w.Write('"');
        WriteStrokeStyle(style, pixels, thinnest: false, sx, _p);
        _w.Write(" fill=\"none\" stroke=\"");
        _w.WriteColor(r, g, b);
        _w.Write('"');
        WriteOpacity(" stroke-opacity=\"", _strokeAlpha);
        WriteEffects();
        _w.Write("/>\n");
        return true;
    }

    private static long Quantize(double value) =>
        double.IsFinite(value) ? (long)Math.Round(Math.Clamp(value, -4e15, 4e15), MidpointRounding.AwayFromZero) : 0;

    /// <summary>Writes a coordinate given in units of 10^-decimals; a space before it unless it starts the command or is negative.</summary>
    private void WriteCoordinate(long value, double unit, int decimals, bool leading)
    {
        if (leading && value >= 0)
        {
            _w.Write(' ');
        }

        _w.Write(value / unit, decimals);
    }

    /// <summary>Gets the bounds of <paramref name="path"/>'s points (curve control points included) mapped by <paramref name="m"/>.</summary>
    private static Bounds DeviceBounds(PathView path, in Matrix m)
    {
        if (path.Points.IsEmpty)
        {
            return default;
        }

        double x0 = double.PositiveInfinity;
        double y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity;
        double y1 = double.NegativeInfinity;
        foreach (PathPoint point in path.Points)
        {
            double x = (m.A * point.X) + (m.C * point.Y) + m.E;
            double y = (m.B * point.X) + (m.D * point.Y) + m.F;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }

        return new Bounds(x0, y0, x1, y1);
    }

    /// <summary>Converts a colour to 8-bit sRGB; false when it paints nothing (Separation <c>None</c>, §8.6.6.4).</summary>
    private bool TryGetColor(in DisplayColor color, out byte r, out byte g, out byte b)
    {
        if (_converter is null || !ReferenceEquals(_space, color.ColorSpace) || !ReferenceEquals(_defaults, color.DefaultColorSpaces) || _conversion != color.Conversion)
        {
            _space = color.ColorSpace;
            _defaults = color.DefaultColorSpaces;
            _conversion = color.Conversion;
            _converter = _document.GetColorConverter(color.ColorSpace, color.Conversion with { Target = DeviceColorModel.Rgb }, color.DefaultColorSpaces);
        }

        if (_converter.PaintsNothing)
        {
            r = g = b = 0;
            return false;
        }

        Span<float> rgb = stackalloc float[4];
        _converter.Convert(color.Components, rgb);
        r = Channel(rgb[0]);
        g = Channel(rgb[1]);
        b = Channel(rgb[2]);
        return true;
    }

    // The software rasterizer paints 8-bit colours: quantize the same way.
    private static byte Channel(float value) => (byte)((Math.Clamp(float.IsFinite(value) ? value : 0, 0f, 1f) * 255f) + 0.5f);

    private void Report()
    {
        if (_diagnostics.Count == 0)
        {
            _diagnostics.Add(RasterFallback);
            _document.ReportDiagnostic(RasterFallback);
        }
    }

    /// <summary>A rectangle in SVG units (y down).</summary>
    private readonly record struct Bounds(double X0, double Y0, double X1, double Y1)
    {
        public bool IsEmpty => !(X1 > X0 && Y1 > Y0);

        public Bounds Intersect(in Bounds other) =>
            new(Math.Max(X0, other.X0), Math.Max(Y0, other.Y0), Math.Min(X1, other.X1), Math.Min(Y1, other.Y1));

        public Bounds Inflate(double amount) => new(X0 - amount, Y0 - amount, X1 + amount, Y1 + amount);
    }

    private readonly record struct State(Matrix Ctm, Matrix Device, int Clip, Bounds ClipBounds, int Mask, double StrokeAlpha, double FillAlpha, BlendMode Blend);
}
