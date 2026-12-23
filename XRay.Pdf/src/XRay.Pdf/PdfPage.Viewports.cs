using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>A page's viewports and their measurement scales (<c>VP</c>, issue 531 upstream).</summary>
public sealed partial class PdfPage
{
    /// <summary>Gets the page's viewports (<c>VP</c>, PDF 1.6), in drawing order; empty when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.9.1, Table 265, and §7.7.3.3, Table 31. Not inheritable; read on every call. A viewport without a usable
    /// <c>BBox</c> is skipped with a <c>MeasureInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfViewport> Viewports => PdfViewport.Read(_document, Dictionary.GetValueOrDefault(PdfViewport.VpKey), Reference);

    /// <summary>Finds the viewport that applies at a point: the last one in <see cref="Viewports"/> whose bounding box contains it.</summary>
    /// <param name="x">The x coordinate in default user space.</param>
    /// <param name="y">The y coordinate in default user space.</param>
    /// <returns>The viewport, or <see langword="null"/> when none contains the point.</returns>
    /// <remarks>ISO 32000-2 §12.9.1: the array is examined from the last element back, and the first whose <c>BBox</c> contains the point is chosen.</remarks>
    public PdfViewport? FindViewport(double x, double y)
    {
        IReadOnlyList<PdfViewport> viewports = Viewports;
        for (int i = viewports.Count - 1; i >= 0; i--)
        {
            if (viewports[i].Contains(x, y))
            {
                return viewports[i];
            }
        }

        return null;
    }

    /// <summary>Adds a viewport to the end of the page's <c>VP</c> array, so it is examined first and wins where it overlaps others.</summary>
    /// <param name="boundingBox">The viewport's location in default user space (<c>BBox</c>).</param>
    /// <param name="measure">Its scale and units (<c>Measure</c>), or <see langword="null"/>.</param>
    /// <param name="name">Its title (<c>Name</c>), or <see langword="null"/>.</param>
    /// <returns>The viewport.</returns>
    /// <exception cref="ArgumentException">A coordinate of <paramref name="boundingBox"/> is not finite, or the box has no area.</exception>
    /// <remarks>ISO 32000-2 §12.9.1, Table 265, and §7.7.3.3, Table 31. Records PDF 1.7 (see <see cref="PdfMeasure"/>). A mutation.</remarks>
    public PdfViewport AddViewport(PdfRectangle boundingBox, PdfMeasure? measure, string? name = null)
    {
        if (!double.IsFinite(boundingBox.Left) || !double.IsFinite(boundingBox.Bottom) || !double.IsFinite(boundingBox.Right)
            || !double.IsFinite(boundingBox.Top) || !(boundingBox.Width > 0) || !(boundingBox.Height > 0))
        {
            throw new ArgumentException("A viewport's bounding box has finite coordinates and an area.", nameof(boundingBox));
        }

        CosDictionary dictionary = PdfViewport.Create(_document, boundingBox, measure, name);
        if (_document.Resolve(Dictionary.GetValueOrDefault(PdfViewport.VpKey)) is CosArray array)
        {
            array.Add(dictionary);
        }
        else
        {
            Dictionary[PdfViewport.VpKey] = new CosArray { dictionary };
        }

        _document.RequireFeature(Writing.VersionedFeatures.MeasureProperties);
        return PdfViewport.Wrap(_document, dictionary, boundingBox, Reference);
    }
}
