using XRay.Pdf.Annotations;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Content;

/// <summary>
/// Decides whether a page involves transparency by the method of ISO 32000-2 Annex Q: a content processor that checks the graphics
/// state of every graphical element (Q.2), every form XObject (Q.3), image XObject (Q.4) and Type 3 glyph description (Q.5) the
/// page's content and its annotations' appearance streams reach.
/// </summary>
/// <remarks>
/// <para>
/// Q.2: an element is involved in transparency when its graphics state has a soft mask dictionary, a <c>ca</c> or <c>CA</c> below 1,
/// or a blend mode other than Normal (both alpha constants count for every element, as the annex lists them). An element painted
/// with a tiling pattern has the pattern's cell processed as a form XObject; a shading pattern's own <c>ExtGState</c> is part of the
/// state its paint is made with (§8.7.4.1, §11.6.7), so it is checked too.
/// </para>
/// <para>
/// Q.3: a form XObject whose <c>Group</c> has <c>S</c> <c>Transparency</c> is transparency wherever it is placed, and its content
/// is processed as page content. Q.4: an image with an <c>SMask</c> stream or an <c>SMaskInData</c> above 0. Q.5: every glyph
/// description in the <c>CharProcs</c> of a Type 3 font that text is drawn with, shown or not.
/// </para>
/// <para>
/// The answer does not depend on what a viewer shows: content hidden by optional content is checked like the rest, and so is every
/// appearance stream of every annotation (normal, rollover and down, every state).
/// </para>
/// </remarks>
internal sealed class TransparencyDetector : ContentProcessor
{
    private static readonly CosName SMaskName = new("SMask");
    private static readonly CosName SMaskInDataName = new("SMaskInData");

    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly ContentOptions _options;

    private TransparencyDetector(ContentOptions options) => _options = options;

    /// <summary>Gets a value indicating whether anything checked so far is involved in transparency.</summary>
    public bool Found { get; private set; }

    /// <inheritdoc/>
    public override ContentEvents Events =>
        ContentEvents.Paths | ContentEvents.Glyphs | ContentEvents.Images | ContentEvents.Shadings | ContentEvents.Forms
        | ContentEvents.HiddenContent | ContentEvents.Type3GlyphContent;

    /// <summary>Applies Annex Q to <paramref name="page"/>: its content, then the appearance streams of its annotations.</summary>
    public static bool Detect(PdfPage page, PdfDocument document, ContentOptions options)
    {
        var detector = new TransparencyDetector(options);
        ContentInterpreter.RunPage(page, document, detector, options);
        if (detector.Found)
        {
            return true;
        }

        foreach (PdfAnnotation annotation in page.Annotations)
        {
            if (annotation.AppearanceDictionary is not { } appearances)
            {
                continue;
            }

            foreach (PdfAppearanceMode mode in (ReadOnlySpan<PdfAppearanceMode>)[PdfAppearanceMode.Normal, PdfAppearanceMode.Rollover, PdfAppearanceMode.Down])
            {
                if (appearances.GetEntry(mode) is not { } entry)
                {
                    continue;
                }

                if (entry.Form is { } single)
                {
                    detector.CheckAppearance(annotation, single);
                }

                foreach (CosName state in entry.StateNames)
                {
                    if (entry.GetAppearance(state) is { } form)
                    {
                        detector.CheckAppearance(annotation, form);
                    }
                }

                if (detector.Found)
                {
                    return true;
                }
            }
        }

        return detector.Found;
    }

    /// <inheritdoc/>
    public override void PaintPath(in PathEvent path, ContentContext context)
    {
        if (Found || path.Paint == PathPaint.None)
        {
            return;
        }

        ref readonly GraphicsState state = ref context.State;
        Check(state);
        if (path.Paint is PathPaint.Fill or PathPaint.FillAndStroke)
        {
            CheckPattern(state.FillColor, context);
        }

        if (path.Paint is PathPaint.Stroke or PathPaint.FillAndStroke)
        {
            CheckPattern(state.StrokeColor, context);
        }
    }

    /// <inheritdoc/>
    public override void ShowGlyph(in GlyphEvent glyph, ContentContext context)
    {
        if (Found)
        {
            return;
        }

        ref readonly GraphicsState state = ref context.State;
        Check(state);
        CheckPattern(state.FillColor, context);
        CheckPattern(state.StrokeColor, context);
        if (glyph.Font is PdfType3Font font && _seen.Add(font))
        {
            // Q.5: every description of the font, whether this text shows it or not.
            for (int code = 0; code < 256 && !Found; code++)
            {
                if (font.FindCharProc((byte)code, out CosReference? reference) is { } procedure && _seen.Add(procedure))
                {
                    ContentInterpreter.RunStream(
                        context.GetContent(procedure).Span,
                        procedure,
                        reference,
                        font.Resources ?? context.Resources,
                        ContentRunKind.Type3Glyph,
                        context.Document,
                        this,
                        _options);
                }
            }
        }
    }

    /// <inheritdoc/>
    public override void PaintImage(in ImageEvent image, ContentContext context)
    {
        if (Found)
        {
            return;
        }

        ref readonly GraphicsState state = ref context.State;
        Check(state);
        if (image.IsImageMask)
        {
            CheckPattern(state.FillColor, context);
        }

        if (image.Stream is { } stream)
        {
            PdfDocument document = context.Document;
            Found |= document.Resolve(stream.Dictionary.TryGetValue(SMaskName, out CosObject? mask) ? mask : null) is CosStream
                || document.Resolve(stream.Dictionary.TryGetValue(SMaskInDataName, out CosObject? inData) ? inData : null) is CosInteger { Value: > 0 };
        }
    }

    /// <inheritdoc/>
    public override void PaintShading(in ShadingEvent shading, ContentContext context)
    {
        if (!Found)
        {
            Check(context.State);
        }
    }

    /// <inheritdoc/>
    public override ContentVisit BeginForm(in FormEvent form, ContentContext context)
    {
        if (!Found)
        {
            Found = form.IsTransparencyGroup;
            Check(context.State);
        }

        return Found ? ContentVisit.Skip : ContentVisit.Enter;
    }

    /// <inheritdoc/>
    public override ContentVisit BeginType3Glyph(in GlyphEvent glyph, ContentContext context) => ContentVisit.Skip;

    /// <summary>Q.2: the four conditions on an element's graphics state.</summary>
    private void Check(in GraphicsState state) =>
        Found |= state.SoftMask is not null || state.FillAlpha < 1 || state.StrokeAlpha < 1 || state.BlendMode != BlendMode.Normal;

    /// <summary>Q.2: a tiling pattern's cell is processed as a form XObject; a shading pattern's ExtGState is part of the paint's state.</summary>
    private void CheckPattern(in PdfColor color, ContentContext context)
    {
        if (Found || color.Pattern is null || context.GetPattern(color) is not { } pattern)
        {
            return;
        }

        if (pattern is PdfShadingPattern shading)
        {
            if (shading.ExtGState is { } dictionary && _seen.Add(dictionary))
            {
                ExtGStateParameters parameters = context.GetGraphicsState(dictionary, null);
                Found |= parameters.SoftMask is not null || parameters.FillAlpha < 1 || parameters.StrokeAlpha < 1
                    || parameters.BlendMode is not (null or BlendMode.Normal);
            }

            return;
        }

        if (_seen.Add(pattern))
        {
            context.RunPatternCell(color, this);
        }
    }

    /// <summary>Q.2, last paragraph: an annotation's appearance stream is processed as a form XObject (Q.3).</summary>
    private void CheckAppearance(PdfAnnotation annotation, PdfFormXObject appearance)
    {
        if (Found || !_seen.Add(appearance.Stream))
        {
            return;
        }

        if (appearance.TransparencyGroup is not null)
        {
            Found = true;
            return;
        }

        annotation.ProcessAppearance(appearance, this, _options);
    }
}
