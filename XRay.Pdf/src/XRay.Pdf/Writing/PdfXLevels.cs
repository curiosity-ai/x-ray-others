namespace XRay.Pdf.Writing;

/// <summary>What each <see cref="PdfXConformance"/> level stands for: its name, its identification and the PDF versions it allows.</summary>
/// <remarks>
/// ISO 15930-4 (PDF/X-1a:2003) and ISO 15930-7 (PDF/X-4), not in the repository: the values follow the Ghent Workgroup's public
/// descriptions and are not checked against the ISO text.
/// </remarks>
internal static class PdfXLevels
{
    private static readonly PdfVersion Pdf14 = new(1, 4);
    private static readonly PdfVersion Pdf16 = new(1, 6);
    private static readonly PdfVersion Pdf17 = new(1, 7);

    /// <summary>The level's name, as messages give it: <c>PDF/X-1a:2003</c>, <c>PDF/X-4</c>.</summary>
    public static string Describe(this PdfXConformance conformance) => conformance == PdfXConformance.PdfX4 ? "PDF/X-4" : "PDF/X-1a:2003";

    /// <summary>The value of <c>GTS_PDFXVersion</c> that identifies the level.</summary>
    public static string VersionName(this PdfXConformance conformance) => conformance.Describe();

    /// <summary>The latest PDF version a file of the level may be: 1.4 for PDF/X-1a:2003, 1.7 for PDF/X-4 (PDF 2.0 is PDF/X-6's).</summary>
    public static PdfVersion Ceiling(this PdfXConformance conformance) => conformance == PdfXConformance.PdfX4 ? Pdf17 : Pdf14;

    /// <summary>The earliest PDF version a file of the level may be: 1.6 for PDF/X-4; <see langword="null"/> for PDF/X-1a:2003.</summary>
    public static PdfVersion? Minimum(this PdfXConformance conformance) => conformance == PdfXConformance.PdfX4 ? Pdf16 : null;

    /// <summary>
    /// The level a <c>GTS_PDFXVersion</c> value claims, or <see langword="null"/> when it claims none X-Ray.Pdf checks
    /// (<c>PDF/X-1a:2001</c>, <c>PDF/X-3</c>, <c>PDF/X-4p</c>, <c>PDF/X-5g</c>).
    /// </summary>
    public static PdfXConformance? FromVersionName(string? name) => name?.Trim() switch
    {
        "PDF/X-1a:2003" => PdfXConformance.PdfX1a2003,
        "PDF/X-4" => PdfXConformance.PdfX4,
        _ => null,
    };
}
