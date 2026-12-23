using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>A PDF/X rule a document does not meet.</summary>
/// <param name="Rule">
/// The rule: its group and test number, such as <c>boxes-1</c> (no trim or art box) or <c>color-1</c> (DeviceRGB in PDF/X-1a). ISO
/// 15930 is not in the repository, so the rules are named by group (<c>version</c>, <c>identification</c>, <c>output-intent</c>,
/// <c>encryption</c>, <c>boxes</c>, <c>fonts</c>, <c>postscript</c>, <c>actions</c>, <c>color</c>, <c>transparency</c>, <c>opi</c>,
/// <c>compression</c>, <c>optional-content</c>) rather than by clause.
/// </param>
/// <param name="Message">What in the document breaks it.</param>
/// <remarks>
/// ISO 15930-4 (PDF/X-1a:2003) and ISO 15930-7 (PDF/X-4), not in the repository: the rules follow the Ghent Workgroup's public
/// descriptions and preflight vendors' rule names, and are not checked against the ISO text.
/// </remarks>
public readonly record struct PdfXRuleViolation(string Rule, string Message) : IPdfRuleViolation
{
    /// <summary>Gets the group the rule belongs to: the rule without its test number, <c>boxes</c> for <c>boxes-1</c>.</summary>
    /// <remarks>ISO 15930-4 and ISO 15930-7 (not in the repository).</remarks>
    public string Clause => Rule is null ? string.Empty : Rule.LastIndexOf('-') is > 0 and var dash ? Rule[..dash] : Rule;

    /// <summary>Gets the indirect object the rule fails on, when known; <see langword="null"/> otherwise.</summary>
    public CosReference? Reference { get; init; }
}

/// <summary>
/// The outcome of <see cref="PdfDocument.ValidatePdfX"/>: the PDF/X level checked, whether the file claims it, the rules it breaks, and
/// the rules the check leaves out.
/// </summary>
/// <remarks>
/// ISO 15930-4 (PDF/X-1a:2003) and ISO 15930-7 (PDF/X-4), not in the repository: the rules follow the Ghent Workgroup's public
/// descriptions and are not checked against the ISO text. ISO 32000-2 §14.11.5 and §14.11.2.
/// </remarks>
public sealed class PdfXValidation : PdfConformanceValidation<PdfXRuleViolation>
{
    internal PdfXValidation(PdfXConformance conformance, bool isClaimed, IReadOnlyList<PdfXRuleViolation> violations, IReadOnlyList<string> rulesNotChecked)
        : base(isClaimed, violations, rulesNotChecked) => Conformance = conformance;

    /// <summary>Gets the level checked: the one asked for, or the one the file claims.</summary>
    public PdfXConformance Conformance { get; }
}
