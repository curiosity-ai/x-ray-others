using System.Globalization;
using XRay.Pdf.Annotations;
using XRay.Pdf.Forms;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;

namespace XRay.Pdf.Layout;

/// <summary>
/// Writes a layout tree as semantic, reflowable HTML: sections, headings, paragraphs, lists, tables, figures, captions,
/// links and notes, straight to a <see cref="TextWriter"/> with line feeds.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4 (the standard structure types each element stands for), §14.8.4.8.3 (tables), §14.9.2 (languages), §14.9.3
/// (alternate descriptions) and §14.8.2.2 (artifacts are not in the tree, so they are not written). Every piece of text and every
/// attribute value is escaped; no script, event handler or style attribute is ever written, and a link whose URI has a scheme
/// other than <c>http</c>, <c>https</c>, <c>mailto</c>, <c>ftp</c> or <c>tel</c> is written as its text. Not thread-safe: one per call.
/// </remarks>
internal sealed class HtmlWriter : ILayoutInlineSink
{
    private const string Stylesheet =
        "body{font-family:system-ui,sans-serif;line-height:1.5;max-width:48rem;margin:0 auto;padding:1rem}"
        + "img{max-width:100%;height:auto}table{border-collapse:collapse;margin:1rem 0}"
        + "th,td{border:1px solid #999;padding:.25rem .5rem;text-align:left;vertical-align:top}"
        + "figure{margin:1rem 0}figcaption{font-size:.9em}aside[role=note]{font-size:.9em;border-left:3px solid #ccc;padding-left:.75rem}";

    private static readonly string[] SafeSchemes = ["http", "https", "mailto", "ftp", "tel"];

    private readonly TextWriter _writer;
    private readonly HtmlSaveOptions _options;
    private readonly LayoutTree _tree;
    private readonly LayoutInlines _inlines;
    private readonly Dictionary<int, int> _figures = [];
    private readonly Dictionary<LayoutNode, int> _noteNumbers = new(ReferenceEqualityComparer.Instance);
    private readonly List<LayoutNode> _notes = [];
    private readonly Dictionary<LayoutNode, string> _targets = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LayoutNode, string?> _links = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LayoutTableCell, string> _headerIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LayoutPage, IReadOnlyList<ExtractedImage>> _pageImages = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _anchoredPages = [];
    private readonly List<string> _pendingIds = [];
    private readonly Stack<string?> _languages = new();
    private bool _atLineStart = true;
    private int _headerCount;

    // Inline state of the element being written.
    private string? _inlineTag;
    private LayoutNode? _inlineNode;
    private bool _inlineStarted;
    private bool _atTextStart;
    private bool _plain;
    private InlineEmphasis _emphasis;
    private string? _href;
    private LayoutNode? _link;
    private string? _spanLanguage;
    private bool _spanOpen;

    private HtmlWriter(LayoutTree tree, TextWriter writer, HtmlSaveOptions options)
    {
        _tree = tree;
        _writer = writer;
        _options = options;
        _inlines = new LayoutInlines(options.InlineEmphasis);
    }

    /// <summary>Writes <paramref name="tree"/> to <paramref name="writer"/>.</summary>
    /// <param name="tree">The tree.</param>
    /// <param name="writer">Where to write.</param>
    /// <param name="options">The options.</param>
    /// <exception cref="InvalidOperationException">External images were asked for without an image sink.</exception>
    public static void Write(LayoutTree tree, TextWriter writer, HtmlSaveOptions options)
    {
        if (options.Images == HtmlImageMode.External && options.ImageSink is null)
        {
            throw new InvalidOperationException("External images need an image sink (HtmlSaveOptions.WithImageSink).");
        }

        var html = new HtmlWriter(tree, writer, options);
        html.FindTargets(tree.Root);
        string? language = tree.Root.Language;
        html._languages.Push(language);
        if (!options.Fragment)
        {
            html.Raw("<!DOCTYPE html>");
            html.Line();
            html.Raw("<html");
            if (language is not null)
            {
                html.Attribute("lang", language);
            }

            html.Raw(">");
            html.Line();
            html.Raw("<head>");
            html.Line();
            html.Raw("<meta charset=\"utf-8\">");
            html.Line();
            html.Raw("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            html.Line();
            html.Raw("<title>");
            html.Text(html.Title());
            html.Raw("</title>");
            html.Line();
            if (options.IncludeStyles)
            {
                html.Raw("<style>");
                html.Raw(Stylesheet);
                html.Raw("</style>");
                html.Line();
            }

            html.Raw("</head>");
            html.Line();
            html.Raw("<body>");
        }

        html.Container(tree.Root, skipLabels: false);
        html.Footnotes();
        html.FlushIds();
        if (!options.Fragment)
        {
            html.Line();
            html.Raw("</body>");
            html.Line();
            html.Raw("</html>");
        }

        html.Line();
    }

    /// <inheritdoc/>
    public void Text(ReadOnlySpan<char> text, InlineEmphasis emphasis, LayoutNode? link, string? uri, bool spaceBefore, LayoutPage page, string? language)
    {
        if (text.IsEmpty)
        {
            return;
        }

        if (_plain)
        {
            emphasis = InlineEmphasis.None;
        }

        string? href = link is null ? null : HrefOf(link, uri);
        if (href is null)
        {
            link = null;
        }

        bool first = !_inlineStarted;
        StartInline(page.PageIndex);
        string? span = language is not null && !string.Equals(language, _languages.Peek(), StringComparison.Ordinal) ? language : null;
        bool space = spaceBefore && !first && !_atTextStart;
        if (!string.Equals(span, _spanLanguage, StringComparison.Ordinal))
        {
            CloseSpan();
            Space(space);
            OpenSpan(span);
            OpenLink(link, href);
        }
        else if (!ReferenceEquals(link, _link))
        {
            CloseLink();
            Space(space);
            OpenLink(link, href);
        }
        else if (emphasis != _emphasis)
        {
            CloseEmphasis();
            Space(space);
        }
        else
        {
            Space(space);
        }

        OpenEmphasis(emphasis);
        Text(text);
        _atTextStart = false;
    }

    /// <inheritdoc/>
    public void NoteReference(LayoutNode note)
    {
        if (note.Text.Length == 0)
        {
            return;
        }

        int count = _noteNumbers.Count;
        int number = NoteNumber(note);
        if (_noteNumbers.Count > count)
        {
            _notes.Add(note);
        }

        StartInline(FirstPage(note));
        CloseSpan();
        Raw(string.Create(CultureInfo.InvariantCulture, $"<sup><a href=\"#note-{number}\" id=\"note-ref-{number}\">{number}</a></sup>"));
        _atTextStart = false;
    }

    /// <inheritdoc/>
    public void Embedded(LayoutNode node)
    {
        (byte[] Data, string MediaType, PdfRectangle Box)? image = InlineImage(node, out int page, out int number);
        string? alternate = Alternate(node);
        if (image is null && alternate is null)
        {
            return;
        }

        StartInline(FirstPage(node));
        CloseSpan();
        if (!_atTextStart)
        {
            Raw(" ");
        }

        if (image is { } picture)
        {
            WriteImage(node, picture, page, number);
        }
        else
        {
            Raw("<em>");
            Text(alternate);
            Raw("</em>");
        }

        _atTextStart = false;
    }

    /// <inheritdoc/>
    public void Field(LayoutNode node)
    {
        string? value = FieldValue(node);
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        StartInline(-1);
        CloseSpan();
        if (!_atTextStart)
        {
            Raw(" ");
        }

        Text(value);
        _atTextStart = false;
    }

    private static int FirstPage(LayoutNode node) => node.Extents.Count > 0 ? node.Extents[0].Page.PageIndex : -1;

    private static string? Alternate(LayoutNode node) =>
        node.AlternateDescription is { } text && !string.IsNullOrWhiteSpace(text) ? MarkdownWriter.Collapse(text) : null;

    private static LayoutNode RootOf(LayoutNode node)
    {
        while (node.Parent is { } parent)
        {
            node = parent;
        }

        return node;
    }

    /// <summary>The text a form field shows: a text field's value, a choice field's selected values, a check box's state.</summary>
    /// <remarks>ISO 32000-2 §12.7.5 (field types) and §14.8.4.7.2, Table 368 (<c>Form</c>).</remarks>
    private static string? FieldValue(LayoutNode node)
    {
        foreach (PdfAnnotation annotation in node.Annotations)
        {
            if (annotation is not PdfWidgetAnnotation widget)
            {
                continue;
            }

            switch (widget.Field)
            {
                case PdfTextField text:
                    return text.Value;
                case PdfChoiceField choice:
                    return string.Join(", ", choice.Values);
                case PdfCheckBoxField box:
                    return box.IsChecked ? "☑" : "☐";
                case PdfRadioButtonField radio:
                    return radio.SelectedWidgets.Contains(widget) ? "◉" : "○";
            }
        }

        return null;
    }

    // WHATWG URL: tabs and line feeds are removed and leading and trailing C0 controls and spaces stripped before the scheme is read.
    private static string? SafeUri(string uri)
    {
        var cleaned = new System.Text.StringBuilder(uri.Length);
        foreach (char unit in uri.AsSpan().Trim("\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\u000B\f\r\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F "))
        {
            if (unit is '\t' or '\n' or '\r')
            {
                continue;
            }

            if (char.IsControl(unit))
            {
                return null;
            }

            string? encoded = unit switch
            {
                ' ' => "%20",
                '"' => "%22",
                '<' => "%3C",
                '>' => "%3E",
                '\\' => "%5C",
                '^' => "%5E",
                '`' => "%60",
                '{' => "%7B",
                '|' => "%7C",
                '}' => "%7D",
                _ => null,
            };
            if (encoded is not null)
            {
                cleaned.Append(encoded);
            }
            else
            {
                cleaned.Append(unit);
            }
        }

        // A percent sign not followed by two hexadecimal digits is itself encoded.
        for (int index = 0; index < cleaned.Length; index++)
        {
            if (cleaned[index] == '%' && !(index + 2 < cleaned.Length && char.IsAsciiHexDigit(cleaned[index + 1]) && char.IsAsciiHexDigit(cleaned[index + 2])))
            {
                cleaned.Insert(index + 1, "25");
            }
        }

        string result = cleaned.ToString();
        if (result.Length == 0)
        {
            return null;
        }

        int end = result.AsSpan().IndexOfAny(":/?#");
        if (end > 0 && result[end] == ':')
        {
            ReadOnlySpan<char> scheme = result.AsSpan(0, end);
            foreach (string safe in SafeSchemes)
            {
                if (scheme.Equals(safe, StringComparison.OrdinalIgnoreCase))
                {
                    return result;
                }
            }

            return null;
        }

        // A relative reference, unless it starts with a colon (no scheme at all is not a reference).
        return end == 0 && result[0] == ':' ? null : result;
    }

    private static PdfExplicitDestination? DestinationOf(LayoutNode link)
    {
        foreach (PdfAnnotation annotation in link.Annotations)
        {
            if (annotation is PdfLinkAnnotation candidate && DestinationOf(candidate) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static PdfExplicitDestination? DestinationOf(PdfLinkAnnotation link)
    {
        PdfDestination? destination = link.Destination ?? (link.Action as PdfGoToAction)?.Destination;
        PdfExplicitDestination? explicitDestination = destination switch
        {
            PdfExplicitDestination target => target,
            PdfNamedDestination named => named.Resolve(),
            _ => null,
        };
        return explicitDestination is { IsRemote: false } ? explicitDestination : null;
    }

    private static bool IsTarget(LayoutNode node) => node.Kind switch
    {
        LayoutNodeKind.Heading or LayoutNodeKind.Paragraph or LayoutNodeKind.List or LayoutNodeKind.Table => true,
        LayoutNodeKind.Figure => true,
        _ => false,
    };

    /// <summary>
    /// Finds, for each link to a destination in the document, the block it lands on: on the destination's page, the closest block at
    /// or below its top (§12.3.2.2, Table 149), or the page's first block; the block is then written with an <c>id</c> the link names.
    /// </summary>
    private void FindTargets(LayoutNode root)
    {
        var links = new List<LayoutNode>();
        var blocks = new List<LayoutNode>();
        Collect(root, insideInline: false);
        if (links.Count == 0)
        {
            return;
        }

        foreach (LayoutNode link in links)
        {
            if (DestinationOf(link) is not { PageIndex: { } pageIndex } destination)
            {
                continue;
            }

            double? top = destination.Top;
            int best = -1;
            double bestTop = double.NegativeInfinity;
            int first = -1;
            for (int index = 0; index < blocks.Count; index++)
            {
                foreach (LayoutExtent extent in blocks[index].Extents)
                {
                    if (extent.Page.PageIndex != pageIndex || extent.Bounds is not { } bounds)
                    {
                        continue;
                    }

                    if (first < 0)
                    {
                        first = index;
                    }

                    if (top is { } y && bounds.Top <= y + 1 && bounds.Top > bestTop)
                    {
                        best = index;
                        bestTop = bounds.Top;
                    }

                    break;
                }
            }

            if ((best >= 0 ? best : first) is not (>= 0 and int chosen))
            {
                continue;
            }

            LayoutNode target = blocks[chosen];

            if (!_targets.TryGetValue(target, out string? id))
            {
                id = string.Create(CultureInfo.InvariantCulture, $"n{_targets.Count + 1}");
                _targets.Add(target, id);
            }

            _links[link] = "#" + id;
        }

        // Only blocks written as blocks can carry an id: not those inside table cells, inline content or a figure's own text.
        void Collect(LayoutNode node, bool insideInline)
        {
            if (node.Kind == LayoutNodeKind.Link)
            {
                links.Add(node);
            }

            bool inline = insideInline || node.Kind is LayoutNodeKind.TableCell or LayoutNodeKind.Caption or LayoutNodeKind.Label || LayoutInlines.IsInline(node);
            if (!inline && IsTarget(node) && (node is not LayoutTable { PreviousPart: { } previous } || !ReferenceEquals(RootOf(previous), RootOf(node))))
            {
                blocks.Add(node);
            }

            bool figure = node.Kind == LayoutNodeKind.Figure;
            foreach (LayoutNode child in node.Children)
            {
                Collect(child, inline || (figure && child.Kind is not (LayoutNodeKind.Figure or LayoutNodeKind.Table or LayoutNodeKind.List)));
            }
        }
    }

    private string? HrefOf(LayoutNode link, string? uri)
    {
        if (_links.TryGetValue(link, out string? href))
        {
            return href;
        }

        href = uri is null ? null : SafeUri(uri);
        _links[link] = href;
        return href;
    }

    private string Title()
    {
        PdfDocument? document = _tree.Pages.Count > 0 ? _tree.Pages[0].Page.Document : null;
        if (document?.Properties.Title is { } title && !string.IsNullOrWhiteSpace(title))
        {
            return MarkdownWriter.Collapse(title);
        }

        return FirstHeading(_tree.Root) is { } heading ? MarkdownWriter.Collapse(heading) : "Untitled document";

        static string? FirstHeading(LayoutNode node)
        {
            if (node.Kind == LayoutNodeKind.Heading && !string.IsNullOrWhiteSpace(node.Text))
            {
                return node.Text;
            }

            foreach (LayoutNode child in node.Children)
            {
                if (FirstHeading(child) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    private void Block(LayoutNode node)
    {
        if (_targets.TryGetValue(node, out string? id))
        {
            _pendingIds.Add(id);
        }

        switch (node.Kind)
        {
            case LayoutNodeKind.Heading:
                Heading((LayoutHeading)node);
                break;
            case LayoutNodeKind.List when node is LayoutList list:
                List(list);
                break;
            case LayoutNodeKind.Table when node is LayoutTable table:
                Table(table);
                break;
            case LayoutNodeKind.Figure:
                Figure(node);
                break;
            case LayoutNodeKind.Note:
                NoteBlock(node);
                break;
            case LayoutNodeKind.Section:
                Open("section", node, flow: true);
                Container(node, skipLabels: false);
                Close("section");
                break;
            default:
                Container(node, skipLabels: false);
                break;
        }
    }

    /// <summary>Writes a node's content: each run of its own text and inline children as a paragraph, each block child as a block.</summary>
    private void Container(LayoutNode node, bool skipLabels)
    {
        List<LayoutContentItem> items = LayoutInlines.Items(node);
        int run = -1;
        for (int index = 0; index < items.Count; index++)
        {
            LayoutNode? child = items[index].Child;
            bool inline = child is null || LayoutInlines.IsInline(child) || (child.Kind == LayoutNodeKind.Label && !skipLabels);
            if (inline)
            {
                if (run < 0)
                {
                    run = index;
                }

                continue;
            }

            if (run >= 0)
            {
                Paragraph(node, items, run, index);
                run = -1;
            }

            if (child!.Kind == LayoutNodeKind.Label)
            {
                continue;
            }

            Block(child);
        }

        if (run >= 0)
        {
            Paragraph(node, items, run, items.Count);
        }
    }

    private void Paragraph(LayoutNode node, List<LayoutContentItem> items, int start, int end)
    {
        BeginInline("p", node);
        _inlines.Walk(items, start, end, this, language: node.Language);
        EndInline();
    }

    private void Heading(LayoutHeading heading)
    {
        int level = Math.Clamp(heading.Level, 1, 6);
        BeginInline(string.Create(CultureInfo.InvariantCulture, $"h{level}"), heading);
        _plain = true;
        _inlines.Walk(heading, this);
        EndInline();
    }

    /// <summary>
    /// Gets the node whose content a list item or a description is, when that content is one run of text: the item itself, or a single
    /// body or paragraph it holds. <see langword="null"/> when it holds blocks, which are then written as blocks.
    /// </summary>
    private LayoutNode? Flat(LayoutNode node, bool skipLabels)
    {
        List<LayoutContentItem> items = LayoutInlines.Items(node);
        int blocks = 0;
        int inline = 0;
        int last = -1;
        for (int index = 0; index < items.Count; index++)
        {
            LayoutNode? child = items[index].Child;
            if (child is null || LayoutInlines.IsInline(child) || (child.Kind == LayoutNodeKind.Label && !skipLabels))
            {
                inline++;
            }
            else if (child.Kind != LayoutNodeKind.Label)
            {
                blocks++;
                last = index;
            }
        }

        if (blocks == 0)
        {
            return node;
        }

        LayoutNode body = items[last].Child!;
        bool single = blocks == 1 && inline == 0 && body.Kind is LayoutNodeKind.ListBody or LayoutNodeKind.Paragraph
            && !_targets.ContainsKey(body) && string.Equals(body.Language, node.Language, StringComparison.Ordinal);
        return single ? Flat(body, skipLabels: false) : null;
    }

    /// <summary>Writes the inline content of <paramref name="node"/> into the element already open, leaving out its labels when asked.</summary>
    private void InlineContent(LayoutNode node, bool skipLabels)
    {
        BeginInline(null, node);
        List<LayoutContentItem> items = LayoutInlines.Items(node);
        int run = -1;
        for (int index = 0; index <= items.Count; index++)
        {
            bool label = index < items.Count && skipLabels && items[index].Child is { Kind: LayoutNodeKind.Label };
            if (index < items.Count && !label)
            {
                if (run < 0)
                {
                    run = index;
                }

                continue;
            }

            if (run >= 0)
            {
                _inlines.Walk(items, run, index, this, language: node.Language);
                run = -1;
            }
        }

        EndInline();
    }

    private void List(LayoutList list)
    {
        bool ordered = MarkdownWriter.IsOrdered(list);
        bool description = list.Numbering == "Description";
        if (description && list.Children.All(static item => item.Kind == LayoutNodeKind.ListItem && item.Children.Any(static child => child.Kind == LayoutNodeKind.Label)))
        {
            DescriptionList(list);
            return;
        }

        string tag = ordered ? "ol" : "ul";
        Open(tag, list, flow: true, ordered ? OrderedAttributes(list) : null);
        foreach (LayoutNode child in list.Children)
        {
            Open("li", child, flow: false);
            if (child.Kind == LayoutNodeKind.ListItem && Flat(child, skipLabels: !description) is { } flat)
            {
                InlineContent(flat, skipLabels: !description);
                Close("li", newLine: false);
                continue;
            }
            else if (child.Kind == LayoutNodeKind.ListItem)
            {
                Container(child, skipLabels: !description);
            }
            else
            {
                Block(child);
            }

            Close("li");
        }

        Close(tag);
    }

    private void DescriptionList(LayoutList list)
    {
        Open("dl", list, flow: true);
        foreach (LayoutNode item in list.Children)
        {
            foreach (LayoutNode label in item.Children)
            {
                if (label.Kind == LayoutNodeKind.Label)
                {
                    Open("dt", label, flow: false);
                    InlineContent(label, skipLabels: false);
                    Close("dt", newLine: false);
                }
            }

            Open("dd", item, flow: false);
            if (Flat(item, skipLabels: true) is { } flat)
            {
                InlineContent(flat, skipLabels: true);
                Close("dd", newLine: false);
            }
            else
            {
                Container(item, skipLabels: true);
                Close("dd");
            }
        }

        Close("dl");
    }

    // HTML ol: type from the list's numbering or its first label, start from the first label's number or letter.
    private static List<(string Name, string Value)> OrderedAttributes(LayoutList list)
    {
        var attributes = new List<(string, string)>();
        string? type = list.Numbering switch
        {
            "LowerAlpha" => "a",
            "UpperAlpha" => "A",
            "LowerRoman" => "i",
            "UpperRoman" => "I",
            _ => null,
        };
        ReadOnlySpan<char> label = default;
        foreach (LayoutNode item in list.Children)
        {
            if (item.Kind != LayoutNodeKind.ListItem)
            {
                continue;
            }

            foreach (LayoutNode child in item.Children)
            {
                if (child.Kind == LayoutNodeKind.Label)
                {
                    label = child.Text.AsSpan().Trim().TrimEnd(".)").TrimStart('(');
                    break;
                }
            }

            break;
        }

        int start = 1;
        if (!label.IsEmpty && int.TryParse(label, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            start = number;
        }
        else if (label.Length == 1 && char.IsAsciiLetter(label[0]) && type is null or "a" or "A")
        {
            type ??= char.IsAsciiLetterLower(label[0]) ? "a" : "A";
            start = char.ToLowerInvariant(label[0]) - 'a' + 1;
        }

        if (type is not null)
        {
            attributes.Add(("type", type));
        }

        if (start != 1)
        {
            attributes.Add(("start", start.ToString(CultureInfo.InvariantCulture)));
        }

        return attributes;
    }

    private void Figure(LayoutNode figure)
    {
        var captions = new List<LayoutNode>();
        var blocks = new List<LayoutNode>();
        foreach (LayoutNode child in figure.Children)
        {
            if (child.Kind == LayoutNodeKind.Caption)
            {
                captions.Add(child);
            }
            else if (child.Kind is LayoutNodeKind.Figure or LayoutNodeKind.Table or LayoutNodeKind.List)
            {
                blocks.Add(child);
            }
        }

        captions.RemoveAll(static caption => caption.Text.Length == 0 && caption.Children.Count == 0);

        // A caption is written first when it stands above the figure's graphic, as a detected caption above its figure comes first.
        bool captionFirst = captions.Count > 0 && ReferenceEquals(captions[0], figure.Children[0]) && GraphicBounds(figure) is { } graphic
            && captions[0].Extents.Count > 0 && captions[0].Extents[0].Bounds is { } above && above.Bottom >= graphic.Top - 1;
        int page = FirstPage(figure);
        int number = _figures.TryGetValue(page, out int count) ? count + 1 : 1;
        _figures[page] = number;
        (byte[] Data, string MediaType, PdfRectangle Box)? image = _options.Images == HtmlImageMode.None ? null : ImageOf(figure);
        string? alternate = Alternate(figure);
        if (image is null && alternate is null && captions.Count == 0 && blocks.Count == 0)
        {
            return;
        }

        Open("figure", figure, flow: true);
        if (captionFirst)
        {
            Caption(captions);
        }

        if (image is { } picture)
        {
            Line();
            WriteImage(figure, picture, page, number);
        }
        else if (alternate is not null)
        {
            Line();
            Raw("<p>");
            Text(alternate);
            Raw("</p>");
        }

        foreach (LayoutNode block in blocks)
        {
            Block(block);
        }

        if (!captionFirst)
        {
            Caption(captions);
        }

        Close("figure");
    }

    private void Caption(List<LayoutNode> captions)
    {
        if (captions.Count == 0)
        {
            return;
        }

        Open("figcaption", captions[0], flow: false);
        for (int index = 0; index < captions.Count; index++)
        {
            if (index > 0)
            {
                Raw("<br>");
            }

            InlineContent(captions[index], skipLabels: false);
        }

        Close("figcaption", newLine: false);
    }

    /// <summary>The image of an inline figure: a figure in a table cell or in running text, numbered with the page's figures.</summary>
    private (byte[] Data, string MediaType, PdfRectangle Box)? InlineImage(LayoutNode figure, out int page, out int number)
    {
        page = FirstPage(figure);
        number = _figures.TryGetValue(page, out int count) ? count + 1 : 1;
        _figures[page] = number;
        return _options.Images == HtmlImageMode.None ? null : ImageOf(figure);
    }

    private void WriteImage(LayoutNode figure, (byte[] Data, string MediaType, PdfRectangle Box) image, int page, int number)
    {
        bool jpeg = image.MediaType == "image/jpeg";
        string source;
        if (_options.Images == HtmlImageMode.External)
        {
            source = page >= 0
                ? string.Create(CultureInfo.InvariantCulture, $"page-{page + 1}-figure-{number}.{(jpeg ? "jpg" : "png")}")
                : string.Create(CultureInfo.InvariantCulture, $"figure-{number}.{(jpeg ? "jpg" : "png")}");
            using Stream stream = _options.ImageSink!(new HtmlImage(source, image.MediaType, page));
            stream.Write(image.Data);
        }
        else
        {
            source = "data:" + image.MediaType + ";base64," + Convert.ToBase64String(image.Data);
        }

        Raw("<img");
        Attribute("src", source);
        string? alternate = Alternate(figure);
        Attribute("alt", alternate ?? string.Empty);
        if (alternate is null)
        {
            Raw(" data-missing-alt=\"\"");
        }

        if (image.Box is { Width: >= 1, Height: >= 1 } box)
        {
            // CSS pixels: 96 to the inch, 72 points to the inch (ISO 32000-2 §8.3.2.3 default user space units).
            Attribute("width", Math.Round(box.Width * 96 / 72).ToString(CultureInfo.InvariantCulture));
            Attribute("height", Math.Round(box.Height * 96 / 72).ToString(CultureInfo.InvariantCulture));
        }

        Raw(">");
    }

    /// <summary>
    /// The image of a figure: the figure's single image passed through when it is a baseline JPEG in gray or RGB painted upright,
    /// otherwise what the figure renderer writes, as a PNG; <see langword="null"/> when there is neither.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.9.4 (image space), §8.9.5 (image XObjects) and §7.4.8 (<c>DCTDecode</c>).</remarks>
    private (byte[] Data, string MediaType, PdfRectangle Box)? ImageOf(LayoutNode figure)
    {
        if (figure.Extents.Count == 0 || GraphicBounds(figure) is not { } box || box.Width <= 0 || box.Height <= 0)
        {
            return null;
        }

        LayoutPage page = figure.Extents[0].Page;
        if (!_pageImages.TryGetValue(page, out IReadOnlyList<ExtractedImage>? images))
        {
            images = page.Page.ExtractImages();
            _pageImages.Add(page, images);
        }

        ExtractedImage? single = null;
        int inside = 0;
        foreach (ExtractedImage candidate in images)
        {
            PdfRectangle bounds = candidate.Bounds;
            double overlap = Overlap(bounds, box);
            double area = bounds.Width * bounds.Height;
            if (area > 0 && overlap >= area / 2)
            {
                inside++;
                single = candidate;
            }
        }

        if (inside != 1 || single is not { } image || (image.Flags & ExtractedImageFlags.ImageMask) != 0
            || Overlap(image.Bounds, box) < box.Width * box.Height * 0.8 || !IsUpright(image.Ctm))
        {
            single = null;
        }

        if (single is { } upright && Jpeg(upright.Image) is { } jpeg)
        {
            return (jpeg, "image/jpeg", upright.Bounds);
        }

        if (_options.FigureRenderer is not { } renderer)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        if (!renderer(new HtmlFigure(page.Page, box, single), buffer) || buffer.Length == 0)
        {
            return null;
        }

        return (buffer.ToArray(), "image/png", single?.Bounds ?? box);
    }

    /// <summary>
    /// The bounds of a figure's graphic: its bounding box (§14.8.5.4.3), less a caption that lies inside it along its top or bottom
    /// edge, as a tagged figure's bounds take in the caption it holds.
    /// </summary>
    private static PdfRectangle? GraphicBounds(LayoutNode figure)
    {
        if (((figure as LayoutFigure)?.BoundingBox ?? (figure.Extents.Count > 0 ? figure.Extents[0].Bounds : null)) is not { } box)
        {
            return null;
        }

        foreach (LayoutNode child in figure.Children)
        {
            if (child.Kind != LayoutNodeKind.Caption || child.Extents.Count == 0 || child.Extents[0].Bounds is not { } caption
                || !ReferenceEquals(child.Extents[0].Page, figure.Extents[0].Page) || caption.Left < box.Left - 1 || caption.Right > box.Right + 1)
            {
                continue;
            }

            if (caption.Bottom <= box.Bottom + 1 && caption.Top > box.Bottom && caption.Top < box.Top)
            {
                box = new PdfRectangle(box.Left, caption.Top, box.Right, box.Top);
            }
            else if (caption.Top >= box.Top - 1 && caption.Bottom < box.Top && caption.Bottom > box.Bottom)
            {
                box = new PdfRectangle(box.Left, box.Bottom, box.Right, caption.Bottom);
            }
        }

        return box;
    }

    private static double Overlap(PdfRectangle a, PdfRectangle b)
    {
        double width = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        double height = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        return width > 0 && height > 0 ? width * height : 0;
    }

    // §8.9.4: the image's first row is the top of the unit square, so it shows as stored when the matrix only scales up the page.
    private static bool IsUpright(Matrix ctm) => ctm.B == 0 && ctm.C == 0 && ctm.A > 0 && ctm.D > 0;

    private static byte[]? Jpeg(PdfImage image)
    {
        PdfColorSpaceFamily? family = image.ColorSpace?.Family;
        bool passable = family is PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb or PdfColorSpaceFamily.CalGray or PdfColorSpaceFamily.CalRgb
            or PdfColorSpaceFamily.IccBased;
        if (!passable || image.ColorSpace!.ComponentCount is not (1 or 3))
        {
            return null;
        }

        IReadOnlyList<double> decode = image.DecodeArray;
        for (int index = 0; index < decode.Count; index++)
        {
            if (decode[index] != (index % 2 == 0 ? 0 : 1))
            {
                return null;
            }
        }

        return image.TryGetJpegData(out ReadOnlyMemory<byte> data) ? data.ToArray() : null;
    }

    private void NoteBlock(LayoutNode note)
    {
        if (note.Text.Length == 0 && note.Children.Count == 0)
        {
            return;
        }

        Open("aside", note, flow: true, [("role", "note")]);
        Container(note, skipLabels: false);
        Close("aside");
    }

    private void Footnotes()
    {
        for (int index = 0; index < _notes.Count; index++)
        {
            LayoutNode note = _notes[index];
            int number = _noteNumbers[note];
            string id = string.Create(CultureInfo.InvariantCulture, $"note-{number}");
            Open("aside", note, flow: true, [("role", "note"), ("id", id)], page: -1);
            Line();
            Raw("<p>");
            Raw(string.Create(CultureInfo.InvariantCulture, $"<a href=\"#note-ref-{number}\">{number}</a> "));
            BeginInline(null, note);
            _inlineStarted = true;
            _atTextStart = true;
            _inlines.Walk(note, this);
            EndInline();
            Raw("</p>");
            Close("aside");
        }
    }

    private int NoteNumber(LayoutNode note)
    {
        if (!_noteNumbers.TryGetValue(note, out int number))
        {
            number = _noteNumbers.Count + 1;
            _noteNumbers.Add(note, number);
        }

        return number;
    }

    private void Table(LayoutTable table)
    {
        LayoutNode root = RootOf(table);
        if (table.PreviousPart is { } previous && ReferenceEquals(RootOf(previous), root))
        {
            // Written with the part it continues.
            return;
        }

        // The parts of a table split over pages are one grid: each later part's rows follow, without the header rows it repeats.
        var found = new List<(LayoutTableCell Cell, int Row, int Column)>();
        var captions = new List<LayoutNode>();
        int rows = 0;
        int columns = 0;
        bool firstPart = true;
        for (LayoutTable? part = table; part is not null; part = part.NextPart is { } next && ReferenceEquals(RootOf(next), root) ? next : null)
        {
            int skip = 0;
            if (!firstPart)
            {
                foreach (LayoutNode row in part.Children)
                {
                    if (row.Kind != LayoutNodeKind.TableRow || row.Children.Count == 0
                        || !row.Children.All(static cell => cell is LayoutTableCell { IsHeader: true }))
                    {
                        break;
                    }

                    skip++;
                }
            }

            int partRows = part.RowCount;
            foreach (LayoutNode child in part.Children)
            {
                if (child.Kind == LayoutNodeKind.Caption)
                {
                    if (child.Text.Length > 0)
                    {
                        captions.Add(child);
                    }

                    continue;
                }

                if (child.Kind != LayoutNodeKind.TableRow)
                {
                    continue;
                }

                foreach (LayoutNode node in child.Children)
                {
                    if (node is LayoutTableCell { Row: >= 0, Column: >= 0 } cell && cell.Row >= skip)
                    {
                        found.Add((cell, rows + cell.Row - skip, cell.Column));
                        columns = Math.Max(columns, cell.Column + cell.ColumnSpan);
                        partRows = Math.Max(partRows, cell.Row + cell.RowSpan);
                    }
                }
            }

            rows += Math.Max(0, partRows - skip);
            firstPart = false;
        }

        if (rows == 0 || columns == 0)
        {
            foreach (LayoutNode caption in captions)
            {
                Container(caption, skipLabels: false);
            }

            return;
        }

        List<(LayoutTableCell Cell, int Row, int Column)> cells = [.. found.OrderBy(static entry => entry.Row).ThenBy(static entry => entry.Column)];

        // The header row group: the leading rows whose cells are all header cells, when no cell of it reaches into the body.
        int head = 0;
        while (head < rows - 1)
        {
            int row = head;
            bool any = false;
            bool all = true;
            foreach ((LayoutTableCell cell, int r, _) in cells)
            {
                if (r == row)
                {
                    any = true;
                    all &= cell.IsHeader;
                }
            }

            if (!any || !all)
            {
                break;
            }

            head++;
        }

        while (head > 0 && cells.Any(entry => entry.Row < head && entry.Row + entry.Cell.RowSpan > head))
        {
            head--;
        }

        // Header cells a written cell names in its Headers attribute (§14.8.5.7, Table 384) get an id.
        var written = new HashSet<LayoutTableCell>(cells.Select(static entry => entry.Cell), ReferenceEqualityComparer.Instance);
        foreach ((LayoutTableCell cell, _, _) in cells)
        {
            foreach (LayoutTableCell header in cell.Headers)
            {
                if (written.Contains(header) && !_headerIds.ContainsKey(header))
                {
                    _headerIds.Add(header, string.Create(CultureInfo.InvariantCulture, $"h{++_headerCount}"));
                }
            }
        }

        Open("table", table, flow: true);
        if (captions.Count > 0)
        {
            Open("caption", captions[0], flow: false);
            for (int index = 0; index < captions.Count; index++)
            {
                if (index > 0)
                {
                    Raw("<br>");
                }

                InlineContent(captions[index], skipLabels: false);
            }

            Close("caption", newLine: false);
        }

        int cursor = 0;
        for (int row = 0; row < rows; row++)
        {
            if (row == 0 && head > 0)
            {
                Open("thead", table, flow: false);
            }
            else if (row == head)
            {
                Open("tbody", table, flow: false);
            }

            Open("tr", table, flow: false);
            while (cursor < cells.Count && cells[cursor].Row < row)
            {
                cursor++;
            }

            for (; cursor < cells.Count && cells[cursor].Row == row; cursor++)
            {
                LayoutTableCell cell = cells[cursor].Cell;
                string tag = cell.IsHeader ? "th" : "td";
                var attributes = new List<(string, string)>();
                if (_headerIds.TryGetValue(cell, out string? id))
                {
                    attributes.Add(("id", id));
                }

                if (cell.IsHeader)
                {
                    attributes.Add(("scope", row < head ? "col" : "row"));
                }

                if (cell.RowSpan > 1 && Math.Min(cell.RowSpan, rows - row) > 1)
                {
                    attributes.Add(("rowspan", Math.Min(cell.RowSpan, rows - row).ToString(CultureInfo.InvariantCulture)));
                }

                if (cell.ColumnSpan > 1)
                {
                    attributes.Add(("colspan", cell.ColumnSpan.ToString(CultureInfo.InvariantCulture)));
                }

                string headers = string.Join(' ', cell.Headers.Where(header => _headerIds.ContainsKey(header) && !ReferenceEquals(header, cell)).Select(header => _headerIds[header]).Distinct(StringComparer.Ordinal));
                if (headers.Length > 0)
                {
                    attributes.Add(("headers", headers));
                }

                Open(tag, cell, flow: false, attributes, newLine: false);
                InlineContent(cell, skipLabels: false);
                Raw("</");
                Raw(tag);
                Raw(">");
                _languages.Pop();
            }

            Raw("</tr>");
            _languages.Pop();
            if (row == head - 1)
            {
                Close("thead");
            }
        }

        Close("tbody");
        Close("table");
    }

    /// <summary>
    /// Opens an element for a node: its <c>lang</c> when the node's language differs from the enclosing element's, and, for an
    /// element in flow content, the page anchor and the <c>id</c> of a link target that are due.
    /// </summary>
    private void Open(string tag, LayoutNode node, bool flow, List<(string Name, string Value)>? attributes = null, bool newLine = true, int? page = null)
    {
        if (flow)
        {
            StartBlock(page ?? FirstPage(node));
        }

        if (newLine)
        {
            Line();
        }

        Raw("<");
        Raw(tag);
        if (flow && _pendingIds.Count > 0)
        {
            Attribute("id", _pendingIds[^1]);
            _pendingIds.Clear();
        }

        foreach ((string name, string value) in attributes ?? [])
        {
            Attribute(name, value);
        }

        string? language = node.Language;
        if (!string.Equals(language, _languages.Peek(), StringComparison.Ordinal))
        {
            Attribute("lang", language ?? string.Empty);
        }

        _languages.Push(language);
        Raw(">");
    }

    private void Close(string tag, bool newLine = true)
    {
        if (newLine)
        {
            Line();
        }

        Raw("</");
        Raw(tag);
        Raw(">");
        _languages.Pop();
    }

    /// <summary>Before a block in flow content: the page's anchor when it is the first block of its page, and ids due before this one.</summary>
    private void StartBlock(int page)
    {
        if (_options.PageAnchors && page >= 0 && _anchoredPages.Add(page))
        {
            Line();
            Raw(string.Create(CultureInfo.InvariantCulture, $"<span id=\"page-{page + 1}\"></span>"));
        }

        // Only the last id goes on the element; any before it (a target that wrote nothing) stand just before it.
        for (int index = 0; index < _pendingIds.Count - 1; index++)
        {
            Line();
            Raw("<span");
            Attribute("id", _pendingIds[index]);
            Raw("></span>");
        }

        if (_pendingIds.Count > 1)
        {
            _pendingIds.RemoveRange(0, _pendingIds.Count - 1);
        }
    }

    private void FlushIds()
    {
        foreach (string id in _pendingIds)
        {
            Line();
            Raw("<span");
            Attribute("id", id);
            Raw("></span>");
        }

        _pendingIds.Clear();
    }

    /// <summary>Starts an element of inline content, opened when its first text arrives; <paramref name="tag"/> <see langword="null"/> writes into the open element.</summary>
    private void BeginInline(string? tag, LayoutNode node)
    {
        _inlineTag = tag;
        _inlineNode = node;
        _inlineStarted = false;
        _atTextStart = true;
        _emphasis = InlineEmphasis.None;
        _link = null;
        _href = null;
        _spanLanguage = null;
        _spanOpen = false;
        _plain = false;
        _inlines.Reset();
    }

    private void StartInline(int page)
    {
        if (_inlineStarted)
        {
            return;
        }

        _inlineStarted = true;
        if (_inlineTag is not null)
        {
            Open(_inlineTag, _inlineNode!, flow: true, page: page >= 0 ? page : FirstPage(_inlineNode!));
        }
    }

    private void EndInline()
    {
        CloseSpan();
        if (_inlineStarted && _inlineTag is not null)
        {
            Raw("</");
            Raw(_inlineTag);
            Raw(">");
            _languages.Pop();
        }

        _inlineTag = null;
        _inlineNode = null;
        _inlineStarted = false;
        _plain = false;
    }

    private void Space(bool space)
    {
        if (space)
        {
            Raw(" ");
        }
    }

    private void OpenSpan(string? language)
    {
        _spanLanguage = language;
        if (language is not null)
        {
            Raw("<span");
            Attribute("lang", language);
            Raw(">");
            _spanOpen = true;
        }
    }

    private void CloseSpan()
    {
        CloseLink();
        if (_spanOpen)
        {
            Raw("</span>");
            _spanOpen = false;
        }

        _spanLanguage = null;
    }

    private void OpenLink(LayoutNode? link, string? href)
    {
        _link = link;
        _href = href;
        if (link is not null && href is not null)
        {
            Raw("<a");
            Attribute("href", href);
            Raw(">");
        }
    }

    private void CloseLink()
    {
        CloseEmphasis();
        if (_link is not null && _href is not null)
        {
            Raw("</a>");
        }

        _link = null;
        _href = null;
    }

    private void OpenEmphasis(InlineEmphasis emphasis)
    {
        if (emphasis == _emphasis)
        {
            return;
        }

        CloseEmphasis();
        _emphasis = emphasis;
        if ((emphasis & InlineEmphasis.Bold) != 0)
        {
            Raw("<strong>");
        }

        if ((emphasis & InlineEmphasis.Italic) != 0)
        {
            Raw("<em>");
        }
    }

    private void CloseEmphasis()
    {
        if ((_emphasis & InlineEmphasis.Italic) != 0)
        {
            Raw("</em>");
        }

        if ((_emphasis & InlineEmphasis.Bold) != 0)
        {
            Raw("</strong>");
        }

        _emphasis = InlineEmphasis.None;
    }

    private void Line()
    {
        if (!_atLineStart)
        {
            _writer.Write('\n');
            _atLineStart = true;
        }
    }

    private void Raw(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        _writer.Write(text);
        _atLineStart = false;
    }

    private void Attribute(string name, string value)
    {
        Raw(" ");
        Raw(name);
        Raw("=\"");
        Escape(value, attribute: true);
        Raw("\"");
    }

    private void Text(ReadOnlySpan<char> text) => Escape(text, attribute: false);

    /// <summary>
    /// Writes text with the characters HTML gives a meaning escaped as character references, controls as spaces, and code points HTML
    /// forbids (noncharacters, unpaired surrogates) as U+FFFD.
    /// </summary>
    private void Escape(ReadOnlySpan<char> text, bool attribute)
    {
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char unit = text[index];
            string? replacement = unit switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' when attribute => "&quot;",
                '\'' when attribute => "&#39;",
                '\n' when !attribute => null,
                _ when char.IsControl(unit) => " ",
                '￾' or '￿' or (>= '﷐' and <= '﷯') => "�",
                _ when char.IsHighSurrogate(unit) && (index + 1 == text.Length || !char.IsLowSurrogate(text[index + 1])) => "�",
                _ when char.IsLowSurrogate(unit) && (index == 0 || !char.IsHighSurrogate(text[index - 1])) => "�",
                _ when char.IsHighSurrogate(unit) && IsNoncharacter(char.ConvertToUtf32(unit, text[index + 1])) => "��",
                _ => null,
            };
            if (replacement is not null)
            {
                _writer.Write(text[start..index]);
                _writer.Write(replacement);
                start = index + 1;
                if (replacement.Length == 2)
                {
                    index++;
                    start++;
                }
            }
        }

        _writer.Write(text[start..]);
        _atLineStart = text.Length == 0 && _atLineStart;
    }

    private static bool IsNoncharacter(int codePoint) => (codePoint & 0xFFFE) == 0xFFFE;
}
