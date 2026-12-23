namespace XRay.Pdf.Annotations;

/// <summary>The standard annotation states (<c>State</c>), as the specification spells them.</summary>
/// <remarks>ISO 32000-2 §12.5.6.3, Table 174 (PDF 1.5).</remarks>
public static class PdfAnnotationStates
{
    /// <summary><c>Accepted</c> (<see cref="PdfAnnotationStateModel.Review"/>): the user agrees with the change.</summary>
    public const string Accepted = "Accepted";

    /// <summary><c>Rejected</c> (<see cref="PdfAnnotationStateModel.Review"/>): the user disagrees with the change.</summary>
    public const string Rejected = "Rejected";

    /// <summary><c>Cancelled</c> (<see cref="PdfAnnotationStateModel.Review"/>): the change has been canceled. The name is the specification's.</summary>
    public const string Cancelled = "Cancelled";

    /// <summary><c>Completed</c> (<see cref="PdfAnnotationStateModel.Review"/>): the change has been completed.</summary>
    public const string Completed = "Completed";

    /// <summary><c>None</c> (<see cref="PdfAnnotationStateModel.Review"/>): the user has indicated nothing about the change (the default).</summary>
    public const string None = "None";

    /// <summary><c>Marked</c> (<see cref="PdfAnnotationStateModel.Marked"/>): the user marked the annotation.</summary>
    public const string Marked = "Marked";

    /// <summary><c>Unmarked</c> (<see cref="PdfAnnotationStateModel.Marked"/>): the user has not marked the annotation (the default).</summary>
    public const string Unmarked = "Unmarked";

    /// <summary>Gets the state model a standard state belongs to.</summary>
    /// <param name="state">A state name.</param>
    /// <returns>The model, or <see langword="null"/> when <paramref name="state"/> is not one of Table 174's.</returns>
    /// <remarks>ISO 32000-2 §12.5.6.3, Table 174.</remarks>
    public static PdfAnnotationStateModel? GetModel(string? state) => state switch
    {
        Accepted or Rejected or Cancelled or Completed or None => PdfAnnotationStateModel.Review,
        Marked or Unmarked => PdfAnnotationStateModel.Marked,
        _ => null,
    };
}
