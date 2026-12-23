using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Security.Cryptography;

namespace XRay.Pdf.Signatures;

/// <summary>
/// A trust service's digital identity given without a certificate: a subject key identifier (<c>X509SKI</c>), a subject name
/// (<c>X509SubjectName</c>), or both. Immutable.
/// </summary>
/// <remarks>
/// ETSI TS 119 612 §5.5.3 (service digital identity) and §5.6.3 (a history instance gives "at least the X509SKI element and to the exception
/// of any certificate"); W3C XML Signature §4.4.4 (<c>X509Data</c>). How it is matched is described on
/// <see cref="PdfTrustService.KeyIdentities"/>. ISO 32000-2 §12.8.3.4.
/// </remarks>
public sealed class PdfTrustServiceIdentity
{
    private const string SubjectKeyIdentifierOid = "2.5.29.14";
    private const int Sha1Length = 20;

    private readonly byte[] _subjectKeyIdentifier;

    /// <summary>Initializes a new instance of the <see cref="PdfTrustServiceIdentity"/> class.</summary>
    /// <param name="subjectKeyIdentifier">The subject key identifier, or empty when the identity gives none.</param>
    /// <param name="subjectName">The subject name as the list gives it (an RFC 4514 string), or <see langword="null"/>.</param>
    /// <remarks>ETSI TS 119 612 §5.5.3, <c>X509SKI</c> and <c>X509SubjectName</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public PdfTrustServiceIdentity(ReadOnlySpan<byte> subjectKeyIdentifier, string? subjectName)
    {
        _subjectKeyIdentifier = subjectKeyIdentifier.ToArray();
        SubjectName = subjectName;
    }

    /// <summary>Gets the subject key identifier, or empty when the identity gives none.</summary>
    /// <remarks>ETSI TS 119 612 §5.5.3, <c>X509SKI</c>; RFC 5280 §4.2.1.2. ISO 32000-2 §12.8.3.4.</remarks>
    public ReadOnlyMemory<byte> SubjectKeyIdentifier => _subjectKeyIdentifier;

    /// <summary>Gets the subject name as the list gives it, or <see langword="null"/>. Informative only: it is never matched.</summary>
    /// <remarks>
    /// ETSI TS 119 612 §5.5.3, <c>X509SubjectName</c>: this representation "should not be used by applications in machine processable way".
    /// ISO 32000-2 §12.8.3.4.
    /// </remarks>
    public string? SubjectName { get; }

    /// <inheritdoc/>
    public override string ToString() => _subjectKeyIdentifier.Length > 0 ? $"SKI {Convert.ToHexString(_subjectKeyIdentifier)}" : $"subject {SubjectName}";

    /// <summary>
    /// Whether <paramref name="certificate"/>'s subject key identifier is this one and is the SHA-1 hash of the certificate's own public key
    /// (RFC 5280 §4.2.1.2 method 1). Only then does the identifier name the key: anyone can write any identifier into a certificate.
    /// </summary>
    internal bool Matches(X509Certificate2 certificate)
    {
        if (_subjectKeyIdentifier.Length != Sha1Length
            || certificate.Extensions[SubjectKeyIdentifierOid] is not X509SubjectKeyIdentifierExtension extension
            || !extension.SubjectKeyIdentifierBytes.Span.SequenceEqual(_subjectKeyIdentifier))
        {
            return false;
        }

        return IncrementalDigest.HashData(HashAlgorithmName.SHA1, certificate.PublicKey.EncodedKeyValue.RawData).AsSpan().SequenceEqual(_subjectKeyIdentifier);
    }
}
