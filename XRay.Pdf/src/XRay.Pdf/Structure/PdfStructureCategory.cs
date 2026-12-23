namespace XRay.Pdf.Structure;

/// <summary>The role a standard structure element plays in the basic layout model of tagged PDF.</summary>
/// <remarks>
/// ISO 32000-2 §14.8.3.2 and §14.8.4.1: the Category column of Tables 364 to 375, and of ISO/TS 32005 Tables 2 and 3 for the types
/// only the PDF 1.7 namespace has. <see cref="PdfStructureElement.Category"/> decides between <see cref="Block"/> and
/// <see cref="Inline"/> for the types that can be either.
/// </remarks>
public enum PdfStructureCategory
{
    /// <summary>A whole document or a fragment of one: <c>Document</c>, <c>DocumentFragment</c>.</summary>
    /// <remarks>ISO 32000-2 §14.8.4.3, Table 364.</remarks>
    Document = 0,

    /// <summary>
    /// A grouping element: it groups other elements and has no direct effect on layout. <c>Part</c>, <c>Sect</c>, <c>Div</c>,
    /// <c>Aside</c>, <c>NonStruct</c>, <c>Title</c>, and in the PDF 1.7 namespace <c>Art</c>, <c>BlockQuote</c>, <c>TOC</c>,
    /// <c>TOCI</c>, <c>Index</c> and <c>Private</c>.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.3.2, Table 365 and Table 366 (<c>Title</c>); ISO/TS 32005 Table 2.</remarks>
    Grouping = 1,

    /// <summary>
    /// A block-level structure element (BLSE): stacked in the block-progression direction. <c>P</c>, <c>H</c>, <c>Hn</c>,
    /// <c>Table</c> and <c>Caption</c>, and an element of a type that can be either that is not used inside a block-level element.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.3.2, §14.8.4.1, Tables 366, 371 and 372.</remarks>
    Block = 2,

    /// <summary>
    /// An inline-level structure element (ILSE): packed into the lines of a block-level element. <c>Sub</c>, <c>Lbl</c>,
    /// <c>Span</c>, <c>Em</c>, <c>Strong</c>, the ruby and warichu types, in the PDF 1.7 namespace <c>Quote</c>, <c>Note</c>,
    /// <c>Reference</c>, <c>BibEntry</c> and <c>Code</c>, and an element of a type that can be either that is used inside a
    /// block-level element.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.3.2, §14.8.4.1, Tables 367 to 369; ISO/TS 32005 Table 3.</remarks>
    Inline = 3,

    /// <summary>
    /// A part internal to a list or a table: <c>LI</c>, <c>LBody</c>, <c>TR</c>, <c>TH</c>, <c>TD</c>, <c>THead</c>, <c>TBody</c>,
    /// <c>TFoot</c>.
    /// </summary>
    /// <remarks>ISO 32000-2 Tables 370 and 371 ("Internal to").</remarks>
    Internal = 4,
}
