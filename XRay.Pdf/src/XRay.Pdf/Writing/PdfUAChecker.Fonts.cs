using System.Globalization;
using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <content>
/// The font checks issue 527 upstream adds: a composite font's character collections and CMaps, a Type 2 CIDFont's <c>CIDToGIDMap</c>, a
/// symbolic TrueType font's <c>Encoding</c>, and, for each glyph the content shows, the width the font dictionary gives it and the
/// .notdef glyph.
/// </content>
/// <remarks>
/// <para>ISO 14289-1 §7.21.3.1, §7.21.3.2, §7.21.3.3, §7.21.5, §7.21.6 and §7.21.8.</para>
/// <para>ISO 14289-2 §8.4.5.3.1, §8.4.5.3.2, §8.4.5.4, §8.4.5.6, §8.4.5.7 and §8.4.5.9.</para>
/// <para>Well-Tagged PDF 1.0 §8.4.5.3.1, §8.4.5.3.2, §8.4.5.4, §8.4.5.6, §8.4.5.7 and §8.4.5.9.</para>
/// </remarks>
internal sealed partial class PdfUAChecker
{
    private static readonly CosName CharSet = new("CharSet");
    private static readonly CosName CidSet = new("CIDSet");
    private static readonly CosName CidSystemInfoKey = new("CIDSystemInfo");
    private static readonly CosName CidToGidMap = new("CIDToGIDMap");
    private static readonly CosName UseCMap = new("UseCMap");
    private static readonly CosName WMode = new("WMode");

    private readonly HashSet<(CosDictionary Font, int Code)> _shownCodes = new(ShownCodeComparer.Instance);
    private readonly HashSet<(CosDictionary Font, int Rule)> _glyphRules = new(ShownCodeComparer.Instance);

    /// <summary>
    /// The dictionaries of an embedded font: a Type 2 CIDFont has a <c>CIDToGIDMap</c> that is a stream or <c>Identity</c>
    /// (ISO 14289-1 §7.21.3.2, veraPDF rule 7.21.3.2-1, Matterhorn 31-004 and 31-005; ISO 14289-2 §8.4.5.3.2), and a symbolic
    /// TrueType font has no <c>Encoding</c> (§7.21.6, rule 7.21.6-3, Matterhorn 31-024; §8.4.5.7).
    /// </summary>
    private void CheckEmbeddedFontDictionaries(CosDictionary font, CosDictionary described, CosDictionary descriptor, string? subtype, CosObject value)
    {
        string name = NameOf(font, BaseFont) ?? "(unnamed)";
        if (NameOf(described, Subtype) == "CIDFontType2")
        {
            CosObject map = Resolve(described.GetValueOrDefault(CidToGidMap));
            if (map is not (CosStream or CosName { Value: "Identity" }))
            {
                Report("7.21.3.2-1", $"the Type 2 CIDFont of {name} has no CIDToGIDMap that is a stream or Identity", value as CosReference, map is CosNull ? "31-005" : "31-004");
            }
        }

        if (subtype == "TrueType" && font.ContainsKey(EncodingKey) && Resolve(descriptor.GetValueOrDefault(FlagsKey)) is CosInteger { Value: var flags } && (flags & 4) != 0)
        {
            Report("7.21.6-3", $"the symbolic TrueType font {name} has an Encoding entry", value as CosReference);
        }

        if (_part == 1)
        {
            CheckSubsetLists(descriptor, subtype, name, value);
        }
    }

    /// <summary>
    /// The lists a subset's font descriptor may carry (ISO 14289-1 §7.21.4.2; ISO 32000-1 §9.8, Table 122 and Table 124): a Type 1
    /// font's <c>CharSet</c> names every glyph of the program and no other (veraPDF rule 7.21.4.2-1, Matterhorn 31-012 and 31-013),
    /// and a CIDFont's <c>CIDSet</c> has a bit for every CID of the program and no other (7.21.4.2-2, Matterhorn 31-014 and
    /// 31-015). The <c>.notdef</c> glyph and CID 0 are not compared. ISO 14289-2 has no such requirement.
    /// </summary>
    private void CheckSubsetLists(CosDictionary descriptor, string? subtype, string name, CosObject value)
    {
        var reference = value as CosReference;
        if (subtype is "Type1" or "MMType1" && Resolve(descriptor.GetValueOrDefault(CharSet)) is CosString charSet
            && _document.GetFont(value) is PdfSimpleFont { Program: { } program })
        {
            var present = new HashSet<string>(StringComparer.Ordinal);
            for (int glyph = 0; glyph < program.GlyphCount; glyph++)
            {
                if (program.GetGlyphName(glyph) is not { } glyphName)
                {
                    return;
                }

                present.Add(glyphName);
            }

            HashSet<string> listed = [.. System.Text.Encoding.Latin1.GetString(charSet.Bytes).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            present.Remove(".notdef");
            listed.Remove(".notdef");
            if (present.Except(listed).Order(StringComparer.Ordinal).FirstOrDefault() is { } unlisted)
            {
                Report("7.21.4.2-1", $"the CharSet of the font {name} does not list /{unlisted}, a glyph of its embedded program", reference, "31-012");
            }
            else if (listed.Except(present).Order(StringComparer.Ordinal).FirstOrDefault() is { } absent)
            {
                Report("7.21.4.2-1", $"the CharSet of the font {name} lists /{absent}, which its embedded program does not have", reference, "31-013");
            }
        }
        else if (subtype == "Type0" && Resolve(descriptor.GetValueOrDefault(CidSet)) is CosStream cidSet
            && _document.GetFont(value) is PdfType0Font { DescendantFont: { } descendant } && PdfA1CidSets.Compute(descendant) is { } held)
        {
            ReadOnlySpan<byte> listed;
            try
            {
                listed = _document.DecodeStream(cidSet).Span;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return;
            }

            for (int cid = 1; cid < Math.Max(listed.Length, held.Length) * 8; cid++)
            {
                bool isListed = cid / 8 < listed.Length && (listed[cid / 8] & (0x80 >> (cid % 8))) != 0;
                bool isHeld = cid / 8 < held.Length && (held[cid / 8] & (0x80 >> (cid % 8))) != 0;
                if (isListed != isHeld)
                {
                    Report(
                        "7.21.4.2-2",
                        string.Create(CultureInfo.InvariantCulture, $"the CIDSet of the font {name} {(isHeld ? "does not list" : "lists")} CID {cid}, which its embedded program {(isHeld ? "has" : "does not have")}"),
                        reference,
                        isHeld ? "31-014" : "31-015");
                    return;
                }
            }
        }
    }

    /// <summary>
    /// A composite font's CMap (ISO 32000-2 §9.7.5), unless it is <c>Identity-H</c> or <c>Identity-V</c>: it is a predefined CMap or
    /// an embedded one (ISO 14289-1 §7.21.3.3, veraPDF rule 7.21.3.3-1, Matterhorn 31-006), an embedded one's <c>WMode</c> is the
    /// one in its stream (7.21.3.3-2, Matterhorn 31-007) and the CMap it uses, if any, is a predefined one (7.21.3.3-3, Matterhorn
    /// 31-008); and the Registry and Ordering of its character collection are the CIDFont's (§7.21.3.1, rule 7.21.3.1-1,
    /// Matterhorn 31-001 and 31-002). ISO 14289-2 §8.4.5.3.1 and §8.4.5.4 ask the same. The Supplement is not compared
    /// (Matterhorn 31-003): the clause asks for the CIDFont's to be no less than the CMap's, and veraPDF and its test files
    /// expect the opposite, so neither is reported.
    /// </summary>
    private void CheckCompositeFont(CosDictionary font, CosDictionary? descendant, CosObject value)
    {
        string name = NameOf(font, BaseFont) ?? "(unnamed)";
        var reference = value as CosReference;
        CidSystemInfo? collection;
        switch (Resolve(font.GetValueOrDefault(EncodingKey)))
        {
            case CosName { Value: "Identity-H" or "Identity-V" }:
                return;
            case CosName predefined:
                if (!PredefinedCMapTable.Contains(predefined.Value))
                {
                    Report("7.21.3.3-1", $"the CMap {predefined.Value} of the font {name} is neither a predefined CMap nor embedded", reference);
                    return;
                }

                collection = PredefinedCMapTable.CreateFallback(predefined.Value)?.SystemInfo;
                break;
            case CosStream embedded:
                CMapFile file;
                try
                {
                    file = CMapParser.Parse(_document.DecodeStream(embedded).Span, new CMapContext());
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return;
                }

                long declared = Resolve(embedded.Dictionary.GetValueOrDefault(WMode)) is CosInteger mode ? mode.Value : 0;
                if (declared != (file.WMode ?? 0))
                {
                    Report("7.21.3.3-2", string.Create(CultureInfo.InvariantCulture, $"the embedded CMap of the font {name} has WMode {declared} in its dictionary and {file.WMode ?? 0} in its stream"), reference);
                }

                string? used = Resolve(embedded.Dictionary.GetValueOrDefault(UseCMap)) switch
                {
                    CosName usedName => usedName.Value,
                    CosStream => null,
                    _ => file.UseCMapName,
                };
                if (Resolve(embedded.Dictionary.GetValueOrDefault(UseCMap)) is CosStream
                    || (used is not null && used is not ("Identity-H" or "Identity-V") && !PredefinedCMapTable.Contains(used)))
                {
                    Report("7.21.3.3-3", $"the embedded CMap of the font {name} uses another CMap{(used is null ? string.Empty : $" ({used})")} that is not a predefined one", reference);
                }

                collection = PdfCidFont.ReadSystemInfo(_document, Resolve(embedded.Dictionary.GetValueOrDefault(CidSystemInfoKey))) ?? file.SystemInfo;
                break;
            default:
                return;
        }

        if (collection is null || descendant is null || PdfCidFont.ReadSystemInfo(_document, Resolve(descendant.GetValueOrDefault(CidSystemInfoKey))) is not { } fontCollection)
        {
            return;
        }

        if (!string.Equals(collection.Registry, fontCollection.Registry, StringComparison.Ordinal))
        {
            Report("7.21.3.1-1", $"the CMap of the font {name} has the Registry '{collection.Registry}' and its CIDFont '{fontCollection.Registry}'", reference, "31-001");
        }
        else if (!string.Equals(collection.Ordering, fontCollection.Ordering, StringComparison.Ordinal))
        {
            Report("7.21.3.1-1", $"the CMap of the font {name} has the Ordering '{collection.Ordering}' and its CIDFont '{fontCollection.Ordering}'", reference, "31-002");
        }
    }

    /// <summary>
    /// Each glyph a text-showing operator shows: its width in the font dictionary is the embedded program's, within a thousandth of
    /// text space times <see cref="PdfAFontGlyphs.WidthTolerance"/> (ISO 14289-1 §7.21.5, veraPDF rule 7.21.5-1, Matterhorn 31-016;
    /// ISO 14289-2 §8.4.5.6), and it is not the .notdef glyph (§7.21.8, rule 7.21.8-1, Matterhorn 31-030; §8.4.5.9). Each rule is
    /// reported once per font. A code the program has no glyph for draws glyph 0, whose width is compared, and a Type 3 glyph's
    /// width is its procedure's <c>d0</c> or <c>d1</c> operand, as <see cref="PdfAChecker"/> compares them. Not checked: a composite
    /// font whose predefined CMap has no mappings loaded.
    /// </summary>
    private void CheckShownGlyphs(PdfFont font, string resourceName, ReadOnlySpan<byte> text)
    {
        if (font is PdfType0Font composite)
        {
            if (composite.DescendantFont is not { IsEmbedded: true, Program: { } program } || composite.Encoding.LacksMappings)
            {
                return;
            }

            while (!text.IsEmpty)
            {
                CidGlyph glyph = composite.ReadGlyph(text);
                if (_shownCodes.Add((font.Dictionary, glyph.Cid)))
                {
                    if (glyph.GlyphId == 0)
                    {
                        ReportGlyph(font, resourceName, "7.21.8-1", string.Create(CultureInfo.InvariantCulture, $"shows the .notdef glyph (CID {glyph.Cid})"));
                    }

                    double programWidth = program.GetMetrics(glyph.GlyphId).AdvanceWidth * program.FontMatrix.A * 1000;
                    if (Math.Abs(programWidth - glyph.Width) > PdfAFontGlyphs.WidthTolerance)
                    {
                        ReportGlyph(font, resourceName, "7.21.5-1", string.Create(CultureInfo.InvariantCulture, $"gives CID {glyph.Cid} the width {glyph.Width:0.###}, but its embedded program's glyph {glyph.GlyphId} has {programWidth:0.###}"));
                    }
                }

                text = text[Math.Clamp(glyph.Code.Length, 1, text.Length)..];
            }

            return;
        }

        if (font is not PdfSimpleFont simple)
        {
            return;
        }

        foreach (byte code in text)
        {
            if (!_shownCodes.Add((font.Dictionary, code)))
            {
                continue;
            }

            if (font.FontType is PdfFontType.Type1 or PdfFontType.MMType1 && simple.GetGlyphName(code) == ".notdef")
            {
                ReportGlyph(font, resourceName, "7.21.8-1", string.Create(CultureInfo.InvariantCulture, $"shows the code {code}, which its encoding maps to the .notdef glyph"));
            }

            double? programWidth = font is PdfType3Font type3 ? PdfAFontGlyphs.Type3Width(_document, type3, code)
                : font.IsEmbedded && PdfAFontGlyphs.Find(simple, code) is { } glyphId ? PdfAFontGlyphs.ProgramWidth(simple, Math.Max(glyphId, 0))
                : null;
            if (programWidth is { } width && Math.Abs(width - simple.GetWidth(code)) > PdfAFontGlyphs.WidthTolerance)
            {
                ReportGlyph(font, resourceName, "7.21.5-1", string.Create(CultureInfo.InvariantCulture, $"gives the code {code} the width {simple.GetWidth(code):0.###}, but its {(font is PdfType3Font ? "glyph procedure" : "embedded program")} has {width:0.###}"));
            }
        }
    }

    private void ReportGlyph(PdfFont font, string resourceName, string rule, string message)
    {
        if (_glyphRules.Add((font.Dictionary, rule == "7.21.8-1" ? 0 : 1)))
        {
            Report(rule, $"the font {resourceName}{(font.BaseFont is { } name ? $" ({name})" : string.Empty)} {message}", font.Reference);
        }
    }

    /// <summary>Compares a font dictionary by identity with a code, CID or rule number.</summary>
    private sealed class ShownCodeComparer : IEqualityComparer<(CosDictionary Font, int Code)>
    {
        public static readonly ShownCodeComparer Instance = new();

        public bool Equals((CosDictionary Font, int Code) x, (CosDictionary Font, int Code) y) => ReferenceEquals(x.Font, y.Font) && x.Code == y.Code;

        public int GetHashCode((CosDictionary Font, int Code) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Font), obj.Code);
    }
}
