using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Annotations;

/// <summary>A polygon annotation: a closed polygon.</summary>
/// <remarks>ISO 32000-2 §12.5.6.9, Table 181 (PDF 1.5).</remarks>
public sealed class PdfPolygonAnnotation : PdfMarkupAnnotation
{
    internal PdfPolygonAnnotation(PdfDocument document, CosDictionary dictionary, CosReference? reference, PdfPage? page)
        : base(document, dictionary, reference, page, PdfAnnotationKind.Polygon)
    {
    }

    /// <summary>Gets the vertices in default user space (<c>Vertices</c>); empty when absent. Ignored when <see cref="Path"/> is present.</summary>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181: required unless <c>Path</c> is present, and then it shall not be present.</remarks>
    public IReadOnlyList<PathPoint> Vertices => this.GetPointPairs(AnnotationNames.Vertices, required: !Dictionary.ContainsKey(AnnotationNames.Path), "Table 181");

    /// <summary>Gets the path (<c>Path</c>, PDF 2.0): arrays of 2 numbers (the start point, then straight segments) or 6 (a cubic Bézier curve's two control points and end point); <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181.</remarks>
    public IReadOnlyList<IReadOnlyList<double>>? Path => this.GetCurvePath();

    /// <summary>Gets or sets the interior colour (<c>IC</c>, PDF 1.4), or <see langword="null"/> for none; setting <see langword="null"/> removes it, and the appearance is kept until <see cref="PdfAnnotation.RegenerateAppearance"/>.</summary>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181: it fills the polygon.</remarks>
    public PdfDeviceColor? InteriorColor
    {
        get => ReadColor(AnnotationNames.IC);
        set
        {
            AnnotationEditing.SetColor(Dictionary, AnnotationNames.IC, value);
            Document.RequireFeature(Writing.VersionedFeatures.AnnotationTypes14);
        }
    }

    /// <summary>Gets the border effect (<c>BE</c>, PDF 1.5), or <see langword="null"/> for none.</summary>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181, and §12.5.4, Table 169.</remarks>
    public PdfBorderEffect? BorderEffect => this.GetBorderEffect();

    /// <summary>Gets the measure dictionary giving the scale and units of the annotation (<c>Measure</c>, PDF 1.7), as stored, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181, and §12.9, Table 266.</remarks>
    public CosDictionary? Measure => ReadDictionary(AnnotationNames.Measure);

    /// <summary>Gets the typed view of <see cref="Measure"/>, or <see langword="null"/> when the annotation has none.</summary>
    /// <returns>The measure dictionary's view; a malformed one falls back to default user space units with a diagnostic.</returns>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181, and §12.9.</remarks>
    public PdfMeasure? ReadMeasure() => PdfMeasure.Read(Document, Get(AnnotationNames.Measure), Reference);

    /// <summary>Sets the measure dictionary (<c>Measure</c>), or removes it; the appearance is kept until <see cref="PdfAnnotation.RegenerateAppearance"/>.</summary>
    /// <param name="measure">The measure, such as one from <see cref="PdfMeasure.CreateUniform"/>; <see langword="null"/> removes it.</param>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181, and §12.9. Records PDF 1.7. A mutation.</remarks>
    public void SetMeasure(PdfMeasure? measure) => AnnotationMeasure.Set(this, measure);
}
