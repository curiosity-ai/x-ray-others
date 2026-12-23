using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Security.Cryptography;
using XRay.Pdf.Signatures;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// Validation of PKCS #1 signatures (ISO 32000-2 §12.8.3.2, SubFilter <c>adbe.x509.rsa_sha1</c>, deprecated in PDF 2.0; issue 526 upstream).
/// The library never writes one, so each fixture is a file the library signed whose signature dictionary is rewritten in place: the
/// <c>Reason</c> placeholder becomes the <c>Cert</c> entry, the SubFilter is renamed, and <c>Contents</c> takes a DER octet string
/// holding an RSASSA-PKCS1-v1_5 signature the platform computes over the byte range.
/// </summary>
public sealed class Pkcs1SignatureValidationTests
{
    private const string SubFilter = "adbe.x509.rsa_sha1";

    private static readonly string ReasonPlaceholder = new('x', 6000);

    private static readonly Lazy<byte[]> Template = new(static () =>
    {
        using X509Certificate2 placeholder = TestCertificates.SelfSigned("CN=Broadside placeholder signer with a long name to reserve room", keySize: 4096);
        return SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(placeholder), new PdfSignatureOptions().WithReason(ReasonPlaceholder));
    });

    public static TheoryData<string> Digests => ["SHA1", "SHA256", "SHA384", "SHA512", "SHA3-256", "SHA3-384", "SHA3-512"];

    [Theory]
    [MemberData(nameof(Digests))]
    public void A_pkcs1_signature_verifies_with_the_digest_its_digest_info_names(string digest)
    {
        // Table 260, footnote a: "despite the appearance of sha1 in the name ... supported encodings shall not be limited to the SHA1
        // algorithm. The PKCS#1 object contains an identifier that indicates which algorithm shall be used."
        var algorithm = new HashAlgorithmName(digest);
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");
        byte[] signed = Signed([certificate], covered => Octets(Sign(certificate, covered, algorithm)));

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        Assert.Empty(validation.Problems);
        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
        Assert.Equal(SubFilter, validation.SubFilter);
        Assert.Equal(algorithm, validation.DigestAlgorithm);
        Assert.True(validation.CoversWholeFile);
        Assert.Equal(certificate.Thumbprint, validation.SignerCertificate?.Thumbprint);
        Assert.Null(validation.Timestamp);
    }

    [Fact]
    public void A_file_changed_after_signing_is_invalid()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");
        byte[] signed = Signed([certificate], covered => Octets(Sign(certificate, covered, HashAlgorithmName.SHA256)));
        signed[7] ^= 0x01; // The header's version digit, signed and harmless to reading.

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        Assert.Equal(PdfSignatureStatus.Invalid, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.SignatureValueInvalid], validation.Problems.Select(static problem => problem.Kind));
    }

    [Fact]
    public void A_signature_another_key_made_is_invalid()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");
        using X509Certificate2 other = TestCertificates.SelfSigned("CN=Broadside PKCS #1 impostor");
        byte[] signed = Signed([certificate], covered => Octets(Sign(other, covered, HashAlgorithmName.SHA256)));

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        Assert.Equal(PdfSignatureStatus.Invalid, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.SignatureValueInvalid], validation.Problems.Select(static problem => problem.Kind));
    }

    [Fact]
    public void The_chain_of_the_cert_entry_reaches_a_trusted_authority()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside PKCS #1 root");
        using X509Certificate2 leaf = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside PKCS #1 leaf");
        byte[] signed = Signed([leaf, root], covered => Octets(Sign(leaf, covered, HashAlgorithmName.SHA256)));

        PdfSignatureValidation trusted = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(root));
        PdfSignatureValidation untrusted = SignatureValidationTests.ValidateSingle(signed);

        Assert.Equal(PdfSignatureStatus.Valid, trusted.Status);
        Assert.Equal([leaf.Thumbprint, root.Thumbprint], trusted.CertificatePath.Select(static certificate => certificate.Thumbprint));

        // The signature verifies, but nothing vouches for the signer: never valid.
        Assert.Equal(PdfSignatureStatus.Indeterminate, untrusted.Status);
        Assert.Contains(untrusted.Problems, static problem => problem.Kind == PdfSignatureProblemKind.ChainUntrusted);
    }

    [Fact]
    public void A_revoked_signer_is_reported_as_for_a_cms_signature()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside PKCS #1 root");
        using X509Certificate2 leaf = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside PKCS #1 leaf");
        using var authority = new TestRevocationAuthority(root);
        byte[] good = authority.Crl();
        authority.Revoke(leaf, DateTimeOffset.UtcNow.AddHours(-1));
        byte[] signed = Signed([leaf], covered => Octets(Sign(leaf, covered, HashAlgorithmName.SHA256)));

        PdfSignatureValidation revoked = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(root).WithCertificateRevocationLists(authority.Crl()));
        PdfSignatureValidation required = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(root).WithRequireRevocationStatus(true));
        PdfSignatureValidation checkedGood = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(root).WithRequireRevocationStatus(true).WithCertificateRevocationLists(good));

        Assert.Equal([PdfSignatureProblemKind.CertificateRevoked], revoked.Problems.Select(static problem => problem.Kind));
        Assert.Equal(PdfSignatureStatus.Indeterminate, revoked.Status);

        // A PKCS #1 signature embeds no revocation data: without the caller's, the status is not established.
        Assert.Equal([PdfSignatureProblemKind.RevocationUnknown], required.Problems.Select(static problem => problem.Kind));
        Assert.Equal(PdfSignatureStatus.Valid, checkedGood.Status);
        Assert.Equal(PdfRevocationStatus.Good, Assert.Single(checkedGood.Revocations).Status);
    }

    [Fact]
    public void A_signature_without_a_cert_entry_has_no_signer()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");
        byte[] signed = Signed([], covered => Octets(Sign(certificate, covered, HashAlgorithmName.SHA256)));

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        // As for a CMS object that does not carry its signer's certificate: nothing can be verified, so never valid.
        Assert.Equal(PdfSignatureStatus.Indeterminate, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.SignerCertificateMissing], validation.Problems.Select(static problem => problem.Kind));
        Assert.Null(validation.SignerCertificate);
    }

    [Fact]
    public void Contents_that_are_not_an_octet_string_are_unsupported_never_valid()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");

        // A valid signature in another wrapper, and one in an octet string that other bytes follow: neither is the form Table 255
        // describes, so neither is vouched for.
        byte[] bitString = Signed([certificate], covered =>
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            writer.WriteBitString(Sign(certificate, covered, HashAlgorithmName.SHA256));
            return writer.Encode();
        });
        byte[] trailing = Signed([certificate], covered => [.. Octets(Sign(certificate, covered, HashAlgorithmName.SHA256)), 0x05, 0x00]);

        foreach (byte[] signed in new[] { bitString, trailing })
        {
            PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

            Assert.Equal(PdfSignatureStatus.Indeterminate, validation.Status);
            Assert.Equal([PdfSignatureProblemKind.SubFilterUnsupported], validation.Problems.Select(static problem => problem.Kind));
        }
    }

    [Fact]
    public void A_digest_that_is_not_implemented_is_unsupported_never_valid()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");
#pragma warning disable CA5351 // The point of the test: a digest validation does not implement (MD5 here, as RIPEMD160 would be).
        byte[] signed = Signed([certificate], covered => Octets(Sign(certificate, covered, HashAlgorithmName.MD5)));
#pragma warning restore CA5351

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        Assert.Equal(PdfSignatureStatus.Indeterminate, validation.Status);
        PdfSignatureProblem problem = Assert.Single(validation.Problems);
        Assert.Equal(PdfSignatureProblemKind.AlgorithmUnsupported, problem.Kind);
        Assert.Contains("1.2.840.113549.2.5", problem.Message, StringComparison.Ordinal);
        Assert.Null(validation.DigestAlgorithm);
    }

    [Fact]
    public void A_certificate_whose_key_is_not_rsa_is_unsupported_never_valid()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSignedEcdsa("CN=Broadside PKCS #1 ECDSA", ECCurve.NamedCurves.nistP256);
        using ECDsa key = certificate.GetECDsaPrivateKey()!;
        byte[] signed = Signed([certificate], covered => Octets(key.SignData(covered, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        Assert.Equal(PdfSignatureStatus.Indeterminate, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.AlgorithmUnsupported], validation.Problems.Select(static problem => problem.Kind));
    }

    [Fact]
    public void A_value_that_is_not_a_pkcs1_block_is_invalid()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PKCS #1 signer");
        byte[] signed = Signed([certificate], static _ => Octets(new byte[256]));

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate));

        Assert.Equal(PdfSignatureStatus.Invalid, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.SignatureValueInvalid], validation.Problems.Select(static problem => problem.Kind));
    }

    [Fact]
    public void The_signature_view_gives_the_chain_of_the_cert_entry()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside PKCS #1 root");
        using X509Certificate2 leaf = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside PKCS #1 leaf");
        byte[] signed = Signed([leaf, root], covered => Octets(Sign(leaf, covered, HashAlgorithmName.SHA256)));

        using PdfDocument document = PdfDocument.Open(signed);
        PdfSignature signature = document.AcroForm!.TerminalFields.OfType<XRay.Pdf.Forms.PdfSignatureField>().Single().Signature!;

        Assert.Equal(SubFilter, signature.SubFilter);
        Assert.Equal([leaf.Thumbprint, root.Thumbprint], signature.Certificates.Select(static data => X509CertificateLoader.LoadCertificate(data).Thumbprint));
        Assert.Null(signature.Reason);
    }

    /// <summary>
    /// The template with <paramref name="chain"/> as its <c>Cert</c> entry (a byte string for one certificate, an array for more, none
    /// for none: Table 255), the PKCS #1 SubFilter, and what <paramref name="contents"/> makes of the covered bytes as its
    /// <c>Contents</c>.
    /// </summary>
    private static byte[] Signed(X509Certificate2[] chain, Func<byte[], byte[]> contents)
    {
        byte[] file = (byte[])Template.Value.Clone();
        string certificates = string.Join(' ', chain.Select(static certificate => $"<{Convert.ToHexString(certificate.RawData)}>"));
        string entry = chain.Length switch
        {
            0 => string.Empty,
            1 => $"/Cert {certificates}",
            _ => $"/Cert [{certificates}]",
        };
        SignedFileEditor.Replace(file, $"/Reason ({ReasonPlaceholder})", entry);
        return SignedFileEditor.ReplaceSignature(file, contents, SubFilter);
    }

    /// <summary>
    /// An RSASSA-PKCS1-v1_5 signature over <paramref name="covered"/>: the platform's, or, for a SHA-3 digest the platform's RSA does
    /// not sign with (macOS), the RSA operation done here over the DigestInfo (RFC 8017 §9.2), so every digest is signed everywhere.
    /// </summary>
    private static byte[] Sign(X509Certificate2 certificate, byte[] covered, HashAlgorithmName digest)
    {
        using RSA key = certificate.GetRSAPrivateKey()!;
        string? sha3 = digest.Name switch
        {
            "SHA3-256" => "2.16.840.1.101.3.4.2.8",
            "SHA3-384" => "2.16.840.1.101.3.4.2.9",
            "SHA3-512" => "2.16.840.1.101.3.4.2.10",
            _ => null,
        };
        if (sha3 is null)
        {
            return key.SignData(covered, digest, RSASignaturePadding.Pkcs1);
        }

        try
        {
            return key.SignData(covered, digest, RSASignaturePadding.Pkcs1);
        }
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
        {
            // Below.
        }

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(sha3);
                writer.WriteNull();
            }

            writer.WriteOctetString(IncrementalDigest.HashData(digest, covered));
        }

        byte[] digestInfo = writer.Encode();
        RSAParameters parameters = key.ExportParameters(includePrivateParameters: true);
        int length = parameters.Modulus!.Length;
        byte[] encoded = new byte[length];
        encoded[1] = 0x01;
        encoded.AsSpan(2, length - digestInfo.Length - 3).Fill(0xFF);
        digestInfo.CopyTo(encoded, length - digestInfo.Length);
        var message = new BigInteger(encoded, isUnsigned: true, isBigEndian: true);
        var modulus = new BigInteger(parameters.Modulus, isUnsigned: true, isBigEndian: true);
        var exponent = new BigInteger(parameters.D, isUnsigned: true, isBigEndian: true);
        byte[] value = BigInteger.ModPow(message, exponent, modulus).ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] signature = new byte[length];
        value.CopyTo(signature, length - value.Length);
        return signature;
    }

    private static byte[] Octets(byte[] signature)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.WriteOctetString(signature);
        return writer.Encode();
    }
}
