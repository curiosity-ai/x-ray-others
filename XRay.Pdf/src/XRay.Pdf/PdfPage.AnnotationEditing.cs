using XRay.Pdf.Annotations;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;

namespace XRay.Pdf;

/// <summary>Adding and removing annotations.</summary>
/// <remarks>
/// ISO 32000-2 §12.5. Each <c>Add…Annotation</c> method writes the annotation dictionary (§12.5.2 and the subtype's table in
/// §12.5.6), appends it to the page's <c>Annots</c> and draws its normal appearance stream (§12.5.5), so viewers that do not
/// generate appearances show it as X-Ray.Pdf does; the new annotation is returned as its typed view. A failure changes nothing.
/// Each call records the versions its entries need, so a save raises an older document or refuses in strict mode.
/// </remarks>
public sealed partial class PdfPage
{
    /// <summary>Adds a text annotation: a note shown as an icon in <paramref name="rect"/>, whose text a viewer shows when it is opened.</summary>
    /// <param name="rect">The icon's rectangle in default user space.</param>
    /// <param name="text">The note's text (<c>Contents</c>).</param>
    /// <param name="options">Colours, flags and markup texts; <see langword="null"/> for the defaults (a yellow icon).</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.4, Table 175 (<c>Name</c> <c>Note</c>).</remarks>
    public PdfTextAnnotation AddTextAnnotation(PdfRectangle rect, string text, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfTextAnnotation>(this, PdfAnnotationKind.Text, Checked(rect), options, d => AnnotationEditing.FillText(d, text));

    /// <summary>Adds a link annotation to a URI, with no border.</summary>
    /// <param name="rect">The active area in default user space.</param>
    /// <param name="target">The absolute URI the link opens (a URI action).</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> is relative.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.5, Table 176; §12.6.4.8 (URI actions, PDF 1.1).</remarks>
    public PdfLinkAnnotation AddLinkAnnotation(PdfRectangle rect, Uri target) =>
        AnnotationEditing.Add<PdfLinkAnnotation>(this, PdfAnnotationKind.Link, Checked(rect), null, d => AnnotationEditing.FillUriLink(d, target));

    /// <summary>Adds a link annotation to a page of the same document, shown whole (<c>/Fit</c>), with no border.</summary>
    /// <param name="rect">The active area in default user space.</param>
    /// <param name="target">The page the link goes to.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> is not an indirect page of this document.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.5, Table 176 (<c>Dest</c>); §12.3.2.2, Table 149.</remarks>
    public PdfLinkAnnotation AddLinkAnnotation(PdfRectangle rect, PdfPage target) =>
        AnnotationEditing.Add<PdfLinkAnnotation>(this, PdfAnnotationKind.Link, Checked(rect), null, d => AnnotationEditing.FillPageLink(this, d, target));

    /// <summary>Adds a free text annotation: text drawn on the page, wrapped inside <paramref name="rect"/>.</summary>
    /// <param name="rect">The text box in default user space.</param>
    /// <param name="text">The text (<c>Contents</c>); line breaks start new lines.</param>
    /// <param name="options">Font size, text colour, a border colour, flags and markup texts; <see langword="null"/> for black 12-point text without a border.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, the rectangle has no area, or the text has characters neither Helvetica nor a font found by the engine's resolvers can show.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.6, Table 177 (<c>DA</c> naming <c>/Helv</c>, PDF 1.3).</remarks>
    public PdfFreeTextAnnotation AddFreeTextAnnotation(PdfRectangle rect, string text, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfFreeTextAnnotation>(this, PdfAnnotationKind.FreeText, Checked(rect), options, d => AnnotationEditing.FillFreeText(d, text, options));

    /// <summary>Adds a line annotation from <paramref name="start"/> to <paramref name="end"/>; its rectangle is fitted to the line.</summary>
    /// <param name="start">The start point in default user space.</param>
    /// <param name="end">The end point.</param>
    /// <param name="options">Colour, width, flags and markup texts; <see langword="null"/> for a one-point red line.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.7, Table 178 (<c>L</c>, PDF 1.3). Of the line endings (<c>LE</c>, Table 179), an appearance draws <c>OpenArrow</c> and <c>ClosedArrow</c>.</remarks>
    public PdfLineAnnotation AddLineAnnotation(PathPoint start, PathPoint end, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfLineAnnotation>(this, PdfAnnotationKind.Line, default, options, d => AnnotationEditing.FillLine(d, start, end));

    /// <summary>Adds a square annotation: a rectangle drawn inside <paramref name="rect"/>.</summary>
    /// <param name="rect">The rectangle in default user space; the border is drawn inside it.</param>
    /// <param name="options">Border and interior colours, width, flags and markup texts; <see langword="null"/> for a one-point red border.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.8, Table 180 (PDF 1.3).</remarks>
    public PdfSquareAnnotation AddSquareAnnotation(PdfRectangle rect, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfSquareAnnotation>(this, PdfAnnotationKind.Square, Checked(rect), options, _ => { });

    /// <summary>Adds a circle annotation: the ellipse inscribed in <paramref name="rect"/>.</summary>
    /// <param name="rect">The bounding rectangle in default user space; the border is drawn inside it.</param>
    /// <param name="options">Border and interior colours, width, flags and markup texts; <see langword="null"/> for a one-point red border.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.8, Table 180 (PDF 1.3).</remarks>
    public PdfCircleAnnotation AddCircleAnnotation(PdfRectangle rect, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfCircleAnnotation>(this, PdfAnnotationKind.Circle, Checked(rect), options, _ => { });

    /// <summary>Adds a polygon annotation: the closed shape through <paramref name="vertices"/>; its rectangle is fitted to them.</summary>
    /// <param name="vertices">At least three vertices in default user space.</param>
    /// <param name="options">Border and interior colours, width, flags and markup texts; <see langword="null"/> for a one-point red border.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vertices"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There are fewer than three vertices.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181 (PDF 1.5).</remarks>
    public PdfPolygonAnnotation AddPolygonAnnotation(IReadOnlyList<PathPoint> vertices, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfPolygonAnnotation>(this, PdfAnnotationKind.Polygon, default, options, d => AnnotationEditing.FillVertices(d, vertices, 3));

    /// <summary>Adds a polyline annotation: the open path through <paramref name="vertices"/>; its rectangle is fitted to them.</summary>
    /// <param name="vertices">At least two vertices in default user space.</param>
    /// <param name="options">Colour, width, flags and markup texts; <see langword="null"/> for a one-point red line.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vertices"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There are fewer than two vertices.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.9, Table 181 (PDF 1.5).</remarks>
    public PdfPolyLineAnnotation AddPolyLineAnnotation(IReadOnlyList<PathPoint> vertices, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfPolyLineAnnotation>(this, PdfAnnotationKind.PolyLine, default, options, d => AnnotationEditing.FillVertices(d, vertices, 2));

    /// <summary>Adds an ink annotation: freehand strokes, each through its points with round caps and joins; its rectangle is fitted to them.</summary>
    /// <param name="strokes">One or more strokes, each of one or more points in default user space.</param>
    /// <param name="options">Colour, width, flags and markup texts; <see langword="null"/> for one-point red strokes.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="strokes"/> or a stroke is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There is no stroke, or a stroke has no point.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.13, Table 185 (PDF 1.3).</remarks>
    public PdfInkAnnotation AddInkAnnotation(IReadOnlyList<IReadOnlyList<PathPoint>> strokes, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfInkAnnotation>(this, PdfAnnotationKind.Ink, default, options, d => AnnotationEditing.FillInk(d, strokes));

    /// <summary>Adds a highlight annotation over the text in <paramref name="quadrilaterals"/>, filled in its colour under the Multiply blend mode.</summary>
    /// <param name="quadrilaterals">One quadrilateral per run of text, its points top left, top right, bottom left, bottom right of the text.</param>
    /// <param name="options">Colour, flags and markup texts; <see langword="null"/> for yellow.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="quadrilaterals"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There is no quadrilateral.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.10, Table 182 (PDF 1.3).</remarks>
    public PdfHighlightAnnotation AddHighlightAnnotation(IReadOnlyList<PdfQuadrilateral> quadrilaterals, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfHighlightAnnotation>(this, PdfAnnotationKind.Highlight, default, options, d => AnnotationEditing.FillQuadPoints(d, quadrilaterals));

    /// <summary>Adds an underline annotation under the text in <paramref name="quadrilaterals"/>.</summary>
    /// <param name="quadrilaterals">One quadrilateral per run of text, its points top left, top right, bottom left, bottom right of the text.</param>
    /// <param name="options">Colour, flags and markup texts; <see langword="null"/> for red.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="quadrilaterals"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There is no quadrilateral.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.10, Table 182 (PDF 1.3).</remarks>
    public PdfUnderlineAnnotation AddUnderlineAnnotation(IReadOnlyList<PdfQuadrilateral> quadrilaterals, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfUnderlineAnnotation>(this, PdfAnnotationKind.Underline, default, options, d => AnnotationEditing.FillQuadPoints(d, quadrilaterals));

    /// <summary>Adds a squiggly underline annotation under the text in <paramref name="quadrilaterals"/>.</summary>
    /// <param name="quadrilaterals">One quadrilateral per run of text, its points top left, top right, bottom left, bottom right of the text.</param>
    /// <param name="options">Colour, flags and markup texts; <see langword="null"/> for red.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="quadrilaterals"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There is no quadrilateral.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.10, Table 182 (PDF 1.4).</remarks>
    public PdfSquigglyAnnotation AddSquigglyAnnotation(IReadOnlyList<PdfQuadrilateral> quadrilaterals, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfSquigglyAnnotation>(this, PdfAnnotationKind.Squiggly, default, options, d => AnnotationEditing.FillQuadPoints(d, quadrilaterals));

    /// <summary>Adds a strikeout annotation through the text in <paramref name="quadrilaterals"/>.</summary>
    /// <param name="quadrilaterals">One quadrilateral per run of text, its points top left, top right, bottom left, bottom right of the text.</param>
    /// <param name="options">Colour, flags and markup texts; <see langword="null"/> for red.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="quadrilaterals"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There is no quadrilateral.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.10, Table 182 (PDF 1.3).</remarks>
    public PdfStrikeOutAnnotation AddStrikeOutAnnotation(IReadOnlyList<PdfQuadrilateral> quadrilaterals, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfStrikeOutAnnotation>(this, PdfAnnotationKind.StrikeOut, default, options, d => AnnotationEditing.FillQuadPoints(d, quadrilaterals));

    /// <summary>Adds a rubber stamp annotation: <paramref name="name"/> in capitals in a rounded frame, filling <paramref name="rect"/>.</summary>
    /// <param name="rect">The stamp's rectangle in default user space.</param>
    /// <param name="name">The icon name (<c>Name</c>), one of Table 184's (such as <c>Approved</c>, <c>NotApproved</c>, <c>Draft</c>) or another; its words are the stamp's text.</param>
    /// <param name="options">Colour, width, flags and markup texts; <see langword="null"/> for red.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.12, Table 184 (PDF 1.3).</remarks>
    public PdfStampAnnotation AddStampAnnotation(PdfRectangle rect, string name, PdfAnnotationOptions? options = null) =>
        AnnotationEditing.Add<PdfStampAnnotation>(this, PdfAnnotationKind.Stamp, Checked(rect), options, d => AnnotationEditing.FillStamp(d, name));

    /// <summary>Adds a stamp annotation that shows <paramref name="image"/>, as large as fits <paramref name="rect"/>, keeping its aspect ratio, centered.</summary>
    /// <param name="rect">The stamp's rectangle in default user space.</param>
    /// <param name="image">An image XObject: a signature, a seal or a scanned stamp. One of another document is copied into this one.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is an inline image.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.12, Table 184, and §12.5.5. As <see cref="AddImageStampAnnotation(PdfRectangle, PdfImage, PdfAnnotationOptions?)"/> with the default options.</remarks>
    public PdfStampAnnotation AddImageStampAnnotation(PdfRectangle rect, PdfImage image) => AddImageStampAnnotation(rect, image, null);

    /// <summary>Adds a stamp annotation that shows <paramref name="image"/>, as large as fits <paramref name="rect"/>, keeping its aspect ratio, centered.</summary>
    /// <param name="rect">The stamp's rectangle in default user space.</param>
    /// <param name="image">An image XObject: a signature, a seal or a scanned stamp. One of another document is copied into this one.</param>
    /// <param name="options">Color (an image mask's paint), flags, opacity and markup texts; <see langword="null"/> for the defaults.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is an inline image.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.6.12, Table 184 (PDF 1.3), and §12.5.5: the normal appearance is a form whose bounding box is the rectangle
    /// and which paints the image (§8.9.5); an image mask (§8.9.6.2) is painted in the annotation color. On a PDF 2.0 document the
    /// intent <c>IT</c> is <c>StampImage</c> and <c>Name</c> is omitted, as Table 184 requires; on an earlier one neither is written,
    /// so the optional PDF 2.0 key does not raise the version. <see cref="PdfAnnotation.RegenerateAppearance"/> keeps the image.
    /// </remarks>
    public PdfStampAnnotation AddImageStampAnnotation(PdfRectangle rect, PdfImage image, PdfAnnotationOptions? options)
    {
        AnnotationEditing.CheckImage(image);
        return AnnotationEditing.Add<PdfStampAnnotation>(this, PdfAnnotationKind.Stamp, Checked(rect), options, d => AnnotationEditing.FillImageStamp(Document, d), stamp => AnnotationEditing.DrawImageStamp(stamp, image));
    }

    /// <summary>Adds a stamp annotation whose normal appearance is <paramref name="appearance"/>, drawn in any coordinate system and fitted to <paramref name="rect"/>.</summary>
    /// <param name="rect">The stamp's rectangle in default user space.</param>
    /// <param name="appearance">A form XObject with a bounding box, such as one from <see cref="PdfDocument.CreateFormXObject(PdfRectangle)"/>. One of another document is copied into this one.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="appearance"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="appearance"/> is not a form XObject, or its bounding box has no area.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.12, Table 184, and §12.5.5. As <see cref="AddFormStampAnnotation(PdfRectangle, PdfFormXObject, PdfAnnotationOptions?)"/> with the default options.</remarks>
    public PdfStampAnnotation AddFormStampAnnotation(PdfRectangle rect, PdfFormXObject appearance) => AddFormStampAnnotation(rect, appearance, null);

    /// <summary>Adds a stamp annotation whose normal appearance is <paramref name="appearance"/>, drawn in any coordinate system and fitted to <paramref name="rect"/>.</summary>
    /// <param name="rect">The stamp's rectangle in default user space.</param>
    /// <param name="appearance">A form XObject with a bounding box, such as one from <see cref="PdfDocument.CreateFormXObject(PdfRectangle)"/>. One of another document is copied into this one.</param>
    /// <param name="options">Color, flags, opacity and markup texts; <see langword="null"/> for the defaults.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="appearance"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="appearance"/> is not a form XObject, or its bounding box has no area.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.6.12, Table 184 (PDF 1.3), and §12.5.5: the form is the normal appearance (<c>AP</c> <c>N</c>), and the
    /// appearance algorithm maps its bounding box, transformed by its matrix, onto the rectangle. No <c>Name</c> or <c>IT</c> is
    /// written. <see cref="PdfAnnotation.RegenerateAppearance"/> keeps the form.
    /// </remarks>
    public PdfStampAnnotation AddFormStampAnnotation(PdfRectangle rect, PdfFormXObject appearance, PdfAnnotationOptions? options)
    {
        AnnotationEditing.CheckForm(appearance);
        return AnnotationEditing.Add<PdfStampAnnotation>(this, PdfAnnotationKind.Stamp, Checked(rect), options, _ => { }, stamp => AnnotationEditing.SetFormStamp(stamp, appearance));
    }

    /// <summary>Adds a blue caret annotation with no symbol: a filled caret marking where text is to be inserted, filling <paramref name="rect"/>.</summary>
    /// <param name="rect">The caret's rectangle in default user space.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.11, Table 183 (PDF 1.5): <c>Sy</c> <c>None</c> and <c>RD</c> zero.</remarks>
    public PdfCaretAnnotation AddCaretAnnotation(PdfRectangle rect) => AddCaretAnnotation(rect, PdfCaretSymbol.None, null);

    /// <summary>Adds a blue caret annotation: a filled caret marking where text is to be inserted, followed by a pilcrow (¶) for <see cref="PdfCaretSymbol.Paragraph"/>, filling <paramref name="rect"/>.</summary>
    /// <param name="rect">The caret's rectangle in default user space.</param>
    /// <param name="symbol">The symbol (<c>Sy</c>).</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite, or <paramref name="symbol"/> is not defined.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.11, Table 183 (PDF 1.5). As <see cref="AddCaretAnnotation(PdfRectangle, PdfCaretSymbol, PdfAnnotationOptions?)"/> with the default options.</remarks>
    public PdfCaretAnnotation AddCaretAnnotation(PdfRectangle rect, PdfCaretSymbol symbol) => AddCaretAnnotation(rect, symbol, null);

    /// <summary>Adds a caret annotation: a filled caret marking where text is to be inserted, followed by a pilcrow (¶) for <see cref="PdfCaretSymbol.Paragraph"/>, filling <paramref name="rect"/>.</summary>
    /// <param name="rect">The caret's rectangle in default user space.</param>
    /// <param name="symbol">The symbol (<c>Sy</c>).</param>
    /// <param name="options">Color, flags, opacity and markup texts; <see langword="null"/> for blue.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite, or <paramref name="symbol"/> is not defined.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.11, Table 183 (PDF 1.5): <c>Sy</c> <c>None</c> or <c>P</c>, and <c>RD</c> zero, since the symbol is drawn inside the rectangle.</remarks>
    public PdfCaretAnnotation AddCaretAnnotation(PdfRectangle rect, PdfCaretSymbol symbol, PdfAnnotationOptions? options) =>
        AnnotationEditing.Add<PdfCaretAnnotation>(this, PdfAnnotationKind.Caret, Checked(rect), options, d => AnnotationEditing.FillCaret(d, symbol));

    /// <summary>Adds a red file attachment annotation shown as a push pin: <paramref name="file"/> pinned to a spot on the page.</summary>
    /// <param name="rect">The icon's rectangle in default user space; 20 by 20 points draws the icon at its own size.</param>
    /// <param name="file">The file, usually from <see cref="PdfDocument.CreateEmbeddedFile"/>. One of another document is copied into this one.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.15, Table 187 (PDF 1.3), and §7.11.3. As <see cref="AddFileAttachmentAnnotation(PdfRectangle, PdfFileSpecification, string, PdfAnnotationOptions?)"/> for <c>PushPin</c> with the default options.</remarks>
    public PdfFileAttachmentAnnotation AddFileAttachmentAnnotation(PdfRectangle rect, PdfFileSpecification file) =>
        AddFileAttachmentAnnotation(rect, file, "PushPin", null);

    /// <summary>Adds a red file attachment annotation: <paramref name="file"/> pinned to a spot on the page, shown as the icon <paramref name="iconName"/>.</summary>
    /// <param name="rect">The icon's rectangle in default user space; 20 by 20 points draws the icon at its own size.</param>
    /// <param name="file">The file, usually from <see cref="PdfDocument.CreateEmbeddedFile"/>. One of another document is copied into this one.</param>
    /// <param name="iconName">The icon (<c>Name</c>): <c>PushPin</c>, <c>Graph</c>, <c>Paperclip</c>, <c>Tag</c>, or another name, which is kept and drawn as the push pin.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> or <paramref name="iconName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="iconName"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>ISO 32000-2 §12.5.6.15, Table 187 (PDF 1.3), and §7.11.3. As <see cref="AddFileAttachmentAnnotation(PdfRectangle, PdfFileSpecification, string, PdfAnnotationOptions?)"/> with the default options.</remarks>
    public PdfFileAttachmentAnnotation AddFileAttachmentAnnotation(PdfRectangle rect, PdfFileSpecification file, string iconName) =>
        AddFileAttachmentAnnotation(rect, file, iconName, null);

    /// <summary>Adds a file attachment annotation: <paramref name="file"/> pinned to a spot on the page, shown as the icon <paramref name="iconName"/>.</summary>
    /// <param name="rect">The icon's rectangle in default user space; 20 by 20 points draws the icon at its own size.</param>
    /// <param name="file">The file, usually from <see cref="PdfDocument.CreateEmbeddedFile"/>. One of another document is copied into this one.</param>
    /// <param name="iconName">The icon (<c>Name</c>): <c>PushPin</c>, <c>Graph</c>, <c>Paperclip</c>, <c>Tag</c>, or another name, which is kept and drawn as the push pin.</param>
    /// <param name="options">Color, flags, opacity, contents and markup texts; <see langword="null"/> for a red icon whose contents are the file's description or name.</param>
    /// <returns>The annotation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> or <paramref name="iconName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="iconName"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">The page is not an indirect object, or the rectangle has no area.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.6.15, Table 187 (PDF 1.3), and §7.11.3: <c>FS</c> is the file specification, copied with
    /// <see cref="PdfObjectCopier"/> when it belongs to another document. <c>Contents</c> is <see cref="PdfAnnotationOptions.Contents"/>,
    /// else the file's description (<c>Desc</c>), else its name; viewers show it rather than <c>Desc</c>. The normal appearance is a
    /// 20 by 20 vector icon that §12.5.5 maps onto the rectangle.
    /// </remarks>
    public PdfFileAttachmentAnnotation AddFileAttachmentAnnotation(PdfRectangle rect, PdfFileSpecification file, string iconName, PdfAnnotationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrEmpty(iconName);
        return AnnotationEditing.Add<PdfFileAttachmentAnnotation>(
            this, PdfAnnotationKind.FileAttachment, Checked(rect), options, d => d[AnnotationNames.Name] = new XRay.Pdf.Objects.CosName(iconName), attachment => AnnotationEditing.AttachFile(attachment, file));
    }

    /// <summary>
    /// Removes an annotation from the page with its pop-up, the replies to it (<c>IRT</c>) on the page and their pop-ups, and the
    /// structure tree's references to each; a pop-up removed on its own is removed from its parent's <c>Popup</c>.
    /// </summary>
    /// <param name="annotation">One of <see cref="Annotations"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="annotation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The annotation is not on this page.</exception>
    /// <exception cref="InvalidOperationException">The annotation is a widget, which belongs to a form field.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.2 (<c>Annots</c>), §12.5.6.2 (<c>Popup</c>, <c>IRT</c>), §12.5.6.14, and §14.7.5.3 and §14.7.5.4 (object
    /// references and the parent tree). Only the page's <c>Annots</c> array (or the page, when it lists none of its own), the parent
    /// of a removed pop-up and the structure tree change, so an incremental save writes just those; the removed dictionaries stay
    /// in the file, unreferenced.
    /// </remarks>
    public void RemoveAnnotation(PdfAnnotation annotation) => AnnotationEditing.Remove(this, annotation);

    private static PdfRectangle Checked(PdfRectangle rect) => AnnotationEditing.Checked(rect, nameof(rect));
}
