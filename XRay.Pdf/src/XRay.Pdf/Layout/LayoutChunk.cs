namespace XRay.Pdf.Layout;

/// <summary>
/// A piece of a document's text sized for a language model's context or an embedding: whole blocks of one section in reading
/// order, with the headings it sits under and the pages it comes from, for citations.
/// </summary>
/// <param name="Text">
/// The text, in the format of <see cref="ChunkOptions.Format"/>: its blocks separated by a blank line, the items of a list and the
/// rows of a table by a line feed. Nothing is prefixed; add <see cref="HeadingPath"/> when the model needs the context.
/// </param>
/// <param name="HeadingPath">
/// The headings the chunk's first block sits under, outermost first, as plain text: <c>["2 Methods", "2.3 Sampling"]</c>. Empty
/// before the first heading.
/// </param>
/// <param name="FirstPageIndex">The index (from 0) of the first page the chunk's blocks show content on; -1 when they show none.</param>
/// <param name="LastPageIndex">The index (from 0) of the last page the chunk's blocks show content on; -1 when they show none.</param>
/// <param name="Nodes">
/// The nodes of the tree whose content the chunk holds, whole or in part, in reading order: headings, paragraphs, list items,
/// tables, figures. They are the tree's own nodes, not copies.
/// </param>
/// <remarks>ISO 32000-2 §14.8.4 (the structure types that bound chunks) and §14.8.2.5 (logical content order); see <see cref="LayoutTree.Chunk"/>.</remarks>
public sealed record LayoutChunk(
    string Text,
    IReadOnlyList<string> HeadingPath,
    int FirstPageIndex,
    int LastPageIndex,
    IReadOnlyList<LayoutNode> Nodes);
