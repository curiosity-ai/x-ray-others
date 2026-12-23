namespace XRay.Pdf.Rendering;

/// <summary>How a page is reduced to black and white for <see cref="TiffColor.Bitonal"/> output.</summary>
/// <remarks>
/// Both start from the pixel's luminance composited over white, <c>(0.299 R + 0.587 G + 0.114 B)</c> in 8 bits (ITU-R BT.601), and
/// compare it with <see cref="TiffOptions.Threshold"/>. TIFF 6.0 §4 (bilevel images).
/// </remarks>
public enum Binarization
{
    /// <summary>A pixel darker than the threshold is black: crisp text, the default.</summary>
    Threshold,

    /// <summary>Floyd-Steinberg error diffusion: the rounding error of each pixel is spread to its neighbors, so gray areas become dither patterns.</summary>
    FloydSteinberg,
}
