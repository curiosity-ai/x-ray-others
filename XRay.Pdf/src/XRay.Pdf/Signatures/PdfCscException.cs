using System.Net;

namespace XRay.Pdf.Signatures;

/// <summary>
/// The exception thrown when a Cloud Signature Consortium (CSC) remote signing service does not sign: it answers with an error (its
/// <c>error</c> and <c>error_description</c> are in <see cref="Error"/> and <see cref="ErrorDescription"/>), the request fails, or the
/// answer is not one <see cref="PdfCscSigner"/> can use (a signature value that does not verify with the credential's certificate
/// for the digest sent, for one).
/// </summary>
/// <remarks>
/// CSC API v2.0.0.2 §10 and §10.1 (error handling and error messages). An expired access token surfaces as HTTP 401 here; the signer
/// never retries. Nothing has been written when a signature is abandoned for it (ISO 32000-2 §12.8.3.3).
/// </remarks>
public sealed class PdfCscException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="PdfCscException"/> class.</summary>
    public PdfCscException()
        : this("The CSC remote signing service did not sign.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PdfCscException"/> class.</summary>
    /// <param name="message">The message.</param>
    public PdfCscException(string? message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PdfCscException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PdfCscException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PdfCscException"/> class for an error response.</summary>
    /// <param name="message">The message.</param>
    /// <param name="statusCode">The HTTP status of the response.</param>
    /// <param name="error">The response's <c>error</c>, or <see langword="null"/>.</param>
    /// <param name="errorDescription">The response's <c>error_description</c>, or <see langword="null"/>.</param>
    internal PdfCscException(string message, HttpStatusCode statusCode, string? error, string? errorDescription)
        : base(message)
    {
        StatusCode = statusCode;
        Error = error;
        ErrorDescription = errorDescription;
    }

    /// <summary>
    /// Gets the HTTP status the service answered with (400 for a bad request or bad authentication data, 401 for a bad or expired
    /// access token), or <see langword="null"/> when the failure is not an error response.
    /// </summary>
    /// <remarks>CSC API v2.0.0.2 §10, Table 2.</remarks>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>
    /// Gets the <c>error</c> of the service's error response (<c>invalid_request</c>, <c>invalid_otp</c>, <c>expired_token</c> and
    /// so on), or <see langword="null"/>.
    /// </summary>
    /// <remarks>CSC API v2.0.0.2 §10.1, Table 3.</remarks>
    public string? Error { get; }

    /// <summary>Gets the <c>error_description</c> of the service's error response, or <see langword="null"/>.</summary>
    /// <remarks>CSC API v2.0.0.2 §10.1.</remarks>
    public string? ErrorDescription { get; }
}
