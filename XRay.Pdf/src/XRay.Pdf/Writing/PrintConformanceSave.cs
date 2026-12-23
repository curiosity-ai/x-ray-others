namespace XRay.Pdf.Writing;

/// <summary>
/// The steps a save takes for a PDF/X conformance, reached only through <see cref="PdfSaveOptions.PrintSave"/>, which
/// only setting <see cref="PdfSaveOptions.PdfXConformance"/> fills: a save that never asks for PDF/X never reaches the PDF/X checker
/// and writer, so a trimmed (Native AOT) app that does not use PDF/X leaves them out.
/// </summary>
internal abstract class PrintConformanceSave
{
    /// <summary>The check step on the document as it is; reports each rule the save cannot meet.</summary>
    /// <returns>Whether every rule checked here can be met.</returns>
    public abstract bool Check(PdfDocument document, PdfSaveOptions options);

    /// <summary>Checks the features the save writes against the level's version ceiling.</summary>
    /// <returns>Whether the save still writes the conformance.</returns>
    public abstract bool CheckVersion(PdfDocument document, PdfSaveOptions options, IReadOnlyList<VersionedFeature> features);

    /// <summary>Adds the features a conformant PDF/X save writes.</summary>
    public abstract void AddFeatures(List<VersionedFeature> features, PdfXConformance conformance);

    /// <summary>Records that a lenient save does not claim the conformance it could not meet.</summary>
    public abstract void ReportNotIdentified(PdfDocument document, PdfSaveOptions options);

    /// <summary>Writes the <c>GTS_PDFX</c> output intent.</summary>
    public abstract void AddOutputIntent(PdfDocument document, PdfSaveOptions options);

    /// <summary>Writes the identification.</summary>
    /// <returns>Whether the document changed.</returns>
    public abstract bool Identify(PdfDocument document, PdfSaveOptions options, bool archival, PdfVersion layout);
}
