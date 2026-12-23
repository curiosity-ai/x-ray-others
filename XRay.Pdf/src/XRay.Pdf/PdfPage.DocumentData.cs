using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>
/// Typed views of page-level data that is otherwise only preserved: article beads, page-piece data, the document part,
/// the Web Capture attributes, and writing a page's own output intent. ISO 32000-2 §7.7.3.3, Table 31.
/// </content>
public sealed partial class PdfPage
{
    private static readonly CosName BKey = new("B");
    private static readonly CosName IDKey = new("ID");
    private static readonly CosName PZKey = new("PZ");

    /// <summary>Gets the article beads on the page (<c>B</c>, PDF 1.1), in drawing order; empty when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.3.3, Table 31, and §12.4.3. Read on every call. An entry that is not an array is ignored and an element that
    /// is not a bead dictionary is skipped, each with an <c>ArticleThreadInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfArticleBead> ArticleBeads => PdfArticleBead.ReadPage(_document, Dictionary.GetValueOrDefault(BKey), Reference);

    /// <summary>Gets the private data PDF processors keep with the page (<c>PieceInfo</c>, PDF 1.3), or <see langword="null"/> when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.3.3, Table 31, and §14.5. Read on every call. A value that is not a dictionary is ignored with a
    /// <c>PagePieceInvalid</c> diagnostic.
    /// </remarks>
    public PdfPagePiece? PagePiece => PdfPagePiece.Read(_document, Dictionary, Reference);

    /// <summary>Gets the document part whose page range holds the page (<c>DPart</c>, PDF 2.0), or <see langword="null"/> when the page is in none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.3.3, Table 31, and §14.12.3: the leaf of the document part hierarchy the page belongs to. A value that is not
    /// a dictionary is ignored with a <c>DocumentPartInvalid</c> diagnostic.
    /// </remarks>
    public PdfDocumentPart? DocumentPart => PdfDocumentPart.ReadPage(_document, Dictionary.GetValueOrDefault(PdfDocumentPart.DPartKey), Reference);

    /// <summary>
    /// Gets the digital identifier of the Web Capture content set the page belongs to (<c>ID</c>, PDF 1.3): the key of that set in
    /// the name dictionary's <c>IDS</c> tree. Empty when the page has none.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.7.3.3, Table 31, and §14.10.6 (deprecated in PDF 2.0).</remarks>
    public ReadOnlyMemory<byte> WebCaptureId => _document.Resolve(Dictionary.GetValueOrDefault(IDKey)) is CosString id ? id.Bytes.ToArray() : ReadOnlyMemory<byte>.Empty;

    /// <summary>
    /// Gets the page's preferred zoom factor (<c>PZ</c>, PDF 1.3): the magnification at which one unit of default user space is one
    /// pixel of the source Web Capture scaled down. <see langword="null"/> when absent or not a positive number.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.7.3.3, Table 31, and §14.10.6 (deprecated in PDF 2.0).</remarks>
    public double? PreferredZoom => ViewReading.Number(_document, Dictionary, PZKey) is { } zoom and > 0 ? zoom : null;

    /// <summary>Adds an output intent to the end of the page's own <c>OutputIntents</c> array.</summary>
    /// <param name="subtype">The output intent subtype (<c>S</c>), such as <c>GTS_PDFX</c>.</param>
    /// <param name="outputConditionIdentifier">The identifier of the output condition (<c>OutputConditionIdentifier</c>), or <c>Custom</c>.</param>
    /// <param name="destinationProfile">The ICC profile of the output condition (<c>DestOutputProfile</c>), or empty for none.</param>
    /// <param name="outputCondition">The human-readable name of the output condition (<c>OutputCondition</c>), or <see langword="null"/>.</param>
    /// <param name="registryName">The registry the condition is defined in (<c>RegistryName</c>), or <see langword="null"/>.</param>
    /// <param name="info">Further human-readable information on the condition (<c>Info</c>), or <see langword="null"/>.</param>
    /// <returns>The view of the new output intent, the last of <see cref="OutputIntents"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="subtype"/> or <paramref name="outputConditionIdentifier"/> is <see langword="null"/> or empty, or
    /// <paramref name="destinationProfile"/> is not an ICC profile of a kind an ICCBased colour space allows (§8.6.5.5).
    /// </exception>
    /// <remarks>
    /// ISO 32000-2 §14.11.5 and §7.7.3.3, Table 31 (PDF 2.0): a later save raises an earlier document to 2.0. As
    /// <see cref="PdfDocument.AddOutputIntent"/>; the page's own output intents take precedence over the document's for that page. A
    /// mutation.
    /// </remarks>
    public PdfOutputIntent AddOutputIntent(
        string subtype,
        string outputConditionIdentifier,
        ReadOnlyMemory<byte> destinationProfile = default,
        string? outputCondition = null,
        string? registryName = null,
        string? info = null)
    {
        PdfOutputIntent intent = PdfOutputIntent.Add(_document, Dictionary, Reference, subtype, outputConditionIdentifier, destinationProfile, outputCondition, registryName, info);
        _document.RequireFeature(VersionedFeatures.PageOutputIntent);
        return intent;
    }

    /// <summary>Removes an output intent from the page's own <c>OutputIntents</c> array.</summary>
    /// <param name="intent">An output intent of <see cref="OutputIntents"/>.</param>
    /// <returns><see langword="true"/> when the array held the output intent; <see langword="false"/> when it did not and nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="intent"/> is <see langword="null"/>.</exception>
    /// <remarks>ISO 32000-2 §14.11.5. As <see cref="PdfDocument.RemoveOutputIntent"/>. A mutation when it returns <see langword="true"/>.</remarks>
    public bool RemoveOutputIntent(PdfOutputIntent intent) => PdfOutputIntent.Remove(_document, Dictionary, intent);
}
