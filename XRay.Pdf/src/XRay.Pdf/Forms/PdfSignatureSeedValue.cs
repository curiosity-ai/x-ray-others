using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Forms;

/// <summary>Which entries of a seed value dictionary are required constraints rather than recommendations (<c>Ff</c>).</summary>
/// <remarks>ISO 32000-2 §12.7.5.5, Table 237: bit positions 1 to 7, and 8 and 9 from PDF 2.0.</remarks>
[Flags]
public enum PdfSeedValueFlags
{
    /// <summary>No entry is a required constraint.</summary>
    None = 0,

    /// <summary>Bit 1: the signature handler named by <c>Filter</c> shall be used.</summary>
    Filter = 1 << 0,

    /// <summary>Bit 2: the first matching encoding of <c>SubFilter</c> shall be used.</summary>
    SubFilter = 1 << 1,

    /// <summary>Bit 3: the parser shall have the capability <c>V</c> names.</summary>
    Version = 1 << 2,

    /// <summary>Bit 4: one of <c>Reasons</c> shall be used.</summary>
    Reasons = 1 << 3,

    /// <summary>Bit 5: one of <c>LegalAttestation</c> shall be used.</summary>
    LegalAttestation = 1 << 4,

    /// <summary>Bit 6: <c>AddRevInfo</c> shall be honored.</summary>
    AddRevocationInfo = 1 << 5,

    /// <summary>Bit 7: one of <c>DigestMethod</c> shall be used.</summary>
    DigestMethod = 1 << 6,

    /// <summary>Bit 8 (PDF 2.0): <c>LockDocument</c> shall be honored.</summary>
    LockDocument = 1 << 7,

    /// <summary>Bit 9 (PDF 2.0): the appearance <c>AppearanceFilter</c> names shall be used.</summary>
    AppearanceFilter = 1 << 8,
}

/// <summary>The author's intent for locking the document when a signature field is signed (<c>LockDocument</c>).</summary>
/// <remarks>ISO 32000-2 §12.7.5.5, Table 237 (PDF 2.0): the names <c>true</c>, <c>false</c> and <c>auto</c>.</remarks>
public enum PdfSeedValueLockDocument
{
    /// <summary><c>auto</c>, the default: the PDF processor decides.</summary>
    Auto,

    /// <summary><c>true</c>: the document should be locked at the time of signing.</summary>
    Lock,

    /// <summary><c>false</c>: the document should not be locked after signing.</summary>
    DoNotLock,
}

/// <summary>Which entries of a certificate seed value dictionary a signer is required to meet (<c>Ff</c>).</summary>
/// <remarks>ISO 32000-2 §12.7.5.5, Table 238: bit positions 1 to 4, 6 and 7; bit 5 is reserved.</remarks>
[Flags]
public enum PdfCertificateSeedValueFlags
{
    /// <summary>No entry is a required constraint.</summary>
    None = 0,

    /// <summary>Bit 1: only a certificate of <c>Subject</c> is acceptable.</summary>
    Subject = 1 << 0,

    /// <summary>Bit 2: only a certificate one of <c>Issuer</c> issued, directly or indirectly, is acceptable.</summary>
    Issuer = 1 << 1,

    /// <summary>Bit 3: the certificate shall hold the policies of <c>OID</c>.</summary>
    Oid = 1 << 2,

    /// <summary>Bit 4: the certificate shall hold the attributes of one of <c>SubjectDN</c>.</summary>
    SubjectDN = 1 << 3,

    /// <summary>Bit 6: the certificate shall have a key usage one of <c>KeyUsage</c> accepts.</summary>
    KeyUsage = 1 << 5,

    /// <summary>Bit 7: <c>URL</c> is a required constraint (ignored when <c>URLType</c> is <c>Browser</c>).</summary>
    Url = 1 << 6,
}

/// <summary>
/// A seed value dictionary: what the author of a document asks of the signature that will be applied to a signature field, each entry
/// a requirement or a recommendation as <see cref="RequiredConstraints"/> says.
/// </summary>
/// <remarks>
/// ISO 32000-2 §12.7.5.5, Table 237 (PDF 1.5); ISO/TS 32001 §5.1.2 for the SHA-3 names of <see cref="DigestMethods"/>. A live view
/// over the dictionary; an entry of the wrong type reads as absent with a <c>FieldEntryInvalid</c> diagnostic. Seed values constrain
/// signing only: "during validation conforming signature handlers should not enforce seed values constraints" (§12.8.3.4.4).
/// </remarks>
public sealed class PdfSignatureSeedValue
{
    private static readonly CosName FfName = new("Ff");
    private static readonly CosName FilterName = new("Filter");
    private static readonly CosName SubFilterName = new("SubFilter");
    private static readonly CosName DigestMethodName = new("DigestMethod");
    private static readonly CosName VName = new("V");
    private static readonly CosName CertName = new("Cert");
    private static readonly CosName ReasonsName = new("Reasons");
    private static readonly CosName MdpName = new("MDP");
    private static readonly CosName PName = new("P");
    private static readonly CosName TimeStampName = new("TimeStamp");
    private static readonly CosName UrlName = new("URL");
    private static readonly CosName LegalAttestationName = new("LegalAttestation");
    private static readonly CosName AddRevInfoName = new("AddRevInfo");
    private static readonly CosName LockDocumentName = new("LockDocument");
    private static readonly CosName AppearanceFilterName = new("AppearanceFilter");

    private readonly SeedValueReader _reader;

    internal PdfSignatureSeedValue(PdfSignatureField field, CosDictionary dictionary)
    {
        Dictionary = dictionary;
        _reader = new SeedValueReader(field, dictionary, "seed value");
    }

    /// <summary>Gets the seed value dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets which entries are required constraints (<c>Ff</c>); the others are recommendations. Default: none.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237. Bits the table does not define are left out.</remarks>
    public PdfSeedValueFlags RequiredConstraints => (PdfSeedValueFlags)(_reader.Integer(FfName) ?? 0) & (PdfSeedValueFlags)0x1FF;

    /// <summary>Gets the name of the signature handler to sign with (<c>Filter</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237.</remarks>
    public string? Filter => _reader.Name(FilterName);

    /// <summary>Gets the encodings to sign with, in order of preference (<c>SubFilter</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237: "the first name in the array that matches an encoding supported by the signature handler shall be the encoding that is actually used".</remarks>
    public IReadOnlyList<string> SubFilters => _reader.Names(SubFilterName);

    /// <summary>Gets the acceptable digest algorithms (<c>DigestMethod</c>, PDF 1.7), as the names stored; empty when absent.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.5, Table 237: SHA1 (deprecated with PDF 2.0), SHA256, SHA384, SHA512 and RIPEMD160; ISO/TS 32001 §5.1.2
    /// adds SHA3-256, SHA3-384, SHA3-512 and SHAKE256. Another name is kept and reported with a <c>FieldEntryInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<string> DigestMethods
    {
        get
        {
            IReadOnlyList<string> names = _reader.Names(DigestMethodName);
            foreach (string name in names)
            {
                if (name is not ("SHA1" or "SHA256" or "SHA384" or "SHA512" or "RIPEMD160" or "SHA3-256" or "SHA3-384" or "SHA3-512" or "SHAKE256"))
                {
                    _reader.Report($"The seed value dictionary's DigestMethod names {name}, which is not a digest algorithm Table 237 or ISO/TS 32001 defines; it is kept.");
                }
            }

            return names;
        }
    }

    /// <summary>Gets the minimum capability a seed value parser needs (<c>V</c>): 1, 2 or 3; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237: 1 for the entries of PDF 1.5, 2 for those of PDF 1.7, 3 for those of PDF 2.0.</remarks>
    public int? Version => _reader.Integer(VName);

    /// <summary>Gets what the signing certificate shall be like (<c>Cert</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Tables 237 and 238.</remarks>
    public PdfCertificateSeedValue? Certificate => _reader.Dictionary(CertName) is { } dictionary ? new PdfCertificateSeedValue(_reader.Field, dictionary) : null;

    /// <summary>Gets the reasons for signing to choose from (<c>Reasons</c>); empty when absent.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.5, Table 237. When the entry is required and absent, or holds the single reason "." (PERIOD), the signature
    /// dictionary's <c>Reason</c> shall be omitted.
    /// </remarks>
    public IReadOnlyList<string> Reasons => _reader.Texts(ReasonsName);

    /// <summary>
    /// Gets the kind of signature asked for (<c>MDP</c>'s <c>P</c>, PDF 1.6): 0 for an approval signature, 1 to 3 for a certification
    /// signature with that DocMDP permission; <see langword="null"/> when absent (no rule).
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237, and §12.8.2.2, Table 257. Another value reads as absent with a diagnostic.</remarks>
    public int? ModificationPermissions
    {
        get
        {
            if (_reader.Dictionary(MdpName) is not { } mdp)
            {
                return null;
            }

            switch (FieldTree.Get(_reader.Field.Document, mdp, PName))
            {
                case null:
                    return null;
                case CosInteger { Value: >= 0 and <= 3 } integer:
                    return (int)integer.Value;
                default:
                    _reader.Report("The seed value dictionary's MDP dictionary shall hold a P that is an integer between 0 and 3 (Table 237); it is ignored.");
                    return null;
            }
        }
    }

    /// <summary>Gets the URL of the RFC 3161 time-stamping server to use (<c>TimeStamp</c>'s <c>URL</c>, PDF 1.6), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237.</remarks>
    public Uri? TimestampUrl => _reader.Dictionary(TimeStampName) is { } timestamp && FieldTree.Get(_reader.Field.Document, timestamp, UrlName) is CosString url
        && Uri.TryCreate(url.DecodeText(), UriKind.RelativeOrAbsolute, out Uri? address)
        ? address
        : null;

    /// <summary>Gets a value indicating whether the signature shall have a timestamp (<c>TimeStamp</c>'s <c>Ff</c> is 1). Default: false.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237.</remarks>
    public bool TimestampRequired => _reader.Dictionary(TimeStampName) is { } timestamp && FieldTree.Get(_reader.Field.Document, timestamp, FfName) is CosInteger { Value: 1 };

    /// <summary>Gets the legal attestations to choose from (<c>LegalAttestation</c>, PDF 1.6); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237, and §12.8.7.</remarks>
    public IReadOnlyList<string> LegalAttestations => _reader.Texts(LegalAttestationName);

    /// <summary>
    /// Gets a value indicating whether signing shall check the revocation of the signer's chain and include the revocation information
    /// in the signature value (<c>AddRevInfo</c>, PDF 1.7). Default: false.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237, and §12.8.3.3.2.</remarks>
    public bool AddRevocationInfo
    {
        get
        {
            switch (_reader.Get(AddRevInfoName))
            {
                case null:
                    return false;
                case CosBoolean boolean:
                    return boolean.Value;
                default:
                    _reader.Invalid(AddRevInfoName, "a boolean");
                    return false;
            }
        }
    }

    /// <summary>Gets whether the document should be locked when the field is signed (<c>LockDocument</c>, PDF 2.0). Default: auto.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237. Another name reads as the default with a diagnostic.</remarks>
    public PdfSeedValueLockDocument LockDocument
    {
        get
        {
            switch (_reader.Get(LockDocumentName))
            {
                case null:
                case CosName { Value: "auto" }:
                    return PdfSeedValueLockDocument.Auto;
                case CosName { Value: "true" }:
                    return PdfSeedValueLockDocument.Lock;
                case CosName { Value: "false" }:
                    return PdfSeedValueLockDocument.DoNotLock;
                default:
                    _reader.Report("The seed value dictionary's LockDocument shall be one of the names true, false and auto (Table 237); it reads as auto.");
                    return PdfSeedValueLockDocument.Auto;
            }
        }
    }

    /// <summary>Gets the name of the signature appearance to sign with (<c>AppearanceFilter</c>, PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 237.</remarks>
    public string? AppearanceFilter => _reader.Text(AppearanceFilterName);
}

/// <summary>A certificate seed value dictionary: the characteristics of the certificate a signature field shall be signed with.</summary>
/// <remarks>
/// ISO 32000-2 §12.7.5.5, Table 238. A live view over the dictionary; an entry of the wrong type reads as absent with a
/// <c>FieldEntryInvalid</c> diagnostic.
/// </remarks>
public sealed class PdfCertificateSeedValue
{
    private static readonly CosName FfName = new("Ff");
    private static readonly CosName SubjectName = new("Subject");
    private static readonly CosName SubjectDNName = new("SubjectDN");
    private static readonly CosName KeyUsageName = new("KeyUsage");
    private static readonly CosName IssuerName = new("Issuer");
    private static readonly CosName OidName = new("OID");
    private static readonly CosName UrlName = new("URL");
    private static readonly CosName UrlTypeName = new("URLType");
    private static readonly CosName SignaturePolicyOidName = new("SignaturePolicyOID");
    private static readonly CosName SignaturePolicyHashValueName = new("SignaturePolicyHashValue");
    private static readonly CosName SignaturePolicyHashAlgorithmName = new("SignaturePolicyHashAlgorithm");
    private static readonly CosName SignaturePolicyCommitmentTypeName = new("SignaturePolicyCommitmentType");

    private readonly SeedValueReader _reader;

    internal PdfCertificateSeedValue(PdfSignatureField field, CosDictionary dictionary)
    {
        Dictionary = dictionary;
        _reader = new SeedValueReader(field, dictionary, "certificate seed value");
    }

    /// <summary>Gets the certificate seed value dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets which entries a signer is required to meet (<c>Ff</c>). Default: none.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238. The reserved bit 5 and bits the table does not define are left out.</remarks>
    public PdfCertificateSeedValueFlags RequiredConstraints => (PdfCertificateSeedValueFlags)(_reader.Integer(FfName) ?? 0) & (PdfCertificateSeedValueFlags)0x6F;

    /// <summary>Gets the DER-encoded X.509 certificates acceptable for signing (<c>Subject</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238.</remarks>
    public IReadOnlyList<byte[]> Subjects => _reader.ByteStrings(SubjectName);

    /// <summary>
    /// Gets the subject distinguished names acceptable for signing (<c>SubjectDN</c>, PDF 1.7): for each, the attributes (by name or
    /// object identifier) the certificate's subject shall hold, with their values; empty when absent.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238. Elements that are not dictionaries, and values that are not text strings, are left out.</remarks>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> SubjectDistinguishedNames
    {
        get
        {
            if (_reader.Array(SubjectDNName) is not { } array)
            {
                return [];
            }

            var names = new List<IReadOnlyDictionary<string, string>>(array.Count);
            foreach (CosObject element in array)
            {
                if (_reader.Field.Document.Resolve(element) is not CosDictionary attributes)
                {
                    continue;
                }

                var name = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<CosName, CosObject> attribute in attributes)
                {
                    if (_reader.Field.Document.Resolve(attribute.Value) is CosString value)
                    {
                        name[attribute.Key.Value] = value.DecodeText();
                    }
                }

                names.Add(name);
            }

            return names;
        }
    }

    /// <summary>
    /// Gets the acceptable key usages (<c>KeyUsage</c>, PDF 1.7): strings of up to nine characters, one per key-usage bit from
    /// digitalSignature to decipherOnly, each <c>0</c> (shall not be set), <c>1</c> (shall be set) or <c>X</c> (does not matter); empty
    /// when absent.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238; RFC 5280 §4.2.1.3. Missing and other characters are treated as <c>X</c> by a signer.</remarks>
    public IReadOnlyList<string> KeyUsages => _reader.Texts(KeyUsageName);

    /// <summary>Gets the DER-encoded X.509 certificates of acceptable issuers (<c>Issuer</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238.</remarks>
    public IReadOnlyList<byte[]> Issuers => _reader.ByteStrings(IssuerName);

    /// <summary>Gets the object identifiers of the certificate policies the signing certificate shall hold (<c>OID</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238: used only when <see cref="Issuers"/> is not empty.</remarks>
    public IReadOnlyList<string> PolicyOids => _reader.Texts(OidName);

    /// <summary>Gets the URL whose use <see cref="AddressType"/> defines (<c>URL</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238.</remarks>
    public Uri? Url => _reader.Text(UrlName) is { } text && Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out Uri? address) ? address : null;

    /// <summary>Gets the use of <see cref="Url"/> (<c>URLType</c>, PDF 1.7). Default: <c>Browser</c>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238: <c>Browser</c> names content to enroll for a new credential with.</remarks>
    public string AddressType => _reader.Name(UrlTypeName) ?? "Browser";

    /// <summary>Gets the object identifier of the signature policy to sign under (<c>SignaturePolicyOID</c>, PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238, and §12.8.3.4.4.</remarks>
    public string? SignaturePolicyOid => _reader.Text(SignaturePolicyOidName);

    /// <summary>Gets the hash of the signature policy (<c>SignaturePolicyHashValue</c>, PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238: ignored when <see cref="SignaturePolicyOid"/> is absent.</remarks>
    public ReadOnlyMemory<byte>? SignaturePolicyHashValue
    {
        get
        {
            switch (_reader.Get(SignaturePolicyHashValueName))
            {
                case null:
                    return null;
                case CosString value:
                    return value.Bytes.ToArray();
                default:
                    _reader.Invalid(SignaturePolicyHashValueName, "a string");
                    return null;
            }
        }
    }

    /// <summary>Gets the hash function of <see cref="SignaturePolicyHashValue"/> (<c>SignaturePolicyHashAlgorithm</c>, PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238.</remarks>
    public string? SignaturePolicyHashAlgorithm => _reader.Name(SignaturePolicyHashAlgorithmName);

    /// <summary>
    /// Gets the commitment types that may be used within the signature policy (<c>SignaturePolicyCommitmentType</c>, PDF 2.0); empty
    /// when absent, which permits all the policy defines, as an empty string does.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 238.</remarks>
    public IReadOnlyList<string> SignaturePolicyCommitmentTypes => _reader.Texts(SignaturePolicyCommitmentTypeName);
}

/// <summary>Reads the entries of a seed value dictionary for its view, reporting against the signature field.</summary>
internal readonly struct SeedValueReader(PdfSignatureField owner, CosDictionary dictionary, string subject)
{
    public PdfSignatureField Field => owner;

    public CosObject? Get(CosName key) => FieldTree.Get(owner.Document, dictionary, key);

    public void Report(string message) => owner.Report(FormDiagnostics.FieldEntryInvalid, message);

    public void Invalid(CosName key, string expected) =>
        Report($"The {subject} dictionary's {key.Value} entry shall be {expected}; it is ignored.");

    public T? Invalid<T>(CosName key, string expected)
        where T : class
    {
        Invalid(key, expected);
        return null;
    }

    public int? Integer(CosName key)
    {
        switch (Get(key))
        {
            case null:
                return null;
            case CosInteger { Value: >= int.MinValue and <= int.MaxValue } integer:
                return (int)integer.Value;
            default:
                Invalid(key, "an integer");
                return null;
        }
    }

    public string? Name(CosName key) => Get(key) switch
    {
        null => null,
        CosName name => name.Value,
        _ => Invalid<string>(key, "a name"),
    };

    public string? Text(CosName key) => Get(key) switch
    {
        null => null,
        CosString text => text.DecodeText(),
        _ => Invalid<string>(key, "a string"),
    };

    public CosDictionary? Dictionary(CosName key) => Get(key) switch
    {
        null => null,
        CosDictionary value => value,
        _ => Invalid<CosDictionary>(key, "a dictionary"),
    };

    public CosArray? Array(CosName key) => Get(key) switch
    {
        null => null,
        CosArray value => value,
        _ => Invalid<CosArray>(key, "an array"),
    };

    public IReadOnlyList<string> Names(CosName key)
    {
        PdfDocument document = owner.Document;
        return Array(key) is { } array ? [.. array.Select(element => document.Resolve(element)).OfType<CosName>().Select(static name => name.Value)] : [];
    }

    public IReadOnlyList<string> Texts(CosName key)
    {
        PdfDocument document = owner.Document;
        return Array(key) is { } array ? [.. array.Select(element => document.Resolve(element)).OfType<CosString>().Select(static text => text.DecodeText())] : [];
    }

    public IReadOnlyList<byte[]> ByteStrings(CosName key)
    {
        PdfDocument document = owner.Document;
        return Array(key) is { } array ? [.. array.Select(element => document.Resolve(element)).OfType<CosString>().Select(static value => value.Bytes.ToArray())] : [];
    }
}
