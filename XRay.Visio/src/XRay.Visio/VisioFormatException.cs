namespace XRay.Visio;

/// <summary>The data is not a Visio drawing this library reads, is damaged beyond reading, or exceeds a limit of <see cref="VisioLoadOptions"/>.</summary>
public sealed class VisioFormatException : Exception
{
    public VisioFormatException(string message)
        : base(message)
    {
    }

    public VisioFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
