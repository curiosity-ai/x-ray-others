using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Document;

/// <summary>
/// Every well-formed corpus file opens with zero diagnostics (tests/Corpus/README.md, "Well-formed files"; ADR 0005): a diagnostic
/// means a "shall" was violated or data was repaired, never that a "should" was not followed. ISO 32000-2 §7.5, §7.7.
/// </summary>
public sealed class WellFormedCorpusTests
{
    [Theory]
    [MemberData(nameof(Corpus.WellFormedFiles), MemberType = typeof(Corpus))]
    public void A_well_formed_file_opens_and_walks_its_pages_with_no_diagnostics(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));

        int expectedPages = fileName switch
        {
            "page-tree-inherited.pdf" or "linearized.pdf" or "linearized-xref-stream.pdf" or "linearized-flate-hints.pdf" or "acroform-fields.pdf" or "annotations-nozoom.pdf" or "transparency-groups.pdf" or "text-tagged-spanning.pdf" or "text-tagged-spanning-image.pdf" or "output-intent-cmyk.pdf" or "layout-figures.pdf" or "text-replace.pdf" or "optional-content-type3.pdf" or "compare-original.pdf" or "redact-mixed.pdf" or "duplicate-simple-font-subsets.pdf" or "article-threads.pdf" => 2,
            "number-tree-deep.pdf" or "page-labels.pdf" => 12,
            "page-rotation.pdf" => 4,
            "optional-content-pages.pdf" or "layout-three-column.pdf" or "layout-tables.pdf" or "duplicate-font-subsets.pdf" or "compare-revised.pdf" or "document-parts.pdf" => 3,
            "text-render-modes.pdf" => 5,
            _ => 1,
        };
        Assert.Equal(expectedPages, document.Pages.Count);
        foreach (PdfPage page in document.Pages)
        {
            Assert.True(page.MediaBox.Width > 0 && page.MediaBox.Height > 0);
            Assert.NotNull(page.Resources);
        }

        // Information records a legal feature X-Ray.Pdf keeps but does not use, such as an XFA form.
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity > XRay.Pdf.Diagnostics.DiagnosticSeverity.Information);
    }
}
