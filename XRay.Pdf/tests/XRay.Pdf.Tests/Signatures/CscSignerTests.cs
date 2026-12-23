using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Signatures;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// <see cref="PdfCscSigner"/> against <see cref="TestCscService"/>, a Cloud Signature Consortium API v2 service inside the test process:
/// RSA PKCS #1 v1.5, RSASSA-PSS and ECDSA signatures that validate, Signature Activation Data per hash, error responses, and a service
/// that signs with another hash algorithm.
/// </summary>
public sealed class CscSignerTests
{
    private const string RsaEncryptionOid = "1.2.840.113549.1.1.1";
    private const string RsaPssOid = "1.2.840.113549.1.1.10";
    private const string EcPublicKeyOid = "1.2.840.10045.2.1";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_rsa_credential_reads_its_chain_and_signs_a_signature_that_validates()
    {
        (X509Certificate2 authority, X509Certificate2 leaf) = TestCertificates.Chain("CN=CSC signer");
        using (authority)
        using (leaf)
        using (var service = new TestCscService(leaf, authority))
        using (var http = new HttpClient(service, disposeHandler: false))
        {
            PdfCscSigner signer = await PdfCscSigner.CreateAsync(
                http, TestCscService.Address, TestCscService.CredentialId, PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken), cancellationToken: Cancellation);

            Assert.Equal(leaf.RawData, signer.Certificate.RawData);
            Assert.Equal(authority.RawData, Assert.Single(signer.CertificateChain).RawData);
            Assert.False(signer.Certificate.HasPrivateKey);
            Assert.Equal(RSASignaturePadding.Pkcs1, signer.RsaSignaturePadding);

            byte[] signed = await SignAsync(signer);

            Assert.Equal(PdfSignatureStatus.Valid, Validate(signed, authority).Status);
            Assert.Equal(["credentials/info", "signatures/signHash"], service.Requests.Select(request => request.Method));
            Assert.All(service.Authorizations, header => Assert.Equal("Bearer " + TestCscService.AccessToken, header));
            var signHash = service.Requests[1].Body;
            Assert.Equal(RsaEncryptionOid, (string?)signHash["signAlgo"]);
            Assert.Equal(Sha256Oid, (string?)signHash["hashAlgorithmOID"]);
            Assert.Equal("S", (string?)signHash["operationMode"]);
            Assert.Null(signHash["SAD"]);
            Assert.Equal(32, Convert.FromBase64String((string)signHash["hashes"]![0]!).Length);
        }
    }

    [Fact]
    public async Task A_credential_whose_key_algorithms_name_only_rsassa_pss_signs_with_pss_and_its_parameters()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC PSS signer");
        using var service = new TestCscService(certificate) { KeyAlgorithms = [RsaPssOid] };
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await CreateAsync(http);

        Assert.Equal(RSASignaturePadding.Pss, signer.RsaSignaturePadding);
        byte[] signed = await SignAsync(signer);

        Assert.Equal(PdfSignatureStatus.Valid, Validate(signed, certificate).Status);
        var signHash = service.Requests[^1].Body;
        Assert.Equal(RsaPssOid, (string?)signHash["signAlgo"]);

        // RFC 4055 §3.1: SHA-256, MGF1 with SHA-256, a 32-byte salt.
        var parameters = new AsnReader(Convert.FromBase64String((string)signHash["signAlgoParams"]!), AsnEncodingRules.DER).ReadSequence();
        Assert.Equal(Sha256Oid, parameters.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence().ReadObjectIdentifier());
        AsnReader mgf = parameters.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1)).ReadSequence();
        Assert.Equal("1.2.840.113549.1.1.8", mgf.ReadObjectIdentifier());
        Assert.Equal(Sha256Oid, mgf.ReadSequence().ReadObjectIdentifier());
        Assert.Equal(32, (int)parameters.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 2)).ReadInteger());
    }

    [Fact]
    public async Task Pss_can_be_asked_for_over_an_ordinary_rsa_key()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC PSS signer");
        using var service = new TestCscService(certificate) { KeyAlgorithms = [RsaEncryptionOid, RsaPssOid] };
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await PdfCscSigner.CreateAsync(
            http, TestCscService.Address, TestCscService.CredentialId, PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken), RSASignaturePadding.Pss, Cancellation);

        Assert.Equal(RSASignaturePadding.Pss, signer.RsaSignaturePadding);
        Assert.Equal(PdfSignatureStatus.Valid, Validate(await SignAsync(signer), certificate).Status);
    }

    [Theory]
    [InlineData("nistP256", "1.2.840.10045.4.3.2")]
    [InlineData("nistP384", "1.2.840.10045.4.3.3")]
    public async Task An_ecdsa_credential_signs_a_signature_that_validates_from_r_and_s(string curve, string ecdsaWithDigest)
    {
        using X509Certificate2 certificate = TestCertificates.SelfSignedEcdsa("CN=CSC ECDSA signer", ECCurve.CreateFromFriendlyName(curve));
        using var service = new TestCscService(certificate);
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await CreateAsync(http);

        byte[] signed = await SignAsync(signer);

        Assert.Equal(PdfSignatureStatus.Valid, Validate(signed, certificate).Status);
        Assert.Equal(EcPublicKeyOid, (string?)service.Requests[^1].Body["signAlgo"]);

        // A credential that lists only the algorithm with the digest gets it, without hashAlgorithmOID (CSC API v2.0.0.2 §11.10).
        service.KeyAlgorithms = [ecdsaWithDigest];
        PdfCscSigner combined = await CreateAsync(http);
        Assert.Equal(PdfSignatureStatus.Valid, Validate(await SignAsync(combined), certificate).Status);
        Assert.Equal(ecdsaWithDigest, (string?)service.Requests[^1].Body["signAlgo"]);
        Assert.Null(service.Requests[^1].Body["hashAlgorithmOID"]);
    }

    [Fact]
    public async Task The_credential_authorization_callback_gives_the_sad_for_each_hash_once()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC SCAL 2 signer");
        using var service = new TestCscService(certificate) { AuthMode = "explicit" };
        using var http = new HttpClient(service, disposeHandler: false);
        var hashes = new List<byte[]>();
        PdfCscAuthorization authorization = PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken)
            .WithCredentialAuthorization((hash, _) =>
            {
                hashes.Add(hash.ToArray());
                return ValueTask.FromResult(TestCscService.SadFor(hash)); // in an application: the OTP or push the user approves
            });
        PdfCscSigner signer = await PdfCscSigner.CreateAsync(http, TestCscService.Address, TestCscService.CredentialId, authorization, cancellationToken: Cancellation);

        byte[] first = await SignAsync(signer);
        byte[] second = await SignAsync(signer, "Signature2", first);

        Assert.Equal(2, hashes.Count);
        Assert.NotEqual(hashes[0], hashes[1]);
        var signHashes = service.Requests.Where(request => request.Method == "signatures/signHash").ToList();
        Assert.Equal(2, signHashes.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(Convert.ToBase64String(hashes[i]), (string?)signHashes[i].Body["hashes"]![0]);
            Assert.Equal(TestCscService.SadFor(hashes[i]), (string?)signHashes[i].Body["SAD"]);
        }

        Assert.DoesNotContain(service.Requests, request => request.Method == "credentials/authorize");
        using PdfDocument document = await PdfDocument.OpenAsync(second, Cancellation);
        IReadOnlyList<PdfSignatureValidation> results = await document.ValidateSignaturesAsync(new PdfSignatureValidationOptions().WithTrustAnchors(certificate), Cancellation);
        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Equal(PdfSignatureStatus.Valid, result.Status));
    }

    [Fact]
    public async Task An_explicit_credential_is_authorized_for_each_hash_with_the_authentication_data()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC explicit signer");
        using var service = new TestCscService(certificate) { AuthMode = "explicit" };
        using var http = new HttpClient(service, disposeHandler: false);
        int calls = 0;
        PdfCscAuthorization authorization = PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken)
            .WithAuthenticationData((_, _) =>
            {
                calls++;
                return ValueTask.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["PIN"] = TestCscService.Pin });
            });
        PdfCscSigner signer = await PdfCscSigner.CreateAsync(http, TestCscService.Address, TestCscService.CredentialId, authorization, cancellationToken: Cancellation);

        byte[] signed = await SignAsync(signer);

        Assert.Equal(1, calls);
        Assert.Equal(PdfSignatureStatus.Valid, Validate(signed, certificate).Status);
        Assert.Equal(["credentials/info", "credentials/authorize", "signatures/signHash"], service.Requests.Select(request => request.Method));
        var authorize = service.Requests[1].Body;
        Assert.Equal(Sha256Oid, (string?)authorize["hashAlgorithmOID"]);
        Assert.Equal((string?)authorize["hashes"]![0], (string?)service.Requests[2].Body["hashes"]![0]);
    }

    [Fact]
    public async Task Wrong_authentication_data_surfaces_the_services_error()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC explicit signer");
        using var service = new TestCscService(certificate) { AuthMode = "explicit" };
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscAuthorization authorization = PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken)
            .WithAuthenticationData((_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["PIN"] = "000000" }));
        PdfCscSigner signer = await PdfCscSigner.CreateAsync(http, TestCscService.Address, TestCscService.CredentialId, authorization, cancellationToken: Cancellation);

        PdfCscException exception = await Assert.ThrowsAsync<PdfCscException>(() => SignAsync(signer));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("invalid_authentication_data", exception.Error);
    }

    [Fact]
    public async Task An_error_response_becomes_a_csc_exception_with_its_error_and_description()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate) { Fault = CscFault.SignHashError };
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await CreateAsync(http);
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Bytes("empty-page.pdf"), Cancellation);
        using var output = new MemoryStream();

        PdfCscException exception = await Assert.ThrowsAsync<PdfCscException>(
            () => document.SignAsync(output, signer, cancellationToken: Cancellation));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("invalid_request", exception.Error);
        Assert.Equal("Invalid parameter signAlgo", exception.ErrorDescription);
        Assert.Contains("invalid_request: Invalid parameter signAlgo", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task A_token_that_expires_mid_sign_surfaces_the_401_without_a_retry()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate);
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await CreateAsync(http);
        service.Fault = CscFault.ExpiredToken;

        PdfCscException exception = await Assert.ThrowsAsync<PdfCscException>(() => SignAsync(signer));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Equal("expired_token", exception.Error);
        Assert.Single(service.Requests, request => request.Method == "signatures/signHash");
    }

    [Fact]
    public async Task A_bad_access_token_fails_when_the_credential_is_read()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate);
        using var http = new HttpClient(service, disposeHandler: false);

        PdfCscException exception = await Assert.ThrowsAsync<PdfCscException>(() => PdfCscSigner.CreateAsync(
            http, TestCscService.Address, TestCscService.CredentialId, PdfCscAuthorization.FromAccessToken("not-the-token"), cancellationToken: Cancellation));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }

    [Fact]
    public async Task A_signature_made_with_another_hash_algorithm_is_refused()
    {
        foreach (X509Certificate2 certificate in new[]
        {
            TestCertificates.SelfSigned("CN=CSC RSA signer"),
            TestCertificates.SelfSignedEcdsa("CN=CSC ECDSA signer", ECCurve.NamedCurves.nistP256),
        })
        {
            using (certificate)
            using (var service = new TestCscService(certificate) { Fault = CscFault.OtherHashAlgorithm })
            using (var http = new HttpClient(service, disposeHandler: false))
            {
                PdfCscSigner signer = await CreateAsync(http);
                using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Bytes("empty-page.pdf"), Cancellation);
                using var output = new MemoryStream();

                PdfCscException exception = await Assert.ThrowsAsync<PdfCscException>(() => document.SignAsync(output, signer, cancellationToken: Cancellation));

                Assert.Contains("does not verify", exception.Message, StringComparison.Ordinal);
                Assert.Null(exception.StatusCode);
                Assert.Equal(0, output.Length);
            }
        }
    }

    [Fact]
    public async Task Signing_synchronously_is_refused()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate);
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await CreateAsync(http);
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Bytes("empty-page.pdf"), Cancellation);
        using var output = new MemoryStream();

#pragma warning disable CA1849 // the synchronous Sign is what is refused
        Assert.Throws<NotSupportedException>(() => document.Sign(output, signer));
#pragma warning restore CA1849
        Assert.Equal(["credentials/info"], service.Requests.Select(request => request.Method));
    }

    [Fact]
    public async Task A_disabled_key_and_a_pending_authorization_are_refused()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate) { Fault = CscFault.DisabledKey };
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscException disabled = await Assert.ThrowsAsync<PdfCscException>(() => CreateAsync(http));
        Assert.Contains("disabled", disabled.Message, StringComparison.Ordinal);

        service.Fault = CscFault.AuthorizationPending;
        service.AuthMode = "explicit";
        PdfCscSigner signer = await CreateAsync(http);
        PdfCscException pending = await Assert.ThrowsAsync<PdfCscException>(() => SignAsync(signer));
        Assert.Contains("HTTP 202", pending.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_digest_of_the_wrong_length_and_bad_arguments_are_refused()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate);
        using var http = new HttpClient(service, disposeHandler: false);
        PdfCscSigner signer = await CreateAsync(http);

        await Assert.ThrowsAsync<ArgumentException>(async () => await signer.SignDigestAsync(new byte[20], HashAlgorithmName.SHA256, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => PdfCscSigner.CreateAsync(
            http, new Uri("/csc/v2/", UriKind.Relative), TestCscService.CredentialId, PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken), cancellationToken: Cancellation));
        Assert.Throws<ArgumentException>(() => PdfCscAuthorization.FromAccessToken(" "));
    }

    [Fact]
    public async Task A_base_uri_without_a_trailing_slash_keeps_its_last_segment()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=CSC signer");
        using var service = new TestCscService(certificate);
        using var http = new HttpClient(service, disposeHandler: false);

        PdfCscSigner signer = await PdfCscSigner.CreateAsync(
            http, new Uri("https://csc.broadside.test/csc/v2"), TestCscService.CredentialId, PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken), cancellationToken: Cancellation);

        Assert.Equal(TestCscService.Address, signer.ServiceUri);
        Assert.Equal("credentials/info", Assert.Single(service.Requests).Method);
    }

    private static Task<PdfCscSigner> CreateAsync(HttpClient http) =>
        PdfCscSigner.CreateAsync(http, TestCscService.Address, TestCscService.CredentialId, PdfCscAuthorization.FromAccessToken(TestCscService.AccessToken), cancellationToken: Cancellation);

    private static async Task<byte[]> SignAsync(PdfCscSigner signer, string fieldName = "Signature1", byte[]? file = null)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(file ?? Corpus.Bytes("empty-page.pdf"), Cancellation);
        using var output = new MemoryStream();
        await document.SignAsync(output, signer, new PdfSignatureOptions().WithFieldName(fieldName), Cancellation);
        return output.ToArray();
    }

    private static PdfSignatureValidation Validate(byte[] file, X509Certificate2 anchor)
    {
        using PdfDocument document = PdfDocument.Open(file);
        PdfSignatureValidation validation = Assert.Single(document.ValidateSignatures(new PdfSignatureValidationOptions().WithTrustAnchors(anchor)));
        Assert.True(validation.Status == PdfSignatureStatus.Valid, string.Join("; ", validation.Problems.Select(problem => problem.Message)));
        return validation;
    }
}
