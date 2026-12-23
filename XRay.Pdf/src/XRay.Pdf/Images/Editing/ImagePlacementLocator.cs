using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Images.Editing;

/// <summary>
/// One step of the path from a page's content to the stream that paints a placement: the form the step runs (none for the page), the
/// resources it ran with, and the number of the operator in its content that paints the placement or the next form.
/// </summary>
internal readonly record struct PlacementStep(PdfFormXObject? Form, CosDictionary? Resources, int Operator);

/// <summary>
/// Runs a page's content again to find a placement <see cref="PdfPage.ExtractImages()"/> returned: the paint whose image,
/// resource name or inline flag, CTM and flags equal the placement's, counted among equal paints so that stacked duplicates are told
/// apart (<see cref="ExtractedImage.Occurrence"/>). Forms are entered, and the path of <c>Do</c>s that leads to the paint is recorded.
/// </summary>
/// <remarks>
/// ISO 32000-2 §8.9.4, §8.9.5, §8.9.7, §8.10.1 and §14.8.2.2. The flags are worked out as <see cref="ImageExtractor"/> works them out
/// (hidden, inside an <c>Artifact</c> sequence, an image mask), with hidden content reported, so a placement extracted with any
/// options is found. One content pass; nothing allocated per operator.
/// </remarks>
internal sealed class ImagePlacementLocator(ExtractedImage placement) : ContentProcessor
{
    private readonly ExtractedImage _placement = placement;
    private readonly int[] _counts = new int[ContentOptions.DefaultMaxNestingDepth + 2];
    private readonly List<(PdfFormXObject Form, CosDictionary? Resources, int Operator)> _forms = [];
    private int _seen;
    private int _markedDepth;
    private int _artifactDepth;

    /// <inheritdoc/>
    public override ContentEvents Events =>
        ContentEvents.Images | ContentEvents.MarkedContent | ContentEvents.Forms | ContentEvents.Operators | ContentEvents.HiddenContent;

    /// <summary>Gets the path to the placement's paint, page first, or <see langword="null"/> when the run did not paint it.</summary>
    public List<PlacementStep>? Path { get; private set; }

    /// <summary>Gets a value indicating whether the placement is painted where no path of form <c>Do</c>s leads (a pattern cell, a soft mask, a glyph).</summary>
    public bool Unreachable { get; private set; }

    /// <inheritdoc/>
    public override void BeginRun(ContentContext context)
    {
        Array.Clear(_counts);
        _forms.Clear();
        _seen = 0;
        _markedDepth = 0;
        _artifactDepth = 0;
        Path = null;
        Unreachable = false;
    }

    /// <inheritdoc/>
    public override void VisitOperator(in ContentOperator op, ContentContext context)
    {
        if (context.Depth < _counts.Length)
        {
            _counts[context.Depth]++;
        }
    }

    /// <inheritdoc/>
    public override ContentVisit BeginForm(in FormEvent form, ContentContext context)
    {
        if (Path is not null || form.Form is not { } view || context.Depth + 1 >= _counts.Length)
        {
            return ContentVisit.Skip;
        }

        _forms.Add((view, form.Resources, _counts[context.Depth] - 1));
        _counts[context.Depth + 1] = 0;
        return ContentVisit.Enter;
    }

    /// <inheritdoc/>
    public override void EndForm(in FormEvent form, ContentContext context)
    {
        if (_forms.Count > 0)
        {
            _forms.RemoveAt(_forms.Count - 1);
        }
    }

    /// <inheritdoc/>
    public override void BeginMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        _markedDepth++;
        if (_artifactDepth == 0 && mc.Tag.SequenceEqual("Artifact"u8))
        {
            _artifactDepth = _markedDepth;
        }
    }

    /// <inheritdoc/>
    public override void EndMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        if (_markedDepth == 0)
        {
            return;
        }

        if (_markedDepth == _artifactDepth)
        {
            _artifactDepth = 0;
        }

        _markedDepth--;
    }

    /// <inheritdoc/>
    public override void PaintImage(in ImageEvent image, ContentContext context)
    {
        if (Path is not null || Unreachable || image.Image is not { } model || !Matches(image, model) || _seen++ < _placement.Occurrence)
        {
            return;
        }

        int depth = context.Depth;
        if (depth != _forms.Count || depth >= _counts.Length)
        {
            Unreachable = true;
            return;
        }

        var path = new List<PlacementStep>(depth + 1);
        for (int level = 0; level <= depth; level++)
        {
            int @operator = level < depth ? _forms[level].Operator : _counts[depth] - 1;
            path.Add(level == 0 ? new PlacementStep(null, null, @operator) : new PlacementStep(_forms[level - 1].Form, _forms[level - 1].Resources, @operator));
        }

        Path = path;
    }

    /// <summary>Whether the paint is the placement's: the same flags, CTM, resource name and (for an image XObject) image dictionary.</summary>
    private bool Matches(in ImageEvent image, PdfImage model)
    {
        var flags = ExtractedImageFlags.None;
        if (image.IsInline)
        {
            flags |= ExtractedImageFlags.Inline;
        }

        if (image.IsImageMask || model.IsImageMask)
        {
            flags |= ExtractedImageFlags.ImageMask;
        }

        if (image.IsHidden)
        {
            flags |= ExtractedImageFlags.Hidden;
        }

        if (_artifactDepth > 0)
        {
            flags |= ExtractedImageFlags.Artifact;
        }

        if (flags != _placement.Flags || !image.Ctm.Equals(_placement.Ctm))
        {
            return false;
        }

        if (image.IsInline)
        {
            return _placement.Name is null;
        }

        return _placement.Name is { } name && name.Bytes.SequenceEqual(image.ResourceName)
            && ReferenceEquals(model.Dictionary, _placement.Image.Dictionary);
    }
}
