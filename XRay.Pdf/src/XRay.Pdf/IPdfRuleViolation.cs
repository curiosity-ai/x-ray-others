using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>
/// A rule of a conformance standard that a document does not meet: one finding of a validation (the PDF/A and PDF/UA validation results).
/// </summary>
/// <remarks>
/// ISO 19005 (PDF/A) and ISO 14289 (PDF/UA), cited by the identifiers of the reference validator's profile (veraPDF): the
/// standards are not in the repository.
/// </remarks>
public interface IPdfRuleViolation
{
    /// <summary>
    /// Gets the rule's identifier, as the reference validator's profile states it: veraPDF's <c>6.2.11.4.1-1</c> for PDF/A, or
    /// <c>ISO 32000-2 7.5.5-1</c> for a rule outside that profile.
    /// </summary>
    string Rule { get; }

    /// <summary>Gets the clause of the standard the rule belongs to: <c>6.2.11.4.1</c>, the rule without its test number.</summary>
    string Clause { get; }

    /// <summary>Gets what in the document breaks the rule.</summary>
    string Message { get; }

    /// <summary>Gets the indirect object the rule fails on, when known; <see langword="null"/> otherwise.</summary>
    CosReference? Reference { get; }
}
