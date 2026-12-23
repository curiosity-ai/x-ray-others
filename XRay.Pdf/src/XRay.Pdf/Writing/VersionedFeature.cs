using System.Globalization;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>
/// The developer extensions dictionary an ISO/TS feature declares in the catalog's <c>Extensions</c> dictionary, as an element of
/// the array under its prefix (ISO 32000-2 §7.12, Tables 48 and 49).
/// </summary>
/// <param name="Prefix">The registered prefix, such as <c>ISO_</c> (Annex E).</param>
/// <param name="BaseVersion">The version the extension applies to (§7.12.4).</param>
/// <param name="ExtensionLevel">The extension level (§7.12.5).</param>
/// <param name="Revision">The <c>ExtensionRevision</c> text, or <see langword="null"/>.</param>
/// <param name="Url">The <c>URL</c> of the extension's documentation (§7.12.6), or <see langword="null"/>.</param>
/// <remarks>ISO/TS 32001 §4. ISO/TS 32002 §4.</remarks>
internal sealed record DeveloperExtensionDeclaration(CosName Prefix, PdfVersion BaseVersion, int ExtensionLevel, string? Revision, string? Url)
{
    private static readonly CosName DeveloperExtensions = new("DeveloperExtensions");
    private static readonly CosName BaseVersionKey = new("BaseVersion");
    private static readonly CosName ExtensionRevisionKey = new("ExtensionRevision");
    private static readonly CosName UrlKey = new("URL");

    /// <summary>Builds the developer extensions dictionary, every entry direct (§7.12.1).</summary>
    /// <returns>A new dictionary.</returns>
    public CosDictionary ToDictionary()
    {
        var dictionary = new CosDictionary
        {
            [KnownNames.Type] = DeveloperExtensions,
            [BaseVersionKey] = new CosName(BaseVersion.ToString()),
            [KnownNames.ExtensionLevel] = new CosInteger(ExtensionLevel),
        };
        if (Revision is not null)
        {
            dictionary[ExtensionRevisionKey] = new CosString(System.Text.Encoding.ASCII.GetBytes(Revision));
        }

        if (Url is not null)
        {
            dictionary[UrlKey] = new CosString(System.Text.Encoding.ASCII.GetBytes(Url));
        }

        return dictionary;
    }
}

/// <summary>
/// A feature a saved file can use, and the earliest PDF version that has it: a row of the version table that saving raises the
/// version by.
/// </summary>
/// <param name="Name">What the feature is, as the raise diagnostic and the strict-mode refusal name it.</param>
/// <param name="Clause">Where the version is stated.</param>
/// <param name="MinimumVersion">The earliest version that has the feature.</param>
/// <param name="Extension">The developer extension an ISO/TS feature declares (§7.12), or <see langword="null"/>.</param>
/// <remarks>ISO 32000-2 §7.5.2.</remarks>
internal sealed record VersionedFeature(string Name, string Clause, PdfVersion MinimumVersion, DeveloperExtensionDeclaration? Extension = null)
{
    /// <summary>Returns the feature's name with its clause, such as <c>object streams (ISO 32000-2 §7.5.7)</c>.</summary>
    /// <returns>The description.</returns>
    public override string ToString() => $"{Name} ({Clause})";
}

/// <summary>The writable features and the minimum version each needs: the table a save raises the version by.</summary>
/// <remarks>
/// <para>ISO 32000-2 §7.5.2 and §7.7.2, Table 29. One row per feature the library writes:</para>
/// <list type="table">
/// <listheader><term>Feature</term><description>Minimum version (clause)</description></listheader>
/// <item><term><see cref="FlateCompression"/></term><description>1.2 (§7.4.4): a save that compresses a stream, or <see cref="PdfDocument.EncodeStream"/> through <c>FlateDecode</c>.</description></item>
/// <item><term><see cref="Linearization"/></term><description>1.1 (Annex F, F.3.2): a save with <see cref="PdfSaveOptions.Linearize"/>, whose hint stream also counts as <see cref="FlateCompression"/> unless compression is off.</description></item>
/// <item><term><see cref="CrossReferenceStream"/></term><description>1.5 (§7.5.8)</description></item>
/// <item><term><see cref="ObjectStreams"/></term><description>1.5 (§7.5.7)</description></item>
/// <item><term><see cref="Rc4Encryption"/></term><description>1.4 (§7.6.2, Table 20, V 2)</description></item>
/// <item><term><see cref="Aes128Encryption"/></term><description>1.6 (§7.6.2, Table 20, V 4; §7.6.5, Table 25, AESV2)</description></item>
/// <item><term><see cref="Aes256Encryption"/></term><description>2.0 (§7.6.2, Table 20, V 5)</description></item>
/// <item><term><see cref="AesGcmEncryption"/></term><description>2.0 and the ISO_ extension level 32003 (ISO/TS 32003, clause 4)</description></item>
/// <item><term><see cref="IntegrityProtection"/></term><description>2.0 and the ISO_ extension level 32004 (ISO/TS 32004, clause 4)</description></item>
/// <item><term><see cref="EmbeddedFileStream"/></term><description>1.3 (§7.11.4)</description></item>
/// <item><term><see cref="EmbeddedFilesTree"/></term><description>1.4 (§7.7.4, Table 32)</description></item>
/// <item><term><see cref="PdfAOutput"/></term><description>1.4 (§14.11.5, §14.3.2; a PDF/A save, issue 201 upstream)</description></item>
/// <item><term><see cref="PdfUAOutput"/></term><description>1.5 (§14.3.2, §7.7.3.3 Table 31 <c>Tabs</c>; a PDF/UA save, issue 204 upstream)</description></item>
/// <item><term><see cref="PdfXOutput"/></term><description>1.4 (§14.11.5; a PDF/X save, issue 671 upstream)</description></item>
/// <item><term><see cref="PdfX4Output"/></term><description>1.6 (ISO 15930-7, not in the repository; a PDF/X-4 save, issue 671 upstream)</description></item>
/// <item><term><see cref="FileDescription"/></term><description>1.6 (§7.11.3, Table 43, <c>Desc</c>)</description></item>
/// <item><term><see cref="UnicodeFileName"/></term><description>1.7 (§7.11.3, Table 43, <c>UF</c>)</description></item>
/// <item><term><see cref="AssociatedFiles"/></term><description>2.0 (§14.13, <c>AF</c> and <c>AFRelationship</c>)</description></item>
/// <item><term><see cref="Collection"/></term><description>1.7 (§12.3.5, Table 153, <c>Collection</c>; §7.11.6, <c>CI</c>)</description></item>
/// <item><term><see cref="CollectionFolders"/></term><description>2.0 (§12.3.5.2, Table 159, <c>Folders</c>)</description></item>
/// <item><term><see cref="CollectionCompressedSizeField"/></term><description>2.0 (§12.3.5, Table 155, <c>CompressedSize</c>)</description></item>
/// <item><term><see cref="BoundingBoxDestinations"/></term><description>1.1 (§12.3.2.2, Table 149, <c>FitB</c>, <c>FitBH</c>, <c>FitBV</c>)</description></item>
/// <item><term><see cref="NamedDestinationsTree"/></term><description>1.2 (§12.3.2.4; §7.7.4, Table 32, <c>Dests</c>)</description></item>
/// <item><term><see cref="PageLabels"/></term><description>1.3 (§12.4.2; §7.7.2, Table 29, <c>PageLabels</c>)</description></item>
/// <item><term><see cref="OutlineItemStyle"/></term><description>1.4 (§12.3.3, Table 151, <c>C</c> and <c>F</c>)</description></item>
/// <item><term><see cref="StructureTree"/></term><description>What the tree uses, <see cref="Structure.PdfStructureTreeRoot.MinimumVersion"/>: 1.3 to 1.5 (§14.7.2, Tables 353 to 355)</description></item>
/// <item><term><see cref="StructureNamespaces"/></term><description>2.0 (§14.7.4, Table 356; Tables 354 and 355, <c>Namespaces</c>, <c>NS</c> and the other PDF 2.0 entries)</description></item>
/// <item><term><see cref="Jbig2Compression"/></term><description>1.4 (§7.4.7; §7.4.1, Table 6)</description></item>
/// <item><term><see cref="JpxCompression"/></term><description>1.5 (§7.4.9; §7.4.1, Table 6)</description></item>
/// <item><term><see cref="TransparencyParameters"/></term><description>1.4 (§11.1 NOTE; §11.6.3 and §11.6.4.4, Table 57, <c>CA</c>, <c>ca</c>, <c>BM</c>, <c>AIS</c>, <c>TK</c>)</description></item>
/// <item><term><see cref="SoftMasks"/></term><description>1.4 (§11.6.5; Table 57 and Table 87, <c>SMask</c>)</description></item>
/// <item><term><see cref="TransparencyGroups"/></term><description>1.4 (§11.6.6; Table 31 and Table 93, <c>Group</c>)</description></item>
/// <item><term><see cref="OptionalContent"/></term><description>1.5 (§8.11.1; Table 29, <c>OCProperties</c>; Tables 87, 93 and 166, <c>OC</c>)</description></item>
/// <item><term><see cref="VisibilityExpression"/></term><description>1.6 (§8.11.2.2, Table 97, <c>VE</c>)</description></item>
/// <item><term><see cref="ArtifactSubtype"/></term><description>1.7 (§14.8.2.2.2, Table 363, <c>Subtype</c>)</description></item>
/// <item><term><see cref="ArtifactSubtypes20"/></term><description>2.0 (§14.8.2.2.2, Table 363, <c>Subtype</c> PageNum, LineNum, Redaction, Bates)</description></item>
/// <item><term><see cref="Pdf20AnnotationEntries"/></term><description>2.0 (§12.5.2, Table 166, <c>ca</c>, <c>BM</c>, <c>Lang</c>, <c>CA</c> of a non-markup annotation; §12.5.6.1, Table 171, <c>Projection</c> and <c>RichMedia</c>)</description></item>
/// <item><term><see cref="AnnotationEntries11"/></term><description>1.1 (§12.5.2, Table 166, <c>F</c>, <c>M</c>; §12.5.6.2, Table 172, <c>T</c>; §12.6.4.8, URI actions)</description></item>
/// <item><term><see cref="AnnotationBorderStyle"/></term><description>1.2 (§12.5.4, Table 168, <c>BS</c>)</description></item>
/// <item><term><see cref="AnnotationTypes13"/></term><description>1.3 (§12.5.6.1, Table 171: FreeText, Line, Square, Circle, Highlight, Underline, StrikeOut, Stamp, Ink, Popup)</description></item>
/// <item><term><see cref="AnnotationTypes14"/></term><description>1.4 (Table 171, Squiggly; Table 166, <c>NM</c>; Tables 178, 180 and 181, <c>IC</c>)</description></item>
/// <item><term><see cref="AnnotationTypes15"/></term><description>1.5 (Table 171, Polygon and PolyLine; Table 172, <c>Subj</c>, <c>CreationDate</c> and <c>IRT</c>; Table 175, <c>State</c> and <c>StateModel</c>)</description></item>
/// <item><term><see cref="MeasureProperties"/></term><description>1.7 (§12.9, Tables 265 to 267, <c>VP</c> and <c>Measure</c>; Tables 178 and 181, the dimension intents; measure dictionaries are PDF 1.6, kept with the 1.7 intents)</description></item>
/// <item><term><see cref="RedactAnnotation"/></term><description>1.7 (§12.5.6.23, Table 195)</description></item>
/// <item><term><see cref="PageBoundaries"/></term><description>1.3 (§7.7.3.3, Table 31, <c>BleedBox</c>, <c>TrimBox</c>, <c>ArtBox</c>)</description></item>
/// <item><term><see cref="RenderingIntentOperator"/></term><description>1.1 (§8.4.4, Table 56, <c>ri</c>)</description></item>
/// <item><term><see cref="GraphicsStateParameters"/></term><description>1.2 (§8.4.4, Table 56, <c>gs</c>)</description></item>
/// <item><term><see cref="CieBasedColorSpace"/></term><description>1.1 (§8.6.3, Table 61: CalGray, CalRGB, Lab, Indexed)</description></item>
/// <item><term><see cref="SeparationColorSpace"/></term><description>1.2 (§8.6.6.4)</description></item>
/// <item><term><see cref="IccBasedColorSpace"/></term><description>1.3 (§8.6.5.5)</description></item>
/// <item><term><see cref="DeviceNColorSpace"/></term><description>1.3 (§8.6.6.5); <see cref="DeviceNAttributes"/> 1.6 (Table 70)</description></item>
/// <item><term><see cref="SampledFunction"/></term><description>1.2 (§7.10.2)</description></item>
/// <item><term><see cref="CalculatedFunction"/></term><description>1.3 (§7.10.3 to §7.10.5, types 2, 3 and 4)</description></item>
/// <item><term><see cref="ImageMasks"/></term><description>1.3 (§8.9.6.3 and §8.9.6.4; Table 87, an image's <c>Mask</c>)</description></item>
/// <item><term><see cref="SixteenBitImages"/></term><description>1.5 (§8.9.5.1, Table 87, <c>BitsPerComponent</c> 16)</description></item>
/// <item><term><see cref="ProgressiveDct"/></term><description>1.3 (§7.4.8, progressive JPEG in <c>DCTDecode</c>)</description></item>
/// <item><term><see cref="EmbeddedTrueTypeFont"/></term><description>1.2 (§9.7.6, Table 119, <c>Type0</c>; §9.10.3, <c>ToUnicode</c>): every <see cref="PdfDocument.EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/>.</description></item>
/// <item><term><see cref="EmbeddedCffFont"/></term><description>1.3 (§9.9, Table 124, <c>FontFile3</c> <c>CIDFontType0C</c>): <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte}, int)"/> of a program with CFF outlines.</description></item>
/// <item><term><see cref="VerticalCompositeFont"/></term><description>1.2 (§9.7.5.2, <c>Identity-V</c>; §9.7.4.3, <c>W2</c>, <c>DW2</c>): <see cref="Fonts.PdfCanvasFont.GetVerticalFont"/>.</description></item>
/// <item><term><see cref="Type3Font"/></term><description>1.0 (§9.6.4, Table 110): the Type 3 fonts that carry a color program's color glyphs (<see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte}, Fonts.ColorGlyphs)"/>).</description></item>
/// <item><term><see cref="InteractiveForm"/></term><description>1.2 (§12.7.3; §7.7.2, Table 29, <c>AcroForm</c>): every field <see cref="Forms.PdfAcroForm"/> creates.</description></item>
/// <item><term><see cref="JavaScriptActions"/></term><description>1.3 (§12.6.4.17, Table 221; §7.7.4, Table 32, <c>JavaScript</c>): <see cref="PdfDocument.CreateJavaScriptAction"/> and <see cref="PdfDocument.SetDocumentScript"/>.</description></item>
/// <item><term><see cref="AdditionalActions"/></term><description>1.2 (§12.6.3, Tables 197 and 198, <c>AA</c> of a page or an annotation)</description></item>
/// <item><term><see cref="AnnotationPageTriggers"/></term><description>1.5 (§12.6.3, Table 197, <c>PO</c>, <c>PC</c>, <c>PV</c>, <c>PI</c>)</description></item>
/// <item><term><see cref="FieldAdditionalActions"/></term><description>1.3 (§12.6.3, Table 199, a field's <c>K</c>, <c>F</c>, <c>V</c>, <c>C</c>; §12.7.3, Table 224, <c>CO</c>)</description></item>
/// <item><term><see cref="DocumentAdditionalActions"/></term><description>1.4 (§12.6.3, Table 200, the catalog's <c>AA</c>)</description></item>
/// <item><term><see cref="SignatureFields"/></term><description>1.3 (§12.7.5.5; Table 224, <c>SigFlags</c>)</description></item>
/// <item><term><see cref="FieldAlternateName"/></term><description>1.3 (§12.7.4.1, Table 226, <c>TU</c>)</description></item>
/// <item><term><see cref="FieldFlags14"/></term><description>1.4 (Tables 231 and 233: FileSelect, MultiSelect, DoNotSpellCheck, DoNotScroll)</description></item>
/// <item><term><see cref="FieldFlags15"/></term><description>1.5 (Tables 229, 231 and 233: Comb, RichText, RadiosInUnison, CommitOnSelChange)</description></item>
/// <item><term><see cref="RichTextValue"/></term><description>1.5 (§12.7.4.3, Table 228, <c>RV</c> and <c>DS</c>)</description></item>
/// <item><term><see cref="PageTabOrder"/></term><description>1.5 (§7.7.3.3, Table 31, <c>Tabs</c> <c>R</c>, <c>C</c> and <c>S</c>)</description></item>
/// <item><term><see cref="PageTabOrder20"/></term><description>2.0 (§7.7.3.3, Table 31, <c>Tabs</c> <c>A</c> and <c>W</c>)</description></item>
/// <item><term><see cref="ByteRangeSignature"/></term><description>1.3 (§12.8.3.1, Table 260, <c>adbe.pkcs7.detached</c>)</description></item>
/// <item><term><see cref="CadesSignature"/></term><description>2.0 (§12.8.3.4, <c>ETSI.CAdES.detached</c>)</description></item>
/// <item><term><see cref="LongRsaKeySignature"/></term><description>1.5 (Table 260, RSA keys of 2048 and 4096 bits)</description></item>
/// <item><term><see cref="EcdsaSignature"/></term><description>2.0 (Table 260) and the ISO_ extension level 32002 (ISO/TS 32002, clause 4)</description></item>
/// <item><term><see cref="CertificationSignature"/></term><description>1.5 (§12.8.2.2; Table 255, <c>Reference</c>; Table 263, <c>DocMDP</c>)</description></item>
/// <item><term><see cref="SignatureFieldLock"/></term><description>1.5 (§12.7.5.5, Table 235, <c>Lock</c>; §12.8.2.4)</description></item>
/// <item><term><see cref="SignatureFieldLockPermissions"/></term><description>2.0 (§12.7.5.5, Table 236, <c>P</c>)</description></item>
/// <item><term><see cref="Sha256SignatureDigest"/></term><description>1.6 (Table 260)</description></item>
/// <item><term><see cref="Sha2SignatureDigest"/></term><description>1.7 (Table 260, SHA-384 and SHA-512)</description></item>
/// <item><term><see cref="Sha3SignatureDigest"/></term><description>2.0 and the ISO_ extension level 32001 (ISO/TS 32001, clause 4 and §5.1.4)</description></item>
/// <item><term><see cref="SignatureTimestamp"/></term><description>1.6 (§12.8.3.3.1, timestamp information as an unsigned attribute)</description></item>
/// <item><term><see cref="SignatureRevocationInformation"/></term><description>1.6 (§12.8.3.3.1, revocation information as a signed attribute)</description></item>
/// <item><term><see cref="DocumentTimestamp"/></term><description>2.0 (§12.8.5; Table 255, <c>DocTimeStamp</c> and <c>ETSI.RFC3161</c>)</description></item>
/// <item><term><see cref="DocumentSecurityStore"/></term><description>2.0 (§12.8.4.3; Table 29, <c>DSS</c>; Table 261)</description></item>
/// <item><term><see cref="DeveloperExtension"/></term><description>The extension's <c>BaseVersion</c> (§7.12.4)</description></item>
/// </list>
/// <para>
/// A metadata stream needs PDF 1.4 (§14.3.2); the metadata writer creates none below it, so it never raises the version.
/// </para>
/// <para>
/// Objects copied from another document carry the rows <see cref="CarriedFeatures"/> finds in them; a row whose
/// objects can be recognised by their entries should be added there too.
/// </para>
/// <para>ISO 19005-4 §6.1.2.</para>
/// <para>ISO 32000-2 §7.12.4 and §12.8.3.1.</para>
/// </remarks>
internal static class VersionedFeatures
{
    private static readonly PdfVersion Pdf11 = new(1, 1);
    private static readonly PdfVersion Pdf12 = new(1, 2);
    private static readonly PdfVersion Pdf14 = new(1, 4);
    private static readonly PdfVersion Pdf15 = new(1, 5);
    private static readonly PdfVersion Pdf16 = new(1, 6);
    private static readonly PdfVersion Pdf20 = new(2, 0);

    /// <summary>Gets streams compressed with the <c>FlateDecode</c> filter: PDF 1.2.</summary>
    public static VersionedFeature FlateCompression { get; } = new("FlateDecode compression", "ISO 32000-2 §7.4.4", Pdf12);

    /// <summary>Gets a linearized file (Annex F): PDF 1.1, the first version linearization may be applied to (F.3.2).</summary>
    public static VersionedFeature Linearization { get; } = new("linearization", "ISO 32000-2 Annex F, F.3.2", Pdf11);

    /// <summary>Gets a cross-reference stream: PDF 1.5.</summary>
    public static VersionedFeature CrossReferenceStream { get; } = new("a cross-reference stream", "ISO 32000-2 §7.5.8", Pdf15);

    /// <summary>Gets object streams: PDF 1.5.</summary>
    public static VersionedFeature ObjectStreams { get; } = new("object streams", "ISO 32000-2 §7.5.7", Pdf15);

    /// <summary>Gets new RC4 encryption with a 128-bit key (V 2, R 3): PDF 1.4.</summary>
    public static VersionedFeature Rc4Encryption { get; } = new("RC4 encryption with a 128-bit key (V 2)", "ISO 32000-2 §7.6.2, Table 20", Pdf14);

    /// <summary>Gets new AES-128 encryption (V 4, R 4, <c>AESV2</c>): PDF 1.6.</summary>
    public static VersionedFeature Aes128Encryption { get; } = new("AES-128 encryption (V 4, AESV2)", "ISO 32000-2 §7.6.5, Table 25", Pdf16);

    /// <summary>Gets new AES-256 encryption (V 5, R 6): PDF 2.0.</summary>
    public static VersionedFeature Aes256Encryption { get; } = new("AES-256 encryption (V 5)", "ISO 32000-2 §7.6.2, Table 20", Pdf20);

    /// <summary>Gets AES-GCM encryption (V 6, R 7), new or kept from the document: PDF 2.0 and the ISO_ extension level 32003.</summary>
    public static VersionedFeature AesGcmEncryption { get; } = new(
        "AES-GCM encryption (V 6)",
        "ISO/TS 32003, clause 4",
        Pdf20,
        new DeveloperExtensionDeclaration(KnownNames.IsoPrefix, Pdf20, 32003, ":2023", "https://www.iso.org/standard/45876.html"));

    /// <summary>
    /// Gets an integrity MAC (a PDF MAC token in the trailer's <c>AuthCode</c>), new or recomputed for the document's own: PDF 2.0
    /// (ISO/TS 32004 clause 4: documents using it "shall conform to ISO 32000-2") and the ISO_ extension level 32004.
    /// </summary>
    public static VersionedFeature IntegrityProtection { get; } = new(
        "an integrity MAC (PDF MAC token)",
        "ISO/TS 32004, clause 4",
        Pdf20,
        new DeveloperExtensionDeclaration(KnownNames.IsoPrefix, Pdf20, 32004, ":2024", "https://www.iso.org/standard/45877.html"));

    /// <summary>Gets embedded file streams: PDF 1.3.</summary>
    public static VersionedFeature EmbeddedFileStream { get; } = new("an embedded file stream", "ISO 32000-2 §7.11.4", new PdfVersion(1, 3));

    /// <summary>An output intent (§14.11.5, Table 401).</summary>
    public static VersionedFeature OutputIntent { get; } = new("an output intent (OutputIntents)", "ISO 32000-2 §14.11.5", Pdf14);

    /// <summary>A page's own output intents (§14.11.5; Table 31, <c>OutputIntents</c>): PDF 2.0.</summary>
    public static VersionedFeature PageOutputIntent { get; } = new("a page's own output intent (OutputIntents)", "ISO 32000-2 §14.11.5; §7.7.3.3, Table 31", Pdf20);

    /// <summary>Gets what a PDF/A save writes, an output intent (§14.11.5) and a metadata stream (§14.3.2): PDF 1.4.</summary>
    public static VersionedFeature PdfAOutput { get; } = new("PDF/A output (an output intent and a metadata stream)", "ISO 32000-2 §14.11.5, §14.3.2", Pdf14);

    /// <summary>
    /// Gets what a PDF/A-4 save needs beyond <see cref="PdfAOutput"/>, a <c>%PDF-2.n</c> header (ISO 19005-4, veraPDF rule 6.1.2-1):
    /// PDF 2.0.
    /// </summary>
    public static VersionedFeature PdfA4Output { get; } = new("PDF/A-4 output (a PDF 2.0 header)", "ISO 32000-2 §7.5.2", Pdf20);

    /// <summary>
    /// Gets what a PDF/UA-2 or Well-Tagged PDF save needs beyond <see cref="PdfUAOutput"/>: a file of ISO 32000-2, whose structure is
    /// that of PDF 2.0 (ISO 14289-2 §6.1; WTPDF 1.0 §6.2), written with a PDF 2.0 header: PDF 2.0.
    /// </summary>
    public static VersionedFeature PdfUA2Output { get; } = new("PDF/UA-2 or Well-Tagged PDF output (a PDF 2.0 file)", "ISO 32000-2 §7.5.2; ISO 14289-2 §6.1", Pdf20);

    /// <summary>Gets what a PDF/X save writes, a <c>GTS_PDFX</c> output intent (§14.11.5, Table 401): PDF 1.4.</summary>
    public static VersionedFeature PdfXOutput { get; } = new("PDF/X output (a GTS_PDFX output intent)", "ISO 32000-2 §14.11.5", Pdf14);

    /// <summary>
    /// Gets what a PDF/X-4 save needs beyond <see cref="PdfXOutput"/>, a file of PDF 1.6 or later (ISO 15930-7, not in the repository,
    /// issue 671 upstream): PDF 1.6.
    /// </summary>
    public static VersionedFeature PdfX4Output { get; } = new("PDF/X-4 output (a PDF 1.6 file)", "ISO 32000-2 §7.5.2; ISO 15930-7", Pdf16);

    /// <summary>Gets what a PDF/UA save writes, a metadata stream (§14.3.2) and pages' <c>Tabs</c> (§7.7.3.3, Table 31): PDF 1.5.</summary>
    public static VersionedFeature PdfUAOutput { get; } = new("PDF/UA output (a metadata stream and the pages' Tabs order)", "ISO 32000-2 §14.3.2, §7.7.3.3", Pdf15);

    /// <summary>Gets the name dictionary's <c>EmbeddedFiles</c> tree: PDF 1.4.</summary>
    public static VersionedFeature EmbeddedFilesTree { get; } = new("the EmbeddedFiles name tree", "ISO 32000-2 §7.7.4, Table 32", Pdf14);

    /// <summary>Gets a file specification's <c>Desc</c>: PDF 1.6.</summary>
    public static VersionedFeature FileDescription { get; } = new("a file specification's description (Desc)", "ISO 32000-2 §7.11.3, Table 43", Pdf16);

    /// <summary>Gets a file specification's <c>UF</c>: PDF 1.7.</summary>
    public static VersionedFeature UnicodeFileName { get; } = new("a file specification's Unicode file name (UF)", "ISO 32000-2 §7.11.3, Table 43", new PdfVersion(1, 7));

    /// <summary>Gets associated files (<c>AF</c>, <c>AFRelationship</c>): PDF 2.0.</summary>
    public static VersionedFeature AssociatedFiles { get; } = new("associated files (AF, AFRelationship)", "ISO 32000-2 §14.13", Pdf20);

    /// <summary>Gets a portable collection (<c>Collection</c>, with its schema, sort and collection items): PDF 1.7.</summary>
    public static VersionedFeature Collection { get; } = new("a portable collection (Collection, CI)", "ISO 32000-2 §12.3.5, Table 153; §7.11.6", new PdfVersion(1, 7));

    /// <summary>Gets a portable collection's folders (<c>Folders</c>): PDF 2.0.</summary>
    public static VersionedFeature CollectionFolders { get; } = new("a portable collection's folders (Folders)", "ISO 32000-2 §12.3.5.2, Table 159", Pdf20);

    /// <summary>Gets a collection schema field of subtype <c>CompressedSize</c>: PDF 2.0.</summary>
    public static VersionedFeature CollectionCompressedSizeField { get; } = new("a collection field of subtype CompressedSize", "ISO 32000-2 §12.3.5, Table 155", Pdf20);

    /// <summary>Gets an unencrypted wrapper document (an encrypted payload, <c>EP</c>, presented by a hidden collection): PDF 2.0.</summary>
    public static VersionedFeature UnencryptedWrapper { get; } = new("an unencrypted wrapper document (EP, AFRelationship EncryptedPayload)", "ISO 32000-2 §7.6.7, Table 28", Pdf20);

    /// <summary>Gets <c>FitB</c>, <c>FitBH</c> and <c>FitBV</c> destinations: PDF 1.1.</summary>
    public static VersionedFeature BoundingBoxDestinations { get; } = new("a FitB, FitBH or FitBV destination", "ISO 32000-2 §12.3.2.2, Table 149", Pdf11);

    /// <summary>Gets the name dictionary's <c>Dests</c> tree, destinations named by strings: PDF 1.2.</summary>
    public static VersionedFeature NamedDestinationsTree { get; } = new("the Dests name tree (destinations named by strings)", "ISO 32000-2 §12.3.2.4", Pdf12);

    /// <summary>Gets page labels (<c>PageLabels</c>): PDF 1.3.</summary>
    public static VersionedFeature PageLabels { get; } = new("page labels (PageLabels)", "ISO 32000-2 §12.4.2", new PdfVersion(1, 3));

    /// <summary>Gets an outline item's colour or style flags (<c>C</c>, <c>F</c>): PDF 1.4.</summary>
    public static VersionedFeature OutlineItemStyle { get; } = new("an outline item's colour or style flags (C, F)", "ISO 32000-2 §12.3.3, Table 151", Pdf14);

    /// <summary>Gets structure namespaces (<c>Namespaces</c>, <c>NS</c>) and the other PDF 2.0 entries of a structure tree: PDF 2.0.</summary>
    public static VersionedFeature StructureNamespaces { get; } = new(
        "structure namespaces or other PDF 2.0 structure entries (Namespaces, NS, Ref, AF, Phoneme, PronunciationLexicon)",
        "ISO 32000-2 §14.7.4, Table 356; Tables 354 and 355",
        Pdf20);

    /// <summary>Gets streams compressed with the <c>JBIG2Decode</c> filter: PDF 1.4.</summary>
    public static VersionedFeature Jbig2Compression { get; } = new("JBIG2Decode compression", "ISO 32000-2 §7.4.7, Table 6", Pdf14);

    /// <summary>Gets streams compressed with the <c>JPXDecode</c> filter: PDF 1.5.</summary>
    public static VersionedFeature JpxCompression { get; } = new("JPXDecode compression", "ISO 32000-2 §7.4.9, Table 6", Pdf15);

    /// <summary>
    /// Gets the transparency parameters of a graphics state parameter dictionary (<c>CA</c>, <c>ca</c>, <c>BM</c>, <c>AIS</c>,
    /// <c>TK</c>), also a markup annotation's <c>CA</c>: PDF 1.4.
    /// </summary>
    public static VersionedFeature TransparencyParameters { get; } = new(
        "transparency parameters (CA, ca, BM, AIS, TK)", "ISO 32000-2 §11.6.3 and §11.6.4.4, Table 57", Pdf14);

    /// <summary>Gets soft masks: a graphics state's or an image's <c>SMask</c>, and soft-mask dictionaries: PDF 1.4.</summary>
    public static VersionedFeature SoftMasks { get; } = new("a soft mask (SMask)", "ISO 32000-2 §11.6.5; Tables 57 and 87", Pdf14);

    /// <summary>Gets transparency groups: a form's or a page's <c>Group</c> of subtype <c>Transparency</c>: PDF 1.4.</summary>
    public static VersionedFeature TransparencyGroups { get; } = new("a transparency group (Group)", "ISO 32000-2 §11.6.6; Tables 31 and 93", Pdf14);

    /// <summary>
    /// Gets optional content: groups (<c>OCG</c>), membership dictionaries (<c>OCMD</c>), an <c>OC</c> entry and the catalog's
    /// <c>OCProperties</c>: PDF 1.5.
    /// </summary>
    public static VersionedFeature OptionalContent { get; } = new("optional content (OCG, OCMD, OC, OCProperties)", "ISO 32000-2 §8.11; Table 29", Pdf15);

    /// <summary>Gets an optional content membership dictionary's visibility expression (<c>VE</c>): PDF 1.6.</summary>
    public static VersionedFeature VisibilityExpression { get; } = new("an optional content visibility expression (VE)", "ISO 32000-2 §8.11.2.2, Table 97", Pdf16);

    /// <summary>Gets an artifact property list's <c>Subtype</c>: PDF 1.7.</summary>
    public static VersionedFeature ArtifactSubtype { get; } = new("an artifact subtype (Subtype)", "ISO 32000-2 §14.8.2.2.2, Table 363", new PdfVersion(1, 7));

    /// <summary>Gets the PDF 2.0 artifact subtypes <c>PageNum</c>, <c>LineNum</c>, <c>Redaction</c> and <c>Bates</c>: PDF 2.0.</summary>
    public static VersionedFeature ArtifactSubtypes20 { get; } = new("a PDF 2.0 artifact subtype (PageNum, LineNum, Redaction, Bates)", "ISO 32000-2 §14.8.2.2.2, Table 363", Pdf20);

    /// <summary>
    /// Gets the PDF 2.0 annotation entries: <c>ca</c>, <c>BM</c> and <c>Lang</c>, <c>CA</c> of a non-markup annotation, and the
    /// <c>Projection</c> and <c>RichMedia</c> types: PDF 2.0.
    /// </summary>
    public static VersionedFeature Pdf20AnnotationEntries { get; } = new(
        "PDF 2.0 annotation entries (ca, BM, Lang, CA of a non-markup annotation, Projection and RichMedia types)",
        "ISO 32000-2 §12.5.2, Table 166; §12.5.6.1, Table 171",
        Pdf20);

    /// <summary>Gets an annotation's flags and modification date (<c>F</c>, <c>M</c>), a markup annotation's title (<c>T</c>) and a URI action: PDF 1.1.</summary>
    public static VersionedFeature AnnotationEntries11 { get; } = new(
        "an annotation's flags, modification date or title (F, M, T) or a URI action",
        "ISO 32000-2 §12.5.2, Table 166; §12.5.6.2, Table 172; §12.6.4.8",
        Pdf11);

    /// <summary>Gets an annotation's border style dictionary (<c>BS</c>): PDF 1.2.</summary>
    public static VersionedFeature AnnotationBorderStyle { get; } = new("an annotation's border style dictionary (BS)", "ISO 32000-2 §12.5.4, Table 168", Pdf12);

    /// <summary>Gets the annotation types of PDF 1.3: FreeText, Line, Square, Circle, Highlight, Underline, StrikeOut, Stamp, Ink, Popup and FileAttachment.</summary>
    public static VersionedFeature AnnotationTypes13 { get; } = new(
        "a FreeText, Line, Square, Circle, Highlight, Underline, StrikeOut, Stamp, Ink, Popup or FileAttachment annotation",
        "ISO 32000-2 §12.5.6.1, Table 171",
        new PdfVersion(1, 3));

    /// <summary>Gets the Squiggly annotation type, an annotation name (<c>NM</c>) and an interior colour (<c>IC</c>): PDF 1.4.</summary>
    public static VersionedFeature AnnotationTypes14 { get; } = new(
        "a Squiggly annotation, an annotation name (NM) or an interior colour (IC)",
        "ISO 32000-2 §12.5.6.1, Table 171; §12.5.2, Table 166; Tables 178, 180 and 181",
        Pdf14);

    /// <summary>
    /// Gets the Polygon, PolyLine and Caret annotation types, a markup annotation's subject, creation date and reply target
    /// (<c>Subj</c>, <c>CreationDate</c>, <c>IRT</c>) and a text annotation's state (<c>State</c>, <c>StateModel</c>): PDF 1.5.
    /// </summary>
    public static VersionedFeature AnnotationTypes15 { get; } = new(
        "a Polygon, PolyLine or Caret annotation, a markup annotation's subject, creation date or reply target (Subj, CreationDate, IRT), or an annotation state (State, StateModel)",
        "ISO 32000-2 §12.5.6.1, Table 171; §12.5.6.2, Table 172; §12.5.6.3, Table 174; §12.5.6.4, Table 175",
        Pdf15);

    /// <summary>Gets the Redact annotation type: PDF 1.7.</summary>
    public static VersionedFeature RedactAnnotation { get; } = new("a Redact annotation", "ISO 32000-2 §12.5.6.23, Table 195", new PdfVersion(1, 7));

    /// <summary>Gets measurement properties (a viewport, a measure dictionary) and the dimension intents of lines, polylines and polygons: PDF 1.7.</summary>
    public static VersionedFeature MeasureProperties { get; } = new(
        "measurement properties (a page's VP, an annotation's Measure, the LineDimension, PolyLineDimension and PolygonDimension intents)",
        "ISO 32000-2 §12.9, Tables 265 to 267; Tables 178 and 181",
        new PdfVersion(1, 7));

    /// <summary>Gets the <c>BleedBox</c>, <c>TrimBox</c> and <c>ArtBox</c> page boundaries: PDF 1.3.</summary>
    public static VersionedFeature PageBoundaries { get; } = new("a page's BleedBox, TrimBox or ArtBox", "ISO 32000-2 §7.7.3.3, Table 31", new PdfVersion(1, 3));

    /// <summary>Gets the <c>ri</c> operator: PDF 1.1.</summary>
    public static VersionedFeature RenderingIntentOperator { get; } = new("the rendering intent operator (ri)", "ISO 32000-2 §8.4.4, Table 56", Pdf11);

    /// <summary>Gets graphics state parameter dictionaries and the <c>gs</c> operator: PDF 1.2.</summary>
    public static VersionedFeature GraphicsStateParameters { get; } = new("a graphics state parameter dictionary (gs)", "ISO 32000-2 §8.4.4, Table 56", Pdf12);

    /// <summary>Gets the CIE-based spaces CalGray, CalRGB and Lab, and Indexed spaces: PDF 1.1.</summary>
    public static VersionedFeature CieBasedColorSpace { get; } = new("a CalGray, CalRGB, Lab or Indexed colour space", "ISO 32000-2 §8.6.3, Table 61", Pdf11);

    /// <summary>Gets Separation colour spaces: PDF 1.2.</summary>
    public static VersionedFeature SeparationColorSpace { get; } = new("a Separation colour space", "ISO 32000-2 §8.6.6.4", Pdf12);

    /// <summary>Gets ICCBased colour spaces: PDF 1.3.</summary>
    public static VersionedFeature IccBasedColorSpace { get; } = new("an ICCBased colour space", "ISO 32000-2 §8.6.5.5", new PdfVersion(1, 3));

    /// <summary>Gets DeviceN colour spaces: PDF 1.3.</summary>
    public static VersionedFeature DeviceNColorSpace { get; } = new("a DeviceN colour space", "ISO 32000-2 §8.6.6.5", new PdfVersion(1, 3));

    /// <summary>Gets a DeviceN colour space's attributes dictionary: PDF 1.6.</summary>
    public static VersionedFeature DeviceNAttributes { get; } = new("a DeviceN colour space's attributes dictionary", "ISO 32000-2 §8.6.6.5, Table 70", Pdf16);

    /// <summary>Gets sampled (type 0) functions: PDF 1.2.</summary>
    public static VersionedFeature SampledFunction { get; } = new("a sampled function (FunctionType 0)", "ISO 32000-2 §7.10.2", Pdf12);

    /// <summary>Gets exponential, stitching and PostScript calculator functions (types 2, 3 and 4): PDF 1.3.</summary>
    public static VersionedFeature CalculatedFunction { get; } = new("an exponential, stitching or PostScript calculator function (FunctionType 2, 3 or 4)", "ISO 32000-2 §7.10.3 to §7.10.5", new PdfVersion(1, 3));

    /// <summary>Gets shadings: the <c>sh</c> operator, <c>Shading</c> resources and shading patterns (PatternType 2): PDF 1.3.</summary>
    public static VersionedFeature Shadings { get; } = new("a shading (sh, Shading resources, shading patterns)", "ISO 32000-2 §8.7.4.3, Table 77; §8.7.4.2, Table 76", new PdfVersion(1, 3));

    /// <summary>Gets the Pattern colour space and tiling patterns (PatternType 1): PDF 1.2.</summary>
    public static VersionedFeature PatternColorSpace { get; } = new("a Pattern colour space or tiling pattern", "ISO 32000-2 §8.6.3, Table 61; §8.7.3.1, Table 74", Pdf12);

    /// <summary>Gets an image's <c>Mask</c> entry, an explicit mask or a colour key mask: PDF 1.3.</summary>
    public static VersionedFeature ImageMasks { get; } = new(
        "an image's Mask entry (explicit or colour key masking)", "ISO 32000-2 §8.9.6.3 and §8.9.6.4; Table 87", new PdfVersion(1, 3));

    /// <summary>Gets images of 16 bits per component: PDF 1.5.</summary>
    public static VersionedFeature SixteenBitImages { get; } = new("16 bits per image component", "ISO 32000-2 §8.9.5.1, Table 87", Pdf15);

    /// <summary>Gets progressive JPEG data in a <c>DCTDecode</c> stream: PDF 1.3.</summary>
    public static VersionedFeature ProgressiveDct { get; } = new("progressive JPEG (DCTDecode)", "ISO 32000-2 §7.4.8", new PdfVersion(1, 3));

    /// <summary>Returns the feature a colour space stands for (§8.6.3, Table 61), or <see langword="null"/> for a device space (PDF 1.0).</summary>
    /// <param name="space">The space.</param>
    /// <returns>The feature.</returns>
    public static VersionedFeature? ColorSpace(Graphics.PdfColorSpace space) => space.Family switch
    {
        Graphics.PdfColorSpaceFamily.CalGray or Graphics.PdfColorSpaceFamily.CalRgb or Graphics.PdfColorSpaceFamily.Lab
            or Graphics.PdfColorSpaceFamily.Indexed => CieBasedColorSpace,
        Graphics.PdfColorSpaceFamily.Separation => SeparationColorSpace,
        Graphics.PdfColorSpaceFamily.Pattern => PatternColorSpace,
        Graphics.PdfColorSpaceFamily.IccBased => IccBasedColorSpace,
        Graphics.PdfColorSpaceFamily.DeviceN => space.MinimumVersion > new PdfVersion(1, 3) ? DeviceNAttributes : DeviceNColorSpace,
        _ => null,
    };

    /// <summary>Gets an embedded TrueType program as a Type 0 font (CIDFontType2, <c>Identity-H</c>, <c>ToUnicode</c>): PDF 1.2.</summary>
    public static VersionedFeature EmbeddedTrueTypeFont { get; } = new(
        "an embedded TrueType Type 0 font (CIDFontType2, Identity-H, ToUnicode)", "ISO 32000-2 §9.7.6, Table 119; §9.10.3", Pdf12);

    /// <summary>Gets an embedded CFF program as a Type 0 font (CIDFontType0, <c>FontFile3</c> <c>CIDFontType0C</c>): PDF 1.3.</summary>
    public static VersionedFeature EmbeddedCffFont { get; } = new(
        "an embedded CFF Type 0 font (CIDFontType0, FontFile3 CIDFontType0C)", "ISO 32000-2 §9.9, Table 124", new PdfVersion(1, 3));

    /// <summary>Gets the vertical variant of an embedded font (Type 0, <c>Identity-V</c>, <c>W2</c>, <c>DW2</c>): PDF 1.2.</summary>
    public static VersionedFeature VerticalCompositeFont { get; } = new(
        "a vertical Type 0 font (Identity-V, W2, DW2)", "ISO 32000-2 §9.7.5.2, Table 116; §9.7.4.3", Pdf12);
    /// <summary>Gets a Type 3 font whose glyph procedures draw a color program's color glyphs: PDF 1.0.</summary>
    public static VersionedFeature Type3Font { get; } = new("a Type 3 font (color glyphs)", "ISO 32000-2 §9.6.4, Table 110", new PdfVersion(1, 0));

    /// <summary>Gets an interactive form (<c>AcroForm</c>) with its fields, widget annotations and their appearance characteristics: PDF 1.2.</summary>
    public static VersionedFeature InteractiveForm { get; } = new(
        "an interactive form (AcroForm) with fields and widget annotations", "ISO 32000-2 §12.7.3; §7.7.2, Table 29", Pdf12);

    /// <summary>Gets an ECMAScript action (<c>S</c> <c>JavaScript</c>) and the name dictionary's <c>JavaScript</c> tree: PDF 1.3.</summary>
    public static VersionedFeature JavaScriptActions { get; } = new(
        "ECMAScript actions (S JavaScript) and the JavaScript name tree", "ISO 32000-2 §12.6.4.17, Table 221; §7.7.4, Table 32", new PdfVersion(1, 3));

    /// <summary>Gets a page's or an annotation's additional-actions dictionary (<c>AA</c>): PDF 1.2.</summary>
    public static VersionedFeature AdditionalActions { get; } = new(
        "a page's or an annotation's additional actions (AA)", "ISO 32000-2 §12.6.3, Tables 197 and 198", Pdf12);

    /// <summary>Gets an annotation's page triggers (<c>PO</c>, <c>PC</c>, <c>PV</c>, <c>PI</c>): PDF 1.5.</summary>
    public static VersionedFeature AnnotationPageTriggers { get; } = new(
        "an annotation's page triggers (PO, PC, PV, PI)", "ISO 32000-2 §12.6.3, Table 197", Pdf15);

    /// <summary>Gets a form field's triggers (<c>K</c>, <c>F</c>, <c>V</c>, <c>C</c>) and the interactive form's calculation order (<c>CO</c>): PDF 1.3.</summary>
    public static VersionedFeature FieldAdditionalActions { get; } = new(
        "a form field's additional actions (K, F, V, C) and the calculation order (CO)", "ISO 32000-2 §12.6.3, Table 199; §12.7.3, Table 224", new PdfVersion(1, 3));

    /// <summary>Gets the document's additional-actions dictionary (the catalog's <c>AA</c>): PDF 1.4.</summary>
    public static VersionedFeature DocumentAdditionalActions { get; } = new(
        "the document's additional actions (WC, WS, DS, WP, DP)", "ISO 32000-2 §12.6.3, Table 200", Pdf14);

    /// <summary>Gets signature fields (<c>FT</c> <c>Sig</c>) and the interactive form's <c>SigFlags</c>: PDF 1.3.</summary>
    public static VersionedFeature SignatureFields { get; } = new(
        "signature fields (FT Sig, SigFlags)", "ISO 32000-2 §12.7.5.5; §12.7.3, Table 224", new PdfVersion(1, 3));

    /// <summary>Gets a field's alternative name (<c>TU</c>): PDF 1.3.</summary>
    public static VersionedFeature FieldAlternateName { get; } = new(
        "a field's alternative name (TU)", "ISO 32000-2 §12.7.4.1, Table 226", new PdfVersion(1, 3));

    /// <summary>Gets the PDF 1.4 field flags: FileSelect, MultiSelect, DoNotSpellCheck and DoNotScroll.</summary>
    public static VersionedFeature FieldFlags14 { get; } = new(
        "the field flags FileSelect, MultiSelect, DoNotSpellCheck or DoNotScroll", "ISO 32000-2 §12.7.5.3, Table 231; §12.7.5.4, Table 233", Pdf14);

    /// <summary>Gets the PDF 1.5 field flags: Comb, RichText, RadiosInUnison and CommitOnSelChange.</summary>
    public static VersionedFeature FieldFlags15 { get; } = new(
        "the field flags Comb, RichText, RadiosInUnison or CommitOnSelChange",
        "ISO 32000-2 §12.7.5.2.4, Table 229; §12.7.5.3, Table 231; §12.7.5.4, Table 233",
        Pdf15);

    /// <summary>Gets a field's rich text value and default style (<c>RV</c>, <c>DS</c>): PDF 1.5.</summary>
    public static VersionedFeature RichTextValue { get; } = new("a field's rich text value (RV, DS)", "ISO 32000-2 §12.7.4.3, Table 228", Pdf15);

    /// <summary>Gets a page's tab order in rows, columns or structure order (<c>Tabs</c> <c>R</c>, <c>C</c>, <c>S</c>): PDF 1.5.</summary>
    public static VersionedFeature PageTabOrder { get; } = new("a page's tab order (Tabs R, C or S)", "ISO 32000-2 §7.7.3.3, Table 31; §12.5.1", Pdf15);

    /// <summary>Gets a page's tab order in annotations array or widget order (<c>Tabs</c> <c>A</c>, <c>W</c>): PDF 2.0.</summary>
    public static VersionedFeature PageTabOrder20 { get; } = new("a page's tab order (Tabs A or W)", "ISO 32000-2 §7.7.3.3, Table 31; §12.5.1", Pdf20);

    /// <summary>Gets a byte range signature (a signature dictionary with <c>ByteRange</c> and a CMS <c>Contents</c>): PDF 1.3.</summary>
    public static VersionedFeature ByteRangeSignature { get; } = new("a byte range signature (adbe.pkcs7.detached)", "ISO 32000-2 §12.8.3.1, Table 260", new PdfVersion(1, 3));

    /// <summary>Gets a PAdES signature, sub-filter <c>ETSI.CAdES.detached</c>: PDF 2.0.</summary>
    public static VersionedFeature CadesSignature { get; } = new("a PAdES signature (ETSI.CAdES.detached)", "ISO 32000-2 §12.8.3.4; Table 260", Pdf20);

    /// <summary>Gets an RSA signature with a key longer than 1024 bits: PDF 1.5.</summary>
    public static VersionedFeature LongRsaKeySignature { get; } = new("an RSA signature with a key over 1024 bits", "ISO 32000-2 §12.8.3.1, Table 260", Pdf15);

    /// <summary>Gets an ECDSA signature: PDF 2.0 and the ISO_ extension level 32002 for the curves of ISO/TS 32002 Table 3.</summary>
    public static VersionedFeature EcdsaSignature { get; } = new(
        "an ECDSA signature",
        "ISO 32000-2 §12.8.3.1, Table 260; ISO/TS 32002, clause 4 and §5.1.3",
        Pdf20,
        new DeveloperExtensionDeclaration(KnownNames.IsoPrefix, Pdf20, 32002, ":2022", "https://www.iso.org/standard/45875.html"));

    /// <summary>Gets a certification signature: a DocMDP signature reference and the catalog's <c>Perms</c>, PDF 1.5.</summary>
    public static VersionedFeature CertificationSignature { get; } = new("a certification signature (DocMDP)", "ISO 32000-2 §12.8.2.2; Tables 255, 256, 257 and 263", Pdf15);

    /// <summary>Gets a signature field lock dictionary and the FieldMDP signature reference copied from it: PDF 1.5.</summary>
    public static VersionedFeature SignatureFieldLock { get; } = new("a signature field lock (FieldMDP)", "ISO 32000-2 §12.7.5.5, Tables 235 and 236; §12.8.2.4", Pdf15);

    /// <summary>Gets a signature field lock dictionary's <c>P</c> entry: PDF 2.0.</summary>
    public static VersionedFeature SignatureFieldLockPermissions { get; } = new("the permissions of a signature field lock", "ISO 32000-2 §12.7.5.5, Table 236, P", Pdf20);

    /// <summary>Gets a signature with a SHA-256 digest: PDF 1.6.</summary>
    public static VersionedFeature Sha256SignatureDigest { get; } = new("a SHA-256 signature digest", "ISO 32000-2 §12.8.3.1, Table 260", Pdf16);

    /// <summary>Gets a signature with a SHA-384 or SHA-512 digest: PDF 1.7.</summary>
    public static VersionedFeature Sha2SignatureDigest { get; } = new("a SHA-384 or SHA-512 signature digest", "ISO 32000-2 §12.8.3.1, Table 260", new PdfVersion(1, 7));

    /// <summary>Gets a signature with a SHA3-256, SHA3-384 or SHA3-512 digest: PDF 2.0 and the ISO_ extension level 32001.</summary>
    public static VersionedFeature Sha3SignatureDigest { get; } = new(
        "a SHA-3 signature digest",
        "ISO/TS 32001, clause 4 and §5.1.4",
        Pdf20,
        new DeveloperExtensionDeclaration(KnownNames.IsoPrefix, Pdf20, 32001, ":2022", "https://www.iso.org/standard/45874.html"));

    /// <summary>Gets a signature time-stamp token as an unsigned attribute of a CMS signature (RFC 3161 Appendix A): PDF 1.6.</summary>
    public static VersionedFeature SignatureTimestamp { get; } = new("a signature time-stamp token", "ISO 32000-2 §12.8.3.3.1", Pdf16);

    /// <summary>Gets revocation information as the adbe-revocationInfoArchival signed attribute of a CMS signature (§12.8.3.3.2): PDF 1.6.</summary>
    public static VersionedFeature SignatureRevocationInformation { get; } = new("revocation information in a signature", "ISO 32000-2 §12.8.3.3.1 and §12.8.3.3.2", Pdf16);

    /// <summary>Gets a document timestamp, a <c>DocTimeStamp</c> signature dictionary with sub-filter <c>ETSI.RFC3161</c>: PDF 2.0.</summary>
    public static VersionedFeature DocumentTimestamp { get; } = new("a document timestamp (ETSI.RFC3161)", "ISO 32000-2 §12.8.5; §12.8.1, Table 255", Pdf20);

    /// <summary>Gets a document security store, the catalog's <c>DSS</c> dictionary (§12.8.4.3, Table 261): PDF 2.0.</summary>
    public static VersionedFeature DocumentSecurityStore { get; } = new("a document security store (DSS)", "ISO 32000-2 §12.8.4.3; Table 29, Table 261", Pdf20);

    /// <summary>Returns the feature a filter's encoding stands for, or <see langword="null"/> when it has no version row.</summary>
    /// <param name="filter">A filter name.</param>
    /// <returns><see cref="FlateCompression"/>, <see cref="Jbig2Compression"/>, <see cref="JpxCompression"/> or <see langword="null"/>.</returns>
    public static VersionedFeature? Filter(CosName filter) =>
        Filters.FilterNames.FlateDecode.Equals(filter) ? FlateCompression
        : Filters.FilterNames.Jbig2Decode.Equals(filter) ? Jbig2Compression
        : Filters.FilterNames.JpxDecode.Equals(filter) ? JpxCompression
        : null;

    /// <summary>Returns the feature a structure tree stands for: the lowest version that has everything it uses.</summary>
    /// <param name="minimum">The tree's <see cref="Structure.PdfStructureTreeRoot.MinimumVersion"/>.</param>
    /// <returns><see cref="StructureNamespaces"/> for PDF 2.0; otherwise the structure tree and its entries at <paramref name="minimum"/>.</returns>
    public static VersionedFeature StructureTree(PdfVersion minimum) => minimum >= Pdf20
        ? StructureNamespaces
        : new("a structure tree and its entries (StructTreeRoot, MarkInfo, Lang, ActualText, E)", "ISO 32000-2 §14.7.2, Tables 353 to 355", minimum);

    /// <summary>Returns the feature a developer extension the document declares stands for: the version it extends (§7.12.4).</summary>
    /// <param name="prefix">The extension's prefix.</param>
    /// <param name="level">The extension level, or <see langword="null"/> when missing.</param>
    /// <param name="baseVersion">The extension's <c>BaseVersion</c>.</param>
    /// <returns>The feature.</returns>
    public static VersionedFeature DeveloperExtension(CosName prefix, int? level, PdfVersion baseVersion) => new(
        level is { } value
            ? string.Create(CultureInfo.InvariantCulture, $"the {prefix.Value} developer extension level {value}")
            : $"the {prefix.Value} developer extension",
        "ISO 32000-2 §7.12.4",
        baseVersion);
}
