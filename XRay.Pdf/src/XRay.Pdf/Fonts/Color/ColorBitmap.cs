using System.Buffers.Binary;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// One glyph's image from a bitmap strike (<c>sbix</c> or <c>CBDT</c>): the encoded image and where it lies, in pixels of a strike
/// of <see cref="PixelsPerEm"/> pixels per em.
/// </summary>
/// <param name="Data">The encoded image (a PNG file, or a JPEG file from <c>sbix</c>).</param>
/// <param name="Format">Which encoding <see cref="Data"/> holds.</param>
/// <param name="PixelsPerEm">The strike's size: how many pixels one em spans.</param>
/// <param name="Left">The left edge of the image from the glyph origin, in pixels.</param>
/// <param name="Bottom">The bottom edge of the image above the baseline, in pixels (negative below it).</param>
/// <param name="Width">The image's width in pixels.</param>
/// <param name="Height">The image's height in pixels.</param>
internal readonly record struct ColorBitmap(ReadOnlyMemory<byte> Data, ColorBitmapFormat Format, int PixelsPerEm, double Left, double Bottom, int Width, int Height)
{
    /// <summary>The width and height a PNG file's <c>IHDR</c> chunk gives, or (0, 0) when the data does not start with one.</summary>
    /// <remarks>ISO/IEC 15948 §5.2 (signature) and §11.2.2 (IHDR).</remarks>
    public static (int Width, int Height) PngSize(ReadOnlySpan<byte> png) =>
        png.Length >= 24 && png.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) && png[12..16].SequenceEqual("IHDR"u8)
            ? ((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(png[16..]), int.MaxValue), (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(png[20..]), int.MaxValue))
            : (0, 0);

    /// <summary>
    /// Picks the strike for a glyph shown at <paramref name="fontSize"/>: the largest whose size is at most four times the size,
    /// else the smallest one larger.
    /// </summary>
    /// <param name="sizes">The pixels per em of each strike, in table order.</param>
    /// <param name="fontSize">The font size the glyph is shown at.</param>
    /// <returns>The strike's index in <paramref name="sizes"/>, or -1 when there is none.</returns>
    public static int ChooseStrike(ReadOnlySpan<int> sizes, double fontSize)
    {
        double target = 4 * Math.Abs(fontSize);
        int best = -1;
        for (int index = 0; index < sizes.Length; index++)
        {
            int size = sizes[index];
            if (best < 0)
            {
                best = index;
                continue;
            }

            int current = sizes[best];
            bool fits = size <= target, currentFits = current <= target;
            if ((fits && (!currentFits || size > current)) || (!fits && !currentFits && size < current))
            {
                best = index;
            }
        }

        return best;
    }
}

/// <summary>The encoding of a <see cref="ColorBitmap"/>.</summary>
internal enum ColorBitmapFormat
{
    /// <summary>A PNG file (<c>sbix</c> <c>png </c>, <c>CBDT</c> formats 17 to 19).</summary>
    Png,

    /// <summary>A JPEG file (<c>sbix</c> <c>jpg </c>).</summary>
    Jpeg,
}
