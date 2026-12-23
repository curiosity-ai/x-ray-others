using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Filters;
using XRay.Pdf.Filters.Codecs;
using XRay.Pdf.Filters.Jpx;
using XRay.Pdf.Fonts;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Signatures.Validation;

namespace XRay.Pdf.Writing;

/// <content>
/// The PDF/A rules issue 533 upstream took from veraPDF: halftones (6.2.5-5, 6.2.5-6), image bit depths (6.2.8-4, 6.2.8-5), JPEG 2000 data
/// (6.2.8.3-1 to -5), font dictionaries (6.2.11.2-1 to -7), TrueType "cmap" subtables and encodings of embedded programs
/// (6.2.11.6-1, -2, -4), digital signatures (6.4.3-1 to -3) and whether an embedded file is PDF/A itself (6.8-5; PDF/A-4 6.9-3).
/// </content>
/// <remarks>
/// <para>
/// ISO 19005-2, -3 and -4 are not in the repository: these rules were implemented from the public veraPDF validation profiles
/// (veraPDF-validation-profiles, <c>PDF_A/PDFA-2B.xml</c> and <c>PDF_A/PDFA-4.xml</c>: each rule's object, description, test and
/// error), not checked against the ISO text. Each is reported under the profile's identifier, renumbered for PDF/A-4 as the profile
/// numbers it (6.2.7.1-4, 6.2.7.1-5, 6.2.7.3, 6.2.10.2, 6.2.10.6; PDF/A-4 has no 6.2.5-6 and no signature rules) and not reported for
/// PDF/A-1, whose profile numbers them differently.
/// </para>
/// <para>
/// A test of the profile that names a property the profile computes is read as its description says: <c>nrColorChannels</c> and
/// <c>bitDepth</c> are the JP2 Image Header box's NC and BPC (T.800 I.5.3.1), <c>nrCmaps</c> the usable subtables of the "cmap" table,
/// <c>isSymbolic</c> the descriptor's Symbolic flag, <c>isStandard</c> a Standard 14 font that is not embedded,
/// <c>differencesAreUnicodeCompliant</c> every name of <c>Differences</c> in the Adobe Glyph List, <c>doesByteRangeCoverEntireDocument</c>
/// a byte range from offset 0 to the end of a revision (just past its <c>%%EOF</c>) leaving out only the <c>Contents</c> string, and
/// <c>isValidPDFA12</c> (<c>isValidPDFA124</c>) a PDF file that claims PDF/A-1 or -2 (or -4) and breaks none of the rules X-Ray.Pdf
/// checks for that level.
/// </para>
/// </remarks>
internal sealed partial class PdfAChecker
{
    private static readonly CosName HalftoneName = new("HalftoneName");
    private static readonly CosName Intent = new("Intent");
    private static readonly CosName RI = new("RI");
    private static readonly CosName PronunciationLexicon = new("PronunciationLexicon");
    private static readonly CosName TransferFunction = new("TransferFunction");
    private static readonly CosName FirstChar = new("FirstChar");
    private static readonly CosName LastChar = new("LastChar");
    private static readonly CosName Widths = new("Widths");
    private static readonly CosName FontFile2 = new("FontFile2");
    private static readonly CosName Differences = new("Differences");
    private static readonly CosName BaseEncoding = new("BaseEncoding");
    private static readonly CosName ByteRange = new("ByteRange");

    /// <summary>How deep embedded files are validated inside embedded files (6.8-5): deeper ones are reported, not opened.</summary>
    private const int MaxEmbeddingDepth = 3;

    /// <summary>The font subtypes ISO 32000-1 §9.5 defines (veraPDF rule 6.2.11.2-2).</summary>
    private static readonly HashSet<string> FontSubtypes = ["Type1", "MMType1", "TrueType", "Type3", "Type0", "CIDFontType0", "CIDFontType2"];

    /// <summary>The <c>FontFile3</c> subtypes ISO 32000-1 Table 126 defines (veraPDF rule 6.2.11.2-7).</summary>
    private static readonly HashSet<string> FontFileSubtypes = ["Type1C", "CIDFontType0C", "OpenType"];

    /// <summary>How deep in embedded files this check is: 0 for the document itself.</summary>
    private int _embeddingDepth;

    /// <summary>Whether a save rewrites every byte of the file (not an incremental update), so no existing signature can cover it.</summary>
    private bool _rewritesFile;

    /// <summary>
    /// A halftone (ISO 32000-2 §10.6.5): no <c>HalftoneName</c> (veraPDF rule 6.2.5-5), and a <c>TransferFunction</c> only for a
    /// component of a type 5 halftone that is not a primary colorant, which must have one (6.2.5-6; <c>Default</c> is exempt). A
    /// type 5 halftone's components are checked as halftones of their colorant.
    /// </summary>
    private void CheckHalftone(CosObject? value, string? colorant, CosReference? reference)
    {
        CosDictionary? halftone = Resolve(value) switch
        {
            CosDictionary dictionary => dictionary,
            CosStream stream => stream.Dictionary,
            _ => null,
        };
        if (halftone is null || !_visited.Add(halftone))
        {
            return;
        }

        if (halftone.ContainsKey(HalftoneName))
        {
            Report("6.2.5-5", "a halftone has a HalftoneName entry", reference);
        }

        bool primary = colorant is null or "Cyan" or "Magenta" or "Yellow" or "Black";
        if (colorant != "Default" && primary == halftone.ContainsKey(TransferFunction) && _conformance.Part() != 4)
        {
            Report("6.2.5-6", primary
                ? $"a halftone for {colorant ?? "every colorant"} has a TransferFunction, which only a non-primary colorant's may have"
                : $"the halftone for the colorant {colorant} has no TransferFunction, which a non-primary colorant's must have", reference);
        }

        if (Resolve(halftone.GetValueOrDefault(HalftoneType)) is CosInteger { Value: 5 })
        {
            foreach ((CosName key, CosObject component) in halftone)
            {
                if (key != KnownNames.Type && key != HalftoneType && key != HalftoneName)
                {
                    CheckHalftone(component, key.Value, reference);
                }
            }
        }
    }

    /// <summary>
    /// An image's <c>BitsPerComponent</c>: 1, 2, 4, 8 or 16 (veraPDF rule 6.2.8-4), 1 for an image mask (6.2.8-5); and for a JPEG 2000
    /// image (its only filter <c>JPXDecode</c>), the data's boxes (6.2.8.3).
    /// </summary>
    private void CheckImageData(CosStream image)
    {
        CosDictionary dictionary = image.Dictionary;
        bool mask = Resolve(dictionary.GetValueOrDefault(ImageMask)) is CosBoolean { Value: true };
        if (Resolve(dictionary.GetValueOrDefault(BitsPerComponent)) is CosInteger { Value: var depth })
        {
            if (mask && depth != 1)
            {
                Report("6.2.8-5", string.Create(CultureInfo.InvariantCulture, $"an image mask's BitsPerComponent is {depth}, not 1"));
            }
            else if (!mask && depth is not (1 or 2 or 4 or 8 or 16))
            {
                Report("6.2.8-4", string.Create(CultureInfo.InvariantCulture, $"an image's BitsPerComponent is {depth}, not 1, 2, 4, 8 or 16"));
            }
        }

        CosObject filter = Resolve(dictionary.GetValueOrDefault(FilterNames.Filter));
        if (filter is CosName { Value: "JPXDecode" } || (filter is CosArray { Count: 1 } single && Resolve(single[0]) is CosName { Value: "JPXDecode" }))
        {
            CheckJpeg2000(image);
        }
    }

    /// <summary>
    /// The JP2 boxes of a JPEG 2000 image (veraPDF rules 6.2.8.3-1 to -5, ITU-T T.800 Annex I): 1, 3 or 4 components; without a
    /// <c>ColorSpace</c> entry, one color specification or exactly one of best fidelity (APPROX 1), whose METH is 1, 2 or 3 and whose
    /// enumerated space is not 19 (CIEJab); one bit depth from 1 to 38 for every component, so no Bits Per Component box. A raw
    /// codestream has no boxes to check.
    /// </summary>
    private void CheckJpeg2000(CosStream image)
    {
        JpxFileHeader header;
        try
        {
            header = JpxFileHeader.Read(image.EncodedData.Span, new CodecReporter(null, silent: true));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }

        if (header.Components < 0)
        {
            return;
        }

        if (header.Components is not (1 or 3 or 4))
        {
            Report("6.2.8.3-1", string.Create(CultureInfo.InvariantCulture, $"a JPEG 2000 image has {header.Components} color channels, not 1, 3 or 4"));
        }

        if (!image.Dictionary.ContainsKey(ColorSpace))
        {
            int best = header.Colors.Count(color => color.Approximation == 1);
            if (header.Colors.Count != 1 && best != 1)
            {
                Report("6.2.8.3-2", string.Create(CultureInfo.InvariantCulture, $"a JPEG 2000 image has {header.Colors.Count} color specifications, {best} of them of best fidelity (APPROX 1), and no ColorSpace entry"));
            }

            JpxColorSpecification? used = header.Colors.Count == 1 ? header.Colors[0] : header.Colors.FirstOrDefault(color => color.Approximation == 1) ?? header.Colors.FirstOrDefault();
            if (used is not null && used.Method is not (1 or 2 or 3))
            {
                Report("6.2.8.3-3", string.Create(CultureInfo.InvariantCulture, $"a JPEG 2000 image's color specification has METH {used.Method}, not 1, 2 or 3"));
            }

            if (used is { Method: 1, Enumerated: 19 })
            {
                Report("6.2.8.3-4", "a JPEG 2000 image uses the enumerated color space 19 (CIEJab)");
            }
        }

        int bitDepth = (header.BitDepth & 0x7F) + 1;
        if (header.HasBitDepthBox || header.BitDepth == 255 || bitDepth is < 1 or > 38)
        {
            Report("6.2.8.3-5", "a JPEG 2000 image's components have different bit depths (a Bits Per Component box), or a depth outside 1 to 38");
        }
    }

    /// <summary>
    /// A font dictionary's entries (veraPDF rules 6.2.11.2-1 to -7, ISO 32000-1 §9.5 to §9.9): <c>Type</c> <c>Font</c>, a
    /// <c>Subtype</c> §9.5 defines, a <c>BaseFont</c> name (but Type 3), for a simple font that is not a Standard 14 font used without
    /// embedding <c>FirstChar</c>, <c>LastChar</c> and a <c>Widths</c> array of <c>LastChar - FirstChar + 1</c> entries, and a
    /// <c>FontFile3</c> of a subtype Table 126 defines.
    /// </summary>
    private void CheckFontDictionary(CosDictionary font, CosObject value, string name)
    {
        CosReference? reference = value as CosReference;
        if (NameOf(font, KnownNames.Type) is not "Font")
        {
            Report("6.2.11.2-1", $"the font {name}'s dictionary has no Type Font", reference);
        }

        string? subtype = NameOf(font, Subtype);
        if (subtype is null || !FontSubtypes.Contains(subtype))
        {
            Report("6.2.11.2-2", $"the font {name} has the Subtype {subtype ?? "(none)"}, which ISO 32000-1 does not define", reference);
        }

        if (subtype != "Type3" && NameOf(font, BaseFont) is null)
        {
            Report("6.2.11.2-3", "a font has no BaseFont name", reference);
        }

        CosDictionary? descriptor = Dictionary(font, FontDescriptor);
        if (subtype is "Type1" or "MMType1" or "TrueType" or "Type3")
        {
            bool standard = subtype is "Type1" && IsStandard14Name(NameOf(font, BaseFont))
                && (descriptor is null || !EmbeddedFontFile.IsEmbedded(_document, descriptor, out _));
            if (!standard)
            {
                CosInteger? first = Resolve(font.GetValueOrDefault(FirstChar)) as CosInteger;
                CosInteger? last = Resolve(font.GetValueOrDefault(LastChar)) as CosInteger;
                if (first is null)
                {
                    Report("6.2.11.2-4", $"the font {name} has no FirstChar", reference);
                }

                if (last is null)
                {
                    Report("6.2.11.2-5", $"the font {name} has no LastChar", reference);
                }

                CosArray? widths = Resolve(font.GetValueOrDefault(Widths)) as CosArray;
                if (widths is null || first is null || last is null || widths.Count != last.Value - first.Value + 1)
                {
                    Report("6.2.11.2-6", widths is null
                        ? $"the font {name} has no Widths array"
                        : string.Create(CultureInfo.InvariantCulture, $"the font {name}'s Widths array has {widths.Count} entries, not LastChar - FirstChar + 1"), reference);
                }
            }
        }

        if (descriptor is not null && Resolve(descriptor.GetValueOrDefault(FontFile3)) is CosStream program
            && NameOf(program.Dictionary, Subtype) is { } format && !FontFileSubtypes.Contains(format))
        {
            Report("6.2.11.2-7", $"the font {name}'s FontFile3 has the Subtype {format}, not Type1C, CIDFontType0C or OpenType", reference);
        }
    }

    private static bool IsStandard14Name(string? name) =>
        name is not null && Enum.GetValues<Standard14Font>().Any(font => Standard14Data.PostScriptName(font) == name);

    /// <summary>
    /// An embedded simple TrueType font (veraPDF rules 6.2.11.6-1, -2 and -4): a non-symbolic font's encoding is MacRomanEncoding or
    /// WinAnsiEncoding, whose <c>Differences</c> name only glyphs of the Adobe Glyph List; its program has a "cmap" subtable the
    /// encoding can use, and a symbolic font's program one subtable or a (3, 0) one. PDF/A-4 (6.2.10.6) asks a non-symbolic program
    /// for a (3, 1) or (1, 0) subtable and a symbolic one for a (3, 0) or (1, 0) subtable.
    /// </summary>
    private void CheckTrueTypeFont(CosDictionary font, CosObject value, CosDictionary descriptor, string name)
    {
        CosReference? reference = value as CosReference;
        bool symbolic = (PdfFontDescriptor.ReadFlags(descriptor, _document) & PdfFontFlags.Symbolic) != 0;
        if (!symbolic)
        {
            CosObject encoding = Resolve(font.GetValueOrDefault(EncodingKey));
            string? encodingName = encoding switch
            {
                CosName named => named.Value,
                CosDictionary dictionary => NameOf(dictionary, BaseEncoding),
                _ => null,
            };
            // veraPDF's glyph list has a .notdef entry, so a Differences naming .notdef passes.
            bool unicode = encoding is not CosDictionary withDifferences || Resolve(withDifferences.GetValueOrDefault(Differences)) is not CosArray differences
                || differences.All(item => Resolve(item) is not CosName glyph || glyph.Value == ".notdef"
                    || AdobeGlyphList.TryGetUnicode(glyph.Value, zapfDingbats: false, out _));
            if (encodingName is not ("MacRomanEncoding" or "WinAnsiEncoding") || !unicode)
            {
                Report("6.2.11.6-2", encodingName is "MacRomanEncoding" or "WinAnsiEncoding"
                    ? $"the non-symbolic TrueType font {name}'s Differences name a glyph the Adobe Glyph List does not"
                    : $"the non-symbolic TrueType font {name}'s encoding is {encodingName ?? "not given"}, not MacRomanEncoding or WinAnsiEncoding", reference);
            }
        }

        if (Resolve(descriptor.GetValueOrDefault(FontFile2)) is not CosStream || _document.GetFont(value)?.Program is not { } program)
        {
            return;
        }

        IReadOnlyList<FontCharacterMap> maps = program.CharacterMaps;
        bool Has(int platform, int encoding) => maps.Any(map => map.PlatformId == platform && map.EncodingId == encoding);
        bool part4 = _conformance.Part() == 4;
        if (!symbolic && !(part4 ? Has(3, 1) || Has(1, 0) : Has(3, 0) ? maps.Count > 1 : maps.Count > 0))
        {
            Report("6.2.11.6-1", part4
                ? $"the embedded program of the non-symbolic TrueType font {name} has no (3, 1) or (1, 0) \"cmap\" subtable"
                : $"the embedded program of the non-symbolic TrueType font {name} has no \"cmap\" subtable but (3, 0)", reference);
        }
        else if (symbolic && !(part4 ? Has(3, 0) || Has(1, 0) : maps.Count == 1 || Has(3, 0)))
        {
            Report("6.2.11.6-4", part4
                ? $"the embedded program of the symbolic TrueType font {name} has no (3, 0) or (1, 0) \"cmap\" subtable"
                : string.Create(CultureInfo.InvariantCulture, $"the embedded program of the symbolic TrueType font {name} has {maps.Count} \"cmap\" subtables and no (3, 0) one"), reference);
        }
    }

    /// <summary>
    /// The digital signatures of the form's signature fields (veraPDF rules 6.4.3-1 to -3): each byte range runs from the start of the
    /// file to the end of a revision, leaving out only the signature's <c>Contents</c> string (a full save rewrites the file, so no
    /// earlier signature covers it), and <c>Contents</c> is a CMS signed-data object with one signer whose certificate it holds.
    /// </summary>
    private void CheckSignatures()
    {
        if (_conformance.Part() is 1 or 4 || _document.AcroForm is not { } form)
        {
            return;
        }

        foreach (PdfSignatureField field in form.TerminalFields.OfType<PdfSignatureField>())
        {
            if (field.SignatureDictionary is not { } signature)
            {
                continue;
            }

            if (_rewritesFile)
            {
                Report("6.4.3-1", $"the signature of the field {field.FullyQualifiedName} cannot cover the file a full save rewrites (save as an incremental update)");
            }
            else if (!CoversRevision(signature))
            {
                Report("6.4.3-1", $"the byte range of the signature of the field {field.FullyQualifiedName} does not cover a whole revision of the file but the signature's Contents");
            }

            if (Resolve(signature.GetValueOrDefault(KnownNames.Contents)) is not CosString contents || !CmsSignature.TryDecode(contents.Bytes.ToArray(), out CmsSignature cms, out _))
            {
                Report("6.4.3-2", $"the Contents of the signature of the field {field.FullyQualifiedName} is not a CMS (PKCS #7) signed-data object, so holds no signer's certificate");
                Report("6.4.3-3", $"the Contents of the signature of the field {field.FullyQualifiedName} is not a CMS (PKCS #7) signed-data object, so has no single signer");
                continue;
            }

            if (cms.SignerCount != 1)
            {
                Report("6.4.3-3", string.Create(CultureInfo.InvariantCulture, $"the signature of the field {field.FullyQualifiedName} has {cms.SignerCount} signers, not one"));
            }

            X509Certificate2[] certificates = SignatureValidator.LoadCertificates(cms.Certificates);
            try
            {
                if (SignatureValidator.FindSigner(cms, certificates) is null)
                {
                    Report("6.4.3-2", $"the signature of the field {field.FullyQualifiedName} does not hold its signer's certificate");
                }
            }
            finally
            {
                foreach (X509Certificate2 certificate in certificates)
                {
                    certificate.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Whether a signature's <c>ByteRange</c> is <c>[0 b c d]</c> with a hexadecimal string from offset <c>b</c> to <c>c</c> of the
    /// bytes the document was read from, and <c>c + d</c> the end of one of its revisions (with or without the end-of-line marker
    /// after <c>%%EOF</c>, ISO 32000-2 §7.5.5).
    /// </summary>
    private bool CoversRevision(CosDictionary signature)
    {
        if (Resolve(signature.GetValueOrDefault(ByteRange)) is not CosArray { Count: 4 } range
            || range.Select(item => Resolve(item) is CosInteger { Value: >= 0 } integer ? integer.Value : -1).ToArray() is not [0, var gapStart, var gapEnd, var tail]
            || gapStart < 0 || gapEnd <= gapStart + 1 || tail < 0 || gapEnd > long.MaxValue - tail)
        {
            return false;
        }

        long end = gapEnd + tail;
        if (end > _document.SourceLength || ByteAt(gapStart) != '<' || ByteAt(gapEnd - 1) != '>')
        {
            return false;
        }

        Span<byte> marker = stackalloc byte[7];
        foreach (PdfRevision revision in _document.Revisions)
        {
            if (revision.Length == end)
            {
                return true;
            }

            // The revision's length includes the end-of-line marker after %%EOF; a range may stop before it.
            int read = _document.ReadSource(Math.Max(0, revision.Length - marker.Length), marker);
            ReadOnlySpan<byte> before = marker[..read];
            int eol = before.EndsWith("\r\n"u8) ? 2 : before.EndsWith("\n"u8) || before.EndsWith("\r"u8) ? 1 : 0;
            if (eol > 0 && revision.Length - eol == end && before[..^eol].EndsWith("%%EOF"u8))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The byte at <paramref name="offset"/> of the bytes the document was read from, or -1 past their end.</summary>
    private int ByteAt(long offset)
    {
        Span<byte> value = stackalloc byte[1];
        return _document.ReadSource(offset, value) == 1 ? value[0] : -1;
    }

    /// <summary>
    /// Whether an embedded file is PDF/A itself, as PDF/A-2 asks of every embedded file (veraPDF rule 6.8-5: PDF/A-1 or -2) and
    /// PDF/A-4 of every one but a PDF/A-4f file's (6.9-3: PDF/A-1, -2 or -4): a PDF file whose XMP identification claims one of those
    /// levels and that breaks none of the rules X-Ray.Pdf checks for it. Embedded files are validated so up to
    /// <see cref="MaxEmbeddingDepth"/> files deep.
    /// </summary>
    /// <param name="specification">The file specification.</param>
    /// <param name="parts">The parts the file may claim.</param>
    /// <param name="problem">Why it is not, when it is not.</param>
    private bool IsPdfA(CosDictionary specification, int[] parts, out string problem)
    {
        problem = string.Empty;
        if (Dictionary(specification, FileAndLayerNames.EF) is not { } streams)
        {
            return true;
        }

        foreach ((CosName _, CosObject value) in streams)
        {
            if (Resolve(value) is not CosStream stream)
            {
                continue;
            }

            if (_embeddingDepth >= MaxEmbeddingDepth)
            {
                problem = "is embedded too deep in embedded files to be verified";
                return false;
            }

            try
            {
                ReadOnlyMemory<byte> data = _document.DecodeStream(stream);
                if (!data.Span.StartsWith("%PDF-"u8))
                {
                    problem = "is not a PDF file";
                    return false;
                }

                using PdfDocument embedded = PdfDocument.Open(data);
                if (!PdfARules.TryGetClaimed(embedded.Metadata?.Packet, out PdfAConformance? claimed, out string? claim) || claimed is not { } level || !parts.Contains(level.Part()))
                {
                    problem = claim is null ? "does not claim PDF/A in its XMP metadata" : $"claims {claim}";
                    return false;
                }

                List<PdfAViolation> violations = Validate(embedded, level, _embeddingDepth + 1);
                if (violations.Count > 0)
                {
                    problem = $"claims {claim} but breaks veraPDF rule {violations[0].Rule} ({violations[0].Message})";
                    return false;
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                problem = "cannot be read as a PDF file";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// veraPDF rule 6.2.6-1 (PDF/A-1 6.2.9-1, PDF/A-4 6.2.4.6-1): a rendering intent, given by the <c>ri</c> operator, an extended
    /// graphics state's <c>RI</c> or an image's <c>Intent</c>, is one of the four ISO 32000-1 Table 70 defines.
    /// </summary>
    private void CheckRenderingIntent(CosObject? value)
    {
        if (value is CosName { Value: not ("RelativeColorimetric" or "AbsoluteColorimetric" or "Perceptual" or "Saturation") } name)
        {
            Report("6.2.6-1", $"a rendering intent is {name.Value}, which is not one of the four ISO 32000-1 Table 70 defines");
        }
    }
}
