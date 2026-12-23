namespace XRay.Pdf.Parsing;

/// <summary>Where each hint table starts in the decoded hint stream data: the primary hint stream's entries (Table F.2).</summary>
/// <param name="Shared">The shared object hint table (<c>S</c>).</param>
/// <param name="Thumbnails">The thumbnail hint table (<c>T</c>), or <see langword="null"/>.</param>
/// <param name="Outline">The outline hint table (<c>O</c>), or <see langword="null"/>.</param>
/// <param name="Threads">The thread information hint table (<c>A</c>), or <see langword="null"/>.</param>
/// <param name="NamedDestinations">The named destination hint table (<c>E</c>), or <see langword="null"/>.</param>
/// <param name="InteractiveForm">The interactive form hint table (<c>V</c>), or <see langword="null"/>.</param>
/// <param name="Information">The information dictionary hint table (<c>I</c>), or <see langword="null"/>.</param>
/// <param name="LogicalStructure">The logical structure hint table (<c>C</c>), or <see langword="null"/>.</param>
/// <param name="PageLabels">The page label hint table (<c>L</c>), or <see langword="null"/>.</param>
/// <param name="Renditions">The renditions name tree hint table (<c>R</c>), or <see langword="null"/>.</param>
/// <param name="EmbeddedFiles">The embedded file stream hint table (<c>B</c>), or <see langword="null"/>.</param>
internal readonly record struct HintTablePositions(
    long Shared,
    long? Thumbnails = null,
    long? Outline = null,
    long? Threads = null,
    long? NamedDestinations = null,
    long? InteractiveForm = null,
    long? Information = null,
    long? LogicalStructure = null,
    long? PageLabels = null,
    long? Renditions = null,
    long? EmbeddedFiles = null)
{
    /// <summary>Gets a value indicating whether the primary hint stream's dictionary names any optional table.</summary>
    public bool HasOptionalTables =>
        Thumbnails is not null || Outline is not null || Threads is not null || NamedDestinations is not null || InteractiveForm is not null
        || Information is not null || LogicalStructure is not null || PageLabels is not null || Renditions is not null || EmbeddedFiles is not null;
}
