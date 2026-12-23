namespace XRay.Pdf.Layout;

/// <content>Splitting the layout tree into chunks for retrieval and language models: ISO 32000-2 §14.8.4 and §14.8.2.5.</content>
public sealed partial class LayoutTree
{
    /// <summary>
    /// Splits the tree's text into chunks sized for a language model's context or an embedding, along its structure: whole blocks
    /// of one section, the headings each sits under, and the pages each comes from.
    /// </summary>
    /// <param name="options">How to split; <see langword="null"/> for the defaults.</param>
    /// <returns>The chunks, in reading order; none when the tree holds no text, as for a scanned page.</returns>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.4 (the standard structure types bound the chunks) and §14.8.2.5 (logical content order). The tree is walked in
    /// reading order. A title or a heading of level 1 or 2 (<see cref="LayoutHeading.Level"/>) starts a new chunk; a heading of a
    /// lower level starts one only when the chunk has no room for it and the block after it, so a heading never ends a chunk. Chunks are
    /// filled with whole blocks (paragraphs, captions, list items, figures' alternate descriptions, notes, tables): a block that does not
    /// fit in the room left starts a new chunk, and a block longer than <see cref="ChunkOptions.MaxCharacters"/> is split at sentence
    /// boundaries, a sentence longer than that between words, and a word longer than that anywhere. A table is written as a Markdown
    /// pipe table, the parts of a table split over pages as one; it is kept whole when it fits in a chunk
    /// (<see cref="ChunkOptions.KeepTablesWhole"/>), else split between rows, each part repeating the header row. A note referred to
    /// inside a block of text follows that block.
    /// </para>
    /// <para>
    /// When a section continues in a new chunk because the last one is full and ends with a paragraph, the new chunk starts with the
    /// last whole sentences of that paragraph, up to <see cref="ChunkOptions.OverlapCharacters"/>; a chunk that starts at a heading, or
    /// after a list, a table or a figure, repeats nothing. Nothing is prefixed to <see cref="LayoutChunk.Text"/>:
    /// <see cref="LayoutChunk.HeadingPath"/> gives the headings for callers that want them as context.
    /// </para>
    /// <para>
    /// The chunks are built lazily as they are enumerated, so a large document is never held as text all at once. Artifacts are not in
    /// the tree (§14.8.2.2), so running headers, footers and page numbers are left out. The file is not read again: nothing is
    /// recorded in <see cref="PdfDocument.Diagnostics"/>. Safe to call from several threads on one tree; each enumeration splits
    /// afresh.
    /// </para>
    /// </remarks>
    public IEnumerable<LayoutChunk> Chunk(ChunkOptions? options = null) => LayoutChunker.Chunk(this, options ?? new ChunkOptions());
}
