using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Signatures;
using XRay.Pdf.TestSupport;
using static XRay.Pdf.Tests.Signatures.RevocationTestSupport;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// The revocation rules issue 526 upstream adds: the data a signature's VRI dictionary references is searched first (ISO 32000-2 §12.8.4.4
/// and §12.8.4.5), a CRL scoped to a distribution point speaks only for the certificates that name it (RFC 5280 §5.2.5 and
/// §6.3.3 (b)(2)(i)), a delegated OCSP responder's own revocation counts (RFC 6960 §4.2.2.2.1), and signing can embed revocation
/// information (§12.8.3.3.2). Everything is signed inside the test process; nothing goes to the network.
/// </summary>
public sealed class RevocationScopeTests
{
    private static readonly CosName Dss = new("DSS");

    [Fact]
    public void The_data_the_vri_dictionary_references_is_used_before_the_rest_of_the_security_store()
    {
        using Pki pki = new();
        byte[] signed = Signed(pki.Signer, [pki.Root]);
        byte[] crl = pki.Authority.Crl();
        byte[] ocsp = pki.Authority.Ocsp(pki.Signer);

        // Without a VRI entry a good CRL is found before a good OCSP response; the VRI entry names the response, so it comes first.
        PdfSignatureValidation plain = ValidateSingle(WithSecurityStore(signed, [crl], [ocsp], vriOcsp: null), pki.Options());
        PdfSignatureValidation preferred = ValidateSingle(WithSecurityStore(signed, [crl], [ocsp], vriOcsp: ocsp), pki.Options());
        PdfSignatureValidation lowerCase = ValidateSingle(WithSecurityStore(signed, [crl], [ocsp], vriOcsp: ocsp, lowerCaseKey: true), pki.Options());
        PdfSignatureValidation foreign = ValidateSingle(WithSecurityStore(signed, [crl], [ocsp], vriOcsp: ocsp, foreignKey: true), pki.Options());

        Assert.Equal((PdfSignatureStatus.Valid, PdfRevocationStatus.Good, PdfRevocationSource.Crl), (plain.Status, Assert.Single(plain.Revocations).Status, plain.Revocations[0].Source));
        Assert.Equal((PdfSignatureStatus.Valid, PdfRevocationStatus.Good, PdfRevocationSource.Ocsp), (preferred.Status, Assert.Single(preferred.Revocations).Status, preferred.Revocations[0].Source));
        Assert.Equal(PdfRevocationSource.Ocsp, Assert.Single(lowerCase.Revocations).Source);

        // An entry under another signature's key is not this signature's.
        Assert.Equal(PdfRevocationSource.Crl, Assert.Single(foreign.Revocations).Source);
    }

    [Fact]
    public void A_revocation_outside_the_vri_entry_still_counts()
    {
        using Pki pki = new();
        byte[] signed = Signed(pki.Signer, [pki.Root]);
        byte[] ocsp = pki.Authority.Ocsp(pki.Signer);
        pki.Authority.Revoke(pki.Signer, DateTimeOffset.UtcNow.AddHours(-1));
        byte[] crl = pki.Authority.Crl();

        // The VRI entry references a response from before the revocation; the store's CRL knows better.
        PdfSignatureValidation validation = ValidateSingle(WithSecurityStore(signed, [crl], [ocsp], vriOcsp: ocsp), pki.Options());

        Assert.Equal([PdfSignatureProblemKind.CertificateRevoked], validation.Problems.Select(static problem => problem.Kind));
        Assert.Equal((PdfRevocationStatus.Revoked, PdfRevocationSource.Crl), (Assert.Single(validation.Revocations).Status, validation.Revocations[0].Source));
    }

    [Theory]
    [InlineData("authority.crl", true, PdfRevocationStatus.Good)]
    [InlineData("another.crl", true, PdfRevocationStatus.NotChecked)]
    [InlineData("authority.crl", false, PdfRevocationStatus.NotChecked)]
    public void A_crl_scoped_to_a_distribution_point_establishes_good_only_for_certificates_that_name_it(string list, bool signerNamesPoint, PdfRevocationStatus expected)
    {
        using Pki pki = new(revocationAddresses: signerNamesPoint);
        byte[] crl = ScopedCrl(pki.Root, "http://crl.broadside.test/" + list, revoked: null);

        PdfSignatureValidation validation = ValidateSingle(Signed(pki.Signer, [pki.Root]), pki.Options().WithCertificateRevocationLists(crl).WithRequireRevocationStatus(true));

        Assert.Equal(expected, Assert.Single(validation.Revocations).Status);
        Assert.Equal(expected == PdfRevocationStatus.Good ? PdfSignatureStatus.Valid : PdfSignatureStatus.Indeterminate, validation.Status);
        if (expected != PdfRevocationStatus.Good)
        {
            Assert.Equal([PdfSignatureProblemKind.RevocationUnknown], validation.Problems.Select(static problem => problem.Kind));
        }
    }

    [Fact]
    public void A_revoked_entry_of_a_crl_scoped_to_another_distribution_point_still_counts()
    {
        using Pki pki = new(revocationAddresses: true);
        byte[] crl = ScopedCrl(pki.Root, "http://crl.broadside.test/another.crl", revoked: pki.Signer);

        PdfSignatureValidation validation = ValidateSingle(Signed(pki.Signer, [pki.Root]), pki.Options().WithCertificateRevocationLists(crl));

        // An issuer's serial numbers are unique: the entry is about this certificate whichever partition lists it.
        Assert.Equal([PdfSignatureProblemKind.CertificateRevoked], validation.Problems.Select(static problem => problem.Kind));
        Assert.Equal(PdfRevocationStatus.Revoked, Assert.Single(validation.Revocations).Status);
    }

    [Theory]
    [InlineData(X509RevocationReason.KeyCompromise, false, false, PdfRevocationStatus.NotChecked)]
    [InlineData(X509RevocationReason.Superseded, false, false, PdfRevocationStatus.NotChecked)]
    [InlineData(X509RevocationReason.Superseded, true, false, PdfRevocationStatus.Good)]
    [InlineData(X509RevocationReason.KeyCompromise, true, false, PdfRevocationStatus.NotChecked)]
    [InlineData(X509RevocationReason.KeyCompromise, false, true, PdfRevocationStatus.Good)]
    public void A_response_of_a_revoked_delegated_responder_is_not_used(X509RevocationReason reason, bool producedBeforeRevocation, bool noCheck, PdfRevocationStatus expected)
    {
        using Pki pki = new();
        using X509Certificate2 responder = pki.Authority.IssueResponder(noCheck: noCheck);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        byte[] response = pki.Authority.Ocsp(pki.Signer, producedAt: producedBeforeRevocation ? now.AddHours(-3) : now, responder: responder);
        byte[] unrevoked = pki.Authority.Crl(now.AddMinutes(-90), now.AddMinutes(-60));
        pki.Authority.Revoke(responder, now.AddHours(-2), reason);

        // The CRL is past its next update, so it says nothing of the signer; what it lists as revoked stays revoked.
        byte[] crl = pki.Authority.Crl(now.AddMinutes(-90), now.AddMinutes(-60));
        byte[] signed = Signed(pki.Signer, [pki.Root]);

        PdfSignatureValidation without = ValidateSingle(signed, pki.Options().WithOcspResponses(response).WithCertificateRevocationLists(unrevoked));
        PdfSignatureValidation with = ValidateSingle(signed, pki.Options().WithOcspResponses(response).WithCertificateRevocationLists(crl).WithRequireRevocationStatus(true));

        Assert.Equal(PdfRevocationStatus.Good, Assert.Single(without.Revocations).Status);
        Assert.Equal(expected, Assert.Single(with.Revocations).Status);
        Assert.Equal(expected == PdfRevocationStatus.Good ? PdfSignatureStatus.Valid : PdfSignatureStatus.Indeterminate, with.Status);
    }

    [Fact]
    public void Signing_embeds_the_revocation_information_and_the_signature_validates_offline()
    {
        using Pki pki = new();
        byte[] ocsp = pki.Authority.Ocsp(pki.Signer);
        byte[] crl = pki.Authority.Crl();

        byte[] signed = SignatureValidationTests.SignCorpusFile(
            "empty-page.pdf",
            new PdfCertificateSigner(pki.Signer, [pki.Root]),
            new PdfSignatureOptions().WithRevocationInformation([ocsp], [crl]));

        PdfSignatureValidation validation = ValidateSingle(signed, pki.Options().WithRequireRevocationStatus(true));
        Assert.Empty(validation.Problems);
        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
        PdfCertificateRevocation revocation = Assert.Single(validation.Revocations);
        Assert.Equal((PdfRevocationStatus.Good, false), (revocation.Status, revocation.Fetched));

        // The platform reads the attribute as §12.8.3.3.2 defines it: crl [0] and ocsp [1], each an explicit SEQUENCE OF.
        SignedFile file = SignedFile.Last(signed);
        var cms = new SignedCms(new ContentInfo(file.CoveredBytes()), detached: true);
        cms.Decode(file.Cms);
        cms.CheckSignature(verifySignatureOnly: true);
        CryptographicAttributeObject attribute = cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>().Single(static item => item.Oid.Value == RevocationInfoArchivalOid);
        AsnReader archival = new AsnReader(attribute.Values[0].RawData, AsnEncodingRules.DER).ReadSequence();
        AsnReader crls = archival.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        Assert.Equal(crl, crls.ReadEncodedValue().ToArray());
        Assert.False(crls.HasData);
        AsnReader responses = archival.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1)).ReadSequence();
        Assert.Equal(ocsp, responses.ReadEncodedValue().ToArray());
        Assert.False(responses.HasData);
        Assert.False(archival.HasData);
    }

    [Fact]
    public void Embedded_revocation_information_that_says_revoked_is_reported()
    {
        using Pki pki = new();
        pki.Authority.Revoke(pki.Signer, DateTimeOffset.UtcNow.AddHours(-1));

        byte[] signed = SignatureValidationTests.SignCorpusFile(
            "empty-page.pdf",
            new PdfCertificateSigner(pki.Signer, [pki.Root]),
            new PdfSignatureOptions().WithRevocationInformation([], [pki.Authority.Crl()]));

        PdfSignatureValidation validation = ValidateSingle(signed, pki.Options());

        Assert.Equal([PdfSignatureProblemKind.CertificateRevoked], validation.Problems.Select(static problem => problem.Kind));
    }

    [Fact]
    public void A_large_crl_fits_the_room_signing_reserves()
    {
        using Pki pki = new();
        for (int serial = 0x10000001; serial <= 0x10000001 + 2000; serial++)
        {
            pki.Authority.Revoked[serial.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)] = (DateTimeOffset.UtcNow.AddDays(-1), X509RevocationReason.Superseded);
        }

        byte[] crl = pki.Authority.Crl();
        Assert.True(crl.Length > 40_000);

        byte[] signed = SignatureValidationTests.SignCorpusFile(
            "empty-page.pdf",
            new PdfCertificateSigner(pki.Signer, [pki.Root]),
            new PdfSignatureOptions().WithRevocationInformation([], [crl]));

        PdfSignatureValidation validation = ValidateSingle(signed, pki.Options().WithRequireRevocationStatus(true));
        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
        Assert.Equal(PdfRevocationSource.Crl, Assert.Single(validation.Revocations).Source);
    }

    [Fact]
    public void Revocation_information_is_refused_for_a_cades_signature_and_when_it_does_not_decode()
    {
        using Pki pki = new();
        byte[] ocsp = pki.Authority.Ocsp(pki.Signer);
        byte[] original = Corpus.Bytes("empty-page.pdf");
        using PdfDocument document = PdfDocument.Open(original);
        using var output = new MemoryStream();
        var signer = new PdfCertificateSigner(pki.Signer, [pki.Root]);

        // §12.8.3.3.2 is for the SubFilters other than ETSI.CAdES.detached.
        Assert.Throws<NotSupportedException>(() => document.Sign(output, signer, new PdfSignatureOptions().WithSubFilter(PdfSignatureSubFilter.EtsiCadesDetached).WithRevocationInformation([ocsp], [])));
        Assert.Throws<ArgumentException>(() => document.Sign(output, signer, new PdfSignatureOptions().WithRevocationInformation([[1, 2, 3]], [])));
        Assert.Throws<ArgumentException>(() => document.Sign(output, signer, new PdfSignatureOptions().WithRevocationInformation([], [ocsp])));

        Assert.Equal(0, output.Length);
        Assert.Null(document.AcroForm);
    }

    /// <summary>
    /// <paramref name="signed"/> with a document security store added in an incremental update (§12.8.4.3): its <c>CRLs</c> and
    /// <c>OCSPs</c>, and, for <paramref name="vriOcsp"/>, a VRI entry for the file's signature that references that response.
    /// </summary>
    private static byte[] WithSecurityStore(byte[] signed, byte[][] crls, byte[][] ocsps, byte[]? vriOcsp, bool lowerCaseKey = false, bool foreignKey = false)
    {
        using PdfDocument document = PdfDocument.Open(signed);
        var dss = new CosDictionary
        {
            [new CosName("CRLs")] = new CosArray([.. crls.Select(crl => (CosObject)document.AddObject(Stream(crl)))]),
            [new CosName("OCSPs")] = new CosArray([.. ocsps.Select(ocsp => (CosObject)document.AddObject(Stream(ocsp)))]),
        };
        if (vriOcsp is not null)
        {
            var signature = (CosDictionary)document.Resolve(document.AcroForm!.TerminalFields.OfType<PdfSignatureField>().Single().SignatureDictionary);
            byte[] contents = ((CosString)signature[new CosName("Contents")]).Bytes.ToArray();
            if (foreignKey)
            {
                contents[0] ^= 0xFF;
            }

#pragma warning disable CA5350 // §12.8.4.3, Table 261: the VRI key is the SHA-1 digest of the Contents string.
            string key = Convert.ToHexString(SHA1.HashData(contents));
#pragma warning restore CA5350
            dss[new CosName("VRI")] = new CosDictionary
            {
#pragma warning disable CA1308 // The point: a key a writer put in lower case, against Table 261's upper case.
                [new CosName(lowerCaseKey ? key.ToLowerInvariant() : key)] = new CosDictionary { [new CosName("OCSP")] = new CosArray([document.AddObject(Stream(vriOcsp))]) },
#pragma warning restore CA1308
            };
        }

        document.Catalog[Dss] = document.AddObject(dss);
        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions().WithIncrementalUpdate(true));
        return output.ToArray();
    }

    private static CosStream Stream(byte[] data) => new(new CosDictionary(), data);

    /// <summary>
    /// A CRL <paramref name="issuer"/> signs whose critical issuing distribution point extension (RFC 5280 §5.2.5) scopes it to the
    /// distribution point with the URI <paramref name="distributionPoint"/>, listing <paramref name="revoked"/> when given.
    /// </summary>
    private static byte[] ScopedCrl(X509Certificate2 issuer, string distributionPoint, X509Certificate2? revoked)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var tbs = new AsnWriter(AsnEncodingRules.DER);
        using (tbs.PushSequence())
        {
            tbs.WriteInteger(1);
            WriteSha256WithRsa(tbs);
            tbs.WriteEncodedValue(issuer.SubjectName.RawData);
            tbs.WriteUtcTime(now.AddMinutes(-1));
            tbs.WriteUtcTime(now.AddDays(7));
            if (revoked is not null)
            {
                using (tbs.PushSequence())
                using (tbs.PushSequence())
                {
                    tbs.WriteInteger(new BigInteger(revoked.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true));
                    tbs.WriteUtcTime(now.AddHours(-1));
                }
            }

            using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (tbs.PushSequence())
            {
                using (tbs.PushSequence())
                {
                    // cRLNumber.
                    tbs.WriteObjectIdentifier("2.5.29.20");
                    using (tbs.PushOctetString())
                    {
                        tbs.WriteInteger(7);
                    }
                }

                using (tbs.PushSequence())
                {
                    // issuingDistributionPoint: distributionPoint [0] { fullName [0] { uniformResourceIdentifier [6] } }.
                    tbs.WriteObjectIdentifier("2.5.29.28");
                    tbs.WriteBoolean(true);
                    using (tbs.PushOctetString())
                    using (tbs.PushSequence())
                    using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    {
                        tbs.WriteCharacterString(UniversalTagNumber.IA5String, distributionPoint, new Asn1Tag(TagClass.ContextSpecific, 6));
                    }
                }
            }
        }

        byte[] signedData = tbs.Encode();
        using RSA key = issuer.GetRSAPrivateKey()!;
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteEncodedValue(signedData);
            WriteSha256WithRsa(writer);
            writer.WriteBitString(key.SignData(signedData, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }

        return writer.Encode();

        static void WriteSha256WithRsa(AsnWriter target)
        {
            using (target.PushSequence())
            {
                target.WriteObjectIdentifier("1.2.840.113549.1.1.11");
                target.WriteNull();
            }
        }
    }

    /// <summary>A root authority with its revocation services, and a signer certificate it issued.</summary>
    private sealed class Pki : IDisposable
    {
        public Pki(bool revocationAddresses = false)
        {
            Root = ValidationCertificates.Authority("CN=Broadside revocation scope root");
            Authority = new TestRevocationAuthority(Root);
            Signer = ValidationCertificates.IssueRsaSigner(Root, "CN=Broadside revocation scope signer", revocationAddresses: revocationAddresses);
        }

        public X509Certificate2 Root { get; }

        public X509Certificate2 Signer { get; }

        public TestRevocationAuthority Authority { get; }

        public PdfSignatureValidationOptions Options() => new PdfSignatureValidationOptions().WithTrustAnchors(Root).WithValidationTime(DateTimeOffset.UtcNow.AddMinutes(5));

        public void Dispose()
        {
            Authority.Dispose();
            Signer.Dispose();
            Root.Dispose();
        }
    }
}
