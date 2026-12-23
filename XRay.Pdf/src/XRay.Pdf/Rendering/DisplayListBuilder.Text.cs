using XRay.Pdf.Caching;
using XRay.Pdf.Content;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Text (ISO 32000-2 §9.4.3) as glyph runs: each shown glyph's program and glyph id, its text matrix and its substitute scale, with
/// outlines interned once per program and glyph id; consecutive glyphs painted alike share one run.
/// </summary>
internal sealed partial class DisplayListBuilder
{
    private DisplayGlyphRun[] _glyphRuns = new DisplayGlyphRun[8];
    private int _glyphRunCount;
    private DisplayGlyph[] _glyphs = new DisplayGlyph[64];
    private int _glyphCount;

    // Where the open run's DrawGlyphs record is in the operations; −1 when the last operation is not a run that can grow.
    private int _runOperation = -1;

    // Outlines interned in this build: (program, glyph id) -> path index.
    private readonly Dictionary<(FontProgram Program, int GlyphId), int> _outlines = [];
    private GlyphOutline? _outline;

    // The program the last font drew with, looked up once per font per build.
    private PdfFont? _programFont;
    private FontProgram? _program;
    private FontSubstitute? _substitute;

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §9.4.3: each glyph enters the list with the glyph id its font selects (§9.6.5 for simple fonts, §9.7.4.2 and
    /// §9.7.6.3 for composite fonts) in the font's embedded program (§9.9) or, without one, in the substitute the engine's font
    /// resolvers found (§9.6.2.2), scaled horizontally to the width the PDF gives the glyph; a glyph name the substitute
    /// draws as several glyphs (Adobe Glyph List specification §2, as <c>f_i</c>) enters as its components side by side, together
    /// scaled to that width. Its text matrix places it
    /// (§9.4.4); its rendering mode (§9.3.6) decides whether the run fills with the nonstroking colour, strokes with the stroking
    /// colour and line parameters, both, or neither (mode 3, kept for hit-testing). A Pattern colour (§8.7.3.1, §8.7.4.1) paints the
    /// glyph's outline as a path in that pattern, in the run's place in the order: the fill before the run, the stroke after it.
    /// </para>
    /// <para>
    /// A Type 3 glyph (§9.6.4) adds nothing here: its description enters the list as what it paints, through
    /// <see cref="BeginType3Glyph"/> (<c>DisplayListBuilder.Type3.cs</c>). The clip of modes 4 to 7 is recorded at the end of the
    /// text object (<c>DisplayListBuilder.TextClips.cs</c>).
    /// </para>
    /// </remarks>
    public override void ShowGlyph(in GlyphEvent glyph, ContentContext context)
    {
        NoteType3Text();
        RecordText(glyph, context);
        if (glyph.Font is not { } font || font is PdfType3Font)
        {
            return;
        }

        FontProgram? program = SelectGlyph(font, glyph.CharacterCode, glyph.SourceBytes[glyph.SourceIndex..], out int glyphId, out double scale, out int[]? components);
        ref readonly GraphicsState state = ref context.State;
        TextRenderingMode mode = glyph.RenderingMode;
        bool fills = mode is TextRenderingMode.Fill or TextRenderingMode.FillStroke or TextRenderingMode.FillClip or TextRenderingMode.FillStrokeClip;
        bool strokes = mode is TextRenderingMode.Stroke or TextRenderingMode.FillStroke or TextRenderingMode.StrokeClip or TextRenderingMode.FillStrokeClip;
        bool fillsPattern = fills && state.FillColor.ColorSpace.Family == PdfColorSpaceFamily.Pattern;
        bool strokesPattern = strokes && state.StrokeColor.ColorSpace.Family == PdfColorSpaceFamily.Pattern;
        ColorConversion conversion = ColorConversion.FromState(state, DeviceColorModel.Rgb);

        // §9.3.8: with text knockout on, the glyphs of a text object are the elements of one non-isolated knockout group.
        if (fills || strokes)
        {
            OpenTextGroup(state, context.DefaultColorSpaces, fills, strokes);
        }

        // §11.7.4.4: a glyph both filled and stroked is one object, as if in a non-isolated knockout group.
        int group = fills && strokes ? OpenFillAndStrokeGroup(state, context.DefaultColorSpaces, default) : -1;
        int firstGlyph = _glyphCount;
        AddGlyphs(program, glyphId, scale, components, glyph.TextMatrix, context.Document.Caches);
        if (fillsPattern)
        {
            PaintGlyphsInPattern(firstGlyph, program, stroke: false, context);
        }

        // A run's own paints are its plain colours; one painted in patterns only stays in the list for what reads positions from it.
        fills &= !fillsPattern;
        strokes &= !strokesPattern;
        SetCompositing(state, context);
        if (!ContinuesRun(program, mode, fills, strokes, state, context.DefaultColorSpaces, conversion))
        {
            int fill = fills ? AddColor(state.FillColor, context.DefaultColorSpaces, conversion) : -1;
            int stroke = strokes ? AddStroke(AddColor(state.StrokeColor, context.DefaultColorSpaces, conversion), state) : -1;
            SetTransform(state.Ctm);
            _runOperation = _operationCount;
            AddOperation(new DisplayOperation(DisplayOperationKind.DrawGlyphs, default, _glyphRunCount, 0));
            Append(ref _glyphRuns, ref _glyphRunCount, new DisplayGlyphRun(program, program?.FontMatrix ?? Matrix.Identity, mode, firstGlyph, 0, fill, stroke));
        }

        ref DisplayGlyphRun run = ref _glyphRuns[_glyphRunCount - 1];
        run = run with { GlyphCount = run.GlyphCount + _glyphCount - firstGlyph };
        if (strokesPattern)
        {
            PaintGlyphsInPattern(firstGlyph, program, stroke: true, context);
        }

        CloseGlyphGroup(group, firstGlyph, state);
        NoteTextGroupGlyph(firstGlyph, state, strokes || strokesPattern);
    }

    /// <summary>Adds the glyph or glyphs a shown code draws to the glyph table, after those of the run recorded last.</summary>
    private void AddGlyphs(FontProgram? program, int glyphId, double scale, int[]? components, in Matrix textMatrix, DocumentCaches caches)
    {
        if (components is null)
        {
            // A substitute's missing glyph is not the font's: a code it has no glyph for draws nothing rather than its .notdef box.
            int outline = _substitute is not null && glyphId == 0 ? InternPath(default) : InternOutline(program, glyphId, caches);
            Append(ref _glyphs, ref _glyphCount, new DisplayGlyph(glyphId, textMatrix, scale, outline));
            return;
        }

        // A name the substitute draws as several glyphs (Adobe Glyph List specification §2): each component starts where the one before
        // it ends, at the substitute's advances stretched by the same scale, so together they fill the width the PDF gives the code.
        double offset = 0;
        foreach (int component in components)
        {
            Matrix placed = offset == 0 ? textMatrix : Matrix.CreateTranslation(offset, 0) * textMatrix;
            Append(ref _glyphs, ref _glyphCount, new DisplayGlyph(component, placed, scale, InternOutline(program, component, caches)));
            offset += _substitute!.GetWidth(component) * scale / 1000;
        }
    }

    /// <summary>
    /// Records the fill or the stroke of the glyphs from <paramref name="first"/> on in the pattern the nonstroking or the stroking
    /// colour selects: each outline as a path painted with the pattern, like any path.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §8.7.3.1: text-showing operators "use the designated pattern to tile the areas to be painted"; §8.7.4.1: a shading
    /// pattern paints them likewise. The pattern stays in its own space whatever the text matrix is (§8.7.2). A fill takes the
    /// outline in glyph space, shared with the run's; a stroke takes it in user space, where the line width applies (§9.3.6). A
    /// contour of a single point (a TrueType anchor) is left out, as it paints nothing in a glyph.
    /// </para>
    /// </remarks>
    private void PaintGlyphsInPattern(int first, FontProgram? program, bool stroke, ContentContext context)
    {
        ref readonly GraphicsState state = ref context.State;
        ref readonly PdfColor color = ref stroke ? ref state.StrokeColor : ref state.FillColor;
        bool tiling = context.GetPattern(color) is PdfTilingPattern;
        int paint = tiling ? AddTilingPaint(color, context) : AddPatternShading(color, context);
        if (program is null || paint < 0)
        {
            return;
        }

        DisplayOperationKind kind = (stroke, tiling) switch
        {
            (false, false) => DisplayOperationKind.FillPathWithShading,
            (false, true) => DisplayOperationKind.FillPathWithTilingPattern,
            (true, false) => DisplayOperationKind.StrokePathWithShading,
            (true, true) => DisplayOperationKind.StrokePathWithTilingPattern,
        };
        int second = stroke ? AddStroke(paint, state) : paint;
        for (int index = first; index < _glyphCount; index++)
        {
            DisplayGlyph glyph = _glyphs[index];
            Matrix toUser = program.FontMatrix * Matrix.CreateScale(glyph.HorizontalScale, 1) * glyph.TextMatrix;
            _textClipVerbCount = 0;
            _textClipPointCount = 0;
            AppendGlyphOutline(glyph.Outline, stroke ? toUser : Matrix.Identity);
            if (_textClipVerbCount == 0)
            {
                continue;
            }

            int path = InternPath(new PathView(_textClipVerbs.AsSpan(0, _textClipVerbCount), _textClipPoints.AsSpan(0, _textClipPointCount)));
            SetPatternCompositing(color, context, stroke);
            SetTransform(stroke ? state.Ctm : toUser * state.Ctm);
            AddOperation(new DisplayOperation(kind, FillRule.NonZero, path, second));
        }
    }

    /// <summary>Closes the implicit group of a filled and stroked glyph, bounded by the glyphs' outlines and the stroke's reach.</summary>
    private void CloseGlyphGroup(int group, int firstGlyph, in GraphicsState state)
    {
        if (group >= 0)
        {
            CloseFillAndStrokeGroup(group, GlyphBounds(firstGlyph, state));
        }
    }

    /// <summary>
    /// The bounds, in user space, of the glyphs of the run recorded last from <paramref name="firstGlyph"/> on: their outlines widened
    /// by the stroke's reach when they are stroked; the default rectangle when they have no finite outline.
    /// </summary>
    private PdfRectangle GlyphBounds(int firstGlyph, in GraphicsState state, bool strokes = true)
    {
        DisplayGlyphRun run = _glyphRuns[_glyphRunCount - 1];
        double left = double.PositiveInfinity;
        double bottom = double.PositiveInfinity;
        double right = double.NegativeInfinity;
        double top = double.NegativeInfinity;
        for (int index = firstGlyph; index < _glyphCount; index++)
        {
            DisplayGlyph glyph = _glyphs[index];
            Matrix font = glyph.HorizontalScale == 1 ? run.FontMatrix : run.FontMatrix * Matrix.CreateScale(glyph.HorizontalScale, 1);
            Matrix toUser = font * glyph.TextMatrix;
            DisplayPath outline = _paths[glyph.Outline];
            foreach (PathPoint point in _points.AsSpan(outline.PointStart, outline.PointCount))
            {
                PathPoint mapped = toUser.Transform(point);
                left = Math.Min(left, mapped.X);
                right = Math.Max(right, mapped.X);
                bottom = Math.Min(bottom, mapped.Y);
                top = Math.Max(top, mapped.Y);
            }
        }

        double reach = strokes ? StrokeReach(state) : 0;
        return double.IsFinite(left + right + bottom + top)
            ? new PdfRectangle(left - reach, bottom - reach, right + reach, top + reach)
            : default;
    }

    /// <summary>
    /// Selects the glyph a shown code draws: the program (embedded, else the substitute), the glyph id in it, and the horizontal scale
    /// that fits a substitute's glyph to the PDF width; or, for a code the substitute draws as several glyphs, those glyphs and the
    /// scale that fits them together to the PDF width.
    /// </summary>
    private FontProgram? SelectGlyph(PdfFont font, uint code, ReadOnlySpan<byte> source, out int glyphId, out double scale, out int[]? components)
    {
        scale = 1;
        components = null;
        if (!ReferenceEquals(font, _programFont))
        {
            _programFont = font;
            (_program, _substitute) = font switch
            {
                PdfType0Font { DescendantFont: { } descendant } => descendant.Program is { } embedded ? (embedded, null) : (descendant.Substitute?.Program, descendant.Substitute),
                PdfType0Font => (null, null),
                PdfSimpleFont simple => simple.Program is { } embedded ? (embedded, null) : (simple.Substitute?.Program, simple.Substitute),
                _ => (null, null),
            };
        }

        double width;
        switch (font)
        {
            case PdfType0Font composite:
                CidGlyph cid = composite.ReadGlyph(source);
                glyphId = cid.GlyphId;
                width = composite.IsVertical ? 0 : cid.Width;
                break;
            case PdfSimpleFont simple when _substitute is not null:
                glyphId = simple.GetSubstituteGlyphId((byte)code, out components);
                width = simple.GetWidth((byte)code);
                break;
            case PdfTrueTypeFont trueType:
                glyphId = trueType.GetGlyphId((byte)code);
                width = trueType.GetWidth((byte)code);
                break;
            case PdfType1Font type1:
                glyphId = type1.GetGlyphId((byte)code);
                width = type1.GetWidth((byte)code);
                break;
            default:
                glyphId = 0;
                return null;
        }

        if (_substitute is { } substitute && width > 0)
        {
            double substituteWidth = 0;
            if (components is null)
            {
                substituteWidth = substitute.GetWidth(glyphId);
            }
            else
            {
                foreach (int component in components)
                {
                    substituteWidth += substitute.GetWidth(component);
                }
            }

            if (substituteWidth > 0 && double.IsFinite(width / substituteWidth))
            {
                scale = width / substituteWidth;
            }
        }

        return _program;
    }

    /// <summary>
    /// Returns the index of a glyph's outline in the path table: interned earlier in the build, else copied from the document's glyph
    /// cache, else extracted from the program and offered to that cache.
    /// </summary>
    private int InternOutline(FontProgram? program, int glyphId, DocumentCaches caches)
    {
        if (program is null)
        {
            return InternPath(default);
        }

        if (_outlines.TryGetValue((program, glyphId), out int known))
        {
            return known;
        }

        int index;
        if (caches.Glyphs.TryGet((program, glyphId), out GlyphOutlineEntry? cached))
        {
            index = InternPath(cached.Path);
        }
        else
        {
            _outline ??= new GlyphOutline();
            GlyphOutlineStatus status = program.GetOutline(glyphId, _outline);
            PathView path = status == GlyphOutlineStatus.Complete ? _outline.Path : default;
            index = InternPath(path);
            if (GlyphOutlineEntry.BytesOf(path) <= caches.Glyphs.Budget)
            {
                caches.Glyphs.Add((program, glyphId), new GlyphOutlineEntry(path.Verbs.ToArray(), path.Points.ToArray()));
            }
        }

        _outlines[(program, glyphId)] = index;
        return index;
    }

    /// <summary>Whether the glyph can join the run recorded last: nothing came after it and it is painted exactly alike.</summary>
    private bool ContinuesRun(
        FontProgram? program,
        TextRenderingMode mode,
        bool fills,
        bool strokes,
        in GraphicsState state,
        PdfDefaultColorSpaces defaults,
        ColorConversion conversion)
    {
        if (_runOperation < 0 || _runOperation != _operationCount - 1 || Relative(state.Ctm) != _current)
        {
            return false;
        }

        DisplayGlyphRun run = _glyphRuns[_glyphRunCount - 1];
        if (!ReferenceEquals(run.Program, program) || run.Mode != mode || (run.FillColor >= 0) != fills || (run.Stroke >= 0) != strokes)
        {
            return false;
        }

        if (fills && !SameColor(run.FillColor, state.FillColor, defaults, conversion))
        {
            return false;
        }

        if (strokes)
        {
            DisplayStroke stroke = _strokes[run.Stroke];
            if (!SameColor(stroke.ColorIndex, state.StrokeColor, defaults, conversion)
                || stroke.LineWidth != state.LineWidth
                || stroke.LineCap != state.LineCap
                || stroke.LineJoin != state.LineJoin
                || stroke.MiterLimit != state.MiterLimit
                || stroke.DashPhase != state.DashPhase
                || stroke.StrokeAdjustment != state.StrokeAdjustment
                || !_dashes.AsSpan(stroke.DashStart, stroke.DashCount).SequenceEqual(state.DashArray))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the colour table entry at <paramref name="index"/> is this colour, with these defaults and this conversion.</summary>
    private bool SameColor(int index, in PdfColor color, PdfDefaultColorSpaces defaults, ColorConversion conversion)
    {
        DisplayColorEntry entry = _colors[index];
        return ReferenceEquals(entry.ColorSpace, color.ColorSpace)
            && ReferenceEquals(entry.DefaultColorSpaces, defaults)
            && entry.Conversion == conversion
            && _components.AsSpan(entry.ComponentStart, entry.ComponentCount).SequenceEqual(color.Components);
    }

    /// <summary>Forgets the glyph runs, the interned outlines and the fonts looked up, keeping the tables' capacity.</summary>
    private void ResetText()
    {
        Array.Clear(_glyphRuns, 0, _glyphRunCount);
        _glyphRunCount = 0;
        _glyphCount = 0;
        _runOperation = -1;
        _outlines.Clear();
        _programFont = null;
        _program = null;
        _substitute = null;
    }
}
