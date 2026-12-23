using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Signatures;
using XRay.Pdf.Tests.Writing;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// Self-signed digital IDs from <see cref="PdfDigitalId"/>: each key type signs a document that validates once the ID is a trust
/// anchor; the extensions RFC 5280 §4.2.1.3 and §4.2.1.12 describe; the PKCS #12 export (AES-256 under PBES2, RFC 8018); and the
/// options that are refused. Every password is a throwaway made by the test.
/// </summary>
public sealed class DigitalIdTests
{
    private const string AdobeDocumentSigningOid = "1.2.840.113583.1.1.5";
    private const string EmailProtectionOid = "1.3.6.1.5.5.7.3.4";
    private const string Aes256CbcOid = "2.16.840.1.101.3.4.1.42";
    private const string Pbes2Oid = "1.2.840.113549.1.5.13";
    private const string HmacSha256Oid = "1.2.840.113549.2.9";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    /// <summary>The legacy PKCS #12 encryptions (RFC 7292 Appendix C): 3DES and the two RC2 variants.</summary>
    private static readonly string[] LegacyPkcs12Oids = ["1.2.840.113549.1.12.1.3", "1.2.840.113549.1.12.1.5", "1.2.840.113549.1.12.1.6"];

    [Theory]
    [InlineData(PdfDigitalIdKeyType.Rsa2048)]
    [InlineData(PdfDigitalIdKeyType.Rsa3072)]
    [InlineData(PdfDigitalIdKeyType.Rsa4096)]
    [InlineData(PdfDigitalIdKeyType.EcdsaP256)]
    [InlineData(PdfDigitalIdKeyType.EcdsaP384)]
    public void Each_key_type_signs_a_document_that_validates_with_the_id_as_a_trust_anchor(PdfDigitalIdKeyType keyType)
    {
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions().WithCommonName("Ada Lovelace").WithKeyType(keyType));
        Assert.True(id.HasPrivateKey);

        byte[] signed = SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(id));

        PdfSignatureValidation trusted = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(id));
        Assert.Equal(PdfSignatureStatus.Valid, trusted.Status);
        Assert.Empty(trusted.Problems);
        Assert.Equal(id.Thumbprint, trusted.SignerCertificate?.Thumbprint);

        // Trusted by no one else: without the anchor the path is untrusted.
        PdfSignatureValidation untrusted = SignatureValidationTests.ValidateSingle(signed, new PdfSignatureValidationOptions());
        Assert.Contains(untrusted.Problems, static problem => problem.Kind == PdfSignatureProblemKind.ChainUntrusted);

        SignedFile signature = SignedFile.Last(signed);
        OpenSsl.VerifyCms(signature.Cms, signature.CoveredBytes(), id);
    }

    [Theory]
    [InlineData(PdfDigitalIdKeyType.Rsa2048, "RSA", 2048)]
    [InlineData(PdfDigitalIdKeyType.Rsa3072, "RSA", 3072)]
    [InlineData(PdfDigitalIdKeyType.Rsa4096, "RSA", 4096)]
    [InlineData(PdfDigitalIdKeyType.EcdsaP256, "ECDsa", 256)]
    [InlineData(PdfDigitalIdKeyType.EcdsaP384, "ECDsa", 384)]
    public void The_key_has_the_type_and_size_asked_for(PdfDigitalIdKeyType keyType, string algorithm, int size)
    {
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions().WithCommonName("Key").WithKeyType(keyType));

        using AsymmetricAlgorithm key = algorithm == "RSA" ? id.GetRSAPrivateKey()! : id.GetECDsaPrivateKey()!;
        Assert.NotNull(key);
        Assert.Equal(size, key.KeySize);
    }

    [Fact]
    public void The_default_is_an_rsa_3072_key_valid_for_five_years()
    {
        var options = new PdfDigitalIdOptions();
        Assert.Equal(PdfDigitalIdKeyType.Rsa3072, options.KeyType);
        Assert.Equal(TimeSpan.FromDays(1825), options.Validity);
        Assert.Equal(string.Empty, options.CommonName);
    }

    [Fact]
    public void The_certificate_carries_the_extensions_a_document_signing_certificate_needs()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions()
            .WithCommonName("Ada Lovelace")
            .WithOrganization("Analytical Engines Ltd")
            .WithOrganizationalUnit("Engineering")
            .WithEmail("ada@example.com")
            .WithCountryCode("gb")
            .WithKeyType(PdfDigitalIdKeyType.EcdsaP256)
            .WithValidity(TimeSpan.FromDays(30)));
        DateTimeOffset after = DateTimeOffset.UtcNow;

        // Self-signed, with the RDNs encoded in the conventional order C, O, OU, CN, E (most significant first).
        Assert.Equal(id.SubjectName.RawData, id.IssuerName.RawData);
        Assert.Equal(
            ["2.5.4.6", "2.5.4.10", "2.5.4.11", "2.5.4.3", "1.2.840.113549.1.9.1"],
            id.SubjectName.EnumerateRelativeDistinguishedNames(reversed: false).Select(static name => name.GetSingleElementType().Value));
        Assert.Contains("C=GB", id.Subject, StringComparison.Ordinal);
        Assert.Contains("CN=Ada Lovelace", id.Subject, StringComparison.Ordinal);

        var keyUsage = Assert.Single(id.Extensions.OfType<X509KeyUsageExtension>());
        Assert.True(keyUsage.Critical);
        Assert.Equal(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, keyUsage.KeyUsages);

        var basicConstraints = Assert.Single(id.Extensions.OfType<X509BasicConstraintsExtension>());
        Assert.True(basicConstraints.Critical);
        Assert.False(basicConstraints.CertificateAuthority);

        var extendedKeyUsage = Assert.Single(id.Extensions.OfType<X509EnhancedKeyUsageExtension>());
        Assert.False(extendedKeyUsage.Critical);
        Assert.Equal([EmailProtectionOid, AdobeDocumentSigningOid], extendedKeyUsage.EnhancedKeyUsages.Cast<Oid>().Select(static oid => oid.Value));

        var subjectKeyIdentifier = Assert.Single(id.Extensions.OfType<X509SubjectKeyIdentifierExtension>());
        Assert.False(subjectKeyIdentifier.Critical);
        Assert.Equal(new X509SubjectKeyIdentifierExtension(id.PublicKey, critical: false).SubjectKeyIdentifier, subjectKeyIdentifier.SubjectKeyIdentifier);

        var alternativeName = Assert.Single(id.Extensions.OfType<X509SubjectAlternativeNameExtension>());
        Assert.False(alternativeName.Critical);
        Assert.Equal(["ada@example.com"], AlternativeEmails(alternativeName));

        // 16 random bytes, positive; valid from a minute before it was made for the validity asked for.
        byte[] serial = id.SerialNumberBytes.ToArray();
        Assert.Equal(16, serial.Length);
        Assert.True(serial[0] is > 0 and < 0x80, "the most significant byte is positive and nonzero");
        Assert.InRange(id.NotBefore.ToUniversalTime(), before.UtcDateTime.AddMinutes(-1).AddSeconds(-1), after.UtcDateTime.AddMinutes(-1));
        Assert.InRange(id.NotAfter.ToUniversalTime(), before.UtcDateTime.AddDays(30).AddSeconds(-1), after.UtcDateTime.AddDays(30));
    }

    [Fact]
    public void Two_ids_have_different_serial_numbers_and_keys()
    {
        var options = new PdfDigitalIdOptions().WithCommonName("Twin").WithKeyType(PdfDigitalIdKeyType.EcdsaP256);
        using X509Certificate2 first = PdfDigitalId.CreateSelfSigned(options);
        using X509Certificate2 second = PdfDigitalId.CreateSelfSigned(options);

        Assert.NotEqual(first.SerialNumber, second.SerialNumber);
        Assert.NotEqual(first.PublicKey.EncodedKeyValue.RawData, second.PublicKey.EncodedKeyValue.RawData);
    }

    [Fact]
    public void A_subject_with_only_a_common_name_has_no_other_names_or_alternative_name()
    {
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(
            new PdfDigitalIdOptions().WithCommonName("  Plain  ").WithOrganization(" ").WithEmail(null).WithKeyType(PdfDigitalIdKeyType.EcdsaP256));

        Assert.Equal("CN=Plain", id.Subject);
        Assert.Empty(id.Extensions.OfType<X509SubjectAlternativeNameExtension>());
    }

    [Theory]
    [InlineData(PdfDigitalIdKeyType.Rsa2048)]
    [InlineData(PdfDigitalIdKeyType.EcdsaP384)]
    public void The_pfx_round_trips_with_its_password_and_uses_aes_256(PdfDigitalIdKeyType keyType)
    {
        string password = ThrowawayPassword();
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions().WithCommonName("Exported").WithKeyType(keyType));

        byte[] pfx = Pfx(id, password);

        using (X509Certificate2 loaded = X509CertificateLoader.LoadPkcs12(pfx, password))
        {
            Assert.True(loaded.HasPrivateKey);
            Assert.Equal(id.Thumbprint, loaded.Thumbprint);
            byte[] signed = SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(loaded));
            Assert.Equal(PdfSignatureStatus.Valid, SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(id)).Status);
        }

        Assert.ThrowsAny<CryptographicException>(() => X509CertificateLoader.LoadPkcs12(pfx, password + "x"));

        Pkcs12Info info = Pkcs12Info.Decode(pfx, out int consumed, skipCopy: true);
        Assert.Equal(pfx.Length, consumed);
        Assert.Equal(Pkcs12IntegrityMode.Password, info.IntegrityMode);
        Assert.True(info.VerifyMac(password));
        Assert.Equal(Sha256Oid, MacAlgorithm(pfx)); // the MAC digest is SHA-256, not SHA-1

        // The encryption of both the certificate bag and the shrouded key bag: PBES2 with AES-256-CBC and HMAC-SHA-256, 100,000 rounds.
        IReadOnlyList<string> oids = Oids(pfx);
        Assert.Contains(Pbes2Oid, oids);
        Assert.Contains(Aes256CbcOid, oids);
        Assert.Contains(HmacSha256Oid, oids);
        Assert.DoesNotContain(oids, static oid => LegacyPkcs12Oids.Contains(oid));
        Assert.Contains(100_000, Integers(pfx));
    }

    [Fact]
    public void A_null_password_exports_with_an_empty_password()
    {
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions().WithCommonName("Unprotected").WithKeyType(PdfDigitalIdKeyType.EcdsaP256));

        byte[] pfx = Pfx(id, null);

        using X509Certificate2 loaded = X509CertificateLoader.LoadPkcs12(pfx, string.Empty);
        Assert.True(loaded.HasPrivateKey);
        Assert.True(Pkcs12Info.Decode(pfx, out _, skipCopy: true).VerifyMac(string.Empty));
    }

    [Fact]
    public void OpenSsl_reads_the_exported_pfx()
    {
        string password = ThrowawayPassword();
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions().WithCommonName("OpenSSL reader").WithKeyType(PdfDigitalIdKeyType.Rsa2048));
        byte[] pfx = Pfx(id, password);

        (int exitCode, string output) = ExternalTool.Run("openssl", pfx, "pkcs12", "-info", "-noout", "-passin", "pass:" + password, "-in");

        Assert.True(exitCode == 0, output);
        Assert.Contains("PBES2", output, StringComparison.Ordinal);
        Assert.Contains("AES-256-CBC", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("100000", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_options_throw()
    {
        Assert.Throws<ArgumentNullException>(() => PdfDigitalId.CreateSelfSigned(null!));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions()));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(new PdfDigitalIdOptions().WithCommonName("   ")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithCountryCode("USA")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithCountryCode("U")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithCountryCode("1A")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithCountryCode("ÜS")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithEmail("nobody")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithEmail("@example.com")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithEmail("jürgen@example.com")));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithKeyType((PdfDigitalIdKeyType)42)));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithValidity(TimeSpan.Zero)));
        Assert.Throws<ArgumentException>(() => PdfDigitalId.CreateSelfSigned(Named().WithValidity(TimeSpan.FromDays(-1))));

        Assert.Throws<ArgumentNullException>(() => PdfDigitalId.SavePfx(null!, new MemoryStream(), "password"));
        using X509Certificate2 id = PdfDigitalId.CreateSelfSigned(Named().WithKeyType(PdfDigitalIdKeyType.EcdsaP256));
        using X509Certificate2 publicOnly = X509CertificateLoader.LoadCertificate(id.RawData);
        Assert.Throws<ArgumentException>(() => PdfDigitalId.SavePfx(publicOnly, new MemoryStream(), "password"));
        Assert.Throws<ArgumentNullException>(() => PdfDigitalId.SavePfx(id, null!, "password"));

        static PdfDigitalIdOptions Named() => new PdfDigitalIdOptions().WithCommonName("Named");
    }

    private static byte[] Pfx(X509Certificate2 id, string? password)
    {
        using var output = new MemoryStream();
        PdfDigitalId.SavePfx(id, output, password);
        return output.ToArray();
    }

    private static string ThrowawayPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static List<string> AlternativeEmails(X509SubjectAlternativeNameExtension extension)
    {
        // GeneralNames ::= SEQUENCE OF GeneralName; rfc822Name is [1] IA5String (RFC 5280 §4.2.1.6).
        var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
        var emails = new List<string>();
        while (reader.HasData)
        {
            Asn1Tag tag = reader.PeekTag();
            if (tag == new Asn1Tag(TagClass.ContextSpecific, 1))
            {
                emails.Add(reader.ReadCharacterString(UniversalTagNumber.IA5String, tag));
            }
            else
            {
                reader.ReadEncodedValue();
            }
        }

        return emails;
    }

    /// <summary>The digest algorithm of the PFX's MacData (RFC 7292 §4): PFX ::= SEQUENCE { version, authSafe, macData }.</summary>
    private static string MacAlgorithm(byte[] pfx)
    {
        AsnReader pfxSequence = new AsnReader(pfx, AsnEncodingRules.BER).ReadSequence();
        pfxSequence.ReadInteger();
        pfxSequence.ReadEncodedValue();
        AsnReader macData = pfxSequence.ReadSequence();
        AsnReader digestInfo = macData.ReadSequence();
        AsnReader algorithm = digestInfo.ReadSequence();
        return algorithm.ReadObjectIdentifier();
    }

    /// <summary>Every object identifier in <paramref name="der"/>, descending into constructed values and octet strings that hold DER.</summary>
    private static List<string> Oids(byte[] der)
    {
        var found = new List<string>();
        Walk(der, found, null);
        return found;
    }

    private static List<int> Integers(byte[] der)
    {
        var found = new List<int>();
        Walk(der, null, found);
        return found;
    }

    private static void Walk(ReadOnlyMemory<byte> data, List<string>? oids, List<int>? integers)
    {
        var reader = new AsnReader(data, AsnEncodingRules.BER);
        while (reader.HasData)
        {
            Asn1Tag tag;
            ReadOnlyMemory<byte> value;
            try
            {
                tag = reader.PeekTag();
                value = reader.ReadEncodedValue();
            }
            catch (AsnContentException)
            {
                return;
            }

            if (tag.IsConstructed)
            {
                AsnDecoder.ReadEncodedValue(value.Span, AsnEncodingRules.BER, out int contentOffset, out int contentLength, out _);
                Walk(value.Slice(contentOffset, contentLength), oids, integers);
            }
            else if (tag.HasSameClassAndValue(Asn1Tag.ObjectIdentifier))
            {
                oids?.Add(new AsnReader(value, AsnEncodingRules.BER).ReadObjectIdentifier());
            }
            else if (tag.HasSameClassAndValue(Asn1Tag.Integer))
            {
                if (new AsnReader(value, AsnEncodingRules.BER).TryReadInt32(out int integer))
                {
                    integers?.Add(integer);
                }
            }
            else if (tag.HasSameClassAndValue(Asn1Tag.PrimitiveOctetString))
            {
                byte[] content = new AsnReader(value, AsnEncodingRules.BER).ReadOctetString();
                if (content.Length > 0 && content[0] == 0x30)
                {
                    Walk(content, oids, integers);
                }
            }
        }
    }
}
