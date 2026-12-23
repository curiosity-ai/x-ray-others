using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Transparency in the SVG backend: groups as <c>&lt;g&gt;</c>, soft masks as <c>&lt;mask&gt;</c>, annotation appearances.</summary>
public sealed partial class SvgBackend
{
    private readonly Dictionary<(DisplayList Content, Matrix Matrix, Matrix Device), int> _masks = [];
    private AnnotationFrame[] _annotations = new AnnotationFrame[4];
    private int _annotationDepth;

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §11.5, §11.6.4.3 and §11.6.5.1: a <c>&lt;mask&gt;</c> holding the mask's group, <c>mask-type</c> luminance or
    /// alpha, over the backdrop colour (§11.5.3), written once per mask and referenced by the paints that follow. A mask with a
    /// transfer function is rasterized: its values computed by the software rasterizer and written as a grey image.
    /// </remarks>
    public void SetSoftMask(in DisplaySoftMask mask) => _mask = mask.IsNone ? 0 : DefineMask(mask);

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §11.4 and §11.6.6. A non-isolated, non-knockout group at opacity 1 in the Normal blend mode with no soft mask is
    /// drawn directly (§11.4.4 NOTE 5: the same result). Any other group that does not knock out is a <c>&lt;g&gt;</c> with
    /// <c>opacity</c>, <c>mix-blend-mode</c>, the group's soft mask and the clip, and <c>isolation:isolate</c> when isolated (and for
    /// the page group, §11.4.7); a non-isolated group with opacity or a blend mode is composited as isolated, as SVG composites every
    /// group with opacity. A knockout group (§11.4.6, §11.7.4.4) is rasterized and embedded as an image.
    /// </para>
    /// <para>The group's colour space is not used: its content blends in sRGB (§11.3.4).</para>
    /// </remarks>
    public void DrawGroup(in DisplayGroup group)
    {
        if (group.IsKnockout)
        {
            RasterizeGroup(group);
            return;
        }

        bool isolated = group.IsIsolated || group.Kind == DisplayGroupKind.Page;
        if (!isolated && group.Opacity >= 1 && group.BlendMode == BlendMode.Normal && group.SoftMask.IsNone)
        {
            SaveState();
            group.Replay(this);
            RestoreState();
            return;
        }

        if (group.Opacity <= 0)
        {
            return;
        }

        int mask = group.SoftMask.IsNone ? 0 : DefineMask(group.SoftMask);
        _w.Write("<g");
        if (_clip != 0)
        {
            _w.Write(" clip-path=\"url(#c");
            _w.Write(_clip);
            _w.Write(")\"");
        }

        if (mask != 0)
        {
            _w.Write(" mask=\"url(#m");
            _w.Write(mask);
            _w.Write(")\"");
        }

        WriteOpacity(" opacity=\"", group.Opacity);
        WriteGroupStyle(group.BlendMode, isolated);
        _w.Write(">\n");
        State saved = Capture();
        _clip = 0;
        _mask = 0;
        group.Replay(this);
        Apply(saved);
        _w.Write("</g>\n");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §12.5.5 and §12.5.3: saves the state, places the appearance for <c>NoZoom</c>/<c>NoRotate</c> about the rectangle's
    /// upper-left corner (Figure 78), clips to the whole units around the rectangle, and groups the appearance in a <c>&lt;g&gt;</c>
    /// with its opacity and blend mode when it is not opaque Normal.
    /// </remarks>
    public void BeginAnnotation(in DisplayAnnotation annotation)
    {
        SaveState();
        if (_annotationDepth == _annotations.Length)
        {
            Array.Resize(ref _annotations, _annotationDepth * 2);
        }

        _device = Place(annotation, _device);
        _toDevice = _ctm * _device;
        PdfRectangle rect = annotation.Rectangle;
        PathPoint a = _device.Transform(rect.Left, rect.Bottom);
        PathPoint b = _device.Transform(rect.Right, rect.Bottom);
        PathPoint c = _device.Transform(rect.Right, rect.Top);
        PathPoint d = _device.Transform(rect.Left, rect.Top);
        double x0 = Math.Floor(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X))) - 1;
        double x1 = Math.Ceiling(Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X))) + 1;
        double y0 = Math.Floor(Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y))) - 1;
        double y1 = Math.Ceiling(Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y))) + 1;
        if (!double.IsFinite(x0 + x1 + y0 + y1) || annotation.Opacity <= 0)
        {
            x0 = x1 = y0 = y1 = 0;
        }

        ClipToDeviceRectangle(x0, y0, x1, y1);
        bool grouped = annotation.Opacity < 1 || annotation.BlendMode != BlendMode.Normal;
        _annotations[_annotationDepth++] = new AnnotationFrame(grouped);
        if (grouped)
        {
            _w.Write("<g clip-path=\"url(#c");
            _w.Write(_clip);
            _w.Write(")\"");
            WriteOpacity(" opacity=\"", annotation.Opacity);
            WriteGroupStyle(annotation.BlendMode, annotation.Isolated);
            _w.Write(">\n");
            _clip = 0;
        }
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §12.5.5: closes the appearance's group, if any, and restores the state.</remarks>
    public void EndAnnotation()
    {
        if (_annotationDepth == 0)
        {
            return;
        }

        if (_annotations[--_annotationDepth].Grouped)
        {
            _w.Write("</g>\n");
        }

        RestoreState();
    }

    private void WriteGroupStyle(BlendMode blend, bool isolated)
    {
        if (blend == BlendMode.Normal && !isolated)
        {
            return;
        }

        _w.Write(" style=\"");
        if ((uint)blend < (uint)BlendNames.Length && blend != BlendMode.Normal)
        {
            _w.Write("mix-blend-mode:");
            _w.Write(BlendNames[(int)blend]);
            if (isolated)
            {
                _w.Write(';');
            }
        }

        if (isolated)
        {
            _w.Write("isolation:isolate");
        }

        _w.Write('"');
    }

    /// <summary>Rasterizes a group with the software rasterizer for the clip's bounds (or the group's) and embeds it as an image.</summary>
    private void RasterizeGroup(in DisplayGroup group)
    {
        Bounds area = _clipBounds;
        if (group.HasBoundingBox)
        {
            PdfRectangle box = group.BoundingBox;
            Matrix m = group.Matrix * _device;
            PathPoint a = m.Transform(box.Left, box.Bottom);
            PathPoint b = m.Transform(box.Right, box.Bottom);
            PathPoint c = m.Transform(box.Right, box.Top);
            PathPoint d = m.Transform(box.Left, box.Top);
            area = area.Intersect(new Bounds(
                Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) - 1,
                Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) - 1,
                Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) + 1,
                Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) + 1));
        }

        using Bitmap? bitmap = BeginRaster(area, out Matrix device, out Bounds placed);
        if (bitmap is null)
        {
            return;
        }

        {
            // The rasterizer composites the group with its opacity, soft mask and blend mode over a transparent backdrop (where the
            // blend mode changes nothing, §11.3.5); the SVG blends the result with the page in the group's blend mode.
            Rasterizer.Render(group, _document, bitmap, device, _ctm, _strokeAlpha, _fillAlpha, BlendMode.Normal);
        }

        int mask = _mask;
        _mask = 0;
        EndRaster(bitmap, placed, group.BlendMode);
        _mask = mask;
    }

    /// <summary>Writes a <c>&lt;mask&gt;</c> for <paramref name="mask"/> (once per mask and placement) and returns its id.</summary>
    private int DefineMask(in DisplaySoftMask mask)
    {
        var key = (mask.Content, mask.Matrix, _device);
        if (_masks.TryGetValue(key, out int id))
        {
            return id;
        }

        id = NextId();
        _masks.Add(key, id);
        _w.Write("<defs><mask id=\"m");
        _w.Write(id);
        _w.Write("\" maskUnits=\"userSpaceOnUse\" maskContentUnits=\"userSpaceOnUse\" x=\"-1\" y=\"-1\" width=\"");
        _w.Write(_width + 2, _p);
        _w.Write("\" height=\"");
        _w.Write(_height + 2, _p);
        _w.Write('"');
        bool luminosity = mask.Subtype == PdfSoftMaskType.Luminosity;
        if (!luminosity && mask.TransferFunction is null)
        {
            _w.Write(" style=\"mask-type:alpha\"");
        }

        _w.Write(">\n");
        if (mask.TransferFunction is not null)
        {
            WriteRasterMask(mask, luminosity);
        }
        else
        {
            if (luminosity && TryGetBackdrop(mask, out byte r, out byte g, out byte b) && (r | g | b) != 0)
            {
                // §11.5.3: the group is composited over its backdrop colour, which shows wherever the group paints nothing.
                _w.Write("<rect x=\"-1\" y=\"-1\" width=\"");
                _w.Write(_width + 2, _p);
                _w.Write("\" height=\"");
                _w.Write(_height + 2, _p);
                _w.Write("\" fill=\"");
                _w.WriteColor(r, g, b);
                _w.Write("\"/>\n");
            }

            State saved = Capture();
            Matrix device = mask.Matrix * _device;
            Apply(new State(Matrix.Identity, device, 0, new Bounds(0, 0, _width, _height), 0, 1, 1, BlendMode.Normal));
            int depth = _depth;
            mask.Content.Replay(this);
            _depth = depth;
            Apply(saved);
        }

        _w.Write("</mask></defs>\n");
        return id;
    }

    private bool TryGetBackdrop(in DisplaySoftMask mask, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (mask.ColorSpace is not { } space || mask.Backdrop.IsEmpty)
        {
            return false;
        }

        PdfColorConverter converter = _document.GetColorConverter(space, mask.Conversion with { Target = DeviceColorModel.Rgb }, mask.DefaultColorSpaces);
        Span<float> rgb = stackalloc float[4];
        converter.Convert(mask.Backdrop, rgb);
        (r, g, b) = (Channel(rgb[0]), Channel(rgb[1]), Channel(rgb[2]));
        return true;
    }

    /// <summary>
    /// Writes a soft mask's values as a grey image (for <c>mask-type</c> luminance): the group rendered by the software rasterizer over
    /// its backdrop, its luminosity or alpha mapped through the transfer function (§11.5.3, Table 142 <c>TR</c>).
    /// </summary>
    private void WriteRasterMask(in DisplaySoftMask mask, bool luminosity)
    {
        double scale = _options.RasterDpi / 72;
        double pixels = Math.Max(1, _width * _height * scale * scale);
        if (pixels > MaxPixels)
        {
            scale *= Math.Sqrt(MaxPixels / pixels);
        }

        int width = Math.Max(1, (int)Math.Ceiling(_width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(_height * scale));
        using var bitmap = new Bitmap(width, height);
        byte r = 0;
        byte g = 0;
        byte b = 0;
        if (luminosity)
        {
            TryGetBackdrop(mask, out r, out g, out b);
            for (int y = 0; y < height; y++)
            {
                Span<byte> row = bitmap.GetRow(y);
                for (int x = 0; x < row.Length; x += 4)
                {
                    (row[x], row[x + 1], row[x + 2], row[x + 3]) = (b, g, r, 255);
                }
            }
        }

        Rasterizer.Render(mask.Content, bitmap, mask.Matrix * _device * Matrix.CreateScale(scale, scale));
        Span<byte> table = stackalloc byte[256];
        Span<float> input = stackalloc float[1];
        Span<float> output = stackalloc float[Math.Max(1, mask.TransferFunction!.OutputCount)];
        for (int i = 0; i < 256; i++)
        {
            input[0] = i / 255f;
            mask.TransferFunction.Evaluate(input, output);
            table[i] = Channel(output[0]);
        }

        for (int y = 0; y < height; y++)
        {
            Span<byte> row = bitmap.GetRow(y);
            for (int x = 0; x < row.Length; x += 4)
            {
                int value = luminosity
                    ? ((row[x + 2] * 77) + (row[x + 1] * 151) + (row[x] * 28) + 128) >> 8
                    : row[x + 3];
                byte v = table[value];
                (row[x], row[x + 1], row[x + 2], row[x + 3]) = (v, v, v, 255);
            }
        }

        using var png = new MemoryStream();
        PngEncoder.Write(bitmap, png);
        _w.Write("<image x=\"0\" y=\"0\" width=\"");
        _w.Write(width / scale, _p);
        _w.Write("\" height=\"");
        _w.Write(height / scale, _p);
        _w.Write("\" preserveAspectRatio=\"none\" href=\"");
        WriteImageReference(png.GetBuffer().AsSpan(0, (int)png.Length), "png", "png");
        _w.Write("\"/>\n");
        Report();
    }

    /// <summary>
    /// Returns the device mapping for an annotation: the current one, or for <c>NoZoom</c> and <c>NoRotate</c> one that keeps the
    /// image of the rectangle's upper-left corner and drops the scale or the rotation, as the software rasterizer does.
    /// </summary>
    private static Matrix Place(in DisplayAnnotation annotation, in Matrix device)
    {
        if (!annotation.NoZoom && !annotation.NoRotate)
        {
            return device;
        }

        double determinant = device.Determinant;
        double scale = Math.Sqrt(Math.Abs(determinant));
        if (!(scale > 0) || !double.IsFinite(scale))
        {
            return device;
        }

        double a;
        double b;
        double c;
        double d;
        if (annotation.NoRotate)
        {
            double size = annotation.NoZoom ? 1 : scale;
            (a, b, c, d) = (size, 0, 0, determinant < 0 ? -size : size);
        }
        else
        {
            (a, b, c, d) = (device.A / scale, device.B / scale, device.C / scale, device.D / scale);
        }

        double x = annotation.Rectangle.Left;
        double y = annotation.Rectangle.Top;
        PathPoint anchor = device.Transform(x, y);
        return new Matrix(a, b, c, d, anchor.X - ((a * x) + (c * y)), anchor.Y - ((b * x) + (d * y)));
    }

    private readonly record struct AnnotationFrame(bool Grouped);
}
