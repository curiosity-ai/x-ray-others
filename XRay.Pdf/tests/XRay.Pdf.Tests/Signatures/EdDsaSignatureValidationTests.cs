using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Signatures;
using XRay.Pdf.Tests.Writing;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// EdDSA PDF signatures (ISO/TS 32002 §5.1.2 and §5.1.3, Table 4; RFC 8419) made by OpenSSL, an independent signer, validated through
/// <see cref="PdfDocument.ValidateSignatures"/>: Ed25519 with a SHA-512 message digest and Ed448 with a SHAKE256 one (ISO/TS 32001
/// §5.1.4), each issued by a certification authority of the other curve so that the certificate path's EdDSA signatures are
/// verified too. Skipped where OpenSSL 3 is not installed.
/// </summary>
public sealed class EdDsaSignatureValidationTests
{
    private static readonly Lazy<X509Certificate2> Placeholder = new(() => TestCertificates.SelfSigned("CN=Broadside placeholder signer with a long name to reserve room", keySize: 4096));

    [Theory]
    [InlineData("ed25519", "sha512", "ed448", "SHA512")]
    [InlineData("ed448", "shake256", "ed25519", "SHAKE256")]
    public void An_eddsa_signature_from_openssl_verifies_with_openssl_and_validates(string leafAlgorithm, string digest, string rootAlgorithm, string digestName)
    {
        using var pki = new OpenSslPki(rootAlgorithm, leafAlgorithm);
        byte[] covered = [];
        byte[] cms = [];
        byte[] signed = SignedFileEditor.ReplaceSignature(Template(), bytes =>
        {
            covered = bytes;
            cms = pki.SignDetached(bytes, digest);
            return cms;
        });

        OpenSsl.VerifyCms(cms, covered, pki.Root);
        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(pki.Root));

        Assert.True(validation.Status == PdfSignatureStatus.Valid, string.Join("; ", validation.Problems));
        Assert.Equal(digestName, validation.DigestAlgorithm?.Name);
        Assert.Equal(pki.Leaf.Thumbprint, validation.SignerCertificate?.Thumbprint);
        Assert.Equal([pki.Leaf.Thumbprint, pki.Root.Thumbprint], validation.CertificatePath.Select(static certificate => certificate.Thumbprint));
    }

    [Theory]
    [InlineData("ed25519", "sha512")]
    [InlineData("ed448", "shake256")]
    public void A_changed_eddsa_signature_value_does_not_verify(string algorithm, string digest)
    {
        using var pki = new OpenSslPki(algorithm, algorithm);
        byte[] signed = SignedFileEditor.ReplaceSignature(Template(), bytes =>
        {
            byte[] cms = pki.SignDetached(bytes, digest);
            var decoded = new SignedCms();
            decoded.Decode(cms);
            byte[] value = decoded.SignerInfos[0].GetSignature();
            int at = cms.AsSpan().IndexOf(value);
            Assert.True(at > 0);
            cms[at + value.Length - 1] ^= 0x01;
            return cms;
        });

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(pki.Root));

        Assert.Equal(PdfSignatureStatus.Invalid, validation.Status);
        Assert.Contains(validation.Problems, static problem => problem.Kind == PdfSignatureProblemKind.SignatureValueInvalid);
    }

    [Fact]
    public void An_eddsa_signature_whose_signed_bytes_changed_is_a_digest_mismatch()
    {
        using var pki = new OpenSslPki("ed448", "ed448");
        byte[] signed = SignedFileEditor.ReplaceSignature(Template(), bytes => pki.SignDetached(bytes, "shake256"));
        SignedFileEditor.Replace(signed, "/Type /Page", "/Type /Pag ");

        PdfSignatureValidation validation = SignatureValidationTests.ValidateSingle(signed, SignatureValidationTests.Trusting(pki.Root));

        Assert.Equal(PdfSignatureStatus.Invalid, validation.Status);
        Assert.Contains(validation.Problems, static problem => problem.Kind == PdfSignatureProblemKind.DigestMismatch);
        Assert.DoesNotContain(validation.Problems, static problem => problem.Kind == PdfSignatureProblemKind.SignatureValueInvalid);
    }

    private static byte[] Template() => SignatureValidationTests.SignCorpusFile("empty-page.pdf", new PdfCertificateSigner(Placeholder.Value));

    /// <summary>A root and a leaf certificate with EdDSA keys made by OpenSSL in a temporary directory, deleted on disposal.</summary>
    private sealed class OpenSslPki : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"xray-pdf-{Guid.NewGuid():N}");

        public OpenSslPki(string rootAlgorithm, string leafAlgorithm)
        {
            Run("version");
            Directory.CreateDirectory(_directory);
            string extensions = File("leaf.cnf");
            System.IO.File.WriteAllText(extensions, "keyUsage=critical,digitalSignature,nonRepudiation\n");
            Run("genpkey", "-algorithm", rootAlgorithm, "-out", File("root.key"));
            Run(
                "req", "-x509", "-new", "-key", File("root.key"), "-subj", $"/CN=Broadside {rootAlgorithm} root", "-days", "30",
                "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign", "-out", File("root.pem"));
            Run("genpkey", "-algorithm", leafAlgorithm, "-out", File("leaf.key"));
            Run("req", "-new", "-key", File("leaf.key"), "-subj", $"/CN=Broadside {leafAlgorithm} signer", "-out", File("leaf.csr"));
            Run(
                "x509", "-req", "-in", File("leaf.csr"), "-CA", File("root.pem"), "-CAkey", File("root.key"), "-set_serial", "7",
                "-days", "30", "-extfile", extensions, "-out", File("leaf.pem"));
            Root = X509Certificate2.CreateFromPem(System.IO.File.ReadAllText(File("root.pem")));
            Leaf = X509Certificate2.CreateFromPem(System.IO.File.ReadAllText(File("leaf.pem")));
        }

        public X509Certificate2 Root { get; }

        public X509Certificate2 Leaf { get; }

        /// <summary>
        /// A detached CMS signature over <paramref name="content"/> by the leaf, with signed attributes and both certificates
        /// (<c>openssl cms -sign</c>, which signs the DER-encoded signed attributes with PureEdDSA, RFC 8419 §3.1).
        /// </summary>
        public byte[] SignDetached(byte[] content, string digest)
        {
            System.IO.File.WriteAllBytes(File("content.bin"), content);
            Run(
                "cms", "-sign", "-binary", "-in", File("content.bin"), "-signer", File("leaf.pem"), "-inkey", File("leaf.key"),
                "-certfile", File("root.pem"), "-md", digest, "-nosmimecap", "-outform", "DER", "-out", File("signature.der"));
            return System.IO.File.ReadAllBytes(File("signature.der"));
        }

        public void Dispose()
        {
            Root.Dispose();
            Leaf.Dispose();
            Directory.Delete(_directory, recursive: true);
        }

        private static void Run(params string[] arguments)
        {
            (int exitCode, string output) = ExternalTool.RunCommand("openssl", arguments);
            Assert.SkipWhen(output.Contains("eddsa_digest_signverify_init:invalid digest", StringComparison.Ordinal), "This version of OpenSSL does not sign CMS with EdDSA.");
            Assert.True(exitCode == 0, output);
        }

        private string File(string name) => Path.Combine(_directory, name);
    }
}
