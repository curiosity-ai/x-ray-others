namespace XRay.Pdf.Rendering;

/// <summary>The samples <see cref="TiffWriter"/> writes for each pixel.</summary>
/// <remarks>TIFF 6.0 §4 (bilevel), §5 (grayscale), §6 (RGB): the <c>PhotometricInterpretation</c> (262), <c>SamplesPerPixel</c> (277) and <c>BitsPerSample</c> (258) tags.</remarks>
public enum TiffColor
{
    /// <summary>8-bit red, green and blue (photometric 2), the default; YCbCr (6) under <see cref="TiffCompression.Jpeg"/>.</summary>
    Rgb,

    /// <summary>8-bit gray, black is zero (photometric 1).</summary>
    Gray,

    /// <summary>1 bit per pixel, white is zero (photometric 0, the fax convention), binarized with <see cref="TiffOptions.Binarization"/>.</summary>
    Bitonal,
}
