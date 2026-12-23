namespace XRay.Pdf;

/// <summary>
/// The outcome of <see cref="PdfDocument.ValidatePdfA"/>: the PDF/A level checked, whether the file claims it, the rules it breaks,
/// and the rules the check leaves to veraPDF.
/// </summary>
/// <remarks>
/// ISO 19005-2, -3 and -4, cited by veraPDF validation-profile rule identifiers (the standard is not in the repository).
/// <para>
/// ISO 19005-2 §6.1.2, §6.1.3, §6.1.7, §6.1.10, §6.2.2, §6.2.3, §6.2.4.3, §6.2.4.4, §6.2.5, §6.2.6, §6.2.8, §6.2.9, §6.2.10, §6.2.11,
/// §6.3, §6.4, §6.5, §6.6, §6.7 (level A), §6.8, §6.9, §6.10 and §6.11.
/// </para>
/// <para>ISO 19005-3 §6.1.2, §6.2.11, §6.6, §6.7 (level A) and §6.8.</para>
/// <para>
/// ISO 19005-4 §6.1.2, §6.1.3, §6.1.6, §6.1.9, §6.1.12, §6.2.2, §6.2.3, §6.2.4.3, §6.2.4.4, §6.2.4.6, §6.2.5, §6.2.7, §6.2.8, §6.2.9,
/// §6.2.10, §6.3, §6.4, §6.6, §6.7, §6.9, §6.10, §6.11 and §6.12.
/// </para>
/// </remarks>
public sealed class PdfAValidation : PdfConformanceValidation<PdfARuleViolation>
{
    internal PdfAValidation(PdfAConformance conformance, bool isClaimed, IReadOnlyList<PdfARuleViolation> violations, IReadOnlyList<string> rulesNotChecked)
        : base(isClaimed, violations, rulesNotChecked) => Conformance = conformance;

    /// <summary>Gets the level checked: the one asked for, or the one the file claims.</summary>
    public PdfAConformance Conformance { get; }
}
