using System.Globalization;
using System.Text.RegularExpressions;
using XRay.Pdf.Content;
using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>A PDF/A rule a document cannot meet: the veraPDF rule identifier (clause and test number) and what breaks it.</summary>
/// <param name="Rule">The rule, as veraPDF's validation profile identifies it: <c>6.2.11.4.1-1</c>.</param>
/// <param name="Message">What in the document breaks it.</param>
/// <param name="Reference">The object that breaks it, when it is an indirect object.</param>
internal readonly record struct PdfAViolation(string Rule, string Message, CosReference? Reference);

/// <summary>
/// The check step of a PDF/A save: walks what the file will hold and lists every rule of veraPDF's validation
/// profile for the level (PDF/A-2B, -2U, -2A, -3B, -3U, -3A, -4, -4E, -4F) the save cannot meet by itself. It reads and changes nothing in the document.
/// </summary>
/// <remarks>
/// <para>
/// ISO 19005-2 is not in the repository (open decision 12): rules are cited by veraPDF's identifiers. Checked here: 6.1.2-1 (catalog
/// version above 1.7, or an incremental update of a file above 1.7), 6.1.3-2 (encryption), 6.1.7.1-3 and 6.1.7.2-1 (external stream
/// data, LZWDecode), 6.1.10-1 (inline image filters), 6.2.3-2 and 6.2.3-3 (output intents), 6.2.4.3-2 and 6.2.4.3-3 (DeviceRGB or
/// DeviceCMYK used in content, images, shadings or colour space resources the output intent's profile does not cover), 6.2.5-1 to
/// 6.2.5-4 (transfer functions, halftones), 6.2.8-1 to 6.2.8-3 (image alternates, OPI, interpolation), 6.2.9-1 to 6.2.9-3 (OPI,
/// PostScript and reference XObjects), 6.2.10-1 (blend modes), 6.2.11.4.1-1 (font programs not embedded), 6.3.1-1, 6.3.2-1,
/// 6.3.2-2, 6.3.3-1 and 6.3.3-2 (annotation types, flags and appearances), 6.4.1-1 to 6.4.1-3 and 6.4.2-1, 6.4.2-2 (form actions,
/// NeedAppearances, XFA, NeedsRendering), 6.5.1-1, 6.5.1-2, 6.5.2-1 and 6.5.2-2 (actions), 6.8-5 (embedded files, in the EmbeddedFiles tree or a
/// file attachment annotation, which PDF/A-2 allows only when they are PDF/A-1 or -2 themselves: each is opened and validated, issue 533 upstream), 6.10-1, 6.10-2 and 6.11-1.
/// </para>
/// <para>
/// Level U (PDF/A-2u, -3u, issue 202 upstream) adds 6.2.11.7.2-1 and -2: every character code a text-showing operator shows in the content
/// the check walks maps to Unicode through the font's ToUnicode CMap, its encoding's glyph names (Adobe Glyph List) or a predefined
/// CJK collection (<see cref="PdfFont.GetUnicode(CharacterCode, Span{char}, out UnicodeSource)"/>, but not the embedded program's
/// own "cmap", which ISO 19005 does not accept), and never to U+0000, U+FEFF or U+FFFE. The text state is followed per content
/// stream (a font set before <c>Q</c> is kept: conservative). PDF/A-3 replaces 6.8-5 with 6.8-1, 6.8-3 and 6.8-4: each
/// embedded file (in the EmbeddedFiles tree or a file attachment annotation) names a MIME type, has an <c>AFRelationship</c> and is
/// listed in an <c>AF</c> array of the catalog, a page, an annotation, an XObject or a structure element.
/// </para>
/// <para>
/// PDF/A-4 (ISO 19005-4, issue 203 upstream) numbers its rules differently: the same checks are reported under the PDF/A-4 profile's
/// identifiers (<see cref="PdfA4Rules"/>), and those PDF/A-4 drops are not reported (PostScript XObjects, a field's actions, a
/// widget's AA, JavaScript, an embedded file missing from <c>AF</c>). 6.1.2-1 is an incremental update of a file whose header is not
/// <c>%PDF-2.n</c> (a full save writes 2.0); 6.2.5-3 is <c>HTO</c>; 6.6.3-1 an additional-actions dictionary of the catalog or a
/// page with a trigger other than E, X, D, U, Fo and Bl; 6.9-3 an embedded file of a PDF/A-4 save that is not PDF/A-1, -2 or -4 itself
/// (opened and validated, issue 533 upstream); 6.9-1, 6.9-2 (<c>F</c> and <c>UF</c>) and 6.9-4 for each embedded file, and in a PDF/A-4f save 6.9-5 (the
/// EmbeddedFiles tree). The document information dictionary (6.1.3-4, 6.1.3-5) and the catalog's version (6.1.12-1) are made
/// conformant by the save.
/// </para>
/// <para>
/// Not checked (left to the writing APIs, which produce conformant objects, and to veraPDF in CI): the file syntax rules the writer
/// always meets (6.1.2-2, 6.1.3-1, 6.1.3-3, 6.1.4, 6.1.6, 6.1.7.1-1/-2, 6.1.9), implementation limits (6.1.13), font program internals
/// (6.2.11.3.1, 6.2.11.3.3, 6.2.11.7.1), ICC profile versions (6.2.4.2), rendering intents (6.2.6) and the XMP extension schemas of the catalog's existing packet (6.6.2.3; a conversion rewrites it). A device colour space under a
/// device-independent <c>Default*</c> colour space of the same resource dictionary is not reported. <see cref="PdfAConverter"/> converts an existing file.
/// </para>
/// <para>
/// Issue 229 upstream added the rules veraPDF finds broken in real-world files: every indirect stream's filters (6.1.7.1-3, 6.1.7.2-1, a
/// filter Table 6 does not list), a named resource the content's resource dictionary lacks and resources a page inherits
/// (6.2.2-2), a CIDFontType2 without CIDToGIDMap (6.2.11.3.2-1), a shown code without a glyph in an embedded simple font
/// (6.2.11.4.1-2), CharSet and CIDSet (6.2.11.4.2-1/-2, not verified: reported), simple font widths that differ from the program's
/// (6.2.11.5-1), a symbolic TrueType font's Encoding (6.2.11.6-3), a ToUnicode CMap that maps a code to nothing or has no
/// bfchar/bfrange (6.2.11.7.2-1), the .notdef glyph shown by an embedded composite font (6.2.11.8-1), a button widget whose
/// normal appearance is a stream (6.3.3-3), XMP metadata of any object but the catalog (6.6.2.3.1-1, not verified: reported),
/// optional content configurations (6.9-1 to 6.9-4), PDF/A-3's F and UF (6.8-2) and a document with no pages (6.1.1-1).
/// </para>
/// <para>
/// Issue 823 upstream settled the disagreements with veraPDF on the hand-written corpus: a spot colorant of a DeviceN colour space without a
/// <c>Colorants</c> entry (6.2.4.4-1), any annotation but a button widget whose normal appearance is not a stream (6.3.3-4), a
/// field's AA (6.4.1-2) and the actions of a widget's A and of every AA dictionary (6.5.1-1, 6.5.1-2), a property list name of
/// <c>BDC</c> and <c>DP</c> (6.2.2-2), and in PDF/A-4 a name neither the content's nor its page's resources define (6.2.2-3).
/// The colour of soft-mask images and groups and of d1 Type 3 glyphs is not checked (6.2.4.3): it is never painted.
/// </para>
/// <para>
/// Issue 869 upstream made the color rules (6.2.4.3-2 to -4, 6.2.4.4-1) follow what the content paints, as veraPDF checks them: the forms
/// and images a page, form or annotation appearance paints with <c>Do</c>, the shadings it paints with <c>sh</c>, the patterns it
/// paints with <c>scn</c> or <c>SCN</c>, the color spaces it sets with <c>cs</c> or <c>CS</c> or names in an inline image, and the
/// glyphs of the Type 3 fonts it shows. A resource nothing paints is not checked for them. The rules on a resource's own entries
/// apply to every resource, used or not: fonts (6.2.11), images (6.2.8), forms and PostScript XObjects (6.2.9), graphics states
/// (6.2.5, 6.2.10), streams (6.1.7), and for PDF/A-1 ICC profile versions; so do the names a form's content uses (6.2.2).
/// </para>
/// <para>
/// Issue 533 upstream added, from the public veraPDF validation profiles (not checked against the ISO text): undefined operators (6.2.2-1),
/// colour space and pattern names (6.2.2-2), Crypt only with Identity (6.1.7.2-1), the filters an inline image may use (6.1.10-1)
/// and PDF/A-4's inline <c>L</c> (6.1.9-2), and the rules of <c>PdfAChecker.Internals.cs</c>: halftones, image bit depths, JPEG 2000
/// boxes, font dictionaries, TrueType programs, signatures and embedded files that are PDF/A themselves.
/// </para>
/// <para>ISO 19005-2 §6.1.2, §6.1.3, §6.1.7, §6.1.10, §6.2.2, §6.2.3, §6.2.4.3, §6.2.4.4, §6.2.5, §6.2.6, §6.2.8, §6.2.9, §6.2.10, §6.2.11, §6.3, §6.4, §6.5, §6.7, §6.8, §6.9, §6.10 and §6.11.</para>
/// <para>ISO 19005-3 §6.1.2, §6.2.11, §6.7 and §6.8.</para>
/// <para>ISO 19005-4 §6.1.2, §6.1.3, §6.1.6, §6.1.9, §6.2.2, §6.2.3, §6.2.4.3, §6.2.4.4, §6.2.4.6, §6.2.5, §6.2.7, §6.2.8, §6.2.9, §6.2.10, §6.3, §6.4, §6.6, §6.9, §6.10, §6.11, §6.12 and Annex B.</para>
/// </remarks>
internal sealed partial class PdfAChecker
{
    private static readonly CosName A = new("A");
    private static readonly CosName AA = new("AA");
    private static readonly CosName AF = new("AF");
    private static readonly CosName AS = new("AS");
    private static readonly CosName Metadata = new("Metadata");
    private static readonly CosName ToUnicodeKey = new("ToUnicode");
    private static readonly CosName Configs = new("Configs");
    private static readonly CosName DefaultConfiguration = new("D");
    private static readonly CosName Name = new("Name");
    private static readonly CosName OCGs = new("OCGs");
    private static readonly CosName Order = new("Order");
    private static readonly CosName FT = new("FT");
    private static readonly CosName Parent = new("Parent");
    private static readonly CosName CIDSet = new("CIDSet");
    private static readonly CosName CharSet = new("CharSet");
    private static readonly CosName CIDToGIDMap = new("CIDToGIDMap");
    private static readonly CosName EncodingKey = new("Encoding");
    private static readonly CosName AcroForm = new("AcroForm");
    private static readonly CosName Alternate = new("Alternates");
    private static readonly CosName AlternatePresentations = new("AlternatePresentations");
    private static readonly CosName Annots = new("Annots");
    private static readonly CosName AP = new("AP");
    private static readonly CosName BaseFont = new("BaseFont");
    private static readonly CosName BM = new("BM");
    private static readonly CosName CharProcs = new("CharProcs");
    private static readonly CosName ColorSpace = new("ColorSpace");
    private static readonly CosName Colorants = new("Colorants");
    private static readonly CosName CS = new("CS");
    private static readonly CosName DescendantFonts = new("DescendantFonts");
    private static readonly CosName DestOutputProfile = new("DestOutputProfile");
    private static readonly CosName DestOutputProfileRef = new("DestOutputProfileRef");
    private static readonly CosName EmbeddedFiles = new("EmbeddedFiles");
    private static readonly CosName ExtGState = new("ExtGState");
    private static readonly CosName F = new("F");
    private static readonly CosName Fields = new("Fields");
    private static readonly CosName First = new("First");
    private static readonly CosName FS = new("FS");
    private static readonly CosName K = new("K");
    private static readonly CosName L = new("L");
    private static readonly CosName Font = new("Font");
    private static readonly CosName FontDescriptor = new("FontDescriptor");
    private static readonly CosName G = new("G");
    private static readonly CosName HalftoneType = new("HalftoneType");
    private static readonly CosName HT = new("HT");
    private static readonly CosName HTO = new("HTO");
    private static readonly CosName HTP = new("HTP");
    private static readonly CosName I = new("I");
    private static readonly CosName Interpolate = new("Interpolate");
    private static readonly CosName JavaScript = new("JavaScript");
    private static readonly CosName N = new("N");
    private static readonly CosName Names = new("Names");
    private static readonly CosName NeedAppearances = new("NeedAppearances");
    private static readonly CosName NeedsRendering = new("NeedsRendering");
    private static readonly CosName Next = new("Next");
    private static readonly CosName OpenAction = new("OpenAction");
    private static readonly CosName OPI = new("OPI");
    private static readonly CosName Outlines = new("Outlines");
    private static readonly CosName OutputIntents = new("OutputIntents");
    private static readonly CosName Pattern = new("Pattern");
    private static readonly CosName PatternType = new("PatternType");
    private static readonly CosName PresSteps = new("PresSteps");
    private static readonly CosName Rect = new("Rect");
    private static readonly CosName Ref = new("Ref");
    private static readonly CosName Requirements = new("Requirements");
    private static readonly CosName S = new("S");
    private static readonly CosName Shading = new("Shading");
    private static readonly CosName SMask = new("SMask");
    private static readonly CosName StructTreeRoot = new("StructTreeRoot");
    private static readonly CosName Subtype = new("Subtype");
    private static readonly CosName Subtype2 = new("Subtype2");
    private static readonly CosName PS = new("PS");
    private static readonly CosName TR = new("TR");
    private static readonly CosName TR2 = new("TR2");
    private static readonly CosName XFA = new("XFA");
    private static readonly CosName XObject = new("XObject");
    private static readonly CosName[] ExternalStreamKeys = [new("F"), new("FFilter"), new("FDecodeParms")];

    /// <summary>The annotation types ISO 32000-1 defines that PDF/A-2 keeps (6.3.1-1: not 3D, Sound, Screen or Movie).</summary>
    private static readonly HashSet<string> AnnotationTypes =
    [
        "Text", "Link", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly", "StrikeOut",
        "Stamp", "Caret", "Ink", "Popup", "FileAttachment", "Widget", "PrinterMark", "TrapNet", "Watermark", "Redact",
    ];

    /// <summary>The action types PDF/A-2 allows (6.5.1-1).</summary>
    private static readonly HashSet<string> ActionTypes = ["GoTo", "GoToR", "GoToE", "Thread", "URI", "Named", "SubmitForm"];

    /// <summary>The named actions PDF/A-2 allows (6.5.1-2).</summary>
    private static readonly HashSet<string> NamedActions = ["NextPage", "PrevPage", "FirstPage", "LastPage"];

    /// <summary>The action types PDF/A-4 adds to <see cref="ActionTypes"/>: it forbids none of them (ISO 19005-4, veraPDF rule 6.6.1-1).</summary>
    private static readonly HashSet<string> PdfA4ActionTypes = ["JavaScript", "GoToDp", "RichMediaExecute"];

    /// <summary>The triggers an additional-actions dictionary of the catalog or a page may have in PDF/A-4 (veraPDF rule 6.6.3-1).</summary>
    private static readonly HashSet<string> PdfA4Triggers = ["E", "X", "D", "U", "Fo", "Bl"];

    /// <summary>
    /// The PDF/A-4 profile's identifier for each PDF/A-2 rule this checker reports where the two differ (ISO 19005-4 renumbers
    /// clauses 6.1.6 to 6.12); <see langword="null"/> where PDF/A-4 has no such rule.
    /// </summary>
    private static readonly Dictionary<string, string?> PdfA4Rules = new(StringComparer.Ordinal)
    {
        ["6.1.7.1-3"] = "6.1.6.1-2",
        ["6.1.7.2-1"] = "6.1.6.2-1",
        ["6.1.10-1"] = "6.1.9-1",
        ["6.2.8-1"] = "6.2.7.1-1",
        ["6.2.8-2"] = "6.2.7.1-2",
        ["6.2.8-3"] = "6.2.7.1-3",
        ["6.2.5-6"] = null,
        ["6.2.6-1"] = "6.2.4.6-1",
        ["6.2.8-4"] = "6.2.7.1-4",
        ["6.2.8-5"] = "6.2.7.1-5",
        ["6.2.8.3-1"] = "6.2.7.3-1",
        ["6.2.8.3-2"] = "6.2.7.3-2",
        ["6.2.8.3-3"] = "6.2.7.3-3",
        ["6.2.8.3-4"] = "6.2.7.3-4",
        ["6.2.8.3-5"] = "6.2.7.3-5",
        ["6.2.11.2-1"] = "6.2.10.2-1",
        ["6.2.11.2-2"] = "6.2.10.2-2",
        ["6.2.11.2-3"] = "6.2.10.2-3",
        ["6.2.11.2-4"] = "6.2.10.2-4",
        ["6.2.11.2-5"] = "6.2.10.2-5",
        ["6.2.11.2-6"] = "6.2.10.2-6",
        ["6.2.11.2-7"] = "6.2.10.2-7",
        ["6.2.11.6-1"] = "6.2.10.6-1",
        ["6.2.11.6-2"] = "6.2.10.6-2",
        ["6.2.11.6-4"] = "6.2.10.6-4",
        ["6.2.9-1"] = "6.2.8.1-1",
        ["6.2.9-2"] = "6.2.8.2-1",
        ["6.2.9-3"] = null,
        ["6.2.10-1"] = "6.2.9-1",
        ["6.2.11.3.2-1"] = "6.2.10.3.2-1",
        ["6.2.11.4.1-1"] = "6.2.10.4.1-1",
        ["6.2.11.4.1-2"] = "6.2.10.4.1-2",
        ["6.2.11.4.2-1"] = null,
        ["6.2.11.4.2-2"] = null,
        ["6.2.11.5-1"] = "6.2.10.5-1",
        ["6.2.11.6-3"] = "6.2.10.6-3",
        ["6.2.11.8-1"] = "6.2.10.9-1",
        ["6.6.2.3.1-1"] = null,
        ["6.4.1-2"] = null,
        ["6.4.1-3"] = "6.4.1-2",
        ["6.5.1-1"] = "6.6.1-1",
        ["6.5.1-2"] = "6.6.1-2",
        ["6.8-1"] = "6.9-1",
        ["6.8-3"] = "6.9-4",
        ["6.8-4"] = null,
        ["6.10-1"] = "6.11-1",
        ["6.10-2"] = "6.11-2",
        ["6.11-1"] = "6.12-1",
    };

    /// <summary>The stream filters ISO 32000-1 Table 6 lists (6.1.7.2-1; LZWDecode is reported on its own).</summary>
    private static readonly HashSet<string> StreamFilters =
    [
        "ASCIIHexDecode", "ASCII85Decode", "FlateDecode", "RunLengthDecode", "CCITTFaxDecode", "JBIG2Decode", "DCTDecode", "JPXDecode", "Crypt",
    ];

    /// <summary>
    /// The filters an inline image may use (veraPDF rule 6.1.10-1, PDF/A-4 6.1.9-1): those of ISO 32000-1 Table 6 but LZWDecode,
    /// Crypt, JBIG2Decode and JPXDecode, under their names or the abbreviations of inline images.
    /// </summary>
    private static readonly HashSet<string> InlineImageFilters =
    [
        "ASCIIHexDecode", "ASCII85Decode", "FlateDecode", "RunLengthDecode", "CCITTFaxDecode", "DCTDecode", "AHx", "A85", "Fl", "RL", "CCF", "DCT",
    ];

    /// <summary>The blend modes ISO 32000-1 defines (6.2.10-1).</summary>
    private static readonly HashSet<string> BlendModes =
    [
        "Normal", "Compatible", "Multiply", "Screen", "Overlay", "Darken", "Lighten", "ColorDodge", "ColorBurn", "HardLight", "SoftLight",
        "Difference", "Exclusion", "Hue", "Saturation", "Color", "Luminosity",
    ];

    private readonly PdfDocument _document;
    private readonly PdfAConformance _conformance;
    private readonly List<PdfAViolation> _violations = [];
    private readonly HashSet<(CosDictionary Font, string Rule)> _unicodeReported = new(UnicodeReportComparer.Instance);
    private readonly Dictionary<CosDictionary, (PdfSimpleFont Font, HashSet<byte> Codes)> _shownSimple = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CosDictionary, bool> _unicodeMaps = new(ReferenceEqualityComparer.Instance);
    private readonly List<(CosDictionary Specification, CosReference? Reference)> _embeddedFiles = [];
    private readonly HashSet<CosObject> _associatedFiles = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(string, string)> _reported = [];
    private readonly HashSet<CosObject> _visited = new(ReferenceEqualityComparer.Instance);
    private readonly OperandArena _arena = new();
    private string? _outputSpace = "RGB ";

    /// <summary>
    /// How deep the check is inside soft-mask groups and d1 Type 3 glyphs, whose colour operators set no colour that is painted (6.2.4.3
    /// does not apply).
    /// </summary>
    private int _softMask;

    /// <summary>
    /// How deep the check is inside a resource dictionary walked for the rules that apply to a resource whether it is used or not
    /// (see <see cref="CheckResources"/>). The color rules (6.2.4.3-2 to -4, 6.2.4.4-1) apply only to what is painted, as veraPDF
    /// checks them, so they are not reported there.
    /// </summary>
    private int _unpainted;

    /// <summary>The content streams, forms and color space arrays already checked as painted.</summary>
    private readonly HashSet<CosObject> _painted = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the content being checked is painted: not a soft mask, a d1 glyph or a resource no content paints.</summary>
    private bool Paints => _softMask == 0 && _unpainted == 0;

    /// <summary>The resource dictionary of the page being checked, which a form or Type 3 glyph without its own may inherit (6.2.2-2).</summary>
    private CosDictionary? _pageResources;

    private PdfAChecker(PdfDocument document, PdfAConformance conformance)
    {
        _document = document;
        _conformance = conformance;
    }

    /// <summary>Lists the rules of the options' PDF/A level a save of <paramref name="document"/> with <paramref name="options"/> cannot meet.</summary>
    /// <param name="document">The document, as it is: nothing is changed.</param>
    /// <param name="options">The save's options.</param>
    /// <returns>The rules not met, in document order; empty when the save can conform.</returns>
    public static IReadOnlyList<PdfAViolation> Check(PdfDocument document, PdfSaveOptions options) => Check(document, options, readMode: null);

    /// <summary>
    /// Runs the checks of a save, or with <paramref name="readMode"/> those of the file as it was read (issue 651 upstream, see
    /// <see cref="Validate(PdfDocument, PdfAConformance)"/>). The read mode is installed through a delegate so a save does not reach its code, which trimming then
    /// leaves out of apps that never validate.
    /// </summary>
    private static List<PdfAViolation> Check(PdfDocument document, PdfSaveOptions options, Action<PdfAChecker>? readMode)
    {
        var checker = new PdfAChecker(document, options.PdfAConformance);
        readMode?.Invoke(checker);
        checker.CheckFile(options);
        checker.CheckOutputIntents();
        if (readMode is null && options.PdfXConformance != PdfXConformance.None && options.PdfXOutputIntent is { DestinationProfile: { Length: >= 20 } profile })
        {
            checker.CheckPdfXOutputIntent(profile);
        }

        checker.CheckCatalog();
        foreach (PdfPage page in document.Pages)
        {
            checker.CheckPage(page);
        }

        checker.CheckShownGlyphs();
        checker.CheckOptionalContent();
        checker.CheckEveryObject();
        checker.CheckEmbeddedFiles();
        checker.CheckSignatures();
        checker.CheckLogicalStructure();
        checker._readRepairs?.Invoke(checker);
        return checker._violations;
    }

    /// <summary>Finds the destination profile of the first catalog output intent that has one, or <see langword="null"/>.</summary>
    public static CosStream? FindDestinationProfile(PdfDocument document)
    {
        if (document.Resolve(document.Catalog.GetValueOrDefault(OutputIntents)) is not CosArray intents)
        {
            return null;
        }

        foreach (CosObject item in intents)
        {
            if (document.Resolve(item) is CosDictionary intent && document.Resolve(intent.GetValueOrDefault(DestOutputProfile)) is CosStream profile)
            {
                return profile;
            }
        }

        return null;
    }

    private void Report(string rule, string message, CosReference? reference = null, bool renumber = true)
    {
        if (renumber && _conformance.Part() == 4 && PdfA4Rules.TryGetValue(rule, out string? renumbered))
        {
            if (renumbered is null)
            {
                return;
            }

            rule = renumbered;
        }
        else if (renumber && _conformance.Part() == 1)
        {
            if (PdfA1Rule(rule) is not { } pdfA1)
            {
                return;
            }

            rule = pdfA1;
        }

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

    /// <summary>
    /// Checks an additional-actions dictionary of the catalog or a page: PDF/A-2 and -3 forbid it (<paramref name="pdfA2Rule"/>),
    /// PDF/A-4 allows only the triggers E, X, D, U, Fo and Bl (veraPDF rule 6.6.3-1).
    /// </summary>
    private void CheckAdditionalActions(CosDictionary owner, string pdfA2Rule, string ownerName, CosReference? reference)
    {
        if (!owner.ContainsKey(AA))
        {
            return;
        }

        CheckActions(owner);

        if (_conformance.Part() != 4)
        {
            Report(pdfA2Rule, $"{ownerName} has an AA (additional actions) entry", reference);
        }
        else if (Dictionary(owner, AA) is not { } actions || actions.Keys.Any(trigger => !PdfA4Triggers.Contains(trigger.Value)))
        {
            Report("6.6.3-1", $"{ownerName}'s AA (additional actions) has a trigger other than E, X, D, U, Fo or Bl", reference);
        }
    }

    private void CheckFile(PdfSaveOptions options)
    {
        if (_readFile is { } readFile)
        {
            readFile(this);
            return;
        }

        _rewritesFile = !options.IncrementalUpdate;

        if (options.Encryption is not null || options.PublicKeyEncryption is not null || (_document.Security is not null && !options.RemoveEncryption))
        {
            Report("6.1.3-2", "the file would be encrypted (PDF/A forbids the Encrypt entry)");
        }

        if (_document.Pages.Count == 0)
        {
            // Issue 229 upstream: a damaged page tree that reads as no page at all (veraPDF cannot read such a file; clause 6.1.1 wants a
            // valid PDF file).
            Report("6.1.1-1", "the document has no pages: its page tree is missing or damaged");
        }

        if (_conformance.Part() == 4)
        {
            // A full save writes a 2.0 header (VersionedFeatures.PdfA4Output); an update keeps the file's.
            if (options.IncrementalUpdate && _document.HeaderVersion is { } header && header.Major != 2)
            {
                Report("6.1.2-1", string.Create(CultureInfo.InvariantCulture, $"an incremental update keeps the file's PDF {header} header; a PDF/A-4 file has a %PDF-2.n header"));
            }
        }
        else if (options.IncrementalUpdate ? _document.Version > _conformance.BaseVersion() : CatalogVersion() > _conformance.BaseVersion())
        {
            Report("6.1.2-1", string.Create(CultureInfo.InvariantCulture, $"the document is PDF {_document.Version}; PDF/A-{_conformance.Part()} is based on PDF {_conformance.BaseVersion()}"));
        }

        if (_conformance.Part() == 1 && options.IncrementalUpdate && _document.ReadsCrossReferenceStream)
        {
            // An update appends a section of the file's own kind; a full save writes a classic table.
            Report("6.1.4-3", "an incremental update of a file with a cross-reference stream appends another, which PDF/A-1 forbids", renumber: false);
        }
    }

    private PdfVersion? CatalogVersion() =>
        Resolve(_document.Catalog.GetValueOrDefault(KnownNames.Version)) is CosName name && PdfVersion.TryParse(name.Bytes, out PdfVersion version) ? version : null;

    private void CheckOutputIntents()
    {
        _readOutputIntents?.Invoke(this, Resolve(_document.Catalog.GetValueOrDefault(OutputIntents)) as CosArray);

        if (Resolve(_document.Catalog.GetValueOrDefault(OutputIntents)) is not CosArray intents)
        {
            return;
        }

        foreach (CosObject item in intents)
        {
            if (Resolve(item) is CosDictionary intent && intent.ContainsKey(DestOutputProfileRef))
            {
                Report("6.2.3-3", "an output intent has a DestOutputProfileRef entry", item as CosReference);
            }
        }

        CosStream[] profiles = [.. intents
            .Select(item => Resolve(item))
            .OfType<CosDictionary>()
            .Select(intent => Resolve(intent.GetValueOrDefault(DestOutputProfile)))
            .OfType<CosStream>()
            .Distinct(ReferenceEqualityComparer.Instance)
            .Cast<CosStream>()];
        if (profiles.Length > 1)
        {
            Report("6.2.3-2", "the output intents have different destination profiles");
        }

        if (profiles.Length > 0 && !_asRead)
        {
            ReadOnlySpan<byte> data = _document.DecodeStream(profiles[0]).Span;
            _outputSpace = data.Length >= 20 ? System.Text.Encoding.ASCII.GetString(data[16..20]) : string.Empty;
            if (_conformance.Part() == 1 && (data.Length < 9 || data[8] >= 3))
            {
                // The save shares the destination profile the file has (6.2.2-2) rather than adding its version 2 sRGB one.
                Report("6.2.2-1", string.Create(CultureInfo.InvariantCulture, $"the output intents' destination profile is ICC version {(data.Length < 9 ? 0 : data[8])}; PDF/A-1 needs one below version 3"), renumber: false);
            }
        }
    }

    /// <summary>
    /// The output intent a PDF/X save writes alongside. It goes in first, replacing the document's own <c>GTS_PDFX</c>
    /// intents, and every other intent with a destination profile must then share its profile (6.2.3-2): the save shares a
    /// byte-identical one, so an intent the document keeps with a different profile breaks the rule. Otherwise the PDF/A output
    /// intent shares the PDF/X profile, whose colour space the device colour checks then use.
    /// </summary>
    private void CheckPdfXOutputIntent(ReadOnlyMemory<byte> profile)
    {
        if (Resolve(_document.Catalog.GetValueOrDefault(OutputIntents)) is CosArray intents)
        {
            foreach (CosObject item in intents)
            {
                if (Resolve(item) is CosDictionary intent
                    && Resolve(intent.GetValueOrDefault(S)) is not CosName { Value: "GTS_PDFX" }
                    && Resolve(intent.GetValueOrDefault(DestOutputProfile)) is CosStream kept
                    && !_document.DecodeStream(kept).Span.SequenceEqual(profile.Span))
                {
                    Report("6.2.3-2", "the PDF/X output intent's destination profile differs from that of an output intent the document keeps", item as CosReference);
                    return;
                }
            }
        }

        _outputSpace = System.Text.Encoding.ASCII.GetString(profile.Span[16..20]);
    }

    private void CheckCatalog()
    {
        CosDictionary catalog = _document.Catalog;
        CheckAdditionalActions(catalog, "6.5.2-1", "the catalog", reference: null);
        if (_conformance.Part() == 1)
        {
            CheckPdfA1Catalog();
        }

        if (catalog.ContainsKey(Requirements))
        {
            Report("6.11-1", "the catalog has a Requirements entry");
        }

        if (Resolve(catalog.GetValueOrDefault(NeedsRendering)) is CosBoolean { Value: true })
        {
            Report("6.4.2-2", "the catalog's NeedsRendering is true");
        }

        if (Resolve(catalog.GetValueOrDefault(OpenAction)) is CosDictionary openAction)
        {
            CheckAction(openAction, catalog.GetValueOrDefault(OpenAction) as CosReference);
        }

        if (Dictionary(catalog, Names) is { } names)
        {
            if (names.ContainsKey(JavaScript) && _conformance.Part() != 4)
            {
                Report("6.5.1-1", "the name dictionary has a JavaScript tree");
            }

            if (names.ContainsKey(AlternatePresentations))
            {
                Report("6.10-1", "the name dictionary has an AlternatePresentations entry");
            }

            if (names.ContainsKey(EmbeddedFiles))
            {
                if (_conformance.Part() != 1)
                {
                    // PDF/A-2 and PDF/A-4 too: their check step reports 6.8-5 and 6.9-3 for each file it collects that is not PDF/A
                    // itself (CheckEmbeddedFiles).
                    // The tree as written, not the document's cached view of it: a reference and a direct specification differ here.
                    var pending = new Stack<CosObject?>([names.GetValueOrDefault(EmbeddedFiles)]);
                    var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
                    while (pending.Count > 0)
                    {
                        if (Resolve(pending.Pop()) is not CosDictionary node || !seen.Add(node))
                        {
                            continue;
                        }

                        if (Resolve(node.GetValueOrDefault(Names)) is CosArray entries)
                        {
                            for (int i = 1; i < entries.Count; i += 2)
                            {
                                AddEmbeddedFile(Resolve(entries[i]) as CosDictionary, entries[i] as CosReference);
                            }
                        }

                        if (Resolve(node.GetValueOrDefault(KnownNames.Kids)) is CosArray kids)
                        {
                            foreach (CosObject kid in kids)
                            {
                                pending.Push(kid);
                            }
                        }
                    }
                }
                else
                {
                    Report("6.8-5", "the document embeds files (an EmbeddedFiles name tree), which PDF/A-1 forbids");
                }
            }
        }

        if (_conformance == PdfAConformance.PdfA4f && (Dictionary(catalog, Names) is not { } nameTrees || !nameTrees.ContainsKey(EmbeddedFiles)))
        {
            Report("6.9-5", "the catalog's name dictionary has no EmbeddedFiles tree, which a PDF/A-4f file has");
        }

        if (Dictionary(catalog, AcroForm) is { } form)
        {
            if (Resolve(form.GetValueOrDefault(NeedAppearances)) is CosBoolean { Value: true })
            {
                Report("6.4.1-3", "the interactive form's NeedAppearances is true");
            }

            if (form.ContainsKey(XFA))
            {
                Report("6.4.2-1", "the interactive form has an XFA entry");
            }

            if (Resolve(form.GetValueOrDefault(Fields)) is CosArray fields)
            {
                CheckFields(fields);
            }
        }

        if (Dictionary(catalog, Outlines) is { } outlines)
        {
            CheckOutlineItems(outlines.GetValueOrDefault(First));
        }

        if (_conformance.Part() != 1)
        {
            // PDF/A-2 too: an associated file of the catalog or the structure tree is an embedded file.
            AddAssociatedFiles(catalog);
            AddStructureAssociatedFiles(catalog.GetValueOrDefault(StructTreeRoot), new HashSet<CosObject>(ReferenceEqualityComparer.Instance));
            if (Dictionary(catalog, StructTreeRoot) is { } root && Resolve(root.GetValueOrDefault(PronunciationLexicon)) is CosArray lexicons)
            {
                // ISO 32000-2 §14.9.6: file specifications of pronunciation lexicons.
                foreach (CosObject lexicon in lexicons)
                {
                    AddEmbeddedFile(Resolve(lexicon) as CosDictionary, lexicon as CosReference);
                }
            }
        }
    }

    /// <summary>
    /// Records every file specification with an embedded file in an indirect object of the file and the direct dictionaries and arrays
    /// it holds (issue 966 upstream; references are not followed, since each indirect object is visited in its own right).
    /// </summary>
    private void AddEmbeddedFiles(CosObject? value, CosReference? reference, int depth)
    {
        // The parser keeps no direct object nested deeper than CosParser.MaxDepth (it skips deeper ones), so for a read file this
        // bound is never what ends the walk; it only bounds the stack for a document built in memory.
        if (depth > CosParser.MaxDepth)
        {
            return;
        }

        switch (value)
        {
            case CosStream:
                // A stream's dictionary is never a file specification; its entries hold none directly that the walk needs.
                break;
            case CosDictionary dictionary:
                if (Dictionary(dictionary, FileAndLayerNames.EF) is not null)
                {
                    AddEmbeddedFile(dictionary, depth == 0 ? reference : null);
                }

                foreach ((CosName _, CosObject item) in dictionary)
                {
                    if (item is CosDictionary or CosArray)
                    {
                        AddEmbeddedFiles(item, null, depth + 1);
                    }
                }

                break;
            case CosArray array:
                foreach (CosObject item in array)
                {
                    if (item is CosDictionary or CosArray)
                    {
                        AddEmbeddedFiles(item, null, depth + 1);
                    }
                }

                break;
        }
    }

    /// <summary>Records an embedded file's specification (a dictionary with <c>EF</c>) for the PDF/A-3 checks of <see cref="CheckEmbeddedFiles"/>.</summary>
    private void AddEmbeddedFile(CosDictionary? specification, CosReference? reference)
    {
        if (specification is not null && Dictionary(specification, FileAndLayerNames.EF) is not null && !_embeddedFiles.Exists(file => ReferenceEquals(file.Specification, specification)))
        {
            _embeddedFiles.Add((specification, reference));
        }
    }

    /// <summary>Records the file specifications an object's <c>AF</c> entry (an array, or one dictionary) associates with it (ISO 32000-2 §14.13).</summary>
    private void AddAssociatedFiles(CosDictionary owner)
    {
        switch (Resolve(owner.GetValueOrDefault(AF)))
        {
            case CosArray files:
                foreach (CosObject file in files)
                {
                    if (file is CosReference && Resolve(file) is CosDictionary specification)
                    {
                        _associatedFiles.Add(specification);
                    }

                    if (_conformance.Part() != 1)
                    {
                        // Issue 966 upstream: an associated file is an embedded file like any other (6.8-5, 6.8-3; PDF/A-4 6.9-3, 6.9-4).
                        AddEmbeddedFile(Resolve(file) as CosDictionary, file as CosReference);
                    }
                }

                break;
            case CosDictionary specification:
                _associatedFiles.Add(specification);
                if (_conformance.Part() != 1)
                {
                    AddEmbeddedFile(specification, owner.GetValueOrDefault(AF) as CosReference);
                }

                break;
        }
    }

    /// <summary>Records the associated files of every structure element below <paramref name="node"/> (ISO 32000-2 §14.7.2, Table 355, AF).</summary>
    private void AddStructureAssociatedFiles(CosObject? node, HashSet<CosObject> seen)
    {
        switch (Resolve(node))
        {
            case CosDictionary element when seen.Add(element):
                AddAssociatedFiles(element);
                AddStructureAssociatedFiles(element.GetValueOrDefault(K), seen);
                break;
            case CosArray kids when seen.Add(kids):
                foreach (CosObject kid in kids)
                {
                    AddStructureAssociatedFiles(kid, seen);
                }

                break;
        }
    }

    /// <summary>
    /// The embedded file rules: each specification has <c>F</c> and <c>UF</c> (veraPDF 6.8-2); in PDF/A-2 each file is PDF/A-1 or -2
    /// itself (6.8-5), in PDF/A-4 PDF/A-1, -2 or -4 (6.9-3); in PDF/A-3 and -4 (6.8-1, 6.8-3, 6.8-4) each embedded file's stream names
    /// a MIME type in <c>Subtype</c>, its specification has an <c>AFRelationship</c> and an <c>AF</c> array lists it.
    /// </summary>
    private void CheckEmbeddedFiles()
    {
        foreach ((CosDictionary specification, CosReference? reference) in _embeddedFiles)
        {
            string name = _document.Resolve(specification.GetValueOrDefault(FileAndLayerNames.UF) ?? specification.GetValueOrDefault(F)) is CosString file
                ? file.DecodeText()
                : "(unnamed)";
            if (_conformance == PdfAConformance.PdfA4 && !IsPdfA(specification, [1, 2, 4], out string problem))
            {
                Report("6.9-3", $"the embedded file {name} {problem}, and PDF/A-4 allows only PDF/A-1, -2 or -4 files (PDF/A-4f allows any)", reference);
            }

            if (Resolve(specification.GetValueOrDefault(F)) is not CosString || Resolve(specification.GetValueOrDefault(FileAndLayerNames.UF)) is not CosString)
            {
                Report(_conformance.Part() == 4 ? "6.9-2" : "6.8-2", $"the embedded file {name}'s specification lacks F or UF", reference);
            }

            if (_conformance.Part() == 2)
            {
                if (!IsPdfA(specification, [1, 2], out string notPdfA))
                {
                    Report("6.8-5", $"the embedded file {name} {notPdfA}, and PDF/A-2 allows only PDF/A-1 or -2 files (PDF/A-3 allows any)", reference);
                }

                // The rules below are PDF/A-3's and -4's (associated files).
                continue;
            }
            if (Dictionary(specification, FileAndLayerNames.EF) is { } streams)
            {
                foreach ((CosName _, CosObject value) in streams)
                {
                    if (Resolve(value) is CosStream stream && (NameOf(stream.Dictionary, Subtype) is not { } mediaType || !MediaType().IsMatch(mediaType)))
                    {
                        Report("6.8-1", $"the embedded file {name} names no MIME type in its Subtype", value as CosReference ?? reference);
                    }
                }
            }

            if (Resolve(specification.GetValueOrDefault(FileAndLayerNames.AFRelationship)) is not CosName)
            {
                Report("6.8-3", $"the embedded file {name} has no AFRelationship", reference);
            }

            // A direct specification is written once per place that holds it: an AF array cannot share it.
            if (reference is null || !_associatedFiles.Contains(specification))
            {
                Report("6.8-4", $"the embedded file {name} is not an associated file (no AF array lists it)", reference);
            }
        }
    }

    /// <summary>A MIME type as veraPDF's rule 6.8-1 accepts it: <c>type/subtype</c>.</summary>
    [GeneratedRegex(@"^[-\w+.]+/[-\w+.]+$", RegexOptions.CultureInvariant)]
    private static partial Regex MediaType();

    private void CheckFields(CosArray fields)
    {
        var pending = new Stack<CosObject>(fields);
        while (pending.Count > 0)
        {
            CosObject item = pending.Pop();
            if (Resolve(item) is not CosDictionary field || !_visited.Add(field))
            {
                continue;
            }

            bool widget = NameOf(field, Subtype) == "Widget";
            if (field.ContainsKey(A) && widget)
            {
                Report("6.4.1-1", "a form field has an A or AA (actions) entry", item as CosReference);
            }

            // A field's AA (merged with its widget or not), and an A on a field that is not a widget, which only a widget may have.
            if (_conformance.Part() != 4 && (field.ContainsKey(AA) || (field.ContainsKey(A) && !widget)))
            {
                Report("6.4.1-2", "a form field has an A or AA (actions) entry", item as CosReference);
            }

            CheckActions(field);

            if (Resolve(field.GetValueOrDefault(KnownNames.Kids)) is CosArray kids)
            {
                foreach (CosObject kid in kids)
                {
                    pending.Push(kid);
                }
            }
        }
    }

    private void CheckOutlineItems(CosObject? first)
    {
        CosObject? current = first;
        var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<CosObject?>();
        pending.Push(current);
        while (pending.Count > 0)
        {
            current = pending.Pop();
            while (Resolve(current) is CosDictionary item && seen.Add(item))
            {
                if (Resolve(item.GetValueOrDefault(A)) is CosDictionary action)
                {
                    CheckAction(action, item.GetValueOrDefault(A) as CosReference);
                }

                pending.Push(item.GetValueOrDefault(First));
                current = item.GetValueOrDefault(Next);
            }
        }
    }

    /// <summary>
    /// Checks each action of <paramref name="owner"/>'s additional-actions dictionary (<c>AA</c>) as an action (6.5.1-1, 6.5.1-2):
    /// veraPDF checks every action an object can trigger, whatever rule forbids the AA entry itself.
    /// </summary>
    private void CheckActions(CosDictionary owner)
    {
        if (Dictionary(owner, AA) is not { } actions)
        {
            return;
        }

        foreach ((CosName _, CosObject value) in actions)
        {
            if (Resolve(value) is CosDictionary action)
            {
                CheckAction(action, value as CosReference);
            }
        }
    }

    private void CheckAction(CosDictionary action, CosReference? reference)
    {
        var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(CosDictionary, CosReference?)>();
        pending.Push((action, reference));
        while (pending.Count > 0)
        {
            (CosDictionary current, CosReference? currentReference) = pending.Pop();
            if (!seen.Add(current))
            {
                continue;
            }

            string? type = NameOf(current, S);
            if (type is null || !IsAllowedAction(type))
            {
                Report("6.5.1-1", $"a {type ?? "typeless"} action, which PDF/A forbids", currentReference);
            }
            else if (type == "Named" && (NameOf(current, N) is not { } named || !NamedActions.Contains(named)))
            {
                Report("6.5.1-2", $"the named action {NameOf(current, N)}, which PDF/A forbids", currentReference);
            }

            switch (Resolve(current.GetValueOrDefault(Next)))
            {
                case CosDictionary next:
                    pending.Push((next, current.GetValueOrDefault(Next) as CosReference));
                    break;
                case CosArray nexts:
                    foreach (CosObject item in nexts)
                    {
                        if (Resolve(item) is CosDictionary next)
                        {
                            pending.Push((next, item as CosReference));
                        }
                    }

                    break;
            }
        }
    }

    private void CheckPage(PdfPage page)
    {
        CosDictionary dictionary = page.Dictionary;
        _transparency = false;
        CheckAdditionalActions(dictionary, "6.5.2-2", "a page", page.Reference);

        if (dictionary.ContainsKey(PresSteps))
        {
            Report("6.10-2", "a page has a PresSteps entry", page.Reference);
        }

        _pageResources = page.Resources;
        CheckContent(dictionary.GetValueOrDefault(KnownNames.Contents), page.Resources);
        if (_conformance.Part() == 1)
        {
            CheckPdfA1Group(dictionary, "a page", page.Reference);
        }

        if (!dictionary.ContainsKey(KnownNames.Resources) && page.Resources is not null && dictionary.ContainsKey(KnownNames.Contents))
        {
            // veraPDF wants the page's own Resources entry, not one inherited from the page tree.
            Report("6.2.2-2", "a page's content uses resources inherited from the page tree rather than its own Resources entry", page.Reference);
        }
        if (_conformance.AllowsAssociatedFiles())
        {
            AddAssociatedFiles(dictionary);
        }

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

        CheckPageTransparency(page);
        if (_asRead)
        {
            CheckInitialGray(page);
        }
    }

    private void CheckAnnotation(CosDictionary annotation, CosReference? reference)
    {
        string subtype = NameOf(annotation, Subtype) ?? string.Empty;
        if (_conformance.AllowsAssociatedFiles())
        {
            AddAssociatedFiles(annotation);
            if (subtype == "FileAttachment")
            {
                AddEmbeddedFile(Dictionary(annotation, FS), annotation.GetValueOrDefault(FS) as CosReference);
            }
        }
        else if (_conformance.Part() == 1)
        {
            CheckPdfA1Annotation(annotation, subtype, reference);
        }
        else if (subtype == "FileAttachment")
        {
            // PDF/A-2: CheckEmbeddedFiles reports 6.8-5 for a file that is not PDF/A-1 or -2 itself.
            AddEmbeddedFile(Dictionary(annotation, FS), annotation.GetValueOrDefault(FS) as CosReference);
        }

        if (!IsAllowedAnnotation(subtype))
        {
            Report("6.3.1-1", $"a {subtype} annotation, which PDF/A forbids", reference);
        }

        CheckEngineeringAnnotation(annotation, subtype, reference);

        CosObject flags = Resolve(annotation.GetValueOrDefault(F));
        if (flags is CosInteger { Value: long value })
        {
            // Print (4) set; Invisible (1), Hidden (2), ToggleNoView (256) and NoView (32) clear.
            if ((value & 4) == 0 || (value & (1 | 2 | 32 | 256)) != 0)
            {
                Report("6.3.2-2", $"a {subtype} annotation is not printed or is hidden (F {value})", reference);
            }
        }
        else if (subtype != "Popup")
        {
            Report("6.3.2-1", $"a {subtype} annotation has no F (flags) entry", reference);
        }

        CosDictionary? appearances = Dictionary(annotation, AP);
        if (appearances is null && subtype is not ("Popup" or "Link") && !HasEmptyRect(annotation))
        {
            Report("6.3.3-1", $"a {subtype} annotation has no appearance stream", reference);
        }

        if (appearances is not null)
        {
            if (appearances.Count != 1 || !appearances.ContainsKey(N))
            {
                Report("6.3.3-2", $"a {subtype} annotation's appearance dictionary has entries other than N", reference);
            }

            bool button = subtype == "Widget" && FieldType(annotation) == "Btn";
            if (button && Resolve(appearances.GetValueOrDefault(N)) is CosStream)
            {
                Report("6.3.3-3", "a button widget's normal appearance is a stream, not a dictionary of appearance states", reference);
            }

            if (!button && appearances.ContainsKey(N) && Resolve(appearances.GetValueOrDefault(N)) is not CosStream)
            {
                Report("6.3.3-4", $"a {subtype} annotation's normal appearance is not a stream", reference);
            }

            foreach ((CosName _, CosObject appearance) in appearances)
            {
                switch (Resolve(appearance))
                {
                    case CosStream stream:
                        CheckForm(stream);
                        break;
                    case CosDictionary states:
                        foreach ((CosName _, CosObject state) in states)
                        {
                            if (Resolve(state) is CosStream stateStream)
                            {
                                CheckForm(stateStream);
                            }
                        }

                        break;
                }
            }
        }

        if (Resolve(annotation.GetValueOrDefault(A)) is CosDictionary action)
        {
            if (subtype == "Widget")
            {
                Report("6.4.1-1", "a widget annotation has an A (action) entry", reference);
            }

            CheckAction(action, annotation.GetValueOrDefault(A) as CosReference);
        }

        CheckActions(annotation);

        if (subtype == "Widget" && annotation.ContainsKey(AA) && _conformance.Part() is 2 or 3)
        {
            Report("6.4.1-1", "a widget annotation has an AA (additional actions) entry", reference);
        }
    }

    /// <summary>A widget's field type, <c>FT</c>, inherited from its parent fields (§12.7.4.1).</summary>
    private string? FieldType(CosDictionary widget)
    {
        var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        for (CosDictionary? field = widget; field is not null && seen.Add(field); field = Resolve(field.GetValueOrDefault(Parent)) as CosDictionary)
        {
            if (NameOf(field, FT) is { } type)
            {
                return type;
            }
        }

        return null;
    }

    private bool HasEmptyRect(CosDictionary annotation) =>
        Resolve(annotation.GetValueOrDefault(Rect)) is CosArray { Count: 4 } rect
        && Number(rect[0]) == Number(rect[2]) && Number(rect[1]) == Number(rect[3]);

    private double? Number(CosObject value) => Resolve(value) switch
    {
        CosInteger integer => integer.Value,
        CosReal real => real.Value,
        _ => null,
    };

    /// <summary>Checks a stream's own entries: external data and LZW (6.1.7.1-3, 6.1.7.2-1).</summary>
    private void CheckStream(CosStream stream)
    {
        if (ExternalStreamKeys.Any(stream.Dictionary.ContainsKey))
        {
            Report("6.1.7.1-3", "a stream has an F, FFilter or FDecodeParms entry");
        }

        CosObject filter = Resolve(stream.Dictionary.GetValueOrDefault(FilterNames.Filter));
        IEnumerable<CosObject> filters = filter is CosArray array ? array : [filter];
        if (filters.Any(item => Resolve(item) is CosName name && (name.Value is "LZWDecode" or "LZW")))
        {
            Report("6.1.7.2-1", "a stream is LZWDecode-encoded");
        }
        else if (filters.FirstOrDefault(item => Resolve(item) is CosName name && !StreamFilters.Contains(name.Value)) is { } other)
        {
            // Abbreviations are inline images' only (ISO 32000-1 §8.9.7): a stream naming one uses a filter Table 6 does not list.
            Report("6.1.7.2-1", $"a stream uses the filter {((CosName)Resolve(other)).Value}, which ISO 32000-1 Table 6 does not list");
        }
        else if (!IsIdentityCrypt(stream.Dictionary, filters))
        {
            Report("6.1.7.2-1", "a stream uses the Crypt filter with a crypt filter other than Identity");
        }

        if (_conformance.Part() == 1)
        {
            CheckPdfA1Filters(stream);
        }
    }

    /// <summary>
    /// Whether every <c>Crypt</c> filter of a stream names the <c>Identity</c> crypt filter in its decode parameters (veraPDF rule
    /// 6.1.7.2-1 allows Crypt only so). The name is required explicitly: ISO 32000-2 §7.4.10, Table 14, defaults it to Identity, but
    /// the profile tests the decode parameters' value, so a missing one is reported (conservative).
    /// </summary>
    private bool IsIdentityCrypt(CosDictionary dictionary, IEnumerable<CosObject> filters)
    {
        CosObject parameters = Resolve(dictionary.GetValueOrDefault(FilterNames.DecodeParms));
        int index = 0;
        foreach (CosObject item in filters)
        {
            if (Resolve(item) is CosName { Value: "Crypt" })
            {
                CosObject own = parameters is CosArray array ? (index < array.Count ? Resolve(array[index]) : CosNull.Instance) : parameters;
                if (own is not CosDictionary decode || NameOf(decode, Name) != "Identity")
                {
                    return false;
                }
            }

            index++;
        }

        return true;
    }

    private void CheckContent(CosObject? contents, CosDictionary? resources)
    {
        CheckResources(resources);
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

    /// <summary>
    /// Reads a content stream's colour operators and inline images (6.2.4.3, 6.2.8-3, 6.1.10-1) and, for level U, the character codes
    /// its text-showing operators show in the fonts of <paramref name="resources"/> (6.2.11.7.2).
    /// </summary>
    private void ScanContent(CosStream stream, CosDictionary? resources)
    {
        // A stream read for the resource rules is read again when content paints it, for the color rules.
        if (Paints ? !_painted.Add(stream) : _visited.Contains(stream))
        {
            return;
        }

        if (_visited.Add(stream))
        {
            CheckStream(stream);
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

        _arena.Clear();
        _arena.Overflowed = false;
        CosDictionary? outer = _resources;
        _resources = resources;
        var reader = new ContentReader(data.Span, _arena);
        bool unicode = _conformance.NeedsUnicode();
        (PdfFont Font, string Name)? font = null;
        HashSet<byte>? shownCodes = null;
        CosDictionary? type3 = null;
        List<CosObject>? painted = null;
        int softMask = _softMask;
        while (reader.Next(out ReadOperator op))
        {
            ContentOperands operands = _arena.Operands;
            switch (op.Code)
            {
                case ContentOperatorCode.SetGlyphWidthAndBoundingBox:
                    // A d1 glyph paints in the colour of the text that shows it, and its own colour operators are ignored (ISO 32000-2
                    // §9.6.4, Table 111): they use no colour space, as veraPDF does not check them (6.2.4.3).
                    _softMask++;
                    break;
                case ContentOperatorCode.SetFont when operands.Count > 0 && operands[0].Kind == ContentOperandKind.Name:
                    string fontName = System.Text.Encoding.ASCII.GetString(operands[0].Bytes);
                    CosObject? fontObject = FindResource(resources, Font, fontName);
                    font = _document.GetFont(fontObject) is { } shown ? (shown, fontName) : null;
                    shownCodes = font?.Font is PdfSimpleFont simple ? ShownCodes(simple) : null;
                    type3 = Resolve(fontObject) is CosDictionary fontDictionary && NameOf(fontDictionary, Subtype) == "Type3" ? fontDictionary : null;
                    break;
                case ContentOperatorCode.ShowText or ContentOperatorCode.NextLineShowText or ContentOperatorCode.NextLineShowTextWithSpacing
                    when font is { } current && operands.Count > 0 && operands[operands.Count - 1].Kind == ContentOperandKind.String:
                    PaintGlyphs(type3, ref painted);
                    shownCodes?.UnionWith(operands[operands.Count - 1].Bytes.ToArray());
                    CheckCompositeGlyphs(current.Font, current.Name, operands[operands.Count - 1].Bytes);
                    if (unicode)
                    {
                        CheckUnicode(current.Font, current.Name, operands[operands.Count - 1].Bytes);
                    }

                    break;
                case ContentOperatorCode.ShowTextAdjusted when font is { } current && operands.Count > 0 && operands[0].Kind == ContentOperandKind.Array:
                    PaintGlyphs(type3, ref painted);
                    foreach (ContentOperand item in operands[0].Items)
                    {
                        if (item.Kind == ContentOperandKind.String)
                        {
                            shownCodes?.UnionWith(item.Bytes.ToArray());
                            CheckCompositeGlyphs(current.Font, current.Name, item.Bytes);
                            if (unicode)
                            {
                                CheckUnicode(current.Font, current.Name, item.Bytes);
                            }
                        }
                    }

                    break;
                case ContentOperatorCode.PaintXObject when operands.Count > 0 && operands[0].Kind == ContentOperandKind.Name:
                    PaintXObject(FindResource(resources, XObject, System.Text.Encoding.ASCII.GetString(operands[0].Bytes)), ref painted);
                    break;
                case ContentOperatorCode.SetGraphicsStateParameters when operands.Count > 0 && operands[0].Kind == ContentOperandKind.Name:
                    _ = FindResource(resources, ExtGState, System.Text.Encoding.ASCII.GetString(operands[0].Bytes));
                    break;
                case ContentOperatorCode.PaintShading when operands.Count > 0 && operands[0].Kind == ContentOperandKind.Name:
                    PaintShading(FindResource(resources, Shading, System.Text.Encoding.ASCII.GetString(operands[0].Bytes)));
                    break;
                case ContentOperatorCode.BeginMarkedContentWithProperties or ContentOperatorCode.MarkPointWithProperties
                    when operands.Count > 1 && operands[1].Kind == ContentOperandKind.Name:
                    _ = FindResource(resources, FileAndLayerNames.Properties, System.Text.Encoding.ASCII.GetString(operands[1].Bytes));
                    break;
                case ContentOperatorCode.SetFillRgb or ContentOperatorCode.SetStrokeRgb:
                    CheckDeviceSpace("DeviceRGB");
                    break;
                case ContentOperatorCode.SetFillCmyk or ContentOperatorCode.SetStrokeCmyk:
                    CheckDeviceSpace("DeviceCMYK");
                    break;
                case ContentOperatorCode.SetFillGray or ContentOperatorCode.SetStrokeGray:
                    CheckDeviceSpace("DeviceGray");
                    break;
                case ContentOperatorCode.SetFillColorSpace or ContentOperatorCode.SetStrokeColorSpace when operands.Count > 0 && operands[operands.Count - 1].Kind == ContentOperandKind.Name:
                    string spaceName = System.Text.Encoding.ASCII.GetString(operands[operands.Count - 1].Bytes);
                    if (spaceName is not ("DeviceRGB" or "DeviceCMYK" or "DeviceGray" or "Pattern"))
                    {
                        // A color space resource is a resource the content names like any other (6.2.2-2).
                        _ = FindResource(resources, ColorSpace, spaceName);
                    }

                    PaintColorSpace(spaceName);
                    break;
                case ContentOperatorCode.SetFillColorExtended or ContentOperatorCode.SetStrokeColorExtended
                    when operands.Count > 0 && operands[operands.Count - 1].Kind == ContentOperandKind.Name:
                    CosObject? pattern = FindResource(resources, Pattern, System.Text.Encoding.ASCII.GetString(operands[operands.Count - 1].Bytes));
                    if (Paints)
                    {
                        PaintPattern(pattern ?? Lookup(Pattern, System.Text.Encoding.ASCII.GetString(operands[operands.Count - 1].Bytes)), ref painted);
                    }

                    break;
                case ContentOperatorCode.SetRenderingIntent when operands.Count > 0:
                    CheckRenderingIntent(operands[^1].ToCosObject());
                    break;
                case ContentOperatorCode.Unknown when _unpainted == 0:
                    // veraPDF rule 6.2.2-1: in content that is used (not a resource nothing paints), even between BX and EX.
                    Report("6.2.2-1", $"a content stream uses the operator {System.Text.Encoding.ASCII.GetString(data.Span.Slice(op.KeywordStart, op.KeywordLength))}, which ISO 32000-1 does not define");
                    break;
                case ContentOperatorCode.BeginInlineImage when operands.Count > 0 && operands[0].ToCosObject() is CosDictionary inline:
                    CheckInlineImage(inline, op.DataLength);
                    break;
            }

            _arena.Clear();
        }

        _arena.Trim();
        _softMask = softMask;

        // The forms, tiling patterns and Type 3 glyphs the content paints are read once it is done, as they share its operand arena.
        foreach (CosObject item in painted ?? [])
        {
            switch (item)
            {
                case CosStream form:
                    CheckForm(form);
                    break;
                case CosDictionary type3Font:
                    CosDictionary? glyphResources = Dictionary(type3Font, KnownNames.Resources);
                    if (Dictionary(type3Font, CharProcs) is { } procedures)
                    {
                        foreach ((CosName _, CosObject procedure) in procedures)
                        {
                            if (Resolve(procedure) is CosStream glyph)
                            {
                                ScanContent(glyph, Dictionary(glyph.Dictionary, KnownNames.Resources) ?? glyphResources);
                            }
                        }
                    }

                    break;
            }
        }

        _resources = outer;
    }

    /// <summary>
    /// The resource named <paramref name="name"/> of the content being read, or of its page's resources when the content's own lack
    /// it. No rule is reported: <see cref="FindResource"/> reports the names a content stream lacks.
    /// </summary>
    private CosObject? Lookup(CosName category, string name)
    {
        var key = new CosName(name);
        CosObject? value = _resources is null ? null : Dictionary(_resources, category)?.GetValueOrDefault(key);
        return value is null && _pageResources is not null ? Dictionary(_pageResources, category)?.GetValueOrDefault(key) : value;
    }

    /// <summary>Queues the glyphs of a Type 3 font the content shows, read for the color rules once the content is done.</summary>
    private void PaintGlyphs(CosDictionary? type3, ref List<CosObject>? painted)
    {
        if (type3 is not null && Paints && _painted.Add(type3))
        {
            (painted ??= []).Add(type3);
        }
    }

    /// <summary>
    /// Checks the color of an XObject the content paints (6.2.4.3): an image's color space, unless it is a stencil mask painted in
    /// the fill color (ISO 32000-2 §8.9.6.2), or, once the content is done, a form's content.
    /// </summary>
    private void PaintXObject(CosObject? value, ref List<CosObject>? painted)
    {
        if (!Paints || Resolve(value) is not CosStream xobject)
        {
            return;
        }

        switch (NameOf(xobject.Dictionary, Subtype))
        {
            case "Image" when Resolve(xobject.Dictionary.GetValueOrDefault(ImageMask)) is not CosBoolean { Value: true }:
                CheckColorSpace(xobject.Dictionary.GetValueOrDefault(ColorSpace));
                break;
            case "Form" when !_painted.Contains(xobject) && painted?.Contains(xobject) != true:
                (painted ??= []).Add(xobject);
                break;
        }
    }

    /// <summary>Checks the color space of a shading the content paints with <c>sh</c> or through a shading pattern (6.2.4.3).</summary>
    private void PaintShading(CosObject? value)
    {
        if (!Paints)
        {
            return;
        }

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

    /// <summary>
    /// Checks a pattern the content paints with (6.2.4.3): a shading pattern's shading, or, once the content is done, a tiling
    /// pattern's content.
    /// </summary>
    private void PaintPattern(CosObject? value, ref List<CosObject>? painted)
    {
        switch (Resolve(value))
        {
            case CosStream tiling when Resolve(tiling.Dictionary.GetValueOrDefault(PatternType)) is CosInteger { Value: 1 }
                && !_painted.Contains(tiling) && painted?.Contains(tiling) != true:
                (painted ??= []).Add(tiling);
                break;
            case CosDictionary shadingPattern:
                PaintShading(shadingPattern.GetValueOrDefault(Shading));
                break;
        }
    }

    /// <summary>Checks the color space a <c>cs</c> or <c>CS</c> operator or an inline image names: a device family, or a <c>ColorSpace</c> resource.</summary>
    private void PaintColorSpace(string name)
    {
        if (name is "DeviceRGB" or "DeviceCMYK" or "DeviceGray")
        {
            CheckDeviceSpace(name);
        }
        else if (Paints && name != "Pattern")
        {
            CheckColorSpace(Lookup(ColorSpace, name));
        }
    }

    /// <summary>
    /// Checks that every character code of a shown string maps to Unicode by a means ISO 19005 accepts (veraPDF 6.2.11.7.2-1), and
    /// not to U+0000, U+FEFF or U+FFFE (6.2.11.7.2-2); each rule is reported once per font.
    /// </summary>
    /// <summary>
    /// The resource a content stream names, reporting veraPDF rule 6.2.2-2 when its resource dictionary has none of that name (the
    /// stream relies on resources it does not have, such as a form XObject's on its page's).
    /// </summary>
    /// <remarks>
    /// veraPDF tells the two cases apart in PDF/A-4: a name the page's resource dictionary defines is inherited (6.2.2-2, the deprecated
    /// lookup of ISO 32000-1 §7.8.3 for a form or Type 3 glyph without its own resources), any other is undefined (6.2.2-3). PDF/A-2 and
    /// -3 have only the first rule, so a name no resource dictionary defines is not reported there (veraPDF does not report it either).
    /// </remarks>
    private CosObject? FindResource(CosDictionary? resources, CosName category, string name)
    {
        var key = new CosName(name);
        CosObject? value = resources is null ? null : Dictionary(resources, category)?.GetValueOrDefault(key);
        if (value is null || Resolve(value) is CosNull)
        {
            bool inherited = _pageResources is not null && !ReferenceEquals(resources, _pageResources)
                && Dictionary(_pageResources, category)?.GetValueOrDefault(key) is { } found && Resolve(found) is not CosNull;
            if (!inherited && _conformance.Part() != 4)
            {
                // PDF/A-2 and -3 have no rule for a name no resource dictionary defines: veraPDF's 6.2.2-2 is inheritedResourceNames.
                return value;
            }

            Report(inherited || _conformance.Part() != 4 ? "6.2.2-2" : "6.2.2-3", inherited
                ? $"a content stream names the {category.Value} resource {name}, which only its page's resource dictionary has"
                : $"a content stream names the {category.Value} resource {name}, which its resource dictionary does not have");
        }

        return value;
    }

    /// <summary>
    /// Every indirect object of the file, reachable or not, as veraPDF checks them: a stream's external data (6.1.7.1-3) and filters
    /// (6.1.7.2-1); the XMP packet of any object but the catalog (a page, an image, a form XObject, a structure element), whose
    /// properties veraPDF checks against the schemas PDF/A-2 and -3 predefine (6.6.2.3.1-1), which is not verified here, so it is
    /// reported (conservative; a conversion removes it).
    /// </summary>
    private void CheckEveryObject()
    {
        foreach (CosReference reference in _document.EnumerateObjectReferences())
        {
            CosDictionary? dictionary = Resolve(reference) switch
            {
                CosStream stream => stream.Dictionary,
                CosDictionary plain => plain,
                _ => null,
            };
            if (Resolve(reference) is CosStream data)
            {
                CheckStream(data);
                if (_asRead)
                {
                    CheckStreamEnd(data, reference);
                }
            }

            if (_conformance.Part() == 1)
            {
                CheckPdfA1Limits(Resolve(reference), reference);
            }
            else
            {
                // Issue 966 upstream: every file specification with an embedded file, wherever it stands (an AF array, a structure tree's
                // PronunciationLexicon, ...), not only those of the EmbeddedFiles tree and file attachment annotations.
                AddEmbeddedFiles(Resolve(reference), reference, depth: 0);
            }

            if (dictionary is not null && !ReferenceEquals(dictionary, _document.Catalog) && dictionary.ContainsKey(Metadata))
            {
                Report("6.6.2.3.1-1", "an object other than the catalog (a page, an image, a form XObject) has its own XMP metadata, whose properties are not verified to use the schemas PDF/A predefines", reference);
            }
        }
    }

    /// <summary>
    /// The optional content configurations (ISO 32000-1 §8.11.4.3): each has a <c>Name</c> (veraPDF rule 6.9-1) unique among them
    /// (6.9-2), an <c>Order</c> that lists every optional content group (6.9-3) and no <c>AS</c> (6.9-4).
    /// </summary>
    private void CheckOptionalContent()
    {
        // PDF/A-1 forbids optional content altogether (6.1.13-1, CheckPdfA1Catalog).
        if (_conformance.Part() == 1 || Dictionary(_document.Catalog, FileAndLayerNames.OCProperties) is not { } properties)
        {
            return;
        }

        HashSet<CosObject> groups = new(ReferenceEqualityComparer.Instance);
        if (Resolve(properties.GetValueOrDefault(OCGs)) is CosArray all)
        {
            foreach (CosObject group in all)
            {
                if (Resolve(group) is CosDictionary dictionary)
                {
                    groups.Add(dictionary);
                }
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<CosObject> configurations = Resolve(properties.GetValueOrDefault(Configs)) is CosArray configs ? configs : [];
        foreach (CosObject item in configurations.Prepend(properties.GetValueOrDefault(DefaultConfiguration) ?? CosNull.Instance))
        {
            if (Resolve(item) is not CosDictionary configuration)
            {
                continue;
            }

            // PDF/A-2 and -3 want a Name that is not empty (veraPDF 6.9-1); PDF/A-4 any Name (6.10-1: Name != null).
            if (Resolve(configuration.GetValueOrDefault(Name)) is not CosString name || (name.DecodeText().Length == 0 && _conformance.Part() != 4))
            {
                ReportOptionalContent(1, "an optional content configuration has no Name");
            }
            else if (!names.Add(name.DecodeText()))
            {
                ReportOptionalContent(2, $"two optional content configurations are named {name.DecodeText()}");
            }

            if (Resolve(configuration.GetValueOrDefault(Order)) is CosArray order)
            {
                var listed = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
                CollectOrder(order, listed, new HashSet<CosObject>(ReferenceEqualityComparer.Instance));
                if (groups.Any(group => !listed.Contains(group)))
                {
                    ReportOptionalContent(3, "an optional content configuration's Order does not list every optional content group");
                }
            }

            if (configuration.ContainsKey(AS))
            {
                ReportOptionalContent(4, "an optional content configuration has an AS entry");
            }
        }
    }

    /// <summary>Reports an optional content rule: 6.9-n in PDF/A-2 and -3, 6.10-n in PDF/A-4 (which has no rule against AS).</summary>
    private void ReportOptionalContent(int test, string message)
    {
        if (_conformance.Part() != 4)
        {
            Report(string.Create(CultureInfo.InvariantCulture, $"6.9-{test}"), message);
        }
        else if (test != 4)
        {
            Report(string.Create(CultureInfo.InvariantCulture, $"6.10-{test}"), message, renumber: false);
        }
    }

    private void CollectOrder(CosArray order, HashSet<CosObject> listed, HashSet<CosObject> seen)
    {
        if (!seen.Add(order))
        {
            return;
        }

        foreach (CosObject item in order)
        {
            switch (Resolve(item))
            {
                case CosDictionary group:
                    listed.Add(group);
                    break;
                case CosArray nested:
                    CollectOrder(nested, listed, seen);
                    break;
            }
        }
    }

    private HashSet<byte> ShownCodes(PdfSimpleFont font)
    {
        if (!_shownSimple.TryGetValue(font.Dictionary, out (PdfSimpleFont Font, HashSet<byte> Codes) entry))
        {
            entry = (font, []);
            _shownSimple[font.Dictionary] = entry;
        }

        return entry.Codes;
    }

    /// <summary>
    /// For each embedded Type 1 or TrueType font, the codes the content shows: each has a glyph in the program (veraPDF rule
    /// 6.2.11.4.1-2; for a TrueType font, the glyph the mappings of ISO 32000-2 §9.6.5.4 select, without a fallback of the reader's
    /// choosing, ISO 19005-2 §6.2.11.6) whose width is the font dictionary's within one unit (6.2.11.5-1; a missing glyph draws glyph 0,
    /// whose width is compared). Each rule is reported once per font. A Type 1 font, embedded or not, never shows a code its encoding
    /// names <c>.notdef</c> (6.2.11.8-1): ISO 19005-2 §6.2.11.8 forbids any reference to the .notdef glyph from a text-showing operator,
    /// whatever the embedding. A Type 3 glyph's width is its procedure's <c>d0</c> or <c>d1</c> operand, 0 when it has neither.
    /// </summary>
    private void CheckShownGlyphs()
    {
        foreach ((PdfSimpleFont font, HashSet<byte> codes) in _shownSimple.Values)
        {
            string name = font.BaseFont ?? "(unnamed)";
            if (font.FontType is PdfFontType.Type1 or PdfFontType.MMType1 && codes.Order().Where(code => font.GetGlyphName(code) == ".notdef").ToList() is [var notdef, ..])
            {
                Report("6.2.11.8-1", string.Create(CultureInfo.InvariantCulture, $"the font {name} shows the code {notdef}, which its encoding maps to the .notdef glyph"), font.Reference);
            }

            if (font is PdfType3Font type3)
            {
                foreach (byte code in codes.Order())
                {
                    double programWidth = PdfAFontGlyphs.Type3Width(_document, type3, code);
                    if (Math.Abs(programWidth - font.GetWidth(code)) > PdfAFontGlyphs.WidthTolerance)
                    {
                        Report("6.2.11.5-1", string.Create(CultureInfo.InvariantCulture, $"the Type 3 font {name}'s width {font.GetWidth(code):0.###} for the code {code} differs from its glyph procedure's {programWidth:0.###}"), font.Reference);
                        break;
                    }
                }

                continue;
            }

            if (!font.IsEmbedded)
            {
                continue;
            }

            bool missingReported = false, widthReported = false;
            foreach (byte code in codes.Order())
            {
                if (PdfAFontGlyphs.Find(font, code) is not { } glyph)
                {
                    break;
                }

                if (glyph <= 0 && !missingReported)
                {
                    missingReported = true;
                    Report("6.2.11.4.1-2", string.Create(CultureInfo.InvariantCulture, $"the font {name} shows the code {code}, which has no glyph in its embedded program"), font.Reference);
                }

                double programWidth = PdfAFontGlyphs.ProgramWidth(font, Math.Max(glyph, 0));
                if (!widthReported && Math.Abs(programWidth - font.GetWidth(code)) > PdfAFontGlyphs.WidthTolerance)
                {
                    widthReported = true;
                    Report("6.2.11.5-1", string.Create(CultureInfo.InvariantCulture, $"the font {name}'s width {font.GetWidth(code):0.###} for the code {code} differs from its embedded program's {programWidth:0.###}"), font.Reference);
                }
            }
        }
    }

    /// <summary>
    /// The codes an embedded composite font shows: each selects a glyph of the program, never the .notdef glyph, glyph 0
    /// (veraPDF rules 6.2.11.4.1-2 and 6.2.11.8-1), whose width is the CIDFont's within one unit (6.2.11.5-1). Each rule is reported once
    /// per font. Not checked when the font's CMap is a predefined one whose mappings no font resolver supplied (the XRay.Pdf.Fonts.Cmaps
    /// package): every code then reads as CID 0, which says nothing of the glyph the file shows.
    /// </summary>
    private void CheckCompositeGlyphs(PdfFont font, string resourceName, ReadOnlySpan<byte> text)
    {
        if (font is not PdfType0Font { DescendantFont: { IsEmbedded: true, Program: { } program } descendant } composite || composite.Encoding.LacksMappings)
        {
            return;
        }

        while (!text.IsEmpty)
        {
            CidGlyph glyph = composite.ReadGlyph(text);
            if (!descendant.TryGetGlyphId(glyph.Cid, out _))
            {
                ReportUnicode(font, resourceName, "6.2.11.4.1-2", string.Create(CultureInfo.InvariantCulture, $"shows CID {glyph.Cid}, which has no glyph in its embedded program"));
            }

            if (glyph.GlyphId == 0)
            {
                ReportUnicode(font, resourceName, "6.2.11.8-1", string.Create(CultureInfo.InvariantCulture, $"shows the .notdef glyph (CID {glyph.Cid})"));
            }

            double programWidth = program.GetMetrics(glyph.GlyphId).AdvanceWidth * program.FontMatrix.A * 1000;
            if (Math.Abs(programWidth - glyph.Width) > PdfAFontGlyphs.WidthTolerance)
            {
                ReportUnicode(font, resourceName, "6.2.11.5-1", string.Create(CultureInfo.InvariantCulture, $"gives CID {glyph.Cid} the width {glyph.Width:0.###}, but its embedded program's glyph {glyph.GlyphId} has {programWidth:0.###}"));
            }

            text = text[Math.Clamp(glyph.Code.Length, 1, text.Length)..];
        }
    }

    private void CheckUnicode(PdfFont font, string resourceName, ReadOnlySpan<byte> text)
    {
        if (_conformance.Part() == 1 && IsPdfA1UnicodeExempt(font))
        {
            return;
        }

        Span<char> buffer = stackalloc char[FontUnicode.MaxLength];
        while (!text.IsEmpty)
        {
            ShownGlyph glyph = font.ReadShownGlyph(text);
            int written = font.ReadUnicode(text, buffer, out UnicodeSource source);
            if (source != UnicodeSource.ToUnicode && UnicodeMappingRules.ShowsNotdefByName(font, text))
            {
                // A reference to the .notdef glyph (6.2.11.8-1), not a glyph without Unicode.
            }
            else if (!UnicodeMappingRules.CountsAsMapped(font, text, source) || written == 0
                || (source != UnicodeSource.ToUnicode && font.Dictionary.ContainsKey(ToUnicodeKey)))
            {
                ReportUnicode(font, resourceName, "6.2.11.7.2-1", string.Create(CultureInfo.InvariantCulture, $"maps the character code {glyph.Code} to no Unicode value (no ToUnicode entry for it, and no standard encoding or glyph name gives one)"));
            }
            else if (source == UnicodeSource.ToUnicode && !HasUnicodeMappings(font))
            {
                ReportUnicode(font, resourceName, "6.2.11.7.2-1", "has a ToUnicode CMap with no bfchar or bfrange mapping (a CID CMap in its place)");
            }
            else if (buffer[..written].IndexOfAny('\0', '\uFEFF', '\uFFFE') >= 0)
            {
                ReportUnicode(font, resourceName, "6.2.11.7.2-2", string.Create(CultureInfo.InvariantCulture, $"maps the character code {glyph.Code} to U+0000, U+FEFF or U+FFFE"));
            }

            text = text[Math.Clamp(glyph.Length, 1, text.Length)..];
        }
    }

    /// <summary>Whether a font's ToUnicode CMap maps codes to text with bfchar or bfrange operators (§9.10.3), as veraPDF requires.</summary>
    private bool HasUnicodeMappings(PdfFont font)
    {
        if (!_unicodeMaps.TryGetValue(font.Dictionary, out bool mapped))
        {
            ReadOnlySpan<byte> data = Resolve(font.Dictionary.GetValueOrDefault(ToUnicodeKey)) is CosStream stream ? Decode(stream).Span : default;
            mapped = data.IndexOf("beginbfchar"u8) >= 0 || data.IndexOf("beginbfrange"u8) >= 0;
            _unicodeMaps[font.Dictionary] = mapped;
        }

        return mapped;
    }

    private ReadOnlyMemory<byte> Decode(CosStream stream)
    {
        try
        {
            return _document.DecodeStream(stream);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return default;
        }
    }

    private void ReportUnicode(PdfFont font, string resourceName, string rule, string message)
    {
        if (_unicodeReported.Add((font.Dictionary, rule)))
        {
            Report(rule, $"the font {resourceName}{(font.BaseFont is { } name ? $" ({name})" : string.Empty)} {message}", font.Reference);
        }
    }

    private void CheckInlineImage(CosDictionary inline, int dataLength)
    {
        CheckRenderingIntent(inline.GetValueOrDefault(Intent));
        CosObject? space = inline.GetValueOrDefault(CS) ?? inline.GetValueOrDefault(ColorSpace);
        if (space is CosName name)
        {
            if (name.Value is not ("DeviceRGB" or "DeviceCMYK" or "DeviceGray" or "RGB" or "CMYK" or "G"))
            {
                // An inline image's color space resource (ISO 32000-2 §8.9.7) is a resource its content names (6.2.2-2).
                _ = FindResource(_resources, ColorSpace, name.Value);
            }

            PaintColorSpace(name.Value switch
            {
                "RGB" => "DeviceRGB",
                "CMYK" => "DeviceCMYK",
                "G" => "DeviceGray",
                string other => other,
            });
        }
        else if (space is CosArray array)
        {
            CheckColorSpace(array);
        }

        if ((inline.GetValueOrDefault(I) ?? inline.GetValueOrDefault(Interpolate)) is CosBoolean { Value: true })
        {
            Report("6.2.8-3", "an inline image is interpolated");
        }

        CosObject? filter = inline.GetValueOrDefault(F) ?? inline.GetValueOrDefault(FilterNames.Filter);
        IEnumerable<CosObject> filters = filter is CosArray filterArray ? filterArray : filter is null ? [] : [filter];
        if (filters.Any(item => item is CosName { } filterName && filterName.Value is "LZW" or "LZWDecode" or "Crypt"))
        {
            Report("6.1.10-1", "an inline image is LZW- or Crypt-encoded");
        }
        else if (filters.FirstOrDefault(item => item is not CosName { } filterName || !InlineImageFilters.Contains(filterName.Value)) is { } other)
        {
            Report("6.1.10-1", $"an inline image uses the filter {(other as CosName)?.Value ?? "(not a name)"}, which an inline image may not use");
        }

        // PDF/A-4 only (veraPDF rule 6.1.9-2): the L entry PDF 2.0 adds (ISO 32000-2 §8.9.7, Table 92) is the data's length.
        if (_conformance.Part() == 4 && (inline.GetValueOrDefault(L) ?? inline.GetValueOrDefault(KnownNames.Length)) is CosInteger { Value: var declared } && declared != dataLength)
        {
            Report("6.1.9-2", string.Create(CultureInfo.InvariantCulture, $"an inline image's L entry is {declared}, but its data is {dataLength} bytes long"), renumber: false);
        }
    }

    private void CheckDeviceSpace(string name)
    {
        if (!Paints || HasDefaultSpace(name))
        {
            return;
        }

        switch (name)
        {
            case "DeviceRGB" when _outputSpace != "RGB ":
                Report("6.2.4.3-2", Uncovered("DeviceRGB"));
                break;
            case "DeviceCMYK" when _outputSpace != "CMYK":
                Report("6.2.4.3-3", Uncovered("DeviceCMYK"));
                break;
            case "DeviceGray" when _outputSpace is null:
                // Only as read: a save adds an output intent when the file has none.
                Report("6.2.4.3-4", "DeviceGray is used, and the file has no PDF/A output intent");
                break;
        }
    }

    private void CheckColorSpace(CosObject? space)
    {
        switch (Resolve(space))
        {
            case CosName name:
                CheckDeviceSpace(name.Value);
                break;
            case CosArray { Count: > 0 } array when (Paints ? _painted : _visited).Add(array):
                string family = (Resolve(array[0]) as CosName)?.Value ?? string.Empty;
                switch (family)
                {
                    case "Indexed" or "I" or "Pattern" when array.Count > 1:
                        CheckColorSpace(array[1]);
                        break;
                    case "ICCBased" when _conformance.Part() == 1:
                        CheckPdfA1IccProfile(array);
                        break;
                    case "Separation" when array.Count > 2:
                        CheckColorSpace(array[2]);
                        break;
                    case "DeviceN" when array.Count > 2:
                        CheckColorants(array);
                        CheckColorSpace(array[2]);
                        break;
                }

                break;
        }
    }

    /// <summary>
    /// A DeviceN or NChannel colour space's attributes have a <c>Colorants</c> entry for each spot colorant it names: each but the
    /// process colorants Cyan, Magenta, Yellow and Black, and None (veraPDF rule 6.2.4.4-1; ISO 32000-2 §8.6.6.5, Table 72).
    /// </summary>
    private void CheckColorants(CosArray deviceN)
    {
        if (!Paints || Resolve(deviceN[1]) is not CosArray names)
        {
            return;
        }

        CosDictionary? attributes = deviceN.Count > 4 ? Resolve(deviceN[4]) as CosDictionary : null;
        CosDictionary? colorants = attributes is null ? null : Dictionary(attributes, Colorants);
        foreach (CosObject item in names)
        {
            if (Resolve(item) is CosName { Value: not ("Cyan" or "Magenta" or "Yellow" or "Black" or "None") } spot && colorants?.ContainsKey(spot) != true)
            {
                Report("6.2.4.4-1", $"a DeviceN colour space names the spot colorant {spot.Value}, which its Colorants dictionary does not define");
                return;
            }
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
        _unpainted++;
        foreach (CosObject font in Values(resources, Font))
        {
            CheckFont(font);
        }

        foreach (CosObject xobject in Values(resources, XObject))
        {
            if (Resolve(xobject) is CosStream stream)
            {
                switch (NameOf(stream.Dictionary, Subtype))
                {
                    case "Image":
                        CheckImage(stream);
                        break;
                    case "Form":
                        CheckForm(stream);
                        break;
                    case "PS":
                        Report("6.2.9-3", "a PostScript XObject", xobject as CosReference);
                        break;
                }
            }
        }

        foreach (CosObject state in Values(resources, ExtGState))
        {
            if (Resolve(state) is CosDictionary graphicsState)
            {
                CheckGraphicsState(graphicsState, state as CosReference);
            }
        }

        foreach (CosObject space in Values(resources, ColorSpace))
        {
            CheckColorSpace(space);
        }

        foreach (CosObject pattern in Values(resources, Pattern))
        {
            CheckPattern(pattern);
        }

        foreach (CosObject shading in Values(resources, Shading))
        {
            CheckShading(shading);
        }

        _unpainted--;
        _resources = outer;
    }

    private IEnumerable<CosObject> Values(CosDictionary resources, CosName category) =>
        Resolve(resources.GetValueOrDefault(category)) is CosDictionary entries ? [.. entries.Select(entry => entry.Value)] : [];

    private void CheckFont(CosObject value)
    {
        if (Resolve(value) is not CosDictionary font || !_visited.Add(font))
        {
            return;
        }

        string? subtype = NameOf(font, Subtype);
        CheckFontDictionary(font, value, NameOf(font, BaseFont) ?? "(unnamed)");
        if (subtype == "Type3")
        {
            CheckResources(Dictionary(font, KnownNames.Resources));
            if (Dictionary(font, CharProcs) is { } procedures)
            {
                foreach ((CosName _, CosObject procedure) in procedures)
                {
                    if (Resolve(procedure) is CosStream stream)
                    {
                        // A glyph description may have resources of its own, which it uses instead of the font's (as veraPDF reads them).
                        CosDictionary? own = Dictionary(stream.Dictionary, KnownNames.Resources);
                        CheckResources(own);
                        ScanContent(stream, own ?? Dictionary(font, KnownNames.Resources));
                    }
                }
            }

            return;
        }

        CosDictionary described = font;
        if (subtype == "Type0" && Resolve(font.GetValueOrDefault(DescendantFonts)) is CosArray { Count: > 0 } descendants && Resolve(descendants[0]) is CosDictionary descendant)
        {
            described = descendant;
            CheckFontDictionary(descendant, descendants[0], NameOf(descendant, BaseFont) ?? "(unnamed)");
        }

        CosDictionary? descriptor = Dictionary(described, FontDescriptor);
        string name = NameOf(font, BaseFont) ?? "(unnamed)";
        if (!EmbeddedFontFile.IsEmbedded(_document, descriptor, out string? problem))
        {
            Report("6.2.11.4.1-1", $"the font {name} {problem}", value as CosReference);
            return;
        }

        // An embedded font's dictionaries (issue 229 upstream, the rules veraPDF finds broken in real files).
        if (NameOf(described, Subtype) == "CIDFontType2" && Resolve(described.GetValueOrDefault(CIDToGIDMap)) is not (CosStream or CosName { Value: "Identity" }))
        {
            Report("6.2.11.3.2-1", $"the CIDFont of {name} has no CIDToGIDMap stream or Identity", value as CosReference);
        }

        if (_conformance.Part() == 1)
        {
            CheckPdfA1Font(value, font, described, descriptor, name);
        }

        if (descriptor.ContainsKey(CharSet))
        {
            Report("6.2.11.4.2-1", $"the font {name}'s descriptor has a CharSet, which is not verified to list every glyph of the program", value as CosReference);
        }

        if (descriptor.ContainsKey(CIDSet))
        {
            Report("6.2.11.4.2-2", $"the font {name}'s descriptor has a CIDSet, which is not verified to list every CID of the program", value as CosReference);
        }

        if (subtype == "TrueType" && font.ContainsKey(EncodingKey)
            && (PdfFontDescriptor.ReadFlags(descriptor, _document) & PdfFontFlags.Symbolic) != 0)
        {
            Report("6.2.11.6-3", $"the symbolic TrueType font {name} has an Encoding", value as CosReference);
        }

        if (subtype == "TrueType")
        {
            CheckTrueTypeFont(font, value, descriptor, name);
        }
    }

    private void CheckImage(CosStream image, bool softMask = false)
    {
        if (!_visited.Add(image))
        {
            return;
        }

        CheckStream(image);
        CosDictionary dictionary = image.Dictionary;
        CheckRenderingIntent(Resolve(dictionary.GetValueOrDefault(Intent)));
        _transparency |= dictionary.ContainsKey(SMask) || Resolve(dictionary.GetValueOrDefault(SMaskInData)) is CosInteger { Value: > 0 };
        if (_conformance.AllowsAssociatedFiles())
        {
            AddAssociatedFiles(dictionary);
        }

        if (_conformance.Part() == 1)
        {
            CheckPdfA1Image(dictionary);
        }

        CheckImageData(image);

        if (dictionary.ContainsKey(Alternate))
        {
            Report("6.2.8-1", "an image has an Alternates entry");
        }

        if (dictionary.ContainsKey(OPI))
        {
            Report("6.2.8-2", "an image has an OPI entry");
        }

        if (Resolve(dictionary.GetValueOrDefault(Interpolate)) is CosBoolean { Value: true })
        {
            Report("6.2.8-3", "an image is interpolated");
        }

        if (!softMask)
        {
            CheckColorSpace(dictionary.GetValueOrDefault(ColorSpace));
        }

        if (Resolve(dictionary.GetValueOrDefault(SMask)) is CosStream mask)
        {
            // A soft-mask image's DeviceGray (ISO 32000-2 §11.6.5.3) gives shape or opacity, not colour: veraPDF does not check it.
            CheckImage(mask, softMask: true);
        }
    }

    private void CheckForm(CosStream form)
    {
        if (Paints ? _painted.Contains(form) : _visited.Contains(form))
        {
            return;
        }

        CosDictionary dictionary = form.Dictionary;
        if (_conformance.Part() == 1)
        {
            // PDF/A-1 forbids a form's OPI (6.2.4-2) and PostScript (6.2.5-1) in two rules, a soft mask (6.4-2) and a transparency
            // group (6.4-3).
            if (dictionary.ContainsKey(OPI))
            {
                Report("6.2.4-2", "a form XObject has an OPI entry", renumber: false);
            }

            if (NameOf(dictionary, Subtype2) == "PS" || dictionary.ContainsKey(PS))
            {
                Report("6.2.5-1", "a form XObject has a PS entry or Subtype2 PS", renumber: false);
            }

            if (dictionary.ContainsKey(SMask))
            {
                Report("6.4-2", "a form XObject has a soft mask (SMask), which PDF/A-1 forbids; X-Ray.Pdf does not flatten transparency", renumber: false);
            }

            CheckPdfA1Group(dictionary, "a form XObject", reference: null);
        }
        else if (_conformance.Part() == 4 ? dictionary.ContainsKey(OPI) : dictionary.ContainsKey(OPI) || dictionary.ContainsKey(PS) || NameOf(dictionary, Subtype2) == "PS")
        {
            // veraPDF rule 6.2.9-1 (OPI, PS, Subtype2 PS); PDF/A-4's 6.2.8.1-1 forbids only OPI.
            Report("6.2.9-1", _conformance.Part() == 4 ? "a form XObject has an OPI entry" : "a form XObject has an OPI or PS entry or Subtype2 PS");
        }

        if (dictionary.ContainsKey(Ref))
        {
            Report("6.2.9-2", "a reference XObject");
        }


        if (_conformance.AllowsAssociatedFiles())
        {
            AddAssociatedFiles(dictionary);
        }

        CosDictionary? resources = Dictionary(dictionary, KnownNames.Resources);
        CheckResources(resources);
        ScanContent(form, resources);
    }

    private void CheckGraphicsState(CosDictionary state, CosReference? reference)
    {
        if (!_visited.Add(state))
        {
            return;
        }

        _transparency |= IsTransparent(state);
        if (_conformance.Part() == 1)
        {
            CheckPdfA1GraphicsState(state, reference);
        }

        if (state.ContainsKey(TR))
        {
            Report("6.2.5-1", "a graphics state has a TR (transfer function) entry", reference);
        }

        if (state.ContainsKey(TR2) && NameOf(state, TR2) != "Default")
        {
            Report("6.2.5-2", "a graphics state has a TR2 entry other than Default", reference);
        }

        if (_conformance.Part() == 4 ? state.ContainsKey(HTO) : state.ContainsKey(HTP))
        {
            Report("6.2.5-3", _conformance.Part() == 4 ? "a graphics state has an HTO entry" : "a graphics state has an HTP entry", reference);
        }

        if (Dictionary(state, HT) is { } halftone && Resolve(halftone.GetValueOrDefault(HalftoneType)) is CosInteger { Value: not (1 or 5) })
        {
            Report("6.2.5-4", "a halftone whose type is not 1 or 5", reference);
        }

        CheckHalftone(state.GetValueOrDefault(HT), colorant: null, reference);
        CheckRenderingIntent(Resolve(state.GetValueOrDefault(RI)));

        CosObject blend = Resolve(state.GetValueOrDefault(BM));
        IEnumerable<CosObject> modes = blend is CosArray array ? array : blend is CosName ? [blend] : [];
        foreach (CosObject mode in modes)
        {
            if (Resolve(mode) is CosName name && !BlendModes.Contains(name.Value))
            {
                Report("6.2.10-1", $"the blend mode {name.Value}, which ISO 32000-1 does not define", reference);
            }
        }

        if (Dictionary(state, SMask) is { } mask && Resolve(mask.GetValueOrDefault(G)) is CosStream group)
        {
            // A soft mask's group computes shape or opacity (ISO 32000-2 §11.6.5.2): its colour is never painted, so its device colour
            // needs no output intent (6.2.4.3), as veraPDF does not check it.
            _softMask++;
            CheckForm(group);
            _softMask--;
        }
    }

    private void CheckPattern(CosObject value)
    {
        switch (Resolve(value))
        {
            case CosStream tiling when Resolve(tiling.Dictionary.GetValueOrDefault(PatternType)) is CosInteger { Value: 1 }:
                CheckForm(tiling);
                break;
            case CosDictionary shadingPattern:
                CheckShading(shadingPattern.GetValueOrDefault(Shading));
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
        if (shading is not null && _visited.Add(shading))
        {
            CheckColorSpace(shading.GetValueOrDefault(ColorSpace));
        }
    }

    /// <summary>Compares (font, rule) pairs by the font dictionary's identity.</summary>
    private sealed class UnicodeReportComparer : IEqualityComparer<(CosDictionary Font, string Rule)>
    {
        public static readonly UnicodeReportComparer Instance = new();

        public bool Equals((CosDictionary Font, string Rule) x, (CosDictionary Font, string Rule) y) =>
            ReferenceEquals(x.Font, y.Font) && string.Equals(x.Rule, y.Rule, StringComparison.Ordinal);

        public int GetHashCode((CosDictionary Font, string Rule) obj) =>
            HashCode.Combine(ReferenceEqualityComparer.Instance.GetHashCode(obj.Font), StringComparer.Ordinal.GetHashCode(obj.Rule));
    }
}
