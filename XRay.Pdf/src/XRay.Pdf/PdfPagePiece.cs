using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>
/// A page-piece dictionary: private data PDF processors keep with a document, a page or a form XObject, one data dictionary per
/// processor or well-known data type.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.5 (PDF 1.3; the catalog's since PDF 1.4), Table 350. Read from <see cref="PdfDocument.PagePiece"/>,
/// <see cref="PdfPage.PagePiece"/> or <see cref="Graphics.PdfFormXObject.PagePiece"/> (the <c>PieceInfo</c> entry). A live view:
/// every property reads the dictionary when called and nothing is written. The private data is exposed, never interpreted.
/// </remarks>
public sealed class PdfPagePiece
{
    internal static readonly CosName PieceInfoKey = new("PieceInfo");

    private readonly PdfDocument _document;

    private PdfPagePiece(PdfDocument document, CosDictionary dictionary, CosReference? reference, CosReference? owner)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
        Owner = reference ?? owner;
    }

    /// <summary>Gets the page-piece dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.5, Table 350.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the page-piece dictionary, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the data dictionaries, in the order written, each under the name of its processor or data type.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.5, Tables 350 and 351. Read on every call. An entry whose value is not a dictionary is skipped with a
    /// <c>PagePieceInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfPagePieceData> Entries
    {
        get
        {
            var entries = new List<PdfPagePieceData>(Dictionary.Count);
            foreach (KeyValuePair<CosName, CosObject> pair in Dictionary)
            {
                if (_document.Resolve(pair.Value) is CosDictionary data)
                {
                    entries.Add(new PdfPagePieceData(_document, pair.Key, data, pair.Value as CosReference ?? Owner));
                }
                else
                {
                    ViewReading.Warn(
                        _document,
                        DocumentDiagnostics.PagePieceInvalid,
                        $"The page-piece dictionary's {pair.Key.Value} entry shall be a data dictionary (Table 350); it is skipped.",
                        pair.Value as CosReference ?? Owner);
                }
            }

            return entries;
        }
    }

    private CosReference? Owner { get; }

    /// <summary>Finds the data dictionary of a processor or data type.</summary>
    /// <param name="name">The key in the page-piece dictionary, such as a processor's registered name.</param>
    /// <returns>The data dictionary, or <see langword="null"/> when the page-piece dictionary has none under that name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <remarks>ISO 32000-2 §14.5, Table 350.</remarks>
    public PdfPagePieceData? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var key = new CosName(name);
        return Dictionary.TryGetValue(key, out CosObject? value) && _document.Resolve(value) is CosDictionary data
            ? new PdfPagePieceData(_document, key, data, value as CosReference ?? Owner)
            : null;
    }

    /// <summary>Reads a <c>PieceInfo</c> entry (§14.5); a value that is not a dictionary is ignored with a diagnostic.</summary>
    /// <param name="document">The document.</param>
    /// <param name="holder">The catalog, page object or form dictionary.</param>
    /// <param name="owner">The holder's reference, for diagnostics.</param>
    internal static PdfPagePiece? Read(PdfDocument document, CosDictionary holder, CosReference? owner)
    {
        holder.TryGetValue(PieceInfoKey, out CosObject? entry);
        switch (document.Resolve(entry))
        {
            case CosNull:
                return null;
            case CosDictionary dictionary:
                return new PdfPagePiece(document, dictionary, entry as CosReference, owner);
            default:
                ViewReading.Warn(document, DocumentDiagnostics.PagePieceInvalid, "The PieceInfo entry shall be a page-piece dictionary; it is ignored.", entry as CosReference ?? owner);
                return null;
        }
    }
}

/// <summary>A data dictionary of a page-piece dictionary: when one PDF processor last changed the content, and its private data.</summary>
/// <remarks>ISO 32000-2 §14.5, Table 351. A live view over the data dictionary.</remarks>
public sealed class PdfPagePieceData
{
    private static readonly CosName LastModifiedKey = new("LastModified");
    private static readonly CosName PrivateKey = new("Private");

    private readonly PdfDocument _document;
    private readonly CosReference? _reference;

    internal PdfPagePieceData(PdfDocument document, CosName name, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        _reference = reference;
        Name = name;
        Dictionary = dictionary;
    }

    /// <summary>Gets the key of the data dictionary in the page-piece dictionary: the name of a PDF processor or of a well-known data type.</summary>
    /// <remarks>ISO 32000-2 §14.5, Table 350.</remarks>
    public CosName Name { get; }

    /// <summary>Gets the data dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.5, Table 351.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>
    /// Gets when the processor last modified the content of the document, page or form (<c>LastModified</c>, required);
    /// <see langword="null"/> when missing or unreadable.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.5, Table 351, and §7.9.4. Dates of data dictionaries "shall be compared only for equality". A missing date is
    /// reported as <c>PagePieceInvalid</c>, a date that does not follow §7.9.4 as <c>DateInvalid</c> or <c>DateUnreadable</c>.
    /// </remarks>
    public PdfDate? LastModified
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, LastModifiedKey) is not CosString)
            {
                ViewReading.Warn(
                    _document,
                    DocumentDiagnostics.PagePieceInvalid,
                    $"The data dictionary {Name.Value} shall have a LastModified date (Table 351); its date is unknown.",
                    _reference);
                return null;
            }

            return ViewReading.Date(_document, Dictionary, LastModifiedKey, _reference);
        }
    }

    /// <summary>Gets the processor's private data (<c>Private</c>), resolved: typically a dictionary; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.5, Table 351: a value of any type.</remarks>
    public CosObject? Private => ViewReading.Get(_document, Dictionary, PrivateKey);

    /// <inheritdoc/>
    public override string ToString() => Name.Value;
}
