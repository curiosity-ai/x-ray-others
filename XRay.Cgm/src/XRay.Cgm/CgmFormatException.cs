namespace XRay.Cgm;

/// <summary>The data is not a Computer Graphics Metafile, uses an encoding this library does not read, or exceeds a limit of <see cref="CgmLoadOptions"/>.</summary>
public sealed class CgmFormatException : Exception
{
    public CgmFormatException(string message)
        : base(message)
    {
    }

    public CgmFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
