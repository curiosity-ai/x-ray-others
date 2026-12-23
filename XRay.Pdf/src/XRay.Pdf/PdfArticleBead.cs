using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>A bead of an article thread: one rectangle of one page holding part of the article.</summary>
/// <remarks>
/// ISO 32000-2 §12.4.3 (PDF 1.1), Table 163. Read from <see cref="PdfArticleThread.Beads"/> or <see cref="PdfPage.ArticleBeads"/>
/// (the page's <c>B</c> array). A live view over the bead dictionary: every property reads it when called and nothing is written.
/// </remarks>
public sealed class PdfArticleBead
{
    private static readonly CosName TKey = new("T");
    private static readonly CosName NKey = new("N");
    private static readonly CosName VKey = new("V");
    private static readonly CosName PKey = new("P");
    private static readonly CosName RKey = new("R");

    private readonly PdfDocument _document;

    internal PdfArticleBead(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the bead dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 163.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the bead, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the thread the bead belongs to (<c>T</c>), or <see langword="null"/> when the bead does not say.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 163: required only for the first bead of a thread.</remarks>
    public PdfArticleThread? Thread =>
        ViewReading.Get(_document, Dictionary, TKey) is CosDictionary thread
            ? new PdfArticleThread(_document, thread, ViewReading.ReferenceOf(Dictionary, TKey))
            : null;

    /// <summary>Gets the next bead in the thread (<c>N</c>, required); the last bead's is the first bead. <see langword="null"/> when missing.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 163.</remarks>
    public PdfArticleBead? Next => Read(_document, Dictionary, NKey);

    /// <summary>Gets the previous bead in the thread (<c>V</c>, required); the first bead's is the last bead. <see langword="null"/> when missing.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 163.</remarks>
    public PdfArticleBead? Previous => Read(_document, Dictionary, VKey);

    /// <summary>Gets the page the bead appears on (<c>P</c>, required), or <see langword="null"/> when it is missing or is not a page of the document.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 163.</remarks>
    public PdfPage? Page =>
        ViewReading.Get(_document, Dictionary, PKey) is CosDictionary page && _document.Pages.TryGetPage(page, out PdfPage? found) ? found : null;

    /// <summary>Gets the location of the bead on its page in default user space (<c>R</c>, required), normalized; <see langword="null"/> when missing or not four numbers.</summary>
    /// <remarks>ISO 32000-2 §12.4.3, Table 163, and §7.9.5.</remarks>
    public PdfRectangle? Rectangle => ViewReading.Rectangle(_document, Dictionary, RKey);

    /// <summary>Reads the bead an entry refers to, or <see langword="null"/> when the entry is absent or not a dictionary.</summary>
    internal static PdfArticleBead? Read(PdfDocument document, CosDictionary owner, CosName key) =>
        ViewReading.Get(document, owner, key) is CosDictionary bead
            ? new PdfArticleBead(document, bead, ViewReading.ReferenceOf(owner, key))
            : null;

    /// <summary>Reads a page's <c>B</c> array (§12.4.3); elements that are not dictionaries are skipped with a diagnostic.</summary>
    internal static IReadOnlyList<PdfArticleBead> ReadPage(PdfDocument document, CosObject? value, CosReference? owner)
    {
        switch (document.Resolve(value))
        {
            case CosNull:
                return [];
            case CosArray array:
                var beads = new List<PdfArticleBead>(array.Count);
                foreach (CosObject element in array)
                {
                    if (document.Resolve(element) is CosDictionary dictionary)
                    {
                        beads.Add(new PdfArticleBead(document, dictionary, element as CosReference));
                    }
                    else
                    {
                        ViewReading.Warn(document, DocumentDiagnostics.ArticleThreadInvalid, "An element of the page's B array is not a bead dictionary; it is skipped.", element as CosReference ?? owner);
                    }
                }

                return beads;
            default:
                ViewReading.Warn(document, DocumentDiagnostics.ArticleThreadInvalid, "The page's B entry shall be an array of references to bead dictionaries; it is ignored.", value as CosReference ?? owner);
                return [];
        }
    }
}
