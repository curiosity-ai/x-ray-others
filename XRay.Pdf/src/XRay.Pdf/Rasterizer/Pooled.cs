namespace XRay.Pdf.Rendering;

/// <summary>Pooled working arrays that grow and are returned to <see cref="WorkingArrays"/>.</summary>
internal static class Pooled
{
    /// <summary>Replaces <paramref name="buffer"/> with a pooled array of at least <paramref name="length"/> items when it is shorter.</summary>
    public static void Ensure<T>(ref T[] buffer, int length)
        where T : unmanaged
    {
        if (buffer.Length < length)
        {
            Return(ref buffer);
            buffer = WorkingArrays.Rent<T>(length);
        }
    }

    /// <summary>Returns <paramref name="buffer"/> to the pool and leaves it empty.</summary>
    public static void Return<T>(ref T[] buffer)
        where T : unmanaged
    {
        if (buffer.Length > 0)
        {
            WorkingArrays.Return(buffer);
        }

        buffer = [];
    }
}
