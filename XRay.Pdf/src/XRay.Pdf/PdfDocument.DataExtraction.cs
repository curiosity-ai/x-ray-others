using XRay.Pdf.Text;

namespace XRay.Pdf;

/// <content>Rule- and template-based data extraction: ISO 32000-2 §9.10 and §14.8.2.5.</content>
public sealed partial class PdfDocument
{
    /// <summary>Extracts the fields and tables a template describes: values beside labels, text in regions and tables by their headers.</summary>
    /// <param name="template">The rules to run.</param>
    /// <param name="cancellationToken">Stops the extraction: checked while a page's content is read and between matches.</param>
    /// <returns>
    /// The result, rule by rule. Absent data is not an error: a field the document does not have has a <see langword="null"/> value,
    /// and a document without text (a scan) gives an empty result.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="template"/> is <see langword="null"/>.</exception>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for the first deviation found in a page's content, its fonts or the structure tree.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="System.Text.RegularExpressions.RegexMatchTimeoutException">A regular expression of the template ran longer than its timeout.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.10, §14.8.2.5 and §14.8.4.8.3; the rules are <see cref="LabelRule"/>'s, <see cref="RegionRule"/>'s and
    /// <see cref="TableRule"/>'s. Each page is extracted once per call, as <see cref="PdfPage.ExtractText()"/> extracts it, and the
    /// layout tree is built only when the template has a table rule; nothing is kept on the document. Extraction's repairs are
    /// recorded in <see cref="Diagnostics"/> as usual; the rules record none. A read: other reads, renders and extractions may run
    /// concurrently, no mutation may.
    /// </remarks>
    public ExtractionResult ExtractData(ExtractionTemplate template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        return DataExtractor.Run(this, template, cancellationToken);
    }
}
