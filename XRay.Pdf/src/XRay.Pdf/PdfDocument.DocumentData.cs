using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>
/// Typed views of document-level data that is otherwise only preserved: article threads, page-piece data, Web Capture,
/// document parts, and writing an output intent. ISO 32000-2 §7.7.2, §12.4.3, §14.5, §14.10, §14.11.5, §14.12.
/// </content>
public sealed partial class PdfDocument
{
    private static readonly CosName ThreadsKey = new("Threads");
    private static readonly CosName SpiderInfoKey = new("SpiderInfo");
    private static readonly CosName DPartRootKey = new("DPartRoot");

    /// <summary>Gets the document's article threads (<c>Threads</c>, PDF 1.1), in the order written; empty when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29, and §12.4.3. Read on every call. An entry that is not an array is ignored and an element that is
    /// not a thread dictionary is skipped, each with an <c>ArticleThreadInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfArticleThread> ArticleThreads => PdfArticleThread.Read(this, Catalog.GetValueOrDefault(ThreadsKey), CatalogReference);

    /// <summary>Gets the private data PDF processors keep with the document (<c>PieceInfo</c>, PDF 1.4), or <see langword="null"/> when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29, and §14.5. Read on every call. A value that is not a dictionary is ignored with a
    /// <c>PagePieceInvalid</c> diagnostic.
    /// </remarks>
    public PdfPagePiece? PagePiece => PdfPagePiece.Read(this, Catalog, CatalogReference);

    /// <summary>Gets the Web Capture information of the document (<c>SpiderInfo</c>, PDF 1.3), or <see langword="null"/> when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29, and §14.10.2 (deprecated in PDF 2.0). Read on every call. A value that is not a dictionary is
    /// ignored with a <c>WebCaptureInvalid</c> diagnostic. Nothing is ever fetched from the URLs it records.
    /// </remarks>
    public PdfWebCapture? WebCapture => PdfWebCapture.Read(this, Catalog.GetValueOrDefault(SpiderInfoKey), CatalogReference);

    /// <summary>
    /// Gets the Web Capture content sets of the document: the values of the name dictionary's <c>URLS</c> tree and then of its
    /// <c>IDS</c> tree, each content set once. Empty when the document has neither tree.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.10.3 and §14.10.4 (deprecated in PDF 2.0): a value of either tree is one content set or an array of them. A
    /// fresh walk of both trees on every call. A value or an array element that is not a dictionary is skipped with a
    /// <c>WebCaptureInvalid</c> diagnostic. The trees themselves are <see cref="PdfNameDictionary.Urls"/> and
    /// <see cref="PdfNameDictionary.Ids"/>.
    /// </remarks>
    public IReadOnlyList<PdfWebCaptureContentSet> WebCaptureContentSets
    {
        get
        {
            if (Names is not { } names)
            {
                return [];
            }

            var sets = new List<PdfWebCaptureContentSet>();
            var seen = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
            Collect(names.Urls);
            Collect(names.Ids);
            return sets;

            void Collect(PdfNameTree? tree)
            {
                if (tree is null)
                {
                    return;
                }

                foreach (KeyValuePair<CosString, CosObject> entry in tree)
                {
                    if (Resolve(entry.Value) is CosArray array)
                    {
                        foreach (CosObject element in array)
                        {
                            Add(element, tree.RootReference);
                        }
                    }
                    else
                    {
                        Add(entry.Value, tree.RootReference);
                    }
                }
            }

            void Add(CosObject value, CosReference? owner)
            {
                if (Resolve(value) is not CosDictionary dictionary)
                {
                    ViewReading.Warn(
                        this,
                        DocumentDiagnostics.WebCaptureInvalid,
                        "A value of the URLS or IDS name tree shall be a Web Capture content set or an array of content sets (§14.10.3); it is skipped.",
                        value as CosReference ?? owner);
                }
                else if (seen.Add(dictionary))
                {
                    sets.Add(new PdfWebCaptureContentSet(this, dictionary, value as CosReference));
                }
            }
        }
    }

    /// <summary>Gets the root of the document part hierarchy (<c>DPartRoot</c>, PDF 2.0), or <see langword="null"/> when the document has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29, and §14.12. Read on every call. A value that is not a dictionary is ignored with a
    /// <c>DocumentPartInvalid</c> diagnostic.
    /// </remarks>
    public PdfDocumentPartRoot? DocumentParts => PdfDocumentPartRoot.Read(this, Catalog.GetValueOrDefault(DPartRootKey), CatalogReference);

    /// <summary>Adds an output intent to the end of the document's <c>OutputIntents</c> array.</summary>
    /// <param name="subtype">The output intent subtype (<c>S</c>), such as <c>GTS_PDFX</c>, <c>GTS_PDFA1</c> or <c>ISO_PDFE1</c>.</param>
    /// <param name="outputConditionIdentifier">
    /// The identifier of the output condition (<c>OutputConditionIdentifier</c>): the name of a production condition in a registry,
    /// or <c>Custom</c> for one that <paramref name="destinationProfile"/> describes.
    /// </param>
    /// <param name="destinationProfile">
    /// The ICC profile of the output condition (<c>DestOutputProfile</c>), or empty for none. Table 401 requires it when the
    /// identifier does not name a standard production condition; that is not checked.
    /// </param>
    /// <param name="outputCondition">The human-readable name of the output condition (<c>OutputCondition</c>), or <see langword="null"/>.</param>
    /// <param name="registryName">The registry the condition is defined in (<c>RegistryName</c>), conventionally a URI, or <see langword="null"/>.</param>
    /// <param name="info">Further human-readable information on the condition (<c>Info</c>), or <see langword="null"/>.</param>
    /// <returns>The view of the new output intent, the last of <see cref="OutputIntents"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="subtype"/> or <paramref name="outputConditionIdentifier"/> is <see langword="null"/> or empty, or
    /// <paramref name="destinationProfile"/> is not an ICC profile of a kind an ICCBased colour space allows (§8.6.5.5).
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.11.5, Table 401 (PDF 1.4): a later save raises an earlier document to 1.4. The profile is written as a new
    /// compressed stream with <c>N</c> from its header. The requirements PDF/X, PDF/A and PDF/E place on the entries of their own
    /// subtypes are not checked; a PDF/A save (<see cref="PdfSaveOptions"/>) and
    /// <see cref="ConvertColors(Graphics.DeviceColorModel, PdfColorConversionOptions)"/> add theirs themselves.
    /// </para>
    /// <para>
    /// The first output intent with a profile is the one in effect for rendering and colour conversion, so an output intent added
    /// here takes effect only when no earlier one has a profile. A mutation.
    /// </para>
    /// </remarks>
    public PdfOutputIntent AddOutputIntent(
        string subtype,
        string outputConditionIdentifier,
        ReadOnlyMemory<byte> destinationProfile = default,
        string? outputCondition = null,
        string? registryName = null,
        string? info = null)
    {
        PdfOutputIntent intent = PdfOutputIntent.Add(this, Catalog, CatalogReference, subtype, outputConditionIdentifier, destinationProfile, outputCondition, registryName, info);
        RequireFeature(VersionedFeatures.OutputIntent);
        return intent;
    }

    /// <summary>Removes an output intent from the document's <c>OutputIntents</c> array.</summary>
    /// <param name="intent">An output intent of <see cref="OutputIntents"/>.</param>
    /// <returns><see langword="true"/> when the array held the output intent; <see langword="false"/> when it did not and nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="intent"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// ISO 32000-2 §14.11.5. The <c>OutputIntents</c> entry is removed with its last element. The output intent dictionary and its
    /// profile are left unreferenced; a full save leaves them out when nothing else refers to them. A mutation when it returns
    /// <see langword="true"/>.
    /// </remarks>
    public bool RemoveOutputIntent(PdfOutputIntent intent) => PdfOutputIntent.Remove(this, Catalog, intent);
}
