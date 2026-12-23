namespace XRay.Pdf;

/// <summary>
/// The outcome of validating a document against a conformance standard without changing it: whether the file claims the level
/// checked, the rules it breaks, and the rules the check leaves to a full validator. The PDF/A and PDF/UA validation results derive from it.
/// </summary>
/// <typeparam name="TViolation">The standard's finding.</typeparam>
/// <remarks>
/// ISO 19005 (PDF/A) and ISO 14289 (PDF/UA), cited by the identifiers of the reference validator's profile (veraPDF).
/// </remarks>
public abstract class PdfConformanceValidation<TViolation>
    where TViolation : IPdfRuleViolation
{
    private protected PdfConformanceValidation(bool isClaimed, IReadOnlyList<TViolation> violations, IReadOnlyList<string> rulesNotChecked)
    {
        IsClaimed = isClaimed;
        Violations = violations;
        RulesNotChecked = rulesNotChecked;
    }

    /// <summary>Gets whether the file's metadata claims the level validated (the derived type's <c>Conformance</c>).</summary>
    public bool IsClaimed { get; }

    /// <summary>
    /// Gets whether the document breaks none of the rules checked. It may still break one of <see cref="RulesNotChecked"/>, which a
    /// full validator such as veraPDF checks.
    /// </summary>
    public bool IsConformant => Violations.Count == 0;

    /// <summary>Gets the rules the document breaks, one entry per finding, with the object it was found on when known.</summary>
    public IReadOnlyList<TViolation> Violations { get; }

    /// <summary>
    /// Gets the rules of the standard the check does not cover, or covers only in part: a rule identifier (<c>6.2.5-5</c>) or a
    /// clause, for every rule under it (<c>6.2.11.2</c>).
    /// </summary>
    public IReadOnlyList<string> RulesNotChecked { get; }
}
