namespace XRay.Pdf;

/// <summary>A PDF/X conformance level a save can target (<see cref="PdfSaveOptions.PdfXConformance"/>) or a file can be validated against.</summary>
/// <remarks>
/// ISO 15930-4 (PDF/X-1a:2003) and ISO 15930-7 (PDF/X-4). Neither standard is in the repository: the levels and their
/// rules follow the public descriptions of the Ghent Workgroup and of preflight vendors, and are not checked against the ISO text.
/// ISO 32000-2 §14.11.5 (output intents) and §14.11.2 (page boundaries) define what the rules check.
/// </remarks>
public enum PdfXConformance
{
    /// <summary>No PDF/X conformance: the save neither checks nor claims any.</summary>
    None,

    /// <summary>
    /// PDF/X-1a:2003 (ISO 15930-4): blind exchange of print-ready CMYK and spot colour. PDF 1.4 at most, a <c>GTS_PDFX</c> output intent,
    /// every font embedded, device CMYK and gray, Separation and DeviceN colour only, no transparency, no encryption, a trim or art box
    /// on every page, and the <c>GTS_PDFXVersion</c> and <c>Trapped</c> entries of the document information dictionary.
    /// </summary>
    /// <remarks>ISO 15930-4 (not in the repository; rules not checked against the ISO text).</remarks>
    PdfX1a2003,

    /// <summary>
    /// PDF/X-4 (ISO 15930-7): colour-managed exchange. PDF 1.6 or 1.7, a <c>GTS_PDFX</c> output intent with an ICC output profile,
    /// ICC-based colour, transparency and optional content allowed, every font embedded, no encryption, a trim or art box on every
    /// page, and the <c>pdfxid:GTS_PDFXVersion</c> identification in the XMP metadata.
    /// </summary>
    /// <remarks>ISO 15930-7 (not in the repository; rules not checked against the ISO text).</remarks>
    PdfX4,
}
