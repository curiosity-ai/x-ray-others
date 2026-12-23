namespace XRay.Pdf.Rendering;

/// <summary>How <see cref="TiffWriter"/> compresses each page's strips: the TIFF <c>Compression</c> tag (259).</summary>
/// <remarks>TIFF 6.0 §3 (baseline compression 1 and 32773), §13 (LZW, 5), §22 (JPEG, 7, as TIFF Technical Note 2 revises it); Adobe Photoshop TIFF Technical Notes (Deflate, 8); ITU-T T.6 (Group 4, 4).</remarks>
public enum TiffCompression
{
    /// <summary>No compression (1).</summary>
    None,

    /// <summary>Lempel-Ziv-Welch with the TIFF code-width rule (5), the default: lossless and read by every TIFF reader.</summary>
    Lzw,

    /// <summary>zlib/deflate (8, Adobe Deflate): lossless, usually smaller than LZW.</summary>
    Deflate,

    /// <summary>Macintosh PackBits run lengths (32773), each row packed separately.</summary>
    PackBits,

    /// <summary>CCITT Group 4 fax coding (4), for <see cref="TiffColor.Bitonal"/> pages only: one strip per page.</summary>
    CcittGroup4,

    /// <summary>Baseline JPEG (7), lossy, for <see cref="TiffColor.Rgb"/> (as YCbCr) and <see cref="TiffColor.Gray"/> pages: one strip per page.</summary>
    Jpeg,
}
