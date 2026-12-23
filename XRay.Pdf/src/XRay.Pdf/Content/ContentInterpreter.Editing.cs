using System.Runtime.InteropServices;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Content;

/// <summary>
/// Top-level runs that content rewriting needs beside a page's: a form XObject's own content, and a tiling pattern's cell or a Type 3
/// glyph description.
/// </summary>
internal sealed partial class ContentInterpreter
{
    /// <summary>
    /// Runs a form XObject's content as a top-level run (§8.10.1) of kind <see cref="ContentRunKind.Form"/>, as <c>Do</c> would from
    /// the initial graphics state: the form matrix as the CTM, the clip intersected with the bounding box, names resolving in the form's
    /// resources. No page is involved, so a form without Resources (allowed before PDF 1.2) resolves no names.
    /// </summary>
    internal static void RunForm(PdfFormXObject form, PdfDocument document, ContentProcessor processor, ContentOptions options)
    {
        ContentInterpreter interpreter = Rent();
        try
        {
            interpreter.RunFormCore(form, document, processor, options);
        }
        finally
        {
            interpreter.Release();
        }
    }

    private void RunFormCore(PdfFormXObject form, PdfDocument document, ContentProcessor processor, ContentOptions options)
    {
        Prepare(document, page: null, processor, options, form.Reference);
        Matrix matrix = form.Matrix;
        _context.RunKind = ContentRunKind.Form;
        _context.Resources = form.Resources;
        _context.StreamBaseMatrix = matrix;
        _context.ContentStream = form.Stream;
        _context.StructParents = form.StructParents;
        _states[0].Ctm = matrix;
        _parts.Add(new ContentPart(0, form.Reference));
        Start();
        if (form.BoundingBox is { } box)
        {
            IntersectBox(box);
        }

        SetFrame(ref CollectionsMarshal.AsSpan(_frames)[0], form.Stream, matrix);
        Execute(_context.GetContent(form.Stream).Span);
        End();
    }
    /// <summary>
    /// Runs <paramref name="content"/>, the content of <paramref name="stream"/>, as a top-level run of kind <paramref name="kind"/>
    /// from the initial graphics state with names resolving in <paramref name="resources"/>: a tiling pattern's cell (§8.7.3.1,
    /// <see cref="ContentRunKind.Pattern"/>) or a Type 3 glyph description (§9.6.4, <see cref="ContentRunKind.Type3Glyph"/>, whose
    /// first operator is then <c>d0</c> or <c>d1</c>, Table 111). For an editor that rewrites the stream once for every use of it, so
    /// no pattern space or glyph space is set up.
    /// </summary>
    internal static void RunStream(ReadOnlySpan<byte> content, CosStream stream, CosReference? reference, CosDictionary? resources, ContentRunKind kind,
        PdfDocument document, ContentProcessor processor, ContentOptions options)
    {
        ContentInterpreter interpreter = Rent();
        try
        {
            interpreter.Prepare(document, page: null, processor, options, reference);
            interpreter._context.RunKind = kind;
            interpreter._context.Resources = resources;
            interpreter._context.ContentStream = stream;
            interpreter._parts.Add(new ContentPart(0, reference));
            interpreter.Start();
            interpreter.SetFrame(ref CollectionsMarshal.AsSpan(interpreter._frames)[0], stream, Matrix.Identity);
            interpreter._glyphHeadPending = kind == ContentRunKind.Type3Glyph;
            interpreter.Execute(content);
            interpreter.End();
        }
        finally
        {
            interpreter.Release();
        }
    }
}
