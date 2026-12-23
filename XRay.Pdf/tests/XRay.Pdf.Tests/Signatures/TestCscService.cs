using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>What the in-process CSC service does wrong, to test that the signer notices.</summary>
public enum CscFault
{
    /// <summary>Answers correctly.</summary>
    None,

    /// <summary>Answers <c>signatures/signHash</c> with HTTP 400 and the error JSON of CSC API v2.0.0.2 §10.1.</summary>
    SignHashError,

    /// <summary>Answers <c>signatures/signHash</c> with HTTP 401 <c>expired_token</c>, as for a token that expired mid-sign.</summary>
    ExpiredToken,

    /// <summary>Signs the SHA-384 hash of the hash sent with SHA-384, not the hash sent with the algorithm sent.</summary>
    OtherHashAlgorithm,

    /// <summary>Answers <c>credentials/authorize</c> with HTTP 202 and a handle: authorization still under way.</summary>
    AuthorizationPending,

    /// <summary>Reports the credential's key as disabled.</summary>
    DisabledKey,
}

/// <summary>
/// A Cloud Signature Consortium API v2 remote signing service run inside the test process as an <see cref="HttpMessageHandler"/>, so
/// an <see cref="HttpClient"/> over it never touches the network. It holds one credential, <see cref="CredentialId"/>, over a
/// certificate with its private key, and answers <c>credentials/info</c> (§11.5), <c>credentials/authorize</c> (§11.6) and
/// <c>signatures/signHash</c> (§11.10). The Signature Activation Data for a hash is <see cref="SadFor"/> of it, so a test callback
/// can produce the one the service accepts; with <see cref="AuthMode"/> <c>explicit</c>, signHash refuses a hash without it
/// (SCAL 2: the SAD is bound to the hash).
/// </summary>
internal sealed class TestCscService(X509Certificate2 certificate, params X509Certificate2[] chain) : HttpMessageHandler
{
    /// <summary>Gets the base URI the tests give the signer; nothing resolves it.</summary>
    public static Uri Address { get; } = new("https://csc.broadside.test/csc/v2/");

    /// <summary>Gets the access token the service accepts.</summary>
    public static string AccessToken => "test-access-token";

    /// <summary>Gets the credential's identifier.</summary>
    public static string CredentialId => "credential-1";

    /// <summary>Gets the PIN an explicit credential's authorization needs.</summary>
    public static string Pin => "123456";

    /// <summary>Gets or sets the credential's <c>auth/mode</c>: <c>explicit</c> or <c>oauth2code</c>.</summary>
    public string AuthMode { get; set; } = "oauth2code";

    /// <summary>Gets or sets the credential's <c>key/algo</c>; by default the key's own algorithm.</summary>
    public string[]? KeyAlgorithms { get; set; }

    /// <summary>Gets or sets what the service does wrong.</summary>
    public CscFault Fault { get; set; }

    /// <summary>Gets the requests received: the method name and the JSON body.</summary>
    public List<(string Method, JsonObject Body)> Requests { get; } = [];

    /// <summary>Gets the authorization headers received.</summary>
    public List<string?> Authorizations { get; } = [];

    /// <summary>The SAD the service issues and accepts for the Base64 hash <paramref name="hash"/>.</summary>
    public static string SadFor(string hash) => "sad:" + hash;

    /// <summary>The SAD the service issues and accepts for <paramref name="hash"/>.</summary>
    public static string SadFor(ReadOnlyMemory<byte> hash) => SadFor(Convert.ToBase64String(hash.Span));

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The CSC signer must not send synchronously.");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/json", request.Content?.Headers.ContentType?.MediaType);
        string method = Address.MakeRelativeUri(request.RequestUri!).ToString();
        JsonObject body = Assert.IsType<JsonObject>(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)));
        Requests.Add((method, body));
        Authorizations.Add(request.Headers.Authorization?.ToString());
        if (request.Headers.Authorization is not { Scheme: "Bearer" } authorization || authorization.Parameter != AccessToken)
        {
            return Error(HttpStatusCode.Unauthorized, "invalid_request", "Malformed authorization header.");
        }

        Assert.Equal(CredentialId, (string?)body["credentialID"]);
        return method switch
        {
            "credentials/info" => Info(body),
            "credentials/authorize" => Authorize(body),
            "signatures/signHash" => SignHash(body),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private HttpResponseMessage Info(JsonObject body)
    {
        Assert.Equal("chain", (string?)body["certificates"]);
        string[] algorithms = KeyAlgorithms ?? [certificate.PublicKey.Oid.Value!];
        var certificates = new JsonArray([.. new[] { certificate }.Concat(chain).Select(item => (JsonNode)JsonValue.Create(Convert.ToBase64String(item.RawData)))]);
        var answer = new JsonObject
        {
            ["key"] = new JsonObject
            {
                ["status"] = Fault == CscFault.DisabledKey ? "disabled" : "enabled",
                ["algo"] = new JsonArray([.. algorithms.Select(algorithm => (JsonNode)JsonValue.Create(algorithm))]),
                ["len"] = 2048,
            },
            ["cert"] = new JsonObject { ["status"] = "valid", ["certificates"] = certificates },
            ["auth"] = new JsonObject { ["mode"] = AuthMode },
            ["SCAL"] = "2",
            ["multisign"] = 1,
        };
        return Json(HttpStatusCode.OK, answer);
    }

    private HttpResponseMessage Authorize(JsonObject body)
    {
        Assert.Equal("explicit", AuthMode);
        Assert.Equal(1, (int?)body["numSignatures"]);
        string hash = Assert.Single(body["hashes"]!.AsArray())!.GetValue<string>();
        if (Fault == CscFault.AuthorizationPending)
        {
            return Json(HttpStatusCode.Accepted, new JsonObject { ["handle"] = "pending-1" });
        }

        JsonArray? data = body["authData"]?.AsArray();
        bool pinGiven = data is not null && data.Any(item => (string?)item!["id"] == "PIN" && (string?)item["value"] == Pin);
        return pinGiven
            ? Json(HttpStatusCode.OK, new JsonObject { ["SAD"] = SadFor(hash) })
            : Error(HttpStatusCode.BadRequest, "invalid_authentication_data", "The authentication data is invalid");
    }

    private HttpResponseMessage SignHash(JsonObject body)
    {
        string hash = Assert.Single(body["hashes"]!.AsArray())!.GetValue<string>();
        if (Fault == CscFault.SignHashError)
        {
            return Error(HttpStatusCode.BadRequest, "invalid_request", "Invalid parameter signAlgo");
        }

        if (Fault == CscFault.ExpiredToken)
        {
            return Error(HttpStatusCode.Unauthorized, "expired_token", "The access or refresh token is expired or has been revoked.");
        }

        if (AuthMode == "explicit" && (string?)body["SAD"] != SadFor(hash))
        {
            return Error(HttpStatusCode.BadRequest, "invalid_request", "Hash is not authorized by the SAD.");
        }

        string signAlgorithm = (string)body["signAlgo"]!;
        HashAlgorithmName digestAlgorithm = (string?)body["hashAlgorithmOID"] is { } hashOid
            ? DigestAlgorithm(hashOid)
            : DigestAlgorithmOf(signAlgorithm);
        byte[] digest = Convert.FromBase64String(hash);
        if (Fault == CscFault.OtherHashAlgorithm)
        {
            digest = SHA384.HashData(digest);
            digestAlgorithm = HashAlgorithmName.SHA384;
        }

        byte[] value;
        if (certificate.GetECDsaPrivateKey() is { } ecdsa)
        {
            using (ecdsa)
            {
                value = ecdsa.SignHash(digest, DSASignatureFormat.IeeeP1363FixedFieldConcatenation); // r and s, as a token returns them
            }
        }
        else
        {
            using RSA rsa = certificate.GetRSAPrivateKey()!;
            RSASignaturePadding padding = signAlgorithm == "1.2.840.113549.1.1.10" ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
            if (padding == RSASignaturePadding.Pss)
            {
                Assert.NotNull((string?)body["signAlgoParams"]);
            }

            value = rsa.SignHash(digest, digestAlgorithm, padding);
        }

        return Json(HttpStatusCode.OK, new JsonObject { ["signatures"] = new JsonArray(JsonValue.Create(Convert.ToBase64String(value))) });
    }

    private static HashAlgorithmName DigestAlgorithm(string oid) => oid switch
    {
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        _ => throw new InvalidOperationException($"Unexpected hash algorithm {oid}."),
    };

    private static HashAlgorithmName DigestAlgorithmOf(string signAlgorithm) => signAlgorithm switch
    {
        "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
        "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
        "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
        _ => throw new InvalidOperationException($"{signAlgorithm} does not name a hash algorithm, and hashAlgorithmOID is missing."),
    };

    private static HttpResponseMessage Error(HttpStatusCode status, string error, string description) =>
        Json(status, new JsonObject { ["error"] = error, ["error_description"] = description });

    private static HttpResponseMessage Json(HttpStatusCode status, JsonObject body) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
}
