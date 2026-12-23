namespace XRay.Pdf.Diagnostics;

/// <summary>The codes of the diagnostics about saving: the version written, object numbers, and PDF/A, PDF/UA, Well-Tagged PDF and PDF/X conformance.</summary>
/// <remarks>
/// <para>ISO 32000-2 §7.5; ISO 19005; ISO 14289; ISO 15930. Each code is reported under <see cref="DiagnosticArea.Saving"/>; see <see cref="DiagnosticCatalog"/> for every area.</para>
/// </remarks>
public static class SavingDiagnostics
{
    /// <summary>Gets the <c>VersionRaised</c> code.</summary>
    /// <remarks>ISO 32000-2 §7.5.2, §7.7.2 Table 29</remarks>
    public static DiagnosticCode VersionRaised { get; } = new(nameof(VersionRaised), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "ISO 32000-2 §7.5.2, §7.7.2 Table 29",
        "The save needs features that belong to a later PDF version than the document declares. X-Ray.Pdf raises the saved version, or in strict mode writes nothing.");

    /// <summary>Gets the <c>VersionCeilingExceeded</c> code.</summary>
    /// <remarks>ISO 32000-2 §7.5.2, §7.7.2 Table 29, §7.5.6, §7.12</remarks>
    public static DiagnosticCode VersionCeilingExceeded { get; } = new(nameof(VersionCeilingExceeded), DiagnosticArea.Saving, DiagnosticSeverity.Error, "ISO 32000-2 §7.5.2, §7.7.2 Table 29, §7.5.6, §7.12",
        "A save limited to a PDF version (PdfSaveOptions.MaximumVersion) uses features of a later version, asks for a conformance level based on one, or is an incremental update of a document already later. Nothing is written in either mode, and nothing is rewritten into an older equivalent; the message names each feature and its minimum version.");

    /// <summary>Gets the <c>ObjectNumberOutOfRange</c> code.</summary>
    /// <remarks>ISO 32000-2 §7.5.4, §7.5.6, Annex C Table C.1</remarks>
    public static DiagnosticCode ObjectNumberOutOfRange { get; } = new(nameof(ObjectNumberOutOfRange), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "ISO 32000-2 §7.5.4, §7.5.6, Annex C Table C.1",
        "The file holds, or the save would produce, an object number above the limit allowed for cross-reference data. New objects use free lower numbers, a full save renumbers, and an incremental update that cannot renumber writes nothing.");

    /// <summary>Gets the <c>PdfANonConformant</c> code.</summary>
    /// <remarks>ISO 19005 (PDF/A); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfANonConformant { get; } = new(nameof(PdfANonConformant), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "ISO 19005 (PDF/A); veraPDF validation profiles",
        "The file cannot conform to the requested PDF/A level because a validation rule is violated. The violation is reported and the save continues.");

    /// <summary>Gets the <c>PdfANotIdentified</c> code.</summary>
    /// <remarks>ISO 19005 (PDF/A); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfANotIdentified { get; } = new(nameof(PdfANotIdentified), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 19005 (PDF/A); veraPDF validation profiles",
        "The file is saved without PDF/A identification or output intent because it cannot conform to the requested level. The saved file makes no PDF/A claim: a PDF/A identification the document already had (its pdfaid properties and any extension schema describing pdfaid) is removed from the XMP packet, and the message names the claim removed.");

    /// <summary>Gets the <c>PdfAClaimNotChecked</c> code.</summary>
    /// <remarks>ISO 19005 (PDF/A); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfAClaimNotChecked { get; } = new(nameof(PdfAClaimNotChecked), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 19005 (PDF/A); veraPDF validation profiles",
        "A save that asks for no PDF/A level writes a file whose XMP packet still claims one (pdfaid properties the document already had). The save does not check the PDF/A rules, so the claim may no longer hold; the file is written unchanged, and the message names the level claimed. Save with PdfSaveOptions.WithPdfAConformance to keep the claim checked, or check the saved file with PdfDocument.ValidatePdfA.");

    /// <summary>Gets the <c>PdfAConverted</c> code.</summary>
    /// <remarks>ISO 19005 (PDF/A); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfAConverted { get; } = new(nameof(PdfAConverted), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 19005 (PDF/A); veraPDF validation profiles",
        "The document was converted toward the requested PDF/A level. This records the changes the conversion made.");

    /// <summary>Gets the <c>PdfANotConverted</c> code.</summary>
    /// <remarks>ISO 19005 (PDF/A); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfANotConverted { get; } = new(nameof(PdfANotConverted), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 19005 (PDF/A); veraPDF validation profiles",
        "The conversion toward the requested PDF/A level left problems it could not fix. This records what remains non-conforming.");

    /// <summary>Gets the <c>PdfUANonConformant</c> code.</summary>
    /// <remarks>ISO 14289-1 (PDF/UA-1); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfUANonConformant { get; } = new(nameof(PdfUANonConformant), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "ISO 14289-1 (PDF/UA-1); veraPDF validation profiles",
        "The file cannot conform to the requested PDF/UA level because a validation rule is violated. The violation is reported and the save continues.");

    /// <summary>Gets the <c>PdfUANotIdentified</c> code.</summary>
    /// <remarks>ISO 14289-1 (PDF/UA-1); veraPDF validation profiles</remarks>
    public static DiagnosticCode PdfUANotIdentified { get; } = new(nameof(PdfUANotIdentified), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 14289-1 (PDF/UA-1); veraPDF validation profiles",
        "The file is saved without PDF/UA identification because it cannot conform to the requested level. This records that no PDF/UA claim is made.");

    /// <summary>Gets the <c>WellTaggedNonConformant</c> code.</summary>
    /// <remarks>Well-Tagged PDF 1.0; veraPDF validation profiles</remarks>
    public static DiagnosticCode WellTaggedNonConformant { get; } = new(nameof(WellTaggedNonConformant), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "Well-Tagged PDF 1.0; veraPDF validation profiles",
        "The file cannot conform to the requested Well-Tagged PDF level because a validation rule is violated. The violation is reported and the save continues.");

    /// <summary>Gets the <c>WellTaggedNotDeclared</c> code.</summary>
    /// <remarks>Well-Tagged PDF 1.0; veraPDF validation profiles</remarks>
    public static DiagnosticCode WellTaggedNotDeclared { get; } = new(nameof(WellTaggedNotDeclared), DiagnosticArea.Saving, DiagnosticSeverity.Information, "Well-Tagged PDF 1.0; veraPDF validation profiles",
        "The file is saved without the Well-Tagged PDF declaration because it cannot conform to the requested level. This records that no Well-Tagged claim is made.");

    /// <summary>Gets the <c>ConformanceOverridden</c> code.</summary>
    /// <remarks>ISO 19005 (PDF/A); ISO 14289 (PDF/UA)</remarks>
    public static DiagnosticCode ConformanceOverridden { get; } = new(nameof(ConformanceOverridden), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 19005 (PDF/A); ISO 14289 (PDF/UA)",
        "The PDF/A or PDF/UA conformance options given for a save differ from the document default save options, and the save options take precedence. This records the override.");

    /// <summary>Gets the <c>InvoiceNotPdfA3</c> code.</summary>
    /// <remarks>ISO 19005-3 §6.8; Factur-X 1.0 and ZUGFeRD 2.x</remarks>
    public static DiagnosticCode InvoiceNotPdfA3 { get; } = new(nameof(InvoiceNotPdfA3), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "ISO 19005-3 §6.8; Factur-X 1.0 and ZUGFeRD 2.x",
        "A document with an attached e-invoice is saved without a conformant PDF/A-3 identification. The invoice and its XMP properties are written, but the file is not a valid Factur-X or ZUGFeRD invoice.");

    /// <summary>Gets the <c>DuplicateObjectsMerged</c> code.</summary>
    /// <remarks>ISO 32000-2 §7.3.10, §7.5.3</remarks>
    public static DiagnosticCode DuplicateObjectsMerged { get; } = new(nameof(DuplicateObjectsMerged), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 32000-2 §7.3.10, §7.5.3",
        "The save found objects identical to another object it writes and wrote each of them once, with every reference to a duplicate written as a reference to the object kept. This records how many objects merged and the stream data saved.");

    /// <summary>Gets the <c>FontSubsetsMerged</c> code.</summary>
    /// <remarks>ISO 32000-2 §9.9.2</remarks>
    public static DiagnosticCode FontSubsetsMerged { get; } = new(nameof(FontSubsetsMerged), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 32000-2 §9.9.2",
        "The save found several subsets of one font program and wrote each such set as one subset holding the glyphs of all of them, with every reference to another font of the set written as a reference to the font kept. This records how many fonts merged and the program bytes before and after.");

    /// <summary>Gets the <c>FontSubsetNotMerged</c> code.</summary>
    /// <remarks>ISO 32000-2 §9.9.2</remarks>
    public static DiagnosticCode FontSubsetNotMerged { get; } = new(nameof(FontSubsetNotMerged), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 32000-2 §9.9.2",
        "A save that merges font subsets left a subset as it is, although another font has the same name: its kind is not merged, its objects are shared, or its program, encoding, widths or ToUnicode text conflict with the others. The message says why.");

    /// <summary>Gets the <c>PdfXNonConformant</c> code.</summary>
    /// <remarks>ISO 15930-4 (PDF/X-1a), ISO 15930-7 (PDF/X-4); Ghent Workgroup rule descriptions</remarks>
    public static DiagnosticCode PdfXNonConformant { get; } = new(nameof(PdfXNonConformant), DiagnosticArea.Saving, DiagnosticSeverity.Warning, "ISO 15930-4 (PDF/X-1a), ISO 15930-7 (PDF/X-4); Ghent Workgroup rule descriptions",
        "The file cannot conform to the requested PDF/X level because a rule is violated. The violation is reported and the save continues without the PDF/X identification, or in strict mode writes nothing.");

    /// <summary>Gets the <c>PdfXNotIdentified</c> code.</summary>
    /// <remarks>ISO 15930-4 (PDF/X-1a), ISO 15930-7 (PDF/X-4); Ghent Workgroup rule descriptions</remarks>
    public static DiagnosticCode PdfXNotIdentified { get; } = new(nameof(PdfXNotIdentified), DiagnosticArea.Saving, DiagnosticSeverity.Information, "ISO 15930-4 (PDF/X-1a), ISO 15930-7 (PDF/X-4); Ghent Workgroup rule descriptions",
        "The file is saved without the PDF/X identification or output intent because it cannot conform to the requested level. This records that no PDF/X claim is made.");

    /// <summary>Gets every code of this area, in declaration order.</summary>
    internal static DiagnosticCode[] Codes { get; } =
    [
        VersionRaised,
        VersionCeilingExceeded,
        ObjectNumberOutOfRange,
        PdfANonConformant,
        PdfANotIdentified,
        PdfAClaimNotChecked,
        PdfAConverted,
        PdfANotConverted,
        PdfUANonConformant,
        PdfUANotIdentified,
        WellTaggedNonConformant,
        WellTaggedNotDeclared,
        PdfXNonConformant,
        PdfXNotIdentified,
        ConformanceOverridden,
        InvoiceNotPdfA3,
        DuplicateObjectsMerged,
        FontSubsetsMerged,
        FontSubsetNotMerged,
    ];
}
