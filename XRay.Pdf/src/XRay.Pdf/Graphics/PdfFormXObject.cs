using XRay.Pdf.Annotations;
using XRay.Pdf.Content;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Graphics;

/// <summary>A form XObject: a self-contained content stream with its own bounding box, matrix and resources. A live view over the stream.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.10.1, Table 93. Annotation appearances (§12.5.5) are form XObjects. Every property reads the stream dictionary on
/// every call and returns the default the table gives when an entry is absent or malformed (the identity matrix, no bounding box),
/// without a diagnostic: the object that uses the form (an annotation's appearance, the content interpreter's <c>Do</c>) reports
/// what it cannot use.
/// </para>
/// <para>
/// <see cref="Decode"/> returns the content's bytes through the document's filters; <see cref="RewriteContent(ContentEditor)"/> runs it
/// through an editor and stores the edited content.
/// </para>
/// <para>ISO 32000-2 §8.10.2.</para>
/// <para>PDF 2.0 Application Note 002 §2.</para>
/// </remarks>
public sealed class PdfFormXObject
{
    private static readonly CosName MeasureKey = new("Measure");

    private readonly PdfDocument _document;

    internal PdfFormXObject(PdfDocument document, CosStream stream, CosReference? reference)
    {
        _document = document;
        Stream = stream;
        Reference = reference;
    }

    /// <summary>Gets the form's stream.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93.</remarks>
    public CosStream Stream { get; }

    /// <summary>Gets the stream's dictionary.</summary>
    public CosDictionary Dictionary => Stream.Dictionary;

    /// <summary>Gets the indirect reference to the stream, or <see langword="null"/> when it was reached directly.</summary>
    public CosReference? Reference { get; }

    /// <summary>The document the form belongs to.</summary>
    internal PdfDocument Document => _document;

    /// <summary>Gets the files associated with the form (its <c>AF</c>).</summary>
    /// <remarks>ISO 32000-2 Table 93 (PDF 2.0), and §14.13.7. Read on every call, as <see cref="PdfDocument.AssociatedFiles"/> is.</remarks>
    public IReadOnlyList<PdfFileSpecification> AssociatedFiles => AssociatedFileReader.ReadOwner(_document, Dictionary, Reference);

    /// <summary>Gets the private data PDF processors keep with the form (<c>PieceInfo</c>, PDF 1.3), or <see langword="null"/> when it has none.</summary>
    /// <remarks>ISO 32000-2 §8.10.2, Table 93, and §14.5. A value that is not a dictionary is ignored with a <c>PagePieceInvalid</c> diagnostic.</remarks>
    public PdfPagePiece? PagePiece => PdfPagePiece.Read(_document, Dictionary, Reference);

    /// <summary>Gets the scale and units, or the geospatial registration, of the form (<c>Measure</c>, PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §8.10.2, Table 93; §12.9 and §12.10.</remarks>
    public PdfMeasure? Measure => PdfMeasure.Read(_document, Get(MeasureKey), Reference);

    /// <summary>Gets the point data of the form (<c>PtData</c>, PDF 2.0): tables of extended data for points in it; empty when it has none.</summary>
    /// <remarks>ISO 32000-2 §8.10.2, Table 93, and §12.10.5, Table 272.</remarks>
    public IReadOnlyList<PdfPointData> PointData => PdfPointData.Read(_document, Get(PdfPointData.PtDataKey), Reference);

    /// <summary>Gets a value indicating whether the stream's <c>Subtype</c> is <c>Form</c>, as Table 93 requires.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>Subtype</c>, required).</remarks>
    public bool IsForm => _document.Resolve(Get(AnnotationNames.Subtype)) is CosName { Value: "Form" };

    /// <summary>Gets the form's bounding box in form space, its clip; <see langword="null"/> when <c>BBox</c> is absent or not four numbers.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>BBox</c>, required).</remarks>
    public PdfRectangle? BoundingBox => AnnotationValues.ReadRectangle(_document, Get(AnnotationNames.BBox));

    /// <summary>Gets or sets the form matrix, which maps form space to the user space of the content that paints it; the identity when absent or not six numbers.</summary>
    /// <exception cref="ArgumentException">On set, a component is not finite.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.10.1, Table 93 (<c>Matrix</c>, default <c>[1 0 0 1 0 0]</c>). For the group of a soft mask, the matrix is
    /// concatenated with the CTM at the <c>gs</c> that set the mask (§11.6.5.1). Setting the identity removes the entry. A mutation:
    /// every use of the form shows the change.
    /// </remarks>
    public Matrix Matrix
    {
        get => AnnotationValues.ReadMatrix(_document, Get(AnnotationNames.Matrix)) ?? Matrix.Identity;
        set
        {
            if (!(double.IsFinite(value.A) && double.IsFinite(value.B) && double.IsFinite(value.C)
                && double.IsFinite(value.D) && double.IsFinite(value.E) && double.IsFinite(value.F)))
            {
                throw new ArgumentException("Matrix components shall be finite numbers.", nameof(value));
            }

            if (value == Matrix.Identity)
            {
                Dictionary.Remove(AnnotationNames.Matrix);
                return;
            }

            Dictionary[AnnotationNames.Matrix] = DrawingCache.Numbers([value.A, value.B, value.C, value.D, value.E, value.F]);
        }
    }

    /// <summary>Gets the resources the form's content uses, or <see langword="null"/> when the form has none of its own.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>Resources</c>), and §7.8.3.</remarks>
    public CosDictionary? Resources => _document.Resolve(Get(AnnotationNames.Resources)) as CosDictionary;

    /// <summary>Gets the group attributes dictionary that makes the form a transparency group, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §8.10.3, Table 94, and §11.6.6 (<c>Group</c>, PDF 1.4).</remarks>
    public CosDictionary? Group => _document.Resolve(Get(AnnotationNames.Group)) as CosDictionary;

    /// <summary>
    /// Gets the transparency group attributes of the form when it is a transparency group XObject (<c>Group</c> with
    /// <c>S /Transparency</c>), else <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.10.3 and §11.6.6, Table 145 (PDF 1.4).</remarks>
    public PdfTransparencyGroup? TransparencyGroup => PdfTransparencyGroup.Read(_document, Get(AnnotationNames.Group), Reference);

    /// <summary>
    /// Makes the form a transparency group XObject, writing <c>&lt;&lt; /Type /Group /S /Transparency &gt;&gt;</c> as its
    /// <c>Group</c>, and returns the group's attributes to set; returns the existing attributes when the form already is one.
    /// </summary>
    /// <returns>The group attributes: non-isolated, non-knockout, inheriting its colour space until set otherwise.</returns>
    /// <remarks>
    /// ISO 32000-2 §8.10.3, Table 94, and §11.6.6 (PDF 1.4). When the canvas paints the form (<see cref="PdfCanvas.DrawForm"/>), its
    /// content composites as one group, with the alpha, blend mode and soft mask in effect at <c>Do</c> applied to the group as a whole;
    /// inside it they start at 1, Normal and none. A group of another subtype is replaced. Records PDF 1.4. A mutation.
    /// </remarks>
    public PdfTransparencyGroup CreateTransparencyGroup() => PdfTransparencyGroup.Create(_document, Dictionary, Reference);

    /// <summary>Gets the optional content group or membership dictionary of the form, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>OC</c>, PDF 1.5), and §8.11.3.3.</remarks>
    public CosDictionary? OptionalContent => _document.Resolve(Get(AnnotationNames.OC)) as CosDictionary;

    /// <summary>Makes the form optional content of <paramref name="group"/> (<c>OC</c>): shown only while the group is ON.</summary>
    /// <param name="group">A group of this document.</param>
    /// <exception cref="ArgumentException"><paramref name="group"/> belongs to another document or is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>OC</c>, PDF 1.5), and §8.11.3.3. Records PDF 1.5. A mutation.</remarks>
    public void SetOptionalContent(PdfOptionalContentGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        OptionalContentWriter.Assign(_document, Dictionary, OptionalContentWriter.ReferenceOf(_document, group.Document, group.Reference, nameof(group)));
    }

    /// <summary>Makes the form optional content whose visibility <paramref name="membership"/> decides (<c>OC</c>).</summary>
    /// <param name="membership">A membership dictionary of this document.</param>
    /// <exception cref="ArgumentException"><paramref name="membership"/> belongs to another document or is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>OC</c>, PDF 1.5), and §8.11.3.3. Records PDF 1.5. A mutation.</remarks>
    public void SetOptionalContent(PdfOptionalContentMembership membership)
    {
        ArgumentNullException.ThrowIfNull(membership);
        OptionalContentWriter.Assign(_document, Dictionary, OptionalContentWriter.ReferenceOf(_document, membership.Document, membership.Reference, nameof(membership)));
    }

    /// <summary>Removes the form's <c>OC</c> entry: it is no longer optional content.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 and §8.11.3.3. A mutation.</remarks>
    public void RemoveOptionalContent() => OptionalContentWriter.Assign(_document, Dictionary, null);

    /// <summary>Gets the form's key in the structural parent tree when it is one content item, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>StructParent</c>, PDF 1.3), and §14.7.5.4.</remarks>
    public int? StructParent => AnnotationValues.ReadInteger(_document, Get(AnnotationNames.StructParent));

    /// <summary>Gets the form's key in the structural parent tree for the marked content in it, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §8.10.1, Table 93 (<c>StructParents</c>, PDF 1.3), and §14.7.5.4.</remarks>
    public int? StructParents => AnnotationValues.ReadInteger(_document, Get(AnnotationNames.StructParents));

    /// <summary>Returns the form's content decoded through the filters its <c>Filter</c> entry names.</summary>
    /// <returns>The content stream bytes.</returns>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for the first deviation found while decoding.</exception>
    /// <remarks>ISO 32000-2 §7.3.8.2 and §7.4; as <see cref="PdfDocument.DecodeStream(CosStream)"/>.</remarks>
    public ReadOnlyMemory<byte> Decode() => _document.DecodeStream(Stream);

    /// <summary>
    /// Runs the form's content through <paramref name="editor"/> and, when it made edits, replaces the form's data with the result, in
    /// which every byte the edits did not touch is as it was. Every use of the form shows the change.
    /// </summary>
    /// <param name="editor">The editor; it numbers the operators and makes its edits during the run.</param>
    /// <returns><see langword="true"/> when the editor made edits and the content was replaced; otherwise the form is unchanged.</returns>
    /// <exception cref="InvalidOperationException">The editor is already rewriting.</exception>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for the first deviation found in the content.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.10.1, §7.8.2. The content runs from the initial graphics state with the form matrix as the CTM, clipped to the
    /// bounding box, names resolving in the form's resources (<see cref="Content.ContentRunKind.Form"/>, no page). The result is
    /// written unfiltered (§7.3.8.2: <c>Filter</c>, <c>DecodeParms</c> and <c>DL</c> are removed; a save compresses it).
    /// </remarks>
    public bool RewriteContent(ContentEditor editor) => RewriteContent(editor, ContentInterpreter.DefaultOptions);

    /// <summary>Runs the form's content through <paramref name="editor"/> with limits and cancellation, and stores the edited content.</summary>
    /// <param name="editor">The editor.</param>
    /// <param name="options">Limits and cancellation for the run.</param>
    /// <returns><see langword="true"/> when the content was replaced.</returns>
    /// <exception cref="InvalidOperationException">The editor is already rewriting.</exception>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, for the first deviation found in the content.</exception>
    /// <exception cref="OperationCanceledException">The options' cancellation token was canceled; the form is unchanged.</exception>
    /// <remarks>ISO 32000-2 §8.10.1, §7.8.2. As <see cref="RewriteContent(ContentEditor)"/>.</remarks>
    public bool RewriteContent(ContentEditor editor, ContentOptions options)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(options);
        return ContentRewriting.RewriteForm(this, _document, editor, options);
    }

    /// <summary>Returns a canvas that draws in the form, after its existing content; dispose it to store what was drawn.</summary>
    /// <returns>The canvas.</returns>
    /// <remarks>
    /// ISO 32000-2 §8.10.1, Table 93, and §8.2 to §8.6. The form's stream is replaced by its decoded content wrapped in <c>q</c> and
    /// <c>Q</c> followed by what was drawn, unfiltered (a save compresses it); resources go into the form's <c>Resources</c>, created
    /// when missing. Every use of the form shows the change. See <see cref="PdfCanvas"/>. A mutation.
    /// </remarks>
    public PdfCanvas CreateCanvas() => new(_document, this);

    /// <summary>Returns the form view over <paramref name="value"/> when it is a stream, else <see langword="null"/>.</summary>
    internal static PdfFormXObject? Create(PdfDocument document, CosObject? value) =>
        document.Resolve(value) is CosStream stream ? new PdfFormXObject(document, stream, value as CosReference) : null;

    private CosObject? Get(CosName key) => Stream.Dictionary.TryGetValue(key, out CosObject? value) ? value : null;
}
