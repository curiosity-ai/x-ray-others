using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using XRay.Pdf.Security.Cryptography;

namespace XRay.Pdf.Signatures;

/// <summary>
/// A signer whose key is a credential of a remote signing service that implements the Cloud Signature Consortium (CSC) API v2, the
/// interface of eIDAS remote qualified signature creation devices: the certificates come from <c>credentials/info</c>, and each digest
/// is signed by <c>signatures/signHash</c>, after <c>credentials/authorize</c> when the credential needs Signature Activation Data.
/// </summary>
/// <remarks>
/// <para>
/// CSC API v2.0.0.2 §7.2 (the service base URI), §11.5 (<c>credentials/info</c>), §11.6 (<c>credentials/authorize</c>), §11.10
/// (<c>signatures/signHash</c>) and §10 (errors); ISO 32000-2 §12.8.3.3 (the CMS signature the document builds around the value).
/// Only version 2 of the API is spoken, synchronously (<c>operationMode</c> S), one hash per request. The application supplies the
/// OAuth 2.0 access token through <see cref="PdfCscAuthorization"/>; the library runs no OAuth flow.
/// </para>
/// <para>
/// The <c>signAlgo</c> sent is the key's algorithm (<c>rsaEncryption</c>, <c>ecPublicKey</c>) with <c>hashAlgorithmOID</c>, or the
/// algorithm with the digest built in (<c>sha256WithRSAEncryption</c>, <c>ecdsa-with-SHA256</c> and so on) when the credential's
/// <c>key/algo</c> lists only that; RSASSA-PSS is <c>id-RSASSA-PSS</c> with its parameters in <c>signAlgoParams</c> (RFC 4055 §3.1).
/// Every value the service returns is verified with the certificate's public key for the digest and algorithm sent, so a service
/// that signs another digest or with another hash algorithm is refused with <see cref="PdfCscException"/> and nothing is written.
/// (An RSA value over a SHA-3 digest is not checked on a platform whose RSA has no SHA-3, such as macOS.)
/// </para>
/// <para>
/// The <see cref="HttpClient"/> is the transport and is not disposed. Signing is asynchronous only: use
/// <see cref="PdfDocument.SignAsync"/>; <see cref="SignDigest"/> throws. A signer is used by one signing call at a time; create one
/// per document being signed when signing several concurrently.
/// </para>
/// </remarks>
public sealed class PdfCscSigner : IPdfSigner
{
    private const string RsaEncryptionOid = "1.2.840.113549.1.1.1";
    private const string RsaPssOid = "1.2.840.113549.1.1.10";
    private const string EcPublicKeyOid = "1.2.840.10045.2.1";
    private const int MaximumResponseLength = 1 << 20;

    /// <summary>The RSASSA-PKCS1-v1_5 algorithms with a digest (RFC 8017 Appendix A.2.4; NIST CSOR for SHA-3).</summary>
    private static readonly string[] RsaPkcs1Oids =
    [
        "1.2.840.113549.1.1.11", "1.2.840.113549.1.1.12", "1.2.840.113549.1.1.13",
        "2.16.840.1.101.3.4.3.14", "2.16.840.1.101.3.4.3.15", "2.16.840.1.101.3.4.3.16",
    ];

    private readonly HttpClient _httpClient;
    private readonly PdfCscAuthorization _authorization;
    private readonly SigningKey _key;
    private readonly string[] _keyAlgorithms;
    private readonly bool _explicitAuthorization;

    private PdfCscSigner(
        HttpClient httpClient,
        Uri serviceUri,
        string credentialId,
        PdfCscAuthorization authorization,
        X509Certificate2 certificate,
        IReadOnlyList<X509Certificate2> chain,
        SigningKey key,
        RSASignaturePadding padding,
        string[] keyAlgorithms,
        bool explicitAuthorization)
    {
        _httpClient = httpClient;
        ServiceUri = serviceUri;
        CredentialId = credentialId;
        _authorization = authorization;
        Certificate = certificate;
        CertificateChain = chain;
        _key = key;
        RsaSignaturePadding = padding;
        _keyAlgorithms = keyAlgorithms;
        _explicitAuthorization = explicitAuthorization;
    }

    /// <summary>Gets the service's base URI, which the method names are appended to (<c>https://service.example/csc/v2/</c>).</summary>
    /// <remarks>CSC API v2.0.0.2 §7.2.</remarks>
    public Uri ServiceUri { get; }

    /// <summary>Gets the identifier of the credential that signs.</summary>
    /// <remarks>CSC API v2.0.0.2 §11.5, <c>credentialID</c>.</remarks>
    public string CredentialId { get; }

    /// <inheritdoc/>
    /// <remarks>CSC API v2.0.0.2 §11.5, <c>cert/certificates</c>: the first; ISO 32000-2 §12.8.3.3.1.</remarks>
    public X509Certificate2 Certificate { get; }

    /// <inheritdoc/>
    /// <remarks>CSC API v2.0.0.2 §11.5, <c>cert/certificates</c> with <c>certificates</c> "chain": the rest; ISO 32000-2 §12.8.3.3.1.</remarks>
    public IReadOnlyList<X509Certificate2> CertificateChain { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// RFC 8017 §8; RFC 4056 §2. The value given to <see cref="CreateAsync"/>; otherwise <see cref="RSASignaturePadding.Pss"/> for an
    /// <c>id-RSASSA-PSS</c> certificate key or a credential whose <c>key/algo</c> lists RSASSA-PSS and no PKCS #1 v1.5 algorithm, and
    /// <see cref="RSASignaturePadding.Pkcs1"/> otherwise.
    /// </remarks>
    public RSASignaturePadding RsaSignaturePadding { get; }

    /// <summary>
    /// Reads the credential with <c>credentials/info</c> (its certificate chain, key algorithms and authorization mode) and returns a
    /// signer over it.
    /// </summary>
    /// <param name="httpClient">The client requests go through; not disposed.</param>
    /// <param name="serviceUri">The service's absolute base URI, such as <c>https://service.example/csc/v2/</c>.</param>
    /// <param name="credentialId">The credential's identifier.</param>
    /// <param name="authorization">The access token, and where Signature Activation Data comes from.</param>
    /// <param name="rsaSignaturePadding">
    /// For an RSA key, <see cref="RSASignaturePadding.Pkcs1"/> or <see cref="RSASignaturePadding.Pss"/>; <see langword="null"/> (the
    /// default) chooses from the certificate and the credential's key algorithms.
    /// </param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="serviceUri"/> is not absolute, <paramref name="credentialId"/> is empty, or <paramref name="rsaSignaturePadding"/>
    /// is neither PKCS #1 v1.5 nor PSS, or is PKCS #1 v1.5 for an <c>id-RSASSA-PSS</c> key.
    /// </exception>
    /// <exception cref="PdfCscException">
    /// The service answered with an error, or its answer has no certificate, an unreadable one, or a disabled key.
    /// </exception>
    /// <exception cref="NotSupportedException">The certificate's key is not RSA or ECDSA on P-256, P-384 or P-521.</exception>
    /// <remarks>CSC API v2.0.0.2 §11.5; ISO 32000-2 §12.8.3.3.</remarks>
    public static async Task<PdfCscSigner> CreateAsync(
        HttpClient httpClient,
        Uri serviceUri,
        string credentialId,
        PdfCscAuthorization authorization,
        RSASignaturePadding? rsaSignaturePadding = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(serviceUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        ArgumentNullException.ThrowIfNull(authorization);
        if (!serviceUri.IsAbsoluteUri)
        {
            throw new ArgumentException("The CSC service's base URI must be absolute.", nameof(serviceUri));
        }

        if (rsaSignaturePadding is not null && rsaSignaturePadding != RSASignaturePadding.Pkcs1 && rsaSignaturePadding != RSASignaturePadding.Pss)
        {
            throw new ArgumentException("The RSA signature padding must be PKCS #1 v1.5 or PSS.", nameof(rsaSignaturePadding));
        }

        // §7.2: the method names are concatenated to the base URI, so it must end with a slash for Uri to keep its last segment.
        if (!serviceUri.AbsolutePath.EndsWith('/'))
        {
            serviceUri = new UriBuilder(serviceUri) { Path = serviceUri.AbsolutePath + "/" }.Uri;
        }

        (CscCredentialInfoResponse info, _) = await PostAsync(
            httpClient,
            serviceUri,
            "credentials/info",
            authorization.AccessToken,
            new CscCredentialInfoRequest(credentialId, "chain", CertInfo: false, AuthInfo: true),
            CscJsonContext.Default.CscCredentialInfoRequest,
            CscJsonContext.Default.CscCredentialInfoResponse,
            cancellationToken).ConfigureAwait(false);

        if (info.Key is null)
        {
            throw new PdfCscException($"The CSC service's credentials/info for '{credentialId}' has no key (CSC API v2.0.0.2 §11.5, key/status and key/algo are required).");
        }

        if (string.Equals(info.Key.Status, "disabled", StringComparison.Ordinal))
        {
            throw new PdfCscException($"The key of the CSC credential '{credentialId}' is disabled and cannot sign (CSC API v2.0.0.2 §11.4, key/status).");
        }

        if (info.Cert?.Certificates is not { Count: > 0 } encoded)
        {
            throw new PdfCscException($"The CSC service's credentials/info for '{credentialId}' returned no certificate (CSC API v2.0.0.2 §11.5, cert/certificates).");
        }

        var certificates = new List<X509Certificate2>(encoded.Count);
        foreach (string value in encoded)
        {
            try
            {
                certificates.Add(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(value)));
            }
            catch (Exception exception) when (exception is FormatException or CryptographicException)
            {
                throw new PdfCscException($"A certificate in the CSC service's credentials/info for '{credentialId}' is not a Base64 X.509 certificate.", exception);
            }
        }

        X509Certificate2 certificate = certificates[0];
        SigningKey key = CmsSignedData.ReadKey(certificate);
        if (key.Type == SigningKeyType.RsaPss && rsaSignaturePadding == RSASignaturePadding.Pkcs1)
        {
            throw new ArgumentException("The credential's id-RSASSA-PSS certificate key signs only with RSASSA-PSS (RFC 4055 §1.2).", nameof(rsaSignaturePadding));
        }

        string[] keyAlgorithms = info.Key.Algorithms is null ? [] : [.. info.Key.Algorithms];
        RSASignaturePadding padding = ChoosePadding(key, keyAlgorithms, rsaSignaturePadding);
        bool explicitAuthorization = string.Equals(info.Auth?.Mode, "explicit", StringComparison.Ordinal);
        return new PdfCscSigner(httpClient, serviceUri, credentialId, authorization, certificate, certificates[1..], key, padding, keyAlgorithms, explicitAuthorization);
    }

    /// <summary>Not supported: the CSC signer waits on the network. Sign with <see cref="PdfDocument.SignAsync"/>.</summary>
    /// <param name="digest">The digest to sign.</param>
    /// <param name="digestAlgorithm">The algorithm <paramref name="digest"/> was computed with.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="NotSupportedException">Always.</exception>
    /// <remarks>ISO 32000-2 §12.8.3.3.</remarks>
    public byte[] SignDigest(ReadOnlySpan<byte> digest, HashAlgorithmName digestAlgorithm) =>
        throw new NotSupportedException("The CSC signer calls a remote service and signs only asynchronously; use PdfDocument.SignAsync.");

    /// <summary>
    /// Signs <paramref name="digest"/> with the credential: obtains the Signature Activation Data for it when the credential needs it,
    /// asks <c>signatures/signHash</c> for the signature value, and checks the value against <see cref="Certificate"/>.
    /// </summary>
    /// <param name="digest">The digest to sign.</param>
    /// <param name="digestAlgorithm">The algorithm <paramref name="digest"/> was computed with.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The signature value.</returns>
    /// <exception cref="ArgumentException"><paramref name="digest"/> is not as long as a <paramref name="digestAlgorithm"/> digest.</exception>
    /// <exception cref="NotSupportedException"><paramref name="digestAlgorithm"/> is not one signing supports.</exception>
    /// <exception cref="PdfCscException">
    /// The service answered with an error (an expired access token is HTTP 401, never retried), authorization is still pending, or the
    /// value does not verify for the digest and algorithm sent.
    /// </exception>
    /// <remarks>CSC API v2.0.0.2 §11.6 and §11.10; ISO 32000-2 §12.8.3.3.</remarks>
    public async ValueTask<byte[]> SignDigestAsync(ReadOnlyMemory<byte> digest, HashAlgorithmName digestAlgorithm, CancellationToken cancellationToken)
    {
        string hashOid = CmsSignedData.DigestOid(digestAlgorithm);
        int length = IncrementalDigest.HashData(digestAlgorithm, []).Length;
        if (digest.Length != length)
        {
            throw new ArgumentException($"A {digestAlgorithm.Name} digest is {length} bytes, not {digest.Length}.", nameof(digest));
        }

        string hash = Convert.ToBase64String(digest.Span);
        string? sad = await GetSadAsync(digest, hash, hashOid, cancellationToken).ConfigureAwait(false);
        (string signAlgorithm, string? parameters, bool hashBuiltIn) = SignatureAlgorithm(digestAlgorithm);
        (CscSignHashResponse response, _) = await PostAsync(
            _httpClient,
            ServiceUri,
            "signatures/signHash",
            _authorization.AccessToken,
            new CscSignHashRequest(CredentialId, sad, [hash], hashBuiltIn ? null : hashOid, signAlgorithm, parameters, "S"),
            CscJsonContext.Default.CscSignHashRequest,
            CscJsonContext.Default.CscSignHashResponse,
            cancellationToken).ConfigureAwait(false);

        if (response.Signatures is not { Count: 1 } signatures)
        {
            throw new PdfCscException(
                $"The CSC service's signatures/signHash returned {response.Signatures?.Count ?? 0} signature values for one hash (CSC API v2.0.0.2 §11.10, signatures).");
        }

        byte[] value;
        try
        {
            value = Convert.FromBase64String(signatures[0]);
        }
        catch (FormatException exception)
        {
            throw new PdfCscException("The CSC service's signature value is not Base64 (CSC API v2.0.0.2 §11.10, signatures).", exception);
        }

        if (!Verifies(digest.Span, digestAlgorithm, value))
        {
            throw new PdfCscException(
                $"The signature value the CSC service returned does not verify with the credential's certificate for the {digestAlgorithm.Name} digest sent " +
                $"({signAlgorithm}); the service signed another digest, or with another hash algorithm or scheme.");
        }

        return value;
    }

    private static RSASignaturePadding ChoosePadding(SigningKey key, string[] keyAlgorithms, RSASignaturePadding? requested)
    {
        if (key.Type == SigningKeyType.RsaPss)
        {
            return RSASignaturePadding.Pss;
        }

        if (requested is not null)
        {
            return requested;
        }

        bool pss = keyAlgorithms.Contains(RsaPssOid, StringComparer.Ordinal);
        bool pkcs1 = keyAlgorithms.Any(algorithm => algorithm == RsaEncryptionOid || RsaPkcs1Oids.Contains(algorithm, StringComparer.Ordinal));
        return key.Type == SigningKeyType.Rsa && pss && !pkcs1 ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
    }

    /// <summary>
    /// The <c>signAlgo</c> to send, its <c>signAlgoParams</c>, and whether the algorithm names the digest (so <c>hashAlgorithmOID</c> is
    /// left out, CSC API v2.0.0.2 §11.10).
    /// </summary>
    private (string Algorithm, string? Parameters, bool HashBuiltIn) SignatureAlgorithm(HashAlgorithmName digestAlgorithm)
    {
        if (_key.Type == SigningKeyType.Ecdsa)
        {
            return Choose(EcPublicKeyOid, EcdsaOid(digestAlgorithm));
        }

        if (RsaSignaturePadding == RSASignaturePadding.Pss)
        {
            return (RsaPssOid, Convert.ToBase64String(CmsSignedData.RsaPssParameters(digestAlgorithm)), false);
        }

        return Choose(RsaEncryptionOid, RsaPkcs1Oid(digestAlgorithm));

        // The key's algorithm with hashAlgorithmOID when the credential lists it (or lists neither); else the one with the digest.
        (string, string?, bool) Choose(string keyAlgorithm, string withDigest) =>
            !_keyAlgorithms.Contains(keyAlgorithm, StringComparer.Ordinal) && _keyAlgorithms.Contains(withDigest, StringComparer.Ordinal)
                ? (withDigest, null, true)
                : (keyAlgorithm, null, false);
    }

    private static string EcdsaOid(HashAlgorithmName digestAlgorithm) =>
        digestAlgorithm == HashAlgorithmName.SHA256 ? "1.2.840.10045.4.3.2"
        : digestAlgorithm == HashAlgorithmName.SHA384 ? "1.2.840.10045.4.3.3"
        : digestAlgorithm == HashAlgorithmName.SHA512 ? "1.2.840.10045.4.3.4"
        : digestAlgorithm == CmsSignedData.Sha3_256 ? "2.16.840.1.101.3.4.3.10"
        : digestAlgorithm == CmsSignedData.Sha3_384 ? "2.16.840.1.101.3.4.3.11"
        : "2.16.840.1.101.3.4.3.12";

    private static string RsaPkcs1Oid(HashAlgorithmName digestAlgorithm) =>
        digestAlgorithm == HashAlgorithmName.SHA256 ? RsaPkcs1Oids[0]
        : digestAlgorithm == HashAlgorithmName.SHA384 ? RsaPkcs1Oids[1]
        : digestAlgorithm == HashAlgorithmName.SHA512 ? RsaPkcs1Oids[2]
        : digestAlgorithm == CmsSignedData.Sha3_256 ? RsaPkcs1Oids[3]
        : digestAlgorithm == CmsSignedData.Sha3_384 ? RsaPkcs1Oids[4]
        : RsaPkcs1Oids[5];

    /// <summary>The SAD for one hash: the application's callback, or <c>credentials/authorize</c> for an explicit credential, or none.</summary>
    private async ValueTask<string?> GetSadAsync(ReadOnlyMemory<byte> digest, string hash, string hashOid, CancellationToken cancellationToken)
    {
        if (_authorization.GetSad is { } getSad)
        {
            string sad = await getSad(digest, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrEmpty(sad)
                ? throw new PdfCscException("The credential authorization callback returned no Signature Activation Data.")
                : sad;
        }

        if (!_explicitAuthorization)
        {
            return null;
        }

        List<CscAuthData>? authenticationData = null;
        if (_authorization.GetAuthenticationData is { } getAuthenticationData)
        {
            IReadOnlyDictionary<string, string> objects = await getAuthenticationData(digest, cancellationToken).ConfigureAwait(false);
            authenticationData = [.. objects.Select(item => new CscAuthData(item.Key, item.Value))];
        }

        (CscAuthorizeResponse response, HttpStatusCode status) = await PostAsync(
            _httpClient,
            ServiceUri,
            "credentials/authorize",
            _authorization.AccessToken,
            new CscAuthorizeRequest(CredentialId, 1, [hash], hashOid, authenticationData),
            CscJsonContext.Default.CscAuthorizeRequest,
            CscJsonContext.Default.CscAuthorizeResponse,
            cancellationToken).ConfigureAwait(false);

        if (status == HttpStatusCode.Accepted || string.IsNullOrEmpty(response.Sad))
        {
            throw new PdfCscException(
                "The CSC service's credentials/authorize returned no Signature Activation Data (an authorization still under way, HTTP 202, is not polled); " +
                "obtain the SAD yourself and supply it with PdfCscAuthorization.WithCredentialAuthorization (CSC API v2.0.0.2 §11.6, §11.7).");
        }

        return response.Sad;
    }

    private bool Verifies(ReadOnlySpan<byte> digest, HashAlgorithmName digestAlgorithm, byte[] value)
    {
        if (_key.Type == SigningKeyType.Ecdsa)
        {
            using ECDsa ecdsa = Certificate.GetECDsaPublicKey()!;
            DSASignatureFormat format = value.Length == 2 * ((_key.Size + 7) / 8)
                ? DSASignatureFormat.IeeeP1363FixedFieldConcatenation
                : DSASignatureFormat.Rfc3279DerSequence;
            try
            {
                return ecdsa.VerifyHash(digest, value, format);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        using RSA rsa = RSA.Create();
        rsa.ImportRSAPublicKey(Certificate.PublicKey.EncodedKeyValue.RawData, out _); // the RSAPublicKey of either RSA key type
        try
        {
            return rsa.VerifyHash(digest, value, digestAlgorithm, RsaSignaturePadding);
        }
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException && CmsSignedData.IsSha3(digestAlgorithm))
        {
            return true; // the platform's RSA has no SHA-3: the value cannot be checked here
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static async Task<(TResponse Response, HttpStatusCode Status)> PostAsync<TRequest, TResponse>(
        HttpClient httpClient,
        Uri serviceUri,
        string method,
        string accessToken,
        TRequest request,
        JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TResponse> responseType,
        CancellationToken cancellationToken)
        where TResponse : class
    {
        var uri = new Uri(serviceUri, method);
        byte[] body;
        HttpStatusCode status;
        try
        {
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(request, requestType));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            using var message = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using HttpResponseMessage answer = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            status = answer.StatusCode;
            body = await ReadBodyAsync(answer.Content, method, cancellationToken).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode)
            {
                throw ErrorResponse(method, answer, body);
            }
        }
        catch (HttpRequestException exception)
        {
            throw new PdfCscException($"The CSC request {method} to {uri} failed: {exception.Message}", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PdfCscException($"The CSC request {method} to {uri} timed out.", exception);
        }

        try
        {
            return (JsonSerializer.Deserialize(body, responseType)
                ?? throw new PdfCscException($"The CSC service's {method} response is empty."), status);
        }
        catch (JsonException exception)
        {
            throw new PdfCscException($"The CSC service's {method} response is not the JSON CSC API v2.0.0.2 defines: {exception.Message}", exception);
        }
    }

    private static PdfCscException ErrorResponse(string method, HttpResponseMessage answer, byte[] body)
    {
        CscErrorResponse? error = null;
        try
        {
            error = body.Length == 0 ? null : JsonSerializer.Deserialize(body, CscJsonContext.Default.CscErrorResponse);
        }
        catch (JsonException)
        {
            // Not the error JSON §10.1 requires; the status alone is reported.
        }

        string detail = error?.Error is null ? string.Empty : error.ErrorDescription is null ? $": {error.Error}" : $": {error.Error}: {error.ErrorDescription}";
        return new PdfCscException(
            $"The CSC service answered {method} with HTTP {(int)answer.StatusCode} {answer.ReasonPhrase}{detail} (CSC API v2.0.0.2 §10.1).",
            answer.StatusCode,
            error?.Error,
            error?.ErrorDescription);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContent content, string method, CancellationToken cancellationToken)
    {
        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaximumResponseLength)
                {
                    throw new PdfCscException($"The CSC service's {method} response is longer than {MaximumResponseLength} bytes.");
                }

                buffer.Write(chunk.AsSpan(0, read));
            }

            return buffer.ToArray();
        }
    }
}
