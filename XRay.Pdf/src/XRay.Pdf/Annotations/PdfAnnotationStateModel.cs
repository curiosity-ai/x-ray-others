namespace XRay.Pdf.Annotations;

/// <summary>The state model of an annotation state (<c>StateModel</c>): the group of states a state belongs to.</summary>
/// <remarks>ISO 32000-2 §12.5.6.3, Table 174 (PDF 1.5), and §12.5.6.4, Table 175. The standard states are <see cref="PdfAnnotationStates"/>.</remarks>
public enum PdfAnnotationStateModel
{
    /// <summary><c>Marked</c>: the user marked the annotation, or not (<see cref="PdfAnnotationStates.Marked"/>, <see cref="PdfAnnotationStates.Unmarked"/>).</summary>
    Marked,

    /// <summary>
    /// <c>Review</c>: the user's review of the change the annotation proposes (<see cref="PdfAnnotationStates.Accepted"/>,
    /// <see cref="PdfAnnotationStates.Rejected"/>, <see cref="PdfAnnotationStates.Cancelled"/>, <see cref="PdfAnnotationStates.Completed"/>,
    /// <see cref="PdfAnnotationStates.None"/>).
    /// </summary>
    Review,
}
