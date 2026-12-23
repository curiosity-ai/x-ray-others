using XRay.Pdf.Content;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Sanitizing;

/// <summary>
/// The content pass of sanitizing: one run per page, form XObject, annotation appearance, tiling pattern cell and Type 3 glyph
/// description removes what optional content hides and, when asked, text in rendering mode 3, keeping every effect hidden content
/// has on the graphics state (ISO 32000-2 §8.11.3.1).
/// </summary>
/// <remarks>
/// <para>
/// Hidden content (inside a <c>BDC /OC … EMC</c> sequence that is off in the default configuration, §8.11.3.2): a text-showing
/// operator becomes a <c>TJ</c> that moves as far (<see cref="TextAdvance"/>; at a font size of 0, where a <c>TJ</c> number moves
/// nothing, between <c>Tf</c> operators that select the font at a size of 1 and set it back), so the text position stays (§8.11.3.1
/// requires it to be updated); a path-painting operator becomes <c>n</c>, which ends the path without painting and keeps a
/// pending clip; <c>sh</c>, inline images and <c>Do</c> are removed. A <c>Do</c> of an XObject whose own <c>OC</c> is off is
/// removed wherever it is (§8.11.3.3). The markers of a hidden sequence go with it, and with <c>flatten</c> every <c>OC</c>
/// sequence's markers go.
/// </para>
/// <para>
/// Invisible text (§9.3.6, Table 104, mode 3): the whole operator is replaced the same way, since the rendering mode applies to the
/// whole operator. Mode 7 adds to the clip and is kept. Nested content (forms, tiling patterns, Type 3 glyphs) is not entered:
/// each form, pattern cell and glyph description is rewritten in a run of its own. A reused editor allocates nothing per operator.
/// </para>
/// </remarks>
internal sealed class SanitizeContentEditor : ContentEditor
{
    private static readonly CosName XObjectKey = new("XObject");
    private static readonly CosName OptionalContentKey = new("OC");
    private static readonly CosName AlternatesKey = new("Alternates");
    private static readonly CosName ImageKey = new("Image");
    private static readonly CosName SubtypeKey = new("Subtype");

    private readonly ContentWriter _writer = new();
    private readonly Dictionary<CosStream, (bool Hidden, CosObject? Alternate)> _objects = new(ReferenceEqualityComparer.Instance);
    private readonly PdfDocument _document;
    private readonly PdfOptionalContentProperties? _properties;
    private readonly PdfOptionalContentState? _state;
    private readonly bool _removeHidden;
    private readonly bool _flatten;
    private readonly bool _removeInvisible;

    private int _textOperator = -1;
    private ContentOperatorCode _textCode;
    private Matrix _textStart;
    private bool _textVertical;
    private bool _textHidden;

    private (int Operator, bool Remove)[] _marked = new (int, bool)[8];
    private int _markedCount;

    public SanitizeContentEditor(PdfDocument document, PdfOptionalContentProperties? properties, PdfSanitizeOptionalContent mode, bool removeInvisible)
    {
        _document = document;
        _properties = properties;
        _state = properties?.GetDefaultStates();
        _removeHidden = properties is not null && mode != PdfSanitizeOptionalContent.Keep;
        _flatten = properties is not null && mode == PdfSanitizeOptionalContent.FlattenVisible;
        _removeInvisible = removeInvisible;
    }

    public override ContentEvents Events => ContentEvents.Operators | ContentEvents.MarkedContent | ContentEvents.Forms;

    /// <summary>Gets the number of hidden drawing operators removed or made to draw nothing.</summary>
    public int HiddenOperators { get; private set; }

    /// <summary>Gets the number of optional-content marked-content sequences whose markers were removed.</summary>
    public int Markers { get; private set; }

    /// <summary>Gets the number of text-showing operators in rendering mode 3 removed.</summary>
    public int InvisibleOperators { get; private set; }

    /// <summary>
    /// Whether an XObject's own <c>OC</c> is off in the default configuration (§8.11.3.3), so nothing a <c>Do</c> of it paints shows:
    /// for an image with alternates, also none of them stands in for it (§8.9.5.4 c, <see cref="ShownAlternate"/>).
    /// </summary>
    public bool IsHidden(CosStream stream) => _removeHidden && Classify(stream).Hidden;

    /// <summary>
    /// The <c>Image</c> entry of the alternate a <c>Do</c> of <paramref name="stream"/> paints on screen in place of the base image,
    /// whose own <c>OC</c> is off (§8.9.5.4 c: the first alternate without <c>OC</c> or with visible optional content), or
    /// <see langword="null"/> when the base image is painted or nothing is.
    /// </summary>
    public CosObject? ShownAlternate(CosStream stream) => _removeHidden ? Classify(stream).Alternate : null;

    private (bool Hidden, CosObject? Alternate) Classify(CosStream stream)
    {
        if (_objects.TryGetValue(stream, out (bool Hidden, CosObject? Alternate) known))
        {
            return known;
        }

        CosDictionary dictionary = stream.Dictionary;
        (bool Hidden, CosObject? Alternate) result = default;
        if (dictionary.TryGetValue(OptionalContentKey, out CosObject? group) && !_properties!.IsVisible(group, _state!))
        {
            result = (true, null);
            if (_document.Resolve(dictionary.GetValueOrDefault(SubtypeKey)) is CosName { Value: "Image" }
                && _document.Resolve(dictionary.GetValueOrDefault(AlternatesKey)) is CosArray alternates)
            {
                foreach (CosObject element in alternates)
                {
                    if (_document.Resolve(element) is CosDictionary alternate && alternate.TryGetValue(ImageKey, out CosObject? image)
                        && _document.Resolve(image) is CosStream
                        && (!alternate.TryGetValue(OptionalContentKey, out CosObject? alternateGroup) || _properties.IsVisible(alternateGroup, _state!)))
                    {
                        result = (false, image);
                        break;
                    }
                }
            }
        }

        _objects[stream] = result;
        return result;
    }

    public override void BeginRun(ContentContext context)
    {
        _textOperator = -1;
        _markedCount = 0;
    }

    public override void EndRun(ContentContext context)
    {
        FlushText(context);
        while (_markedCount > 0)
        {
            // A sequence the stream never closes (§14.6: it should not happen): its opening marker goes alone.
            (int start, bool remove) = _marked[--_markedCount];
            if (remove)
            {
                Remove(start);
                Markers++;
            }
        }
    }

    public override ContentVisit BeginForm(in FormEvent form, ContentContext context) => ContentVisit.Skip;

    public override void VisitOperator(in ContentOperator op, ContentContext context)
    {
        if (context.Depth != 0)
        {
            return;
        }

        int index = CurrentOperator;
        if (_textOperator >= 0 && _textOperator != index)
        {
            FlushText(context);
        }

        bool hidden = _removeHidden && context.IsHidden;
        switch (op.Code)
        {
            case ContentOperatorCode.ShowText or ContentOperatorCode.ShowTextAdjusted or ContentOperatorCode.NextLineShowText
                or ContentOperatorCode.NextLineShowTextWithSpacing:
                ref readonly GraphicsState state = ref context.State;
                if (hidden || (_removeInvisible && state.TextRenderingMode == TextRenderingMode.Invisible))
                {
                    _textOperator = index;
                    _textCode = op.Code;
                    _textStart = context.TextMatrix;
                    _textVertical = state.Font?.IsVertical ?? false;
                    _textHidden = hidden;
                }

                break;
            case ContentOperatorCode.Stroke or ContentOperatorCode.CloseAndStroke or ContentOperatorCode.Fill or ContentOperatorCode.FillObsolete
                or ContentOperatorCode.FillEvenOdd or ContentOperatorCode.FillAndStroke or ContentOperatorCode.FillEvenOddAndStroke
                or ContentOperatorCode.CloseFillAndStroke or ContentOperatorCode.CloseFillEvenOddAndStroke when hidden:
                Replace(index, "n"u8);
                HiddenOperators++;
                break;
            case ContentOperatorCode.PaintShading or ContentOperatorCode.BeginInlineImage when hidden:
                Remove(index);
                HiddenOperators++;
                break;
            case ContentOperatorCode.PaintXObject when hidden || HidesXObject(op, context):
                Remove(index);
                HiddenOperators++;
                break;
        }
    }

    public override void BeginMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        if (context.Depth != 0)
        {
            return;
        }

        if (_markedCount == _marked.Length)
        {
            Array.Resize(ref _marked, _marked.Length * 2);
        }

        bool remove = mc.IsOptionalContent && (_flatten || (_removeHidden && mc.IsHidden));
        _marked[_markedCount++] = (CurrentOperator, remove);
    }

    public override void EndMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        if (context.Depth != 0 || _markedCount == 0)
        {
            return;
        }

        (int start, bool remove) = _marked[--_markedCount];
        if (remove)
        {
            Remove(start);
            Remove(CurrentOperator);
            Markers++;
        }
    }

    private bool HidesXObject(in ContentOperator op, ContentContext context)
    {
        ContentOperands operands = op.Operands;
        if (!_removeHidden || operands.Count == 0 || operands[operands.Count - 1].Kind != ContentOperandKind.Name)
        {
            return false;
        }

        CosObject? value = _document.ColorSpaces.FindResource(context.Resources, XObjectKey, operands[operands.Count - 1].Bytes, out _);
        return value is not null && _document.Resolve(value) is CosStream stream && IsHidden(stream);
    }

    private void FlushText(ContentContext context)
    {
        if (_textOperator < 0)
        {
            return;
        }

        CosName? unitFont = TextAdvance.NeedsUnitFont(_textCode, _textStart, _textVertical, context)
            ? UnitFont(context.State.Font ?? _document.FallbackFont, context.Resources)
            : null;
        TextAdvance.Write(_writer, _textCode, _textStart, _textVertical, context, unitFont);
        Replace(_textOperator, _writer.Written);
        if (_textHidden)
        {
            HiddenOperators++;
        }
        else
        {
            InvisibleOperators++;
        }

        _textOperator = -1;
    }

    /// <summary>
    /// The name the run's resources give <paramref name="font"/>, so that the move of an operator removed at a font size of 0 can be
    /// written at a size of 1 (<see cref="TextAdvance.Write"/>). A font the resources do not name (set by <c>gs</c>, inherited by a
    /// form, or none selected) is added to their <c>Font</c> dictionary under a name no content uses; other content that shares the
    /// resources shows what it showed. <see langword="null"/> when the run has no resources to name it in.
    /// </summary>
    private CosName? UnitFont(PdfFont font, CosDictionary? resources)
    {
        if (resources is null)
        {
            return null;
        }

        CosDictionary? fonts = _document.Resolve(resources.GetValueOrDefault(FontNames.Font)) as CosDictionary;
        if (TextAdvance.FindFontName(_document, fonts, font) is { } name)
        {
            return name;
        }

        if (fonts is null)
        {
            fonts = new CosDictionary();
            resources[FontNames.Font] = fonts;
        }

        return TextAdvance.AddFontName(fonts, "SanitizeFont", font);
    }
}
