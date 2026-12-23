using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Signatures;

/// <summary>
/// A legal attestation dictionary: the author's count of the content that may make the document render unexpectedly, and the author's
/// explanation of it, written when a document is certified.
/// </summary>
/// <remarks>
/// ISO 32000-2 §12.8.7, Table 264: the value of the catalog's <c>Legal</c> entry. A live view over the dictionary. The counts are the
/// author's claims: nothing here recounts the document. An entry of the wrong type reads as absent with a
/// <c>CatalogEntryInvalid</c> diagnostic.
/// </remarks>
public sealed class PdfLegalAttestation
{
    private static readonly CosName OptionalContentName = new("OptionalContent");
    private static readonly CosName AttestationName = new("Attestation");

    private readonly DictionaryView _view;

    internal PdfLegalAttestation(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        Dictionary = dictionary;
        _view = new DictionaryView(document, dictionary, reference);
    }

    /// <summary>Gets the legal attestation dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the number of ECMAScript actions (<c>JavaScriptActions</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.17.</remarks>
    public int? JavaScriptActions => Count("JavaScriptActions");

    /// <summary>Gets the number of launch actions (<c>LaunchActions</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.6.</remarks>
    public int? LaunchActions => Count("LaunchActions");

    /// <summary>Gets the number of URI actions (<c>URIActions</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.8.</remarks>
    public int? UriActions => Count("URIActions");

    /// <summary>Gets the number of movie actions (<c>MovieActions</c>, deprecated in PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.10.</remarks>
    public int? MovieActions => Count("MovieActions");

    /// <summary>Gets the number of sound actions (<c>SoundActions</c>, deprecated in PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.9.</remarks>
    public int? SoundActions => Count("SoundActions");

    /// <summary>Gets the number of hide actions (<c>HideAnnotationActions</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.11.</remarks>
    public int? HideAnnotationActions => Count("HideAnnotationActions");

    /// <summary>Gets the number of remote go-to actions (<c>GoToRemoteActions</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.6.4.3.</remarks>
    public int? GoToRemoteActions => Count("GoToRemoteActions");

    /// <summary>Gets the number of alternate images (<c>AlternateImages</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.9.5.4.</remarks>
    public int? AlternateImages => Count("AlternateImages");

    /// <summary>Gets the number of external streams (<c>ExternalStreams</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264.</remarks>
    public int? ExternalStreams => Count("ExternalStreams");

    /// <summary>Gets the number of TrueType fonts (<c>TrueTypeFonts</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §9.6.3.</remarks>
    public int? TrueTypeFonts => Count("TrueTypeFonts");

    /// <summary>Gets the number of reference XObjects (<c>ExternalRefXobjects</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.10.4.</remarks>
    public int? ExternalReferenceXObjects => Count("ExternalRefXobjects");

    /// <summary>Gets the number of OPI dictionaries (<c>ExternalOPIdicts</c>, deprecated in PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §14.11.7.</remarks>
    public int? ExternalOpiDictionaries => Count("ExternalOPIdicts");

    /// <summary>Gets the number of fonts that are not embedded (<c>NonEmbeddedFonts</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §9.9.</remarks>
    public int? NonEmbeddedFonts => Count("NonEmbeddedFonts");

    /// <summary>Gets the number of references to the graphics state parameter <c>OP</c> (<c>DevDepGS_OP</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.4.5, Table 57.</remarks>
    public int? OverprintReferences => Count("DevDepGS_OP");

    /// <summary>Gets the number of references to the graphics state parameter <c>HT</c> (<c>DevDepGS_HT</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.4.5, Table 57.</remarks>
    public int? HalftoneReferences => Count("DevDepGS_HT");

    /// <summary>Gets the number of references to the graphics state parameter <c>TR</c> (<c>DevDepGS_TR</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.4.5, Table 57.</remarks>
    public int? TransferFunctionReferences => Count("DevDepGS_TR");

    /// <summary>Gets the number of references to the graphics state parameter <c>UCR</c> (<c>DevDepGS_UCR</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.4.5, Table 57.</remarks>
    public int? UndercolorRemovalReferences => Count("DevDepGS_UCR");

    /// <summary>Gets the number of references to the graphics state parameter <c>BG</c> (<c>DevDepGS_BG</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.4.5, Table 57.</remarks>
    public int? BlackGenerationReferences => Count("DevDepGS_BG");

    /// <summary>Gets the number of references to the graphics state parameter <c>FL</c> (<c>DevDepGS_FL</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.4.5, Table 57.</remarks>
    public int? FlatnessReferences => Count("DevDepGS_FL");

    /// <summary>Gets the number of annotations (<c>Annotations</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §12.5.</remarks>
    public int? Annotations => Count("Annotations");

    /// <summary>Gets whether the author says the document holds optional content (<c>OptionalContent</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264, and §8.11.</remarks>
    public bool? OptionalContent => _view.ReadBoolean(OptionalContentName, DocumentDiagnostics.CatalogEntryInvalid, fallback: null);

    /// <summary>
    /// Gets the author's explanation of the other entries, or of other content affecting the legal integrity of the document
    /// (<c>Attestation</c>), or <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.8.7, Table 264.</remarks>
    public string? Attestation => _view.ReadText(AttestationName, DocumentDiagnostics.CatalogEntryInvalid);

    /// <summary>A count of Table 264: a non-negative integer; another value reads as absent with a diagnostic.</summary>
    private int? Count(string key)
    {
        int? count = _view.ReadInteger(new CosName(key), DocumentDiagnostics.CatalogEntryInvalid);
        if (count < 0)
        {
            _view.Report(DocumentDiagnostics.CatalogEntryInvalid, $"The legal attestation dictionary's {key} shall be a number of occurrences (ISO 32000-2 Table 264), not {count}; it is ignored.");
            return null;
        }

        return count;
    }
}
