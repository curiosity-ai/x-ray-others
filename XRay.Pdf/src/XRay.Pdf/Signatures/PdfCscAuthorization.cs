namespace XRay.Pdf.Signatures;

/// <summary>
/// How <see cref="PdfCscSigner"/> authorizes itself to a Cloud Signature Consortium (CSC) remote signing service: the OAuth 2.0 access
/// token every request carries, and where the Signature Activation Data (SAD) for each hash comes from when the credential needs it.
/// Immutable: each <c>With</c> method returns a new instance.
/// </summary>
/// <remarks>
/// <para>
/// CSC API v2.0.0.2 §8 (credential authorization), §11.6 (<c>credentials/authorize</c>) and §11.10 (<c>signatures/signHash</c>, the
/// <c>SAD</c> parameter). The access token is obtained by the application (an OAuth flow, a service account): the library runs no
/// OAuth flow. For each hash the signer takes the SAD from, in order:
/// </para>
/// <list type="number">
/// <item><see cref="WithCredentialAuthorization"/>'s callback, which receives the hash and returns the SAD however the service
/// issues it (a push to the user's phone, an OAuth code flow with a credential scope); or</item>
/// <item>when the credential's <c>auth/mode</c> is <c>explicit</c>, a <c>credentials/authorize</c> request for that one hash, with the
/// authentication objects <see cref="WithAuthenticationData"/>'s callback returns (a PIN and a one-time password, say) or none.</item>
/// </list>
/// <para>
/// Either way the SAD is bound to the hash, which is what a credential with sole control assurance level 2 (<c>SCAL</c> "2") requires,
/// and each callback is called once per hash. A credential whose access token already has the scope <c>credential</c> needs neither.
/// </para>
/// <para>RFC 6750 §2.1 (the bearer token); ISO 32000-2 §12.8.3.3 (the signature the value goes into).</para>
/// </remarks>
public sealed class PdfCscAuthorization
{
    private PdfCscAuthorization(
        string accessToken,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<string>>? getSad,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>>? getAuthenticationData)
    {
        AccessToken = accessToken;
        GetSad = getSad;
        GetAuthenticationData = getAuthenticationData;
    }

    /// <summary>Gets the access token sent as <c>Authorization: Bearer</c>.</summary>
    internal string AccessToken { get; }

    /// <summary>Gets the callback that returns the SAD for a hash, or <see langword="null"/>.</summary>
    internal Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<string>>? GetSad { get; }

    /// <summary>Gets the callback that returns the authentication objects for a hash, or <see langword="null"/>.</summary>
    internal Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>>? GetAuthenticationData { get; }

    /// <summary>Creates an authorization that sends <paramref name="bearerToken"/> with every request.</summary>
    /// <param name="bearerToken">The OAuth 2.0 access token, with the scope <c>service</c> or <c>credential</c>.</param>
    /// <returns>The authorization.</returns>
    /// <exception cref="ArgumentException"><paramref name="bearerToken"/> is empty.</exception>
    /// <remarks>CSC API v2.0.0.2 §8.3 (OAuth 2.0 authorization) and §11.10; RFC 6750 §2.1.</remarks>
    public static PdfCscAuthorization FromAccessToken(string bearerToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bearerToken);
        return new PdfCscAuthorization(bearerToken, getSad: null, getAuthenticationData: null);
    }

    /// <summary>
    /// Returns an authorization that asks <paramref name="getSad"/> for the Signature Activation Data of each hash, once per hash,
    /// before it is signed.
    /// </summary>
    /// <param name="getSad">Receives the hash to sign and returns the SAD the service issued for it.</param>
    /// <returns>A new authorization, with the same access token.</returns>
    /// <remarks>CSC API v2.0.0.2 §11.10, <c>SAD</c>: "The Signature Activation Data returned by the Credential Authorization methods".</remarks>
    public PdfCscAuthorization WithCredentialAuthorization(Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<string>> getSad)
    {
        ArgumentNullException.ThrowIfNull(getSad);
        return new PdfCscAuthorization(AccessToken, getSad, GetAuthenticationData);
    }

    /// <summary>
    /// Returns an authorization that asks <paramref name="getAuthenticationData"/> for the authentication objects of each hash (their
    /// <c>id</c> mapped to the value the user entered, such as <c>PIN</c> and <c>OTP</c>), once per hash, and sends them with the
    /// <c>credentials/authorize</c> request for it. Only a credential whose <c>auth/mode</c> is <c>explicit</c> uses it.
    /// </summary>
    /// <param name="getAuthenticationData">Receives the hash to sign and returns the authentication objects, by identifier.</param>
    /// <returns>A new authorization, with the same access token.</returns>
    /// <remarks>CSC API v2.0.0.2 §11.6, <c>authData</c>; §11.5, <c>auth/objects</c>.</remarks>
    public PdfCscAuthorization WithAuthenticationData(
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>> getAuthenticationData)
    {
        ArgumentNullException.ThrowIfNull(getAuthenticationData);
        return new PdfCscAuthorization(AccessToken, GetSad, getAuthenticationData);
    }
}
