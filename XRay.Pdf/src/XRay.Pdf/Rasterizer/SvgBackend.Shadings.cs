using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Shadings and patterns in the SVG backend: axial and radial gradients, everything else rasterized.</summary>
public sealed partial class SvgBackend
{
    /// <summary>The most stops a gradient gets: samples of the shading's function, converted to sRGB.</summary>
    private const int MaxStops = 64;

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §8.7.4.2 (<c>sh</c>, the whole clip, no Background): an axial or radial shading is a rectangle over the clip filled
    /// with a <c>&lt;linearGradient&gt;</c> or <c>&lt;radialGradient&gt;</c> (§8.7.4.5.3, §8.7.4.5.4); other types are rasterized.
    /// </remarks>
    public void DrawShading(in DisplayShading shading)
    {
        if (!shading.Shading.IsValid)
        {
            return;
        }

        Bounds area = _clipBounds.Intersect(new Bounds(0, 0, _width, _height));
        if (area.IsEmpty)
        {
            return;
        }

        int id = DefineGradient(shading, shading.Matrix * _device);
        if (id == 0)
        {
            using Bitmap? bitmap = BeginRaster(area, out Matrix device, out Bounds placed);
            if (bitmap is not null)
            {
                IRenderingBackend raster = BeginDirectRaster(bitmap, device);
                try
                {
                    raster.DrawShading(shading);
                }
                finally
                {
                    Rasterizer.EndDirect();
                }

                EndRaster(bitmap, placed, _blend);
            }

            return;
        }

        _w.Write("<rect x=\"");
        _w.Write(area.X0, _p);
        _w.Write("\" y=\"");
        _w.Write(area.Y0, _p);
        _w.Write("\" width=\"");
        _w.Write(area.X1 - area.X0, _p);
        _w.Write("\" height=\"");
        _w.Write(area.Y1 - area.Y0, _p);
        _w.Write("\" fill=\"url(#p");
        _w.Write(id);
        _w.Write(")\"");
        WriteOpacity(" fill-opacity=\"", _fillAlpha);
        WriteEffects();
        _w.Write("/>\n");
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.7.4.1 and §8.7.3.1: the path filled with the gradient over its Background; other shadings rasterized for the path's bounds.</remarks>
    public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading)
    {
        if (path.IsEmpty || !shading.Shading.IsValid)
        {
            return;
        }

        int id = DefineGradient(shading, shading.Matrix * _device);
        if (id == 0)
        {
            using Bitmap? bitmap = BeginRaster(DeviceBounds(path, _toDevice).Inflate(1), out Matrix device, out Bounds placed);
            if (bitmap is not null)
            {
                IRenderingBackend raster = BeginDirectRaster(bitmap, device);
                try
                {
                    raster.FillPathWithShading(path, rule, shading);
                }
                finally
                {
                    Rasterizer.EndDirect();
                }

                EndRaster(bitmap, placed, _blend);
            }

            return;
        }

        for (int pass = 0; pass < 2; pass++)
        {
            byte r = 0;
            byte g = 0;
            byte b = 0;
            if (pass == 0 && !TryGetBackground(shading, out r, out g, out b))
            {
                continue;
            }

            _w.Write("<path d=\"");
            WritePathData(path, _toDevice, _p);
            _w.Write("\" fill=\"");
            if (pass == 0)
            {
                _w.WriteColor(r, g, b);
            }
            else
            {
                _w.Write("url(#p");
                _w.Write(id);
                _w.Write(')');
            }

            _w.Write('"');
            WriteOpacity(" fill-opacity=\"", _fillAlpha);
            WriteFillRule(rule, "fill-rule");
            WriteEffects();
            _w.Write("/>\n");
        }
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.7.4.1: the stroke painted with the gradient (mapped into the stroke's coordinates); other shadings rasterized for the stroke's bounds.</remarks>
    public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading)
    {
        if (path.IsEmpty || !shading.Shading.IsValid)
        {
            return;
        }

        int id = 0;
        if (_toDevice.TryInvert(out Matrix fromDevice))
        {
            // The stroke's coordinates are user space (its transform is the CTM): bring the gradient there.
            id = DefineGradient(shading, shading.Matrix * _device * fromDevice);
        }

        if (id == 0)
        {
            using Bitmap? bitmap = BeginRaster(StrokeBounds(path, style), out Matrix device, out Bounds placed);
            if (bitmap is not null)
            {
                IRenderingBackend raster = BeginDirectRaster(bitmap, device);
                try
                {
                    raster.StrokePathWithShading(path, style, shading);
                }
                finally
                {
                    Rasterizer.EndDirect();
                }

                EndRaster(bitmap, placed, _blend);
            }

            return;
        }

        for (int pass = 0; pass < 2; pass++)
        {
            byte r = 0;
            byte g = 0;
            byte b = 0;
            if (pass == 0 && !TryGetBackground(shading, out r, out g, out b))
            {
                continue;
            }

            bool wrapped = BeginWrap();
            _w.Write("<path");
            if (WriteStrokeGeometry(path, Matrix.Identity, style))
            {
                _w.Write(" fill=\"none\" stroke=\"");
                if (pass == 0)
                {
                    _w.WriteColor(r, g, b);
                }
                else
                {
                    _w.Write("url(#p");
                    _w.Write(id);
                    _w.Write(')');
                }

                _w.Write('"');
                WriteOpacity(" stroke-opacity=\"", _strokeAlpha);
            }
            else
            {
                _w.Write(" d=\"\"");
            }

            if (!wrapped)
            {
                WriteEffects();
            }

            _w.Write("/>\n");
            EndWrap(wrapped);
        }
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.7.3: rasterized by the software rasterizer for the path's bounds and embedded as an image.</remarks>
    public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern)
    {
        if (path.IsEmpty)
        {
            return;
        }

        using Bitmap? bitmap = BeginRaster(DeviceBounds(path, _toDevice).Inflate(1), out Matrix device, out Bounds placed);
        if (bitmap is null)
        {
            return;
        }

        IRenderingBackend raster = BeginDirectRaster(bitmap, device);
        try
        {
            raster.FillPathWithTilingPattern(path, rule, pattern);
        }
        finally
        {
            Rasterizer.EndDirect();
        }

        EndRaster(bitmap, placed, _blend);
    }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.7.3: rasterized by the software rasterizer for the stroke's bounds and embedded as an image.</remarks>
    public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern)
    {
        if (path.IsEmpty)
        {
            return;
        }

        using Bitmap? bitmap = BeginRaster(StrokeBounds(path, style), out Matrix device, out Bounds placed);
        if (bitmap is null)
        {
            return;
        }

        IRenderingBackend raster = BeginDirectRaster(bitmap, device);
        try
        {
            raster.StrokePathWithTilingPattern(path, style, pattern);
        }
        finally
        {
            Rasterizer.EndDirect();
        }

        EndRaster(bitmap, placed, _blend);
    }

    /// <summary>Starts a direct rasterization with the current transform and alphas (the blend mode is applied by the SVG).</summary>
    private IRenderingBackend BeginDirectRaster(Bitmap bitmap, in Matrix device)
    {
        IRenderingBackend raster = Rasterizer.BeginDirect(_document, bitmap, device);
        raster.SetTransform(_ctm);
        raster.SetCompositing(_strokeAlpha, _fillAlpha, BlendMode.Normal);
        return raster;
    }

    /// <summary>The SVG bounds of a stroke: the path's, widened by how far the pen, a cap or a miter can reach.</summary>
    private Bounds StrokeBounds(PathView path, in StrokeStyle style)
    {
        Matrix m = _toDevice;
        double scale = Math.Max(Math.Sqrt((m.A * m.A) + (m.B * m.B)), Math.Sqrt((m.C * m.C) + (m.D * m.D)));
        double reach = style.LineWidth / 2 * Math.Max(1.5, style.LineJoin == LineJoin.Miter ? style.MiterLimit : 1) * Math.Max(scale, 1e-9);
        return DeviceBounds(path, _toDevice).Inflate(Math.Min(reach, 1e6) + 2);
    }

    private bool TryGetBackground(in DisplayShading shading, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (!shading.PaintsBackground || shading.Shading.Background is not { Count: > 0 } background)
        {
            return false;
        }

        PdfColorConverter converter = _document.GetColorConverter(shading.Shading.ColorSpace, shading.Conversion with { Target = DeviceColorModel.Rgb }, shading.DefaultColorSpaces);
        if (converter.PaintsNothing)
        {
            return false;
        }

        Span<float> components = stackalloc float[Math.Max(background.Count, 1)];
        for (int i = 0; i < background.Count; i++)
        {
            components[i] = background[i];
        }

        Span<float> rgb = stackalloc float[4];
        converter.Convert(components[..background.Count], rgb);
        (r, g, b) = (Channel(rgb[0]), Channel(rgb[1]), Channel(rgb[2]));
        return true;
    }

    /// <summary>
    /// Writes a gradient for an axial or radial shading whose shading space <paramref name="toElement"/> maps to the coordinates of the
    /// element it paints, and returns its id; 0 when SVG cannot express it (another type, a BBox, a start circle not nested in the end
    /// circle, no function, or a colour that paints nothing).
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §8.7.4.5.3 and §8.7.4.5.4: up to <see cref="MaxStops"/> stops sample the function over its Domain, each converted
    /// to sRGB, so nothing is interpolated after conversion beyond the stops (§8.7.4.4); an end not extended gets a hard transparent
    /// stop, which the gradient's padding carries beyond it.
    /// </remarks>
    private int DefineGradient(in DisplayShading display, in Matrix toElement)
    {
        PdfShading shading = display.Shading;
        if (!shading.HasFunction || shading.BoundingBox is not null)
        {
            return 0;
        }

        PdfColorConverter converter = _document.GetColorConverter(shading.InterpolationColorSpace, display.Conversion with { Target = DeviceColorModel.Rgb }, display.DefaultColorSpaces);
        if (converter.PaintsNothing)
        {
            return 0;
        }

        IReadOnlyList<double> domain;
        bool extendStart;
        bool extendEnd;
        bool reversed = false;
        int id = NextId();
        switch (shading)
        {
            case PdfAxialShading axial:
                domain = axial.Domain;
                (extendStart, extendEnd) = (axial.ExtendStart, axial.ExtendEnd);
                _w.Write("<defs><linearGradient id=\"p");
                _w.Write(id);
                _w.Write("\" gradientUnits=\"userSpaceOnUse\" x1=\"");
                WriteShadingNumber(axial.Start.X);
                _w.Write("\" y1=\"");
                WriteShadingNumber(axial.Start.Y);
                _w.Write("\" x2=\"");
                WriteShadingNumber(axial.End.X);
                _w.Write("\" y2=\"");
                WriteShadingNumber(axial.End.Y);
                break;

            case PdfRadialShading radial:
                {
                    domain = radial.Domain;
                    (extendStart, extendEnd) = (radial.ExtendStart, radial.ExtendEnd);
                    (PathPoint inner, double innerRadius, PathPoint outer, double outerRadius) =
                        (radial.StartCenter, radial.StartRadius, radial.EndCenter, radial.EndRadius);
                    if (innerRadius > outerRadius)
                    {
                        // A shrinking gradient is the growing one read backwards.
                        (inner, innerRadius, outer, outerRadius) = (outer, outerRadius, inner, innerRadius);
                        (extendStart, extendEnd) = (extendEnd, extendStart);
                        reversed = true;
                    }

                    double distance = Math.Sqrt(((outer.X - inner.X) * (outer.X - inner.X)) + ((outer.Y - inner.Y) * (outer.Y - inner.Y)));
                    if (!(outerRadius > 0) || distance + innerRadius > outerRadius * (1 + 1e-9) || innerRadius < 0)
                    {
                        // SVG's focal circle outside the end circle draws a cone with other extension rules than §8.7.4.5.4.
                        _ids--;
                        return 0;
                    }

                    _w.Write("<defs><radialGradient id=\"p");
                    _w.Write(id);
                    _w.Write("\" gradientUnits=\"userSpaceOnUse\" cx=\"");
                    WriteShadingNumber(outer.X);
                    _w.Write("\" cy=\"");
                    WriteShadingNumber(outer.Y);
                    _w.Write("\" r=\"");
                    WriteShadingNumber(outerRadius);
                    _w.Write("\" fx=\"");
                    WriteShadingNumber(inner.X);
                    _w.Write("\" fy=\"");
                    WriteShadingNumber(inner.Y);
                    _w.Write("\" fr=\"");
                    WriteShadingNumber(innerRadius);
                    break;
                }

            default:
                _ids--;
                return 0;
        }

        _w.Write("\" gradientTransform=\"");
        WriteMatrix(toElement);
        _w.Write("\">");
        double t0 = domain.Count >= 2 ? domain[0] : 0;
        double t1 = domain.Count >= 2 ? domain[1] : 1;
        Span<float> input = stackalloc float[1];
        Span<float> color = stackalloc float[Math.Max(shading.ColorComponentCount, 1)];
        Span<float> rgb = stackalloc float[4];
        if (!extendStart)
        {
            WriteStop(0, 0, 0, 0, 0);
        }

        int last = -1;
        for (int i = 0; i < MaxStops; i++)
        {
            double s = (double)i / (MaxStops - 1);
            double t = reversed ? t1 + (s * (t0 - t1)) : t0 + (s * (t1 - t0));
            input[0] = (float)t;
            shading.EvaluateFunction(input, color);
            converter.Convert(color[..shading.ColorComponentCount], rgb);
            int packed = (Channel(rgb[0]) << 16) | (Channel(rgb[1]) << 8) | Channel(rgb[2]);
            bool final = i == MaxStops - 1;

            // A run of one colour needs only its two ends.
            if (packed == last && !final)
            {
                double nextS = (double)(i + 1) / (MaxStops - 1);
                input[0] = (float)(reversed ? t1 + (nextS * (t0 - t1)) : t0 + (nextS * (t1 - t0)));
                shading.EvaluateFunction(input, color);
                converter.Convert(color[..shading.ColorComponentCount], rgb);
                int next = (Channel(rgb[0]) << 16) | (Channel(rgb[1]) << 8) | Channel(rgb[2]);
                if (next == packed)
                {
                    continue;
                }
            }

            WriteStop(s, (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed, 1);
            last = packed;
        }

        if (!extendEnd)
        {
            WriteStop(1, 0, 0, 0, 0);
        }

        _w.Write(shading is PdfAxialShading ? "</linearGradient></defs>\n" : "</radialGradient></defs>\n");
        return id;
    }

    private void WriteStop(double offset, byte r, byte g, byte b, double opacity)
    {
        _w.Write("<stop offset=\"");
        _w.Write(offset, 5);
        _w.Write("\" stop-color=\"");
        _w.WriteColor(r, g, b);
        _w.Write('"');
        if (opacity < 1)
        {
            _w.Write(" stop-opacity=\"0\"");
        }

        _w.Write("/>");
    }

    private void WriteShadingNumber(double value) => _w.WriteSignificant(value);
}
