using System.Diagnostics.CodeAnalysis;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>The kind of a Web Capture content set: its <c>S</c> entry.</summary>
/// <remarks>ISO 32000-2 §14.10.4.1, Table 388.</remarks>
public enum PdfWebCaptureContentSetKind
{
    /// <summary>A subtype the specification does not define, or none.</summary>
    Unknown,

    /// <summary>A page set (<c>SPS</c>): pages made from one source, such as an HTML file.</summary>
    PageSet,

    /// <summary>An image set (<c>SIS</c>): image XObjects made from one source, such as the frames of a GIF image.</summary>
    ImageSet,
}

/// <summary>How the source data of a Web Capture content set was accessed: the <c>S</c> entry of a source information dictionary.</summary>
/// <remarks>ISO 32000-2 §14.10.5.1, Table 391.</remarks>
public enum PdfWebCaptureSubmission
{
    /// <summary>Not accessed by a form submission (0, the default).</summary>
    None = 0,

    /// <summary>Accessed by an HTTP GET request (1).</summary>
    Get = 1,

    /// <summary>Accessed by an HTTP POST request (2).</summary>
    Post = 2,
}

/// <summary>The flags of a Web Capture command: its <c>F</c> entry.</summary>
/// <remarks>ISO 32000-2 §14.10.5.3, Table 394.</remarks>
[Flags]
public enum PdfWebCaptureCommandFlags
{
    /// <summary>No flag set (the default).</summary>
    None = 0,

    /// <summary>Bit 1: pages were retrieved only from the host of the initial URL.</summary>
    SameSite = 1 << 0,

    /// <summary>Bit 2: pages were retrieved only from the path of the initial URL.</summary>
    SamePath = 1 << 1,

    /// <summary>Bit 3: the command is a form submission.</summary>
    Submit = 1 << 2,
}

/// <summary>The Web Capture information dictionary: the version of the Web Capture data and the commands that built the file.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.10.2 (PDF 1.3; deprecated in PDF 2.0), Table 386. Read from <see cref="PdfDocument.WebCapture"/> (the catalog's
/// <c>SpiderInfo</c>). A live view over the dictionary: every property reads it when called and nothing is written.
/// </para>
/// <para>
/// Web Capture data records where content came from; it is exposed and never acted on: nothing is fetched from a URL. The content
/// database is read through <see cref="PdfDocument.WebCaptureContentSets"/>.
/// </para>
/// </remarks>
public sealed class PdfWebCapture
{
    private static readonly CosName VKey = new("V");
    private static readonly CosName CKey = new("C");

    private readonly PdfDocument _document;

    private PdfWebCapture(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the Web Capture information dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.10.2, Table 386.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the dictionary, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the Web Capture version number (<c>V</c>, required; 1.0 in a conforming file), or <see langword="null"/> when missing or not a number.</summary>
    /// <remarks>ISO 32000-2 §14.10.2, Table 386: a single real number, not a major and a minor version. A missing or malformed entry is reported as <c>WebCaptureInvalid</c>.</remarks>
    public double? Version
    {
        get
        {
            if (ViewReading.Number(_document, Dictionary, VKey, Issue) is { } version)
            {
                return version;
            }

            if (ViewReading.Get(_document, Dictionary, VKey) is null)
            {
                Issue.Report("The Web Capture information dictionary shall have a V entry (Table 386); its version is unknown.");
            }

            return null;
        }
    }

    /// <summary>Gets the commands that were used in building the file (<c>C</c>), in the order they were executed; empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.2, Table 386, and §14.10.5.3. Elements that are not dictionaries are skipped with a <c>WebCaptureInvalid</c> diagnostic.</remarks>
    public IReadOnlyList<PdfWebCaptureCommand> Commands
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, CKey))
            {
                case null:
                    return [];
                case CosArray array:
                    var commands = new List<PdfWebCaptureCommand>(array.Count);
                    foreach (CosObject element in array)
                    {
                        if (_document.Resolve(element) is CosDictionary command)
                        {
                            commands.Add(new PdfWebCaptureCommand(_document, command, element as CosReference));
                        }
                        else
                        {
                            Issue.Report("An element of the Web Capture information dictionary's C array is not a command dictionary; it is skipped.");
                        }
                    }

                    return commands;
                default:
                    Issue.Ignored(CKey, "an array of references to command dictionaries");
                    return [];
            }
        }
    }

    private EntryReport Issue => new(_document, DocumentDiagnostics.WebCaptureInvalid, Reference, "The Web Capture information dictionary");

    /// <summary>Reads the catalog's <c>SpiderInfo</c> entry (§14.10.2); a value that is not a dictionary is ignored with a diagnostic.</summary>
    internal static PdfWebCapture? Read(PdfDocument document, CosObject? entry, CosReference? owner)
    {
        switch (document.Resolve(entry))
        {
            case CosNull:
                return null;
            case CosDictionary dictionary:
                return new PdfWebCapture(document, dictionary, entry as CosReference);
            default:
                ViewReading.Warn(document, DocumentDiagnostics.WebCaptureInvalid, "The catalog's SpiderInfo entry shall be a Web Capture information dictionary; it is ignored.", entry as CosReference ?? owner);
                return null;
        }
    }

    /// <summary>Decodes an ASCII string entry (a URL, a content type, request headers) byte for byte.</summary>
    internal static string? Ascii(PdfDocument document, CosDictionary dictionary, CosName key, EntryReport report)
    {
        switch (ViewReading.Get(document, dictionary, key))
        {
            case null:
                return null;
            case CosString text:
                return Encoding.Latin1.GetString(text.Bytes);
            default:
                report.Ignored(key, "a string");
                return null;
        }
    }
}

/// <summary>A Web Capture command: one retrieval of source data from the Web, recorded so that it can be repeated.</summary>
/// <remarks>
/// ISO 32000-2 §14.10.5.3 (deprecated in PDF 2.0), Tables 393 and 394. A live view over the command dictionary. The command is
/// exposed, never executed.
/// </remarks>
public sealed class PdfWebCaptureCommand
{
    private static readonly CosName UrlKey = new("URL");
    private static readonly CosName LKey = new("L");
    private static readonly CosName FKey = new("F");
    private static readonly CosName PKey = new("P");
    private static readonly CosName CTKey = new("CT");
    private static readonly CosName HKey = new("H");
    private static readonly CosName SKey = new("S");

    private readonly PdfDocument _document;

    internal PdfWebCaptureCommand(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the command dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 393.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the command dictionary, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the initial URL from which source data were requested (<c>URL</c>, required), or <see langword="null"/> when missing.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 393. A missing or malformed entry is reported as <c>WebCaptureInvalid</c>.</remarks>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "The file may hold a malformed URL; the text is returned as stored.")]
    public string? Url
    {
        get
        {
            string? url = PdfWebCapture.Ascii(_document, Dictionary, UrlKey, Issue);
            if (url is null && ViewReading.Get(_document, Dictionary, UrlKey) is null)
            {
                Issue.Report("A Web Capture command dictionary shall have a URL entry (Table 393); it has none.");
            }

            return url;
        }
    }

    /// <summary>Gets the number of levels of pages retrieved from the initial URL (<c>L</c>). Default 1: the initial URL only.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 393.</remarks>
    public int Levels => ViewReading.Int32(_document, Dictionary, LKey, Issue) ?? 1;

    /// <summary>Gets the flags of the command (<c>F</c>). Default none; bits Table 394 does not define are dropped.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 394.</remarks>
    public PdfWebCaptureCommandFlags Flags =>
        (PdfWebCaptureCommandFlags)((ViewReading.Integer(_document, Dictionary, FKey, Issue) ?? 0) & 7);

    /// <summary>Gets the data that was posted to the URL (<c>P</c>): a string or a stream, resolved; <see langword="null"/> when absent (an HTTP GET request).</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 393. A value that is neither a string nor a stream is ignored with a diagnostic.</remarks>
    public CosObject? PostedData
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, PKey))
            {
                case null:
                    return null;
                case CosString or CosStream:
                    return ViewReading.Get(_document, Dictionary, PKey);
                default:
                    Issue.Ignored(PKey, "a string or a stream");
                    return null;
            }
        }
    }

    /// <summary>Gets the content type of the posted data (<c>CT</c>). Default <c>application/x-www-form-urlencoded</c>.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 393: present only for a POST request.</remarks>
    public string PostedContentType => PdfWebCapture.Ascii(_document, Dictionary, CTKey, Issue) ?? "application/x-www-form-urlencoded";

    /// <summary>Gets the additional HTTP request headers sent to the URL (<c>H</c>), each line ended by a carriage return and a line feed; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.3, Table 393.</remarks>
    public string? Headers => PdfWebCapture.Ascii(_document, Dictionary, HKey, Issue);

    /// <summary>Gets the command settings dictionary (<c>S</c>): the settings of the conversion engines, as stored; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.4, Table 395: <c>G</c> holds global settings and <c>C</c> those of each conversion engine.</remarks>
    public CosDictionary? Settings => ViewReading.Get(_document, Dictionary, SKey) as CosDictionary;

    private EntryReport Issue => new(_document, DocumentDiagnostics.WebCaptureInvalid, Reference, "The Web Capture command dictionary");

    /// <inheritdoc/>
    public override string ToString() => ViewReading.Get(_document, Dictionary, UrlKey) is CosString url ? Encoding.Latin1.GetString(url.Bytes) : string.Empty;
}

/// <summary>A Web Capture content set: the pages or the image XObjects made from one source, with where the source came from.</summary>
/// <remarks>
/// ISO 32000-2 §14.10.4 (deprecated in PDF 2.0), Tables 388 to 390. Read from <see cref="PdfDocument.WebCaptureContentSets"/> (the
/// values of the name dictionary's <c>URLS</c> and <c>IDS</c> trees). A live view over the content set dictionary.
/// </remarks>
public sealed class PdfWebCaptureContentSet
{
    private static readonly CosName SKey = new("S");
    private static readonly CosName IDKey = new("ID");
    private static readonly CosName OKey = new("O");
    private static readonly CosName SIKey = new("SI");
    private static readonly CosName CTKey = new("CT");
    private static readonly CosName TSKey = new("TS");
    private static readonly CosName TKey = new("T");
    private static readonly CosName TIDKey = new("TID");
    private static readonly CosName RKey = new("R");

    private readonly PdfDocument _document;

    internal PdfWebCaptureContentSet(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the content set dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.1, Table 388.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the content set dictionary, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets whether this is a page set or an image set (<c>S</c>, required).</summary>
    /// <remarks>ISO 32000-2 §14.10.4.1, Table 388. A missing subtype or one that is neither <c>SPS</c> nor <c>SIS</c> reads as unknown with a <c>WebCaptureInvalid</c> diagnostic.</remarks>
    public PdfWebCaptureContentSetKind Kind
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, SKey))
            {
                case CosName { Value: "SPS" }:
                    return PdfWebCaptureContentSetKind.PageSet;
                case CosName { Value: "SIS" }:
                    return PdfWebCaptureContentSetKind.ImageSet;
                default:
                    Issue.Report("A Web Capture content set's S entry shall be SPS or SIS (Table 388); the kind of the set is unknown.");
                    return PdfWebCaptureContentSetKind.Unknown;
            }
        }
    }

    /// <summary>Gets the digital identifier of the content set (<c>ID</c>, required): an MD5 digest of the source data; empty when missing.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.1, Table 388, and §14.10.3.3.</remarks>
    public ReadOnlyMemory<byte> Id => ViewReading.Get(_document, Dictionary, IDKey) is CosString id ? id.Bytes.ToArray() : ReadOnlyMemory<byte>.Empty;

    /// <summary>Gets the objects belonging to the content set (<c>O</c>, required), resolved, in the order written; empty when missing.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.1, Table 388: page objects for a page set, image XObjects for an image set. A missing or malformed array is reported.</remarks>
    public IReadOnlyList<CosObject> Objects
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, OKey) is not CosArray array)
            {
                Issue.Report("A Web Capture content set shall have an O array of references to its objects (Table 388); it has none.");
                return [];
            }

            var objects = new List<CosObject>(array.Count);
            foreach (CosObject element in array)
            {
                objects.Add(_document.Resolve(element));
            }

            return objects;
        }
    }

    /// <summary>Gets the pages of a page set, in the order they were added to the file; empty for an image set.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.2. Objects of <see cref="Objects"/> that are not pages of the document are left out.</remarks>
    public IReadOnlyList<PdfPage> Pages
    {
        get
        {
            var pages = new List<PdfPage>();
            if (ViewReading.Get(_document, Dictionary, OKey) is CosArray array)
            {
                foreach (CosObject element in array)
                {
                    if (_document.Resolve(element) is CosDictionary page && _document.Pages.TryGetPage(page, out PdfPage? found))
                    {
                        pages.Add(found);
                    }
                }
            }

            return pages;
        }
    }

    /// <summary>Gets the image XObjects of an image set; empty for a page set.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.3. Objects of <see cref="Objects"/> that are not image XObjects are left out.</remarks>
    public IReadOnlyList<PdfImage> Images
    {
        get
        {
            var images = new List<PdfImage>();
            if (ViewReading.Get(_document, Dictionary, OKey) is CosArray array)
            {
                foreach (CosObject element in array)
                {
                    if (_document.GetImage(element) is { } image)
                    {
                        images.Add(image);
                    }
                }
            }

            return images;
        }
    }

    /// <summary>Gets the sources from which the objects of the set were created (<c>SI</c>, required: one source information dictionary or an array of them); empty when missing.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391: one per distinct URL at which the same source data was found. A missing or malformed entry is reported.</remarks>
    public IReadOnlyList<PdfWebCaptureSource> Sources
    {
        get
        {
            Dictionary.TryGetValue(SIKey, out CosObject? entry);
            switch (_document.Resolve(entry))
            {
                case CosDictionary source:
                    return [new PdfWebCaptureSource(_document, source, entry as CosReference ?? Reference)];
                case CosArray array:
                    var sources = new List<PdfWebCaptureSource>(array.Count);
                    foreach (CosObject element in array)
                    {
                        if (_document.Resolve(element) is CosDictionary item)
                        {
                            sources.Add(new PdfWebCaptureSource(_document, item, element as CosReference ?? Reference));
                        }
                        else
                        {
                            Issue.Report("An element of a Web Capture content set's SI array is not a source information dictionary; it is skipped.");
                        }
                    }

                    return sources;
                default:
                    Issue.Report("A Web Capture content set shall have an SI entry: a source information dictionary or an array of them (Table 388); it has none.");
                    return [];
            }
        }
    }

    /// <summary>Gets the content type of the source (<c>CT</c>), such as <c>text/html</c>; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.1, Table 388.</remarks>
    public string? ContentType => PdfWebCapture.Ascii(_document, Dictionary, CTKey, Issue);

    /// <summary>Gets when the content set was created (<c>TS</c>), or <see langword="null"/> when absent or unreadable.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.1, Table 388, and §7.9.4.</remarks>
    public PdfDate? Created => ViewReading.Date(_document, Dictionary, TSKey, Reference);

    /// <summary>Gets the title of a page set (<c>T</c>), or <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.2, Table 389.</remarks>
    public string? Title => ViewReading.Text(_document, Dictionary, TKey, Issue);

    /// <summary>Gets the text identifier of a page set (<c>TID</c>): an MD5 digest of the text of its source; empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.2, Table 389, and §14.10.3.3.</remarks>
    public ReadOnlyMemory<byte> TextId => ViewReading.Get(_document, Dictionary, TIDKey) is CosString id ? id.Bytes.ToArray() : ReadOnlyMemory<byte>.Empty;

    /// <summary>Gets the reference counts of the image XObjects of an image set (<c>R</c>): for each object of <see cref="Objects"/>, how many pages refer to it; empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.4.3, Table 390: one integer for a set of one image, else an array parallel to <c>O</c>. A malformed entry is ignored with a diagnostic.</remarks>
    public IReadOnlyList<int> ReferenceCounts
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, RKey))
            {
                case null:
                    return [];
                case CosInteger { Value: >= int.MinValue and <= int.MaxValue } count:
                    return [(int)count.Value];
                case CosArray array:
                    int[] counts = new int[array.Count];
                    for (int index = 0; index < counts.Length; index++)
                    {
                        if (_document.Resolve(array[index]) is not CosInteger { Value: >= int.MinValue and <= int.MaxValue } item)
                        {
                            Issue.Ignored(RKey, "an integer or an array of integers");
                            return [];
                        }

                        counts[index] = (int)item.Value;
                    }

                    return counts;
                default:
                    Issue.Ignored(RKey, "an integer or an array of integers");
                    return [];
            }
        }
    }

    private EntryReport Issue => new(_document, DocumentDiagnostics.WebCaptureInvalid, Reference, "The Web Capture content set");
}

/// <summary>A source information dictionary: one location from which the source data of a Web Capture content set was retrieved.</summary>
/// <remarks>ISO 32000-2 §14.10.5.1 and §14.10.5.2 (deprecated in PDF 2.0), Tables 391 and 392. A live view over the dictionary.</remarks>
public sealed class PdfWebCaptureSource
{
    private static readonly CosName AUKey = new("AU");
    private static readonly CosName UKey = new("U");
    private static readonly CosName CKey = new("C");
    private static readonly CosName TSKey = new("TS");
    private static readonly CosName EKey = new("E");
    private static readonly CosName SKey = new("S");

    private readonly PdfDocument _document;
    private readonly CosReference? _reference;

    internal PdfWebCaptureSource(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        _reference = reference;
        Dictionary = dictionary;
    }

    /// <summary>Gets the source information dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>
    /// Gets the URL from which the source data were retrieved (<c>AU</c>, required): the string itself, or the destination URL
    /// (<c>U</c>) of a URL alias dictionary. <see langword="null"/> when missing.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391, and §14.10.5.2, Table 392. A missing or malformed entry is reported as <c>WebCaptureInvalid</c>.</remarks>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "The file may hold a malformed URL; the text is returned as stored.")]
    public string? Url
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, AUKey))
            {
                case CosString url:
                    return Encoding.Latin1.GetString(url.Bytes);
                case CosDictionary alias when ViewReading.Get(_document, alias, UKey) is CosString destination:
                    return Encoding.Latin1.GetString(destination.Bytes);
                default:
                    Issue.Report("A source information dictionary shall have an AU entry: a URL string, or a URL alias dictionary with a U string (Tables 391 and 392); its URL is unknown.");
                    return null;
            }
        }
    }

    /// <summary>
    /// Gets the chains of redirections that lead to <see cref="Url"/> (the <c>C</c> entry of a URL alias dictionary), each in the
    /// order the URLs were visited; empty when <c>AU</c> is a string or the alias has no chains.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.10.5.2, Table 392: the common destination may be left out of a chain. Chains and URLs that are not arrays and strings are skipped with a diagnostic.</remarks>
    public IReadOnlyList<IReadOnlyList<string>> UrlChains
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, AUKey) is not CosDictionary alias || ViewReading.Get(_document, alias, CKey) is not { } value)
            {
                return [];
            }

            if (value is not CosArray array)
            {
                Issue.Report("A URL alias dictionary's C entry shall be an array of arrays of strings (Table 392); it is ignored.");
                return [];
            }

            var chains = new List<IReadOnlyList<string>>(array.Count);
            foreach (CosObject element in array)
            {
                if (_document.Resolve(element) is not CosArray chain)
                {
                    Issue.Report("An element of a URL alias dictionary's C array is not an array of strings (Table 392); it is skipped.");
                    continue;
                }

                var urls = new List<string>(chain.Count);
                foreach (CosObject item in chain)
                {
                    if (_document.Resolve(item) is CosString url)
                    {
                        urls.Add(Encoding.Latin1.GetString(url.Bytes));
                    }
                    else
                    {
                        Issue.Report("A URL of a URL alias dictionary's chain is not a string (Table 392); it is skipped.");
                    }
                }

                chains.Add(urls);
            }

            return chains;
        }
    }

    /// <summary>Gets the most recent time at which the content set was known to be up to date with the source (<c>TS</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391, and §7.9.4.</remarks>
    public PdfDate? Timestamp => ViewReading.Date(_document, Dictionary, TSKey, _reference);

    /// <summary>Gets the time at which the content set becomes out of date with the source (<c>E</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391, and §7.9.4.</remarks>
    public PdfDate? Expiration => ViewReading.Date(_document, Dictionary, EKey, _reference);

    /// <summary>Gets the kind of form submission by which the source data were accessed (<c>S</c>). Default none.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391: 0, 1 or 2. Another value reads as none with a <c>WebCaptureInvalid</c> diagnostic.</remarks>
    public PdfWebCaptureSubmission Submission
    {
        get
        {
            switch (ViewReading.Integer(_document, Dictionary, SKey, Issue))
            {
                case null:
                    return PdfWebCaptureSubmission.None;
                case >= 0 and <= 2 and var code:
                    return (PdfWebCaptureSubmission)(int)code;
                default:
                    Issue.Report("A source information dictionary's S entry shall be 0, 1 or 2 (Table 391); it reads as 0.");
                    return PdfWebCaptureSubmission.None;
            }
        }
    }

    /// <summary>Gets the command that caused the source data to be retrieved (<c>C</c>), or <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.10.5.1, Table 391, and §14.10.5.3.</remarks>
    public PdfWebCaptureCommand? Command =>
        ViewReading.Get(_document, Dictionary, CKey) is CosDictionary command
            ? new PdfWebCaptureCommand(_document, command, ViewReading.ReferenceOf(Dictionary, CKey))
            : null;

    private EntryReport Issue => new(_document, DocumentDiagnostics.WebCaptureInvalid, _reference, "The source information dictionary");
}
