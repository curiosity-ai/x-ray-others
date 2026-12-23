using System.Buffers;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Reduces rows of a page to packed bilevel rows, 1 bit per pixel, MSB first, 1 for black (TIFF photometric 0, WhiteIsZero), pad
/// bits 0. Floyd-Steinberg keeps two rows of errors from the pool, kept from page to page; <see cref="Begin"/> starts a page, whose
/// rows are then binarized top to bottom.
/// </summary>
/// <remarks>
/// Floyd and Steinberg, "An adaptive algorithm for spatial grey scale" (1976): the error of each pixel goes 7/16 to the pixel on its
/// right, 3/16, 5/16 and 1/16 to the three below it; left to right on every row. TIFF 6.0 §4 (bilevel images).
/// </remarks>
internal sealed class Binarizer : IDisposable
{
    private readonly bool _diffuse;
    private readonly int _threshold;
    private int _width;
    private int[]? _current;
    private int[]? _next;

    public Binarizer(Binarization method, byte threshold)
    {
        _diffuse = method == Binarization.FloydSteinberg;
        _threshold = threshold;
    }

    /// <summary>Starts a page of <paramref name="width"/> pixels: no error carried yet.</summary>
    public void Begin(int width)
    {
        _width = width;
        if (!_diffuse)
        {
            return;
        }

        if (_current is null || _current.Length < width + 2)
        {
            Dispose();
            _current = ArrayPool<int>.Shared.Rent(width + 2);
            _next = ArrayPool<int>.Shared.Rent(width + 2);
        }

        Array.Clear(_current, 0, width + 2);
    }

    /// <summary>Packs one row of premultiplied BGRA into <c>ceil(width / 8)</c> bytes.</summary>
    public void Binarize(ReadOnlySpan<byte> bgra, Span<byte> packed)
    {
        packed[..((_width + 7) >> 3)].Clear();
        if (_current is null || _next is null)
        {
            for (int x = 0; x < _width; x++)
            {
                if (RasterRows.OverWhite(bgra, x * 4) < _threshold)
                {
                    packed[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }

            return;
        }

        // Errors are sixteenths; index x + 1 holds pixel x, so the neighbors at x − 1 and x + 1 never need a bounds test.
        Span<int> current = _current.AsSpan(0, _width + 2);
        Span<int> next = _next.AsSpan(0, _width + 2);
        next.Clear();
        for (int x = 0; x < _width; x++)
        {
            int value = (RasterRows.OverWhite(bgra, x * 4) * 16) + current[x + 1];
            int error;
            if (value < _threshold * 16)
            {
                packed[x >> 3] |= (byte)(0x80 >> (x & 7));
                error = value;
            }
            else
            {
                error = value - (255 * 16);
            }

            current[x + 2] += (error * 7) >> 4;
            next[x] += (error * 3) >> 4;
            next[x + 1] += (error * 5) >> 4;
            next[x + 2] += error >> 4;
        }

        (_current, _next) = (_next, _current);
    }

    public void Dispose()
    {
        if (_current is not null)
        {
            ArrayPool<int>.Shared.Return(_current);
            _current = null;
        }

        if (_next is not null)
        {
            ArrayPool<int>.Shared.Return(_next);
            _next = null;
        }
    }
}
