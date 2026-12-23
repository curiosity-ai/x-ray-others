namespace XRay.Pdf;

/// <summary>What applying a redaction does with an image that an area covers only in part.</summary>
/// <remarks>ISO 32000-2 §12.5.6.23 (Table 195), §8.9.5. An image wholly inside an area is always removed.</remarks>
public enum PdfRedactionImageMode
{
    /// <summary>
    /// The covered samples (and the same samples of the image's soft mask or explicit mask) are set to the fill, and the image is
    /// written again: an image XObject as a new image XObject that the <c>Do</c> names, an inline image in place. A sample is covered
    /// when its square in the image's unit square meets an area, through any image matrix. A DCT image is encoded again with DCT,
    /// every other one with Flate. An image that cannot be decoded, or whose samples cannot be written back at their own depth (a
    /// JPEG 2000 image with its opacity in the data, say), is removed whole and a <c>RedactionImageRemovedWhole</c> diagnostic is
    /// recorded.
    /// </summary>
    BlankPixels,

    /// <summary>An image any part of which an area covers is removed whole.</summary>
    RemoveImage,
}
