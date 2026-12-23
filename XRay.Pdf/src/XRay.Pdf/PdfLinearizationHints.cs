using XRay.Pdf.Parsing;

namespace XRay.Pdf;

/// <summary>The hint tables of a linearized file, decoded.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 F.4.1 to F.4.7. Offsets are absolute byte offsets from the start of the file (the same base as
/// <see cref="Diagnostics.Diagnostic.Offset"/>), already corrected for the primary hint stream, which the tables' own positions
/// leave out (F.4.1). Following qpdf, which is validated against Acrobat, an offset equal to the hint stream's is corrected too:
/// otherwise a first page stored right after the hint stream would be placed on it.
/// </para>
/// <para>
/// The page offset and shared object tables are required; the others (Table F.2) are present only when the primary hint stream's
/// dictionary gives their position. They are decoded when one of their properties is first read, so an application that reads
/// none of them does not carry their decoders. An optional table that cannot be read is <see langword="null"/>, with a
/// <see cref="Diagnostics.FileStructureDiagnostics.LinearizationHintsInvalid"/> diagnostic, and leaves the other tables in place.
/// Hints never change what is read: they only say where objects are expected.
/// </para>
/// </remarks>
public sealed class PdfLinearizationHints
{
    /// <summary>
    /// Decodes the optional tables. Set by the first read of an optional table's property, or by a remote open, which uses their
    /// groups (Annex G.3), so the trimmer keeps the decoders only in an application that reaches one of those.
    /// </summary>
    private static Func<OptionalHintSource, OptionalHintTables>? _readOptional;

    private readonly OptionalHintSource? _optionalSource;
    private OptionalHintTables? _optional;

    internal PdfLinearizationHints(IReadOnlyList<PdfPageHint> pages, IReadOnlyList<PdfSharedObjectHint> sharedObjects, OptionalHintSource? optional = null)
    {
        Pages = pages;
        SharedObjects = sharedObjects;
        _optionalSource = optional;
    }

    /// <summary>Gets one entry per page, in the order of the page offset hint table: the first page (the linearization dictionary's <c>O</c>) first.</summary>
    /// <remarks>ISO 32000-2 F.4.2, Tables F.3 and F.4.</remarks>
    public IReadOnlyList<PdfPageHint> Pages { get; }

    /// <summary>
    /// Gets the shared object groups, in table order: the groups stored with the first page, then those in the shared objects
    /// section. <see cref="PdfPageHint.SharedObjects"/> holds indexes into this list.
    /// </summary>
    /// <remarks>ISO 32000-2 F.4.3, Tables F.5 and F.6.</remarks>
    public IReadOnlyList<PdfSharedObjectHint> SharedObjects { get; }

    /// <summary>Gets the denominator of the fractional positions in <see cref="PdfPageHint.SharedObjectPositions"/>.</summary>
    /// <remarks>ISO 32000-2 Table F.3, item 13.</remarks>
    public int SharedObjectPositionDenominator { get; internal init; }

    /// <summary>Gets the thumbnail hint table (key <c>T</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.4 and Table F.2.</remarks>
    public PdfThumbnailHints? Thumbnails => Optional()?.Thumbnails;

    /// <summary>Gets the outline hint table (key <c>O</c>): where the outline hierarchy is, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.5 and Table F.2.</remarks>
    public PdfGenericHint? Outline => Optional()?.Outline;

    /// <summary>Gets the thread information hint table (key <c>A</c>): where the thread information dictionaries are, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.5 and Table F.2.</remarks>
    public PdfGenericHint? Threads => Optional()?.Threads;

    /// <summary>
    /// Gets the named destination hint table (key <c>E</c>): where the catalog's <c>Dests</c> or <c>Names</c> value and the
    /// destinations it refers to are, or <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 F.4.5, Table F.2 and Annex G.3.</remarks>
    public PdfGenericHint? NamedDestinations => Optional()?.NamedDestinations;

    /// <summary>Gets the information dictionary hint table (key <c>I</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.5 and Table F.2.</remarks>
    public PdfGenericHint? Information => Optional()?.Information;

    /// <summary>Gets the page label hint table (key <c>L</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.5 and Table F.2.</remarks>
    public PdfGenericHint? PageLabels => Optional()?.PageLabels;

    /// <summary>Gets the interactive form hint table (key <c>V</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.6 and Table F.2.</remarks>
    public PdfExtendedGenericHint? InteractiveForm => Optional()?.InteractiveForm;

    /// <summary>Gets the logical structure hint table (key <c>C</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.6 and Table F.2.</remarks>
    public PdfExtendedGenericHint? LogicalStructure => Optional()?.LogicalStructure;

    /// <summary>Gets the renditions name tree hint table (key <c>R</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.6 and Table F.2.</remarks>
    public PdfExtendedGenericHint? Renditions => Optional()?.Renditions;

    /// <summary>Gets the embedded file stream hint table (key <c>B</c>): one entry per embedded file stream group, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 F.4.7 and Table F.2.</remarks>
    public IReadOnlyList<PdfEmbeddedFileHint>? EmbeddedFiles => Optional()?.EmbeddedFiles;

    /// <summary>
    /// Every run of consecutively numbered objects the optional tables place (F.4.4 to F.4.7): the thumbnails and their shared
    /// objects, the generic and extended generic groups, and the embedded file stream groups that hold objects. Empty until
    /// something has let the optional tables be decoded (<see cref="UseOptionalTables"/>).
    /// </summary>
    internal IReadOnlyList<PdfGenericHint> OptionalGroups() => LoadedOptional()?.Groups ?? [];

    /// <summary>Lets the optional tables be decoded wherever they are used, not only through their properties.</summary>
    internal static void UseOptionalTables() => _readOptional ??= HintTableReader.ReadOptionalTables;

    /// <summary>The optional tables, decoded on first use.</summary>
    private OptionalHintTables? Optional()
    {
        UseOptionalTables();
        return LoadedOptional();
    }

    /// <summary>The optional tables when something has let them be decoded (<see cref="UseOptionalTables"/>); otherwise <see langword="null"/>.</summary>
    private OptionalHintTables? LoadedOptional()
    {
        if (_optionalSource is null || _readOptional is not { } read)
        {
            return null;
        }

        // Decoded once, under a lock, so a table's diagnostic is reported once when several threads read it (the document's
        // concurrent-read contract).
        if (Volatile.Read(ref _optional) is { } loaded)
        {
            return loaded;
        }

        lock (_optionalSource)
        {
            return _optional ??= read(_optionalSource);
        }
    }
}
