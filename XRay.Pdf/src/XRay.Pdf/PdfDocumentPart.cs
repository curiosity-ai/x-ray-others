using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>The root of the document part hierarchy: the tree that groups the pages of a file into sub-documents and their parts.</summary>
/// <remarks>
/// ISO 32000-2 §14.12 (PDF 2.0), Table 408. Read from <see cref="PdfDocument.DocumentParts"/> (the catalog's <c>DPartRoot</c>). A
/// live view over the DPartRoot dictionary: every property reads it when called and nothing is written.
/// </remarks>
public sealed class PdfDocumentPartRoot
{
    internal static readonly CosName DPartRootNodeKey = new("DPartRootNode");
    private static readonly CosName RecordLevelKey = new("RecordLevel");
    private static readonly CosName NodeNameListKey = new("NodeNameList");

    private readonly PdfDocument _document;

    internal PdfDocumentPartRoot(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the DPartRoot dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 408.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the DPartRoot dictionary, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the document part at the root of the hierarchy (<c>DPartRootNode</c>, required), or <see langword="null"/> when missing or not a dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 408. A missing or malformed entry is reported as <c>DocumentPartInvalid</c>.</remarks>
    public PdfDocumentPart? RootNode
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, DPartRootNodeKey) is CosDictionary node)
            {
                return new PdfDocumentPart(_document, node, ViewReading.ReferenceOf(Dictionary, DPartRootNodeKey), parent: null);
            }

            ViewReading.Warn(_document, DocumentDiagnostics.DocumentPartInvalid, "A DPartRoot dictionary shall have a DPartRootNode entry referring to the root DPart dictionary (Table 408); the hierarchy has no parts.", Reference);
            return null;
        }
    }

    /// <summary>
    /// Gets the zero-based level of the hierarchy whose parts each correspond to one document, when the file encodes several
    /// (<c>RecordLevel</c>); <see langword="null"/> when absent.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 408.</remarks>
    public int? RecordLevel =>
        ViewReading.Int32(_document, Dictionary, RecordLevelKey, new EntryReport(_document, DocumentDiagnostics.DocumentPartInvalid, Reference, "The DPartRoot dictionary"));

    /// <summary>Gets the names of the levels of the hierarchy, from the root node's level down (<c>NodeNameList</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 408: one name per level, each an XML name token. Elements that are not names are skipped with a diagnostic.</remarks>
    public IReadOnlyList<string> NodeNames
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, NodeNameListKey))
            {
                case null:
                    return [];
                case CosArray array:
                    var names = new List<string>(array.Count);
                    foreach (CosObject element in array)
                    {
                        if (_document.Resolve(element) is CosName name)
                        {
                            names.Add(name.Value);
                        }
                        else
                        {
                            ViewReading.Warn(_document, DocumentDiagnostics.DocumentPartInvalid, "An element of the DPartRoot dictionary's NodeNameList is not a name (Table 408); it is skipped.", Reference);
                        }
                    }

                    return names;
                default:
                    ViewReading.Warn(_document, DocumentDiagnostics.DocumentPartInvalid, "The DPartRoot dictionary's NodeNameList shall be an array of names (Table 408); it is ignored.", Reference);
                    return [];
            }
        }
    }

    /// <summary>Reads the catalog's <c>DPartRoot</c> entry (§14.12.2); a value that is not a dictionary is ignored with a diagnostic.</summary>
    internal static PdfDocumentPartRoot? Read(PdfDocument document, CosObject? entry, CosReference? owner)
    {
        switch (document.Resolve(entry))
        {
            case CosNull:
                return null;
            case CosDictionary dictionary:
                return new PdfDocumentPartRoot(document, dictionary, entry as CosReference);
            default:
                ViewReading.Warn(document, DocumentDiagnostics.DocumentPartInvalid, "The catalog's DPartRoot entry shall refer to a DPartRoot dictionary; it is ignored.", entry as CosReference ?? owner);
                return null;
        }
    }
}

/// <summary>A document part: a node of the document part hierarchy, holding either child parts or a range of pages, with its metadata.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.12 (PDF 2.0), Table 409. Reached from <see cref="PdfDocumentPartRoot.RootNode"/> through <see cref="Children"/>,
/// or from a page through <see cref="PdfPage.DocumentPart"/>. Its entries are read live; <see cref="Parent"/> is the node it was
/// reached from (for a part read from a page, the node its <c>Parent</c> entry refers to).
/// </para>
/// <para>Document part metadata (<see cref="PartMetadata"/>) is exposed as stored, never interpreted.</para>
/// </remarks>
public sealed class PdfDocumentPart
{
    internal static readonly CosName DPartKey = new("DPart");
    private static readonly CosName ParentKey = new("Parent");
    private static readonly CosName DPartsKey = new("DParts");
    private static readonly CosName StartKey = new("Start");
    private static readonly CosName EndKey = new("End");
    private static readonly CosName DpmKey = new("DPM");
    private static readonly CosName AFKey = new("AF");
    private static readonly CosName MetadataKey = new("Metadata");
    private static readonly CosName DPartType = new("DPart");

    private readonly PdfDocument _document;
    private readonly PdfDocumentPart? _parent;
    private readonly bool _fromPage;

    internal PdfDocumentPart(PdfDocument document, CosDictionary dictionary, CosReference? reference, PdfDocumentPart? parent, bool fromPage = false)
    {
        _document = document;
        _parent = parent;
        _fromPage = fromPage;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the DPart dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 409.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the DPart dictionary, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the part this one belongs to, or <see langword="null"/> for the root node (whose <c>Parent</c> is the DPartRoot dictionary).</summary>
    /// <remarks>
    /// ISO 32000-2 §14.12.4.1, Table 409 (<c>Parent</c>, required). For a part reached through <see cref="Children"/> this is the
    /// part it was reached from; for a part read from a page it is the DPart dictionary its <c>Parent</c> entry refers to.
    /// </remarks>
    public PdfDocumentPart? Parent
    {
        get
        {
            if (!_fromPage)
            {
                return _parent;
            }

            return ViewReading.Get(_document, Dictionary, ParentKey) is CosDictionary parent && !parent.ContainsKey(PdfDocumentPartRoot.DPartRootNodeKey)
                ? new PdfDocumentPart(_document, parent, ViewReading.ReferenceOf(Dictionary, ParentKey), parent: null, fromPage: true)
                : null;
        }
    }

    /// <summary>Gets the parts immediately below this one (<c>DParts</c>: an array of arrays of DPart dictionaries), flattened in order; empty for a leaf.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.12.4.1, Table 409. Read on every call. Reported as <c>DocumentPartInvalid</c>: an entry that is not an array of
    /// arrays (an element that is itself a DPart dictionary is read as a part), an element that is not a DPart dictionary (skipped),
    /// a child that is one of this part's ancestors (skipped, so walking down always ends), and a part with both <c>DParts</c>
    /// and <c>Start</c>.
    /// </remarks>
    public IReadOnlyList<PdfDocumentPart> Children
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, DPartsKey))
            {
                case null:
                    return [];
                case CosArray groups:
                    if (Dictionary.ContainsKey(StartKey))
                    {
                        Report("A DPart dictionary shall not have both DParts and Start (Table 409); both are read.");
                    }

                    var children = new List<PdfDocumentPart>();
                    foreach (CosObject group in groups)
                    {
                        switch (_document.Resolve(group))
                        {
                            case CosArray parts:
                                foreach (CosObject part in parts)
                                {
                                    Add(children, part);
                                }

                                break;
                            case CosDictionary:
                                Report("Each element of a DParts array shall be an array of references to DPart dictionaries (Table 409); a DPart dictionary found in its place is read as a part.");
                                Add(children, group);
                                break;
                            default:
                                Report("An element of a DParts array is not an array of DPart dictionaries (Table 409); it is skipped.");
                                break;
                        }
                    }

                    return children;
                default:
                    Report("A DPart dictionary's DParts entry shall be an array of arrays (Table 409); it is ignored.");
                    return [];
            }
        }
    }

    /// <summary>Gets the first page of the part's page range (<c>Start</c>), or <see langword="null"/> when the part has none or it is not a page of the document.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 409: only a leaf has a page range.</remarks>
    public PdfPage? StartPage => ReadPage(StartKey);

    /// <summary>Gets the last page of the part's page range (<c>End</c>), or <see cref="StartPage"/> when the range is one page.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 409: <c>End</c> is present only when the range has more than one page.</remarks>
    public PdfPage? EndPage => Dictionary.ContainsKey(EndKey) ? ReadPage(EndKey) : StartPage;

    /// <summary>Gets the pages of the part's page range, from <see cref="StartPage"/> to <see cref="EndPage"/> in page tree order; empty when the part has no usable range.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.12.3 and §14.12.4.1, Table 409. A <c>Start</c> or <c>End</c> that is not a page of the document, or an
    /// <c>End</c> before its <c>Start</c>, is reported as <c>DocumentPartInvalid</c> and the range reads as empty.
    /// </remarks>
    public IReadOnlyList<PdfPage> Pages
    {
        get
        {
            if (!Dictionary.ContainsKey(StartKey))
            {
                if (Dictionary.ContainsKey(EndKey))
                {
                    Report("A DPart dictionary with an End entry shall have a Start entry (Table 409); it has no page range.");
                }

                return [];
            }

            if (StartPage is not { } start || EndPage is not { } end)
            {
                Report("A DPart dictionary's Start and End shall refer to page objects of the document (Table 409); it has no page range.");
                return [];
            }

            int first = _document.Pages.IndexOf(start), last = _document.Pages.IndexOf(end);
            if (first < 0 || last < first)
            {
                Report("A DPart dictionary's End page shall not come before its Start page (§14.12.3); it has no page range.");
                return [];
            }

            var pages = new PdfPage[last - first + 1];
            for (int index = first; index <= last; index++)
            {
                pages[index - first] = _document.Pages[index];
            }

            return pages;
        }
    }

    /// <summary>Gets the document part metadata dictionary (<c>DPM</c>): application-specific information for a production workflow; <see langword="null"/> when absent.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.12.4.2 and Table 409: it applies to this part only; its values are text strings, dates, arrays, dictionaries,
    /// booleans and numbers. Exposed as stored. A value that is not a dictionary is ignored with a <c>DocumentPartInvalid</c> diagnostic.
    /// </remarks>
    public CosDictionary? PartMetadata
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, DpmKey))
            {
                case null:
                    return null;
                case CosDictionary metadata:
                    return metadata;
                default:
                    Report("A DPart dictionary's DPM entry shall be a document part metadata dictionary (Table 409); it is ignored.");
                    return null;
            }
        }
    }

    /// <summary>Gets the files associated with the part (<c>AF</c>); empty when it has none.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 409, and §14.13.8. Read on every call, as <see cref="PdfDocument.AssociatedFiles"/> is.</remarks>
    public IReadOnlyList<PdfFileSpecification> AssociatedFiles => AssociatedFileReader.Read(_document, Dictionary.GetValueOrDefault(AFKey), Reference);

    /// <summary>Gets the metadata stream of the part (<c>Metadata</c>), or <see langword="null"/> when absent or not a stream.</summary>
    /// <remarks>ISO 32000-2 §14.12.4.1, Table 409, and §14.3.2.</remarks>
    public PdfMetadata? Metadata =>
        ViewReading.Get(_document, Dictionary, MetadataKey) is CosStream stream
            ? new PdfMetadata(_document, stream, ViewReading.ReferenceOf(Dictionary, MetadataKey))
            : null;

    /// <summary>Reads a page's <c>DPart</c> entry (§14.12.3); a value that is not a dictionary is ignored with a diagnostic.</summary>
    internal static PdfDocumentPart? ReadPage(PdfDocument document, CosObject? entry, CosReference? owner)
    {
        switch (document.Resolve(entry))
        {
            case CosNull:
                return null;
            case CosDictionary dictionary:
                return new PdfDocumentPart(document, dictionary, entry as CosReference, parent: null, fromPage: true);
            default:
                ViewReading.Warn(document, DocumentDiagnostics.DocumentPartInvalid, "The page's DPart entry shall refer to a DPart dictionary; it is ignored.", entry as CosReference ?? owner);
                return null;
        }
    }

    private void Add(List<PdfDocumentPart> children, CosObject value)
    {
        if (_document.Resolve(value) is not CosDictionary child)
        {
            Report("An element of a DParts array is not a DPart dictionary (Table 409); it is skipped.");
            return;
        }

        for (PdfDocumentPart? ancestor = this; ancestor is not null; ancestor = ancestor._parent)
        {
            if (ReferenceEquals(ancestor.Dictionary, child))
            {
                Report("A DPart dictionary shall not be its own descendant (§14.12.2); the child that is one of its ancestors is skipped.");
                return;
            }
        }

        if (ViewReading.Get(_document, child, KnownNames.Type) is { } type && !DPartType.Equals(type))
        {
            Report("A DPart dictionary's Type, if present, shall be DPart (Table 409); the dictionary is read as a part anyway.");
        }

        children.Add(new PdfDocumentPart(_document, child, value as CosReference, this));
    }

    private PdfPage? ReadPage(CosName key) =>
        ViewReading.Get(_document, Dictionary, key) is CosDictionary page && _document.Pages.TryGetPage(page, out PdfPage? found) ? found : null;

    private void Report(string message) => ViewReading.Warn(_document, DocumentDiagnostics.DocumentPartInvalid, message, Reference);
}
