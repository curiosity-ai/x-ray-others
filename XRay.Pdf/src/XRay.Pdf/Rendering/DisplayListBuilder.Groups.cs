using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Transparency groups (ISO 32000-2 §11.4): group XObjects (§11.6.6), the page group (§11.4.7) and the implicit knockout groups of a
/// combined fill and stroke (§11.7.4.4) and of a text object (§9.3.8) become <see cref="DisplayOperationKind.DrawGroup"/> records whose content is the operations
/// that follow, up to the group's end.
/// </summary>
internal sealed partial class DisplayListBuilder
{
    private static readonly CosName GroupName = new("Group");
    private static readonly CosName GroupSubtypeName = new("S");
    private static readonly CosName TransparencyName = new("Transparency");
    private static readonly CosName KnockoutName = new("K");
    private static readonly CosName GroupColorSpaceName = new("CS");

    private DisplayGroupEntry[] _groups = new DisplayGroupEntry[4];
    private int _groupCount;

    // The open groups of transparency group XObjects, innermost last (indexes into _groups).
    private int[] _openForms = new int[8];
    private int _openFormCount;

    // Whether the page group being recorded comes from a Group entry of the page dictionary.
    private bool _pageGroupDeclared;

    // Whether anything recorded so far composites with a blend mode other than Normal (a paint, a group's result, a tiling cell).
    private bool _blends;

    // The open implicit group of a text object (§9.3.8), or −1; the CTM it was opened under, the glyphs shown in it and their bounds.
    private int _textGroup = -1;
    private Matrix _textGroupCtm;
    private int _textGroupGlyphs;
    private PdfRectangle _textGroupBounds;

    // The text objects being shown, innermost last (a Type 3 glyph description can hold one of its own): text knockout at BT.
    private bool[] _textObjects = new bool[4];
    private int _textObjectCount;

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §11.6.6: a transparency group XObject opens a group with the attributes of its group dictionary (I, K, and CS when
    /// isolated) and the nonstroking alpha, blend mode and soft mask at <c>Do</c>, which composite its result (§11.6.4.3: the mask
    /// applies to the group as a whole); its content (from the implicit save the form runs in) follows. A form without a transparency group paints as before, without one (§8.10.3).
    /// </remarks>
    public override ContentVisit BeginForm(in FormEvent form, ContentContext context)
    {
        CloseTextGroup();
        if (!form.IsTransparencyGroup)
        {
            return ContentVisit.Enter;
        }

        _blends |= form.BlendMode != BlendMode.Normal;

        PdfDocument document = context.Document;
        PdfColorSpace? space = form.IsIsolated ? BlendingSpace(form.GroupColorSpace, document, form.Reference) : null;
        ref readonly GraphicsState state = ref context.State;
        int softMask = SoftMaskIndex(form.SoftMask, form.SoftMaskMatrix, form.AlphaIsShape, context);
        int group = OpenGroup(new DisplayGroupEntry(
            DisplayGroupKind.Transparency,
            form.IsIsolated,
            form.IsKnockout,
            space,
            context.DefaultColorSpaces,
            ColorConversion.FromState(state, DeviceColorModel.Rgb),
            form.FillAlpha,
            form.BlendMode,
            form.HasBoundingBox,
            form.BoundingBox,
            Relative(form.Matrix * state.Ctm),
            0,
            0,
            softMask,
            form.AlphaIsShape && form.FillAlpha < 1));
        Append(ref _openForms, ref _openFormCount, group);
        return ContentVisit.Enter;
    }

    /// <inheritdoc/>
    public override void EndForm(in FormEvent form, ContentContext context)
    {
        if (form.IsTransparencyGroup && _openFormCount > 0)
        {
            CloseGroup(_openForms[--_openFormCount]);
        }
    }

    /// <summary>
    /// Opens the page group (§11.4.7): always isolated; with a transparency <c>Group</c> in the page dictionary, knockout as its
    /// <c>K</c> says and blending in its <c>CS</c>; without one, a plain isolated group in the backend's space. The content follows
    /// inside a save, closed by <see cref="ClosePageGroup"/>.
    /// </summary>
    /// <returns>The group's index.</returns>
    /// <remarks>
    /// The annotations of the page are recorded after the group closes, so they composite over its result (§12.5.5: an appearance is
    /// painted onto the page, over its content).
    /// </remarks>
    internal int OpenPageGroup(PdfPage page, PdfDocument document)
    {
        bool knockout = false;
        PdfColorSpace? space = null;
        _pageGroupDeclared = false;
        if (document.Resolve(page.Dictionary.TryGetValue(GroupName, out CosObject? value) ? value : null) is CosDictionary group
            && TransparencyName.Equals(document.Resolve(group.TryGetValue(GroupSubtypeName, out CosObject? subtype) ? subtype : null)))
        {
            _pageGroupDeclared = true;
            knockout = document.Resolve(group.TryGetValue(KnockoutName, out CosObject? k) ? k : null) is CosBoolean { Value: true };
            space = group.TryGetValue(GroupColorSpaceName, out CosObject? cs)
                ? BlendingSpace(document.ColorSpaces.Get(cs, page.Reference), document, page.Reference)
                : null;
        }

        int index = OpenGroup(new DisplayGroupEntry(
            DisplayGroupKind.Page,
            IsIsolated: true,
            knockout,
            space,
            document.ColorSpaces.GetDefaults(page.Resources),
            new ColorConversion { Target = DeviceColorModel.Rgb, Intent = RenderingIntent.RelativeColorimetric },
            Opacity: 1,
            BlendMode.Normal,
            HasBoundingBox: false,
            default,
            Matrix.Identity,
            0,
            0));
        Save();
        return index;
    }

    /// <summary>
    /// Closes the page group opened by <see cref="OpenPageGroup"/>. The group of a page without a <c>Group</c> entry is kept only
    /// when its content blends: content that composites in the Normal mode alone gives the same color painted straight onto the page
    /// as composited in an isolated group and then onto the page (§11.4.5), so its group is taken out of the list again.
    /// </summary>
    internal void ClosePageGroup(int group)
    {
        if (group < 0)
        {
            return;
        }

        CloseTextGroup();
        if (_pageGroupDeclared || _blends || !TryDissolveGroup(group))
        {
            Restore();
            CloseGroup(group);
        }
    }

    /// <summary>Notes a text object's start (<c>BT</c>): text knockout is the one in force here, whatever <c>gs</c> sets inside.</summary>
    /// <remarks>ISO 32000-2 §9.3.8.</remarks>
    public override void BeginText(ContentContext context) => Append(ref _textObjects, ref _textObjectCount, context.State.TextKnockout);

    /// <summary>Ends a text object (<c>ET</c>): its implicit group closes before the clip of rendering modes 4 to 7 is recorded.</summary>
    public override void EndText(ContentContext context)
    {
        CloseTextGroup();
        if (_textObjectCount > 0)
        {
            _textObjectCount--;
        }
    }

    /// <summary>
    /// Opens the implicit group of the text object being shown (§9.3.8) before a glyph that needs it, when none is open: a
    /// non-isolated knockout group composited at alpha 1 with Normal and no soft mask, in which each glyph is one element. The
    /// glyphs keep the alpha constants, the blend mode and the soft mask they are painted with; the content follows inside a save.
    /// </summary>
    /// <remarks>
    /// Needed only when a glyph is not opaque in the Normal mode (opaque glyphs replace one another either way). Not opened outside
    /// a text object, with text knockout off, or inside a Type 3 glyph description, whose glyphs are painted as the objects of their
    /// descriptions. A group that turns out to hold fewer than two glyphs is taken out of the list again when it closes.
    /// </remarks>
    private void OpenTextGroup(in GraphicsState state, PdfDefaultColorSpaces defaults, bool fills, bool strokes)
    {
        if (_textGroup >= 0 && state.Ctm != _textGroupCtm)
        {
            // Not possible in a well-formed text object (cm is not a text operator): the bounds are in one user space.
            CloseTextGroup();
        }

        if (_textGroup >= 0
            || _textObjectCount == 0
            || !_textObjects[_textObjectCount - 1]
            || _type3FrameCount > 0
            || !((fills && state.FillAlpha < 1) || (strokes && state.StrokeAlpha < 1) || state.BlendMode != BlendMode.Normal || state.SoftMask is not null))
        {
            return;
        }

        _textGroupCtm = state.Ctm;
        _textGroupGlyphs = 0;
        _textGroupBounds = default;
        _textGroup = OpenGroup(new DisplayGroupEntry(
            DisplayGroupKind.Text,
            IsIsolated: false,
            IsKnockout: true,
            ColorSpace: null,
            defaults,
            ColorConversion.FromState(state, DeviceColorModel.Rgb),
            Opacity: 1,
            BlendMode.Normal,
            HasBoundingBox: true,
            default,
            Relative(state.Ctm),
            0,
            0));
        Save();
    }

    /// <summary>Counts the glyphs from <paramref name="firstGlyph"/> on as one element of the open text group and widens its bounds by them.</summary>
    private void NoteTextGroupGlyph(int firstGlyph, in GraphicsState state, bool strokes)
    {
        if (_textGroup < 0)
        {
            return;
        }

        PdfRectangle bounds = GlyphBounds(firstGlyph, state, strokes);
        if (bounds != default)
        {
            _textGroupBounds = _textGroupBounds == default
                ? bounds
                : new PdfRectangle(
                    Math.Min(_textGroupBounds.Left, bounds.Left),
                    Math.Min(_textGroupBounds.Bottom, bounds.Bottom),
                    Math.Max(_textGroupBounds.Right, bounds.Right),
                    Math.Max(_textGroupBounds.Top, bounds.Top));
        }

        _textGroupGlyphs++;
    }

    /// <summary>Closes the open text group, if any; one that held fewer than two glyphs had nothing to knock out and leaves the list.</summary>
    private void CloseTextGroup()
    {
        if (_textGroup < 0)
        {
            return;
        }

        int group = _textGroup;
        _textGroup = -1;
        if (_textGroupGlyphs < 2 && TryDissolveGroup(group))
        {
            return;
        }

        Restore();
        _groups[group] = _groups[group] with { BoundingBox = _textGroupBounds };
        CloseGroup(group);
    }

    /// <summary>
    /// Opens the implicit group of a combined fill and stroke (§11.7.4.4) when it changes the result: a non-isolated knockout group
    /// composited at alpha 1 with Normal, needed only when an alpha is below 1 or the blend mode is not Normal (an opaque stroke in
    /// the Normal mode over its fill is the same either way). The content follows inside a save.
    /// </summary>
    /// <returns>The group's index, or −1 when no group is needed.</returns>
    /// <remarks>Overprint (the first case of §11.7.4.4) is not simulated, so the knockout case always applies.</remarks>
    private int OpenFillAndStrokeGroup(in GraphicsState state, PdfDefaultColorSpaces defaults, PdfRectangle bounds)
    {
        if (state.StrokeAlpha >= 1 && state.FillAlpha >= 1 && state.BlendMode == BlendMode.Normal)
        {
            return -1;
        }

        int index = OpenGroup(new DisplayGroupEntry(
            DisplayGroupKind.FillAndStroke,
            IsIsolated: false,
            IsKnockout: true,
            ColorSpace: null,
            defaults,
            ColorConversion.FromState(state, DeviceColorModel.Rgb),
            Opacity: 1,
            BlendMode.Normal,
            HasBoundingBox: true,
            bounds,
            Relative(state.Ctm),
            0,
            0));
        Save();
        return index;
    }

    /// <summary>Closes a group opened by <see cref="OpenFillAndStrokeGroup"/>, replacing its bounds when <paramref name="bounds"/> is given.</summary>
    private void CloseFillAndStrokeGroup(int group, PdfRectangle? bounds = null)
    {
        if (group < 0)
        {
            return;
        }

        Restore();
        if (bounds is { } box)
        {
            _groups[group] = _groups[group] with { BoundingBox = box };
        }

        CloseGroup(group);
    }

    /// <summary>The reach of a stroke beyond its path in user space: half the line width times the largest corner or cap extension.</summary>
    private static double StrokeReach(in GraphicsState state)
    {
        double factor = state.LineJoin == LineJoin.Miter ? Math.Max(state.MiterLimit, Math.Sqrt(2)) : Math.Sqrt(2);
        double reach = Math.Abs(state.LineWidth) / 2 * factor;
        return double.IsFinite(reach) ? reach : 0;
    }

    /// <summary>The bounds of a path's points (its control polygon holds every curve), widened by <paramref name="reach"/>.</summary>
    private static PdfRectangle Bounds(ReadOnlySpan<PathPoint> points, double reach)
    {
        if (points.IsEmpty)
        {
            return default;
        }

        double left = double.PositiveInfinity;
        double bottom = double.PositiveInfinity;
        double right = double.NegativeInfinity;
        double top = double.NegativeInfinity;
        foreach (PathPoint point in points)
        {
            left = Math.Min(left, point.X);
            right = Math.Max(right, point.X);
            bottom = Math.Min(bottom, point.Y);
            top = Math.Max(top, point.Y);
        }

        return new PdfRectangle(left - reach, bottom - reach, right + reach, top + reach);
    }

    /// <summary>Records the group and its operation; the content follows.</summary>
    private int OpenGroup(in DisplayGroupEntry entry)
    {
        int index = _groupCount;
        Append(ref _groups, ref _groupCount, entry with { Start = _operationCount + 1, End = _operationCount + 1 });
        AddOperation(new DisplayOperation(DisplayOperationKind.DrawGroup, default, index, 0));
        return index;
    }

    /// <summary>Ends a group's content; a group whose content painted nothing (its save and restore dropped) is dropped with its record.</summary>
    private void CloseGroup(int index)
    {
        ref DisplayGroupEntry entry = ref _groups[index];
        if (_operationCount <= entry.Start)
        {
            // Nothing painted: the group was the last record and the last group.
            _operationCount = entry.Start - 1;
            _groupCount = index;
            return;
        }

        entry = entry with { End = _operationCount };
    }

    /// <summary>
    /// Takes a group that changes nothing out of the list, with the save its content follows: the content stays, recorded as if the
    /// group had never been opened, so a backend never sees the group and the content stays cullable piece by piece.
    /// </summary>
    /// <returns>Whether the group left the list; <see langword="false"/> when its save is not the innermost one open, so it must close as a group.</returns>
    private bool TryDissolveGroup(int index)
    {
        const int removed = 2;
        int at = _groups[index].Start - 1;
        if (_savedAtCount == 0 || _savedAt[_savedAtCount - 1] != at + 1)
        {
            return false;
        }

        // The save is forgotten, not restored: the backend holds what the content left, and so do the builder's records of it.
        _savedCount--;
        _savedAtCount--;
        DiscardSavedCompositing();

        // The group's record and its save: the two operations before the content.
        Array.Copy(_operations, at + removed, _operations, at, _operationCount - at - removed);
        _operationCount -= removed;
        if (_runOperation > at)
        {
            _runOperation -= removed;
        }

        // Groups recorded inside it keep their indexes in the table and move with their content.
        for (int inner = index + 1; inner < _groupCount; inner++)
        {
            ref DisplayGroupEntry entry = ref _groups[inner];
            entry = entry with { Start = entry.Start - removed, End = entry.End - removed };
        }

        if (index == _groupCount - 1)
        {
            _groupCount = index;
        }
        else
        {
            // The entry stays, referenced by no record.
            _groups[index] = _groups[index] with { Start = at, End = at };
        }

        return true;
    }

    /// <summary>
    /// Returns the group colour space if it can be a blending colour space (§11.3.4: DeviceGray, DeviceRGB, DeviceCMYK, CalGray,
    /// CalRGB, ICCBased gray, RGB and CMYK), else <see langword="null"/> with <c>GroupColorSpaceInvalid</c>: the group then blends
    /// in its parent's space.
    /// </summary>
    private static PdfColorSpace? BlendingSpace(PdfColorSpace? space, PdfDocument document, CosReference? owner)
    {
        bool valid = space switch
        {
            null => true,
            { Family: PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb or PdfColorSpaceFamily.DeviceCmyk } => true,
            { Family: PdfColorSpaceFamily.CalGray or PdfColorSpaceFamily.CalRgb } => true,
            PdfIccBasedColorSpace icc => icc.ComponentCount is 1 or 3 or 4 && !icc.IsLabProfile,
            _ => false,
        };
        if (valid)
        {
            return space;
        }

        document.DiagnosticSink.ReportOnce(
            ColorDiagnostics.GroupColorSpaceInvalid,
            DiagnosticSeverity.Warning,
            $"A transparency group's colour space ({space!.Family}) cannot be a blending colour space (§11.3.4); the group blends in its parent's.",
            offset: null,
            owner);
        return null;
    }

    /// <summary>Forgets the groups, releasing the colour spaces they referenced.</summary>
    private void ResetGroups()
    {
        Array.Clear(_groups, 0, _groupCount);
        _groupCount = 0;
        _openFormCount = 0;
        _blends = false;
        _pageGroupDeclared = false;
        _textGroup = -1;
        _textObjectCount = 0;
    }
}
