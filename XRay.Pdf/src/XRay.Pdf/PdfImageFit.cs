namespace XRay.Pdf;

/// <summary>How a replacement image fills the unit square of the placement it replaces (<see cref="PdfPage.ReplaceImage"/>).</summary>
/// <remarks>ISO 32000-2 §8.9.1 and §8.9.4: an image is painted into the unit square of user space, which the CTM maps onto the page.</remarks>
public enum PdfImageFit
{
    /// <summary>The replacement fills the unit square, as the old image did, whatever its aspect ratio.</summary>
    Stretch,

    /// <summary>The replacement keeps its aspect ratio and fits inside the unit square, centered (a <c>cm</c> is prepended to its <c>Do</c>).</summary>
    Fit,

    /// <summary>The replacement keeps its aspect ratio and covers the unit square, centered, clipped to the square.</summary>
    Fill,
}
