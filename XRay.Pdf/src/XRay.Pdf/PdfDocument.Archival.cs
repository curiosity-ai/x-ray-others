using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>
/// PDF/A output: a save with <see cref="PdfSaveOptions.PdfAConformance"/> checks the document against the
/// conformance level, then adds what the level requires. ISO 19005-2, ISO 19005-3 and ISO 19005-4, cited by veraPDF
/// validation-profile rule identifiers (open decision 12).
/// </content>
public sealed partial class PdfDocument
{
    private static readonly PdfVersion PdfA2Version = new(1, 7);
    private static readonly CosName OutputIntentType = new("OutputIntent");
    private static readonly CosName PdfAOutputIntent = new("GTS_PDFA1");
    private static readonly CosName OutputIntentSubtypeKey = new("S");
    private static readonly CosName OutputConditionIdentifierKey = new("OutputConditionIdentifier");
    private static readonly CosName RegistryNameKey = new("RegistryName");
    private static readonly CosName OutputIntentInfoKey = new("Info");
    private static readonly CosName DestOutputProfileKey = new("DestOutputProfile");
    private static readonly CosName OutputIntentsCatalogKey = new("OutputIntents");
    private static readonly CosName PieceInfoKey = new("PieceInfo");
    private static readonly CosName ModDateKey = new("ModDate");

    /// <summary>
    /// The check step of a PDF/A save, on the document as it is: reports every rule the save cannot meet as a
    /// <c>PdfANonConformant</c> warning, which strict mode throws before anything is written or changed.
    /// </summary>
    /// <returns>Whether the save writes the conformance: a level is asked for and every rule checked here can be met.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first rule the document cannot meet.</exception>
    private bool CheckArchivalSave(PdfSaveOptions options)
    {
        if (options.PdfAConformance == PdfAConformance.None)
        {
            return false;
        }

        IReadOnlyList<PdfAViolation> violations = PdfAChecker.Check(this, options);
        foreach (PdfAViolation violation in violations)
        {
            ReportNonConformance(options, violation);
        }

        return violations.Count == 0;
    }

    /// <summary>
    /// Checks the version the save needs against the one the part is based on (veraPDF rule 6.1.2-1): PDF 1.4 for PDF/A-1, PDF 1.7
    /// for PDF/A-2 and PDF/A-3, PDF 2.0 for PDF/A-4. A feature the save writes that needs a later version cannot conform; nothing is
    /// rewritten into an older equivalent. PDF/A-3's associated files are not among them (see <see cref="AddArchivalFeatures"/>).
    /// PDF/A-1 names the rule of veraPDF's PDF/A-1 profile that forbids the feature where there is one
    /// (<see cref="PdfA1VersionRule"/>).
    /// </summary>
    /// <returns>Whether the save still writes the conformance.</returns>
    /// <exception cref="DiagnosticException">In strict mode, when a feature needs a version later than the part's.</exception>
    private bool CheckArchivalVersion(PdfSaveOptions options, VersionedSave planned)
    {
        PdfVersion based = options.PdfAConformance.BaseVersion();
        IEnumerable<VersionedFeature> later = planned.Features.Where(feature => feature.MinimumVersion > based).Distinct();
        bool conformant = true;
        foreach (VersionedFeature feature in later)
        {
            ReportNonConformance(options, new PdfAViolation(options.PdfAConformance.Part() == 1 ? PdfA1VersionRule(feature) : "6.1.2-1", string.Create(CultureInfo.InvariantCulture, $"{feature} needs PDF {feature.MinimumVersion}; PDF/A-{options.PdfAConformance.Part()} is based on PDF {based}"), null));
            conformant = false;
        }

        return conformant;
    }

    /// <summary>
    /// The rule of veraPDF's PDF/A-1 profile a feature later than PDF 1.4 breaks: cross-reference and object streams (6.1.4-3),
    /// optional content (6.1.13-1), 16-bit images (6.2.4-4), JPEG 2000 (the filters of clause 6.1.10); any other feature breaks the
    /// PDF 1.4 base (6.1.2-1). ISO 19005-1 clause citations come with the purchase of the standard.
    /// </summary>
    private static string PdfA1VersionRule(VersionedFeature feature) =>
        feature == VersionedFeatures.CrossReferenceStream || feature == VersionedFeatures.ObjectStreams ? "6.1.4-3"
        : feature == VersionedFeatures.OptionalContent || feature == VersionedFeatures.VisibilityExpression ? "6.1.13-1"
        : feature == VersionedFeatures.SixteenBitImages ? "6.2.4-4"
        : feature == VersionedFeatures.JpxCompression ? "6.1.10-1"
        : "6.1.2-1";

    private void ReportNonConformance(PdfSaveOptions options, PdfAViolation violation) =>
        _diagnostics.Report(
            SavingDiagnostics.PdfANonConformant,
            DiagnosticSeverity.Warning,
            PdfAChecker.IsVeraPdfRule(violation.Rule)
                ? options.PdfAConformance.Part() == 1
                    ? $"The file cannot conform to {options.PdfAConformance.Describe()}: {violation.Message} (veraPDF rule {violation.Rule}, clause {violation.Rule[..violation.Rule.LastIndexOf('-')]} of veraPDF's PDF/A-1 profile)."
                    : $"The file cannot conform to {options.PdfAConformance.Describe()}: {violation.Message} (veraPDF rule {violation.Rule}, ISO 19005-{options.PdfAConformance.Part()} clause {violation.Rule[..violation.Rule.LastIndexOf('-')]})."
                : $"The file cannot conform to {options.PdfAConformance.Describe()}: {violation.Message} (rule {violation.Rule}, a level A check X-Ray.Pdf makes beyond veraPDF's profile, {violation.Rule[..violation.Rule.LastIndexOf('-')]}).",
            objectReference: violation.Reference);

    /// <summary>
    /// Records that a lenient save does not claim the conformance it could not meet, and, when the document already claimed a PDF/A
    /// level (<paramref name="staleClaim"/>), that the save removes that claim.
    /// </summary>
    private void ReportNotIdentified(PdfSaveOptions options, string? staleClaim) =>
        _diagnostics.Report(
            SavingDiagnostics.PdfANotIdentified,
            DiagnosticSeverity.Information,
            staleClaim is null
                ? $"The file is saved without the {options.PdfAConformance.Describe()} identification, output intent or other PDF/A changes: the document cannot conform (see the PdfANonConformant diagnostics)."
                : $"The file is saved without the {options.PdfAConformance.Describe()} identification, output intent or other PDF/A changes: the document cannot conform (see the PdfANonConformant diagnostics). The document's existing {staleClaim} identification is removed from its XMP packet (pdfaid properties and any extension schema describing pdfaid), so the saved file makes no PDF/A claim.");

    /// <summary>
    /// The PDF/A level the document's XMP packet claims, such as <c>PDF/A-2b</c>, or <c>pdfaid</c> when the identification names no
    /// part; <see langword="null"/> when the packet has no property in the PDF/A identification schema (ISO 19005-2, veraPDF rules
    /// 6.6.4-1 to 6.6.4-3).
    /// </summary>
    private string? DescribePdfAIdentification()
    {
        if (Metadata?.Packet is not { } packet || !packet.Properties.Any(property => property.NamespaceName == XmpNamespaces.PdfAIdentification))
        {
            return null;
        }

        return packet.PdfAPart is { } part
            ? string.Create(CultureInfo.InvariantCulture, $"PDF/A-{part}{packet.PdfAConformance?.ToLowerInvariant()}")
            : "pdfaid";
    }

    /// <summary>
    /// Whether the catalog's metadata stream may hold a PDF/A identification, without parsing the XMP packet: every save that asks for
    /// no PDF/A level asks, so a document without the <c>pdfaid</c> namespace URI in its UTF-8 packet costs no parse (an unfiltered stream, the usual case,
    /// is not copied either).
    /// A packet that starts like UTF-16 or UTF-32 may still hold it and is parsed. A missing or invalid entry holds none.
    /// </summary>
    private bool MetadataMayClaimPdfA()
    {
        Catalog.TryGetValue(MetadataKey, out CosObject? entry);
        if (Resolve(entry) is not CosStream stream)
        {
            return false;
        }

        ReadOnlySpan<byte> data = _streams.Decode(stream).Span;
        return data.IndexOf("http://www.aiim.org/pdfa/ns/id/"u8) >= 0
            || (data.Length >= 2 && (data[0] == 0 || data[1] == 0 || (data[0] == 0xFE && data[1] == 0xFF) || (data[0] == 0xFF && data[1] == 0xFE)));
    }

    /// <summary>
    /// Records that a save asking for no PDF/A level writes a file whose XMP packet still claims one: the save checks no
    /// PDF/A rule, so the edits may have broken the claim. The file is written as it is; the message names the level claimed and the
    /// option that keeps it checked. Information, so strict mode does not refuse a save the caller made no conformance request for.
    /// </summary>
    private void ReportPdfAClaimNotChecked()
    {
        if (!MetadataMayClaimPdfA() || DescribePdfAIdentification() is not { } claim)
        {
            return;
        }

        string option = Metadata?.Packet is { PdfAPart: { } part } packet
            && Enum.TryParse(string.Create(CultureInfo.InvariantCulture, $"PdfA{part}{packet.PdfAConformance?.ToLowerInvariant()}"), out PdfAConformance level)
            && level != PdfAConformance.None
                ? $"WithPdfAConformance(PdfAConformance.{level})"
                : "WithPdfAConformance(...)";
        _diagnostics.Report(
            SavingDiagnostics.PdfAClaimNotChecked,
            DiagnosticSeverity.Information,
            $"The file keeps the document's {claim} identification, but the save asks for no PDF/A level, so the PDF/A rules were not checked and the edits may have broken the claim. Save with {option} to keep the claim checked, or check the saved file with ValidatePdfA.");
    }

    /// <summary>
    /// The change step of a lenient PDF/A save that does not identify the file: takes the PDF/A identification out of the
    /// XMP packet, every property of the <c>pdfaid</c> schema (<c>part</c>, <c>conformance</c>, <c>amd</c>, <c>corr</c>, <c>rev</c>;
    /// ISO 19005-2, veraPDF rules 6.6.4-1 to 6.6.4-3; ISO 19005-4 rules 6.7.3-2 to 6.7.3-5), and each <c>pdfaExtension:schemas</c>
    /// entry whose <c>pdfaSchema:namespaceURI</c> is the <c>pdfaid</c> namespace (ISO 19005-2 6.6.2.3.2), so the file claims no level it
    /// was saved without meeting. Every other property and extension schema entry (PDF/UA, PDF/X, Factur-X, ...) is kept; the container
    /// goes only when no entry is left.
    /// </summary>
    /// <param name="layout">The version the save writes, whose metadata layout the packet keeps.</param>
    /// <returns>Whether the packet changed.</returns>
    private bool RemovePdfAIdentification(PdfVersion layout)
    {
        if (Metadata?.Packet is not { } packet)
        {
            return false;
        }

        var writer = new DocumentMetadataWriter(this);
        bool changed = false;
        foreach (XmpProperty identification in packet.Properties.Where(property => property.NamespaceName == XmpNamespaces.PdfAIdentification))
        {
            _ = writer.SetProperty(XmpNamespaces.PdfAIdentification, identification.Name, null);
            changed = true;
        }

        if (packet.GetProperty(PdfAExtensionNamespace, "schemas") is { Kind: XmpPropertyKind.UnorderedArray } schemas
            && schemas.Items.Any(DescribesPdfAIdentification))
        {
            List<XmpProperty> kept = [.. schemas.Items.Where(item => !DescribesPdfAIdentification(item))];
            _ = kept.Count == 0
                ? writer.SetProperty(PdfAExtensionNamespace, "schemas", null)
                : writer.SetProperty(XmpProperty.Array(PdfAExtensionNamespace, "schemas", XmpPropertyKind.UnorderedArray, kept));
            changed = true;
        }

        if (changed)
        {
            writer.Commit(Now(), createPacket: false, layout: layout);
        }

        return changed;

        static bool DescribesPdfAIdentification(XmpProperty item) =>
            item.GetField(PdfASchemaNamespace, "namespaceURI")?.Value == XmpNamespaces.PdfAIdentification;
    }

    /// <summary>
    /// Adds to <paramref name="features"/> what a conformant PDF/A save writes (<see cref="VersionedFeatures.PdfAOutput"/>) and, for
    /// PDF/A-3, takes associated files out: ISO 19005-3 adds <c>AF</c> and <c>AFRelationship</c> to its PDF 1.7 base (6.8, veraPDF
    /// rules 6.8-3 and 6.8-4), so they neither raise the version nor break rule 6.1.2-1. PDF/A-4 adds
    /// <see cref="VersionedFeatures.PdfA4Output"/>: its file has a <c>%PDF-2.n</c> header (ISO 19005-4, rule 6.1.2-1).
    /// </summary>
    private static void AddArchivalFeatures(List<VersionedFeature> features, PdfSaveOptions options)
    {
        features.Add(VersionedFeatures.PdfAOutput);
        if (options.PdfAConformance.Part() == 4)
        {
            features.Add(VersionedFeatures.PdfA4Output);
        }
        else if (options.PdfAConformance.AllowsAssociatedFiles())
        {
            features.RemoveAll(feature => feature == VersionedFeatures.AssociatedFiles);
        }
    }

    /// <summary>
    /// The change step of a conformant PDF/A save, after the checks and recorded by the save's change log when it has
    /// one: adds a <c>GTS_PDFA1</c> output intent with X-Ray.Pdf's sRGB profile unless an output intent already has a
    /// destination profile (which it then shares, veraPDF rule 6.2.3-2), and writes the XMP packet with the PDF/A identification of
    /// the level, its part and conformance (rules 6.6.2.1-1, 6.6.4-1 to 6.6.4-5), without <c>pdf:Trapped</c> (6.6.2.3.1-1) in the
    /// layout of the PDF 1.7 file the save writes; a level A save also sets <c>MarkInfo</c> <c>Marked</c> on a document
    /// with a structure tree (rule 6.7.2.2-1). A PDF/A-4 save identifies the part, the revision and, for 4e and 4f, the
    /// conformance (ISO 19005-4 rules 6.7.3-2 to 6.7.3-5) in the PDF 2.0 layout, keeps <c>pdf:Trapped</c> (PDF/A-4 needs no
    /// extension schema), takes the document information dictionary out of the trailer once its entries are in the packet, or keeps
    /// only its <c>ModDate</c> when the catalog has <c>PieceInfo</c> (rules 6.1.3-4, 6.1.3-5), and drops a catalog <c>Version</c>
    /// that is not 2.n (rule 6.1.12-1).
    /// </summary>
    /// <param name="options">The save's options.</param>
    /// <param name="accessible">What the save writes of PDF/UA and WTPDF, whose identification and declarations this packet carries.</param>
    /// <returns><see langword="true"/>: the document changed.</returns>
    /// <remarks>
    /// A PDF/A-1 save is limited to PDF 1.4 with a classic cross-reference table, writes an ICC version 2 output intent,
    /// makes the document information dictionary and the packet agree, writes the CIDSet of font subsets and identifies part 1, level B
    /// or A; what PDF/A-1 forbids, transparency and optional content among it, is refused by the check step: veraPDF PDF/A-1 profile
    /// §6.1.2, §6.1.4, §6.1.13, §6.2.2, §6.3.5, §6.4, §6.7.2, §6.7.3, §6.7.11 and §6.8 (ISO 19005-1 is not in the repository: issue
    /// #828).
    /// </remarks>
    private bool ApplyArchivalSave(PdfSaveOptions options, AccessibleSave accessible)
    {
        PdfAConformance level = options.PdfAConformance;
        AddPdfAOutputIntent(iccVersion2: level.Part() == 1);
        if (options.PdfAConformance.NeedsLogicalStructure() && StructureTree is not null && !MarkInfo.Marked)
        {
            // Level A: a document with a structure tree is marked tagged (ISO 19005-2, veraPDF rule 6.7.2.2-1).
            MarkInfo.Marked = true;
        }

        var writer = new DocumentMetadataWriter(this);
        if (level.Part() == 1)
        {
            // PDF/A-1: each document information entry and its XMP property agree (veraPDF rules 6.7.3-1 to 6.7.3-8),
            // the dictionary's value winning; the subsets the save embedded list their CIDs (6.3.5-3).
            writer.AlignWithInformation();
            WriteFontSubsetCidSets();
        }

        if (accessible.Any)
        {
            // Issues 204 upstream, #205: the PDF/UA identification and WTPDF declarations go in the same packet, the pdfuaid schema described
            // for PDF/A-2 and PDF/A-3 (6.6.2.3.1); PDF/A-4 has no extension schemas.
            IdentifyAccessibility(writer, accessible, extensionSchema: level.Part() != 4);
        }

        writer
            .SetProperty(XmpNamespaces.PdfAIdentification, "part", level.Part().ToString(CultureInfo.InvariantCulture))
            .SetProperty(XmpNamespaces.PdfAIdentification, "conformance", level.Level())
            .SetProperty(XmpNamespaces.PdfAIdentification, "rev", level.Revision())
            .SetProperty(XmpNamespaces.PdfAIdentification, "amd", null)
            .SetProperty(XmpNamespaces.PdfAIdentification, "corr", null);
        if (level.Part() == 4)
        {
            writer.Commit(Now(), createPacket: true, layout: level.BaseVersion());
            KeepPdfA4Information();
            return true;
        }

        // pdf:Trapped is not in the XMP 2005 Adobe PDF schema PDF/A-2 predefines (veraPDF rules 6.6.2.3.1-1, -2) and would need an
        // extension schema; PDF/A-2 does not require the Info dictionary and the packet to agree, so Trapped stays in Info only.
        writer
            .SetProperty(XmpNamespaces.Pdf, "Trapped", null)
            .Commit(Now(), createPacket: true, layout: level.BaseVersion());
        return true;
    }

    /// <summary>
    /// What PDF/A-4 allows of the document information dictionary and the catalog's version, once the PDF 2.0 layout has put the
    /// metadata in the XMP packet: no <c>Info</c> in the trailer unless the catalog has <c>PieceInfo</c>, and then only its
    /// <c>ModDate</c> (ISO 19005-4, veraPDF rules 6.1.3-4 and 6.1.3-5); no catalog <c>Version</c> other than 2.n (rule 6.1.12-1).
    /// </summary>
    private void KeepPdfA4Information()
    {
        if (Trailer.TryGetValue(KnownNames.Info, out CosObject? entry))
        {
            if (Catalog.ContainsKey(PieceInfoKey) && Resolve(entry) is CosDictionary info)
            {
                foreach (CosName key in info.Keys.Where(key => !key.Equals(ModDateKey)).ToArray())
                {
                    _ = info.Remove(key);
                }
            }
            else
            {
                _ = Trailer.Remove(KnownNames.Info);
            }
        }

        if (Catalog.ContainsKey(KnownNames.Version) && ReadCatalogVersion(Catalog, diagnostics: null) is not { Major: 2 })
        {
            _ = Catalog.Remove(KnownNames.Version);
        }
    }

    /// <summary>
    /// Writes the <c>CIDSet</c> of every CIDFont subset (a <c>BaseFont</c> with a six-letter subset tag) of a PDF/A-1 save (veraPDF
    /// PDF/A-1 rule 6.3.5-3, issue 672 upstream): those X-Ray.Pdf embedded from what they show, the others from the CIDs their program holds,
    /// replacing a <c>CIDSet</c> they have. A subset whose program cannot be read is left as it is; the check step reported it.
    /// </summary>
    private void WriteFontSubsetCidSets()
    {
        HashSet<CosDictionary> own = _fontSubsets?.WriteCidSets(this) ?? new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        var computed = new List<(CosDictionary Descriptor, byte[] Bits)>();
        foreach (CosReference reference in EnumerateObjectReferences())
        {
            if (Resolve(reference) is not CosDictionary font || !FontNames.Type0.Equals(Resolve(font.GetValueOrDefault(FontNames.Subtype)))
                || Resolve(font.GetValueOrDefault(CompositeFontNames.DescendantFonts)) is not CosArray { Count: > 0 } descendants
                || Resolve(descendants[0]) is not CosDictionary descendant || own.Contains(descendant)
                || Resolve(descendant.GetValueOrDefault(FontNames.BaseFont)) is not CosName { Value: { Length: > 7 } name }
                || name[6] != '+' || name.AsSpan(0, 6).IndexOfAnyExceptInRange('A', 'Z') >= 0
                || Resolve(descendant.GetValueOrDefault(FontNames.FontDescriptor)) is not CosDictionary descriptor
                || GetFont(reference) is not PdfType0Font { DescendantFont: { } cidFont } || PdfA1CidSets.Compute(cidFont) is not { } bits)
            {
                continue;
            }

            computed.Add((descriptor, bits));
        }

        foreach ((CosDictionary descriptor, byte[] bits) in computed)
        {
            descriptor[FontNames.CidSet] = AddObject(new CosStream(new CosDictionary(), bits));
        }
    }

    /// <summary>
    /// Whether the file the document was read from has a cross-reference stream (ISO 32000-2 §7.5.8), which PDF/A-1 forbids (veraPDF
    /// PDF/A-1 rule 6.1.4-3, issue 672 upstream); <see langword="false"/> for a new document.
    /// </summary>
    internal bool ReadsCrossReferenceStream => _loader.CrossReference.Sections.Any(section => section.Kind == XrefSectionKind.Stream);

    /// <summary>
    /// Converts the document to a PDF/A level: changes what the level forbids that can be fixed, embeds the fonts it does
    /// not embed, and reports what it cannot fix. Save with <see cref="PdfAConversion.CreateSaveOptions"/> to write the result; the
    /// save adds the output intent and the XMP identification, and identifies the file only when it conforms.
    /// </summary>
    /// <param name="conformance">The level: any but <see cref="PdfAConformance.None"/>.</param>
    /// <returns>What was changed, what was not and why, and the rules the document still breaks.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is <see cref="PdfAConformance.None"/> or not a level.</exception>
    /// <exception cref="DiagnosticException">
    /// In strict mode, when the converted document would still break a rule: the conversion is undone first, so the document is as
    /// it was.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 19005-2, -3 and -4, cited by veraPDF validation-profile rule identifiers. Fixed: encryption (removed by the save,
    /// 6.1.3-2), a catalog version above the level's base (6.1.2-1), LZWDecode streams (6.1.7.2-1), output intents'
    /// DestOutputProfileRef (6.2.3-3), transfer functions and halftones (6.2.5), image alternates, OPI and interpolation (6.2.8),
    /// form XObjects' OPI, PostScript and reference entries (6.2.9-1, 6.2.9-2), undefined blend modes (6.2.10-1), non-embedded
    /// Type 1 and TrueType fonts (6.2.11.4.1-1), forbidden annotations, flags and appearance entries (6.3), form and annotation
    /// actions (6.4.1), forbidden actions and the JavaScript name tree (6.5), alternate presentations and PresSteps (6.10),
    /// Requirements (6.11-1) and, for PDF/A-3 and PDF/A-4f, embedded files made associated files (6.8-1, 6.8-3, 6.8-4).
    /// </para>
    /// <para>
    /// A non-embedded font is embedded as a subset of the program the document's font resolvers give its text
    /// (<see cref="Fonts.PdfSimpleFont.Substitute"/>; configure the Standard 14 fonts package or a resolver), as a Type 0 font over the same
    /// one-byte codes, with a ToUnicode CMap that keeps the text it extracts to. A font is left unembedded, and reported, when no
    /// program is found, when the program lacks a glyph the content shows (6.2.11.8-1) or when its widths differ from the font's
    /// (6.2.11.5-1). Not converted: composite fonts without a program, device colour the output intent does not cover (6.2.4.3),
    /// annotations without appearance streams (6.3.3-1), PostScript XObjects (6.2.9-3), inline images (6.1.10-1), external streams
    /// (6.1.7.1-3) and embedded files that are not PDF/A themselves (6.8-5, ISO 19005-4 6.9-3).
    /// </para>
    /// <para>
    /// Level A (PDF/A-2a, PDF/A-3a, issue 650 upstream; ISO 19005-2 §6.7 and ISO 19005-3 §6.7): an untagged document is tagged first with
    /// <see cref="AutoTag()"/> (rule 6.7.3.3-1), and converted as for level U; when tagging fails, the conversion says so in
    /// <see cref="PdfAConversion.NotConverted"/>. A document with a structure tree keeps it. Auto-tagging gives figures a
    /// placeholder alternate text, which the level A check reports until it is replaced. PDF/A-4e keeps 3D and RichMedia annotations
    /// and the SetOCGState and GoTo3DView actions.
    /// </para>
    /// </remarks>
    public PdfAConversion ConvertToPdfA(PdfAConformance conformance)
    {
        if (conformance == PdfAConformance.None || !Enum.IsDefined(conformance))
        {
            throw new ArgumentOutOfRangeException(nameof(conformance), conformance, "Choose the PDF/A level to convert to.");
        }

        var changes = new CosChangeLog();
        IReadOnlyList<string> changed, unfixed;
        try
        {
            using (changes.Record())
            {
                List<string> tagged = [], untagged = [];
                if (conformance.NeedsLogicalStructure())
                {
                    TagForLevelA(tagged, untagged);
                }

                (changed, unfixed) = PdfAConverter.Convert(this, conformance);
                changed = [.. tagged, .. changed];
                unfixed = [.. untagged, .. unfixed];
            }
        }
        catch (DiagnosticException) when (conformance.NeedsLogicalStructure())
        {
            // Strict mode: auto-tagging refused the content; the document is left as it was.
            changes.Revert();
            throw;
        }

        var conversion = new PdfAConversion(conformance, changed, unfixed, [], removeEncryption: Security is not null);
        PdfSaveOptions options = conversion.CreateSaveOptions();
        IReadOnlyList<PdfAViolation> violations = PdfAChecker.Check(this, options);
        if (violations.Count > 0 && _diagnostics.IsStrict)
        {
            changes.Revert();
            ReportNonConformance(options, violations[0]);
        }

        // One diagnostic each, listing every item: the sink keeps one diagnostic per code for an object.
        if (changed.Count > 0)
        {
            _diagnostics.Report(SavingDiagnostics.PdfAConverted, DiagnosticSeverity.Information, $"Converting to {conformance.Describe()}: {string.Join("; ", changed)}.");
        }

        if (unfixed.Count > 0)
        {
            _diagnostics.Report(SavingDiagnostics.PdfANotConverted, DiagnosticSeverity.Information, $"Converting to {conformance.Describe()} left what it could not fix: {string.Join("; ", unfixed)}.");
        }

        foreach (PdfAViolation violation in violations)
        {
            ReportNonConformance(options, violation);
        }

        return new PdfAConversion(conformance, changed, unfixed, [.. violations.Select(violation => new PdfARuleViolation(violation.Rule, violation.Message) { Reference = violation.Reference })], Security is not null);
    }

    /// <summary>
    /// Tags an untagged document for a level A conversion with <see cref="AutoTag()"/>: its structure tree is what
    /// ISO 19005-2 and -3 level A requires (veraPDF rules 6.7.2.2-1, 6.7.3.3-1). A document with a structure tree is left as it is.
    /// </summary>
    /// <exception cref="DiagnosticException">In strict mode, when tagging reports a deviation (the caller undoes the conversion).</exception>
    private void TagForLevelA(List<string> tagged, List<string> untagged)
    {
        if (StructureTree is not null)
        {
            return;
        }

        Layout.AutoTaggingResult result = AutoTag();

        if (result.IsTagged && StructureTree is not null)
        {
            tagged.Add(result.Figures.Count > 0
                ? string.Create(CultureInfo.InvariantCulture, $"the untagged content is tagged from its detected layout (AutoTag; rule 6.7.3.3-1); replace the placeholder alternate text of its {result.Figures.Count} figures")
                : "the untagged content is tagged from its detected layout (AutoTag; rule 6.7.3.3-1)");
        }
        else
        {
            untagged.Add("the document could not be tagged from its layout, so it has no structure tree (rule 6.7.3.3-1)");
        }
    }

    /// <summary>
    /// Adds the PDF/A output intent (ISO 32000-2 §14.11.5, Table 401) unless the catalog already has a <c>GTS_PDFA1</c> one with a
    /// profile. PDF/A-1 needs an ICC profile below version 3 (veraPDF PDF/A-1 rule 6.2.2-1): <paramref name="iccVersion2"/>
    /// writes X-Ray.Pdf's sRGB profile as ICC version 2.1 rather than 4.4.
    /// </summary>
    private void AddPdfAOutputIntent(bool iccVersion2 = false)
    {
        CosArray? intents = Resolve(Catalog.GetValueOrDefault(OutputIntentsCatalogKey)) as CosArray;
        if (intents is not null && intents.Any(item => Resolve(item) is CosDictionary intent
            && PdfAOutputIntent.Equals(Resolve(intent.GetValueOrDefault(OutputIntentSubtypeKey)))
            && Resolve(intent.GetValueOrDefault(DestOutputProfileKey)) is CosStream))
        {
            return;
        }

        // An output intent of another kind (PDF/X) with a profile: the PDF/A one shares it, all profiles being one object (6.2.3-2).
        CosObject? profile = intents?
            .Select(item => Resolve(item) is CosDictionary intent ? intent.GetValueOrDefault(DestOutputProfileKey) : null)
            .FirstOrDefault(entry => Resolve(entry) is CosStream);

        var dictionary = new CosDictionary
        {
            [KnownNames.Type] = OutputIntentType,
            [OutputIntentSubtypeKey] = PdfAOutputIntent,
        };
        if (profile is null)
        {
            var stream = new CosStream(new CosDictionary { [KnownNames.N] = new CosInteger(3) }, iccVersion2 ? SrgbProfile.CreateVersion2() : PdfIccBasedColorSpace.CreateSrgbProfileData());
            profile = AddObject(stream);
            dictionary[OutputConditionIdentifierKey] = Text("sRGB IEC61966-2.1");
            dictionary[RegistryNameKey] = Text("http://www.color.org");
            dictionary[OutputIntentInfoKey] = Text("sRGB IEC61966-2.1");
        }
        else
        {
            dictionary[OutputConditionIdentifierKey] = Text("Custom");
        }

        dictionary[DestOutputProfileKey] = profile;
        CosReference reference = AddObject(dictionary);
        if (intents is null)
        {
            Catalog[OutputIntentsCatalogKey] = new CosArray([reference]);
        }
        else
        {
            intents.Insert(0, reference);
        }

        static CosString Text(string text) => new(System.Text.Encoding.ASCII.GetBytes(text));
    }
}
