using XRay.Pdf.Structure;

namespace XRay.Pdf;

/// <content>Tagged-PDF validation of a document as read: the structure tree against ISO 32000-2 §14.8 and ISO/TS 32005.</content>
public sealed partial class PdfDocument
{
    /// <summary>What a machine could check of tagged PDF and <see cref="ValidateTaggedPdf"/> does not.</summary>
    private static readonly IReadOnlyList<string> TaggedPdfRulesNotChecked =
    [
        "ISO 32000-2 14.8.2",
        "ISO 32000-2 14.8.4.8",
        "ISO 32000-2 14.8.5.4",
        "ISO 32000-2 Annex L (children that shall not occur unless the parent element is used as a grouping level element)",
    ];

    /// <summary>
    /// Checks the document's structure tree, as read, against the rules of tagged PDF and lists the ones it does not meet, each with
    /// the clause that states it: the mark information, structure types that resolve to no standard type, undeclared namespaces, the
    /// parent-child relationships between the standard structure elements, and standard attributes on element types they do not apply
    /// to. With <see cref="PdfTaggedPdfConformance.NamespaceInclusion"/>, also the rules ISO/TS 32005 adds for a document that uses
    /// the PDF 1.7 and PDF 2.0 standard structure namespaces together. Nothing is changed and nothing is saved.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An element counts by the standard type its type resolves to through the role maps. Annex L governs the elements of the PDF 2.0
    /// namespace; ISO/TS 32005 Table 5 extends it to the PDF 1.7 namespace, except in a document of PDF 1.7 elements alone
    /// (<see cref="PdfTaggedPdfValidation.UsesOnlyPdf17Namespace"/>), which neither holds to a containment table. <c>Part</c>,
    /// <c>Div</c> and <c>NonStruct</c> take the containment rules of their parent. Passing is necessary for tagged PDF, not
    /// sufficient: <see cref="PdfConformanceValidation{TViolation}.RulesNotChecked"/> lists what is left to a full validator, the
    /// page content rules of §14.8.2 among them. A read: safe alongside other reads and renders while nobody changes the document. In
    /// strict mode a structure repair throws, as any read does; a well-formed file that does not conform never throws.
    /// </para>
    /// <para>ISO 32000-2 §14.8.1, §14.8.4.1, §14.8.4.2, §14.8.4.3, §14.8.4.7.3, §14.8.5, §14.8.6.2 and Annex L; ISO/TS 32005 clauses 4 to 7.</para>
    /// </remarks>
    /// <param name="conformance">
    /// The rules to check; <see langword="null"/> for ISO/TS 32005's when the file declares conformance with it
    /// (<see cref="PdfDeclaration.StructureNamespaceInclusion"/> in its XMP metadata) and tagged PDF's otherwise.
    /// </param>
    /// <returns>The violations, the claim, and the coverage of the checks.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is not a defined value.</exception>
    public PdfTaggedPdfValidation ValidateTaggedPdf(PdfTaggedPdfConformance? conformance = null)
    {
        if (conformance is { } asked && asked is not (PdfTaggedPdfConformance.TaggedPdf or PdfTaggedPdfConformance.NamespaceInclusion))
        {
            throw new ArgumentOutOfRangeException(nameof(conformance), conformance, "Validation checks tagged PDF or ISO/TS 32005.");
        }

        bool declared = Declarations.Any(static declaration => declaration.ConformsTo == PdfDeclaration.StructureNamespaceInclusion);
        PdfTaggedPdfConformance level = conformance ?? (declared ? PdfTaggedPdfConformance.NamespaceInclusion : PdfTaggedPdfConformance.TaggedPdf);
        bool namespaceInclusion = level == PdfTaggedPdfConformance.NamespaceInclusion;
        IReadOnlyList<PdfTaggedPdfRuleViolation> violations = TaggedPdfValidator.Validate(this, namespaceInclusion, out bool usesOnlyPdf17);
        return new PdfTaggedPdfValidation(level, namespaceInclusion ? declared : MarkInfo.Marked, violations, usesOnlyPdf17, TaggedPdfRulesNotChecked);
    }
}
