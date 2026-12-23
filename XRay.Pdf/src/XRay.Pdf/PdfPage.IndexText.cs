using XRay.Pdf.Text;

namespace XRay.Pdf;

/// <content>Indexable text output: ISO 32000-2 §9.10, §14.8.2.2 and §14.8.2.6.</content>
public sealed partial class PdfPage
{
    /// <summary>Extracts the page's text ready for a search index: normalized, split into word tokens with offsets, and mappable back to quads.</summary>
    /// <param name="options">How to normalize and what to include; <see langword="null"/> for the defaults.</param>
    /// <returns>The page's index text, with this page's index (-1 when the page is no longer in its document).</returns>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for the first deviation found in the content, its fonts or the structure tree.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.10, §14.8.2.2, §14.8.2.4 and §14.8.2.6. The text is what <see cref="ExtractText()"/> returns, in reading order,
    /// with artifacts left out unless <see cref="IndexOptions.IncludeArtifacts"/> asks for them; extraction's repairs are recorded in
    /// <see cref="PdfDocument.Diagnostics"/> as usual. See <see cref="PageIndexText"/>.
    /// </remarks>
    public PageIndexText ExtractIndexText(IndexOptions? options = null)
    {
        options ??= new IndexOptions();
        TextPage text = ExtractText(new TextExtractionOptions().WithArtifacts(options.IncludeArtifacts), null);
        return PageIndexText.Create(text, _document.Pages.IndexOf(this), options);
    }
}
