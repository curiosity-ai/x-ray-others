using System.Globalization;
using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <content>
/// PDF/A-1 (ISO 19005-1:2005, issue 672 upstream), as veraPDF's PDF/A-1B and PDF/A-1A validation profiles check it. ISO 19005-1 is not in the
/// repository: rules are cited by veraPDF's identifiers and checked against "PDF/A in a Nutshell"; ISO clause citations come with the
/// purchase of the standard. PDF/A-1 numbers its rules differently from PDF/A-2: the checks the parts share are reported
/// under the PDF/A-1 profile's identifiers (<see cref="PdfA1Rules"/>), and those PDF/A-1 does not have are not reported. PDF/A-1 adds
/// the PDF 1.4 base's limits: no transparency (6.4-1 to 6.4-6), no optional content (6.1.13-1), no embedded files (6.1.11-1,
/// 6.1.11-2), no JPEG 2000 or other filter PDF 1.4 does not define (clause 6.1.10), images of at most 8 bits per component
/// (6.2.4-4, 6.2.4-5), ICC profiles below version 3 (6.2.2-1, 6.2.3.2-1), a <c>CIDSet</c> for every CIDFont subset and a
/// <c>CharSet</c> for every Type 1 subset (6.3.5-2, 6.3.5-3), non-symbolic TrueType fonts encoded by MacRomanEncoding or
/// WinAnsiEncoding without <c>Differences</c> (6.3.7-1), no <c>OpenType</c> font files (6.3.2-7), annotations of the PDF 1.4 types
/// other than FileAttachment, Sound and Movie (6.5.2-1) with a <c>CA</c> of 1 (6.5.3-1) and colours only under an RGB output intent
/// (6.5.3-3), and an uncompressed metadata stream (6.7.2-2).
/// </content>
/// <remarks>
/// veraPDF PDF/A-1B rules 6.1.4-3, 6.1.10-1, 6.1.10-2, 6.1.11-1, 6.1.11-2, 6.1.13-1, 6.2.2-1, 6.2.3.2-1, 6.2.4-4, 6.2.4-5,
/// 6.3.2-7, 6.3.5-2, 6.3.5-3, 6.3.7-1, 6.4-1 to 6.4-6, 6.5.2-1, 6.5.3-1, 6.5.3-3, 6.6.2-1, 6.7.2-2 and 6.9-2; "PDF/A in a
/// Nutshell" (PDF Association), PDF/A-1.
/// </remarks>
internal sealed partial class PdfAChecker
{
    private static readonly CosName C = new("C");
    private static readonly CosName IC = new("IC");
    private static readonly CosName BitsPerComponent = new("BitsPerComponent");
    private static readonly CosName FontFile3 = new("FontFile3");

    private const string PdfAExtensionNamespace = "http://www.aiim.org/pdfa/ns/extension/";
    private const string PdfASchemaNamespace = "http://www.aiim.org/pdfa/ns/schema#";

    /// <summary>
    /// The namespaces of the schemas XMP 2004 predefines, and those of the PDF/A identification and extension schemas, whose
    /// properties PDF/A-1 accepts without an extension schema (veraPDF PDF/A-1 rule 6.7.9-2; checked by namespace, not by property).
    /// </summary>
    private static readonly HashSet<string> Xmp2004Namespaces =
    [
        XmpNamespaces.DublinCore, XmpNamespaces.Xmp, XmpNamespaces.XmpMediaManagement, XmpNamespaces.Pdf, XmpNamespaces.PdfAIdentification,
        "http://ns.adobe.com/xap/1.0/rights/", "http://ns.adobe.com/xap/1.0/bj/", "http://ns.adobe.com/xap/1.0/t/pg/",
        "http://ns.adobe.com/photoshop/1.0/", "http://ns.adobe.com/tiff/1.0/", "http://ns.adobe.com/exif/1.0/", "http://ns.adobe.com/exif/1.0/aux/",
        "http://ns.adobe.com/camera-raw-settings/1.0/", PdfAExtensionNamespace,
    ];

    /// <summary>The annotation types PDF/A-1 allows: those PDF 1.4 defines but FileAttachment, Sound and Movie (veraPDF rule 6.5.2-1).</summary>
    private static readonly HashSet<string> PdfA1AnnotationTypes =
    [
        "Text", "Link", "FreeText", "Line", "Square", "Circle", "Highlight", "Underline", "Squiggly", "StrikeOut", "Stamp", "Ink", "Popup",
        "Widget", "PrinterMark", "TrapNet",
    ];

    /// <summary>The action types PDF/A-1 allows (veraPDF rule 6.6.1-1): those of PDF/A-2 but GoToE, which PDF 1.4 does not define.</summary>
    private static readonly HashSet<string> PdfA1ActionTypes = ["GoTo", "GoToR", "Thread", "URI", "Named", "SubmitForm"];

    /// <summary>
    /// The PDF/A-1 profile's identifier for each PDF/A-2 rule this checker reports, where the two differ; <see langword="null"/> where
    /// PDF/A-1 has no such rule, because PDF 1.4 does not have the feature or the PDF/A-1 profile does not check it.
    /// </summary>
    /// <remarks>
    /// veraPDF PDF/A-1 profile §6.1.2, §6.1.3, §6.1.4, §6.1.7, §6.1.10, §6.1.11, §6.1.12, §6.1.13, §6.2.2, §6.2.3, §6.2.4, §6.2.5,
    /// §6.2.6, §6.2.7, §6.2.8, §6.2.9, §6.3.2, §6.3.3, §6.3.4, §6.3.5, §6.3.6, §6.3.7, §6.3.8, §6.4, §6.5.2, §6.5.3, §6.6.1, §6.6.2, §6.7.2,
    /// §6.7.5, §6.7.9, §6.7.11, §6.8 and §6.9 (the clause numbers of ISO 19005-1, which is not in the repository: issue 828 upstream).
    /// </remarks>
    private static readonly Dictionary<string, string?> PdfA1Rules = new(StringComparer.Ordinal)
    {
        ["6.1.7.1-1"] = "6.1.7-1",
        ["6.1.7.1-2"] = "6.1.7-2",
        ["6.1.7.1-3"] = "6.1.7-3",
        ["6.1.7.2-1"] = "6.1.10-1",
        ["6.1.10-1"] = "6.1.10-2",
        ["6.2.2-2"] = null,
        ["6.2.3-1"] = "6.2.2-1",
        ["6.2.3-2"] = "6.2.2-2",
        ["6.2.3-3"] = null,
        ["6.2.4.3-2"] = "6.2.3.3-1",
        ["6.2.4.3-3"] = "6.2.3.3-2",
        ["6.2.4.3-4"] = "6.2.3.3-3",
        ["6.2.5-1"] = "6.2.8-1",
        ["6.2.5-2"] = "6.2.8-2",
        ["6.2.5-3"] = null,
        ["6.2.5-4"] = null,

        // Issue 533 upstream's rules are checked for PDF/A-2 to -4 only; PDF/A-1's profile numbers its own (left to veraPDF, NotCheckedPart1).
        ["6.2.2-1"] = null,
        ["6.2.5-5"] = null,
        ["6.2.6-1"] = "6.2.9-1",
        ["6.2.5-6"] = null,
        ["6.2.8-4"] = null,
        ["6.2.8-5"] = null,
        ["6.2.8.3-1"] = null,
        ["6.2.8.3-2"] = null,
        ["6.2.8.3-3"] = null,
        ["6.2.8.3-4"] = null,
        ["6.2.8.3-5"] = null,
        ["6.2.11.2-1"] = null,
        ["6.2.11.2-2"] = null,
        ["6.2.11.2-3"] = null,
        ["6.2.11.2-4"] = null,
        ["6.2.11.2-5"] = null,
        ["6.2.11.2-6"] = null,
        ["6.2.11.2-7"] = null,
        ["6.2.11.6-1"] = null,
        ["6.2.11.6-2"] = null,
        ["6.2.11.6-4"] = null,
        ["6.8-2"] = null,
        ["6.2.8-1"] = "6.2.4-1",
        ["6.2.8-2"] = "6.2.4-2",
        ["6.2.8-3"] = "6.2.4-3",
        ["6.2.9-1"] = "6.2.5-1",
        ["6.2.9-2"] = "6.2.6-1",
        ["6.2.9-3"] = "6.2.7-1",
        ["6.2.10-1"] = null,
        ["6.2.10-2"] = null,
        ["6.2.11.3.2-1"] = "6.3.3.2-1",
        ["6.2.11.4.1-1"] = "6.3.4-1",
        ["6.2.11.4.1-2"] = "6.3.5-1",
        ["6.2.11.4.2-1"] = null,
        ["6.2.11.4.2-2"] = null,
        ["6.2.11.5-1"] = "6.3.6-1",
        ["6.2.11.6-3"] = "6.3.7-2",
        ["6.2.11.7.2-1"] = "6.3.8-1",
        ["6.2.11.7.2-2"] = "6.3.8-1",
        ["6.2.11.7.3-1"] = null,
        ["6.2.11.8-1"] = null,
        ["6.3.1-1"] = "6.5.2-1",
        ["6.3.2-1"] = "6.5.3-2",
        ["6.3.2-2"] = "6.5.3-2",
        ["6.3.3-1"] = null,
        ["6.3.3-2"] = "6.5.3-4",
        ["6.3.3-3"] = "6.5.3-5",
        ["6.4.1-1"] = "6.6.1-3",
        ["6.4.1-2"] = "6.6.2-2",
        ["6.4.1-3"] = "6.9-1",
        ["6.4.2-1"] = null,
        ["6.4.2-2"] = null,
        ["6.5.1-1"] = "6.6.1-1",
        ["6.5.1-2"] = "6.6.1-2",
        ["6.5.2-1"] = "6.6.2-3",
        ["6.5.2-2"] = null,
        ["6.6.2.1-1"] = "6.7.2-1",
        ["6.6.2.1-2"] = "6.7.5-1",
        ["6.6.2.1-3"] = "6.7.5-2",
        ["6.6.2.1-4"] = "6.7.9-1",
        ["6.6.2.3.1-1"] = null,
        ["6.6.4-1"] = "6.7.11-1",
        ["6.6.4-2"] = "6.7.11-2",
        ["6.6.4-3"] = "6.7.11-3",
        ["6.7.2.2-1"] = "6.8.2.2-1",
        ["6.7.3.3-1"] = "6.8.3.3-1",
        ["6.7.3.4-1"] = "6.8.3.4-1",
        ["6.7.3.4-2"] = "6.8.3.4-2",
        ["6.7.3.4-3"] = null,
        ["6.7.4-1"] = "6.8.4-1",
        ["6.8-5"] = "6.1.11-2",
        ["6.9-1"] = null,
        ["6.9-2"] = null,
        ["6.9-3"] = null,
        ["6.9-4"] = null,
        ["6.10-1"] = null,
        ["6.10-2"] = null,
        ["6.11-1"] = null,
    };

    /// <summary>Renumbers a PDF/A-2 rule for PDF/A-1 (<see cref="PdfA1Rules"/>): the PDF/A-1 identifier, or <see langword="null"/> for none.</summary>
    internal static string? PdfA1Rule(string rule) => PdfA1Rules.TryGetValue(rule, out string? renumbered) ? renumbered : rule;

    /// <summary>The catalog's PDF/A-1 rules: no optional content (6.1.13-1).</summary>
    private void CheckPdfA1Catalog()
    {
        if (_document.Catalog.ContainsKey(FileAndLayerNames.OCProperties))
        {
            Report("6.1.13-1", "the catalog has optional content (OCProperties), which PDF/A-1 forbids; X-Ray.Pdf does not remove it", renumber: false);
        }

        CheckPdfA1MetadataSchemas();
    }

    /// <summary>
    /// The XMP properties of the catalog's packet, which a save keeps: each in a schema XMP 2004 predefines, the PDF/A identification
    /// or extension schemas, or one an extension schema of the packet describes (veraPDF PDF/A-1 rule 6.7.9-2). A property PDF/A-1
    /// does not know is reported; <see cref="PdfDocument.ConvertToPdfA"/> rewrites the packet without it.
    /// </summary>
    private void CheckPdfA1MetadataSchemas()
    {
        if (_document.Metadata?.Packet is not { } packet)
        {
            return;
        }

        var described = new HashSet<string>(StringComparer.Ordinal);
        if (packet.GetProperty(PdfAExtensionNamespace, "schemas") is { } schemas)
        {
            foreach (XmpProperty schema in schemas.Items)
            {
                if (schema.GetField(PdfASchemaNamespace, "namespaceURI")?.Value is { } namespaceName)
                {
                    described.Add(namespaceName);
                }
            }
        }

        foreach (string namespaceName in packet.Properties.Select(property => property.NamespaceName).Distinct(StringComparer.Ordinal))
        {
            if (!Xmp2004Namespaces.Contains(namespaceName) && !described.Contains(namespaceName))
            {
                Report("6.7.9-2", $"the XMP metadata has properties of the namespace {namespaceName}, which neither XMP 2004 predefines nor an extension schema of the packet describes; convert the document (ConvertToPdfA) to rewrite the packet", _document.Catalog.GetValueOrDefault(Metadata) as CosReference, renumber: false);
            }
        }
    }

    /// <summary>
    /// The implementation limits of PDF 1.4 an object's values keep to (veraPDF PDF/A-1 rules 6.1.12-1 to 6.1.12-6): integers of 32
    /// bits, reals of absolute value at most 32767, strings of at most 65535 bytes, names of at most 127 bytes, arrays of at most 8191
    /// elements and dictionaries of at most 4095 entries. Content stream operands are not read.
    /// </summary>
    private void CheckPdfA1Limits(CosObject value, CosReference reference)
    {
        var pending = new Stack<CosObject>([value]);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case CosInteger { Value: > int.MaxValue or < int.MinValue } integer:
                    Report("6.1.12-1", string.Create(CultureInfo.InvariantCulture, $"an integer, {integer.Value}, is beyond the 32 bits PDF 1.4 allows"), reference, renumber: false);
                    break;
                case CosReal { Value: > 32767 or < -32767 } real:
                    Report("6.1.12-2", string.Create(CultureInfo.InvariantCulture, $"a real number, {real.Value}, is beyond the 32767 PDF 1.4 allows"), reference, renumber: false);
                    break;
                case CosString { Bytes.Length: > 65535 }:
                    Report("6.1.12-3", "a string is longer than the 65535 bytes PDF 1.4 allows", reference, renumber: false);
                    break;
                case CosName { Bytes.Length: > 127 }:
                    Report("6.1.12-4", "a name is longer than the 127 bytes PDF 1.4 allows", reference, renumber: false);
                    break;
                case CosArray array:
                    if (array.Count > 8191)
                    {
                        Report("6.1.12-5", "an array has more than the 8191 elements PDF 1.4 allows", reference, renumber: false);
                    }

                    foreach (CosObject item in array)
                    {
                        pending.Push(item);
                    }

                    break;
                case CosDictionary dictionary:
                    if (dictionary.Count > 4095)
                    {
                        Report("6.1.12-6", "a dictionary has more than the 4095 entries PDF 1.4 allows", reference, renumber: false);
                    }

                    foreach ((CosName key, CosObject item) in dictionary)
                    {
                        pending.Push(key);
                        pending.Push(item);
                    }

                    break;
                case CosStream stream:
                    pending.Push(stream.Dictionary);
                    break;
            }
        }
    }

    /// <summary>
    /// A page's or a form XObject's transparency group (6.4-3) and an XObject's soft mask (6.4-2), which PDF/A-1 forbids: transparency
    /// is not flattened.
    /// </summary>
    private void CheckPdfA1Group(CosDictionary owner, string ownerName, CosReference? reference)
    {
        if (Dictionary(owner, Group) is { } group && NameOf(group, S) == "Transparency")
        {
            Report("6.4-3", $"{ownerName} has a transparency group (Group S Transparency), which PDF/A-1 forbids; X-Ray.Pdf does not flatten transparency", reference, renumber: false);
        }
    }

    /// <summary>An image's PDF/A-1 rules: no soft mask (6.4-2), 1, 2, 4 or 8 bits per component (6.2.4-4) and 1 for a mask (6.2.4-5).</summary>
    private void CheckPdfA1Image(CosDictionary image)
    {
        if (image.ContainsKey(SMask))
        {
            Report("6.4-2", "an image has a soft mask (SMask), which PDF/A-1 forbids; X-Ray.Pdf does not flatten transparency", renumber: false);
        }

        if (Resolve(image.GetValueOrDefault(BitsPerComponent)) is CosInteger { Value: long bits })
        {
            if (Resolve(image.GetValueOrDefault(ImageMask)) is CosBoolean { Value: true })
            {
                if (bits != 1)
                {
                    Report("6.2.4-5", string.Create(CultureInfo.InvariantCulture, $"an image mask has {bits} bits per component, not 1"), renumber: false);
                }
            }
            else if (bits is not (1 or 2 or 4 or 8))
            {
                Report("6.2.4-4", string.Create(CultureInfo.InvariantCulture, $"an image has {bits} bits per component; PDF/A-1, based on PDF 1.4, allows 1, 2, 4 or 8"), renumber: false);
            }
        }
    }

    /// <summary>
    /// A graphics state's PDF/A-1 rules: a soft mask only <c>None</c> (6.4-1), the blend mode Normal or Compatible (6.4-4), the
    /// constant alphas 1 (6.4-5, 6.4-6).
    /// </summary>
    private void CheckPdfA1GraphicsState(CosDictionary state, CosReference? reference)
    {
        if (state.ContainsKey(SMask) && NameOf(state, SMask) != "None")
        {
            Report("6.4-1", "a graphics state has a soft mask (SMask other than None), which PDF/A-1 forbids; X-Ray.Pdf does not flatten transparency", reference, renumber: false);
        }

        CosObject blend = Resolve(state.GetValueOrDefault(BM));
        IEnumerable<CosObject> modes = blend is CosArray array ? array : blend is CosName ? [blend] : [];
        foreach (CosObject mode in modes)
        {
            if (Resolve(mode) is CosName { Value: not ("Normal" or "Compatible") } name)
            {
                Report("6.4-4", $"a graphics state has the blend mode {name.Value}, which PDF/A-1 forbids (only Normal or Compatible)", reference, renumber: false);
            }
        }

        if (Number(state.GetValueOrDefault(StrokeAlpha) ?? CosNull.Instance) is { } stroke && Math.Abs(stroke - 1) > 0.000001)
        {
            Report("6.4-5", string.Create(CultureInfo.InvariantCulture, $"a graphics state has a stroking alpha (CA) of {stroke}, which PDF/A-1 forbids (only 1)"), reference, renumber: false);
        }

        if (Number(state.GetValueOrDefault(FillAlpha) ?? CosNull.Instance) is { } fill && Math.Abs(fill - 1) > 0.000001)
        {
            Report("6.4-6", string.Create(CultureInfo.InvariantCulture, $"a graphics state has a fill alpha (ca) of {fill}, which PDF/A-1 forbids (only 1)"), reference, renumber: false);
        }
    }

    /// <summary>
    /// An annotation's PDF/A-1 rules: an embedded file (6.1.11-1), a <c>CA</c> of 1 (6.5.3-1), colours only under an RGB output intent
    /// (6.5.3-3), a widget's appearance (6.9-2) and no additional actions on it (6.6.2-1), flags on a popup too (6.5.3-2).
    /// </summary>
    private void CheckPdfA1Annotation(CosDictionary annotation, string subtype, CosReference? reference)
    {
        if (Dictionary(annotation, FS) is { } file && Dictionary(file, FileAndLayerNames.EF) is not null)
        {
            Report("6.1.11-1", $"a {subtype} annotation embeds a file, which PDF/A-1 forbids", reference, renumber: false);
        }

        if (Number(annotation.GetValueOrDefault(StrokeAlpha) ?? CosNull.Instance) is { } alpha && alpha != 1)
        {
            Report("6.5.3-1", string.Create(CultureInfo.InvariantCulture, $"a {subtype} annotation has an opacity (CA) of {alpha}, which PDF/A-1 forbids (only 1)"), reference, renumber: false);
        }

        if ((annotation.ContainsKey(C) || annotation.ContainsKey(IC)) && _outputSpace != "RGB ")
        {
            Report("6.5.3-3", $"a {subtype} annotation has a colour (C or IC), which PDF/A-1 allows only under an RGB output intent", reference, renumber: false);
        }

        if (subtype == "Popup" && !annotation.ContainsKey(F))
        {
            Report("6.5.3-2", "a Popup annotation has no F (flags) entry", reference, renumber: false);
        }

        if (subtype == "Widget")
        {
            if (!annotation.ContainsKey(AP))
            {
                Report("6.9-2", "a widget annotation has no appearance dictionary", reference, renumber: false);
            }

            if (annotation.ContainsKey(AA))
            {
                Report("6.6.2-1", "a widget annotation has an AA (additional actions) entry", reference, renumber: false);
            }
        }
    }

    /// <summary>
    /// A stream's filter PDF 1.4 does not define (clause 6.1.10): JPXDecode. LZWDecode and the filters ISO 32000-1 Table 6 does not
    /// list are reported under 6.1.10-1 by the shared check.
    /// </summary>
    private void CheckPdfA1Filters(CosStream stream)
    {
        CosObject filter = Resolve(stream.Dictionary.GetValueOrDefault(FilterNames.Filter));
        IEnumerable<CosObject> filters = filter is CosArray array ? array : [filter];
        if (filters.FirstOrDefault(item => Resolve(item) is CosName { Value: "JPXDecode" }) is not null)
        {
            Report("6.1.10-1", "a stream is JPXDecode-encoded (JPEG 2000, PDF 1.5), which PDF/A-1, based on PDF 1.4, forbids", renumber: false);
        }
    }

    /// <summary>
    /// A font's PDF/A-1 rules: a Type 1 subset's <c>CharSet</c> (6.3.5-2, its completeness not verified), a CIDFont subset's
    /// <c>CIDSet</c> listing exactly the CIDs of the program (6.3.5-3; a save writes it, so it is checked only as read or when the
    /// program cannot be read), a non-symbolic TrueType font's encoding (6.3.7-1) and a <c>FontFile3</c> subtype PDF 1.4 defines
    /// (6.3.2-7).
    /// </summary>
    private void CheckPdfA1Font(CosObject value, CosDictionary font, CosDictionary described, CosDictionary descriptor, string name)
    {
        string? subtype = NameOf(font, Subtype);
        if (Dictionary(descriptor, FontFile3) is { } program && NameOf(program, Subtype) is { } programType && programType is not ("Type1C" or "CIDFontType0C"))
        {
            Report("6.3.2-7", $"the font {name}'s program is a FontFile3 of subtype {programType}; PDF 1.4 defines only Type1C and CIDFontType0C", value as CosReference, renumber: false);
        }

        string? fontName = NameOf(described, BaseFont);
        bool subset = fontName is { Length: > 7 } && fontName[6] == '+' && fontName.AsSpan(0, 6).IndexOfAnyExceptInRange('A', 'Z') < 0;
        if (subset && subtype is "Type1" or "MMType1" && !descriptor.ContainsKey(CharSet))
        {
            Report("6.3.5-2", $"the Type 1 font subset {name}'s descriptor has no CharSet listing its glyphs", value as CosReference, renumber: false);
        }

        if (subset && subtype == "Type0")
        {
            CheckPdfA1CidSet(value, descriptor, name);
        }

        if (subtype == "Type0" && Resolve(font.GetValueOrDefault(EncodingKey)) is CosName { Value: not ("Identity-H" or "Identity-V") } cmap)
        {
            Report("6.3.3.3-1", $"the font {name} uses the predefined CMap {cmap.Value}, which PDF/A-1 wants embedded (only Identity-H and Identity-V may be named)", value as CosReference, renumber: false);
        }

        if (subtype == "TrueType" && (PdfFontDescriptor.ReadFlags(descriptor, _document) & PdfFontFlags.Symbolic) == 0)
        {
            CosObject encoding = Resolve(font.GetValueOrDefault(EncodingKey));
            string? encodingName = encoding switch
            {
                CosName named => named.Value,
                CosDictionary dictionary when !dictionary.ContainsKey(FontNames.Differences) => NameOf(dictionary, FontNames.BaseEncoding),
                _ => null,
            };
            if (encodingName is not ("MacRomanEncoding" or "WinAnsiEncoding"))
            {
                Report("6.3.7-1", $"the non-symbolic TrueType font {name} is not encoded by MacRomanEncoding or WinAnsiEncoding without Differences", value as CosReference, renumber: false);
            }
        }
    }

    private void CheckPdfA1CidSet(CosObject value, CosDictionary descriptor, string name)
    {
        byte[]? expected = _document.GetFont(value) is PdfType0Font { DescendantFont: { } cidFont } ? PdfA1CidSets.Compute(cidFont) : null;
        if (expected is null)
        {
            Report("6.3.5-3", $"the CIDFont subset {name}'s program cannot be read, so the CIDs it holds (CIDSet) are not known", value as CosReference, renumber: false);
            return;
        }

        if (!_asRead)
        {
            // A PDF/A-1 save writes the CIDSet of every CIDFont subset whose program it reads (PdfDocument.WriteFontSubsetCidSets).
            return;
        }

        if (Resolve(descriptor.GetValueOrDefault(CIDSet)) is not CosStream stream)
        {
            Report("6.3.5-3", $"the CIDFont subset {name}'s descriptor has no CIDSet listing the CIDs of its program", value as CosReference, renumber: false);
        }
        else if (!PdfA1CidSets.ListsOnly(_document.DecodeStream(stream).Span, expected))
        {
            Report("6.3.5-3", $"the CIDFont subset {name}'s CIDSet lists a CID its program does not hold", value as CosReference, renumber: false);
        }
    }

    /// <summary>
    /// Whether a language identifier is one the level accepts: for PDF/A-1, RFC 1766's, letters only in each subtag (veraPDF PDF/A-1A
    /// rule 6.8.4-1); for the other parts, a BCP 47 tag.
    /// </summary>
    private bool IsLanguage(string language) => _conformance.Part() == 1 ? Rfc1766Language().IsMatch(language) : TaggedPdfChecks.IsLanguageTag(language);

    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-zA-Z]{1,8}(-[a-zA-Z]{1,8})*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Rfc1766Language();

    /// <summary>
    /// Whether a font needs no Unicode mapping of its own at PDF/A-1 level A (veraPDF PDF/A-1A rule 6.3.8-1): its encoding is
    /// MacRomanEncoding, MacExpertEncoding or WinAnsiEncoding (named, or the base of its encoding dictionary); or it is a Type 0 font
    /// whose CIDFont uses the Adobe-GB1, Adobe-CNS1, Adobe-Japan1 or Adobe-Korea1 collection. veraPDF does not exempt a Type 0 font over
    /// Identity-H or Identity-V with the Identity ordering, which its rule's description names; a Type 1 font whose glyph names are all
    /// of the Adobe standard Latin or Symbol sets is checked glyph by glyph, as for PDF/A-2.
    /// </summary>
    private bool IsPdfA1UnicodeExempt(PdfFont font)
    {
        CosDictionary dictionary = font.Dictionary;
        CosObject encoding = Resolve(dictionary.GetValueOrDefault(EncodingKey));
        string? encodingName = encoding switch
        {
            CosName named => named.Value,
            CosDictionary differences => NameOf(differences, FontNames.BaseEncoding),
            _ => null,
        };
        if (encodingName is "MacRomanEncoding" or "MacExpertEncoding" or "WinAnsiEncoding")
        {
            return true;
        }

        return font is PdfType0Font { DescendantFont.SystemInfo: { Registry: "Adobe", Ordering: "GB1" or "CNS1" or "Japan1" or "Korea1" } };
    }

    /// <summary>An ICCBased colour space's profile below version 3, as PDF/A-1 requires (veraPDF rule 6.2.3.2-1).</summary>
    private void CheckPdfA1IccProfile(CosArray space)
    {
        if (space.Count > 1 && Resolve(space[1]) is CosStream profile && IccVersion(profile) is >= 3 and var version)
        {
            Report("6.2.3.2-1", string.Create(CultureInfo.InvariantCulture, $"an ICCBased colour space's profile is ICC version {version}; PDF/A-1 allows profiles below version 3"), space[1] as CosReference, renumber: false);
        }
    }

    /// <summary>The major version of an ICC profile stream (its header's byte 8), or <see langword="null"/> when it cannot be read.</summary>
    private int? IccVersion(CosStream profile)
    {
        try
        {
            ReadOnlySpan<byte> data = _document.DecodeStream(profile).Span;
            return data.Length > 8 ? data[8] : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }
}
