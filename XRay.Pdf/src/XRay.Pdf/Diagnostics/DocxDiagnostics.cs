namespace XRay.Pdf.Diagnostics;

/// <summary>The codes of the diagnostics converting a Word document (DOCX) to PDF records, for content it repairs, skips or cannot show.</summary>
/// <remarks>
/// ISO/IEC 29500-1 §17 (WordprocessingML) and ISO/IEC 29500-2 §9 (packages and relationships). Each code is reported under
/// <see cref="DiagnosticArea.Docx"/>; see <see cref="DiagnosticCatalog"/> for every area. The converter in the <c>XRay.Pdf.Office.Docx</c>
/// package records them on the document it creates (<see cref="PdfDocument.ReportDiagnostic"/>), so they appear in
/// <see cref="PdfDocument.Diagnostics"/>, and a conversion in strict mode throws the first one that is not Information.
/// </remarks>
public static class DocxDiagnostics
{
    /// <summary>Gets the <c>DocxPartMissing</c> code: a part the package refers to is missing or cannot be read, so its content is left out.</summary>
    /// <remarks>ISO/IEC 29500-2 §9.3</remarks>
    public static DiagnosticCode DocxPartMissing { get; } = new(nameof(DocxPartMissing), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-2 §9.3",
        "A part the package refers to through a relationship, such as a header, the styles or an image, is missing or cannot be read. Its content is left out and defaults are used in its place.");

    /// <summary>Gets the <c>DocxPartMalformed</c> code: a part is not well-formed XML, so what was read before the error is kept and the rest is skipped.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.2</remarks>
    public static DiagnosticCode DocxPartMalformed { get; } = new(nameof(DocxPartMalformed), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §17.2",
        "A part of the package is not well-formed XML, or declares a document type definition, which is refused. What was read before the error is kept and the rest of the part is skipped.");

    /// <summary>Gets the <c>DocxLimitExceeded</c> code: the package reached one of the converter's bounds, so reading stopped there.</summary>
    /// <remarks>ISO/IEC 29500-2 §9.1</remarks>
    public static DiagnosticCode DocxLimitExceeded { get; } = new(nameof(DocxLimitExceeded), DiagnosticArea.Docx, DiagnosticSeverity.Error, "ISO/IEC 29500-2 §9.1",
        "The package reached one of the conversion's bounds: its expanded size, its number of parts, the size of a part, the nesting depth of its XML or the number of elements read. Reading stops at that point and what was read is laid out.");

    /// <summary>Gets the <c>DocxContentDropped</c> code: content the converter does not support, such as a text box, an equation or a chart, is left out.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.3.3</remarks>
    public static DiagnosticCode DocxContentDropped { get; } = new(nameof(DocxContentDropped), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §17.3.3",
        "The document has content the conversion does not support, such as a text box, a shape, an equation, a chart or an embedded object. It is left out; the message names the element.");

    /// <summary>Gets the <c>DocxFloatPlacedInline</c> code: a floating picture is placed inline at its anchor.</summary>
    /// <remarks>ISO/IEC 29500-1 §20.4.2.3</remarks>
    public static DiagnosticCode DocxFloatPlacedInline { get; } = new(nameof(DocxFloatPlacedInline), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §20.4.2.3",
        "A picture is anchored to float with text wrapping around it. It is placed inline, as its own block, where it is anchored.");

    /// <summary>Gets the <c>DocxNotesDropped</c> code: footnote and endnote references are left out, with their notes.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.11</remarks>
    public static DiagnosticCode DocxNotesDropped { get; } = new(nameof(DocxNotesDropped), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §17.11",
        "The document has footnotes or endnotes, which the conversion does not support yet. Their references and their text are left out.");

    /// <summary>Gets the <c>DocxFormattingIgnored</c> code: a formatting property the converter does not support is ignored, reported once per property.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.3</remarks>
    public static DiagnosticCode DocxFormattingIgnored { get; } = new(nameof(DocxFormattingIgnored), DiagnosticArea.Docx, DiagnosticSeverity.Information, "ISO/IEC 29500-1 §17.3",
        "The document uses a formatting property the conversion does not support, such as a side indent, a tab stop, highlighting or superscript. The property is ignored; the message names it, once per conversion.");

    /// <summary>Gets the <c>DocxTrackedChangesAccepted</c> code: the document has tracked changes, shown as if they were accepted.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.13.5</remarks>
    public static DiagnosticCode DocxTrackedChangesAccepted { get; } = new(nameof(DocxTrackedChangesAccepted), DiagnosticArea.Docx, DiagnosticSeverity.Information, "ISO/IEC 29500-1 §17.13.5",
        "The document has tracked changes. It is shown as if every change were accepted: insertions are kept and deletions are left out.");

    /// <summary>Gets the <c>DocxCommentsDropped</c> code: the document's comments are left out.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.13.4</remarks>
    public static DiagnosticCode DocxCommentsDropped { get; } = new(nameof(DocxCommentsDropped), DiagnosticArea.Docx, DiagnosticSeverity.Information, "ISO/IEC 29500-1 §17.13.4",
        "The document has comments. They are left out; the text they comment on is kept.");

    /// <summary>Gets the <c>DocxImageNotDecoded</c> code: a picture is not a PNG or JPEG image the converter can read, or it is linked rather than embedded, so it is left out.</summary>
    /// <remarks>ISO/IEC 29500-1 §20.2.2.5</remarks>
    public static DiagnosticCode DocxImageNotDecoded { get; } = new(nameof(DocxImageNotDecoded), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §20.2.2.5",
        "A picture is in a format the conversion cannot read, cannot be decoded, or is linked to an external file, which is never fetched. It is left out.");

    /// <summary>Gets the <c>DocxImageAlternateTextMissing</c> code: a picture has no description and is not marked decorative, so it is laid out as decorative.</summary>
    /// <remarks>ISO 32000-2 §14.9.3</remarks>
    public static DiagnosticCode DocxImageAlternateTextMissing { get; } = new(nameof(DocxImageAlternateTextMissing), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO 32000-2 §14.9.3",
        "A picture has no description (alternate text) and is not marked decorative. It is laid out as a decorative artifact, which assistive technology skips; add a description in the source document.");

    /// <summary>Gets the <c>DocxStyleChainBroken</c> code: a style is based on a style that does not exist, or the chain loops or is too deep, so the chain is cut there.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.7.4.3</remarks>
    public static DiagnosticCode DocxStyleChainBroken { get; } = new(nameof(DocxStyleChainBroken), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §17.7.4.3",
        "A style is based on a style that does not exist, or its chain of base styles loops or is deeper than the conversion follows. The chain is cut at that point.");

    /// <summary>Gets the <c>DocxNumberingSimplified</c> code: a list level's number format or text is laid out in a simpler form.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.9</remarks>
    public static DiagnosticCode DocxNumberingSimplified { get; } = new(nameof(DocxNumberingSimplified), DiagnosticArea.Docx, DiagnosticSeverity.Information, "ISO/IEC 29500-1 §17.9",
        "A list level uses a number format the conversion does not support, or a number text that includes other levels' numbers. The level is numbered in decimal, or with its own number only.");

    /// <summary>Gets the <c>DocxSectionBreakApproximated</c> code: a continuous, odd-page or even-page section break starts a new page.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.6.22</remarks>
    public static DiagnosticCode DocxSectionBreakApproximated { get; } = new(nameof(DocxSectionBreakApproximated), DiagnosticArea.Docx, DiagnosticSeverity.Information, "ISO/IEC 29500-1 §17.6.22",
        "A section starts with a continuous, odd-page or even-page break. The section starts on the next page instead.");

    /// <summary>Gets the <c>DocxLinkDropped</c> code: a hyperlink's target is missing or uses a scheme that is not allowed, so its text is kept without the link.</summary>
    /// <remarks>ISO/IEC 29500-1 §17.16.22</remarks>
    public static DiagnosticCode DocxLinkDropped { get; } = new(nameof(DocxLinkDropped), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO/IEC 29500-1 §17.16.22",
        "A hyperlink's relationship is missing, its target uses a scheme other than http, https or mailto, or the bookmark it points to does not exist. Its text is kept without the link.");

    /// <summary>Gets the <c>DocxTitleMissing</c> code: the document properties have no title, so the first heading is used as the document title, or none is set.</summary>
    /// <remarks>ISO 32000-2 §14.3.3</remarks>
    public static DiagnosticCode DocxTitleMissing { get; } = new(nameof(DocxTitleMissing), DiagnosticArea.Docx, DiagnosticSeverity.Warning, "ISO 32000-2 §14.3.3",
        "The document properties have no title. The text of the first heading is used as the PDF title; without a heading the PDF has no title, which tagged output needs.");

    /// <summary>Gets every code of this area, in declaration order.</summary>
    internal static DiagnosticCode[] Codes { get; } =
    [
        DocxPartMissing,
        DocxPartMalformed,
        DocxLimitExceeded,
        DocxContentDropped,
        DocxFloatPlacedInline,
        DocxNotesDropped,
        DocxFormattingIgnored,
        DocxTrackedChangesAccepted,
        DocxCommentsDropped,
        DocxImageNotDecoded,
        DocxImageAlternateTextMissing,
        DocxStyleChainBroken,
        DocxNumberingSimplified,
        DocxSectionBreakApproximated,
        DocxLinkDropped,
        DocxTitleMissing,
    ];
}
