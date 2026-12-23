using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>The rules <see cref="PdfDocument.ValidateTaggedPdf"/> holds a structure tree to.</summary>
/// <remarks>ISO 32000-2 §14.8.1; ISO/TS 32005 §4.</remarks>
public enum PdfTaggedPdfConformance
{
    /// <summary>
    /// Tagged PDF as ISO 32000-2 defines it: <c>MarkInfo</c> <c>Marked</c> true, every structure element of a standard structure
    /// type or role mapped to one, namespaces declared, the elements of the PDF 2.0 standard structure namespace nested as Annex L
    /// allows, and standard attributes on the element types they apply to.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.1, §14.8.4.1, §14.8.4.2, §14.8.5, §14.8.6.2 and Annex L.</remarks>
    TaggedPdf,

    /// <summary>
    /// ISO/TS 32005 on top of <see cref="TaggedPdf"/>, for a document that uses the PDF 1.7 and PDF 2.0 standard structure namespaces
    /// together: a PDF 2.0 file, the types both namespaces define in the PDF 2.0 namespace, custom types in an explicit namespace, and
    /// the elements of both namespaces nested as its Table 5 allows. A document of PDF 1.7 elements alone is exempt from all but the
    /// version (§5.2).
    /// </summary>
    /// <remarks>ISO/TS 32005 clauses 4 to 7.</remarks>
    NamespaceInclusion,
}

/// <summary>A rule of tagged PDF a document does not meet, cited by the clause that states it.</summary>
/// <param name="Rule">
/// The rule: the standard and the clause, such as <c>ISO 32000-2 14.8.4.1</c> or <c>ISO/TS 32005 5.3</c>; a containment rule also names
/// the parent and child types, such as <c>ISO 32000-2 Annex L Table-P</c> or <c>ISO/TS 32005 7.2 TOC-P</c> (numbered headings are
/// <c>Hn</c>, content held directly is <c>content item</c>).
/// </param>
/// <param name="Message">What in the document breaks it.</param>
/// <remarks>ISO 32000-2 §14.8 and Annex L; ISO/TS 32005 clauses 5 to 7.</remarks>
public readonly record struct PdfTaggedPdfRuleViolation(string Rule, string Message) : IPdfRuleViolation
{
    /// <summary>Gets the standard that states the rule: <c>ISO 32000-2</c> or <c>ISO/TS 32005</c>.</summary>
    /// <remarks>ISO 32000-2 §14.8; ISO/TS 32005.</remarks>
    public string Standard { get; init; } = string.Empty;

    /// <summary>Gets the clause of <see cref="Standard"/> the rule belongs to: <c>14.8.4.1</c>, <c>Annex L</c>, <c>7.2</c>.</summary>
    /// <remarks>ISO 32000-2 §14.8 and Annex L; ISO/TS 32005 clauses 5 to 7.</remarks>
    public string Clause { get; init; } = string.Empty;

    /// <summary>Gets the structure element the rule fails on, when it is an indirect object; <see langword="null"/> for a rule about the document.</summary>
    public CosReference? Reference { get; init; }
}

/// <summary>
/// The outcome of <see cref="PdfDocument.ValidateTaggedPdf"/>: the rules of tagged PDF a document's structure tree does not meet,
/// each cited by its clause, and an honest account of what was not checked. PDF/UA builds on the same rules.
/// </summary>
/// <remarks>
/// <para>ISO 32000-2 §14.8.1, §14.8.4.1, §14.8.4.2, §14.8.4.3, §14.8.4.7.3, §14.8.5, §14.8.6.2 and Annex L.</para>
/// <para>ISO/TS 32005 §4, §5.1, §5.2, §5.3, §5.4, §5.5, §5.6, §6.2 and §7.2.</para>
/// </remarks>
public sealed class PdfTaggedPdfValidation : PdfConformanceValidation<PdfTaggedPdfRuleViolation>
{
    internal PdfTaggedPdfValidation(
        PdfTaggedPdfConformance conformance,
        bool isClaimed,
        IReadOnlyList<PdfTaggedPdfRuleViolation> violations,
        bool usesOnlyPdf17Namespace,
        IReadOnlyList<string> rulesNotChecked)
        : base(isClaimed, violations, rulesNotChecked)
    {
        Conformance = conformance;
        UsesOnlyPdf17Namespace = usesOnlyPdf17Namespace;
    }

    /// <summary>
    /// Gets the rules checked: the ones asked for, else ISO/TS 32005's when the file declares conformance with it and tagged PDF's
    /// otherwise. <see cref="PdfConformanceValidation{TViolation}.IsClaimed"/> is whether the file is marked as tagged
    /// (<c>MarkInfo</c> <c>Marked</c> true) for <see cref="PdfTaggedPdfConformance.TaggedPdf"/>, and whether it carries the
    /// <see cref="PdfDeclaration.StructureNamespaceInclusion"/> declaration for <see cref="PdfTaggedPdfConformance.NamespaceInclusion"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.1; ISO/TS 32005 §4, Table 1.</remarks>
    public PdfTaggedPdfConformance Conformance { get; }

    /// <summary>
    /// Gets whether every structure element is a PDF 1.7 element: in the PDF 1.7 standard structure namespace, by its <c>NS</c> entry
    /// or by having none, or role mapped to a type of it. Annex L says nothing about such a document, and ISO/TS 32005 holds it to
    /// the requirements of ISO 32000-1 instead of its own clauses 5.3 to 5.5 and Table 5: no containment rule is applied to it.
    /// <see langword="false"/> for a document without a structure tree.
    /// </summary>
    /// <remarks>ISO/TS 32005 §5.2.</remarks>
    public bool UsesOnlyPdf17Namespace { get; }
}
