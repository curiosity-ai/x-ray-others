using XRay.Pdf.Forms;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Signatures;

/// <summary>
/// The changes made to a document between the previous signature and this one, as the signer recorded them (<c>Changes</c>).
/// </summary>
/// <param name="PagesAltered">The number of pages altered.</param>
/// <param name="FieldsAltered">The number of fields altered.</param>
/// <param name="FieldsFilledIn">The number of fields filled in.</param>
/// <remarks>
/// ISO 32000-2 §12.8.1, Table 255. A claim of the signer, not a finding: what later revisions changed is in
/// <see cref="PdfSignatureValidation.Modifications"/>.
/// </remarks>
public readonly record struct PdfSignatureChanges(int PagesAltered, int FieldsAltered, int FieldsFilledIn);

/// <summary>A signature dictionary: the signature a signed signature field holds, with the properties its signer recorded.</summary>
/// <remarks>
/// ISO 32000-2 §12.8.1, Table 255. A live view over the dictionary; an entry of the wrong type reads as absent with a
/// <c>FieldEntryInvalid</c> diagnostic. Nothing here is verified: the entries are what the file says, and
/// <see cref="PdfDocument.ValidateSignatures"/> says whether the signature holds.
/// </remarks>
public sealed class PdfSignature
{
    private static readonly CosName FilterName = new("Filter");
    private static readonly CosName NameName = new("Name");
    private static readonly CosName MName = new("M");
    private static readonly CosName LocationName = new("Location");
    private static readonly CosName ReasonName = new("Reason");
    private static readonly CosName ContactInfoName = new("ContactInfo");
    private static readonly CosName ChangesName = new("Changes");
    private static readonly CosName CertName = new("Cert");
    private static readonly CosName PropBuildName = new("Prop_Build");
    private static readonly CosName PropAuthTimeName = new("Prop_AuthTime");
    private static readonly CosName PropAuthTypeName = new("Prop_AuthType");

    private readonly SeedValueReader _reader;

    internal PdfSignature(PdfSignatureField field, CosDictionary dictionary)
    {
        Field = field;
        Dictionary = dictionary;
        _reader = new SeedValueReader(field, dictionary, "signature");
    }

    /// <summary>Gets the signature field whose value the signature dictionary is.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5.</remarks>
    public PdfSignatureField Field { get; }

    /// <summary>Gets the signature dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets a value indicating whether this is a document timestamp (<c>Type</c> is <c>DocTimeStamp</c>, or <c>SubFilter</c> is <c>ETSI.RFC3161</c>).</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255, and §12.8.5.</remarks>
    public bool IsDocumentTimestamp => TransformMethods.IsDocumentTimestamp(Dictionary, Field.Document.Resolve);

    /// <summary>Gets the name of the preferred signature handler (<c>Filter</c>, required), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public string? Filter => _reader.Name(FilterName);

    /// <summary>Gets the encoding of the signature value and key information (<c>SubFilter</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255, and §12.8.3.1, Table 260.</remarks>
    public string? SubFilter => _reader.Name(KnownNames.SubFilter);

    /// <summary>Gets the name of the person or authority signing, as the signature dictionary gives it (<c>Name</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255: "should be used only when it is not possible to extract the name from the signature".</remarks>
    public string? Name => _reader.Text(NameName);

    /// <summary>Gets the time of signing the signer claims (<c>M</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255; §12.8.3.4.5: it "is not a trusted indication of the signing time".</remarks>
    public PdfDate? SigningTime => ViewReading.Date(Field.Document, Dictionary, MName, Field.DiagnosticReference);

    /// <summary>Gets the host name or physical location of the signing (<c>Location</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public string? Location => _reader.Text(LocationName);

    /// <summary>Gets the reason for the signing (<c>Reason</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public string? Reason => _reader.Text(ReasonName);

    /// <summary>Gets how a recipient can contact the signer to verify the signature (<c>ContactInfo</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public string? ContactInfo => _reader.Text(ContactInfoName);

    /// <summary>
    /// Gets the changes the signer recorded between the previous signature and this one (<c>Changes</c>: three integers), or
    /// <see langword="null"/> when absent.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255. An entry that is not an array of three integers reads as absent with a diagnostic.</remarks>
    public PdfSignatureChanges? Changes
    {
        get
        {
            switch (_reader.Get(ChangesName))
            {
                case null:
                    return null;
                case CosArray { Count: 3 } array
                    when Element(array, 0) is { } pages && Element(array, 1) is { } altered && Element(array, 2) is { } filled:
                    return new PdfSignatureChanges(pages, altered, filled);
                default:
                    _reader.Invalid(ChangesName, "an array of three integers");
                    return null;
            }
        }
    }

    /// <summary>
    /// Gets the DER-encoded X.509 certificate chain of the signature dictionary's <c>Cert</c> entry, the signing certificate first; empty
    /// when absent.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.8.1, Table 255, and §12.8.3.2: required when <c>SubFilter</c> is <c>adbe.x509.rsa_sha1</c>, "an array of byte
    /// strings ... or a byte string if the chain has only one entry"; not used with the CMS encodings, which carry the chain themselves.
    /// </remarks>
    public IReadOnlyList<byte[]> Certificates
    {
        get
        {
            switch (_reader.Get(CertName))
            {
                case null:
                    return [];
                case CosString single:
                    return [single.Bytes.ToArray()];
                case CosArray:
                    return _reader.ByteStrings(CertName);
                default:
                    _reader.Invalid(CertName, "a byte string or an array of byte strings");
                    return [];
            }
        }
    }

    /// <summary>
    /// Gets the build properties dictionary a signature handler recorded about the software that signed (<c>Prop_Build</c>, PDF 1.5), as
    /// stored, or <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255: its use "is defined by Adobe PDF Signature Build Dictionary Specification".</remarks>
    public CosDictionary? BuildProperties => _reader.Dictionary(PropBuildName);

    /// <summary>Gets the number of seconds since the signer was last authenticated (<c>Prop_AuthTime</c>, PDF 1.5), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public int? AuthenticationTime => _reader.Integer(PropAuthTimeName);

    /// <summary>Gets the method that authenticated the signer (<c>Prop_AuthType</c>, PDF 1.5): PIN, Password or Fingerprint; or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 255.</remarks>
    public string? AuthenticationType => _reader.Name(PropAuthTypeName);

    /// <summary>Gets the signature reference dictionaries (<c>Reference</c>, PDF 1.5); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Tables 255 and 256. Elements that are not dictionaries are left out.</remarks>
    public IReadOnlyList<PdfSignatureReference> References
    {
        get
        {
            if (_reader.Array(TransformMethods.Reference) is not { } array)
            {
                return [];
            }

            var references = new List<PdfSignatureReference>(array.Count);
            foreach (CosObject element in array)
            {
                if (Field.Document.Resolve(element) is CosDictionary reference)
                {
                    references.Add(new PdfSignatureReference(Field, reference));
                }
            }

            return references;
        }
    }

    private int? Element(CosArray array, int index) =>
        Field.Document.Resolve(array[index]) is CosInteger { Value: >= 0 and <= int.MaxValue } integer ? (int)integer.Value : null;
}

/// <summary>A signature reference dictionary: the transform method that guides modification analysis when the signature is validated.</summary>
/// <remarks>
/// ISO 32000-2 §12.8.1, Table 256 (PDF 1.5), and §12.8.2; ISO/TS 32001 §5.1.3 for the SHA-3 names of <see cref="DigestMethod"/>. A
/// live view over the dictionary.
/// </remarks>
public sealed class PdfSignatureReference
{
    private readonly SeedValueReader _reader;

    internal PdfSignatureReference(PdfSignatureField field, CosDictionary dictionary)
    {
        Dictionary = dictionary;
        _reader = new SeedValueReader(field, dictionary, "signature reference");
    }

    /// <summary>Gets the signature reference dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 256.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the transform method (<c>TransformMethod</c>, required): <c>DocMDP</c>, <c>UR</c> (deprecated in PDF 2.0) or <c>FieldMDP</c>; or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 256, and §12.8.2.</remarks>
    public string? TransformMethod => _reader.Name(TransformMethods.TransformMethod);

    /// <summary>Gets the transform parameters of the method (<c>TransformParams</c>), as stored, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 256; Tables 257 to 259 for each method's parameters.</remarks>
    public CosDictionary? TransformParameters => _reader.Dictionary(TransformMethods.TransformParams);

    /// <summary>Gets the object the modification analysis is performed on (<c>Data</c>, required for FieldMDP), resolved, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.8.1, Table 256.</remarks>
    public CosObject? Data => _reader.Get(TransformMethods.Data);

    /// <summary>
    /// Gets the name of the digest algorithm (<c>DigestMethod</c>), as stored, or <see langword="null"/> when absent: the default is
    /// then MD5 for PDF 1.5 to 1.7 and SHA256 for PDF 2.0.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.8.1, Table 256: MD5 and SHA1 (both deprecated with PDF 2.0), SHA256, SHA384, SHA512 and RIPEMD160; ISO/TS 32001
    /// §5.1.3 adds SHA3-256, SHA3-384, SHA3-512 and SHAKE256, and the PDF 2.0 default. Another name is kept and reported with a
    /// <c>FieldEntryInvalid</c> diagnostic.
    /// </remarks>
    public string? DigestMethod
    {
        get
        {
            string? name = _reader.Name(TransformMethods.DigestMethod);
            if (name is not (null or "MD5" or "SHA1" or "SHA256" or "SHA384" or "SHA512" or "RIPEMD160" or "SHA3-256" or "SHA3-384" or "SHA3-512" or "SHAKE256"))
            {
                _reader.Report($"The signature reference dictionary's DigestMethod names {name}, which is not a digest algorithm Table 256 or ISO/TS 32001 defines; it is kept.");
            }

            return name;
        }
    }
}
