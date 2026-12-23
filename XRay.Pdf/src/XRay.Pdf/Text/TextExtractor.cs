using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;

namespace XRay.Pdf.Text;

/// <summary>
/// The content processor that extracts positioned text: every glyph a run shows, with its Unicode text, its box and origin in page
/// space, its font, size and rendering mode. Runs alone through <see cref="PdfPage.ExtractText()"/>, or beside other processors in
/// one run through <see cref="CompositeContentProcessor"/>.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.4.4 (glyph positions), §9.10 (Unicode), §9.3.6 (rendering modes), §8.11.3.1 (optional content) and §14.9.4
/// (replacement text). Glyphs shown by form XObjects are extracted where the form paints them. A Type 3 glyph is one glyph, mapped
/// to Unicode like any other; its glyph description is not run, so text inside it is part of its appearance, not of the page's text.
/// Glyphs in <c>Artifact</c> marked-content sequences (§14.8.2.2) are left out unless <see cref="TextExtractionOptions.IncludeArtifacts"/>
/// asks for them.
/// </para>
/// <para>
/// The extractor gives page content order. <see cref="PdfPage.ExtractText(TextExtractionOptions)"/> puts a tagged page in logical
/// content order from the structure tree (§14.8.2.5.1, <see cref="TextReadingOrder"/>); the extractor records, for that, the
/// content item each glyph is shown in. <see cref="Words"/>, <see cref="Lines"/> and <see cref="PlainText"/> group the glyphs in
/// content order (§14.8.2.6.2; see <see cref="TextWord"/> and <see cref="TextLine"/>), assembled when first read after a run.
/// </para>
/// <para>
/// Glyphs accumulate over runs until <see cref="Clear"/>; the buffers are kept, so an extractor reused for page after page
/// allocates nothing per glyph once its buffers have grown. Not thread-safe: use one extractor per thread.
/// </para>
/// <para>ISO 32000-2 §14.8.2.4.</para>
/// <para>
/// Marked content: the glyphs of each show string in a <c>ReversedChars</c> sequence are given in reading order, flagged
/// <see cref="TextGlyphFlags.Reversed"/> (§14.8.2.5.3); a property list's <c>Lang</c> is the language of the glyphs its sequence
/// shows (§14.9.2, <see cref="TextGlyph.Language"/>); its <c>Alt</c> and <c>E</c> replace their text when the options ask (§14.9.3,
/// §14.9.5), as <c>ActualText</c> always does. These are read on any tag, not only <c>Span</c>.
/// </para>
/// </remarks>
public sealed class TextExtractor : ContentProcessor
{
    private const double DefaultAscent = 0.8;
    private const double DefaultDescent = -0.2;

    /// <summary>
    /// The most glyphs an extractor <see cref="Return"/>ed to its thread may hold room for: a larger one is dropped, so a thread keeps
    /// at most about 7 MB for <see cref="PdfPage.ExtractText()"/>, not whatever an unusually dense page needed.
    /// </summary>
    internal const int SharedGlyphLimit = 1 << 15;

    /// <summary>
    /// The most glyphs an extractor holds: 2^20 (1,048,576), far more than the densest real page shows, about 230 MB of glyphs. A form
    /// XObject runs again at every <c>Do</c>, so a small file can show a form's glyphs many times over; past the limit the run's
    /// further glyphs are dropped with one <see cref="TextDiagnostics.TextGlyphLimitExceeded"/> per run.
    /// </summary>
    internal const int GlyphLimit = 1 << 20;

    /// <summary>
    /// The extractor <see cref="PdfPage.ExtractText()"/> reuses on this thread, so extracting page after page grows its
    /// buffers once instead of on every page; <see langword="null"/> while it is rented.
    /// </summary>
    [ThreadStatic]
    private static TextExtractor? _shared;

    private bool _includeHidden;
    private bool _includeArtifacts;
    private readonly Dictionary<PdfFont, (double Descent, double Ascent)> _extents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The words, lines and plain text of the glyphs, assembled on demand.</summary>
    private readonly TextLayout _layout = new();
    private TextGlyph[] _glyphs = new TextGlyph[64];
    private char[] _text = new char[256];
    private int _glyphCount;
    private int _textLength;

    /// <summary>For each glyph, the index in <see cref="_items"/> of the content item it is shown in, -1 for none.</summary>
    private int[] _glyphItems = new int[64];

    /// <summary>The content items glyphs were shown in: marked-content sequences with an MCID, and forms with a <c>StructParent</c>.</summary>
    private ContentItemKey[] _items = new ContentItemKey[16];
    private int _itemCount;

    /// <summary>The content items open in the run, innermost last.</summary>
    private OpenItem[] _openItems = new OpenItem[8];
    private int _openItemCount;

    /// <summary>The form XObjects open in the run.</summary>
    private int _formDepth;

    /// <summary>Whether this run reached <see cref="GlyphLimit"/> and reported it.</summary>
    private bool _limitReported;

    /// <summary>Whether <see cref="_layout"/> describes the glyphs as they are now.</summary>
    private bool _layoutCurrent;

    /// <summary>The marked-content sequences open in the run, counted here so a form's sequences nest in the page's.</summary>
    private int _markedDepth;

    /// <summary>The depth of the outermost open <c>Artifact</c> sequence, 0 for none.</summary>
    private int _artifactDepth;

    /// <summary>The depth of the outermost open sequence with <c>ActualText</c>, 0 for none.</summary>
    private int _actualTextDepth;

    /// <summary>The replacement text of that sequence.</summary>
    private string? _actualText;

    /// <summary>The first glyph shown inside that sequence.</summary>
    private int _actualTextGlyphStart;

    /// <summary>What that sequence's text is: <c>ActualText</c>, or on request an alternate description or an expansion (§14.9.3 to §14.9.5).</summary>
    private TextGlyphFlags _replacementFlag;

    /// <summary>The language a language escape at the start of that text gives it (§7.9.2.2.2), or <see langword="null"/>.</summary>
    private string? _replacementLanguage;

    private bool _applyAlternates;
    private bool _applyExpansions;

    /// <summary>The depth of the outermost open <c>ReversedChars</c> sequence, 0 for none (§14.8.2.5.3).</summary>
    private int _reversedDepth;

    /// <summary>The first glyph of the show string being shown inside that sequence.</summary>
    private int _reversedStart;

    /// <summary>The open marked-content sequences whose property list has <c>Lang</c>, innermost last (§14.9.2.3).</summary>
    private LanguageScope[] _languages = new LanguageScope[4];
    private int _languageCount;

    /// <summary>
    /// For each glyph, whether its <see cref="TextGlyph.Language"/> comes from a sequence nested in its content item (or in none),
    /// so it overrides the language of the item's structure element; a sequence that encloses the item gives way to it (§14.9.2.3).
    /// </summary>
    private bool[] _glyphLanguageNested = new bool[64];

    /// <summary>The bytes and text of the last <c>Lang</c> read, so the sequences of one language share one string.</summary>
    private readonly byte[] _languageBytes = new byte[16];
    private int _languageLength = -1;
    private string? _languageText;

    /// <summary>Creates an extractor with the default options.</summary>
    public TextExtractor()
        : this(new TextExtractionOptions())
    {
    }

    /// <summary>Creates an extractor.</summary>
    /// <param name="options">What to extract; read once here.</param>
    public TextExtractor(TextExtractionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Configure(options);
    }

    /// <inheritdoc/>
    public override ContentEvents Events =>
        ContentEvents.Glyphs | ContentEvents.MarkedContent | ContentEvents.Forms | (_includeHidden ? ContentEvents.HiddenContent : ContentEvents.None);

    /// <summary>Gets the glyphs extracted since the last <see cref="Clear"/>, in content order. Valid until the extractor next runs or is cleared.</summary>
    /// <remarks>ISO 32000-2 §9.4.3.</remarks>
    public ReadOnlySpan<TextGlyph> Glyphs => _glyphs.AsSpan(0, _glyphCount);

    /// <summary>Gets the text of the extracted glyphs, in content order. Valid until the extractor next runs or is cleared.</summary>
    /// <remarks>ISO 32000-2 §9.10.</remarks>
    public ReadOnlySpan<char> Text => _text.AsSpan(0, _textLength);

    /// <summary>Gets the text of one extracted glyph. Valid until the extractor next runs or is cleared.</summary>
    /// <param name="glyph">A glyph of <see cref="Glyphs"/>.</param>
    /// <returns>Its UTF-16 units in <see cref="Text"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The glyph's range is not within <see cref="Text"/>.</exception>
    /// <remarks>ISO 32000-2 §9.10.2 and §14.9.4.</remarks>
    public ReadOnlySpan<char> GetGlyphText(in TextGlyph glyph) => Text.Slice(glyph.TextStart, glyph.TextLength);

    /// <summary>Gets the words of the extracted glyphs, assembled when first read after a run. Valid until the extractor next runs or is cleared.</summary>
    /// <remarks>ISO 32000-2 §14.8.2.6.2 and §14.9.4; <see cref="TextWord"/> gives the rules.</remarks>
    public ReadOnlySpan<TextWord> Words => Assemble().Words;

    /// <summary>Gets the lines of the extracted glyphs, assembled when first read after a run. Valid until the extractor next runs or is cleared.</summary>
    /// <remarks>ISO 32000-2 §9.4.4 and §9.7.4.3; <see cref="TextLine"/> gives the rules.</remarks>
    public ReadOnlySpan<TextLine> Lines => Assemble().Lines;

    /// <summary>
    /// Gets the plain text of the extracted glyphs in content order, as <see cref="TextPage.PlainText"/>. Valid until the extractor
    /// next runs or is cleared.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.10 and §14.8.2.6.2.</remarks>
    public ReadOnlySpan<char> PlainText => Assemble().PlainText;

    /// <summary>Gets the text of one word: the texts of its glyphs. Valid until the extractor next runs or is cleared.</summary>
    /// <param name="word">A word of <see cref="Words"/>.</param>
    /// <returns>Its UTF-16 units in <see cref="Text"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The word's range is not within <see cref="Text"/>.</exception>
    /// <remarks>ISO 32000-2 §9.10 and §14.8.2.6.2.</remarks>
    public ReadOnlySpan<char> GetWordText(in TextWord word) => Text.Slice(word.TextStart, word.TextLength);

    /// <summary>Gets the text of one line: its words separated by single spaces. Valid until the extractor next runs or is cleared.</summary>
    /// <param name="line">A line of <see cref="Lines"/>.</param>
    /// <returns>Its UTF-16 units in <see cref="PlainText"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The line's range is not within <see cref="PlainText"/>.</exception>
    /// <remarks>ISO 32000-2 §9.10.</remarks>
    public ReadOnlySpan<char> GetLineText(in TextLine line) => PlainText.Slice(line.PlainTextStart, line.PlainTextLength);

    /// <summary>Forgets the extracted glyphs and text, keeping the buffers.</summary>
    public void Clear()
    {
        _glyphCount = 0;
        _textLength = 0;
        _itemCount = 0;
        _layoutCurrent = false;
    }

    /// <summary>Copies what was extracted into a <see cref="TextPage"/>.</summary>
    /// <returns>The glyphs and their text.</returns>
    public TextPage ToTextPage() => new(Glyphs.ToArray(), new string(Text));

    /// <summary>
    /// Takes this thread's shared extractor, empty and configured with <paramref name="options"/>, or a new one when it is in use
    /// (a nested extraction) or was dropped. Give it back with <see cref="Return"/> once its output has been copied.
    /// </summary>
    internal static TextExtractor Rent(TextExtractionOptions options)
    {
        TextExtractor? extractor = _shared;
        if (extractor is null)
        {
            return new TextExtractor(options);
        }

        _shared = null;
        extractor.Configure(options);
        return extractor;
    }

    /// <summary>
    /// Empties <paramref name="extractor"/>, dropping its references to fonts, strings and content items so it keeps no document
    /// alive, and keeps it as this thread's shared extractor unless its buffers grew past <see cref="SharedGlyphLimit"/>.
    /// </summary>
    internal static void Return(TextExtractor extractor)
    {
        Array.Clear(extractor._glyphs, 0, extractor._glyphCount);
        Array.Clear(extractor._items, 0, extractor._itemCount);
        extractor.Clear();
        extractor._extents.Clear();
        extractor._actualText = null;
        extractor._replacementLanguage = null;
        Array.Clear(extractor._languages);
        extractor._languageCount = 0;
        extractor._languageLength = -1;
        extractor._languageText = null;
        if (extractor._glyphs.Length <= SharedGlyphLimit && extractor._text.Length <= SharedGlyphLimit * 2 && extractor._items.Length <= SharedGlyphLimit)
        {
            _shared = extractor;
        }
    }

    /// <summary>The content item each glyph of <see cref="Glyphs"/> was shown in: an index into <see cref="ContentItems"/>, -1 for none.</summary>
    internal ReadOnlySpan<int> GlyphItems => _glyphItems.AsSpan(0, _glyphCount);

    /// <summary>The content items glyphs were shown in since the last <see cref="Clear"/>.</summary>
    internal ReadOnlySpan<ContentItemKey> ContentItems => _items.AsSpan(0, _itemCount);

    /// <summary>
    /// For each glyph of <see cref="Glyphs"/>, whether a marked-content <c>Lang</c> nested in its content item gave its language,
    /// which then overrides the language of the item's structure element (§14.9.2.3).
    /// </summary>
    internal ReadOnlySpan<bool> GlyphLanguageNested => _glyphLanguageNested.AsSpan(0, _glyphCount);

    /// <inheritdoc/>
    public override void BeginRun(ContentContext context)
    {
        _extents.Clear();
        _markedDepth = 0;
        _reversedDepth = 0;
        _languageCount = 0;
        _replacementLanguage = null;
        _artifactDepth = 0;
        _actualTextDepth = 0;
        _actualText = null;
        _openItemCount = 0;
        _formDepth = 0;
        _limitReported = false;
    }

    /// <inheritdoc/>
    public override ContentVisit BeginForm(in FormEvent form, ContentContext context)
    {
        _formDepth++;
        if (form.StructParent is not null && form.Stream is { } stream)
        {
            // §14.7.5.3: a form XObject with StructParent is itself a content item; what it shows belongs to the element that holds it.
            Open(new ContentItemKey(stream, -1), -_formDepth);
        }

        return ContentVisit.Enter;
    }

    /// <inheritdoc/>
    public override void EndForm(in FormEvent form, ContentContext context)
    {
        if (_openItemCount > 0 && _openItems[_openItemCount - 1].Depth == -_formDepth)
        {
            _openItemCount--;
        }

        _formDepth--;
    }

    /// <inheritdoc/>
    public override void BeginMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ReverseString();
        _markedDepth++;
        if (mc.Mcid is { } mcid && ((CosObject?)mc.ContentStream ?? context.Page?.Dictionary) is { } streamKey)
        {
            // §14.7.5.2: an MCID names the sequence within its content stream, the page's own content or a form's.
            Open(new ContentItemKey(streamKey, mcid), _markedDepth);
        }

        if (_artifactDepth == 0 && mc.Tag.SequenceEqual("Artifact"u8))
        {
            // §14.8.2.2: everything inside the sequence is an artifact, the content of forms it paints included.
            _artifactDepth = _markedDepth;
        }

        if (_reversedDepth == 0 && mc.Tag.SequenceEqual("ReversedChars"u8))
        {
            // §14.8.2.5.3: each show string in the sequence gives its characters in reverse order.
            _reversedDepth = _markedDepth;
            _reversedStart = _glyphCount;
        }

        var properties = default(SequenceProperties);
        ReadProperties(mc, context.Document, ref properties);
        if (properties.Language is { } language)
        {
            // §14.9.2.3: the language of the text the sequence shows, until a nested sequence or a structure element says otherwise.
            if (_languageCount == _languages.Length)
            {
                Array.Resize(ref _languages, _languages.Length * 2);
            }

            _languages[_languageCount++] = new LanguageScope(_markedDepth, _openItemCount, language);
        }

        if (_actualTextDepth == 0 && properties.Replacement is { } replacement)
        {
            // §14.9.4: the replacement stands for everything the sequence shows, nested replacements included.
            _actualTextDepth = _markedDepth;
            _actualText = replacement;
            _actualTextGlyphStart = _glyphCount;
            _replacementFlag = properties.ReplacementFlag;
            _replacementLanguage = properties.ReplacementLanguage;
        }
    }

    /// <inheritdoc/>
    public override void EndMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        if (_markedDepth == 0)
        {
            return;
        }

        ReverseString();
        if (_markedDepth == _reversedDepth)
        {
            _reversedDepth = 0;
        }

        if (_languageCount > 0 && _languages[_languageCount - 1].Depth == _markedDepth)
        {
            _languages[--_languageCount] = default;
        }

        if (_markedDepth == _actualTextDepth)
        {
            ApplyActualText();
        }

        if (_markedDepth == _artifactDepth)
        {
            _artifactDepth = 0;
        }

        if (_openItemCount > 0 && _openItems[_openItemCount - 1].Depth == _markedDepth)
        {
            _openItemCount--;
        }

        _markedDepth--;
    }

    /// <inheritdoc/>
    public override void ShowGlyph(in GlyphEvent glyph, ContentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_reversedDepth != 0 && glyph.SourceIndex == 0)
        {
            // §14.8.2.5.3: a new show string starts, so the one before it is complete; only the characters within a string are reversed.
            ReverseString();
        }

        PdfFont? font = glyph.Font;
        if (font is null)
        {
            return;
        }

        if (_glyphCount >= GlyphLimit)
        {
            ReportGlyphLimit(context);
            return;
        }

        EnsureText(FontUnicode.MaxLength);
        int written = glyph.MapUnicode(_text.AsSpan(_textLength), out UnicodeSource source);
        (double descent, double ascent) = GetExtent(font);
        Matrix toPage = glyph.TextMatrix * glyph.Ctm;
        TextGlyphFlags flags = TextGlyphFlags.None;
        if (glyph.RenderingMode is TextRenderingMode.Invisible or TextRenderingMode.Clip)
        {
            flags |= TextGlyphFlags.Invisible;
        }

        if (glyph.IsHidden)
        {
            flags |= TextGlyphFlags.Hidden;
        }

        if (_artifactDepth != 0)
        {
            if (!_includeArtifacts)
            {
                return;
            }

            flags |= TextGlyphFlags.Artifact;
        }

        if (_actualTextDepth != 0)
        {
            flags |= _replacementFlag;
        }

        if (_reversedDepth != 0)
        {
            flags |= TextGlyphFlags.Reversed;
        }

        if (_glyphCount == _glyphs.Length)
        {
            Array.Resize(ref _glyphs, _glyphs.Length * 2);
            Array.Resize(ref _glyphItems, _glyphs.Length);
            Array.Resize(ref _glyphLanguageNested, _glyphs.Length);
        }

        string? language = null;
        bool languageNested = false;
        if (_languageCount != 0)
        {
            ref readonly LanguageScope scope = ref _languages[_languageCount - 1];
            language = scope.Language;
            languageNested = scope.OpenItems == _openItemCount;
        }

        _glyphLanguageNested[_glyphCount] = languageNested;

        // The interpreter shows only glyphs whose origin, advance and end are finite (§9.4.4), but the font's extent (its Ascent,
        // Descent or FontBBox) can still carry a corner past the largest number: such a glyph keeps the line from its origin to its end
        // (or the origin alone, should rounding carry the end past it).
        PathPoint origin = glyph.DeviceOrigin;
        var advance = new PathPoint(glyph.DeviceAdvanceX, glyph.DeviceAdvanceY);
        Quad quad = Quad.FromRectangle(toPage, 0, descent, glyph.HorizontalDisplacement, ascent);
        if (!IsFinite(quad))
        {
            var end = new PathPoint(origin.X + advance.X, origin.Y + advance.Y);
            end = double.IsFinite(end.X) && double.IsFinite(end.Y) ? end : origin;
            quad = new Quad(origin, end, end, origin);
        }

        _glyphItems[_glyphCount] = _openItemCount == 0 ? -1 : _openItems[_openItemCount - 1].Item;
        _glyphs[_glyphCount++] = new TextGlyph
        {
            Quad = quad,
            Origin = origin,
            Advance = advance,
            Font = font,
            FontSize = context.State.FontSize,
            RenderingMode = glyph.RenderingMode,
            CharacterCode = glyph.CharacterCode,
            CodeLength = glyph.CodeLength,
            UnicodeSource = source,
            TextStart = _textLength,
            TextLength = written,
            Adjustment = glyph.Adjustment,
            IsVertical = glyph.IsVertical,
            Flags = flags,
            Language = language,
            TextRenderingMatrix = toPage,
        };
        _textLength += written;
        _layoutCurrent = false;
    }

    /// <summary>Reports, once per run, that a glyph was dropped because the extractor holds <see cref="GlyphLimit"/> glyphs.</summary>
    private void ReportGlyphLimit(ContentContext context)
    {
        if (_limitReported)
        {
            return;
        }

        _limitReported = true;
        context.Document.DiagnosticSink.Report(
            TextDiagnostics.TextGlyphLimitExceeded,
            DiagnosticSeverity.Warning,
            $"Text extraction holds {GlyphLimit} glyphs, its limit; the further glyphs the content shows are not extracted.",
            offset: null,
            context.CurrentStream ?? context.Page?.Reference);
    }

    private static bool IsFinite(in Quad quad) =>
        double.IsFinite(quad.BottomLeft.X) && double.IsFinite(quad.BottomLeft.Y) && double.IsFinite(quad.BottomRight.X) && double.IsFinite(quad.BottomRight.Y)
        && double.IsFinite(quad.TopRight.X) && double.IsFinite(quad.TopRight.Y) && double.IsFinite(quad.TopLeft.X) && double.IsFinite(quad.TopLeft.Y);

    /// <summary>
    /// Reads what a <c>BDC</c> property list, inline or named in the resources, says about the text its sequence shows: the
    /// replacement (<c>ActualText</c>, §14.9.4, Table 352a; else, when the options ask, <c>Alt</c>, §14.9.3, else <c>E</c>, §14.9.5)
    /// and the language (<c>Lang</c>, §14.9.2). Allocates a string for a replacement, once per sequence that has one, and for a
    /// language only when it differs from the last one read.
    /// </summary>
    private void ReadProperties(in MarkedContentEvent mc, PdfDocument document, ref SequenceProperties result)
    {
        if (mc.Properties is { } properties)
        {
            if (properties.TryGetValue(StructureNames.Lang, out CosObject? lang) && document.Resolve(lang) is CosString langText)
            {
                result.Language = ReadLanguage(langText.Bytes);
            }

            if (_actualTextDepth != 0)
            {
                // The outermost replacement stands; a nested one is not read.
                return;
            }

            if (properties.TryGetValue(StructureNames.ActualText, out CosObject? value) && document.Resolve(value) is CosString actual)
            {
                result.SetReplacement(actual.Bytes, TextGlyphFlags.ActualText, emptyAllowed: true);
            }
            else if (_applyAlternates && properties.TryGetValue(StructureNames.Alt, out value) && document.Resolve(value) is CosString { Bytes.Length: > 0 } alternate)
            {
                result.SetReplacement(alternate.Bytes, TextGlyphFlags.AlternateDescription, emptyAllowed: false);
            }
            else if (_applyExpansions && properties.TryGetValue(StructureNames.E, out value) && document.Resolve(value) is CosString { Bytes.Length: > 0 } expansion)
            {
                result.SetReplacement(expansion.Bytes, TextGlyphFlags.Expansion, emptyAllowed: false);
            }

            return;
        }

        ContentOperand inline = mc.InlineProperties;
        if (inline.Kind != ContentOperandKind.Dictionary)
        {
            return;
        }

        // The strings are decoded from the operands' bytes: a CosString here would copy them, and only an optimizing JIT that proves
        // it does not escape keeps it off the heap, so what the sequence allocates would depend on the JIT tier (CI saw it).
        bool isKey = true;
        int key = 0;
        int rank = _actualTextDepth != 0 ? 0 : int.MaxValue;
        foreach (ContentOperand item in inline.Items)
        {
            if (isKey)
            {
                key = item.Kind != ContentOperandKind.Name ? 0
                    : item.Bytes.SequenceEqual("ActualText"u8) ? 1
                    : _applyAlternates && item.Bytes.SequenceEqual("Alt"u8) ? 2
                    : _applyExpansions && item.Bytes.SequenceEqual("E"u8) ? 3
                    : item.Bytes.SequenceEqual("Lang"u8) ? 4
                    : 0;
            }
            else if (key == 4)
            {
                if (item.Kind == ContentOperandKind.String)
                {
                    result.Language = ReadLanguage(item.Bytes);
                }
            }
            else if (key != 0 && key < rank && item.Kind == ContentOperandKind.String && (key == 1 || item.Bytes.Length > 0))
            {
                // ActualText before Alt before E, whatever the order of the entries.
                TextGlyphFlags flag = key == 1 ? TextGlyphFlags.ActualText : key == 2 ? TextGlyphFlags.AlternateDescription : TextGlyphFlags.Expansion;
                if (result.SetReplacement(item.Bytes, flag, emptyAllowed: key == 1))
                {
                    rank = key;
                }
            }

            isKey = !isKey;
        }
    }

    /// <summary>The language identifier a <c>Lang</c> text string holds (§14.9.2.2), the string of the last one read when it is the same.</summary>
    private string ReadLanguage(ReadOnlySpan<byte> bytes)
    {
        if (_languageText is { } known && _languageLength == bytes.Length && bytes.SequenceEqual(_languageBytes.AsSpan(0, _languageLength)))
        {
            return known;
        }

        string language = TextStringDecoder.Decode(bytes);
        if (bytes.Length <= _languageBytes.Length)
        {
            bytes.CopyTo(_languageBytes);
            _languageLength = bytes.Length;
            _languageText = language;
        }

        return language;
    }

    /// <summary>
    /// Ends the show string being shown in a <c>ReversedChars</c> sequence (§14.8.2.5.3): its glyphs, shown last character first,
    /// are put in reading order, each keeping its position and its text. Nothing to do outside such a sequence.
    /// </summary>
    private void ReverseString()
    {
        if (_reversedDepth == 0)
        {
            return;
        }

        int first = _reversedStart;
        int count = _glyphCount - first;
        _reversedStart = _glyphCount;
        if (count < 2)
        {
            return;
        }

        // The glyphs' text is one run of the buffer, in glyph order: reversing the run and then each glyph's part of it leaves every
        // glyph its own text, in the new order.
        Span<TextGlyph> glyphs = _glyphs.AsSpan(first, count);
        int start = glyphs[0].TextStart;
        _text.AsSpan(start, _textLength - start).Reverse();
        glyphs.Reverse();
        _glyphItems.AsSpan(first, count).Reverse();
        _glyphLanguageNested.AsSpan(first, count).Reverse();
        int position = start;
        for (int index = 0; index < glyphs.Length; index++)
        {
            int length = glyphs[index].TextLength;
            _text.AsSpan(position, length).Reverse();
            glyphs[index] = glyphs[index] with { TextStart = position };
            position += length;
        }

        _layoutCurrent = false;
    }

    /// <summary>
    /// Ends the outermost sequence with a replacement (<c>ActualText</c>, §14.9.4; <c>Alt</c> or <c>E</c> on request): when it showed glyphs, their text is replaced by the replacement,
    /// carried by the first of them; a sequence that showed none adds nothing, as no position stands for it.
    /// </summary>
    private void ApplyActualText()
    {
        string replacement = _actualText!;
        string? language = _replacementLanguage;
        _actualTextDepth = 0;
        _actualText = null;
        _replacementLanguage = null;
        int first = _actualTextGlyphStart;
        if (first >= _glyphCount)
        {
            return;
        }

        int start = _glyphs[first].TextStart;
        _textLength = start;
        EnsureText(replacement.Length);
        replacement.CopyTo(_text.AsSpan(start));
        _textLength = start + replacement.Length;
        _glyphs[first] = _glyphs[first] with { TextLength = replacement.Length };
        if (language is not null)
        {
            // §7.9.2.2.2: a language escape at the start of the replacement overrides the prevailing language for its text.
            _glyphs[first] = _glyphs[first] with { Language = language };
            _glyphLanguageNested[first] = true;
        }

        _layoutCurrent = false;
        for (int index = first + 1; index < _glyphCount; index++)
        {
            _glyphs[index] = _glyphs[index] with { TextStart = _textLength, TextLength = 0 };
        }
    }

    /// <summary>The font's extent across the baseline in text space units (before the font size): descent and ascent.</summary>
    private (double Descent, double Ascent) GetExtent(PdfFont font)
    {
        if (!_extents.TryGetValue(font, out (double Descent, double Ascent) extent))
        {
            extent = ReadExtent(font);
            _extents[font] = extent;
        }

        return extent;
    }

    /// <summary>
    /// §9.8.1 Table 120: Ascent and Descent, else the FontBBox, in glyph space (thousandths of text space); a Type 3 font's FontBBox
    /// through its FontMatrix (§9.6.4); else 0.8 and -0.2 as pdf.js and MuPDF do.
    /// </summary>
    internal static (double Descent, double Ascent) ReadExtent(PdfFont font)
    {
        if (font is PdfType3Font type3)
        {
            PdfRectangle box = type3.FontBBox;
            if (box.Height > 0)
            {
                Quad mapped = Quad.FromRectangle(type3.FontMatrix, box.Left, box.Bottom, box.Right, box.Top);
                PdfRectangle bounds = mapped.Bounds;
                if (bounds.Height > 0)
                {
                    return (bounds.Bottom, bounds.Top);
                }
            }

            return (DefaultDescent, DefaultAscent);
        }

        PdfFontDescriptor? descriptor = font is PdfType0Font composite ? composite.DescendantFont?.Descriptor : font.Descriptor;
        if (descriptor is not null)
        {
            double ascent = descriptor.Ascent;
            double descent = descriptor.Descent;
            if (descent > 0)
            {
                // A positive Descent is a common authoring slip for its magnitude.
                descent = -descent;
            }

            if (ascent > 0 && ascent > descent)
            {
                return (descent / 1000, ascent / 1000);
            }

            PdfRectangle box = descriptor.FontBBox;
            if (box.Height > 0)
            {
                return (box.Bottom / 1000, box.Top / 1000);
            }
        }

        return (DefaultDescent, DefaultAscent);
    }

    /// <summary>Reads what to extract from <paramref name="options"/>; every option the extractor keeps is set here.</summary>
    private void Configure(TextExtractionOptions options)
    {
        _includeHidden = options.IncludeHiddenContent;
        _includeArtifacts = options.IncludeArtifacts;
        _applyAlternates = options.ApplyAlternateDescriptions;
        _applyExpansions = options.ApplyExpansions;
    }

    private TextLayout Assemble()
    {
        if (!_layoutCurrent)
        {
            _layout.Build(Glyphs, Text);
            _layoutCurrent = true;
        }

        return _layout;
    }

    private void EnsureText(int free)
    {
        if (_text.Length - _textLength < free)
        {
            Array.Resize(ref _text, Math.Max(_text.Length * 2, _textLength + free));
        }
    }

    /// <summary>Records a content item that has opened, at marked-content depth <paramref name="depth"/> (negative for a form's nesting).</summary>
    private void Open(ContentItemKey key, int depth)
    {
        if (_itemCount == _items.Length)
        {
            Array.Resize(ref _items, _items.Length * 2);
        }

        if (_openItemCount == _openItems.Length)
        {
            Array.Resize(ref _openItems, _openItems.Length * 2);
        }

        _items[_itemCount] = key;
        _openItems[_openItemCount++] = new OpenItem(_itemCount++, depth);
    }

    /// <summary>A content item that is open: its index in <see cref="_items"/> and the depth that closes it.</summary>
    private readonly record struct OpenItem(int Item, int Depth);

    /// <summary>
    /// An open marked-content sequence with <c>Lang</c>: the depth that closes it, the number of content items open when it began
    /// (those it is nested in), and its language identifier.
    /// </summary>
    private readonly record struct LanguageScope(int Depth, int OpenItems, string Language);

    /// <summary>What a property list says about its sequence's text; the strings are decoded as they are set.</summary>
    private ref struct SequenceProperties
    {
        public string? Language;
        public string? Replacement;
        public string? ReplacementLanguage;
        public TextGlyphFlags ReplacementFlag;

        /// <summary>Takes a replacement; an empty one only when <paramref name="emptyAllowed"/> (<c>ActualText</c> may stand for no text).</summary>
        public bool SetReplacement(ReadOnlySpan<byte> bytes, TextGlyphFlags flag, bool emptyAllowed)
        {
            string text = TextStringDecoder.Decode(bytes, out string? language);
            if (text.Length == 0 && !emptyAllowed)
            {
                return false;
            }

            Replacement = text;
            ReplacementLanguage = language;
            ReplacementFlag = flag;
            return true;
        }
    }
}
