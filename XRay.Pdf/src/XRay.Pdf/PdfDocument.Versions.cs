using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>
/// The version a save writes: every writable feature declares its minimum PDF version, and a save raises the version
/// to the highest one used, or refuses in strict mode. ISO 32000-2 §7.5.2, §7.7.2 (Table 29), §7.12.
/// </content>
public sealed partial class PdfDocument
{
    private readonly Lock _featureGate = new();
    private readonly HashSet<VersionedFeature> _features = [];

    /// <summary>
    /// Records that the document now uses <paramref name="feature"/>, through an API that wrote it; every later save raises the version
    /// to the feature's minimum (or refuses in strict mode) and declares its developer extension.
    /// </summary>
    /// <param name="feature">A row of <see cref="VersionedFeatures"/>.</param>
    /// <remarks>A mutation: called by the writing APIs, which no read runs concurrently with.</remarks>
    internal void RequireFeature(VersionedFeature feature)
    {
        lock (_featureGate)
        {
            _features.Add(feature);
        }
    }

    /// <summary>
    /// The first half of planning a save, which changes nothing in the document: the writer for the document as it is,
    /// which refuses what it cannot write, and the version the save needs, the highest minimum version of its features. A version
    /// later than the document's is recorded as <c>VersionRaised</c> (Information), or refused in strict mode, before anything is
    /// written or changed.
    /// </summary>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for a version later than the document's.</exception>
    /// <param name="options">The save's options.</param>
    /// <param name="archival">Whether the save writes a PDF/A conformance, which adds <see cref="VersionedFeatures.PdfAOutput"/> (and, for PDF/A-3, takes out associated files, #202).</param>
    /// <param name="accessible">
    /// What the save writes of PDF/UA and WTPDF: any adds <see cref="VersionedFeatures.PdfUAOutput"/>, PDF/UA-2 and WTPDF
    /// also <see cref="VersionedFeatures.PdfUA2Output"/>.
    /// </param>
    /// <param name="print">Whether the save writes a PDF/X conformance, which adds <see cref="VersionedFeatures.PdfXOutput"/> (and, for PDF/X-4, <see cref="VersionedFeatures.PdfX4Output"/>).</param>
    private VersionedSave CheckVersionedSave(PdfSaveOptions options, bool archival = false, AccessibleSave accessible = default, bool print = false)
    {
        var features = new List<VersionedFeature>();
        FileWriter writer = PlanWriter(options, features);
        AddDocumentFeatures(features);
        if (archival)
        {
            AddArchivalFeatures(features, options);
        }

        if (print)
        {
            options.PrintSave!.AddFeatures(features, options.PdfXConformance);
        }

        AddAccessibleFeatures(features, accessible.Any, accessible.Pdf20);
        if (options.MaximumVersion is { } ceiling)
        {
            CheckVersionCeiling(options, features, ceiling);
        }

        PdfVersion needed = Writing.VersionPlan.Check(Version, features, _diagnostics);
        return new VersionedSave(writer, features, needed);
    }

    /// <summary>
    /// Refuses a save that <see cref="PdfSaveOptions.MaximumVersion"/> cannot hold, in either mode, before anything is
    /// written or changed: a feature it writes needs a later version, the conformance level asked for is based on one (PDF/A-4,
    /// PDF/UA-2, WTPDF), or an incremental update would have to lower a document already later (§7.5.6). The
    /// <c>VersionCeilingExceeded</c> error names each, with the API that avoids it when there is one. Nothing is rewritten into an
    /// older equivalent.
    /// </summary>
    /// <exception cref="Diagnostics.DiagnosticException">Always, when anything is above <paramref name="ceiling"/>.</exception>
    private void CheckVersionCeiling(PdfSaveOptions options, List<VersionedFeature> features, PdfVersion ceiling)
    {
        var blocking = new List<string>();
        var avoid = new List<string>();
        if (options.PdfAConformance.Part() == 4 && Pdf20 > ceiling)
        {
            blocking.Add(string.Create(CultureInfo.InvariantCulture, $"{options.PdfAConformance.Describe()} (PdfSaveOptions.PdfAConformance) needs PDF {options.PdfAConformance.BaseVersion()}"));
            avoid.Add("a PDF/A-2 or PDF/A-3 level, based on PDF 1.7");
        }

        if (options.PdfUAConformance == PdfUAConformance.PdfUA2 && Pdf20 > ceiling)
        {
            blocking.Add("PDF/UA-2 (PdfSaveOptions.PdfUAConformance) needs PDF 2.0");
            avoid.Add("PdfUAConformance.PdfUA1, based on PDF 1.7");
        }

        if (options.WellTaggedConformance != PdfWellTaggedConformance.None && Pdf20 > ceiling)
        {
            blocking.Add("WTPDF (PdfSaveOptions.WellTaggedConformance) needs PDF 2.0");
        }

        IEnumerable<VersionedFeature> later = features
            .Where(feature => feature.MinimumVersion > ceiling && feature != VersionedFeatures.PdfA4Output && feature != VersionedFeatures.PdfUA2Output)
            .Distinct()
            .OrderByDescending(feature => feature.MinimumVersion);
        foreach (VersionedFeature feature in later)
        {
            blocking.Add(string.Create(CultureInfo.InvariantCulture, $"{feature} needs PDF {feature.MinimumVersion}"));
            if (AvoidVersionedFeature(feature) is { } hint)
            {
                avoid.Add(hint);
            }
        }

        if (options.IncrementalUpdate && Version > ceiling)
        {
            blocking.Add(string.Create(CultureInfo.InvariantCulture, $"the document is already PDF {Version}, and an incremental update cannot lower its version (ISO 32000-2 §7.5.6)"));
            avoid.Add("a full save (PdfSaveOptions.WithIncrementalUpdate(false)), whose header the limit lowers");
        }

        if (blocking.Count == 0)
        {
            return;
        }

        string names = string.Join(", ", blocking.Distinct(StringComparer.Ordinal));
        string hints = avoid.Count == 0 ? string.Empty : " To stay within it, use " + string.Join("; ", avoid.Distinct(StringComparer.Ordinal)) + ".";
        _diagnostics.Fail(
            SavingDiagnostics.VersionCeilingExceeded,
            string.Create(CultureInfo.InvariantCulture, $"The save is limited to PDF {ceiling} (PdfSaveOptions.MaximumVersion), but {names}. Nothing is written: X-Ray.Pdf does not rewrite features into older equivalents.{hints} Otherwise remove what is named from the document, or raise MaximumVersion."));
    }

    /// <summary>The save option that avoids <paramref name="feature"/>, for the <c>VersionCeilingExceeded</c> message, or <see langword="null"/>.</summary>
    private static string? AvoidVersionedFeature(VersionedFeature feature) =>
        feature == VersionedFeatures.CrossReferenceStream || feature == VersionedFeatures.ObjectStreams
            ? "PdfSaveOptions.WithCrossReferenceLayout(PdfCrossReferenceLayout.Table)"
        : feature == VersionedFeatures.FlateCompression
            ? "PdfSaveOptions.WithStreamCompression(PdfStreamCompression.None)"
        : feature == VersionedFeatures.Linearization
            ? "PdfSaveOptions.WithLinearize(false)"
        : feature == VersionedFeatures.Rc4Encryption || feature == VersionedFeatures.Aes128Encryption || feature == VersionedFeatures.Aes256Encryption
            || feature == VersionedFeatures.AesGcmEncryption || feature == VersionedFeatures.IntegrityProtection
            ? "an older algorithm (PdfEncryptionOptions.WithAlgorithm: RC4 needs PDF 1.4, AES-128 PDF 1.6) or PdfSaveOptions.WithRemoveEncryption(true)"
        : null;

    /// <summary>Adds what a PDF/UA or WTPDF save writes: <see cref="VersionedFeatures.PdfUAOutput"/>, and for PDF/UA-2 or WTPDF a PDF 2.0 file.</summary>
    private static void AddAccessibleFeatures(List<VersionedFeature> features, bool accessible, bool pdf20)
    {
        if (accessible)
        {
            features.Add(VersionedFeatures.PdfUAOutput);
        }

        if (pdf20)
        {
            features.Add(VersionedFeatures.PdfUA2Output);
        }
    }

    /// <summary>
    /// The second half of planning a save, once it has passed every check: declares in the catalog what
    /// <paramref name="planned"/> decided, the developer extensions ISO/TS features declare (§7.12) and, for an incremental update,
    /// which writes no header, the raised version in the catalog's <c>Version</c> entry (§7.5.6, §7.7.2 Table 29); plans the writer
    /// again when the document changed since <paramref name="planned"/> (<paramref name="changed"/>, or the catalog here); and raises
    /// a full save's header to the highest minimum version the save's features need.
    /// </summary>
    /// <param name="options">The save's options.</param>
    /// <param name="planned">What <see cref="CheckVersionedSave"/> planned.</param>
    /// <param name="changed">Whether the save changed the document since (dated it, completed font subsets, laid its metadata out for PDF 2.0).</param>
    /// <param name="ceiling">
    /// The latest version a full save's header may state, for a conformance level based on an earlier version (PDF/A-2: 1.7, #201)
    /// or <see cref="PdfSaveOptions.MaximumVersion"/>, the lower of the two; the check step made sure no feature of the save
    /// needs more, so a new document's 2.0 is lowered to it, and a catalog <c>Version</c> later than it is taken out.
    /// </param>
    private FileWriter ApplyVersionedSave(PdfSaveOptions options, VersionedSave planned, bool changed, PdfVersion? ceiling = null)
    {
        List<VersionedFeature> features = planned.Features;
        changed |= Writing.VersionPlan.AddExtensions(Catalog, features, Resolve);
        if (options.IncrementalUpdate && planned.Needed > Version)
        {
            Catalog[KnownNames.Version] = new CosName(planned.Needed.ToString());
            changed = true;
        }
        PdfVersion? floor = null;
        if (!options.IncrementalUpdate && ceiling is { } limit && CatalogVersion > limit)
        {
            // A full save lowered to a ceiling: a catalog Version later than the ceiling would state the later version again,
            // since a reader takes the later of it and the header (§7.7.2, Table 29), so it goes and the header states the ceiling.
            // The check step made sure no feature needs more.
            _ = Catalog.Remove(KnownNames.Version);
            floor = limit;
            changed = true;
        }

        FileWriter writer = planned.Writer;
        if (changed)
        {
            // The document changed after it was planned: plan again, so the update writes what changed and a full save serializes
            // it. Dating, completing font subsets and the metadata layout add no feature, so the version decided stands.
            bool archival = features.Contains(VersionedFeatures.PdfAOutput);
            bool accessible = features.Contains(VersionedFeatures.PdfUAOutput);
            bool pdf20 = features.Contains(VersionedFeatures.PdfUA2Output);
            bool print = features.Contains(VersionedFeatures.PdfXOutput);
            features.Clear();
            writer = PlanWriter(options, features);
            AddDocumentFeatures(features);
            if (archival)
            {
                AddArchivalFeatures(features, options);
            }

            if (print)
            {
                options.PrintSave!.AddFeatures(features, options.PdfXConformance);
            }

            AddAccessibleFeatures(features, accessible, pdf20);
        }

        if (!options.IncrementalUpdate)
        {
            writer.Version = Writing.VersionPlan.Highest(features, floor is { } lowered && lowered > writer.Version ? lowered : writer.Version);
            if (ceiling is { } latest && writer.Version > latest)
            {
                writer.Version = latest;
            }
        }

        return writer;
    }

    /// <summary>Returns the lower of two version ceilings, either of which may be absent.</summary>
    private static PdfVersion? LowestCeiling(PdfVersion? first, PdfVersion? second) =>
        first is { } a && second is { } b ? (a < b ? a : b) : first ?? second;

    /// <summary>What <see cref="CheckVersionedSave"/> planned: the writer, the features the save uses and the version they need.</summary>
    private readonly record struct VersionedSave(FileWriter Writer, List<VersionedFeature> Features, PdfVersion Needed);

    private FileWriter PlanWriter(PdfSaveOptions options, List<VersionedFeature> features) => options.IncrementalUpdate
        ? SavePlan.CreateIncremental(_source, _loader, options, StreamEncoders, Security, features, _diagnostics)
        : SavePlan.Create(_source, _loader, Linearization, options, StreamEncoders, Security, features, _diagnostics, _streams, this);

    /// <summary>
    /// Adds the features the document itself uses: those its writing APIs recorded (<see cref="RequireFeature"/>), its structure tree's
    /// (<see cref="Structure.PdfStructureTreeRoot.MinimumVersion"/>, once the tree has been read or written), and each developer
    /// extension it declares, which needs its <c>BaseVersion</c> (§7.12.4).
    /// </summary>
    private void AddDocumentFeatures(List<VersionedFeature> features)
    {
        lock (_featureGate)
        {
            features.AddRange(_features);
        }

        // The structure tree: what it uses, namespaces (PDF 2.0) included, read from the tree rather than recorded by every setter.
        // Only once the tree has been read or written in this session, so a save of a document nobody looked into the tree of
        // neither walks it nor reports what reading it repairs (§14.7.2).
        if (Volatile.Read(ref _structure) is not null && StructureTree is { } structure)
        {
            features.Add(VersionedFeatures.StructureTree(structure.MinimumVersion));
        }

        if (Resolve(Catalog.GetValueOrDefault(KnownNames.Extensions)) is not CosDictionary extensions)
        {
            return;
        }

        foreach ((CosName prefix, CosObject value) in extensions)
        {
            if (KnownNames.Type.Equals(prefix))
            {
                continue;
            }

            CosObject resolved = Resolve(value);
            IEnumerable<CosObject> items = resolved is CosArray array ? array : [resolved];
            foreach (CosObject item in items)
            {
                if (Resolve(item) is CosDictionary dictionary && PdfDeveloperExtension.ReadBaseVersion(this, dictionary) is { } baseVersion)
                {
                    features.Add(VersionedFeatures.DeveloperExtension(prefix, PdfDeveloperExtension.ReadExtensionLevel(this, dictionary), baseVersion));
                }
            }
        }
    }
}
