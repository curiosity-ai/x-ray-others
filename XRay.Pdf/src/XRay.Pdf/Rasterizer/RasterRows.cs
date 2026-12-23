namespace XRay.Pdf.Rendering;

/// <summary>
/// Row conversions from a <see cref="Bitmap"/>'s premultiplied BGRA to the samples of the raster file formats: RGB or gray
/// composited over white, or with straight (unassociated) alpha; and bilevel rows through a threshold or Floyd-Steinberg error
/// diffusion. Nothing is allocated per row.
/// </summary>
/// <remarks>
/// A premultiplied channel <c>c</c> of alpha <c>a</c> composites over white as <c>c + 255 − a</c> and un-premultiplies as
/// <c>round(c × 255 / a)</c>. Luminance is ITU-R BT.601, <c>(19595 R + 38470 G + 7471 B + 32768) &gt;&gt; 16</c>.
/// </remarks>
internal static class RasterRows
{
    /// <summary>Writes RGB (3 bytes per pixel) composited over white, or straight RGBA (4) when <paramref name="alpha"/> is set.</summary>
    public static void ToRgb(ReadOnlySpan<byte> bgra, Span<byte> output, bool alpha)
    {
        int o = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int b = bgra[i];
            int g = bgra[i + 1];
            int r = bgra[i + 2];
            int a = bgra[i + 3];
            if (alpha)
            {
                if (a == 0)
                {
                    output.Slice(o, 4).Clear();
                }
                else
                {
                    output[o] = Straight(r, a);
                    output[o + 1] = Straight(g, a);
                    output[o + 2] = Straight(b, a);
                    output[o + 3] = (byte)a;
                }

                o += 4;
                continue;
            }

            int backdrop = 255 - a;
            output[o] = (byte)Math.Min(255, r + backdrop);
            output[o + 1] = (byte)Math.Min(255, g + backdrop);
            output[o + 2] = (byte)Math.Min(255, b + backdrop);
            o += 3;
        }
    }

    /// <summary>Writes gray (1 byte per pixel) composited over white, or gray and straight alpha (2) when <paramref name="alpha"/> is set.</summary>
    public static void ToGray(ReadOnlySpan<byte> bgra, Span<byte> output, bool alpha)
    {
        int o = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int a = bgra[i + 3];
            if (alpha)
            {
                output[o] = a == 0 ? (byte)0 : Straight(Luminance(bgra[i + 2], bgra[i + 1], bgra[i]), a);
                output[o + 1] = (byte)a;
                o += 2;
                continue;
            }

            output[o++] = OverWhite(bgra, i);
        }
    }

    /// <summary>The luminance of the pixel at <paramref name="i"/> composited over white.</summary>
    public static byte OverWhite(ReadOnlySpan<byte> bgra, int i)
    {
        int backdrop = 255 - bgra[i + 3];
        return Luminance(Math.Min(255, bgra[i + 2] + backdrop), Math.Min(255, bgra[i + 1] + backdrop), Math.Min(255, bgra[i] + backdrop));
    }

    /// <summary>BT.601 luminance in 8 bits.</summary>
    public static byte Luminance(int r, int g, int b) => (byte)(((19595 * r) + (38470 * g) + (7471 * b) + 32768) >> 16);

    /// <summary>round(c × 255 / a), clamped for a channel that exceeds its alpha.</summary>
    public static byte Straight(int channel, int alpha) => (byte)Math.Min(255, ((2 * channel * 255) + alpha) / (2 * alpha));
}
