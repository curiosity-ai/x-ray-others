namespace XRay.Pdf;

/// <summary>
/// The printing condition a PDF/X save writes as the document's <c>GTS_PDFX</c> output intent (<see cref="PdfSaveOptions.PdfXOutputIntent"/>):
/// the characterized condition's identifier, its registry and, for PDF/X-4 and conditions not in a registry, the ICC output profile.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.11.5, Table 401. The profile is supplied by the caller; X-Ray.Pdf bundles none. ISO 15930-4 and ISO 15930-7 are
/// not in the repository: what each level requires of the output intent follows the Ghent Workgroup's public descriptions and is not
/// checked against the ISO text.
/// </remarks>
public sealed class PdfXOutputIntent
{
    /// <summary>
    /// Gets the identifier of the characterized printing condition (<c>OutputConditionIdentifier</c>), such as <c>FOGRA39</c> or
    /// <c>CGATS21_CRPC1</c>, or <c>Custom</c> for a condition not in a registry.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 401.</remarks>
    public required string OutputConditionIdentifier { get; init; }

    /// <summary>Gets a human-readable description of the printing condition (<c>OutputCondition</c>), or <see langword="null"/> for none.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 401.</remarks>
    public string? OutputCondition { get; init; }

    /// <summary>
    /// Gets the registry the identifier is in (<c>RegistryName</c>), <c>http://www.color.org</c> (the ICC characterization data registry)
    /// by default.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 401.</remarks>
    public string RegistryName { get; init; } = "http://www.color.org";

    /// <summary>
    /// Gets the ICC output profile of the printing condition (<c>DestOutputProfile</c>): required for PDF/X-4 and for a condition not
    /// in a registry; empty (the default) for none. PDF/X-1a:2003 needs a CMYK or gray profile below ICC version 4.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 401.</remarks>
    public ReadOnlyMemory<byte> DestinationProfile { get; init; }
}
