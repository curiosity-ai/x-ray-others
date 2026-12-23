namespace XRay.Cab;

/// <summary>The data is not a cabinet, is damaged, or uses something this library does not read.</summary>
public sealed class CabFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CabFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with its cause.</summary>
    public CabFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
