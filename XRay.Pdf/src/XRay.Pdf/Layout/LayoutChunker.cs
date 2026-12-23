using System.Text;

namespace XRay.Pdf.Layout;

/// <summary>
/// Splits a layout tree into chunks for retrieval and language models: whole blocks in reading order, a new chunk at each
/// title or heading of level 1 or 2, an oversized paragraph split at sentences, a table kept whole or split between rows with its header
/// row repeated, and the last sentences of a chunk repeated at the start of the next within one section.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4 (the standard structure types each block stands for) and §14.8.2.5 (logical content order). Reads only the
/// tree. Not thread-safe: one per call of <see cref="LayoutTree.Chunk"/>.
/// </remarks>
internal sealed class LayoutChunker
{
    private const string BlockSeparator = "\n\n";
    private const string LineSeparator = "\n";

    private readonly bool _markdownText;
    private readonly int _max;
    private readonly int _overlap;
    private readonly bool _tablesWhole;
    private readonly MarkdownWriter _markdown;
    private readonly LayoutInlines _inlines = new(emphasis: false);
    private readonly PlainSink _plain = new();
    private readonly List<(int Level, string Text)> _headings = [];
    private readonly List<Unit> _pending = [];
    private readonly Queue<LayoutChunk> _ready = new();

    // The chunk being filled.
    private readonly StringBuilder _text = new();
    private readonly List<LayoutNode> _nodes = [];
    private readonly HashSet<LayoutNode> _nodeSet = new(ReferenceEqualityComparer.Instance);
    private readonly StringBuilder _lastProse = new();
    private string[] _path = [];
    private int _firstPage = -1;
    private int _lastPage = -1;
    private Unit? _lastUnit;
    private bool _fresh;

    private LayoutChunker(ChunkOptions options)
    {
        _markdownText = options.Format == ChunkFormat.Markdown;
        _max = options.MaxCharacters;
        _overlap = Math.Min(options.OverlapCharacters, options.MaxCharacters / 2);
        _tablesWhole = options.KeepTablesWhole;
        var markdown = new MarkdownSaveOptions().WithImages(false).WithPageBreaks(false);
        _markdown = MarkdownWriter.ForFragments(_markdownText ? markdown : markdown.WithInlineEmphasis(false));
    }

    private enum UnitKind
    {
        Heading,
        Prose,
        Table,
    }

    /// <summary>Splits <paramref name="tree"/> into chunks, lazily: a chunk is built only when the caller asks for it.</summary>
    /// <param name="tree">The tree.</param>
    /// <param name="options">The options.</param>
    /// <returns>The chunks, in reading order.</returns>
    public static IEnumerable<LayoutChunk> Chunk(LayoutTree tree, ChunkOptions options)
    {
        var chunker = new LayoutChunker(options);
        foreach (Unit unit in chunker.Units(tree.Root))
        {
            chunker.Add(unit);
            while (chunker._ready.TryDequeue(out LayoutChunk? chunk))
            {
                yield return chunk;
            }
        }

        chunker.Finish();
        while (chunker._ready.TryDequeue(out LayoutChunk? chunk))
        {
            yield return chunk;
        }
    }

    /// <summary>Splits text into sentences: after a full stop, question or exclamation mark (and any closing quotes or brackets) followed by white space, or a line feed.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The sentences, trimmed, none empty.</returns>
    internal static List<string> Sentences(string text)
    {
        var sentences = new List<string>();
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char unit = text[index];
            int end;
            if (unit == '\n')
            {
                end = index + 1;
            }
            else if (unit is '.' or '!' or '?' or '…' or '。' or '！' or '？')
            {
                end = index + 1;
                while (end < text.Length && text[end] is '"' or '\'' or ')' or ']' or '”' or '’' or '」')
                {
                    end++;
                }

                bool ideographic = unit is '。' or '！' or '？';
                if (!ideographic)
                {
                    if (end < text.Length && !char.IsWhiteSpace(text[end]))
                    {
                        continue;
                    }

                    // "e.g. the", "p. 4": a full stop before a lower-case word or a number ends no sentence.
                    int next = end;
                    while (next < text.Length && char.IsWhiteSpace(text[next]) && text[next] != '\n')
                    {
                        next++;
                    }

                    if (unit == '.' && next < text.Length && (char.IsLower(text[next]) || char.IsDigit(text[next])))
                    {
                        continue;
                    }
                }
            }
            else
            {
                continue;
            }

            Add(text.AsSpan(start, end - start));
            start = end;
            index = end - 1;
        }

        Add(text.AsSpan(start));
        return sentences;

        void Add(ReadOnlySpan<char> sentence)
        {
            sentence = sentence.Trim();
            if (!sentence.IsEmpty)
            {
                sentences.Add(sentence.ToString());
            }
        }
    }

    /// <summary>Splits a sentence longer than <paramref name="budget"/> at white space, and a word longer than it anywhere but inside a surrogate pair.</summary>
    /// <param name="sentence">The sentence.</param>
    /// <param name="budget">The most UTF-16 units of a piece, at least 1.</param>
    /// <returns>The pieces.</returns>
    internal static IEnumerable<string> Pieces(string sentence, int budget)
    {
        int start = 0;
        while (sentence.Length - start > budget)
        {
            int end = sentence.LastIndexOf(' ', start + budget, budget);
            if (end <= start)
            {
                end = start + budget;
                if (char.IsLowSurrogate(sentence[end]) && end - 1 > start)
                {
                    end--;
                }
            }

            string piece = sentence[start..end].Trim();
            if (piece.Length > 0)
            {
                yield return piece;
            }

            start = end;
            while (start < sentence.Length && sentence[start] == ' ')
            {
                start++;
            }
        }

        if (start < sentence.Length)
        {
            yield return sentence[start..];
        }
    }

    private static void Widen(ref int first, ref int last, LayoutNode node)
    {
        foreach (LayoutExtent extent in node.Extents)
        {
            Widen(ref first, ref last, extent.Page.PageIndex);
        }
    }

    private static void Widen(ref int first, ref int last, int page)
    {
        first = first < 0 ? page : Math.Min(first, page);
        last = Math.Max(last, page);
    }

    // ---- Units: the blocks of the tree in reading order. ----

    private IEnumerable<Unit> Units(LayoutNode node)
    {
        switch (node)
        {
            case LayoutHeading heading:
                if (HeadingUnit(heading) is { } unit)
                {
                    yield return unit;
                }

                yield break;
            case LayoutList list:
                foreach (Unit item in ListUnits(list))
                {
                    yield return item;
                }

                yield break;
            case LayoutTable table:
                foreach (Unit part in TableUnits(table))
                {
                    yield return part;
                }

                yield break;
        }

        if (node.Kind == LayoutNodeKind.Figure)
        {
            foreach (Unit unit in FigureUnits(node))
            {
                yield return unit;
            }

            yield break;
        }

        // A container: each run of its own text and inline children is a paragraph, each block child a block.
        List<LayoutContentItem> items = LayoutInlines.Items(node);
        int run = -1;
        for (int index = 0; index < items.Count; index++)
        {
            LayoutNode? child = items[index].Child;
            if (child is null || LayoutInlines.IsInline(child) || child.Kind == LayoutNodeKind.Label)
            {
                if (run < 0)
                {
                    run = index;
                }

                continue;
            }

            if (run >= 0)
            {
                foreach (Unit unit in ParagraphUnits(node, items, run, index))
                {
                    yield return unit;
                }

                run = -1;
            }

            foreach (Unit unit in Units(child))
            {
                yield return unit;
            }
        }

        if (run >= 0)
        {
            foreach (Unit unit in ParagraphUnits(node, items, run, items.Count))
            {
                yield return unit;
            }
        }
    }

    private Unit? HeadingUnit(LayoutHeading heading)
    {
        string plain = MarkdownWriter.Collapse(heading.Text);
        if (plain.Length == 0)
        {
            return null;
        }

        string text = _markdownText ? _markdown.HeadingFragment(heading).Trim() : plain;
        _markdown.FragmentNotes.Clear();
        int first = -1;
        int last = -1;
        Widen(ref first, ref last, heading);
        return new Unit(UnitKind.Heading, text, [heading], first, last) { Level = heading.Level, HeadingText = plain };
    }

    private IEnumerable<Unit> ParagraphUnits(LayoutNode node, List<LayoutContentItem> items, int start, int end)
    {
        string text;
        List<LayoutNode> notes;
        if (_markdownText)
        {
            text = _markdown.ParagraphFragment(items, start, end).Trim();
            notes = [.. _markdown.FragmentNotes];
            _markdown.FragmentNotes.Clear();
        }
        else
        {
            _plain.Reset();
            _inlines.Reset();
            _inlines.Walk(items, start, end, _plain, language: node.Language);
            text = _plain.Builder.ToString().Trim();
            notes = [.. _plain.Notes];
        }

        if (text.Length > 0)
        {
            int first = -1;
            int last = -1;
            for (int index = start; index < end; index++)
            {
                LayoutContentItem item = items[index];
                if (item.Child is { } child)
                {
                    Widen(ref first, ref last, child);
                }
                else if (item.Page is { } page)
                {
                    Widen(ref first, ref last, page.PageIndex);
                }
            }

            yield return new Unit(UnitKind.Prose, text, [node], first, last) { Paragraph = true };
        }

        foreach (LayoutNode note in notes)
        {
            foreach (Unit unit in Units(note))
            {
                yield return unit;
            }
        }
    }

    private IEnumerable<Unit> ListUnits(LayoutList list)
    {
        bool ordered = MarkdownWriter.IsOrdered(list);
        int number = 0;
        foreach (LayoutNode child in list.Children)
        {
            if (child.Kind != LayoutNodeKind.ListItem)
            {
                foreach (Unit unit in Units(child))
                {
                    yield return unit;
                }

                continue;
            }

            number++;
            string text;
            List<LayoutNode> notes = [];
            if (_markdownText)
            {
                text = _markdown.ListItemFragment(list, ordered, child, number).TrimEnd();
                notes = [.. _markdown.FragmentNotes];
                _markdown.FragmentNotes.Clear();
            }
            else
            {
                text = MarkdownWriter.Collapse(child.Text);
            }

            if (text.Trim().Length > 0)
            {
                int first = -1;
                int last = -1;
                Widen(ref first, ref last, child);
                yield return new Unit(UnitKind.Prose, text, [child], first, last) { List = list };
            }

            foreach (LayoutNode note in notes)
            {
                foreach (Unit unit in Units(note))
                {
                    yield return unit;
                }
            }
        }
    }

    private IEnumerable<Unit> TableUnits(LayoutTable table)
    {
        if (MarkdownWriter.IsTableContinuation(table))
        {
            // Chunked with the part it continues.
            yield break;
        }

        MarkdownTableFragments fragments = _markdown.TableFragments(table);
        List<LayoutNode> notes = [.. _markdown.FragmentNotes];
        _markdown.FragmentNotes.Clear();
        foreach (LayoutNode caption in fragments.CaptionsBefore)
        {
            foreach (Unit unit in Units(caption))
            {
                yield return unit;
            }
        }

        if (fragments.Header.Length > 0)
        {
            int first = -1;
            int last = -1;
            foreach (LayoutTable part in fragments.Parts)
            {
                Widen(ref first, ref last, part);
            }

            string whole = fragments.Rows.Count == 0 ? fragments.Header : fragments.Header + LineSeparator + string.Join(LineSeparator, fragments.Rows);
            yield return new Unit(UnitKind.Table, whole, [.. fragments.Parts], first, last) { Header = fragments.Header, Rows = fragments.Rows };
        }

        foreach (LayoutNode caption in fragments.CaptionsAfter)
        {
            foreach (Unit unit in Units(caption))
            {
                yield return unit;
            }
        }

        foreach (LayoutNode note in notes)
        {
            foreach (Unit unit in Units(note))
            {
                yield return unit;
            }
        }
    }

    private IEnumerable<Unit> FigureUnits(LayoutNode figure)
    {
        string text = _markdownText
            ? _markdown.FigureFragment(figure).Trim()
            : figure.AlternateDescription is { } alternate ? MarkdownWriter.Collapse(alternate) : string.Empty;
        if (text.Length > 0)
        {
            int first = -1;
            int last = -1;
            Widen(ref first, ref last, figure);
            yield return new Unit(UnitKind.Prose, text, [figure], first, last);
        }

        foreach (LayoutNode child in figure.Children)
        {
            if (child.Kind is LayoutNodeKind.Caption or LayoutNodeKind.Figure or LayoutNodeKind.Table or LayoutNodeKind.List)
            {
                foreach (Unit unit in Units(child))
                {
                    yield return unit;
                }
            }
        }
    }

    // ---- Packing: units into chunks. ----

    private void Add(Unit unit)
    {
        switch (unit.Kind)
        {
            case UnitKind.Heading:
                if (unit.Level <= 2)
                {
                    // Headings at this level or below that wait for content head empty sections: they end the chunk too.
                    if (_pending.Exists(heading => heading.Level >= unit.Level))
                    {
                        MakeRoom(0, BlockSeparator, overlap: false);
                        CommitPending();
                    }

                    Break(overlap: false);
                }

                while (_headings.Count > 0 && _headings[^1].Level >= unit.Level)
                {
                    _headings.RemoveAt(_headings.Count - 1);
                }

                _headings.Add((unit.Level, unit.HeadingText!));
                _pending.Add(unit);
                break;
            case UnitKind.Table:
                AddTable(unit);
                break;
            default:
                AddProse(unit);
                break;
        }
    }

    private void Finish()
    {
        if (_pending.Count > 0)
        {
            MakeRoom(0, BlockSeparator, overlap: false);
            CommitPending();
        }

        Emit();
    }

    private void AddProse(Unit unit)
    {
        string separator = Separator(unit);
        if (FitsHere(unit.Text.Length, separator))
        {
            CommitPending();
            Append(separator, unit.Text, unit);
            return;
        }

        // Whole blocks: a block that fits in a chunk of its own starts one.
        bool overlap = _pending.Count == 0;
        if (FitsFresh(unit.Text.Length, separator, overlap) || (overlap && FitsFresh(unit.Text.Length, separator, overlap: false)))
        {
            Break(overlap && FitsFresh(unit.Text.Length, separator, overlap: true));
            CommitPending();
            Append(Separator(unit), unit.Text, unit);
            return;
        }

        // Too long for any chunk: at sentences, filling the room left here first.
        MakeRoom(0, separator, overlap: false);
        CommitPending();
        int budget = Math.Max(1, _max - _overlap - BlockSeparator.Length);
        bool started = false;
        foreach (string sentence in Sentences(unit.Text))
        {
            foreach (string piece in Pieces(sentence, budget))
            {
                string join = started ? " " : Separator(unit);
                if (_text.Length > 0 && _text.Length + join.Length + piece.Length > _max)
                {
                    Break(overlap: true);
                    join = ReferenceEquals(_lastUnit, unit) ? " " : Separator(unit);
                }

                Append(join, piece, unit, continuing: started);
                started = true;
            }
        }
    }

    private void AddTable(Unit unit)
    {
        if (FitsHere(unit.Text.Length, BlockSeparator))
        {
            CommitPending();
            Append(BlockSeparator, unit.Text, unit);
            return;
        }

        bool overlap = _pending.Count == 0;
        if (_tablesWhole && (FitsFresh(unit.Text.Length, BlockSeparator, overlap) || FitsFresh(unit.Text.Length, BlockSeparator, overlap: false)))
        {
            Break(overlap && FitsFresh(unit.Text.Length, BlockSeparator, overlap: true));
            CommitPending();
            Append(BlockSeparator, unit.Text, unit);
            return;
        }

        // Between rows, each part starting with the header row.
        List<string> rows = unit.Rows!;
        string first = rows.Count == 0 ? unit.Header! : unit.Header + LineSeparator + rows[0];
        MakeRoom(first.Length, BlockSeparator, overlap: false);
        CommitPending();
        Append(BlockSeparator, first, unit);
        for (int index = 1; index < rows.Count; index++)
        {
            if (_text.Length + LineSeparator.Length + rows[index].Length <= _max)
            {
                Append(LineSeparator, rows[index], unit);
                continue;
            }

            Break(overlap: false);
            Append(BlockSeparator, unit.Header + LineSeparator + rows[index], unit);
        }
    }

    /// <summary>Gets the separator before a unit: a line feed between items of one list, else a blank line.</summary>
    private string Separator(Unit unit) =>
        unit.List is not null && _pending.Count == 0 && _lastUnit?.List is { } list && ReferenceEquals(list, unit.List) ? LineSeparator : BlockSeparator;

    private int PendingLength()
    {
        int length = 0;
        foreach (Unit heading in _pending)
        {
            length += heading.Text.Length + BlockSeparator.Length;
        }

        return length;
    }

    /// <summary>Gets whether the pending headings and <paramref name="length"/> more units fit in the current chunk.</summary>
    private bool FitsHere(int length, string separator)
    {
        int need = _pending.Count > 0 ? PendingLength() + length : separator.Length + length;
        if (_text.Length == 0)
        {
            need -= _pending.Count > 0 ? BlockSeparator.Length : separator.Length;
        }

        return _text.Length + need <= _max;
    }

    /// <summary>Gets whether the pending headings and <paramref name="length"/> more units fit in a new chunk, after the overlap when <paramref name="overlap"/>.</summary>
    private bool FitsFresh(int length, string separator, bool overlap)
    {
        int overlapLength = overlap ? OverlapText().Length : 0;
        int need = PendingLength() + length;
        if (overlapLength > 0)
        {
            need += overlapLength + Math.Max(separator.Length, BlockSeparator.Length);
        }

        return need <= _max;
    }

    /// <summary>Ends the current chunk unless the pending headings and <paramref name="length"/> more units fit in it.</summary>
    private void MakeRoom(int length, string separator, bool overlap)
    {
        if (_text.Length > 0 && !FitsHere(length, separator))
        {
            Break(overlap);
        }
    }

    private void CommitPending()
    {
        foreach (Unit heading in _pending)
        {
            Append(BlockSeparator, heading.Text, heading);
        }

        _pending.Clear();
    }

    private void Append(string separator, string text, Unit unit, bool continuing = false)
    {
        if (_text.Length == 0)
        {
            _path = [.. _headings.Select(static heading => heading.Text)];
        }
        else
        {
            _text.Append(separator);
        }

        _text.Append(text);
        _fresh = true;
        foreach (LayoutNode node in unit.Nodes)
        {
            if (_nodeSet.Add(node))
            {
                _nodes.Add(node);
            }
        }

        if (unit.FirstPage >= 0)
        {
            Widen(ref _firstPage, ref _lastPage, unit.FirstPage);
            Widen(ref _firstPage, ref _lastPage, unit.LastPage);
        }

        if (unit.Kind == UnitKind.Prose)
        {
            if (!continuing || !ReferenceEquals(_lastUnit, unit))
            {
                _lastProse.Clear();
            }
            else if (_lastProse.Length > 0)
            {
                _lastProse.Append(' ');
            }

            _lastProse.Append(text);
        }
        else
        {
            _lastProse.Clear();
        }

        _lastUnit = unit;
    }

    /// <summary>Gets the last whole sentences of the current chunk's last paragraph that fit in the overlap; empty when it does not end with a paragraph.</summary>
    private string OverlapText()
    {
        if (_overlap == 0 || _lastUnit is not { Paragraph: true } || _lastProse.Length == 0)
        {
            return string.Empty;
        }

        List<string> sentences = Sentences(_lastProse.ToString());
        int length = 0;
        int take = 0;
        for (int index = sentences.Count - 1; index >= 0; index--)
        {
            int added = sentences[index].Length + (take > 0 ? 1 : 0);
            if (length + added > _overlap)
            {
                break;
            }

            length += added;
            take++;
        }

        return string.Join(' ', sentences.Skip(sentences.Count - take));
    }

    /// <summary>Ends the current chunk; the next starts with the overlap when <paramref name="overlap"/>.</summary>
    private void Break(bool overlap)
    {
        if (_text.Length == 0)
        {
            return;
        }

        string repeated = overlap ? OverlapText() : string.Empty;
        Unit? last = _lastUnit;
        Emit();
        if (repeated.Length > 0 && last is not null)
        {
            Append(string.Empty, repeated, last);
            _fresh = false;
        }
    }

    private void Emit()
    {
        if (_fresh)
        {
            _ready.Enqueue(new LayoutChunk(_text.ToString(), _path, _firstPage, _lastPage, [.. _nodes]));
        }

        _text.Clear();
        _nodes.Clear();
        _nodeSet.Clear();
        _lastProse.Clear();
        _path = [];
        _firstPage = -1;
        _lastPage = -1;
        _lastUnit = null;
        _fresh = false;
    }

    /// <summary>A block of the tree, written: a heading, a paragraph or other run of text, a list item, a figure's description, a table.</summary>
    private sealed class Unit(UnitKind kind, string text, LayoutNode[] nodes, int firstPage, int lastPage)
    {
        public UnitKind Kind { get; } = kind;

        public string Text { get; } = text;

        public LayoutNode[] Nodes { get; } = nodes;

        public int FirstPage { get; } = firstPage;

        public int LastPage { get; } = lastPage;

        /// <summary>Gets the level of a heading.</summary>
        public int Level { get; init; }

        /// <summary>Gets a heading's text, plain, for heading paths.</summary>
        public string? HeadingText { get; init; }

        /// <summary>Gets a value indicating whether the unit is a paragraph or other run of text, whose sentences a chunk may repeat.</summary>
        public bool Paragraph { get; init; }

        /// <summary>Gets the list of a list item.</summary>
        public LayoutList? List { get; init; }

        /// <summary>Gets a table's first lines.</summary>
        public string? Header { get; init; }

        /// <summary>Gets a table's later rows.</summary>
        public List<string>? Rows { get; init; }
    }

    /// <summary>Receives inline content as plain text: words joined by one space, a figure as its alternate description, notes collected.</summary>
    private sealed class PlainSink : ILayoutInlineSink
    {
        public StringBuilder Builder { get; } = new();

        public List<LayoutNode> Notes { get; } = [];

        public void Reset()
        {
            Builder.Clear();
            Notes.Clear();
        }

        public void Text(ReadOnlySpan<char> text, InlineEmphasis emphasis, LayoutNode? link, string? uri, bool spaceBefore, LayoutPage page, string? language)
        {
            if (text.IsEmpty)
            {
                return;
            }

            if (spaceBefore && Builder.Length > 0)
            {
                Builder.Append(' ');
            }

            foreach (char unit in text)
            {
                Builder.Append(char.IsControl(unit) ? ' ' : unit);
            }
        }

        public void NoteReference(LayoutNode note)
        {
            if (note.Text.Length > 0 && !Notes.Contains(note))
            {
                Notes.Add(note);
            }
        }

        public void Embedded(LayoutNode node)
        {
            if (node.AlternateDescription is { } alternate && !string.IsNullOrWhiteSpace(alternate))
            {
                if (Builder.Length > 0)
                {
                    Builder.Append(' ');
                }

                Builder.Append(MarkdownWriter.Collapse(alternate));
            }
        }

        public void Field(LayoutNode node)
        {
            // A field's value is not page content.
        }
    }
}
