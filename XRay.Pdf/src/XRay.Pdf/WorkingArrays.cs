using System.Buffers;
using System.Runtime.CompilerServices;

namespace XRay.Pdf;

/// <summary>
/// Working arrays: small ones come from <see cref="ArrayPool{T}.Shared"/>, large ones are allocated at the length asked for and left to
/// the garbage collector. The shared pool rounds every length up to a power of two and keeps what is returned to it, so one large scan
/// would take up to twice its size, and hold it after the render.
/// </summary>
internal static class WorkingArrays
{
    /// <summary>The largest array, in bytes, that is pooled: a power of two, so that no array of the pool is above it.</summary>
    public const int MaxPooledBytes = 1 << 21;

    /// <summary>An array of at least <paramref name="length"/> items, not cleared; give it back with <see cref="Return{T}"/>.</summary>
    public static T[] Rent<T>(int length)
        where T : unmanaged =>
        (long)length * Unsafe.SizeOf<T>() <= MaxPooledBytes ? ArrayPool<T>.Shared.Rent(length) : GC.AllocateUninitializedArray<T>(length);

    /// <summary>Gives back an array of <see cref="Rent{T}"/>.</summary>
    public static void Return<T>(T[] array)
        where T : unmanaged
    {
        if ((long)array.Length * Unsafe.SizeOf<T>() <= MaxPooledBytes)
        {
            ArrayPool<T>.Shared.Return(array);
        }
    }
}
