using System.Globalization;
using XRay.Pdf.Content;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>
/// The PDF/X rule walk: what a PDF/X-1a:2003 or PDF/X-4 save cannot meet, or what a file as read does not meet. The
/// findings reuse <see cref="PdfAViolation"/>'s shape (rule, message, object).
/// </summary>
/// <remarks>
/// <para>
/// ISO 15930-4 (PDF/X-1a:2003) and ISO 15930-7 (PDF/X-4) are not in the repository. The rules are those the Ghent Workgroup and
/// preflight vendors describe publicly, named by group and test number (<c>boxes-1</c>), and are not checked against the ISO text:
/// <list type="bullet">
/// <item><term>version</term><description>1: PDF 1.4 at most for PDF/X-1a:2003, PDF 1.6 or 1.7 for PDF/X-4.</description></item>
/// <item><term>identification</term><description>1: <c>GTS_PDFXVersion</c> (Info for PDF/X-1a, XMP <c>pdfxid</c> for PDF/X-4); 2: <c>Trapped</c> <c>True</c> or <c>False</c>; 3: a title; 4: the creation and modification dates.</description></item>
/// <item><term>output-intent</term><description>1: exactly one <c>GTS_PDFX</c> output intent; 2: its <c>DestOutputProfile</c> (always for PDF/X-4, for an unregistered condition in PDF/X-1a); 3: its <c>OutputConditionIdentifier</c>; 4: an output (<c>prtr</c>) profile, CMYK or gray for PDF/X-1a; 5: ICC version below 4 for PDF/X-1a; 6 (a save): in a document that claims PDF/A, the same destination profile as the output intents it keeps (PDF/A, veraPDF rule 6.2.3-2).</description></item>
/// <item><term>encryption</term><description>1: no encryption.</description></item>
/// <item><term>boxes</term><description>1: a <c>TrimBox</c> or <c>ArtBox</c> on every page; 2: not both; 3: inside the <c>BleedBox</c>; 4: every box inside the <c>MediaBox</c> (ISO 32000-2 §14.11.2).</description></item>
/// <item><term>fonts</term><description>1: every font program embedded.</description></item>
/// <item><term>postscript</term><description>1: no PostScript XObjects.</description></item>
/// <item><term>actions</term><description>1: no JavaScript; 2: no additional actions (<c>AA</c>); 3: no actions other than navigation.</description></item>
/// <item><term>color</term><description>PDF/X-1a: 1 no DeviceRGB, 2 no ICC-based, CIE-based or Lab colour. PDF/X-4: 3 device colour the output intent's profile does not characterize needs a default colour space.</description></item>
/// <item><term>transparency</term><description>PDF/X-1a only: 1 soft masks, 2 constant alpha below 1, 3 blend modes other than Normal, 4 image soft masks, 5 transparency groups.</description></item>
/// <item><term>opi</term><description>1: no OPI.</description></item>
/// <item><term>compression</term><description>1: PDF/X-1a: no JBIG2 or JPEG 2000.</description></item>
/// <item><term>optional-content</term><description>1: none in PDF/X-1a; PDF/X-4: 2 each configuration has a <c>Name</c>, 3 none has <c>AS</c>.</description></item>
/// </list>
/// </para>
/// <para>ISO 32000-2 §14.11.5 (output intents), §14.11.2 (page boundaries), §8.6 (colour spaces), §11 (transparency), §12.6 (actions).</para>
/// </remarks>
internal sealed class PdfXChecker
{
    private static readonly CosName A = new("A");
    private static readonly CosName AA = new("AA");
    private static readonly CosName Annots = new("Annots");
    private static readonly CosName AP = new("AP");
    private static readonly CosName ArtBox = new("ArtBox");
    private static readonly CosName AS = new("AS");
    private static readonly CosName BleedBox = new("BleedBox");
    private static readonly CosName BM = new("BM");
    private static readonly CosName CA = new("CA");
    private static readonly CosName CaFill = new("ca");
    private static readonly CosName CharProcs = new("CharProcs");
    private static readonly CosName ColorSpace = new("ColorSpace");
    private static readonly CosName Configs = new("Configs");
    private static readonly CosName CS = new("CS");
    private static readonly CosName D = new("D");
    private static readonly CosName DescendantFonts = new("DescendantFonts");
    private static readonly CosName DestOutputProfile = new("DestOutputProfile");
    private static readonly CosName ExtGState = new("ExtGState");
    private static readonly CosName First = new("First");
    private static readonly CosName Font = new("Font");
    private static readonly CosName FontDescriptor = new("FontDescriptor");
    private static readonly CosName G = new("G");
    private static readonly CosName Group = new("Group");
    private static readonly CosName ImageMask = new("ImageMask");
    private static readonly CosName JavaScript = new("JavaScript");
    private static readonly CosName Name = new("Name");
    private static readonly CosName Names = new("Names");
    private static readonly CosName Next = new("Next");
    private static readonly CosName OCProperties = new("OCProperties");
    private static readonly CosName OpenAction = new("OpenAction");
    private static readonly CosName OPI = new("OPI");
    private static readonly CosName OutputConditionIdentifier = new("OutputConditionIdentifier");
    private static readonly CosName OutputIntents = new("OutputIntents");
    private static readonly CosName Outlines = new("Outlines");
    private static readonly CosName Pattern = new("Pattern");
    private static readonly CosName PatternType = new("PatternType");
    private static readonly CosName RegistryName = new("RegistryName");
    private static readonly CosName S = new("S");
    private static readonly CosName Shading = new("Shading");
    private static readonly CosName SMask = new("SMask");
    private static readonly CosName SMaskInData = new("SMaskInData");
    private static readonly CosName Subtype = new("Subtype");
    private static readonly CosName Subtype2 = new("Subtype2");
    private static readonly CosName TrimBox = new("TrimBox");
    private static readonly CosName XObject = new("XObject");
    private static readonly CosName GtsPdfx = new("GTS_PDFX");
    private static readonly CosName GtsPdfxVersion = new("GTS_PDFXVersion");

    /// <summary>The namespace of the PDF/X identification XMP schema (<c>pdfxid</c>).</summary>
    internal const string IdentificationNamespace = "http://www.npes.org/pdfx/ns/id/";

    /// <summary>The actions PDF/X allows: navigation within or between documents (ISO 32000-2 §12.6.4, Table 201).</summary>
    private static readonly HashSet<string> NavigationActions = ["GoTo", "GoToR", "GoToE", "Thread", "URI", "Named"];

    /// <summary>The rules the check leaves out, by group (<see cref="PdfConformanceValidation{TViolation}.RulesNotChecked"/>).</summary>
    private static readonly IReadOnlyList<string> NotCheckedRules =
    [
        "annotations",
        "halftones",
        "transfer-functions",
        "output-intent-registry",
        "font-programs",
        "metadata-schema",
    ];

    private readonly PdfDocument _document;
    private readonly PdfXConformance _level;
    private readonly List<PdfAViolation> _violations = [];
    private readonly HashSet<(string, string)> _reported = [];
    private readonly HashSet<CosObject> _visited = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CosObject> _scanned = new(ReferenceEqualityComparer.Instance);
    private readonly OperandArena _arena = new();
    private string? _outputSpace;
    private CosDictionary? _pageResources;
    private CosDictionary? _resources;

    private PdfXChecker(PdfDocument document, PdfXConformance level)
    {
        _document = document;
        _level = level;
    }

    private bool IsX1a => _level == PdfXConformance.PdfX1a2003;

    /// <summary>Lists the rules a save of <paramref name="document"/> with <paramref name="options"/> cannot meet; nothing is changed.</summary>
    /// <param name="document">The document, as it is.</param>
    /// <param name="options">The save's options: <see cref="PdfSaveOptions.PdfXConformance"/> is not <see cref="PdfXConformance.None"/>.</param>
    /// <returns>The rules not met, in document order; empty when the save can conform.</returns>
    public static IReadOnlyList<PdfAViolation> Check(PdfDocument document, PdfSaveOptions options)
    {
        var checker = new PdfXChecker(document, options.PdfXConformance);
        if (options.Encryption is not null || options.PublicKeyEncryption is not null || (document.Security is not null && !options.RemoveEncryption))
        {
            checker.Report("encryption-1", "the file would be encrypted");
        }

        if (options.IncrementalUpdate && document.Version > options.PdfXConformance.Ceiling())
        {
            checker.Report("version-1", string.Create(CultureInfo.InvariantCulture, $"an incremental update keeps the document's PDF {document.Version}; {options.PdfXConformance.Describe()} allows PDF {options.PdfXConformance.Ceiling()} at most"));
        }

        if (options.PdfXOutputIntent is { } intent)
        {
            checker.CheckGivenOutputIntent(intent);
            checker.CheckArchivalProfile(intent.DestinationProfile);
        }
        else
        {
            checker.CheckOutputIntents();
        }

        if (!checker.HasTitle())
        {
            checker.Report("identification-3", "the document has no title (Title, dc:title)");
        }

        checker.CheckDocument();
        return checker._violations;
    }

    /// <summary>Lists the rules the file as read does not meet for <paramref name="level"/>; nothing is changed.</summary>
    /// <param name="document">The document.</param>
    /// <param name="level">The level to check against.</param>
    /// <returns>The rules not met, in document order.</returns>
    public static IReadOnlyList<PdfAViolation> Validate(PdfDocument document, PdfXConformance level)
    {
        var checker = new PdfXChecker(document, level);
        if (document.Security is not null)
        {
            checker.Report("encryption-1", "the file is encrypted");
        }

        if (document.Version > level.Ceiling() || (level.Minimum() is { } minimum && document.Version < minimum))
        {
            checker.Report("version-1", level.Minimum() is { } least
                ? string.Create(CultureInfo.InvariantCulture, $"the file is PDF {document.Version}; {level.Describe()} allows PDF {least} to {level.Ceiling()}")
                : string.Create(CultureInfo.InvariantCulture, $"the file is PDF {document.Version}; {level.Describe()} allows PDF {level.Ceiling()} at most"));
        }

        checker.CheckOutputIntents();
        checker.CheckIdentification();
        checker.CheckDocument();
        return checker._violations;
    }

    /// <summary>The rule groups the check does not cover.</summary>
    public static IReadOnlyList<string> NotChecked => NotCheckedRules;

    /// <summary>Reads the level a file claims: <c>GTS_PDFXVersion</c> in its XMP packet, else in its document information dictionary.</summary>
    /// <param name="document">The document.</param>
    /// <param name="claim">The value the file states, or <see langword="null"/> when it states none.</param>
    /// <returns>The level, or <see langword="null"/> when the file claims none X-Ray.Pdf checks.</returns>
    public static PdfXConformance? ReadClaim(PdfDocument document, out string? claim)
    {
        claim = document.Metadata?.Packet?.GetText(IdentificationNamespace, "GTS_PDFXVersion") ?? InformationText(document, GtsPdfxVersion);
        return PdfXLevels.FromVersionName(claim);
    }

    /// <summary>Gets a text entry of the document information dictionary, or <see langword="null"/>.</summary>
    internal static string? InformationText(PdfDocument document, CosName key) =>
        document.Trailer.TryGetValue(KnownNames.Info, out CosObject? entry) && document.Resolve(entry) is CosDictionary info
            && document.Resolve(info.GetValueOrDefault(key)) is CosString text
            ? text.DecodeText()
            : null;

    private void Report(string rule, string message, CosReference? reference = null)
    {
        if (_reported.Add((rule, message)))
        {
            _violations.Add(new PdfAViolation(rule, message, reference));
        }
    }

    private CosObject Resolve(CosObject? value) => _document.Resolve(value);

    private CosDictionary? Dictionary(CosDictionary owner, CosName key) => Resolve(owner.GetValueOrDefault(key)) switch
    {
        CosDictionary dictionary => dictionary,
        CosStream stream => stream.Dictionary,
        _ => null,
    };

    private string? NameOf(CosDictionary owner, CosName key) => (Resolve(owner.GetValueOrDefault(key)) as CosName)?.Value;

    private double? Number(CosObject? value) => Resolve(value) switch
    {
        CosInteger integer => integer.Value,
        CosReal real => real.Value,
        _ => null,
    };

    /// <summary>The output intent the save writes, from <see cref="PdfSaveOptions.PdfXOutputIntent"/> (output-intent-2 to -5).</summary>
    private void CheckGivenOutputIntent(PdfXOutputIntent intent)
    {
        if (string.IsNullOrWhiteSpace(intent.OutputConditionIdentifier))
        {
            Report("output-intent-3", "the PDF/X output intent has no OutputConditionIdentifier");
        }

        if (intent.DestinationProfile.IsEmpty)
        {
            if (!IsX1a || IsUnregistered(intent.OutputConditionIdentifier, intent.RegistryName))
            {
                Report("output-intent-2", IsX1a
                    ? "the PDF/X output intent names no registered condition (Custom, or no RegistryName) and has no DestOutputProfile"
                    : "the PDF/X output intent has no DestOutputProfile (PdfXOutputIntent.DestinationProfile)");
            }

            // A registered PDF/X-1a condition is a CMYK printing condition.
            _outputSpace = "CMYK";
            return;
        }

        CheckProfile(intent.DestinationProfile.Span, reference: null);
    }

    /// <summary>
    /// A document that claims PDF/A keeps its output intents, and PDF/A requires every destination profile to be the same (veraPDF rule
    /// 6.2.3-2, ISO 19005-2 clause 6.2.3): a PDF/X profile that differs from one the document keeps would leave a file that claims PDF/A
    /// and no longer conforms to it (output-intent-6). A byte-identical profile is shared and passes.
    /// </summary>
    private void CheckArchivalProfile(ReadOnlyMemory<byte> profile)
    {
        if (profile.IsEmpty
            || _document.Metadata?.Packet?.GetText(XmpNamespaces.PdfAIdentification, "part") is null
            || Resolve(_document.Catalog.GetValueOrDefault(OutputIntents)) is not CosArray intents)
        {
            return;
        }

        foreach (CosObject item in intents)
        {
            if (Resolve(item) is CosDictionary intent
                && !GtsPdfx.Equals(Resolve(intent.GetValueOrDefault(S)))
                && Resolve(intent.GetValueOrDefault(DestOutputProfile)) is CosStream kept
                && !_document.DecodeStream(kept).Span.SequenceEqual(profile.Span))
            {
                Report("output-intent-6", "the document claims PDF/A and keeps an output intent whose destination profile differs from the PDF/X one; PDF/A requires one profile (veraPDF rule 6.2.3-2). Save with the same profile, or ask for the PDF/A level too", item as CosReference);
                return;
            }
        }
    }

    private static bool IsUnregistered(string? identifier, string? registry) =>
        string.IsNullOrWhiteSpace(registry) || string.Equals(identifier?.Trim(), "Custom", StringComparison.OrdinalIgnoreCase);

    /// <summary>The file's <c>GTS_PDFX</c> output intents: exactly one, with what its level requires (output-intent-1 to -5).</summary>
    private void CheckOutputIntents()
    {
        CosDictionary[] intents = Resolve(_document.Catalog.GetValueOrDefault(OutputIntents)) is CosArray array
            ? [.. array.Select(item => Resolve(item)).OfType<CosDictionary>().Where(intent => GtsPdfx.Equals(Resolve(intent.GetValueOrDefault(S))))]
            : [];
        if (intents.Length == 0)
        {
            Report("output-intent-1", "the file has no GTS_PDFX output intent (set PdfSaveOptions.PdfXOutputIntent)");
            return;
        }

        if (intents.Length > 1)
        {
            Report("output-intent-1", string.Create(CultureInfo.InvariantCulture, $"the file has {intents.Length} GTS_PDFX output intents; PDF/X allows one"));
        }

        CosDictionary first = intents[0];
        string? identifier = (Resolve(first.GetValueOrDefault(OutputConditionIdentifier)) as CosString)?.DecodeText();
        if (string.IsNullOrWhiteSpace(identifier))
        {
            Report("output-intent-3", "the GTS_PDFX output intent has no OutputConditionIdentifier");
        }

        CosObject? profileEntry = first.GetValueOrDefault(DestOutputProfile);
        if (Resolve(profileEntry) is CosStream profile)
        {
            ReadOnlyMemory<byte> data;
            try
            {
                data = _document.DecodeStream(profile);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Report("output-intent-4", "the GTS_PDFX output intent's DestOutputProfile cannot be decoded", profileEntry as CosReference);
                return;
            }

            CheckProfile(data.Span, profileEntry as CosReference);
            return;
        }

        string? registry = (Resolve(first.GetValueOrDefault(RegistryName)) as CosString)?.DecodeText();
        if (!IsX1a || IsUnregistered(identifier, registry))
        {
            Report("output-intent-2", "the GTS_PDFX output intent has no DestOutputProfile");
        }

        _outputSpace = "CMYK";
    }

    /// <summary>The destination profile: an ICC output profile; CMYK or gray and below version 4 for PDF/X-1a (output-intent-4, -5).</summary>
    private void CheckProfile(ReadOnlySpan<byte> data, CosReference? reference)
    {
        if (IccProfileHeader.Parse(data) is not { } header)
        {
            Report("output-intent-4", "the PDF/X output intent's destination profile is not an ICC profile", reference);
            return;
        }

        _outputSpace = header.DataColorSpace.Trim();
        if (header.DeviceClass.Trim() != "prtr")
        {
            Report("output-intent-4", $"the PDF/X output intent's destination profile is not an output profile (class '{header.DeviceClass.Trim()}', not 'prtr')", reference);
        }

        if (IsX1a && _outputSpace is not ("CMYK" or "GRAY"))
        {
            Report("output-intent-4", $"the PDF/X-1a output intent's destination profile is {_outputSpace}; PDF/X-1a characterizes a CMYK or gray condition", reference);
        }

        if (IsX1a && header.Version.Major >= 4)
        {
            Report("output-intent-5", string.Create(CultureInfo.InvariantCulture, $"the PDF/X-1a output intent's destination profile is ICC version {header.Version.Major}; PDF 1.4 reads profiles below version 4"), reference);
        }
    }

    private bool HasTitle() =>
        !string.IsNullOrWhiteSpace(_document.Information?.Title) || !string.IsNullOrWhiteSpace(_document.Metadata?.Packet?.Title);

    /// <summary>The identification of a file as read (identification-1 to -4).</summary>
    private void CheckIdentification()
    {
        XmpPacket? packet = _document.Metadata?.Packet;
        string? version = _level == PdfXConformance.PdfX4
            ? packet?.GetText(IdentificationNamespace, "GTS_PDFXVersion")
            : InformationText(_document, GtsPdfxVersion);
        if (version?.Trim() != _level.VersionName())
        {
            Report("identification-1", _level == PdfXConformance.PdfX4
                ? $"the XMP metadata does not identify {_level.Describe()} (pdfxid:GTS_PDFXVersion {version ?? "missing"})"
                : $"the document information dictionary does not identify {_level.Describe()} (GTS_PDFXVersion {version ?? "missing"})");
        }

        bool infoTrapped = _document.Trailer.TryGetValue(KnownNames.Info, out CosObject? info) && Resolve(info) is CosDictionary dictionary
            && Resolve(dictionary.GetValueOrDefault(new CosName("Trapped"))) is CosName { Value: "True" or "False" };
        bool xmpTrapped = packet?.Trapped is "True" or "False";
        if (!infoTrapped && !(xmpTrapped && _level == PdfXConformance.PdfX4))
        {
            Report("identification-2", "Trapped is not True or False");
        }

        if (!HasTitle())
        {
            Report("identification-3", "the document has no title (Title, dc:title)");
        }

        PdfDocumentInformation? information = _document.Information;
        if ((information?.CreationDate is null && packet?.CreateDate is null) || (information?.ModificationDate is null && packet?.ModifyDate is null))
        {
            Report("identification-4", "the document lacks its creation or modification date");
        }
    }

    /// <summary>The rules on the document's objects, for a save and a file as read alike.</summary>
    private void CheckDocument()
    {
        CosDictionary catalog = _document.Catalog;
        if (Dictionary(catalog, Names) is { } names && names.ContainsKey(JavaScript))
        {
            Report("actions-1", "the document has a JavaScript name tree");
        }

        if (Resolve(catalog.GetValueOrDefault(OpenAction)) is CosDictionary openAction)
        {
            CheckAction(openAction, catalog.GetValueOrDefault(OpenAction) as CosReference);
        }

        if (catalog.ContainsKey(AA))
        {
            Report("actions-2", "the catalog has additional actions (AA)");
        }

        CheckOptionalContent(catalog);
        CheckOutlines(Dictionary(catalog, Outlines)?.GetValueOrDefault(First));

        int index = 0;
        foreach (PdfPage page in _document.Pages)
        {
            CheckPage(page, ++index);
        }
    }

    private void CheckOptionalContent(CosDictionary catalog)
    {
        if (Dictionary(catalog, OCProperties) is not { } properties)
        {
            return;
        }

        if (IsX1a)
        {
            Report("optional-content-1", "the document has optional content (OCProperties), which PDF/X-1a, based on PDF 1.4, does not have");
            return;
        }

        List<CosDictionary> configurations = [];
        if (Dictionary(properties, D) is { } defaultConfiguration)
        {
            configurations.Add(defaultConfiguration);
        }

        if (Resolve(properties.GetValueOrDefault(Configs)) is CosArray configs)
        {
            configurations.AddRange(configs.Select(item => Resolve(item)).OfType<CosDictionary>());
        }

        foreach (CosDictionary configuration in configurations)
        {
            if (Resolve(configuration.GetValueOrDefault(Name)) is not CosString { Bytes.IsEmpty: false })
            {
                Report("optional-content-2", "an optional content configuration has no Name");
            }

            if (configuration.ContainsKey(AS))
            {
                Report("optional-content-3", "an optional content configuration has an AS entry");
            }
        }
    }

    private void CheckOutlines(CosObject? first)
    {
        CosObject? item = first;
        while (Resolve(item) is CosDictionary outline && _visited.Add(outline))
        {
            if (Resolve(outline.GetValueOrDefault(A)) is CosDictionary action)
            {
                CheckAction(action, outline.GetValueOrDefault(A) as CosReference);
            }

            CheckOutlines(outline.GetValueOrDefault(First));
            item = outline.GetValueOrDefault(Next);
        }
    }

    /// <summary>An action and the actions it chains (actions-1, actions-3; ISO 32000-2 §12.6).</summary>
    private void CheckAction(CosDictionary action, CosReference? reference)
    {
        if (!_visited.Add(action))
        {
            return;
        }

        string? type = NameOf(action, S);
        if (type == "JavaScript")
        {
            Report("actions-1", "a JavaScript action", reference);
        }
        else if (type is not null && !NavigationActions.Contains(type))
        {
            Report("actions-3", $"a {type} action; PDF/X allows navigation actions only", reference);
        }

        switch (Resolve(action.GetValueOrDefault(Next)))
        {
            case CosDictionary next:
                CheckAction(next, action.GetValueOrDefault(Next) as CosReference);
                break;
            case CosArray chain:
                foreach (CosObject item in chain)
                {
                    if (Resolve(item) is CosDictionary chained)
                    {
                        CheckAction(chained, item as CosReference);
                    }
                }

                break;
        }
    }

    private void CheckPage(PdfPage page, int number)
    {
        CosDictionary dictionary = page.Dictionary;
        CheckBoxes(page, number);
        if (dictionary.ContainsKey(AA))
        {
            Report("actions-2", string.Create(CultureInfo.InvariantCulture, $"page {number} has additional actions (AA)"), page.Reference);
        }

        CheckGroup(dictionary, string.Create(CultureInfo.InvariantCulture, $"page {number}"), page.Reference);
        _pageResources = page.Resources;
        CheckResources(_pageResources);
        _resources = _pageResources;
        CheckContents(dictionary.GetValueOrDefault(KnownNames.Contents), _pageResources);

        if (Resolve(dictionary.GetValueOrDefault(Annots)) is CosArray annotations)
        {
            foreach (CosObject item in annotations)
            {
                if (Resolve(item) is CosDictionary annotation)
                {
                    CheckAnnotation(annotation, item as CosReference);
                }
            }
        }

        _pageResources = null;
        _resources = null;
    }

    /// <summary>
    /// The page boundaries (ISO 32000-2 §14.11.2): a trim or an art box, not both, inside the bleed box, and every box inside the media
    /// box (boxes-1 to -4). The boxes are read as the page has them, not reduced to the media box as <see cref="PdfPage.TrimBox"/> is.
    /// </summary>
    private void CheckBoxes(PdfPage page, int number)
    {
        CosDictionary dictionary = page.Dictionary;
        (double, double, double, double)? trim = Box(dictionary, TrimBox);
        (double, double, double, double)? art = Box(dictionary, ArtBox);
        (double, double, double, double)? bleed = Box(dictionary, BleedBox);
        PdfRectangle mediaBox = page.MediaBox;
        (double, double, double, double) media = (mediaBox.Left, mediaBox.Bottom, mediaBox.Right, mediaBox.Top);
        string where = string.Create(CultureInfo.InvariantCulture, $"page {number}");
        if (trim is null && art is null)
        {
            Report("boxes-1", $"{where} has neither a TrimBox nor an ArtBox", page.Reference);
        }
        else if (trim is not null && art is not null)
        {
            Report("boxes-2", $"{where} has both a TrimBox and an ArtBox", page.Reference);
        }

        if ((trim ?? art) is { } finished)
        {
            string name = trim is null ? "ArtBox" : "TrimBox";
            if (bleed is { } bleeding && !Inside(finished, bleeding))
            {
                Report("boxes-3", $"the {name} of {where} is not inside its BleedBox", page.Reference);
            }

            if (!Inside(finished, media))
            {
                Report("boxes-4", $"the {name} of {where} is not inside its MediaBox", page.Reference);
            }
        }

        if (bleed is { } bleedBox && !Inside(bleedBox, media))
        {
            Report("boxes-4", $"the BleedBox of {where} is not inside its MediaBox", page.Reference);
        }
    }

    private (double Left, double Bottom, double Right, double Top)? Box(CosDictionary dictionary, CosName key)
    {
        if (Resolve(dictionary.GetValueOrDefault(key)) is not CosArray { Count: 4 } array
            || Number(array[0]) is not { } x1 || Number(array[1]) is not { } y1 || Number(array[2]) is not { } x2 || Number(array[3]) is not { } y2)
        {
            return null;
        }

        return (Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    private static bool Inside((double Left, double Bottom, double Right, double Top) inner, (double Left, double Bottom, double Right, double Top) outer)
    {
        const double tolerance = 0.01;
        return inner.Left >= outer.Left - tolerance && inner.Bottom >= outer.Bottom - tolerance
            && inner.Right <= outer.Right + tolerance && inner.Top <= outer.Top + tolerance;
    }

    private void CheckAnnotation(CosDictionary annotation, CosReference? reference)
    {
        if (!_visited.Add(annotation))
        {
            return;
        }

        if (Resolve(annotation.GetValueOrDefault(A)) is CosDictionary action)
        {
            CheckAction(action, annotation.GetValueOrDefault(A) as CosReference);
        }

        if (annotation.ContainsKey(AA))
        {
            Report("actions-2", "an annotation has additional actions (AA)", reference);
        }

        if (IsX1a && Number(annotation.GetValueOrDefault(CA)) is < 1)
        {
            Report("transparency-2", "an annotation has a constant alpha (CA) below 1", reference);
        }

        if (Dictionary(annotation, AP) is not { } appearances)
        {
            return;
        }

        foreach ((CosName _, CosObject value) in appearances)
        {
            switch (Resolve(value))
            {
                case CosStream form:
                    CheckForm(form);
                    break;
                case CosDictionary states:
                    foreach ((CosName _, CosObject state) in states)
                    {
                        if (Resolve(state) is CosStream stateForm)
                        {
                            CheckForm(stateForm);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>A page's or form's transparency group (transparency-5 for PDF/X-1a) and its colour space.</summary>
    private void CheckGroup(CosDictionary owner, string ownerName, CosReference? reference)
    {
        if (Dictionary(owner, Group) is not { } group || NameOf(group, S) != "Transparency")
        {
            return;
        }

        if (IsX1a)
        {
            Report("transparency-5", $"{ownerName} is a transparency group", reference);
        }

        if (group.ContainsKey(CS))
        {
            CheckColorSpace(group.GetValueOrDefault(CS));
        }
    }

    private void CheckResources(CosDictionary? resources)
    {
        if (resources is null || !_visited.Add(resources))
        {
            return;
        }

        CosDictionary? outer = _resources;
        _resources = resources;
        foreach (CosObject font in Values(resources, Font))
        {
            CheckFont(font);
        }

        foreach (CosObject value in Values(resources, XObject))
        {
            if (Resolve(value) is not CosStream xobject)
            {
                continue;
            }

            switch (NameOf(xobject.Dictionary, Subtype))
            {
                case "Image":
                    CheckImage(xobject, value as CosReference);
                    break;
                case "Form":
                    CheckForm(xobject, value as CosReference);
                    break;
                case "PS":
                    Report("postscript-1", "a PostScript XObject", value as CosReference);
                    break;
            }
        }

        foreach (CosObject value in Values(resources, ExtGState))
        {
            if (Resolve(value) is CosDictionary state)
            {
                CheckGraphicsState(state, value as CosReference);
            }
        }

        foreach (CosObject value in Values(resources, ColorSpace))
        {
            CheckColorSpace(value);
        }

        foreach (CosObject value in Values(resources, Pattern))
        {
            CheckPattern(value);
        }

        foreach (CosObject value in Values(resources, Shading))
        {
            CheckShading(value);
        }

        _resources = outer;
    }

    private IEnumerable<CosObject> Values(CosDictionary resources, CosName category) =>
        Resolve(resources.GetValueOrDefault(category)) is CosDictionary entries ? [.. entries.Select(entry => entry.Value)] : [];

    /// <summary>Every font program embedded (fonts-1); a Type 3 font's glyphs are content, checked as such.</summary>
    private void CheckFont(CosObject value)
    {
        if (Resolve(value) is not CosDictionary font || !_visited.Add(font))
        {
            return;
        }

        string? subtype = NameOf(font, Subtype);
        if (subtype == "Type3")
        {
            CosDictionary? glyphResources = Dictionary(font, KnownNames.Resources);
            CheckResources(glyphResources);
            if (Dictionary(font, CharProcs) is { } procedures)
            {
                foreach ((CosName _, CosObject procedure) in procedures)
                {
                    if (Resolve(procedure) is CosStream glyph)
                    {
                        ScanContent(glyph, glyphResources ?? _pageResources);
                    }
                }
            }

            return;
        }

        CosDictionary described = font;
        if (subtype == "Type0" && Resolve(font.GetValueOrDefault(DescendantFonts)) is CosArray { Count: > 0 } descendants && Resolve(descendants[0]) is CosDictionary descendant)
        {
            described = descendant;
        }

        if (!EmbeddedFontFile.IsEmbedded(_document, Dictionary(described, FontDescriptor), out string? problem))
        {
            Report("fonts-1", $"the font {NameOf(font, Fonts.FontNames.BaseFont) ?? "(unnamed)"} {problem}", value as CosReference);
        }
    }

    private void CheckImage(CosStream image, CosReference? reference)
    {
        if (!_visited.Add(image))
        {
            return;
        }

        CosDictionary dictionary = image.Dictionary;
        if (dictionary.ContainsKey(OPI))
        {
            Report("opi-1", "an image has OPI information", reference);
        }

        if (IsX1a)
        {
            if (dictionary.ContainsKey(SMask) && Resolve(dictionary.GetValueOrDefault(SMask)) is CosStream)
            {
                Report("transparency-4", "an image has a soft mask (SMask)", reference);
            }

            if (Number(dictionary.GetValueOrDefault(SMaskInData)) is > 0)
            {
                Report("transparency-4", "a JPEG 2000 image has its soft mask in its data (SMaskInData)", reference);
            }

            CosObject filter = Resolve(dictionary.GetValueOrDefault(FilterNames.Filter));
            IEnumerable<CosObject> filters = filter is CosArray array ? array : [filter];
            if (filters.FirstOrDefault(item => Resolve(item) is CosName { Value: "JBIG2Decode" or "JPXDecode" }) is { } compressed)
            {
                Report("compression-1", $"an image is {((CosName)Resolve(compressed)).Value}-encoded, which PDF/X-1a does not allow", reference);
            }
        }

        if (Resolve(dictionary.GetValueOrDefault(ImageMask)) is not CosBoolean { Value: true })
        {
            CheckColorSpace(dictionary.GetValueOrDefault(ColorSpace));
        }
    }

    private void CheckForm(CosStream form, CosReference? reference = null)
    {
        if (!_visited.Add(form))
        {
            return;
        }

        CosDictionary dictionary = form.Dictionary;
        if (NameOf(dictionary, Subtype2) == "PS")
        {
            Report("postscript-1", "a PostScript form XObject (Subtype2 PS)", reference);
        }

        if (dictionary.ContainsKey(OPI))
        {
            Report("opi-1", "a form XObject has OPI information", reference);
        }

        CheckGroup(dictionary, "a form XObject", reference);
        CosDictionary? own = Dictionary(dictionary, KnownNames.Resources);
        CheckResources(own);
        ScanContent(form, own ?? _pageResources);
    }

    private void CheckGraphicsState(CosDictionary state, CosReference? reference)
    {
        if (!_visited.Add(state))
        {
            return;
        }

        CosObject softMask = Resolve(state.GetValueOrDefault(SMask));
        if (softMask is CosDictionary mask)
        {
            if (IsX1a)
            {
                Report("transparency-1", "a graphics state has a soft mask (SMask)", reference);
            }

            if (Resolve(mask.GetValueOrDefault(G)) is CosStream maskGroup)
            {
                CheckForm(maskGroup, mask.GetValueOrDefault(G) as CosReference);
            }
        }

        if (!IsX1a)
        {
            return;
        }

        if (Number(state.GetValueOrDefault(CA)) is < 1 || Number(state.GetValueOrDefault(CaFill)) is < 1)
        {
            Report("transparency-2", "a graphics state has a constant alpha (CA or ca) below 1", reference);
        }

        CosObject blend = Resolve(state.GetValueOrDefault(BM));
        IEnumerable<CosObject> modes = blend is CosArray array ? array : [blend];
        if (modes.Select(mode => Resolve(mode)).OfType<CosName>().Any(mode => mode.Value is not ("Normal" or "Compatible")))
        {
            Report("transparency-3", "a graphics state has a blend mode other than Normal", reference);
        }
    }

    private void CheckPattern(CosObject value)
    {
        switch (Resolve(value))
        {
            case CosStream tiling when Number(tiling.Dictionary.GetValueOrDefault(PatternType)) is 1 && _visited.Add(tiling):
                CosDictionary? own = Dictionary(tiling.Dictionary, KnownNames.Resources);
                CheckResources(own);
                ScanContent(tiling, own ?? _pageResources);
                break;
            case CosDictionary shadingPattern when _visited.Add(shadingPattern):
                CheckShading(shadingPattern.GetValueOrDefault(Shading));
                if (Dictionary(shadingPattern, ExtGState) is { } state)
                {
                    CheckGraphicsState(state, shadingPattern.GetValueOrDefault(ExtGState) as CosReference);
                }

                break;
        }
    }

    private void CheckShading(CosObject? value)
    {
        CosDictionary? shading = Resolve(value) switch
        {
            CosDictionary dictionary => dictionary,
            CosStream stream => stream.Dictionary,
            _ => null,
        };
        if (shading is not null)
        {
            CheckColorSpace(shading.GetValueOrDefault(ColorSpace));
        }
    }

    /// <summary>A colour space (ISO 32000-2 §8.6): color-1 and color-2 for PDF/X-1a, color-3 for PDF/X-4; bases and alternates recursively.</summary>
    private void CheckColorSpace(CosObject? space)
    {
        switch (Resolve(space))
        {
            case CosName name:
                CheckDeviceSpace(name.Value);
                break;
            case CosArray { Count: > 0 } array when _visited.Add(array):
                string family = (Resolve(array[0]) as CosName)?.Value ?? string.Empty;
                switch (family)
                {
                    case "DeviceRGB" or "DeviceCMYK" or "DeviceGray":
                        CheckDeviceSpace(family);
                        break;
                    case "ICCBased" or "CalRGB" or "CalGray" or "CalCMYK" or "Lab" when IsX1a:
                        Report("color-2", $"a {family} colour space is used, which PDF/X-1a does not allow (device CMYK, gray, Separation and DeviceN only)");
                        break;
                    case "Indexed" or "I" or "Pattern" when array.Count > 1:
                        CheckColorSpace(array[1]);
                        break;
                    case "Separation" or "DeviceN" when array.Count > 2:
                        CheckColorSpace(array[2]);
                        break;
                }

                break;
        }
    }

    /// <summary>
    /// Device colour: DeviceRGB is not allowed in PDF/X-1a (color-1); in PDF/X-4, DeviceRGB and DeviceCMYK need an output intent
    /// whose profile has that colour space, or a <c>DefaultRGB</c> or <c>DefaultCMYK</c> colour space (color-3, ISO 32000-2 §8.6.5.6).
    /// </summary>
    private void CheckDeviceSpace(string name)
    {
        switch (name)
        {
            case "DeviceRGB" or "RGB" when IsX1a:
                Report("color-1", "DeviceRGB is used, which PDF/X-1a does not allow");
                break;
            case "DeviceRGB" or "RGB" when _outputSpace != "RGB" && !HasDefaultSpace("DefaultRGB"):
                Report("color-3", $"DeviceRGB is used, which the output intent's {_outputSpace ?? "missing"} profile does not characterize, and no DefaultRGB colour space is given");
                break;
            case "DeviceCMYK" or "CMYK" when !IsX1a && _outputSpace != "CMYK" && !HasDefaultSpace("DefaultCMYK"):
                Report("color-3", $"DeviceCMYK is used, which the output intent's {_outputSpace ?? "missing"} profile does not characterize, and no DefaultCMYK colour space is given");
                break;
        }
    }

    private bool HasDefaultSpace(string name)
    {
        var key = new CosName(name);
        return (_resources is not null && Dictionary(_resources, ColorSpace)?.ContainsKey(key) == true)
            || (_pageResources is not null && Dictionary(_pageResources, ColorSpace)?.ContainsKey(key) == true);
    }

    private void CheckContents(CosObject? contents, CosDictionary? resources)
    {
        switch (Resolve(contents))
        {
            case CosStream stream:
                ScanContent(stream, resources);
                break;
            case CosArray parts:
                foreach (CosObject part in parts)
                {
                    if (Resolve(part) is CosStream stream)
                    {
                        ScanContent(stream, resources);
                    }
                }

                break;
        }
    }

    /// <summary>Reads a content stream's device colour operators and inline images, whose colour spaces no resource names.</summary>
    private void ScanContent(CosStream stream, CosDictionary? resources)
    {
        if (!_scanned.Add(stream))
        {
            return;
        }

        ReadOnlyMemory<byte> data;
        try
        {
            data = _document.DecodeStream(stream);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }

        CosDictionary? outer = _resources;
        _resources = resources;
        _arena.Clear();
        _arena.Overflowed = false;
        var reader = new ContentReader(data.Span, _arena);
        while (reader.Next(out ReadOperator op))
        {
            ContentOperands operands = _arena.Operands;
            switch (op.Code)
            {
                case ContentOperatorCode.SetFillRgb or ContentOperatorCode.SetStrokeRgb:
                    CheckDeviceSpace("DeviceRGB");
                    break;
                case ContentOperatorCode.SetFillCmyk or ContentOperatorCode.SetStrokeCmyk:
                    CheckDeviceSpace("DeviceCMYK");
                    break;
                case ContentOperatorCode.SetFillColorSpace or ContentOperatorCode.SetStrokeColorSpace
                    when operands.Count > 0 && operands[operands.Count - 1].Kind == ContentOperandKind.Name:
                    CheckDeviceSpace(System.Text.Encoding.ASCII.GetString(operands[operands.Count - 1].Bytes));
                    break;
                case ContentOperatorCode.BeginInlineImage when operands.Count > 0 && operands[0].ToCosObject() is CosDictionary inline:
                    CheckInlineImage(inline);
                    break;
            }

            _arena.Clear();
        }

        _arena.Trim();
        _resources = outer;
    }

    private void CheckInlineImage(CosDictionary inline)
    {
        CosObject? space = inline.GetValueOrDefault(CS) ?? inline.GetValueOrDefault(ColorSpace);
        if (Resolve(inline.GetValueOrDefault(new CosName("IM")) ?? inline.GetValueOrDefault(ImageMask)) is CosBoolean { Value: true })
        {
            return;
        }

        switch (space)
        {
            case CosName name:
                CheckDeviceSpace(name.Value);
                break;
            case CosArray array:
                CheckColorSpace(array);
                break;
        }
    }
}
