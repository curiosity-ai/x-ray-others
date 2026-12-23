namespace XRay.Pdf.Annotations;

/// <summary>Writing the measure dictionary of a line, polyline or polygon annotation (§12.9, issue 531 upstream).</summary>
internal static class AnnotationMeasure
{
    /// <summary>Sets or removes <c>Measure</c>, recording PDF 1.7.</summary>
    public static void Set(PdfAnnotation annotation, PdfMeasure? measure)
    {
        if (measure is null)
        {
            annotation.Dictionary.Remove(AnnotationNames.Measure);
            return;
        }

        annotation.Dictionary[AnnotationNames.Measure] = measure.For(annotation.Document);
        annotation.Document.RequireFeature(Writing.VersionedFeatures.MeasureProperties);
    }
}
