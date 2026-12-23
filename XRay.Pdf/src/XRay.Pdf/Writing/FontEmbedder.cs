using System.Globalization;
using System.Text;
using XRay.Pdf.Content;
using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>
/// Embeds the non-embedded simple fonts of a document, shared by <see cref="PdfDocument.EmbedFonts()"/> and the PDF/A
/// converter: collects the font resource dictionaries in scope and the codes each font dictionary's text shows, then
/// replaces each non-embedded Type 1 or TrueType font by a Type 0 font over a subset of the program the document's font resolvers
/// give its text (<see cref="PdfSimpleFont.Substitute"/>).
/// </summary>
/// <remarks>
/// <para>
/// The replacement keeps the original one-byte codes: its embedded CMap (§9.7.5.4) maps each code of the original encoding to the
/// glyph it rendered with, as a CID of a subset CIDFont (§9.7.4, §9.9.2) shared with the document's other uses of that program
/// (<see cref="SharedFontSubset"/>), and its ToUnicode CMap (§9.10.3) keeps the text the original encoding gave. Every resource
/// dictionary in scope that names the font is retargeted; a font several of them share is converted once. The original font
/// dictionary stays in the file, unreferenced from those resources (ISO 32000-2 §7.3.10).
/// </para>
/// <para>
/// A font is refused, with the reason, when no program is found, when the program is a Type 1 program, when a code the content
/// shows has no glyph in it, or when the program's <c>OS/2</c> <c>fsType</c> restricts embedding. When the program's width for a
/// shown code differs from the font's by more than a unit, the PDF/A converter refuses the font (rule 6.2.11.5-1), and
/// <see cref="PdfDocument.EmbedFonts()"/> embeds it over a CIDFont of its own whose <c>W</c> holds the font's widths, so the text
/// keeps its positions.
/// </para>
/// <para>
/// <see cref="PdfDocument.EmbedFonts()"/> also embeds a Type 0 font whose CIDFont is not embedded: see
/// <c>FontEmbedder.Composite.cs</c>.
/// </para>
/// <para>ISO 32000-2 §9.6.2.2, §9.7.5, §9.7.6, §9.9.1, §9.9.2 and §9.10.3; ISO 19005-2 §6.2.11.4.1.</para>
/// </remarks>
internal sealed partial class FontEmbedder
{
    private static readonly CosName Font = new("Font");
    private static readonly CosName Subtype = new("Subtype");
    private static readonly CosName ToUnicodeKey = new("ToUnicode");

    private readonly PdfDocument _document;
    private readonly string _cmapPrefix;
    private readonly List<CosDictionary> _fontResources = [];
    private readonly HashSet<CosDictionary> _embeddable = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CosDictionary, HashSet<byte>> _shown = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CosDictionary, HashSet<string>> _shownStrings = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CosDictionary> _replaced = new(ReferenceEqualityComparer.Instance);
    private readonly OperandArena _arena = new();
    private int _converted;

    /// <summary>Initializes a new instance of the <see cref="FontEmbedder"/> class.</summary>
    /// <param name="document">The document whose fonts are embedded.</param>
    /// <param name="cmapPrefix">The prefix of the names of the embedded CMaps (§9.7.5.4 <c>CMapName</c>).</param>
    public FontEmbedder(PdfDocument document, string cmapPrefix)
    {
        _document = document;
        _cmapPrefix = cmapPrefix;
    }

    /// <summary>Gets the font resource dictionaries in scope, in the order they were added (one may appear more than once).</summary>
    public IReadOnlyList<CosDictionary> FontResources => _fontResources;

    /// <summary>Gets the codes the scanned content shows with each font dictionary, in the order the fonts were first selected.</summary>
    public IReadOnlyDictionary<CosDictionary, HashSet<byte>> Shown => _shown;

    /// <summary>Gets whether <paramref name="font"/> was replaced by its embedded conversion.</summary>
    public bool IsReplaced(CosDictionary font) => _replaced.Contains(font);

    /// <summary>Adds a font resource dictionary whose non-embedded fonts <see cref="Embed"/> replaces.</summary>
    public void AddFontResources(CosDictionary fonts)
    {
        _fontResources.Add(fonts);
        _embeddable.Add(fonts);
    }

    /// <summary>Records the character codes each font of <paramref name="fonts"/> shows in the decoded content <paramref name="content"/>.</summary>
    /// <param name="content">A decoded content stream.</param>
    /// <param name="fonts">The <c>Font</c> resource dictionary the content draws with, if any.</param>
    public void Scan(ReadOnlySpan<byte> content, CosDictionary? fonts)
    {
        _arena.Clear();
        var reader = new ContentReader(content, _arena);
        HashSet<byte>? shown = null;
        HashSet<string>? strings = null;
        while (reader.Next(out ReadOperator op))
        {
            ContentOperands operands = _arena.Operands;
            switch (op.Code)
            {
                case ContentOperatorCode.SetFont when operands.Count > 0 && operands[0].Kind == ContentOperandKind.Name:
                    CosDictionary? selected = _document.Resolve(fonts?.GetValueOrDefault(new CosName(Encoding.ASCII.GetString(operands[0].Bytes)))) as CosDictionary;
                    shown = selected is null ? null : ShownCodes(selected);
                    strings = selected is not null && _document.Resolve(selected.GetValueOrDefault(Subtype)) is CosName { Value: "Type0" } ? ShownStrings(selected) : null;
                    break;
                case ContentOperatorCode.ShowText or ContentOperatorCode.NextLineShowText or ContentOperatorCode.NextLineShowTextWithSpacing
                    when shown is not null && operands.Count > 0 && operands[operands.Count - 1].Kind == ContentOperandKind.String:
                    Add(shown, strings, operands[operands.Count - 1].Bytes);
                    break;
                case ContentOperatorCode.ShowTextAdjusted when shown is not null && operands.Count > 0 && operands[0].Kind == ContentOperandKind.Array:
                    foreach (ContentOperand item in operands[0].Items)
                    {
                        if (item.Kind == ContentOperandKind.String)
                        {
                            Add(shown, strings, item.Bytes);
                        }
                    }

                    break;
            }

            _arena.Clear();
        }

        _arena.Trim();
    }

    /// <summary>
    /// Replaces every non-embedded simple font the added font resource dictionaries name by its embedded conversion (see the remarks),
    /// and returns one outcome per font dictionary considered, in resource order.
    /// </summary>
    /// <param name="include">Whether a non-embedded font dictionary is considered; <see langword="null"/> for all.</param>
    /// <param name="keepWidths">
    /// Whether a font whose widths differ from its program's for a shown code is embedded over a CIDFont of its own whose <c>W</c>
    /// holds the font's widths (<see cref="PdfDocument.EmbedFonts()"/>), rather than refused (PDF/A, rule 6.2.11.5-1).
    /// </param>
    /// <param name="compositeFonts">
    /// Embeds a Type 0 font over a non-embedded CIDFont, keeping its CMap, CIDs and widths (<see cref="PdfDocument.EmbedFonts()"/>
    /// passes <see cref="CompositeFonts"/>, issue 768 upstream); <see langword="null"/> leaves such fonts as they are (the PDF/A converter
    /// leaves them to its checks). A delegate rather than a flag, so an app that never calls <c>EmbedFonts</c> trims that code.
    /// </param>
    public IReadOnlyList<FontEmbeddingOutcome> Embed(Func<PdfSimpleFont, bool>? include = null, bool keepWidths = false, CompositeFontEmbedding? compositeFonts = null)
    {
        var outcomes = new List<FontEmbeddingOutcome>();
        var converted = new Dictionary<CosDictionary, PendingFont?>(ReferenceEqualityComparer.Instance);
        var convertedComposite = new Dictionary<CosDictionary, CosReference?>(ReferenceEqualityComparer.Instance);
        var pending = new List<PendingFont>();
        foreach (CosDictionary fonts in _fontResources)
        {
            foreach ((CosName name, CosObject value) in fonts.ToArray())
            {
                if (_document.Resolve(value) is not CosDictionary font
                    || _document.Resolve(font.GetValueOrDefault(Subtype)) is not CosName { Value: "Type1" or "MMType1" or "TrueType" or "Type0" } subtype
                    || (subtype.Value == "Type0" && compositeFonts is null))
                {
                    continue;
                }

                if (subtype.Value == "Type0")
                {
                    if (!convertedComposite.TryGetValue(font, out CosReference? composite))
                    {
                        composite = compositeFonts!(this, font, value as CosReference, outcomes);
                        convertedComposite[font] = composite;
                        if (composite is not null)
                        {
                            _replaced.Add(font);
                        }
                    }

                    if (composite is not null)
                    {
                        fonts[name] = composite;
                    }

                    continue;
                }

                if (!converted.TryGetValue(font, out PendingFont? replacement))
                {
                    replacement = EmbedFont(font, value as CosReference, include, keepWidths, outcomes);
                    converted[font] = replacement;
                    if (replacement is not null)
                    {
                        pending.Add(replacement);
                        _replaced.Add(font);
                    }
                }

                if (replacement is not null)
                {
                    fonts[name] = replacement.Reference;
                }
            }
        }

        // The subset tag of a shared CIDFont changes as later fonts add glyphs to it: the Type 0 fonts take its final name.
        foreach (PendingFont font in pending)
        {
            font.Dictionary[FontNames.BaseFont] = _document.Resolve(((CosDictionary)_document.Resolve(font.Subset.CidFont)).GetValueOrDefault(FontNames.BaseFont));
        }

        return outcomes;
    }

    /// <summary>
    /// Collects the fonts of the pages <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> − 1: the font
    /// resources of their content, forms, patterns, Type 3 glyphs and annotation appearances, and the codes their content shows. The
    /// content of the other pages is scanned too, without adding their resources, so a font a page in scope shares with one outside
    /// it keeps every glyph both show.
    /// </summary>
    public void CollectPages(int first, int count)
    {
        var walker = new Walker(this);
        for (int index = first; index < first + count; index++)
        {
            walker.Page(_document.Pages[index], inScope: true);
        }

        for (int index = 0; index < _document.Pages.Count; index++)
        {
            if (index < first || index >= first + count)
            {
                walker.Page(_document.Pages[index], inScope: false);
            }
        }
    }

    private static void Add(HashSet<byte> shown, HashSet<string>? strings, ReadOnlySpan<byte> codes)
    {
        foreach (byte code in codes)
        {
            shown.Add(code);
        }

        // A Type 0 font's codes are one to four bytes (§9.7.6.2): its strings are kept whole, one character per byte, to be split by its CMap.
        strings?.Add(Encoding.Latin1.GetString(codes));
    }

    private HashSet<string> ShownStrings(CosDictionary font)
    {
        if (!_shownStrings.TryGetValue(font, out HashSet<string>? strings))
        {
            strings = [];
            _shownStrings[font] = strings;
        }

        return strings;
    }

    private HashSet<byte> ShownCodes(CosDictionary font)
    {
        if (!_shown.TryGetValue(font, out HashSet<byte>? codes))
        {
            codes = [];
            _shown[font] = codes;
        }

        return codes;
    }

    private PendingFont? EmbedFont(CosDictionary dictionary, CosReference? reference, Func<PdfSimpleFont, bool>? include, bool keepWidths, List<FontEmbeddingOutcome> outcomes)
    {
        if (_document.GetFont((CosObject?)reference ?? dictionary) is not PdfSimpleFont font || font.IsEmbedded || (include is not null && !include(font)))
        {
            return null;
        }

        string name = font.BaseFont ?? "(unnamed)";
        if (font.Substitute is not { Resolution: { } resolution } substitute)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, null, FontEmbeddingProblem.NoProgram));
            return null;
        }

        if (substitute.Program is Fonts.Type1.Type1FontProgram)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.Type1Program));
            return null;
        }

        HashSet<byte> shown = _shown.GetValueOrDefault(dictionary) ?? [];
        var glyphs = new Dictionary<int, int>();
        var codes = new SortedDictionary<int, int>();
        var texts = new Dictionary<int, string>();
        var widths = new Dictionary<int, double>();
        bool mismatched = false;
        int conflict = -1;
        Span<char> buffer = stackalloc char[FontUnicode.MaxLength];
        for (int code = 0; code < 256; code++)
        {
            int glyph = font.GetSubstituteGlyphId((byte)code, out int[]? components);
            bool usable = glyph > 0 && components is null;
            if (!usable)
            {
                if (shown.Contains((byte)code))
                {
                    outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.MissingGlyph) { Code = code });
                    return null;
                }

                continue;
            }

            if (shown.Count > 0 && !shown.Contains((byte)code))
            {
                // The subset holds the glyphs the content shows; a font no content shows (a form's default resources) keeps them all.
                continue;
            }

            double width = font.GetWidth((byte)code);
            if (widths.TryGetValue(glyph, out double other) && Math.Abs(other - width) > PdfAFontGlyphs.WidthTolerance)
            {
                conflict = conflict < 0 ? code : conflict;
            }

            widths.TryAdd(glyph, width);
            if (shown.Contains((byte)code) && Math.Abs(width - substitute.GetWidth(glyph)) > PdfAFontGlyphs.WidthTolerance && keepWidths)
            {
                mismatched = true;
            }
            else if (shown.Contains((byte)code) && Math.Abs(width - substitute.GetWidth(glyph)) > PdfAFontGlyphs.WidthTolerance)
            {
                outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.WidthMismatch)
                {
                    Code = code,
                    ProgramWidth = substitute.GetWidth(glyph),
                    FontWidth = font.GetWidth((byte)code),
                });
                return null;
            }

            codes[code] = glyph;
            int written = font.GetUnicode(new CharacterCode((uint)code, 1, true), buffer, out UnicodeSource source);
            string text = source is UnicodeSource.Unmapped ? string.Empty : buffer[..written].ToString();
            if (text.Length > 0 && text.AsSpan().IndexOfAny('\0', '﻿', '￾') < 0)
            {
                texts[code] = text;
            }

            int scalar = texts.TryGetValue(code, out string? mapped) && Rune.TryGetRuneAt(mapped, 0, out Rune rune) && rune.Utf16SequenceLength == mapped.Length
                ? rune.Value
                : 0xF0000 + glyph;
            glyphs.TryAdd(scalar, glyph);
        }

        if (codes.Count == 0)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.NoGlyphs));
            return null;
        }

        if (mismatched && conflict >= 0)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.WidthConflict) { Code = conflict });
            return null;
        }

        // A font drawn at widths other than its program's gets a CIDFont of its own, whose W holds them (§9.7.4.3).
        SharedFontSubset? subset = mismatched
            ? EmbeddedCanvasFont.EmbedUnshared(_document, resolution, glyphs, out string? problem)
            : EmbeddedCanvasFont.Embed(_document, resolution, glyphs, out problem);
        if (subset is null)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.NotEmbeddable) { Detail = problem });
            return null;
        }

        if (mismatched)
        {
            subset.SetWidths(_document, widths);
        }

        string cmapName = string.Create(CultureInfo.InvariantCulture, $"{_cmapPrefix}-{string.Concat(name.Where(char.IsAsciiLetterOrDigit))}-{++_converted}");
        var cmapDictionary = new CosDictionary
        {
            [KnownNames.Type] = new CosName("CMap"),
            [new CosName("CMapName")] = new CosName(cmapName),
            [CompositeFontNames.CidSystemInfo] = new CosDictionary
            {
                [CompositeFontNames.Registry] = new CosString("Adobe"u8),
                [CompositeFontNames.Ordering] = new CosString("Identity"u8),
                [CompositeFontNames.Supplement] = new CosInteger(0),
            },
        };
        var type0 = new CosDictionary
        {
            [KnownNames.Type] = FontNames.Font,
            [FontNames.Subtype] = FontNames.Type0,
            [FontNames.BaseFont] = new CosName(name),
            [FontNames.Encoding] = _document.AddObject(new CosStream(cmapDictionary, CodeCMap(cmapName, codes))),
            [CompositeFontNames.DescendantFonts] = new CosArray([subset.CidFont]),
            [ToUnicodeKey] = _document.AddObject(new CosStream(new CosDictionary(), ToUnicode(texts))),
        };
        var replacement = new PendingFont(_document.AddObject(type0), type0, subset);
        outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.None)
        {
            Glyphs = codes.Values.Distinct().Count(),
            Outlines = subset.Outlines,
            Font = replacement.Reference,
        });
        return replacement;
    }

    private sealed record PendingFont(CosReference Reference, CosDictionary Dictionary, SharedFontSubset Subset);

    /// <summary>A one-byte CMap (§9.7.5.4, Adobe TN 5014) mapping each code to the CID of its glyph (the glyph id in the program).</summary>
    private static byte[] CodeCMap(string name, SortedDictionary<int, int> codes)
    {
        var text = new StringBuilder();
        text.Append("%!PS-Adobe-3.0 Resource-CMap\n/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n")
            .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def\n")
            .Append(CultureInfo.InvariantCulture, $"/CMapName /{name} def\n/CMapType 1 def\n1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
        foreach (KeyValuePair<int, int>[] chunk in codes.Chunk(100))
        {
            text.Append(CultureInfo.InvariantCulture, $"{chunk.Length} begincidchar\n");
            foreach ((int code, int glyph) in chunk)
            {
                text.Append(CultureInfo.InvariantCulture, $"<{code:X2}> {glyph}\n");
            }

            text.Append("endcidchar\n");
        }

        text.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>A ToUnicode CMap (§9.10.3) for one-byte codes.</summary>
    internal static byte[] ToUnicode(Dictionary<int, string> texts)
    {
        var text = new StringBuilder();
        text.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n")
            .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n")
            .Append("1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
        foreach (KeyValuePair<int, string>[] chunk in texts.OrderBy(pair => pair.Key).Chunk(100))
        {
            text.Append(CultureInfo.InvariantCulture, $"{chunk.Length} beginbfchar\n");
            foreach ((int code, string mapped) in chunk)
            {
                text.Append(CultureInfo.InvariantCulture, $"<{code:X2}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(mapped))}>\n");
            }

            text.Append("endbfchar\n");
        }

        text.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>
    /// The read-only walk of <see cref="CollectPages"/>: a page's resources and content, and through them its forms, tiling patterns,
    /// soft mask groups, Type 3 glyph procedures and annotation appearances. A form or Type 3 font without resources draws with the
    /// resources it is used with (§7.8.3). Nothing is changed.
    /// </summary>
    private sealed class Walker(FontEmbedder embedder)
    {
        private static readonly CosName Annots = new("Annots");
        private static readonly CosName AP = new("AP");
        private static readonly CosName CharProcs = new("CharProcs");
        private static readonly CosName ExtGState = new("ExtGState");
        private static readonly CosName G = new("G");
        private static readonly CosName Pattern = new("Pattern");
        private static readonly CosName PatternType = new("PatternType");
        private static readonly CosName SMask = new("SMask");
        private static readonly CosName XObject = new("XObject");

        private readonly HashSet<CosObject> _resources = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<CosObject> _streams = new(ReferenceEqualityComparer.Instance);
        private bool _inScope;

        private PdfDocument Document => embedder._document;

        public void Page(PdfPage page, bool inScope)
        {
            _inScope = inScope;
            CosDictionary? resources = page.Resources;
            Resources(resources);
            switch (Document.Resolve(page.Dictionary.GetValueOrDefault(KnownNames.Contents)))
            {
                case CosStream stream:
                    Content(stream, resources);
                    break;
                case CosArray parts:
                    // The parts of a page's content are one stream (§7.8.2): a font set in one part shows text in the next. Joined
                    // as a run of the page joins them, so one stream named many times is held to the decoded length limit.
                    try
                    {
                        embedder.Scan(ContentsJoin.Read(Document, parts, page.Reference).Span, Dictionary(resources, Font));
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        // As a single stream that does not decode (strict mode): its text is not scanned.
                    }

                    break;
            }

            if (Document.Resolve(page.Dictionary.GetValueOrDefault(Annots)) is CosArray annotations)
            {
                foreach (CosObject item in annotations)
                {
                    if (Document.Resolve(item) is CosDictionary annotation && Dictionary(annotation, AP) is { } appearances)
                    {
                        foreach ((CosName _, CosObject appearance) in appearances)
                        {
                            switch (Document.Resolve(appearance))
                            {
                                case CosStream stream:
                                    Form(stream, null);
                                    break;
                                case CosDictionary states:
                                    foreach ((CosName _, CosObject state) in states)
                                    {
                                        if (Document.Resolve(state) is CosStream stateStream)
                                        {
                                            Form(stateStream, null);
                                        }
                                    }

                                    break;
                            }
                        }
                    }
                }
            }
        }

        private void Resources(CosDictionary? resources)
        {
            if (resources is null || !_resources.Add(resources))
            {
                return;
            }

            if (Dictionary(resources, Font) is { } fonts)
            {
                if (_inScope)
                {
                    embedder.AddFontResources(fonts);
                }

                foreach ((CosName _, CosObject value) in fonts)
                {
                    if (Document.Resolve(value) is CosDictionary font && Document.Resolve(font.GetValueOrDefault(Subtype)) is CosName { Value: "Type3" })
                    {
                        CosDictionary glyphResources = Dictionary(font, KnownNames.Resources) ?? resources;
                        Resources(glyphResources);
                        if (Dictionary(font, CharProcs) is { } procedures)
                        {
                            foreach ((CosName _, CosObject procedure) in procedures)
                            {
                                if (Document.Resolve(procedure) is CosStream stream)
                                {
                                    Content(stream, glyphResources);
                                }
                            }
                        }
                    }
                }
            }

            if (Dictionary(resources, XObject) is { } xobjects)
            {
                foreach ((CosName _, CosObject value) in xobjects)
                {
                    if (Document.Resolve(value) is CosStream stream && Document.Resolve(stream.Dictionary.GetValueOrDefault(Subtype)) is CosName { Value: "Form" })
                    {
                        Form(stream, resources);
                    }
                }
            }

            if (Dictionary(resources, ExtGState) is { } states)
            {
                foreach ((CosName _, CosObject value) in states)
                {
                    if (Document.Resolve(value) is CosDictionary state && Dictionary(state, SMask) is { } mask
                        && Document.Resolve(mask.GetValueOrDefault(G)) is CosStream group)
                    {
                        Form(group, resources);
                    }
                }
            }

            if (Dictionary(resources, Pattern) is { } patterns)
            {
                foreach ((CosName _, CosObject value) in patterns)
                {
                    if (Document.Resolve(value) is CosStream tiling && Document.Resolve(tiling.Dictionary.GetValueOrDefault(PatternType)) is CosInteger { Value: 1 })
                    {
                        Form(tiling, resources);
                    }
                }
            }
        }

        private void Form(CosStream form, CosDictionary? inherited)
        {
            CosDictionary? resources = Dictionary(form.Dictionary, KnownNames.Resources) ?? inherited;
            Resources(resources);
            Content(form, resources);
        }

        private void Content(CosStream stream, CosDictionary? resources)
        {
            if (_streams.Add(stream) && Decode(stream) is { } data)
            {
                embedder.Scan(data.Span, Dictionary(resources, Font));
            }
        }

        private ReadOnlyMemory<byte>? Decode(CosStream stream)
        {
            try
            {
                return Document.DecodeStream(stream);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return null;
            }
        }

        private CosDictionary? Dictionary(CosDictionary? owner, CosName key) =>
            owner is null ? null : Document.Resolve(owner.GetValueOrDefault(key)) as CosDictionary;
    }
}

/// <summary>Embeds one Type 0 font over a non-embedded CIDFont (see <see cref="FontEmbedder.CompositeFonts"/>); returns its replacement, or <see langword="null"/>.</summary>
internal delegate CosReference? CompositeFontEmbedding(FontEmbedder embedder, CosDictionary font, CosReference? reference, List<FontEmbeddingOutcome> outcomes);

/// <summary>Why a font was not embedded by <see cref="FontEmbedder.Embed"/>; <see cref="None"/> when it was.</summary>
internal enum FontEmbeddingProblem
{
    /// <summary>The font was embedded.</summary>
    None,

    /// <summary>No font resolver supplied a program.</summary>
    NoProgram,

    /// <summary>The substitute is a Type 1 program.</summary>
    Type1Program,

    /// <summary>The program has no glyph for a code the content shows (<see cref="FontEmbeddingOutcome.Code"/>).</summary>
    MissingGlyph,

    /// <summary>The program's width for a shown code differs from the font's.</summary>
    WidthMismatch,

    /// <summary>
    /// Two codes of a font whose widths are kept select the same glyph of the program at different widths
    /// (<see cref="FontEmbeddingOutcome.Code"/> is the second).
    /// </summary>
    WidthConflict,

    /// <summary>
    /// Two shown codes of a Type 0 font select one CID that its substitute draws with different glyphs
    /// (<see cref="FontEmbeddingOutcome.Code"/> is the second).
    /// </summary>
    CidConflict,

    /// <summary>The program has no glyph for any of the font's codes.</summary>
    NoGlyphs,

    /// <summary>No content in scope shows the Type 0 font, so it has no glyphs to embed.</summary>
    NotShown,

    /// <summary>The program cannot be embedded (<see cref="FontEmbeddingOutcome.Detail"/>), such as a restricted <c>fsType</c>.</summary>
    NotEmbeddable,
}

/// <summary>The outcome of <see cref="FontEmbedder.Embed"/> for one font dictionary.</summary>
/// <param name="Name">The font's <c>BaseFont</c>, or <c>(unnamed)</c>.</param>
/// <param name="Substitute">The name of the program the resolvers gave, if any.</param>
/// <param name="Problem">Why the font was not embedded, or <see cref="FontEmbeddingProblem.None"/>.</param>
internal sealed record FontEmbeddingOutcome(string Name, string? Substitute, FontEmbeddingProblem Problem)
{
    /// <summary>Gets the shown code the problem is about.</summary>
    public int Code { get; init; }

    /// <summary>Gets the length in bytes of <see cref="Code"/> for a Type 0 font's code, or 0 for a simple font's one-byte code.</summary>
    public int CodeLength { get; init; }

    /// <summary>Gets the program's width for <see cref="Code"/>, in thousandths of text space.</summary>
    public double ProgramWidth { get; init; }

    /// <summary>Gets the font's width for <see cref="Code"/>, in thousandths of text space.</summary>
    public double FontWidth { get; init; }

    /// <summary>Gets why the program cannot be embedded.</summary>
    public string? Detail { get; init; }

    /// <summary>Gets how many glyphs of the program the embedded font uses.</summary>
    public int Glyphs { get; init; }

    /// <summary>Gets the outlines of the embedded program.</summary>
    public EmbeddedOutlines Outlines { get; init; }

    /// <summary>Gets the reference of the replacement Type 0 font.</summary>
    public CosReference? Font { get; init; }
}
