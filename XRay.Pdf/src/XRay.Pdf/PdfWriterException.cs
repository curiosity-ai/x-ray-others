namespace XRay.Pdf;

/// <summary>An image or font that cannot be put into a PDF, because it is damaged or of an unsupported kind.</summary>
public sealed class PdfWriterException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PdfWriterException(string message) : base(message) { }

    /// <summary>Creates the exception with the error that caused it.</summary>
    public PdfWriterException(string message, Exception innerException) : base(message, innerException) { }
}
