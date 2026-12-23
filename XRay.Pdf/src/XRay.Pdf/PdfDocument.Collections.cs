using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>Writing portable collections (portfolios, issue 682 upstream): ISO 32000-2 §12.3.5 and §7.11.6.</content>
public sealed partial class PdfDocument
{
    /// <summary>Creates a new, empty portable collection and makes it the document's, replacing any collection the catalog has.</summary>
    /// <param name="view">The initial presentation; <see cref="PdfCollectionView.Navigator"/> is refused.</param>
    /// <returns>The collection; add schema fields with <see cref="PdfCollection.AddField"/> and files with <see cref="AddEmbeddedFile(string, ReadOnlySpan{byte})"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="view"/> is <see cref="PdfCollectionView.Navigator"/>, which needs a navigator (§12.3.6, parse-and-preserve).</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="view"/> is not a defined value.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §7.7.2, Table 29 (<c>Collection</c>), and §12.3.5, Table 153: an indirect
    /// <c>&lt;&lt; /Type /Collection /View /D &gt;&gt;</c>. A collection it replaces stays in the file until a save that removes
    /// unreachable objects. Minimum version PDF 1.7, which a later save raises the document to (or refuses in strict mode).
    /// </para>
    /// <para>
    /// A viewer without portfolio support shows the document's own pages, so a portfolio should have a cover page that says what the
    /// collection holds (§12.3.5.1, NOTE 2); this method adds none. A mutation: no read may run concurrently with it.
    /// </para>
    /// </remarks>
    public PdfCollection CreateCollection(PdfCollectionView view = PdfCollectionView.Details)
    {
        CosName viewName = PdfCollection.ViewName(view);
        var dictionary = new CosDictionary
        {
            [KnownNames.Type] = FileAndLayerNames.Collection,
            [FileAndLayerNames.View] = viewName,
        };
        CosReference reference = AddObject(dictionary);
        Catalog[FileAndLayerNames.Collection] = reference;
        RequireFeature(VersionedFeatures.Collection);
        return new PdfCollection(this, dictionary, reference);
    }
}
