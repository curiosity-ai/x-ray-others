using System.Text.Json.Serialization;

namespace XRay.Pdf.Signatures;

/// <summary>The <c>credentials/info</c> request (CSC API v2.0.0.2 §11.5).</summary>
internal sealed record CscCredentialInfoRequest(
    [property: JsonPropertyName("credentialID")] string CredentialId,
    [property: JsonPropertyName("certificates")] string Certificates,
    [property: JsonPropertyName("certInfo")] bool CertInfo,
    [property: JsonPropertyName("authInfo")] bool AuthInfo);

/// <summary>The <c>credentials/info</c> response (CSC API v2.0.0.2 §11.5, and §11.4 for the <c>credentialInfo</c> attributes).</summary>
internal sealed record CscCredentialInfoResponse(
    [property: JsonPropertyName("key")] CscKeyInfo? Key,
    [property: JsonPropertyName("cert")] CscCertificateInfo? Cert,
    [property: JsonPropertyName("auth")] CscAuthInfo? Auth,
    [property: JsonPropertyName("SCAL")] string? Scal);

/// <summary>The <c>key</c> object of <c>credentials/info</c>: its status and the OIDs of the algorithms it signs with.</summary>
internal sealed record CscKeyInfo(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("algo")] IReadOnlyList<string>? Algorithms);

/// <summary>The <c>cert</c> object of <c>credentials/info</c>: the Base64 certificates, the end entity first.</summary>
internal sealed record CscCertificateInfo(
    [property: JsonPropertyName("certificates")] IReadOnlyList<string>? Certificates);

/// <summary>The <c>auth</c> object of <c>credentials/info</c>: <c>explicit</c> or <c>oauth2code</c>.</summary>
internal sealed record CscAuthInfo(
    [property: JsonPropertyName("mode")] string? Mode);

/// <summary>One authentication object of a <c>credentials/authorize</c> request (CSC API v2.0.0.2 §11.6, <c>authData</c>).</summary>
internal sealed record CscAuthData(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("value")] string Value);

/// <summary>The <c>credentials/authorize</c> request for one hash (CSC API v2.0.0.2 §11.6).</summary>
internal sealed record CscAuthorizeRequest(
    [property: JsonPropertyName("credentialID")] string CredentialId,
    [property: JsonPropertyName("numSignatures")] int NumSignatures,
    [property: JsonPropertyName("hashes")] IReadOnlyList<string> Hashes,
    [property: JsonPropertyName("hashAlgorithmOID")] string HashAlgorithmOid,
    [property: JsonPropertyName("authData")] IReadOnlyList<CscAuthData>? AuthData);

/// <summary>The <c>credentials/authorize</c> response: the SAD, or a handle when authorization is still under way (HTTP 202).</summary>
internal sealed record CscAuthorizeResponse(
    [property: JsonPropertyName("SAD")] string? Sad,
    [property: JsonPropertyName("handle")] string? Handle);

/// <summary>The <c>signatures/signHash</c> request for one hash (CSC API v2.0.0.2 §11.10), synchronous (<c>operationMode</c> S).</summary>
internal sealed record CscSignHashRequest(
    [property: JsonPropertyName("credentialID")] string CredentialId,
    [property: JsonPropertyName("SAD")] string? Sad,
    [property: JsonPropertyName("hashes")] IReadOnlyList<string> Hashes,
    [property: JsonPropertyName("hashAlgorithmOID")] string? HashAlgorithmOid,
    [property: JsonPropertyName("signAlgo")] string SignAlgorithm,
    [property: JsonPropertyName("signAlgoParams")] string? SignAlgorithmParameters,
    [property: JsonPropertyName("operationMode")] string OperationMode);

/// <summary>The <c>signatures/signHash</c> response: the Base64 signature values, in the order of the hashes.</summary>
internal sealed record CscSignHashResponse(
    [property: JsonPropertyName("signatures")] IReadOnlyList<string>? Signatures);

/// <summary>An error response (CSC API v2.0.0.2 §10.1).</summary>
internal sealed record CscErrorResponse(
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("error_description")] string? ErrorDescription);

/// <summary>
/// The source-generated serialization of the CSC messages, so no reflection reaches them and the trimmer keeps what is used. Absent
/// optional members are left out of requests.
/// </summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CscCredentialInfoRequest))]
[JsonSerializable(typeof(CscCredentialInfoResponse))]
[JsonSerializable(typeof(CscAuthorizeRequest))]
[JsonSerializable(typeof(CscAuthorizeResponse))]
[JsonSerializable(typeof(CscSignHashRequest))]
[JsonSerializable(typeof(CscSignHashResponse))]
[JsonSerializable(typeof(CscErrorResponse))]
internal sealed partial class CscJsonContext : JsonSerializerContext;
