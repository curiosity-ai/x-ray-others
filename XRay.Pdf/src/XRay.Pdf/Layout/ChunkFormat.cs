namespace XRay.Pdf.Layout;

/// <summary>How the text of a <see cref="LayoutChunk"/> is written.</summary>
/// <remarks>ISO 32000-2 §14.8.4: the blocks of the text stand for the standard structure types of their nodes.</remarks>
public enum ChunkFormat
{
    /// <summary>
    /// Plain text: each block's words joined by one space, blocks separated by a blank line, the items of a list one per line with
    /// their labels, a figure as its alternate description. Tables are still written as Markdown pipe tables, which keep their rows
    /// and columns readable.
    /// </summary>
    PlainText = 0,

    /// <summary>
    /// Markdown, as <see cref="LayoutTree.SaveMarkdown"/> writes each block: headings with <c>#</c>, lists with their markers,
    /// emphasis and links, tables as pipe tables, a figure as its alternate description in italics.
    /// </summary>
    Markdown,
}
