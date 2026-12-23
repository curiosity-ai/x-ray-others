using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Text in the SVG backend: glyph outlines shared through <c>&lt;use&gt;</c>, and invisible selectable text.</summary>
public sealed partial class SvgBackend
{
    private readonly Dictionary<(FontProgram Program, int GlyphId), int> _glyphs = [];

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §9.4.3, §9.2.4 and §9.3.6: each filled glyph is a <c>&lt;use&gt;</c> of its outline, written once per program and
    /// glyph id in glyph space and placed by <see cref="GlyphRun.GetGlyphTransform"/> and the CTM, filled non-zero; a stroked glyph is
    /// its outline in user space stroked with the text's line parameters. Invisible text (mode 3) paints nothing; text added to the
    /// clip (modes 4 to 7) arrives as <see cref="IntersectClip"/>.
    /// </remarks>
    public void DrawGlyphs(in GlyphRun run)
    {
        ReadOnlySpan<DisplayGlyph> glyphs = run.Glyphs;
        if (glyphs.IsEmpty)
        {
            return;
        }

        if (run.Fills && TryGetColor(run.FillColor, out byte r, out byte g, out byte b))
        {
            FillGlyphs(run, r, g, b);
        }

        if (run.Strokes && TryGetColor(run.StrokeColor, out r, out g, out b))
        {
            StrokeStyle style = run.StrokeStyle;
            for (int i = 0; i < glyphs.Length; i++)
            {
                PathView outline = run.GetOutline(i);
                if (outline.IsEmpty)
                {
                    continue;
                }

                bool wrapped = BeginWrap();
                _w.Write("<path");
                if (WriteStrokeGeometry(outline, run.GetGlyphTransform(i), style))
                {
                    _w.Write(" fill=\"none\" stroke=\"");
                    _w.WriteColor(r, g, b);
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
    }

    private void FillGlyphs(in GlyphRun run, byte r, byte g, byte b)
    {
        ReadOnlySpan<DisplayGlyph> glyphs = run.Glyphs;

        // Every glyph is its own paint (§9.4.3): fill and fill-opacity are inherited, so each <use> composites on its own; a soft mask
        // or blend mode, which are not inherited and must not apply to the run as a group, go on each glyph.
        bool perGlyph = _mask != 0 || _blend != BlendMode.Normal;
        bool open = false;
        for (int i = 0; i < glyphs.Length; i++)
        {
            PathView outline = run.GetOutline(i);
            if (outline.IsEmpty)
            {
                continue;
            }

            int id = 0;
            if (run.Program is { } program && !_glyphs.TryGetValue((program, glyphs[i].GlyphId), out id))
            {
                id = NextId();
                _glyphs.Add((program, glyphs[i].GlyphId), id);
                _w.Write("<defs><path id=\"g");
                _w.Write(id);
                _w.Write("\" d=\"");
                WritePathData(outline, Matrix.Identity, _p);
                _w.Write("\"/></defs>\n");
            }

            if (!open)
            {
                _w.Write("<g fill=\"");
                _w.WriteColor(r, g, b);
                _w.Write('"');
                WriteOpacity(" fill-opacity=\"", _fillAlpha);
                if (!perGlyph && _clip != 0)
                {
                    _w.Write(" clip-path=\"url(#c");
                    _w.Write(_clip);
                    _w.Write(")\"");
                }

                _w.Write(">\n");
                open = true;
            }

            bool wrapped = perGlyph && BeginWrap();
            Matrix placement = run.GetGlyphTransform(i) * _toDevice;
            if (id != 0)
            {
                _w.Write("<use href=\"#g");
                _w.Write(id);
                _w.Write("\" transform=\"");
                WriteMatrix(placement);
                _w.Write("\"/>");
            }
            else
            {
                _w.Write("<path d=\"");
                WritePathData(outline, placement, _p);
                _w.Write("\"/>");
            }

            EndWrap(wrapped);
            if (!wrapped)
            {
                _w.Write('\n');
            }
        }

        if (open)
        {
            _w.Write("</g>\n");
        }
    }

    /// <summary>
    /// Writes invisible <c>&lt;text&gt;</c> over the page's glyphs with their Unicode text, one element per line of glyphs that follow
    /// one another along the same baseline, each character at its glyph's position, for selection and search.
    /// </summary>
    /// <param name="text">The page's hit-test index (<see cref="DisplayList.CreateHitTestIndex"/>): every shown glyph's box and text, invisible text included.</param>
    /// <remarks>
    /// ISO 32000-2 §9.10.2 (Unicode text of a code) and §9.4.4 (glyph boxes). <see cref="PdfPageSvgExtensions"/> calls it when
    /// <see cref="SvgOptions.Text"/> is <see cref="SvgTextMode.PathsWithSelectableText"/>; call it before <see cref="Complete"/>.
    /// The text is transparent, in the reader's sans-serif font sized to the glyph boxes, so it covers the glyphs approximately.
    /// </remarks>
    public void WriteSelectableText(HitTestIndex text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed || text.GlyphCount == 0)
        {
            return;
        }

        _w.Write("<g fill=\"#000\" fill-opacity=\"0\" font-family=\"sans-serif\" style=\"white-space:pre\">\n");
        var line = new TextLine();
        var positions = new List<double>();
        var chars = new System.Text.StringBuilder();
        for (int i = 0; i < text.GlyphCount; i++)
        {
            HitTestGlyph glyph = text.GetGlyph(i);
            ReadOnlySpan<char> value = text.GetGlyphText(glyph);
            Quad quad = glyph.Quad;
            PathPoint bl = _rootDevice.Transform(quad.BottomLeft.X, quad.BottomLeft.Y);
            PathPoint br = _rootDevice.Transform(quad.BottomRight.X, quad.BottomRight.Y);
            PathPoint tl = _rootDevice.Transform(quad.TopLeft.X, quad.TopLeft.Y);
            double ux = br.X - bl.X;
            double uy = br.Y - bl.Y;
            double advance = Math.Sqrt((ux * ux) + (uy * uy));
            double vx = bl.X - tl.X;
            double vy = bl.Y - tl.Y;
            double height = Math.Sqrt((vx * vx) + (vy * vy));
            if (value.IsEmpty || !(height > 1e-3) || !double.IsFinite(advance + height))
            {
                continue;
            }

            (ux, uy) = advance > 1e-6 ? (ux / advance, uy / advance) : (-vy / height, vx / height);
            if (!line.Accepts(bl, ux, uy, height))
            {
                WriteLine(line, positions, chars);
                line = new TextLine(bl, ux, uy, vx / height, vy / height, height);
            }

            double start = line.Along(bl);
            for (int c = 0; c < value.Length; c++)
            {
                positions.Add(start + (advance * c / value.Length));
                chars.Append(value[c]);
            }

            line.End = start + advance;
        }

        WriteLine(line, positions, chars);
        _w.Write("</g>\n");
    }

    private void WriteLine(TextLine line, List<double> positions, System.Text.StringBuilder chars)
    {
        if (chars.Length == 0)
        {
            return;
        }

        // Line space: x along the baseline, y down across it; the box's bottom is the font's descent, the baseline a fifth above it.
        _w.Write("<text transform=\"");
        WriteMatrix(new Matrix(line.Ux, line.Uy, line.Vx, line.Vy, line.Origin.X, line.Origin.Y));
        _w.Write("\" font-size=\"");
        _w.Write(line.Height * 0.8, _p);
        _w.Write("\" x=\"");
        for (int i = 0; i < positions.Count; i++)
        {
            if (i > 0)
            {
                _w.Write(' ');
            }

            _w.Write(positions[i], _p);
        }

        _w.Write("\" y=\"");
        _w.Write(-line.Height * 0.2, _p);
        _w.Write("\">");
        foreach (ReadOnlyMemory<char> chunk in chars.GetChunks())
        {
            _w.WriteEscaped(chunk.Span);
        }

        _w.Write("</text>\n");
        positions.Clear();
        chars.Clear();
    }

    /// <summary>A line of glyphs being collected for selectable text.</summary>
    private sealed class TextLine
    {
        public TextLine()
        {
        }

        public TextLine(PathPoint origin, double ux, double uy, double vx, double vy, double height)
        {
            Origin = origin;
            Ux = ux;
            Uy = uy;
            Vx = vx;
            Vy = vy;
            Height = height;
            IsOpen = true;
        }

        public PathPoint Origin { get; }

        public double Ux { get; }

        public double Uy { get; }

        public double Vx { get; }

        public double Vy { get; }

        public double Height { get; }

        public bool IsOpen { get; }

        public double End { get; set; }

        public double Along(PathPoint point) => ((point.X - Origin.X) * Ux) + ((point.Y - Origin.Y) * Uy);

        /// <summary>Whether a glyph at <paramref name="point"/> continues the line: same direction and size, on the baseline, near its end.</summary>
        public bool Accepts(PathPoint point, double ux, double uy, double height)
        {
            if (!IsOpen || (ux * Ux) + (uy * Uy) < 0.995 || Math.Abs(height - Height) > 0.2 * Height)
            {
                return false;
            }

            double across = ((point.X - Origin.X) * Vx) + ((point.Y - Origin.Y) * Vy);
            double along = Along(point);
            return Math.Abs(across) < 0.25 * Height && along > End - (0.5 * Height) && along < End + (1.5 * Height);
        }
    }
}
