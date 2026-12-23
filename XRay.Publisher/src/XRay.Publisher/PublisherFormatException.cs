namespace XRay.Publisher;

/// <summary>The data is not a Publisher file this library reads, is damaged beyond reading, or exceeds a limit of <see cref="PublisherLoadOptions"/>.</summary>
public sealed class PublisherFormatException : Exception
{
    public PublisherFormatException(string message)
        : base(message)
    {
    }

    public PublisherFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
