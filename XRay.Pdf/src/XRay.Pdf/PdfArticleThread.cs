using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>An article thread: the sequential flow of one article through beads that need not be on consecutive pages.</summary>
/// <remarks>
/// ISO 32000-2 §12.4.3 (PDF 1.1), Table 162. Read from <see cref="PdfDocument.ArticleThreads"/> (the catalog's <c>Threads</c>
/// array). A live view over the thread dictionary: every property reads it when called and nothing is written.
/// </remarks>
public sealed class PdfArticleThread
{
    /// <summary>The longest chain of beads followed: a chain that never returns to its first bead ends here.</summary>
    internal const int MaxBeads = 1 << 20;

    private static readonly CosName FKey = new("F");
    private static readonly CosName IKey = new("I");
    private static readonly CosName MetadataKey = new("Metadata");

    private readonly PdfDocument _document;

    internal PdfArticleThread(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the thread dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 162.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the thread, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the first bead of the thread (<c>F</c>, required), or <see langword="null"/> when it is missing or not a dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 162. A thread without a first bead is reported as <c>ArticleThreadInvalid</c> when <see cref="Beads"/> is read.</remarks>
    public PdfArticleBead? FirstBead => PdfArticleBead.Read(_document, Dictionary, FKey);

    /// <summary>Gets the thread information dictionary (<c>I</c>): the title, author and dates of the article; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 162: it has the syntax of the document information dictionary (§14.3.3).</remarks>
    public PdfDocumentInformation? Information =>
        ViewReading.Get(_document, Dictionary, IKey) is CosDictionary information
            ? new PdfDocumentInformation(_document, information, ViewReading.ReferenceOf(Dictionary, IKey) ?? Reference)
            : null;

    /// <summary>Gets the metadata stream of the thread (<c>Metadata</c>, PDF 2.0), or <see langword="null"/> when absent or not a stream.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 162, and §14.3.2.</remarks>
    public PdfMetadata? Metadata =>
        ViewReading.Get(_document, Dictionary, MetadataKey) is CosStream stream
            ? new PdfMetadata(_document, stream, ViewReading.ReferenceOf(Dictionary, MetadataKey))
            : null;

    /// <summary>Gets the beads of the thread in reading order: from <see cref="FirstBead"/> through each bead's <c>N</c> entry.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.4.3, Table 163: the beads form a doubly linked list whose last bead's <c>N</c> refers to the first. Read on
    /// every call. A thread without a first bead reads as empty; a chain that breaks (an <c>N</c> that is missing or not a
    /// dictionary) or that returns to a bead other than the first ends there. Each is reported as <c>ArticleThreadInvalid</c>.
    /// </remarks>
    public IReadOnlyList<PdfArticleBead> Beads
    {
        get
        {
            if (FirstBead is not { } first)
            {
                Report("An article thread shall have an F entry referring to its first bead (Table 162); the thread has no beads.");
                return [];
            }

            var beads = new List<PdfArticleBead> { first };
            var seen = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance) { first.Dictionary };
            PdfArticleBead bead = first;
            while (beads.Count < MaxBeads)
            {
                if (bead.Next is not { } next)
                {
                    Report("An article bead shall have an N entry referring to the next bead (Table 163); the thread ends at the bead without one.");
                    break;
                }

                if (ReferenceEquals(next.Dictionary, first.Dictionary))
                {
                    break;
                }

                if (!seen.Add(next.Dictionary))
                {
                    Report("The beads of an article thread shall be chained back to the first bead (Table 163); the chain returns to another bead and ends there.");
                    break;
                }

                beads.Add(next);
                bead = next;
            }

            return beads;
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Information?.Title ?? "Article thread";

    /// <summary>Reads the catalog's <c>Threads</c> array (§12.4.3); elements that are not dictionaries are skipped with a diagnostic.</summary>
    internal static IReadOnlyList<PdfArticleThread> Read(PdfDocument document, CosObject? value, CosReference? owner)
    {
        switch (document.Resolve(value))
        {
            case CosNull:
                return [];
            case CosArray array:
                var threads = new List<PdfArticleThread>(array.Count);
                foreach (CosObject element in array)
                {
                    if (document.Resolve(element) is CosDictionary dictionary)
                    {
                        threads.Add(new PdfArticleThread(document, dictionary, element as CosReference));
                    }
                    else
                    {
                        ViewReading.Warn(document, DocumentDiagnostics.ArticleThreadInvalid, "An element of the catalog's Threads array is not a thread dictionary; it is skipped.", element as CosReference ?? owner);
                    }
                }

                return threads;
            default:
                ViewReading.Warn(document, DocumentDiagnostics.ArticleThreadInvalid, "The catalog's Threads entry shall be an array of thread dictionaries; it is ignored.", value as CosReference ?? owner);
                return [];
        }
    }

    private void Report(string message) => ViewReading.Warn(_document, DocumentDiagnostics.ArticleThreadInvalid, message, Reference);
}
