using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Stencil masks in a Pattern colour (ISO 32000-2 §8.9.6.2 with §8.7.3.1 and §8.7.4.1): the pattern painted over the unit square
/// through the mask's shape.
/// </summary>
/// <remarks>
/// <para>
/// A stencil mask marks the page with the current colour where its samples paint (§8.9.6.2); when that colour is a pattern, the
/// pattern tiles or shades those places (§8.7.3.1: "use the designated pattern to tile the areas to be painted"). The list needs no
/// operation of its own for it: the mask's shape is a soft mask (§11.6.5.2 NOTE, an alpha mask whose group is the stencil painted
/// through <see cref="DisplayOperationKind.FillImageMask"/>, values as shape, §11.6.4.3), and the paint is a fill of the unit square
/// (§8.9.4) with the pattern. Every backend that applies soft masks therefore paints it, with the mask resampled, smoothed
/// (Interpolate, §8.9.5.3) and anti-aliased exactly as a stencil in a plain colour is.
/// </para>
/// <para>
/// The stencil's list is built once per mask XObject per page (an inline mask has one of its own). When the graphics state holds a
/// soft mask as well, the paint goes into a non-isolated group that composites through that mask with the paint's alpha and blend
/// mode (§11.4.4 NOTE 5: such a group of one object is that object), so both masks apply.
/// </para>
/// </remarks>
internal sealed partial class DisplayListBuilder
{
    private static readonly PathVerb[] UnitSquareVerbs = [PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close];
    private static readonly PathPoint[] UnitSquarePoints = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
    private static readonly PdfRectangle UnitSquare = new(0, 0, 1, 1);

    // The stencil lists of the mask XObjects painted in a pattern so far (null for one that cannot be decoded), by stream.
    private Dictionary<object, DisplayList?>? _stencilLists;
    private DisplayListBuilder? _stencilBuilder;

    /// <summary>Records a stencil mask painted with the pattern the nonstroking colour selects.</summary>
    private void PaintStencilInPattern(in ImageEvent image, CosStream? stream, PdfImage model, ContentContext context)
    {
        ref readonly GraphicsState state = ref context.State;
        ref readonly PdfColor fill = ref state.FillColor;

        // The paint first: a pattern that paints nothing (invalid, or a cell that cannot run) needs no mask.
        bool tiling = context.GetPattern(fill) is PdfTilingPattern;
        int paint = tiling ? AddTilingPaint(fill, context) : AddPatternShading(fill, context);
        if (paint < 0 || GetStencilList(stream, model, context) is not { } stencil)
        {
            return;
        }

        var conversion = ColorConversion.FromState(state, DeviceColorModel.Rgb);
        var entry = new DisplaySoftMaskEntry(
            PdfSoftMaskType.Alpha,
            stencil,
            Relative(image.Ctm),
            ColorSpace: null,
            Backdrop: [],
            context.DefaultColorSpaces,
            conversion,
            TransferFunction: null,
            IsShape: true,
            HasBoundingBox: true,
            UnitSquare,
            IsStencil: true);
        if (_softMaskCount == 0 || _softMasks[_softMaskCount - 1] != entry)
        {
            Append(ref _softMasks, ref _softMaskCount, entry);
        }

        int mask = _softMaskCount - 1;
        int path = InternPath(new PathView(UnitSquareVerbs, UnitSquarePoints));
        var operation = new DisplayOperation(
            tiling ? DisplayOperationKind.FillPathWithTilingPattern : DisplayOperationKind.FillPathWithShading,
            FillRule.NonZero,
            path,
            paint);
        DisplayCompositing compositing = PatternCompositing(fill, context, stroke: false);
        int outer = SoftMaskIndex(state.SoftMask, state.SoftMaskMatrix, state.AlphaIsShape, context);
        SetDeviceParameters(state);
        if (outer < 0)
        {
            SetSoftMaskRecord(mask);
            SetCompositing(compositing);
            SetTransform(image.Ctm);
            AddOperation(operation);
            return;
        }

        // The state's own soft mask (§11.6.4.3) applies too: it composites the group, the stencil the paint inside it.
        int group = OpenGroup(new DisplayGroupEntry(
            DisplayGroupKind.Transparency,
            IsIsolated: false,
            IsKnockout: false,
            ColorSpace: null,
            context.DefaultColorSpaces,
            conversion,
            compositing.FillAlpha,
            compositing.BlendMode,
            HasBoundingBox: true,
            UnitSquare,
            Relative(image.Ctm),
            0,
            0,
            outer));
        Save();
        SetSoftMaskRecord(mask);
        SetCompositing(DisplayCompositing.Initial);
        SetTransform(image.Ctm);
        AddOperation(operation);
        Restore();
        CloseGroup(group);
    }

    /// <summary>Returns the stencil list of a mask, built the first time this page paints it in a pattern; null when it cannot be decoded.</summary>
    private DisplayList? GetStencilList(CosStream? stream, PdfImage model, ContentContext context)
    {
        if (stream is not null && _stencilLists is not null && _stencilLists.TryGetValue(stream, out DisplayList? known))
        {
            return known;
        }

        DisplayImageMask? mask = stream is not null && _internedMasks is not null && _internedMasks.TryGetValue(stream, out int interned)
            ? (interned < 0 ? null : _imageMasks[interned])
            : DecodeStencil(stream, model, context);
        DisplayList? list = mask is null ? null : BuildStencilList(mask, context);
        if (stream is not null)
        {
            _stencilLists ??= new Dictionary<object, DisplayList?>(ReferenceEqualityComparer.Instance);
            _stencilLists[stream] = list;
        }

        return list;
    }

    /// <summary>
    /// Builds the group of a stencil's soft mask: one isolated group over the unit square that paints the mask, so its alpha is 1
    /// where the mask paints and 0 elsewhere (§11.5.2; §11.6.4.2: an image mask's shape).
    /// </summary>
    private DisplayList BuildStencilList(DisplayImageMask mask, ContentContext context)
    {
        DisplayListBuilder child = _stencilBuilder ??= new DisplayListBuilder();
        try
        {
            var conversion = ColorConversion.FromState(GraphicsState.CreateInitial(), DeviceColorModel.Rgb);
            int group = child.OpenGroup(new DisplayGroupEntry(
                DisplayGroupKind.Transparency,
                IsIsolated: true,
                IsKnockout: false,
                ColorSpace: null,
                context.DefaultColorSpaces,
                conversion,
                Opacity: 1,
                BlendMode.Normal,
                HasBoundingBox: true,
                UnitSquare,
                Matrix.Identity,
                0,
                0));
            Append(ref child._imageMasks, ref child._imageMaskCount, mask);
            int color = child.AddColor(PdfDeviceGrayColorSpace.Instance.GetInitialColor(), context.DefaultColorSpaces, conversion);
            child.AddOperation(new DisplayOperation(DisplayOperationKind.FillImageMask, default, 0, color));
            child.CloseGroup(group);
            return child.ToDisplayList(context.Document);
        }
        finally
        {
            child.Reset();
        }
    }

    /// <summary>Forgets the stencil lists.</summary>
    private void ResetStencils() => _stencilLists?.Clear();
}
