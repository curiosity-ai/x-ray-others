namespace XRay.Email.Archives;

/// <summary>An archive of messages, or one of its messages, cannot be read.</summary>
public sealed class MailArchiveException : Exception
{
    /// <summary>Creates the exception.</summary>
    public MailArchiveException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public MailArchiveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
