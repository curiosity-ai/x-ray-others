using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>
/// PDF/X output and validation: a save with <see cref="PdfSaveOptions.PdfXConformance"/> checks the document against
/// PDF/X-1a:2003 or PDF/X-4, then writes the <c>GTS_PDFX</c> output intent and the identification; <see cref="ValidatePdfX"/> runs
/// the same rules on the file as read. ISO 15930-4 and ISO 15930-7 are not in the repository: the rules follow the Ghent Workgroup's
/// public descriptions and are not checked against the ISO text. ISO 32000-2 §14.11.5 and §14.11.2.
/// </content>
public sealed partial class PdfDocument
{
    private static readonly CosName PdfXOutputIntentSubtype = new("GTS_PDFX");
    private static readonly CosName PdfXVersionKey = new("GTS_PDFXVersion");
    private static readonly CosName OutputConditionKey = new("OutputCondition");

    /// <summary>The PDF/X save steps; only <see cref="PdfSaveOptions.PdfXConformance"/>'s setter reaches them, so a trimmed app without PDF/X leaves them out.</summary>
    internal static PrintConformanceSave PdfXSaveSteps => PdfXSave.Instance;

    /// <summary>
    /// Validates the document against a PDF/X level without changing it: the level the file claims (<c>GTS_PDFXVersion</c> in its XMP
    /// metadata or document information dictionary), or <paramref name="conformance"/> when given.
    /// </summary>
    /// <param name="conformance">The level to check against; <see langword="null"/> (the default) for the level the file claims.</param>
    /// <returns>The level checked, whether the file claims it, and the rules it breaks among those checked.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is <see cref="PdfXConformance.None"/> or not a level.</exception>
    /// <exception cref="InvalidOperationException">No level is given and the file does not claim PDF/X.</exception>
    /// <exception cref="NotSupportedException">No level is given and the file claims one X-Ray.Pdf cannot check (PDF/X-3, for example).</exception>
    /// <remarks>
    /// <para>
    /// ISO 15930-4 (PDF/X-1a:2003) and ISO 15930-7 (PDF/X-4), not in the repository: the rules, those a PDF/X save checks
    /// (<see cref="PdfSaveOptions.PdfXConformance"/>), follow the Ghent Workgroup's public descriptions and are not checked against
    /// the ISO text. What a save writes is checked as the file has it: its version, its <c>GTS_PDFX</c> output intent, its
    /// <c>GTS_PDFXVersion</c>, <c>Trapped</c>, title and dates. <see cref="PdfConformanceValidation{TViolation}.RulesNotChecked"/>
    /// lists the rule groups left out. ISO 32000-2 §14.11.5 and §14.11.2.
    /// </para>
    /// <para>A read: validation never throws for a non-conforming file and may run while other threads render the document.</para>
    /// </remarks>
    public PdfXValidation ValidatePdfX(PdfXConformance? conformance = null)
    {
        if (conformance is { } given && (given == PdfXConformance.None || !Enum.IsDefined(given)))
        {
            throw new ArgumentOutOfRangeException(nameof(conformance), given, "Choose the PDF/X level to validate against.");
        }

        PdfXConformance? claimed = PdfXChecker.ReadClaim(this, out string? claim);
        if (conformance is null && claimed is null)
        {
            throw claim is null
                ? new InvalidOperationException("The file does not claim PDF/X (no GTS_PDFXVersion); pass a level.")
                : new NotSupportedException($"The file claims {claim}, which X-Ray.Pdf cannot validate; pass a level it can check.");
        }

        PdfXConformance level = conformance ?? claimed!.Value;
        IReadOnlyList<PdfAViolation> violations = PdfXChecker.Validate(this, level);
        return new PdfXValidation(
            level,
            claimed == level,
            [.. violations.Select(violation => new PdfXRuleViolation(violation.Rule, violation.Message) { Reference = violation.Reference })],
            PdfXChecker.NotChecked);
    }

    /// <summary>
    /// The check step of a PDF/X save, on the document as it is: reports every rule the save cannot meet as a <c>PdfXNonConformant</c>
    /// warning, which strict mode throws before anything is written or changed.
    /// </summary>
    /// <returns>Whether the save writes the conformance: a level is asked for and every rule checked here can be met.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first rule the document cannot meet.</exception>
    private bool CheckPrintSave(PdfSaveOptions options)
    {
        if (options.PdfXConformance == PdfXConformance.None)
        {
            return false;
        }

        IReadOnlyList<PdfAViolation> violations = PdfXChecker.Check(this, options);
        foreach (PdfAViolation violation in violations)
        {
            ReportPrintNonConformance(options, violation);
        }

        return violations.Count == 0;
    }

    /// <summary>
    /// Checks the version the save needs against the level's ceiling (rule version-1): PDF 1.4 for PDF/X-1a:2003, PDF 1.7 for PDF/X-4.
    /// A feature the save writes that needs a later version cannot conform; nothing is rewritten into an older equivalent.
    /// </summary>
    /// <returns>Whether the save still writes the conformance.</returns>
    /// <exception cref="DiagnosticException">In strict mode, when a feature needs a version later than the level allows.</exception>
    private bool CheckPrintVersion(PdfSaveOptions options, IReadOnlyList<VersionedFeature> features)
    {
        PdfVersion ceiling = options.PdfXConformance.Ceiling();
        bool conformant = true;
        foreach (VersionedFeature feature in features.Where(feature => feature.MinimumVersion > ceiling).Distinct())
        {
            ReportPrintNonConformance(options, new PdfAViolation("version-1", string.Create(CultureInfo.InvariantCulture, $"{feature} needs PDF {feature.MinimumVersion}; {options.PdfXConformance.Describe()} allows PDF {ceiling} at most"), null));
            conformant = false;
        }

        return conformant;
    }

    /// <summary>Adds what a conformant PDF/X save writes: <see cref="VersionedFeatures.PdfXOutput"/>, and for PDF/X-4 <see cref="VersionedFeatures.PdfX4Output"/>.</summary>
    private static void AddPrintFeatures(List<VersionedFeature> features, PdfXConformance conformance)
    {
        features.Add(VersionedFeatures.PdfXOutput);
        if (conformance == PdfXConformance.PdfX4)
        {
            features.Add(VersionedFeatures.PdfX4Output);
        }
    }

    private void ReportPrintNonConformance(PdfSaveOptions options, PdfAViolation violation) =>
        _diagnostics.Report(
            SavingDiagnostics.PdfXNonConformant,
            DiagnosticSeverity.Warning,
            $"The file cannot conform to {options.PdfXConformance.Describe()}: {violation.Message} (PDF/X rule {violation.Rule}; ISO 15930 is not in the repository, so the rule follows the Ghent Workgroup's description, not checked against the ISO text).",
            objectReference: violation.Reference);

    /// <summary>Records that a lenient save does not claim the PDF/X conformance it could not meet.</summary>
    private void ReportPrintNotIdentified(PdfSaveOptions options) =>
        _diagnostics.Report(
            SavingDiagnostics.PdfXNotIdentified,
            DiagnosticSeverity.Information,
            $"The file is saved without the {options.PdfXConformance.Describe()} identification or output intent: the document cannot conform (see the PdfXNonConformant diagnostics).");

    /// <summary>
    /// Writes the <c>GTS_PDFX</c> output intent of <see cref="PdfSaveOptions.PdfXOutputIntent"/> (ISO 32000-2 §14.11.5, Table 401), first
    /// in the catalog's <c>OutputIntents</c>, replacing the document's own <c>GTS_PDFX</c> intents (PDF/X allows one). A profile
    /// another output intent already has, byte for byte, is shared rather than written again, so a PDF/A output intent added after it
    /// shares it too. Without <see cref="PdfSaveOptions.PdfXOutputIntent"/> the document's own intent is kept, as the check step required.
    /// </summary>
    /// <remarks>Runs before the PDF/A change step, whose output intent then shares this one's profile (ISO 19005-2, veraPDF rule 6.2.3-2).</remarks>
    private void AddPdfXOutputIntent(PdfSaveOptions options)
    {
        if (options.PdfXOutputIntent is not { } given)
        {
            return;
        }

        CosArray? intents = Resolve(Catalog.GetValueOrDefault(OutputIntentsCatalogKey)) as CosArray;
        CosObject? profile = null;
        if (!given.DestinationProfile.IsEmpty)
        {
            profile = intents?
                .Select(item => Resolve(item) is CosDictionary intent ? intent.GetValueOrDefault(DestOutputProfileKey) : null)
                .FirstOrDefault(entry => Resolve(entry) is CosStream stream && DecodeStream(stream).Span.SequenceEqual(given.DestinationProfile.Span));
            if (profile is null)
            {
                int components = IccProfileHeader.Parse(given.DestinationProfile.Span)?.ComponentCount ?? 4;
                profile = AddObject(new CosStream(new CosDictionary { [KnownNames.N] = new CosInteger(components) }, given.DestinationProfile.ToArray()));
            }
        }

        if (intents is not null)
        {
            for (int index = intents.Count - 1; index >= 0; index--)
            {
                if (Resolve(intents[index]) is CosDictionary intent && PdfXOutputIntentSubtype.Equals(Resolve(intent.GetValueOrDefault(OutputIntentSubtypeKey))))
                {
                    intents.RemoveAt(index);
                }
            }
        }

        var dictionary = new CosDictionary
        {
            [KnownNames.Type] = OutputIntentType,
            [OutputIntentSubtypeKey] = PdfXOutputIntentSubtype,
            [OutputConditionIdentifierKey] = new CosString(TextStringEncoder.Encode(given.OutputConditionIdentifier)),
            [RegistryNameKey] = new CosString(TextStringEncoder.Encode(given.RegistryName)),
            [OutputIntentInfoKey] = new CosString(TextStringEncoder.Encode(given.OutputCondition ?? given.OutputConditionIdentifier)),
        };
        if (given.OutputCondition is { } condition)
        {
            dictionary[OutputConditionKey] = new CosString(TextStringEncoder.Encode(condition));
        }

        if (profile is not null)
        {
            dictionary[DestOutputProfileKey] = profile;
        }

        CosReference reference = AddObject(dictionary);
        if (intents is null)
        {
            Catalog[OutputIntentsCatalogKey] = new CosArray([reference]);
        }
        else
        {
            intents.Insert(0, reference);
        }
    }

    /// <summary>
    /// The identification step of a conformant PDF/X save, after the PDF/A and PDF/UA change steps: <c>Trapped</c> <c>True</c> when the
    /// document says so, else <c>False</c> (never <c>Unknown</c>); the creation and modification dates when the document lacks them;
    /// for PDF/X-4 <c>pdfxid:GTS_PDFXVersion</c> in the XMP metadata (with its extension schema when the file is also PDF/A-1, -2 or
    /// -3, which keep <c>pdf:Trapped</c> out of the packet); and <c>GTS_PDFXVersion</c> in the document information dictionary.
    /// </summary>
    /// <param name="options">The save's options.</param>
    /// <param name="archival">Whether the save also writes a PDF/A conformance.</param>
    /// <param name="layout">The version the save writes, whose metadata layout the edit takes.</param>
    /// <returns><see langword="true"/>: the document changed.</returns>
    /// <remarks>ISO 15930-4 and ISO 15930-7 (not in the repository; not checked against the ISO text); ISO 32000-2 §14.3.3, Table 349.</remarks>
    private bool IdentifyPrint(PdfSaveOptions options, bool archival, PdfVersion layout)
    {
        PdfXConformance level = options.PdfXConformance;
        bool trapped = Information?.Trapped == PdfTrapped.True || (Information is null && Metadata?.Packet?.Trapped == "True");
        var writer = new DocumentMetadataWriter(this).Set(MetadataEntry.Trapped, trapped ? "True" : "False");
        MetadataDate now = Now();
        if (!writer.Has(MetadataEntry.CreationDate))
        {
            _ = writer.Set(MetadataEntry.CreationDate, now);
        }

        if (!writer.Has(MetadataEntry.ModificationDate))
        {
            _ = writer.Set(MetadataEntry.ModificationDate, now);
        }

        bool predefinedSchemasOnly = archival && options.PdfAConformance.Part() != 4;
        if (level == PdfXConformance.PdfX4)
        {
            _ = writer.SetProperty(PdfXChecker.IdentificationNamespace, "GTS_PDFXVersion", level.VersionName());
            if (predefinedSchemasOnly)
            {
                DescribePdfXIdentification(writer);
            }
        }

        if (predefinedSchemasOnly)
        {
            // As the PDF/A change step does: pdf:Trapped is not among the properties PDF/A-1 to -3 predefine, so Trapped stays in Info.
            _ = writer.SetProperty(XmpNamespaces.Pdf, "Trapped", null);
        }

        writer.Commit(now, createPacket: level == PdfXConformance.PdfX4, layout: layout);
        if (!Trailer.TryGetValue(KnownNames.Info, out CosObject? entry) || Resolve(entry) is not CosDictionary info)
        {
            info = [];
            Trailer[KnownNames.Info] = AddObject(info);
        }

        info[PdfXVersionKey] = new CosString(System.Text.Encoding.ASCII.GetBytes(level.VersionName()));
        return true;
    }

    /// <summary>
    /// Adds the PDF/A extension schema that describes <c>pdfxid</c> (ISO 19005-2 6.6.2.3.2, veraPDF rule 6.6.2.3.1-1), unless the
    /// packet's extension schemas already describe the namespace, for a file that is PDF/A-1, -2 or -3 too.
    /// </summary>
    private void DescribePdfXIdentification(DocumentMetadataWriter writer)
    {
        XmpProperty? schemas = Metadata?.Packet?.Properties.FirstOrDefault(property => property.NamespaceName == PdfAExtensionNamespace && property.Name == "schemas");
        List<XmpProperty> items = schemas is { Kind: XmpPropertyKind.UnorderedArray } ? [.. schemas.Items] : [];
        if (items.Any(item => item.GetField(PdfASchemaNamespace, "namespaceURI")?.Value == PdfXChecker.IdentificationNamespace))
        {
            return;
        }

        XmpProperty version = Structure(
            XmpProperty.Simple(PdfAPropertyNamespace, "name", "GTS_PDFXVersion"),
            XmpProperty.Simple(PdfAPropertyNamespace, "valueType", "Text"),
            XmpProperty.Simple(PdfAPropertyNamespace, "category", "internal"),
            XmpProperty.Simple(PdfAPropertyNamespace, "description", "ID of PDF/X standard"));
        items.Add(Structure(
            XmpProperty.Simple(PdfASchemaNamespace, "schema", "PDF/X ID Schema"),
            XmpProperty.Simple(PdfASchemaNamespace, "namespaceURI", PdfXChecker.IdentificationNamespace),
            XmpProperty.Simple(PdfASchemaNamespace, "prefix", "pdfxid"),
            XmpProperty.Array(PdfASchemaNamespace, "property", XmpPropertyKind.OrderedArray, [version])));
        _ = writer.SetProperty(XmpProperty.Array(PdfAExtensionNamespace, "schemas", XmpPropertyKind.UnorderedArray, items));
    }

    private sealed class PdfXSave : PrintConformanceSave
    {
        public static readonly PdfXSave Instance = new();

        public override bool Check(PdfDocument document, PdfSaveOptions options) => document.CheckPrintSave(options);

        public override bool CheckVersion(PdfDocument document, PdfSaveOptions options, IReadOnlyList<VersionedFeature> features) =>
            document.CheckPrintVersion(options, features);

        public override void AddFeatures(List<VersionedFeature> features, PdfXConformance conformance) => AddPrintFeatures(features, conformance);

        public override void ReportNotIdentified(PdfDocument document, PdfSaveOptions options) => document.ReportPrintNotIdentified(options);

        public override void AddOutputIntent(PdfDocument document, PdfSaveOptions options) => document.AddPdfXOutputIntent(options);

        public override bool Identify(PdfDocument document, PdfSaveOptions options, bool archival, PdfVersion layout) =>
            document.IdentifyPrint(options, archival, layout);
    }
}
