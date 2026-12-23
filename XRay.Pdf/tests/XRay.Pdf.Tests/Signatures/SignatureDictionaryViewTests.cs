using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Signatures;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// The typed views over what a signature field carries besides its value's bytes: the seed value and certificate seed
/// value dictionaries (ISO 32000-2 §12.7.5.5, Tables 237 and 238; ISO/TS 32001 §5.1.2), the signature dictionary's descriptive
/// entries and signature references (§12.8.1, Tables 255 and 256; ISO/TS 32001 §5.1.3) and the catalog's legal attestation
/// (§12.8.7, Table 264). They are live views: each test writes the COS entries and reads them back through the view.
/// </summary>
public sealed class SignatureDictionaryViewTests
{
    [Fact]
    public void The_corpus_seed_value_reads_through_the_typed_view()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;

        PdfSignatureSeedValue seed = Assert.IsType<PdfSignatureSeedValue>(field.Seed);

        Assert.Same(field.SeedValue, seed.Dictionary);
        Assert.Equal("Adobe.PPKLite", seed.Filter);
        Assert.Equal(PdfSeedValueFlags.Filter, seed.RequiredConstraints);
        Assert.Empty(seed.SubFilters);
        Assert.Empty(seed.DigestMethods);
        Assert.Null(seed.Certificate);
        Assert.Null(seed.ModificationPermissions);
        Assert.Equal(PdfSeedValueLockDocument.Auto, seed.LockDocument);
        Assert.False(seed.AddRevocationInfo);
        Assert.False(seed.TimestampRequired);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_field_without_a_seed_value_has_no_view()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;
        field.Dictionary.Remove(new CosName("SV"));

        Assert.Null(field.Seed);
    }

    [Fact]
    public void Every_seed_value_entry_reads_as_table_237_defines_it()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;
        CosDictionary sv = field.SeedValue!;
        sv[new CosName("Ff")] = new CosInteger(1 | 2 | 64 | 256);
        sv[new CosName("SubFilter")] = new CosArray([new CosName("ETSI.CAdES.detached"), new CosName("adbe.pkcs7.detached")]);
        sv[new CosName("DigestMethod")] = new CosArray([new CosName("SHA256"), new CosName("SHA3-512"), new CosName("SHAKE256"), new CosName("RIPEMD160")]);
        sv[new CosName("V")] = new CosInteger(3);
        sv[new CosName("Reasons")] = new CosArray([Text("I approve"), Text("I have reviewed")]);
        sv[new CosName("MDP")] = new CosDictionary { [new CosName("P")] = new CosInteger(2) };
        sv[new CosName("TimeStamp")] = new CosDictionary { [new CosName("URL")] = Text("http://tsa.broadside.test/"), [new CosName("Ff")] = new CosInteger(1) };
        sv[new CosName("LegalAttestation")] = new CosArray([Text("No dynamic content")]);
        sv[new CosName("AddRevInfo")] = CosBoolean.True;
        sv[new CosName("LockDocument")] = new CosName("true");
        sv[new CosName("AppearanceFilter")] = Text("Company seal");

        PdfSignatureSeedValue seed = field.Seed!;

        Assert.Equal(PdfSeedValueFlags.Filter | PdfSeedValueFlags.SubFilter | PdfSeedValueFlags.DigestMethod | PdfSeedValueFlags.AppearanceFilter, seed.RequiredConstraints);
        Assert.Equal(["ETSI.CAdES.detached", "adbe.pkcs7.detached"], seed.SubFilters);
        Assert.Equal(["SHA256", "SHA3-512", "SHAKE256", "RIPEMD160"], seed.DigestMethods);
        Assert.Equal(3, seed.Version);
        Assert.Equal(["I approve", "I have reviewed"], seed.Reasons);
        Assert.Equal(2, seed.ModificationPermissions);
        Assert.Equal(new Uri("http://tsa.broadside.test/"), seed.TimestampUrl);
        Assert.True(seed.TimestampRequired);
        Assert.Equal(["No dynamic content"], seed.LegalAttestations);
        Assert.True(seed.AddRevocationInfo);
        Assert.Equal(PdfSeedValueLockDocument.Lock, seed.LockDocument);
        Assert.Equal("Company seal", seed.AppearanceFilter);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Malformed_seed_value_entries_read_as_their_defaults_and_are_reported()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;
        CosDictionary sv = field.SeedValue!;
        sv[new CosName("DigestMethod")] = new CosArray([new CosName("SHA256"), new CosName("WHIRLPOOL")]);
        sv[new CosName("MDP")] = new CosDictionary { [new CosName("P")] = new CosInteger(7) };
        sv[new CosName("AddRevInfo")] = new CosInteger(1);
        sv[new CosName("LockDocument")] = new CosName("maybe");
        sv[new CosName("V")] = Text("three");
        PdfSignatureSeedValue seed = field.Seed!;

        // The unknown digest name is kept (a signer that knows it can still honor it) and reported.
        Assert.Equal(["SHA256", "WHIRLPOOL"], seed.DigestMethods);
        Assert.Null(seed.ModificationPermissions);
        Assert.False(seed.AddRevocationInfo);
        Assert.Equal(PdfSeedValueLockDocument.Auto, seed.LockDocument);
        Assert.Null(seed.Version);

        // One diagnostic per code and object: the field's first malformed entry is the one recorded.
        Assert.Equal("FieldEntryInvalid", Assert.Single(document.Diagnostics).Code);
    }

    [Fact]
    public void A_certificate_seed_value_reads_as_table_238_defines_it()
    {
        using X509Certificate2 authority = ValidationCertificates.Authority("CN=Broadside seed value authority");
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;
        field.SeedValue![new CosName("Cert")] = new CosDictionary
        {
            [new CosName("Type")] = new CosName("SVCert"),
            [new CosName("Ff")] = new CosInteger(2 | 8 | 32 | 16),
            [new CosName("Subject")] = new CosArray([new CosString(authority.RawData, hexadecimal: true)]),
            [new CosName("SubjectDN")] = new CosArray([new CosDictionary { [new CosName("cn")] = Text("Doe"), [new CosName("2.5.4.10")] = Text("Broadside") }]),
            [new CosName("KeyUsage")] = new CosArray([Text("1X0")]),
            [new CosName("Issuer")] = new CosArray([new CosString(authority.RawData, hexadecimal: true)]),
            [new CosName("OID")] = new CosArray([Text("2.16.840.1.113733.1.7.1.1")]),
            [new CosName("URL")] = Text("https://enroll.broadside.test/"),
            [new CosName("URLType")] = new CosName("ASSP"),
            [new CosName("SignaturePolicyOID")] = Text("2.16.76.1.7.1.1.2.3"),
            [new CosName("SignaturePolicyHashValue")] = new CosString([1, 2, 3, 4], hexadecimal: true),
            [new CosName("SignaturePolicyHashAlgorithm")] = new CosName("SHA256"),
            [new CosName("SignaturePolicyCommitmentType")] = new CosArray([Text("1.2.840.113549.1.9.16.6.1")]),
        };

        PdfCertificateSeedValue certificate = Assert.IsType<PdfCertificateSeedValue>(field.Seed!.Certificate);

        // Bit 5 (16) is not defined by Table 238 and is masked off.
        Assert.Equal(PdfCertificateSeedValueFlags.Issuer | PdfCertificateSeedValueFlags.SubjectDN | PdfCertificateSeedValueFlags.KeyUsage, certificate.RequiredConstraints);
        Assert.Equal(authority.RawData, Assert.Single(certificate.Subjects));
        IReadOnlyDictionary<string, string> name = Assert.Single(certificate.SubjectDistinguishedNames);
        Assert.Equal("Doe", name["cn"]);
        Assert.Equal("Broadside", name["2.5.4.10"]);
        Assert.Equal(["1X0"], certificate.KeyUsages);
        Assert.Equal(authority.RawData, Assert.Single(certificate.Issuers));
        Assert.Equal(["2.16.840.1.113733.1.7.1.1"], certificate.PolicyOids);
        Assert.Equal(new Uri("https://enroll.broadside.test/"), certificate.Url);
        Assert.Equal("ASSP", certificate.AddressType);
        Assert.Equal("2.16.76.1.7.1.1.2.3", certificate.SignaturePolicyOid);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, certificate.SignaturePolicyHashValue?.ToArray());
        Assert.Equal("SHA256", certificate.SignaturePolicyHashAlgorithm);
        Assert.Equal(["1.2.840.113549.1.9.16.6.1"], certificate.SignaturePolicyCommitmentTypes);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void An_empty_certificate_seed_value_reads_its_defaults()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;
        field.SeedValue![new CosName("Cert")] = new CosDictionary();

        PdfCertificateSeedValue certificate = field.Seed!.Certificate!;

        Assert.Equal(PdfCertificateSeedValueFlags.None, certificate.RequiredConstraints);
        Assert.Empty(certificate.Subjects);
        Assert.Empty(certificate.SubjectDistinguishedNames);
        Assert.Empty(certificate.KeyUsages);
        Assert.Empty(certificate.Issuers);
        Assert.Empty(certificate.PolicyOids);
        Assert.Null(certificate.Url);
        Assert.Equal("Browser", certificate.AddressType);
        Assert.Null(certificate.SignaturePolicyOid);
        Assert.Null(certificate.SignaturePolicyHashValue);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void An_unsigned_field_has_no_signature_view()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfSignatureField)document.AcroForm!.FindField("sig")!;

        Assert.Null(field.Signature);
    }

    [Fact]
    public void A_signature_written_by_the_library_reads_through_the_view()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside view signer");
        var time = new DateTimeOffset(2026, 3, 14, 15, 9, 26, TimeSpan.Zero);
        byte[] signed = SignatureValidationTests.SignCorpusFile(
            "empty-page.pdf",
            new PdfCertificateSigner(certificate),
            new PdfSignatureOptions().WithSigningTime(time).WithReason("Approved").WithLocation("Lisbon").WithCertification(PdfCertificationPermissions.FormFilling));
        using PdfDocument document = PdfDocument.Open(signed);
        PdfSignatureField field = document.AcroForm!.TerminalFields.OfType<PdfSignatureField>().Single();

        PdfSignature signature = Assert.IsType<PdfSignature>(field.Signature);

        Assert.Same(field, signature.Field);
        Assert.False(signature.IsDocumentTimestamp);
        Assert.Equal("Adobe.PPKLite", signature.Filter);
        Assert.Equal("adbe.pkcs7.detached", signature.SubFilter);
        Assert.Equal("Approved", signature.Reason);
        Assert.Equal("Lisbon", signature.Location);
        Assert.Equal(time, signature.SigningTime?.Value);
        Assert.Null(signature.Changes);
        Assert.Empty(signature.Certificates);
        Assert.Null(signature.BuildProperties);

        // §12.8.2.2: the certification signature's reference names the DocMDP transform and its permission.
        PdfSignatureReference reference = Assert.Single(signature.References);
        Assert.Equal("DocMDP", reference.TransformMethod);
        Assert.Equal(new CosInteger(2), reference.TransformParameters![new CosName("P")]);
        Assert.Empty(document.Diagnostics);
    }

    [Theory]
    [InlineData("SHA256", "SHA256")]
    [InlineData("SHA384", "SHA384")]
    [InlineData("SHA3-256", "SHA3-256")]
    [InlineData("SHA3-384", "SHA3-384")]
    public void A_signature_reference_names_the_digest_the_signature_was_made_with(string digest, string expected)
    {
        // ISO/TS 32001 §5.1.3 adds SHA3-256, SHA3-384 and SHA3-512 to the DigestMethod names of Table 256. ECDSA signs SHA-3 digests
        // on every platform.
        var algorithm = new System.Security.Cryptography.HashAlgorithmName(digest);
        System.Security.Cryptography.ECCurve curve = digest.EndsWith("384", StringComparison.Ordinal) ? System.Security.Cryptography.ECCurve.NamedCurves.nistP384 : System.Security.Cryptography.ECCurve.NamedCurves.nistP256;
        using X509Certificate2 certificate = TestCertificates.SelfSignedEcdsa("CN=Broadside reference signer", curve);
        byte[] signed = SignatureValidationTests.SignCorpusFile(
            "empty-page.pdf",
            new PdfCertificateSigner(certificate),
            new PdfSignatureOptions().WithDigestAlgorithm(algorithm).WithCertification(PdfCertificationPermissions.FormFilling));
        using PdfDocument document = PdfDocument.Open(signed);

        PdfSignatureReference reference = Assert.Single(document.AcroForm!.TerminalFields.OfType<PdfSignatureField>().Single().Signature!.References);

        Assert.Equal(expected, reference.DigestMethod);
        Assert.Empty(document.Diagnostics);
        Assert.Equal(PdfSignatureStatus.Valid, SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(certificate)).Status);
    }

    [Fact]
    public void The_entries_the_library_does_not_write_read_as_table_255_defines_them()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside view signer");
        byte[] signed = SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(certificate));
        using PdfDocument document = PdfDocument.Open(signed);
        PdfSignatureField field = document.AcroForm!.TerminalFields.OfType<PdfSignatureField>().Single();
        PdfSignature signature = field.Signature!;
        CosDictionary dictionary = signature.Dictionary;
        dictionary[new CosName("Name")] = Text("Jane Doe");
        dictionary[new CosName("ContactInfo")] = Text("jane@broadside.test");
        dictionary[new CosName("Changes")] = new CosArray([new CosInteger(1), new CosInteger(2), new CosInteger(3)]);
        dictionary[new CosName("Cert")] = new CosArray([new CosString(certificate.RawData, hexadecimal: true)]);
        dictionary[new CosName("Prop_Build")] = new CosDictionary { [new CosName("App")] = new CosDictionary { [new CosName("Name")] = new CosName("Broadside") } };
        dictionary[new CosName("Prop_AuthTime")] = new CosInteger(30);
        dictionary[new CosName("Prop_AuthType")] = new CosName("PIN");
        dictionary[new CosName("Reference")] = new CosArray(
        [
            new CosDictionary
            {
                [new CosName("Type")] = new CosName("SigRef"),
                [new CosName("TransformMethod")] = new CosName("FieldMDP"),
                [new CosName("TransformParams")] = new CosDictionary { [new CosName("Action")] = new CosName("All") },
                [new CosName("Data")] = new CosName("Catalog"),
                [new CosName("DigestMethod")] = new CosName("SHA3-256"),
            },
        ]);

        Assert.Equal("Jane Doe", signature.Name);
        Assert.Equal("jane@broadside.test", signature.ContactInfo);
        Assert.Equal(new PdfSignatureChanges(1, 2, 3), signature.Changes);
        Assert.Equal(certificate.RawData, Assert.Single(signature.Certificates));
        Assert.True(signature.BuildProperties!.ContainsKey(new CosName("App")));
        Assert.Equal(30, signature.AuthenticationTime);
        Assert.Equal("PIN", signature.AuthenticationType);
        PdfSignatureReference reference = Assert.Single(signature.References);
        Assert.Equal("FieldMDP", reference.TransformMethod);
        Assert.Equal(new CosName("All"), reference.TransformParameters![new CosName("Action")]);
        Assert.Equal(new CosName("Catalog"), reference.Data);

        // ISO/TS 32001 §5.1.3 adds the SHA-3 names to Table 256.
        Assert.Equal("SHA3-256", reference.DigestMethod);
        Assert.Empty(document.Diagnostics);

        // A single certificate may be a byte string rather than an array of one (Table 255).
        dictionary[new CosName("Cert")] = new CosString(certificate.RawData, hexadecimal: true);
        Assert.Equal(certificate.RawData, Assert.Single(signature.Certificates));
    }

    [Fact]
    public void Malformed_signature_dictionary_entries_read_as_absent_and_are_reported()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside view signer");
        byte[] signed = SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(certificate));
        using PdfDocument document = PdfDocument.Open(signed);
        PdfSignature signature = document.AcroForm!.TerminalFields.OfType<PdfSignatureField>().Single().Signature!;
        signature.Dictionary[new CosName("Changes")] = new CosArray([new CosInteger(1), new CosInteger(2)]);
        signature.Dictionary[new CosName("Cert")] = new CosInteger(4);
        signature.Dictionary[new CosName("Reference")] = new CosArray([new CosDictionary { [new CosName("DigestMethod")] = new CosName("CRC32") }]);

        Assert.Null(signature.Changes);
        Assert.Empty(signature.Certificates);
        Assert.Equal("CRC32", Assert.Single(signature.References).DigestMethod);

        // One diagnostic per code and object: the field's first malformed entry is the one recorded.
        Assert.Equal("FieldEntryInvalid", Assert.Single(document.Diagnostics).Code);
    }

    [Fact]
    public void A_document_without_a_legal_dictionary_has_no_legal_attestation()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));

        Assert.Null(document.LegalAttestation);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void The_legal_attestation_reads_as_table_264_defines_it()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));
        document.Catalog[new CosName("Legal")] = new CosDictionary
        {
            [new CosName("JavaScriptActions")] = new CosInteger(2),
            [new CosName("URIActions")] = new CosInteger(5),
            [new CosName("TrueTypeFonts")] = new CosInteger(1),
            [new CosName("NonEmbeddedFonts")] = new CosInteger(3),
            [new CosName("ExternalRefXobjects")] = new CosInteger(4),
            [new CosName("DevDepGS_OP")] = new CosInteger(6),
            [new CosName("Annotations")] = new CosInteger(7),
            [new CosName("OptionalContent")] = CosBoolean.True,
            [new CosName("Attestation")] = Text("The JavaScript validates the form fields."),
        };

        PdfLegalAttestation legal = Assert.IsType<PdfLegalAttestation>(document.LegalAttestation);

        Assert.Equal(2, legal.JavaScriptActions);
        Assert.Equal(5, legal.UriActions);
        Assert.Equal(1, legal.TrueTypeFonts);
        Assert.Equal(3, legal.NonEmbeddedFonts);
        Assert.Equal(4, legal.ExternalReferenceXObjects);
        Assert.Equal(6, legal.OverprintReferences);
        Assert.Equal(7, legal.Annotations);
        Assert.True(legal.OptionalContent);
        Assert.Equal("The JavaScript validates the form fields.", legal.Attestation);
        Assert.Null(legal.LaunchActions);
        Assert.Null(legal.MovieActions);
        Assert.Null(legal.HalftoneReferences);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_legal_entry_that_is_not_a_dictionary_is_reported()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));
        document.Catalog[new CosName("Legal")] = new CosInteger(1);

        Assert.Null(document.LegalAttestation);
        Assert.Equal("CatalogEntryInvalid", Assert.Single(document.Diagnostics).Code);
    }

    [Fact]
    public void A_legal_count_that_is_not_a_non_negative_integer_reads_as_absent_and_is_reported()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));
        document.Catalog[new CosName("Legal")] = new CosDictionary { [new CosName("LaunchActions")] = new CosInteger(-1), [new CosName("SoundActions")] = Text("two") };

        PdfLegalAttestation legal = document.LegalAttestation!;

        Assert.Null(legal.LaunchActions);
        Assert.Null(legal.SoundActions);
        Assert.Equal("CatalogEntryInvalid", Assert.Single(document.Diagnostics).Code);
    }

    private static CosString Text(string text) => new(System.Text.Encoding.ASCII.GetBytes(text));
}
