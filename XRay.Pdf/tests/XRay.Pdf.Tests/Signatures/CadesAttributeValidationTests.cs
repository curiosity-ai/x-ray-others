using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Signatures;
using static XRay.Pdf.Tests.Signatures.RevocationTestSupport;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// What validation makes of the CMS attributes and certificate choices issue 526 upstream lists: the ESS signing-certificate attribute an
/// <c>ETSI.CAdES.detached</c> signature shall carry (ISO 32000-2 §12.8.3.4.3 f)), the signature-policy-identifier of the
/// PAdES-E-EPES profile (§12.8.3.4.4), and attribute certificates among the certificates (§12.8.3.3.1). Each CMS object is the
/// platform PKCS package's, over a file the library signed.
/// </summary>
public sealed class CadesAttributeValidationTests
{
    private const string CadesDetached = "ETSI.CAdES.detached";
    private const string SignaturePolicyIdentifierOid = "1.2.840.113549.1.9.16.2.15";
    private const string Policy = "1.3.6.1.4.1.32473.526.1";

    [Fact]
    public void A_cades_signature_without_the_signing_certificate_attribute_is_indeterminate()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside CAdES root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside CAdES signer");
        byte[] signed = Signed(signer, [root], subFilter: CadesDetached);

        PdfSignatureValidation validation = ValidateSingle(signed, Trusting(root));

        Assert.Equal(CadesDetached, validation.SubFilter);
        Assert.Equal(PdfSignatureStatus.Indeterminate, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.SigningCertificateAttributeMissing], validation.Problems.Select(static problem => problem.Kind));
    }

    [Fact]
    public void A_cades_signature_with_the_signing_certificate_attribute_is_valid()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside CAdES root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside CAdES signer");
        byte[] signed = Signed(signer, [root], cms => cms.SignedAttributes.Add(SigningCertificateV2(signer)), subFilter: CadesDetached);

        PdfSignatureValidation validation = ValidateSingle(signed, Trusting(root));

        Assert.Empty(validation.Problems);
        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
    }

    [Fact]
    public void The_attribute_is_not_required_of_the_other_cms_sub_filters()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside CAdES root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside CAdES signer");
        byte[] signed = Signed(signer, [root]);

        PdfSignatureValidation validation = ValidateSingle(signed, Trusting(root));

        Assert.Equal("adbe.pkcs7.detached", validation.SubFilter);
        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
    }

    [Fact]
    public void A_signature_the_library_writes_names_no_policy_and_no_attribute_certificate()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside CAdES root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside CAdES signer");
        byte[] signed = SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(signer, [root]), new PdfSignatureOptions().WithSubFilter(PdfSignatureSubFilter.EtsiCadesDetached));

        PdfSignatureValidation validation = ValidateSingle(signed, Trusting(root));

        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
        Assert.False(validation.HasSignaturePolicy);
        Assert.Null(validation.SignaturePolicyOid);
        Assert.Empty(validation.AttributeCertificates);
    }

    [Fact]
    public void A_signature_policy_is_reported_as_a_warning_that_leaves_the_status()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside EPES root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside EPES signer");
        byte[] signed = Signed(
            signer,
            [root],
            cms =>
            {
                cms.SignedAttributes.Add(SigningCertificateV2(signer));
                cms.SignedAttributes.Add(new AsnEncodedData(SignaturePolicyIdentifierOid, PolicyIdentifier(Policy)));
            },
            subFilter: CadesDetached);

        PdfSignatureValidation trusted = ValidateSingle(signed, Trusting(root));
        PdfSignatureValidation untrusted = ValidateSingle(signed, new PdfSignatureValidationOptions());

        // §12.8.3.4.4: a validator "shall enforce signature policy constraints". They are not, which is said as a warning; the status
        // is what the other checks make it.
        Assert.Equal(PdfSignatureStatus.Valid, trusted.Status);
        PdfSignatureProblem problem = Assert.Single(trusted.Problems);
        Assert.Equal(PdfSignatureProblemKind.SignaturePolicyNotEnforced, problem.Kind);
        Assert.True(problem.IsWarning);
        Assert.Contains(Policy, problem.Message, StringComparison.Ordinal);
        Assert.True(trusted.HasSignaturePolicy);
        Assert.Equal(Policy, trusted.SignaturePolicyOid);

        // The warning does not hide a real problem.
        Assert.Equal(PdfSignatureStatus.Indeterminate, untrusted.Status);
        Assert.Contains(untrusted.Problems, static item => item.Kind == PdfSignatureProblemKind.SignaturePolicyNotEnforced);
        Assert.Contains(untrusted.Problems, static item => !item.IsWarning);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_implied_or_unreadable_signature_policy_is_reported_the_same_way(bool implied)
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside EPES root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside EPES signer");

        // The implied choice is a NULL; the other value is an INTEGER where the SignaturePolicyId sequence belongs.
        byte[] value = implied ? [0x05, 0x00] : [0x02, 0x01, 0x07];
        byte[] signed = Signed(signer, [root], cms => cms.SignedAttributes.Add(new AsnEncodedData(SignaturePolicyIdentifierOid, value)));

        PdfSignatureValidation validation = ValidateSingle(signed, Trusting(root));

        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
        Assert.Equal([PdfSignatureProblemKind.SignaturePolicyNotEnforced], validation.Problems.Select(static problem => problem.Kind));
        Assert.True(validation.HasSignaturePolicy);
        Assert.Null(validation.SignaturePolicyOid);
    }

    [Fact]
    public void Attribute_certificates_among_the_certificates_are_given_and_do_not_disturb_the_path()
    {
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside attribute root");
        using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside attribute signer");

        // CertificateChoices (RFC 5652 §10.2.2): v2AttrCert [2] IMPLICIT AttributeCertificateV2. The body is a stand-in; nothing
        // interprets an attribute certificate, the validation hands it over as a SEQUENCE.
        byte[] signed = Signed(signer, [root], edit: cms => WithCertificateChoice(cms, [0xA2, 0x03, 0x02, 0x01, 0x01]));

        PdfSignatureValidation validation = ValidateSingle(signed, Trusting(root));

        Assert.Equal(PdfSignatureStatus.Valid, validation.Status);
        Assert.Equal(new byte[] { 0x30, 0x03, 0x02, 0x01, 0x01 }, Assert.Single(validation.AttributeCertificates));
        Assert.Equal(signer.Thumbprint, validation.SignerCertificate?.Thumbprint);
        Assert.Equal([signer.Thumbprint, root.Thumbprint], validation.CertificatePath.Select(static certificate => certificate.Thumbprint));
    }

    private static PdfSignatureValidationOptions Trusting(X509Certificate2 root) => new PdfSignatureValidationOptions().WithTrustAnchors(root);

    /// <summary>
    /// A <c>SignaturePolicyIdentifier</c> naming <paramref name="policy"/>: the <c>SignaturePolicyId</c> sequence of its object identifier
    /// and a SHA-256 <c>sigPolicyHash</c> (ISO 32000-2 §12.8.3.4.4 refers to the CAdES attribute).
    /// </summary>
    private static byte[] PolicyIdentifier(string policy)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(policy);
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                }

                writer.WriteOctetString(SHA256.HashData("Broadside test signature policy"u8));
            }
        }

        return writer.Encode();
    }

    /// <summary>Adds <paramref name="choice"/> to the <c>certificates</c> field of a CMS <c>SignedData</c> (RFC 5652 §5.1); the field is not signed.</summary>
    private static byte[] WithCertificateChoice(byte[] cms, byte[] choice)
    {
        var context = new Asn1Tag(TagClass.ContextSpecific, 0);
        AsnReader contentInfo = new AsnReader(cms, AsnEncodingRules.BER).ReadSequence();
        string type = contentInfo.ReadObjectIdentifier();
        AsnReader signedData = contentInfo.ReadSequence(context).ReadSequence();
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(type);
            using (writer.PushSequence(context))
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                AsnReader certificates = signedData.ReadSetOf(skipSortOrderValidation: true, context);
                using (writer.PushSetOf(context))
                {
                    while (certificates.HasData)
                    {
                        writer.WriteEncodedValue(certificates.ReadEncodedValue().Span);
                    }

                    writer.WriteEncodedValue(choice);
                }

                while (signedData.HasData)
                {
                    writer.WriteEncodedValue(signedData.ReadEncodedValue().Span);
                }
            }
        }

        return writer.Encode();
    }
}
