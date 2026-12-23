namespace XRay.Pdf.Diagnostics;

/// <summary>The codes of the diagnostics flow layout and the document builder record while they lay content out on pages.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.7.3.3 (page objects), §8.4.2 (graphics state stack) and §14.6 (marked content). Each code is reported under
/// <see cref="DiagnosticArea.Layout"/>; see <see cref="DiagnosticCatalog"/> for every area. Layout records them on the document it lays
/// out into (<see cref="PdfDocument.ReportDiagnostic"/>), so they appear in <see cref="PdfDocument.Diagnostics"/>, and a document opened
/// or created in strict mode throws the first one.
/// </para>
/// </remarks>
public static class LayoutDiagnostics
{
    /// <summary>Gets the <c>DrawingStateUnbalanced</c> code: a drawing callback left graphics states saved, marked-content sequences or a
    /// text object open (or closed more than it opened); the layout closed or reopened them to keep the content stream balanced.</summary>
    /// <remarks>ISO 32000-2 §8.4.2</remarks>
    public static DiagnosticCode DrawingStateUnbalanced { get; } = new(nameof(DrawingStateUnbalanced), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §8.4.2",
        "Drawing content in the layout leaves the canvas unbalanced, with an unpainted path, an open text object, or unended graphics states or marked-content sequences. The layout balances it.");

    /// <summary>Gets the <c>KeepTogetherTooTall</c> code: content asked to stay on one page is taller than a page, so it breaks across
    /// pages anyway.</summary>
    /// <remarks>ISO 32000-2 §7.7.3.3</remarks>
    public static DiagnosticCode KeepTogetherTooTall { get; } = new(nameof(KeepTogetherTooTall), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §7.7.3.3",
        "A group of blocks marked to stay together is taller than the body of a page. It breaks across pages.");

    /// <summary>Gets the <c>HeadingLevelSkipped</c> code: a heading the document builder wrote is more than one level below the previous heading (an H3 after an H1).</summary>
    /// <remarks>ISO 32000-2 §14.8.4.3.6</remarks>
    public static DiagnosticCode HeadingLevelSkipped { get; } = new(nameof(HeadingLevelSkipped), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §14.8.4.3.6",
        "A heading level is skipped, such as a level 3 heading directly after level 1. The document is built as written, which fails PDF/UA conformance.");

    /// <summary>Gets the <c>AlternateTextLooksLikeFileName</c> code: an image's alternate text looks like a file name rather than a description of what it shows.</summary>
    /// <remarks>ISO 32000-2 §14.9.3</remarks>
    public static DiagnosticCode AlternateTextLooksLikeFileName { get; } = new(nameof(AlternateTextLooksLikeFileName), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §14.9.3",
        "The alternate text of an image looks like a file name instead of a description of the image. The text is used as given.");

    /// <summary>Gets the <c>FontFaceMissing</c> code: a font family has no face for the requested weight and style, so its regular face is used (a face is never synthesized).</summary>
    /// <remarks>ISO 32000-2 §9.6.2</remarks>
    public static DiagnosticCode FontFaceMissing { get; } = new(nameof(FontFaceMissing), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §9.6.2",
        "A font family has no face for the requested weight or style. Its regular face is used and no face is synthesized.");

    /// <summary>Gets the <c>FontNotFound</c> code: a font family named for the document's font resolvers was not found, so Helvetica (embedded Liberation Sans) is used.</summary>
    /// <remarks>ISO 32000-2 §9.6.2</remarks>
    public static DiagnosticCode FontNotFound { get; } = new(nameof(FontNotFound), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §9.6.2",
        "The font resolvers find no font with the requested family name. Helvetica, using the embedded Liberation Sans, is used instead.");

    /// <summary>Gets the <c>CharacterNotEncodable</c> code: a character is in no face of a font family or its fallbacks, so a question mark is drawn instead.</summary>
    /// <remarks>ISO 32000-2 §9.4.3</remarks>
    public static DiagnosticCode CharacterNotEncodable { get; } = new(nameof(CharacterNotEncodable), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §9.4.3",
        "A character is in no face of the font family or its fallbacks. A question mark is drawn instead.");

    /// <summary>Gets the <c>DocumentLanguageMissing</c> code: a tagged document the document builder wrote has no natural language.</summary>
    /// <remarks>ISO 32000-2 §14.9.2</remarks>
    public static DiagnosticCode DocumentLanguageMissing { get; } = new(nameof(DocumentLanguageMissing), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §14.9.2",
        "A tagged document has no language set. The document is written without one.");

    /// <summary>Gets the <c>DocumentTitleMissing</c> code: a tagged document the document builder wrote has no title.</summary>
    /// <remarks>ISO 32000-2 §14.3.3</remarks>
    public static DiagnosticCode DocumentTitleMissing { get; } = new(nameof(DocumentTitleMissing), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §14.3.3",
        "A tagged document has no title set. The document is written without one.");

    /// <summary>Gets the <c>AppendedToUntaggedDocument</c> code: tagged pages were appended to an untagged document, whose earlier pages stay untagged.</summary>
    /// <remarks>ISO 32000-2 §14.8</remarks>
    public static DiagnosticCode AppendedToUntaggedDocument { get; } = new(nameof(AppendedToUntaggedDocument), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §14.8",
        "Tagged pages are appended to an untagged document, so its earlier pages stay untagged. They can be tagged first with AutoTag.");

    /// <summary>Gets the <c>DocumentMetadataKept</c> code: a title or language given for pages appended to a document was ignored because the document already has one.</summary>
    /// <remarks>ISO 32000-2 §14.3.3</remarks>
    public static DiagnosticCode DocumentMetadataKept { get; } = new(nameof(DocumentMetadataKept), DiagnosticArea.Layout, DiagnosticSeverity.Information, "ISO 32000-2 §14.3.3",
        "Content is appended to a document that already has a title or language. The existing value is kept and the appended content's value is ignored.");

    /// <summary>Gets the <c>AnchorNotFound</c> code: a link (<c>TextRun.Destination</c>) or page reference names an anchor id no block of
    /// the flow has and, for a link, the document has no named destination of; the link is drawn as plain text, the page number as
    /// <c>?</c>.</summary>
    /// <remarks>ISO 32000-2 §12.3.2.4</remarks>
    public static DiagnosticCode AnchorNotFound { get; } = new(nameof(AnchorNotFound), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §12.3.2.4",
        "A reference names an anchor id that no block has and that is not a named destination in the document. The reference is shown as plain text.");

    /// <summary>Gets the <c>AnchorDuplicate</c> code: two blocks of a flow have the same anchor id; the first keeps it and is the named
    /// destination.</summary>
    /// <remarks>ISO 32000-2 §12.3.2.4</remarks>
    public static DiagnosticCode AnchorDuplicate { get; } = new(nameof(AnchorDuplicate), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §12.3.2.4",
        "Two blocks have the same anchor id. The first block keeps the id.");

    /// <summary>Gets the <c>ForwardReferencesNotConverged</c> code: the page numbers a flow shows (page references, a table of contents)
    /// still changed after the last layout pass allowed; the last pass's numbers are drawn, and some may be wrong.</summary>
    /// <remarks>ISO 32000-2 §7.7.3.3</remarks>
    public static DiagnosticCode ForwardReferencesNotConverged { get; } = new(nameof(ForwardReferencesNotConverged), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §7.7.3.3",
        "The page numbers shown by forward references still changed after the maximum number of layout passes. The last pass's numbers are shown, and some may be wrong.");

    /// <summary>Gets the <c>MarkdownHtmlIgnored</c> code: Markdown converted by the document builder holds raw HTML (an HTML block or
    /// inline HTML), which is never rendered; it is dropped and the conversion continues. Reported once per document.</summary>
    /// <remarks>CommonMark 0.31, "HTML blocks" and "Raw HTML"</remarks>
    public static DiagnosticCode MarkdownHtmlIgnored { get; } = new(nameof(MarkdownHtmlIgnored), DiagnosticArea.Layout, DiagnosticSeverity.Information, "CommonMark 0.31 §4.6, §6.6",
        "Markdown converted to the document holds raw HTML, which is not rendered. The HTML is dropped.");

    /// <summary>Gets the <c>MarkdownImageNotFound</c> code: an image in Markdown converted by the document builder was not supplied by
    /// the image resolver or found under the base directory (remote images are never fetched, and a path that leaves the base directory
    /// is refused), or is not a PNG or JPEG; its alternate text is written in italics instead.</summary>
    /// <remarks>ISO 32000-2 §14.9.3</remarks>
    public static DiagnosticCode MarkdownImageNotFound { get; } = new(nameof(MarkdownImageNotFound), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "ISO 32000-2 §14.9.3",
        "An image in Markdown converted to the document could not be resolved to a PNG or JPEG. Its alternate text is written in italics instead.");

    /// <summary>Gets the <c>VerticalBlockRotated</c> code: a table, grid, columns, image or drawing in a vertical section of a flow was laid out
    /// horizontally and rotated as a block, a quarter turn clockwise with the section's columns.</summary>
    /// <remarks>ISO 32000-2 §14.8.5.4.2 (<c>WritingMode</c>)</remarks>
    public static DiagnosticCode VerticalBlockRotated { get; } = new(nameof(VerticalBlockRotated), DiagnosticArea.Layout, DiagnosticSeverity.Information, "ISO 32000-2 §14.8.5.4.2",
        "A block in a vertical section was laid out horizontally and rotated as a block. Tables, grids, columns, images and drawings are not set vertically.");
    /// <summary>Gets the <c>FloatMovedToNextPage</c> code: a float (<c>FloatBlock</c>) did not fit below the cursor, so it moved to the
    /// top of the next page and the content after it fills the rest of the page.</summary>
    /// <remarks>ISO 32000-2 §7.7.3.3</remarks>
    public static DiagnosticCode FloatMovedToNextPage { get; } = new(nameof(FloatMovedToNextPage), DiagnosticArea.Layout, DiagnosticSeverity.Information, "ISO 32000-2 §7.7.3.3",
        "A float did not fit below the cursor. It moved to the top of the next page, and the content after it fills the rest of the page.");

    /// <summary>Gets the <c>FootnoteSplit</c> code: a footnote (<c>Footnote</c>) was too long for the foot of the page that cites it, so
    /// it continues at the foot of the next page, below a separator.</summary>
    /// <remarks>ISO 32000-2 §7.7.3.3</remarks>
    public static DiagnosticCode FootnoteSplit { get; } = new(nameof(FootnoteSplit), DiagnosticArea.Layout, DiagnosticSeverity.Information, "ISO 32000-2 §7.7.3.3",
        "A footnote was too long for the foot of the page that cites it. It continues at the foot of the next page.");

    /// <summary>Gets the <c>LinkAreaEmpty</c> code: a piece of linked text (a <c>TextRun</c> with a link or a destination) takes no
    /// space on the page, so it has no rectangle to click and no link annotation is added over it; the text is drawn as usual.</summary>
    /// <remarks>ISO 32000-2 §12.5.2, §12.5.6.5</remarks>
    public static DiagnosticCode LinkAreaEmpty { get; } = new(nameof(LinkAreaEmpty), DiagnosticArea.Layout, DiagnosticSeverity.Information, "ISO 32000-2 §12.5.6.5",
        "A piece of linked text takes no space on the page. No link annotation is added over it.");

    /// <summary>Gets the <c>TableHeaderNotRepeated</c> code: a table's header rows take more than half of a page's content height, so
    /// they are drawn once, where the table starts, and not again as pagination artifacts on the pages it continues on.</summary>
    /// <remarks>ISO 32000-2 §14.8.2.2</remarks>
    public static DiagnosticCode TableHeaderNotRepeated { get; } = new(nameof(TableHeaderNotRepeated), DiagnosticArea.Layout, DiagnosticSeverity.Information, "ISO 32000-2 §14.8.2.2",
        "A table's header rows take more than half of a page. They are not drawn again on the pages the table continues on.");

    /// <summary>Gets the <c>HtmlCssPropertyUnsupported</c> code: HTML converted by <c>XRay.Pdf.Html</c> uses a CSS property outside the
    /// print subset, or a supported property on an element where it is not drawn; the declaration is ignored. Reported once per property.</summary>
    /// <remarks>CSS 2.1 §4.2 (rules for handling parsing errors) and the print subset of <c>XRay.Pdf.Html</c>.</remarks>
    public static DiagnosticCode HtmlCssPropertyUnsupported { get; } = new(nameof(HtmlCssPropertyUnsupported), DiagnosticArea.Layout, DiagnosticSeverity.Information, "CSS 2.1 §4.2",
        "HTML converted to the document uses a CSS property the converter does not support, or a property on an element where it is not drawn. The declaration is ignored.");

    /// <summary>Gets the <c>HtmlCssRuleUnsupported</c> code: HTML converted by <c>XRay.Pdf.Html</c> has an at-rule outside the print
    /// subset, a pseudo-element, or a selector feature outside Selectors Level 3; the rule is dropped. Reported once per at-rule or feature.</summary>
    /// <remarks>CSS Syntax Module Level 3 §5 and Selectors Level 3 §12.</remarks>
    public static DiagnosticCode HtmlCssRuleUnsupported { get; } = new(nameof(HtmlCssRuleUnsupported), DiagnosticArea.Layout, DiagnosticSeverity.Information, "Selectors Level 3 §12",
        "HTML converted to the document has a CSS at-rule, pseudo-element or selector the converter does not support. The rule is dropped.");

    /// <summary>Gets the <c>HtmlElementIgnored</c> code: HTML converted by <c>XRay.Pdf.Html</c> holds an element whose content is not
    /// converted, such as <c>script</c> (never run), a form control, <c>iframe</c>, <c>video</c> or inline <c>svg</c>. Reported once per element name.</summary>
    /// <remarks>HTML Standard §13.2 (parsing HTML documents); script is never executed.</remarks>
    public static DiagnosticCode HtmlElementIgnored { get; } = new(nameof(HtmlElementIgnored), DiagnosticArea.Layout, DiagnosticSeverity.Information, "HTML Standard §13.2",
        "HTML converted to the document holds an element whose content is not converted, such as a script, a form control or embedded media. The element is dropped.");

    /// <summary>Gets the <c>HtmlLayoutFallback</c> code: HTML converted by <c>XRay.Pdf.Html</c> is laid out differently from what its
    /// CSS asks for, such as <c>display: flex</c> laid out as a block, an inline image placed as a block, or an image without
    /// <c>alt</c> written as an artifact. Reported once per kind of fallback.</summary>
    /// <remarks>CSS 2.1 §9.2.4 (the <c>display</c> property).</remarks>
    public static DiagnosticCode HtmlLayoutFallback { get; } = new(nameof(HtmlLayoutFallback), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "CSS 2.1 §9.2.4",
        "HTML converted to the document is laid out differently from what its CSS asks for, such as flexbox laid out as blocks. The nearest supported layout is used.");

    /// <summary>Gets the <c>HtmlResourceNotLoaded</c> code: a style sheet, image or font referenced by HTML converted by
    /// <c>XRay.Pdf.Html</c> was not loaded, because no resource resolver was given, the resolver returned nothing, or the bytes are not a
    /// supported format. Nothing is fetched or read without a resolver; the conversion continues without the resource. Reported once per URI.</summary>
    /// <remarks>CSS Values and Units Level 3 §3.4 (resource locators).</remarks>
    public static DiagnosticCode HtmlResourceNotLoaded { get; } = new(nameof(HtmlResourceNotLoaded), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "CSS Values and Units Level 3 §3.4",
        "A style sheet, image or font referenced by HTML converted to the document was not loaded: no resolver, no bytes, or an unsupported format. The conversion continues without it.");

    /// <summary>Gets the <c>HtmlInputLimitExceeded</c> code: HTML converted by <c>XRay.Pdf.Html</c> passed one of the converter's bounds
    /// on size, nesting depth, element count, style rules or work; the input past the bound is dropped. Reported once per bound.</summary>
    /// <remarks>HTML Standard §13.2 (parsing HTML documents) and CSS Custom Properties Level 1 §3.3.</remarks>
    public static DiagnosticCode HtmlInputLimitExceeded { get; } = new(nameof(HtmlInputLimitExceeded), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "HTML Standard §13.2",
        "HTML converted to the document is larger, deeper or more costly than the converter's limits allow. The input past the limit is dropped.");

    /// <summary>Gets the <c>EpubPackageRepaired</c> code: an EPUB publication converted by <c>XRay.Pdf.Html</c> breaks a rule of the
    /// container or the package document that the converter can work around, such as a missing or misplaced <c>mimetype</c> file, a
    /// spine item missing from the manifest or without an XHTML content document in its fallback chain, an unsafe file name, or a
    /// navigation entry whose target is not in the spine. The publication is converted without what is broken. Reported once per kind of
    /// repair, naming every subject.</summary>
    /// <remarks>EPUB 3.3 §4.2.3 (file names), §4.3.3 (the <c>mimetype</c> file), §5.6 (manifest), §5.7 (spine) and §7.4.2 (the <c>toc nav</c>).</remarks>
    public static DiagnosticCode EpubPackageRepaired { get; } = new(nameof(EpubPackageRepaired), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "EPUB 3.3 §5.7",
        "An EPUB publication converted to the document breaks a rule of its container or package document. The converter works around it and converts the rest.");

    /// <summary>Gets the <c>EpubFixedLayoutUnsupported</c> code: an EPUB publication converted by <c>XRay.Pdf.Html</c> declares a fixed
    /// layout (<c>rendition:layout</c> <c>pre-paginated</c>), which the converter does not reproduce; its content documents are laid out
    /// as reflowable content. Reported once per publication, naming the content documents.</summary>
    /// <remarks>EPUB 3.3 §8.2.2.1 (layout).</remarks>
    public static DiagnosticCode EpubFixedLayoutUnsupported { get; } = new(nameof(EpubFixedLayoutUnsupported), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "EPUB 3.3 §8.2.2.1",
        "An EPUB publication converted to the document has a fixed layout. Its content documents are laid out as reflowable content instead.");

    /// <summary>Gets the <c>EpubScriptedContentIgnored</c> code: a content document of an EPUB publication converted by
    /// <c>XRay.Pdf.Html</c> is scripted (the manifest's <c>scripted</c> property, or a <c>script</c> element); the script is never run
    /// and the document is converted as it reads without it. Reported once per publication, naming the content documents.</summary>
    /// <remarks>EPUB 3.3 §6.3.2 (scripting).</remarks>
    public static DiagnosticCode EpubScriptedContentIgnored { get; } = new(nameof(EpubScriptedContentIgnored), DiagnosticArea.Layout, DiagnosticSeverity.Information, "EPUB 3.3 §6.3.2",
        "An EPUB publication converted to the document holds scripted content documents. Scripts are never run; the documents are converted without them.");

    /// <summary>Gets the <c>EpubInputLimitExceeded</c> code: an EPUB publication converted by <c>XRay.Pdf.Html</c> passed one of the
    /// converter's bounds on its container (entry count, the expanded size of an entry or of all entries, path depth); what is past the
    /// bound is not read. Reported once per bound.</summary>
    /// <remarks>EPUB 3.3 §4.3 (the OCF ZIP container) and §4.2.3 (file paths and file names).</remarks>
    public static DiagnosticCode EpubInputLimitExceeded { get; } = new(nameof(EpubInputLimitExceeded), DiagnosticArea.Layout, DiagnosticSeverity.Warning, "EPUB 3.3 §4.3",
        "An EPUB publication converted to the document is larger or deeper than the converter's limits allow. What is past the limit is not read.");

    /// <summary>Gets every code of this area, in declaration order.</summary>
    internal static DiagnosticCode[] Codes { get; } =
    [
        DrawingStateUnbalanced,
        KeepTogetherTooTall,
        HeadingLevelSkipped,
        AlternateTextLooksLikeFileName,
        FontFaceMissing,
        FontNotFound,
        CharacterNotEncodable,
        DocumentLanguageMissing,
        DocumentTitleMissing,
        AppendedToUntaggedDocument,
        DocumentMetadataKept,
        AnchorNotFound,
        AnchorDuplicate,
        ForwardReferencesNotConverged,
        MarkdownHtmlIgnored,
        MarkdownImageNotFound,
        FloatMovedToNextPage,
        FootnoteSplit,
        VerticalBlockRotated,
        LinkAreaEmpty,
        TableHeaderNotRepeated,
        HtmlCssPropertyUnsupported,
        HtmlCssRuleUnsupported,
        HtmlElementIgnored,
        HtmlLayoutFallback,
        HtmlResourceNotLoaded,
        HtmlInputLimitExceeded,
        EpubPackageRepaired,
        EpubFixedLayoutUnsupported,
        EpubScriptedContentIgnored,
        EpubInputLimitExceeded,
    ];
}
