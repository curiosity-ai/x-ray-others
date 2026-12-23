using XRay.Pdf.Annotations;

namespace XRay.Pdf;

/// <summary>Replies to annotations and their review states.</summary>
/// <remarks>
/// ISO 32000-2 §12.5.6.2 (<c>IRT</c>, Table 172), §12.5.6.3 (annotation states, Table 174) and §12.5.6.4 (text annotations, Table 175).
/// A reply and a state are text annotations whose <c>IRT</c> names the annotation they answer; both are PDF 1.5.
/// </remarks>
public sealed partial class PdfPage
{
    /// <summary>
    /// Adds a reply to <paramref name="parent"/>: a text annotation whose <c>IRT</c> names it, placed at its rectangle with its icon
    /// hidden (<see cref="PdfAnnotationFlags.NoView"/>), so a viewer shows it in the parent's thread rather than on the page.
    /// </summary>
    /// <param name="parent">The markup annotation replied to, one of this page's <see cref="Annotations"/>.</param>
    /// <param name="text">The reply's text (<c>Contents</c>).</param>
    /// <param name="options">The author (<see cref="PdfAnnotationOptions.Title"/>), subject, name, color and flags; <see langword="null"/> for the defaults.</param>
    /// <returns>The reply.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parent"/> or <paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parent"/> is not on this page, or is not an indirect object.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.6.2, Table 172 (<c>IRT</c>, PDF 1.5, which shall name an annotation of the same page; <c>RT</c> is left at
    /// its default, <c>R</c>, a reply), and §12.5.6.4, Table 175. <c>CreationDate</c> and <c>M</c> are the document clock's time. The
    /// flags are <see cref="PdfAnnotationOptions.Flags"/> with <see cref="PdfAnnotationFlags.NoView"/>, <see cref="PdfAnnotationFlags.NoZoom"/>
    /// and <see cref="PdfAnnotationFlags.NoRotate"/> set and <see cref="PdfAnnotationFlags.Print"/> cleared: the reply belongs to the
    /// thread, not to the page's drawing. Requires PDF 1.5.
    /// </remarks>
    public PdfTextAnnotation AddReply(PdfMarkupAnnotation parent, string text, PdfAnnotationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Objects.CosReference reference = ReplyTarget(parent);
        return AddThreadNote(parent, options, dictionary =>
        {
            AnnotationEditing.FillText(dictionary, text);
            dictionary[AnnotationNames.IRT] = reference;
        });
    }

    /// <summary>
    /// Adds a state of <paramref name="parent"/>: a hidden text annotation whose <c>IRT</c> names it and whose <c>State</c> and
    /// <c>StateModel</c> record, for the author in <see cref="PdfAnnotationOptions.Title"/>, a review state such as
    /// <see cref="PdfAnnotationStates.Accepted"/> or a mark.
    /// </summary>
    /// <param name="parent">The markup annotation the state is of, one of this page's <see cref="Annotations"/>.</param>
    /// <param name="model">The state model.</param>
    /// <param name="state">One of <paramref name="model"/>'s states (<see cref="PdfAnnotationStates"/>).</param>
    /// <param name="options">The author (<see cref="PdfAnnotationOptions.Title"/>, which the state belongs to), contents, name, color and flags; <see langword="null"/> for the defaults.</param>
    /// <returns>The state annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parent"/> or <paramref name="state"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parent"/> is not on this page or not an indirect object, or <paramref name="state"/> is not a state of <paramref name="model"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="model"/> is not defined.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.6.3, Table 174: a state is a text annotation with <c>T</c> (the user), <c>IRT</c> (the original
    /// annotation), <c>State</c> and <c>StateModel</c> (text strings, PDF 1.5, §12.5.6.4, Table 175). Placed and flagged as
    /// <see cref="AddReply"/> places a reply. Requires PDF 1.5.
    /// </remarks>
    public PdfTextAnnotation AddState(PdfMarkupAnnotation parent, PdfAnnotationStateModel model, string state, PdfAnnotationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Enum.IsDefined(model))
        {
            throw new ArgumentOutOfRangeException(nameof(model), model, "A state model is Marked or Review (ISO 32000-2 §12.5.6.3, Table 174).");
        }

        if (PdfAnnotationStates.GetModel(state) != model)
        {
            throw new ArgumentException($"'{state}' is not a state of the {model} state model (ISO 32000-2 §12.5.6.3, Table 174).", nameof(state));
        }

        Objects.CosReference reference = ReplyTarget(parent);
        return AddThreadNote(parent, options, dictionary =>
        {
            dictionary[AnnotationNames.Name] = new Objects.CosName("Note");
            dictionary[AnnotationNames.IRT] = reference;
            AnnotationEditing.SetText(dictionary, AnnotationNames.State, state);
            AnnotationEditing.SetText(dictionary, AnnotationNames.StateModel, model.ToString());
        });
    }

    private Objects.CosReference ReplyTarget(PdfMarkupAnnotation parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (!ReferenceEquals(parent.Page, this) && !ReferenceEquals(parent.Page?.Dictionary, Dictionary))
        {
            throw new ArgumentException("The annotation replied to is not on this page, as IRT requires (ISO 32000-2 §12.5.6.2, Table 172).", nameof(parent));
        }

        return parent.Reference
            ?? throw new ArgumentException("The annotation replied to is not an indirect object, so IRT cannot refer to it (ISO 32000-2 §12.5.6.2, Table 172).", nameof(parent));
    }

    private PdfTextAnnotation AddThreadNote(PdfMarkupAnnotation parent, PdfAnnotationOptions? options, Action<Objects.CosDictionary> fill)
    {
        PdfAnnotationFlags flags = ((options?.Flags ?? PdfAnnotationFlags.None) & ~PdfAnnotationFlags.Print) | PdfAnnotationFlags.NoView | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate;
        PdfTextAnnotation note = AnnotationEditing.Add<PdfTextAnnotation>(this, PdfAnnotationKind.Text, Checked(parent.Rect), options, dictionary =>
        {
            fill(dictionary);
            dictionary[AnnotationNames.F] = new Objects.CosInteger((uint)flags);
            AnnotationEditing.SetDates(Document, dictionary);
        });
        Document.RequireFeature(Writing.VersionedFeatures.AnnotationTypes15);
        return note;
    }
}
