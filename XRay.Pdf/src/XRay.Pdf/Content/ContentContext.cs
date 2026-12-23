using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;
using XRay.Pdf.Structure;

namespace XRay.Pdf.Content;

/// <summary>
/// The run a processor is called from: the current graphics state, what is being interpreted, and how to resolve clip handles.
/// One instance serves a whole run; it is valid only during the run's callbacks.
/// </summary>
/// <remarks>
/// <para>ISO 32000-2 §7.8.2 (content streams), §7.8.3 (resources), §8.4 (graphics state), §8.3.2 (coordinate spaces).</para>
/// <para>ISO 32000-2 §8.5.1, §9.4.1 and §11.5.</para>
/// </remarks>
public sealed class ContentContext
{
    private readonly ContentInterpreter _interpreter;

    internal ContentContext(ContentInterpreter interpreter) => _interpreter = interpreter;

    /// <summary>Gets the interpreter of the run, for the nesting guard's log (<see cref="ContentInterpreter.BeginNestedRunLog"/>).</summary>
    internal ContentInterpreter Interpreter => _interpreter;

    /// <summary>Gets the current graphics state, by read-only reference into the interpreter's stack: copy it to keep it.</summary>
    /// <remarks>ISO 32000-2 §8.4.1.</remarks>
    public ref readonly GraphicsState State => ref _interpreter.State;

    /// <summary>Gets the number of states saved by <c>q</c> (and implicit saves) above the run's initial state.</summary>
    /// <remarks>ISO 32000-2 §8.4.2.</remarks>
    public int StateDepth => _interpreter.StateDepth;

    /// <summary>Gets what kind of content stream is running.</summary>
    public ContentRunKind RunKind { get; internal set; }

    /// <summary>Gets the nesting depth of the running stream: 0 for the top-level run, 1 inside a form it paints, and so on.</summary>
    public int Depth { get; internal set; }

    /// <summary>Gets the document the content belongs to.</summary>
    public PdfDocument Document { get; internal set; } = null!;

    /// <summary>Gets the page being interpreted, or <see langword="null"/> when the run is not over a page.</summary>
    public PdfPage? Page { get; internal set; }

    /// <summary>Gets the resource dictionary names in the running stream resolve against, or <see langword="null"/> when there is none.</summary>
    /// <remarks>ISO 32000-2 §7.8.3: a page's (inherited) <c>Resources</c>; a form's own, else the page's.</remarks>
    public CosDictionary? Resources { get; internal set; }

    /// <summary>
    /// Gets the CTM at the start of the running stream, the space a pattern named in it is relative to: the identity for a page,
    /// the CTM at <c>Do</c> times the form matrix for a form.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.7.2: the pattern matrix maps pattern space to the default space of the stream that uses the pattern.</remarks>
    public Matrix StreamBaseMatrix { get; internal set; } = Matrix.Identity;

    /// <summary>Gets a value indicating whether optional content currently hides what is painted.</summary>
    /// <remarks>
    /// ISO 32000-2 §8.11.3.1: inside a marked-content sequence tagged <c>OC</c> whose group or membership is off (in the states
    /// <see cref="ContentOptions.OptionalContentState"/> gives, by default those of the document's default configuration). Hidden
    /// content still changes the graphics state and advances text; only its paint, glyph, image and shading events are withheld,
    /// unless the processor asks for <see cref="ContentEvents.HiddenContent"/>, which flags them instead.
    /// </remarks>
    public bool IsHidden { get; internal set; }

    /// <summary>
    /// Gets the stream whose content is running when it is a form XObject, a Type 3 glyph description or another nested stream;
    /// <see langword="null"/> for a page's own content.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.10.1 and §14.7.5.2: marked-content identifiers are scoped to the content stream that holds them.</remarks>
    public CosStream? ContentStream { get; internal set; }

    /// <summary>
    /// Gets the <c>StructParents</c> key of the running content stream: the page's, or the form XObject's; <see langword="null"/>
    /// when it has none. Marked-content identifiers in the stream resolve through this entry of the structural parent tree.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.7.5.4, Tables 31 and 93.</remarks>
    public int? StructParents { get; internal set; }

    /// <summary>Gets the text matrix T<sub>m</sub>: valid inside a text object.</summary>
    /// <remarks>ISO 32000-2 §9.4.2. Not part of the graphics state: <c>Q</c> does not restore it.</remarks>
    public Matrix TextMatrix => _interpreter.TextMatrix;

    /// <summary>Gets the text line matrix T<sub>lm</sub>: valid inside a text object.</summary>
    /// <remarks>ISO 32000-2 §9.4.2.</remarks>
    public Matrix TextLineMatrix => _interpreter.TextLineMatrix;

    /// <summary>Gets the number of marked-content sequences open at this point, in this stream and the streams that invoked it.</summary>
    /// <remarks>ISO 32000-2 §14.6.</remarks>
    public int MarkedContentDepth => _interpreter.MarkedContentDepth;

    /// <summary>
    /// Gets the content stream the current operator is in, or <see langword="null"/> when that stream is a direct object; for a
    /// page whose <c>Contents</c> is an array, the part being read.
    /// </summary>
    public CosReference? CurrentStream => _interpreter.CurrentStream;

    /// <summary>Gets the index in the page's <c>Contents</c> array of the part being read; 0 for a single stream.</summary>
    public int CurrentPartIndex => _interpreter.CurrentPartIndex;

    /// <summary>Gets the token that cancels the run.</summary>
    public CancellationToken CancellationToken { get; internal set; }

    /// <summary>
    /// Gets the default colour spaces of the current resources, which replace the device spaces of what is painted now: pass them to
    /// <see cref="PdfDocument.GetColorConverter(PdfColorSpace, PdfDefaultColorSpaces?)"/> with the colour being painted.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §8.6.5.6: the look-up uses the resources current when the object is painted, so inside a form XObject the form's
    /// own defaults apply. The initial DeviceGray colour is remapped too.
    /// </remarks>
    public PdfDefaultColorSpaces DefaultColorSpaces => Document.ColorSpaces.GetDefaults(Resources);

    /// <summary>Returns the colour space a value names in the running content stream.</summary>
    /// <param name="colorSpace">
    /// A name, as the operand of <c>CS</c> and <c>cs</c> (DeviceGray, DeviceRGB, DeviceCMYK and Pattern name those spaces; any other
    /// name is looked up in the <c>ColorSpace</c> subdictionary of <see cref="Resources"/>), or a colour space array.
    /// </param>
    /// <returns>The space; DeviceGray, with a diagnostic, when the value names none.</returns>
    /// <remarks>ISO 32000-2 §8.6.8, Table 73; §7.8.3.</remarks>
    public PdfColorSpace GetColorSpace(CosObject colorSpace)
    {
        ArgumentNullException.ThrowIfNull(colorSpace);
        CosReference? owner = CurrentStream ?? Page?.Reference;
        if (Document.Resolve(colorSpace) is not CosName name)
        {
            return Document.ColorSpaces.Get(colorSpace, owner);
        }

        PdfColorSpace? space = Document.ColorSpaces.FindNamed(Resources, name.Bytes, owner, out NamedLookup lookup);
        ReportLookup(lookup, name);
        return space ?? PdfDeviceGrayColorSpace.Instance;
    }

    /// <summary>Returns the colour space of an inline image's <c>ColorSpace</c> (or <c>CS</c>) entry.</summary>
    /// <param name="colorSpace">The entry's value, such as from <see cref="ContentOperand.ToCosObject"/>.</param>
    /// <returns>The space; DeviceGray, with a diagnostic, when the value names none.</returns>
    /// <remarks>
    /// ISO 32000-2 §8.9.7, Tables 91 and 92: the abbreviations G, RGB, CMYK and I (Indexed, whose base may be abbreviated and whose
    /// lookup table is a string) are allowed, and the full device names; G, RGB, CMYK and the device names never refer to resources,
    /// any other name is a key of the <c>ColorSpace</c> subdictionary of the current resources (PDF 1.2).
    /// </remarks>
    public PdfColorSpace GetInlineImageColorSpace(CosObject colorSpace)
    {
        ArgumentNullException.ThrowIfNull(colorSpace);
        CosReference? owner = CurrentStream ?? Page?.Reference;
        if (Document.ColorSpaces.FindInline(colorSpace, owner) is { } space)
        {
            return space;
        }

        if (colorSpace is CosName name)
        {
            PdfColorSpace? named = Document.ColorSpaces.FindNamed(Resources, name.Bytes, owner, out NamedLookup lookup);
            ReportLookup(lookup == NamedLookup.Abbreviation ? NamedLookup.Family : lookup, name);
            return named ?? PdfDeviceGrayColorSpace.Instance;
        }

        Document.ColorSpaces.ReportFailure(owner, ColorSpaceFailure.Invalid, "an inline image's colour space");
        return PdfDeviceGrayColorSpace.Instance;
    }

    /// <summary>Returns the structure element a marked-content identifier of the running content stream belongs to.</summary>
    /// <param name="mcid">The <c>MCID</c> of a marked-content sequence, such as <see cref="MarkedContentEvent.Mcid"/>.</param>
    /// <returns>The element, or <see langword="null"/> when the document has no structure tree or the tree does not list it.</returns>
    /// <remarks>
    /// ISO 32000-2 §14.7.5.2 and §14.7.5.4: an identifier in a page's content resolves through the page's <c>StructParents</c>; one in
    /// a form XObject's content through the form's own <c>StructParents</c> (<see cref="ContentStream"/>).
    /// </remarks>
    public PdfStructureElement? FindStructureElement(int mcid)
    {
        if (Document.StructureTree is not { } tree)
        {
            return null;
        }

        if (ContentStream is { } stream)
        {
            return tree.FindElement(stream, mcid);
        }

        return Page is { } page ? tree.FindElement(page, mcid) : null;
    }

    /// <summary>
    /// Runs a form XObject's content here, with the current graphics state, reporting its events to <paramref name="processor"/>
    /// instead of this run's processor; as the <c>Do</c> operator would, with its matrix, bounding box, group and resources.
    /// </summary>
    /// <param name="form">The form.</param>
    /// <param name="processor">The processor that receives the form's events, from <see cref="ContentProcessor.BeginForm"/> to <see cref="ContentProcessor.EndForm"/>.</param>
    /// <exception cref="InvalidOperationException">Called outside a callback of a running run.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.10.1. For a processor that answered <see cref="ContentVisit.Skip"/> to a form and paints it its own way, such
    /// as into a cached sub-list. The run's nesting limit and cycle check apply.
    /// </remarks>
    public void RunForm(PdfFormXObject form, ContentProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(processor);
        _interpreter.RunFormWith(form, processor);
    }

    /// <summary>
    /// Runs the glyph description of a Type 3 glyph, reporting its events to <paramref name="processor"/>: the glyph's
    /// <c>CharProcs</c> stream, in glyph space mapped by the font matrix and the glyph's text matrix, with the font's resources.
    /// </summary>
    /// <param name="glyph">A glyph of a Type 3 font, as received by <see cref="ContentProcessor.ShowGlyph"/>.</param>
    /// <param name="processor">The processor that receives the glyph's events, from <see cref="ContentProcessor.BeginType3Glyph"/> to <see cref="ContentProcessor.EndType3Glyph"/>.</param>
    /// <exception cref="ArgumentException">The glyph's font is not a Type 3 font.</exception>
    /// <exception cref="InvalidOperationException">Called outside a callback of a running run.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.6.4 (Table 111 <c>d0</c>/<c>d1</c>, §8.6.8 for <c>d1</c>). Without font resources, names resolve in the current
    /// stream's. The nesting limit and the recursion guard are shared with forms, patterns and soft masks.
    /// </remarks>
    public void RunType3Glyph(in GlyphEvent glyph, ContentProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        if (glyph.Font is not PdfType3Font font)
        {
            throw new ArgumentException("The glyph's font is not a Type 3 font.", nameof(glyph));
        }

        _interpreter.RunType3GlyphWith(glyph, font, processor);
    }

    /// <summary>
    /// Runs the transparency group of the current soft mask (<see cref="GraphicsState.SoftMask"/>), reporting its events to
    /// <paramref name="processor"/>: the group in the coordinate system of <see cref="GraphicsState.SoftMaskMatrix"/>, from the
    /// initial graphics state otherwise. Does nothing when there is no soft mask.
    /// </summary>
    /// <param name="processor">The processor that receives the group's events.</param>
    /// <exception cref="InvalidOperationException">Called outside a callback of a running run.</exception>
    /// <remarks>ISO 32000-2 §11.6.5.1 and §11.6.6. The nesting limit is shared with forms, patterns and Type 3 glyphs.</remarks>
    public void RunSoftMaskGroup(ContentProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        _interpreter.RunSoftMaskGroupWith(processor);
    }

    /// <summary>Returns the image view over an inline image: the <see cref="ContentOperatorCode.BeginInlineImage"/> operator's dictionary and data.</summary>
    /// <param name="op">The operator, as given to <see cref="ContentProcessor.VisitOperator"/>.</param>
    /// <returns>
    /// The image, with its dictionary's abbreviations expanded, its colour space resolved against <see cref="Resources"/>, and a copy
    /// of its data, so it outlives the callback; <see langword="null"/> when <paramref name="op"/> is not an inline image.
    /// </returns>
    /// <remarks>
    /// ISO 32000-2 §8.9.7, Tables 90 to 92. The image's data ends where the content reader found <c>EI</c>: by <c>L</c> (PDF 2.0)
    /// when it leads there, by the data length when the image is unfiltered, by the end-of-data marker of its first filter, else by
    /// the first <c>EI</c> followed by content that parses.
    /// </remarks>
    public PdfImage? GetInlineImage(in ContentOperator op)
    {
        if (op.Code != ContentOperatorCode.BeginInlineImage || op.Operands.Count == 0
            || op.Operands[op.Operands.Count - 1].Kind != ContentOperandKind.Dictionary
            || op.Operands[op.Operands.Count - 1].ToCosObject() is not CosDictionary written)
        {
            return null;
        }

        CosReference? owner = CurrentStream ?? Page?.Reference;
        CosDictionary expanded = InlineImageDictionary.Expand(written, Document.DiagnosticSink, owner);
        PdfColorSpace? space = null;
        if (!expanded.ContainsKey(ImageNames.ImageMask) || expanded[ImageNames.ImageMask] is not CosBoolean { Value: true })
        {
            if ((written.TryGetValue(ImageNames.CS, out CosObject? value) || written.TryGetValue(ImageNames.ColorSpace, out value)) && value is not CosNull)
            {
                space = GetInlineImageColorSpace(value);
            }
        }

        var stream = new CosStream(expanded, op.Data.ToArray());
        return new PdfImage(Document, stream, reference: null, PdfImage.ImageRole.Inline, owner: owner, inlineColorSpace: space);
    }

    /// <summary>Returns the pattern a Pattern colour selected, such as <see cref="GraphicsState.FillColor"/> when painting with a pattern.</summary>
    /// <param name="color">The colour.</param>
    /// <returns>
    /// The pattern's model; <see langword="null"/> for a colour that is not a pattern, the initial Pattern colour (which paints
    /// nothing) and an object that is not a pattern.
    /// </returns>
    /// <remarks>
    /// ISO 32000-2 §8.7.3 and §8.7.4.1. Map pattern space with <see cref="PdfPattern.GetPatternSpace"/>: the pattern matrix followed by
    /// the matrix of the stream that selected the pattern (<see cref="PdfColor.PatternMatrix"/>), never the CTM at the paint (§8.7.2).
    /// A shading pattern gives its <see cref="PdfShadingPattern.Shading"/>, Background and ExtGState; a tiling pattern's cell runs with
    /// <see cref="RunPatternCell"/>.
    /// </remarks>
    public PdfPattern? GetPattern(in PdfColor color) => _interpreter.GetPattern(color);

    /// <summary>
    /// Runs the cell of the tiling pattern a colour selected, reporting its events to <paramref name="processor"/>, in the middle of
    /// the current event: call it from a processor callback, as often as the processor needs (once per pattern and scale, say).
    /// </summary>
    /// <param name="color">The pattern colour, such as <see cref="GraphicsState.FillColor"/> in <see cref="ContentProcessor.PaintPath"/>.</param>
    /// <param name="processor">The processor that receives the cell's events (this run's or another).</param>
    /// <returns>
    /// <see langword="true"/> when the cell ran; <see langword="false"/> when the colour does not select a valid tiling pattern, or
    /// the cell would run inside itself (recorded as <c>ContentPatternRecursion</c>) or deeper than
    /// <see cref="ContentOptions.MaxNestingDepth"/> (<c>ContentNestingTooDeep</c>).
    /// </returns>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §8.7.3.1, steps a to d: the cell runs between an implicit save and restore (<see cref="ContentProcessor.SaveState"/>
    /// and <see cref="ContentProcessor.RestoreState"/>), from the graphics state at the beginning of the stream that selected the
    /// pattern (its blend mode, alpha constants and soft mask at their defaults, §11.6.7), with the CTM set to the pattern space (<see cref="PdfPattern.GetPatternSpace"/>), the clip intersected with the cell's
    /// bounding box (a <see cref="ClipKind.Rectangle"/> clip event), <see cref="RunKind"/> <see cref="ContentRunKind.Pattern"/> and the
    /// pattern's resources (the current ones when it has none). One cell is run, at the origin of pattern space; replicating it every
    /// XStep and YStep is the processor's.
    /// </para>
    /// <para>
    /// §8.7.3.3: for an uncoloured pattern the current colours are the colour given with the pattern, in the underlying colour space,
    /// and colour operators, <c>sh</c> and anything run from the cell that sets colours are ignored with a diagnostic.
    /// </para>
    /// </remarks>
    public bool RunPatternCell(in PdfColor color, ContentProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        if (Document is null)
        {
            throw new InvalidOperationException("A pattern cell can only run during a content run's callbacks.");
        }

        return _interpreter.RunPatternCell(color, processor);
    }

    /// <summary>Returns the clip node a clip handle refers to, such as <see cref="GraphicsState.ClipHandle"/>.</summary>
    /// <param name="handle">The handle; 0 for the run's initial clipping path.</param>
    /// <returns>The node; a node of kind <see cref="ClipKind.Initial"/> for 0 and for a handle this run did not issue.</returns>
    /// <remarks>ISO 32000-2 §8.5.4.</remarks>
    public ClipView GetClip(int handle) => _interpreter.Clips.Get(handle);

    /// <summary>
    /// Returns the decoded data of a content stream the run executes (a page's content, a form, a pattern cell, a glyph description,
    /// a soft-mask group), decoded once per document while the stream is unchanged.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.8.2.</remarks>
    internal ReadOnlyMemory<byte> GetContent(CosStream stream) => Document.ContentResources.GetContent(stream, CancellationToken);

    /// <summary>Returns a page's <c>Contents</c> array read as one stream (Table 31), built once per document while it is unchanged.</summary>
    /// <remarks>ISO 32000-2 §7.8.2 and §7.7.3.3, Table 31.</remarks>
    internal ContentResourceCache.JoinedContent GetContent(CosArray contents) => Document.ContentResources.GetContent(contents, CancellationToken);

    /// <summary>Returns the one form view of a form XObject's stream.</summary>
    /// <remarks>ISO 32000-2 §8.10.</remarks>
    internal PdfFormXObject GetForm(CosStream stream, CosReference? reference) => Document.ContentResources.GetForm(stream, reference);

    /// <summary>Returns the one image view of an image XObject's stream.</summary>
    /// <remarks>ISO 32000-2 §8.9.5.</remarks>
    internal PdfImage? GetImage(CosStream stream, CosReference? reference) => Document.ContentResources.GetImage(stream, reference);

    /// <summary>Returns the parameters of a graphics state parameter dictionary, read once while it is unchanged.</summary>
    /// <remarks>ISO 32000-2 §8.4.5.</remarks>
    internal ExtGStateParameters GetGraphicsState(CosDictionary dictionary, CosReference? reference) =>
        Document.ContentResources.GetGraphicsState(dictionary, reference);

    private void ReportLookup(NamedLookup lookup, CosName name)
    {
        CosReference? owner = CurrentStream ?? Page?.Reference;
        if (lookup == NamedLookup.Missing)
        {
            Document.DiagnosticSink.Report(
                ColorDiagnostics.ContentColorSpaceMissing,
                DiagnosticSeverity.Warning,
                $"The colour space /{name.Value} is not in the resources' ColorSpace dictionary; DeviceGray is used.",
                offset: null,
                owner);
        }
        else if (lookup == NamedLookup.Abbreviation)
        {
            Document.DiagnosticSink.Report(
                ColorDiagnostics.ContentColorSpaceAbbreviated,
                DiagnosticSeverity.Warning,
                $"The colour space /{name.Value} is an inline image abbreviation used outside an inline image; it is read as the device space.",
                offset: null,
                owner);
        }
    }
}
