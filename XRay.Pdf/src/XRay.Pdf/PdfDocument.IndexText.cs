using XRay.Pdf.Content;
using XRay.Pdf.Text;

namespace XRay.Pdf;

/// <content>Indexable text output: ISO 32000-2 §9.10, §14.8.2.2 and §14.8.2.6.</content>
public sealed partial class PdfDocument
{
    /// <summary>Extracts every page's text ready for a search index, one page at a time.</summary>
    /// <param name="options">How to normalize and what to include; <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Stops the extraction: checked between pages and while a page's content is read.</param>
    /// <returns>
    /// The pages' index texts in page order, read lazily: each page is extracted as <see cref="PdfPage.ExtractIndexText"/> extracts it
    /// when the enumeration reaches it, and neither the document nor the enumeration keeps it once the next page is read, so indexing
    /// a file of thousands of pages holds one page at a time.
    /// </returns>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for the first deviation found in a page's content, its fonts or the structure tree.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.10, §14.8.2.2, §14.8.2.4 and §14.8.2.6; see <see cref="PageIndexText"/>. Extraction's repairs are recorded in
    /// <see cref="Diagnostics"/> as usual. A read: other reads and renders may run concurrently, no mutation may, and a caller may
    /// extract pages in parallel with <see cref="PdfPage.ExtractIndexText"/>.
    /// </remarks>
    public IEnumerable<PageIndexText> ExtractIndexText(IndexOptions? options = null, CancellationToken cancellationToken = default) =>
        ExtractIndexTextIterator(options ?? new IndexOptions(), cancellationToken);

    private IEnumerable<PageIndexText> ExtractIndexTextIterator(IndexOptions options, CancellationToken cancellationToken)
    {
        TextExtractionOptions extraction = new TextExtractionOptions()
            .WithArtifacts(options.IncludeArtifacts)
            .WithContentOptions(new ContentOptions().WithCancellation(cancellationToken));
        for (int index = 0; index < Pages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TextPage page = Pages[index].ExtractText(extraction, null);
            yield return PageIndexText.Create(page, index, options);
        }
    }
}
