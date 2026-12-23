using System.Text;

namespace XRay.Pdf.Layout;

/// <content>Markdown and JSON serialization of the layout tree: ISO 32000-2 §14.8.4, §14.9.3 and §14.8.2.2.</content>
public sealed partial class LayoutTree
{
    /// <summary>
    /// Writes the tree as Markdown (CommonMark 0.31 with the GitHub Flavored Markdown table and footnote extensions), lines ended by
    /// line feeds: headings, paragraphs, lists, tables, figures and captions, links and notes, in reading order.
    /// </summary>
    /// <param name="writer">Where to write.</param>
    /// <param name="options">What to write; <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.4: each node kind is the Markdown block its standard structure type stands for. A <see cref="LayoutNodeKind.Heading"/>
    /// is <c>#</c> repeated its level (a title, level 0, as 1; at most 6); a paragraph or caption is a paragraph; a list is a bullet or an
    /// ordered list by its <see cref="LayoutList.Numbering"/>, nested lists indented under their item; a table is a pipe table whose
    /// header is its first row, or, with spans or no header row, as <see cref="MarkdownSaveOptions.Tables"/> says, and the parts of a
    /// table split over pages (<see cref="LayoutTable.NextPart"/>) are one table. A figure is an image reference or its alternate
    /// description (§14.9.3), followed by its caption. A link with a URI action (§12.6.4.8) is a Markdown link; a link to a destination in
    /// the document is its text. A note inside a block of text is a footnote reference with its text at the end; any other note is a
    /// footnote definition where it stands. Bold and italic come from the fonts of each word's glyphs (§9.8). Words are joined by one
    /// space, lines of a block too, and right-to-left text stays in logical order.
    /// </para>
    /// <para>
    /// Artifacts are not in the tree (§14.8.2.2), so running headers, footers and page numbers are not written. Text that Markdown would
    /// read as markup is backslash-escaped. An empty tree writes nothing. The file is not read again: nothing is recorded in
    /// <see cref="PdfDocument.Diagnostics"/>. Safe to call from several threads on one tree.
    /// </para>
    /// </remarks>
    public void SaveMarkdown(TextWriter writer, MarkdownSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        MarkdownWriter.Write(this, writer, options ?? new MarkdownSaveOptions());
    }

    /// <summary>Returns the tree as Markdown, as <see cref="SaveMarkdown"/> writes it.</summary>
    /// <param name="options">What to write; <see langword="null"/> for the defaults.</param>
    /// <returns>The Markdown; empty for an empty tree.</returns>
    /// <remarks>ISO 32000-2 §14.8.4, §14.9.3 and §14.8.2.2; see <see cref="SaveMarkdown"/>.</remarks>
    public string ToMarkdown(MarkdownSaveOptions? options = null)
    {
        var writer = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        SaveMarkdown(writer, options);
        return writer.ToString();
    }

    /// <summary>
    /// Writes the tree as UTF-8 JSON, version 1 of the layout schema: the root node, with <c>"schema": 1</c>, and its descendants as
    /// nested objects.
    /// </summary>
    /// <param name="stream">Where to write; left open.</param>
    /// <param name="options">What to write; <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.4. Each node is an object with, in this order and only when they apply: <c>"kind"</c> (the
    /// <see cref="LayoutNodeKind"/> in camel case: <c>"document"</c>, <c>"heading"</c>, <c>"listItem"</c>, <c>"tableCell"</c>...);
    /// <c>"structureType"</c> (the structure element's type as the file names it, §14.7.2); <c>"level"</c> for a heading;
    /// <c>"numbering"</c> for a list; <c>"rows"</c>, <c>"columns"</c>, <c>"previousPart"</c> and <c>"nextPart"</c> (<see langword="true"/>
    /// when the table continues one on the page before, or on the next) for a table; <c>"row"</c>, <c>"column"</c>, <c>"rowSpan"</c>,
    /// <c>"columnSpan"</c> and <c>"header"</c> for a cell; <c>"uri"</c> for a link with a URI action (§12.6.4.8); <c>"alt"</c>, the
    /// alternate description (§14.9.3); <c>"lang"</c>, when it differs from the parent's (§14.9.2); <c>"text"</c>, the node's
    /// <see cref="LayoutNode.Text"/>, on every node but a document, section, list, list item, list body, table or row that has
    /// children (their text is their children's); <c>"pages"</c>, the page numbers (from 1) the node lies on; <c>"bounds"</c> with
    /// <see cref="LayoutJsonOptions.IncludeBounds"/>, one <c>[left, bottom, right, top]</c> or <see langword="null"/> per page; and
    /// <c>"children"</c>, when it has any.
    /// </para>
    /// <para>
    /// Strings are written unescaped beyond what JSON requires, so text in any script stays readable. A later schema version only adds
    /// properties. The file is not read again: nothing is recorded in <see cref="PdfDocument.Diagnostics"/>. Safe to call from several
    /// threads on one tree.
    /// </para>
    /// </remarks>
    public void SaveJson(Stream stream, LayoutJsonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        LayoutJsonWriter.Write(this, stream, options ?? new LayoutJsonOptions());
    }

    /// <summary>
    /// Writes the tree as semantic, reflowable HTML (the WHATWG HTML living standard), lines ended by line feeds: a whole document, or
    /// with <see cref="HtmlSaveOptions.Fragment"/> the body's content only.
    /// </summary>
    /// <param name="writer">Where to write. The document declares UTF-8, so write it to a file or stream in UTF-8.</param>
    /// <param name="options">What to write; <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="HtmlImageMode.External"/> images were asked for without <see cref="HtmlSaveOptions.WithImageSink"/>.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.4: each node kind is the HTML element its standard structure type stands for. The document is <c>html</c> with
    /// <c>lang</c> from the tree's language (§14.9.2) and <c>title</c> from the document's title, else its first heading. A
    /// <see cref="LayoutNodeKind.Section"/> is <c>section</c>; a heading is <c>h1</c> to <c>h6</c> by its level (a title, level 0, as
    /// 1); a paragraph is <c>p</c>; a list is <c>ul</c>, or <c>ol</c> with <c>type</c> and <c>start</c> from its numbering and first
    /// label, its items <c>li</c> without the labels that are their markers, and a description list (<c>ListNumbering
    /// Description</c>) is <c>dl</c> with each label a <c>dt</c>. A table (§14.8.4.8.3) is <c>table</c>, its captions one
    /// <c>caption</c>, its leading rows of header cells <c>thead</c>, header cells <c>th</c> with <c>scope</c>, spans as
    /// <c>rowspan</c> and <c>colspan</c>, a cell's <c>Headers</c> as <c>headers</c> naming the header cells' ids, and the parts of a
    /// table split over pages (<see cref="LayoutTable.NextPart"/>) one table. A figure is <c>figure</c> with <c>img</c>, its
    /// alternate description (§14.9.3) the <c>alt</c> (empty, with a <c>data-missing-alt</c> attribute, when it has none), its
    /// caption <c>figcaption</c>; the image is the figure's single upright baseline JPEG passed through, or the PNG the figure renderer
    /// writes (<see cref="HtmlSaveOptions.UseFigureRenderer"/>; <c>XRay.Pdf.Rendering</c>'s <c>UseFigureRasterizer</c>), and without
    /// one the figure is its alternate description. A link with a URI action (§12.6.4.8) is <c>a href</c>; a link to a destination in
    /// the document is <c>a href="#id"</c> to the block on the destination's page at or below its top. A note between blocks is
    /// <c>aside role="note"</c>; a note inside a block of text is a numbered reference to an <c>aside</c> at the end. A node whose
    /// language differs from its parent's carries <c>lang</c>, a span of text in another language is <c>span lang</c>, and bold and
    /// italic (from the fonts of each word's glyphs, §9.8) are <c>strong</c> and <c>em</c>. A form field (<c>Form</c>) is its
    /// current value as text.
    /// </para>
    /// <para>
    /// Text and attribute values are escaped; no script, event handler or inline style is written, and a link whose URI has a scheme
    /// other than <c>http</c>, <c>https</c>, <c>mailto</c>, <c>ftp</c> or <c>tel</c> is written as its text. Artifacts are not in the
    /// tree (§14.8.2.2). The structure of an untagged file is only as good as layout detection (<see cref="LayoutDetection"/>); check
    /// it with <see cref="PdfDocument.AutoTag()"/>. Beyond the tree, only the images figures paint are read: an image that cannot be
    /// decoded is left out, its diagnostic recorded on the document as decoding records it, and its figure keeps its alternate
    /// description. Safe to call from several threads on one tree.
    /// </para>
    /// </remarks>
    public void SaveHtml(TextWriter writer, HtmlSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        HtmlWriter.Write(this, writer, options ?? new HtmlSaveOptions());
    }

    /// <summary>Returns the tree as HTML, as <see cref="SaveHtml"/> writes it.</summary>
    /// <param name="options">What to write; <see langword="null"/> for the defaults.</param>
    /// <returns>The HTML.</returns>
    /// <exception cref="InvalidOperationException"><see cref="HtmlImageMode.External"/> images were asked for without <see cref="HtmlSaveOptions.WithImageSink"/>.</exception>
    /// <remarks>ISO 32000-2 §14.8.4, §14.8.4.8.3, §14.9.2 and §14.9.3; see <see cref="SaveHtml"/>.</remarks>
    public string ToHtml(HtmlSaveOptions? options = null)
    {
        var writer = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        SaveHtml(writer, options);
        return writer.ToString();
    }
}
