using System.Text;
using System.Text.RegularExpressions;
using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Layout;

namespace XRay.Pdf.Text;

/// <summary>
/// Runs an <see cref="ExtractionTemplate"/> over a document. Each page is extracted at most once per call and its text,
/// word boxes and label matches are kept for the call only, never on the document, so concurrent calls on an unmutated document are
/// safe.
/// </summary>
/// <remarks>ISO 32000-2 §9.10, §14.8.2.5, §7.7.3.3 (<c>Rotate</c>: geometry is compared as the page is displayed) and §14.8.4.8.3.</remarks>
internal sealed class DataExtractor
{
    /// <summary>A gap between two words of a value wider than this many of the label's average character widths ends the value.</summary>
    private const double GapInCharacters = 3;

    private readonly PdfDocument _document;
    private readonly ExtractionTemplate _template;
    private readonly CancellationToken _cancellationToken;
    private readonly TextExtractionOptions _options;
    private readonly LabelRule[] _labels;
    private readonly PageData?[] _pages;

    private DataExtractor(PdfDocument document, ExtractionTemplate template, CancellationToken cancellationToken)
    {
        _document = document;
        _template = template;
        _cancellationToken = cancellationToken;
        _options = new TextExtractionOptions().WithContentOptions(new ContentOptions().WithCancellation(cancellationToken));
        _labels = [.. template.Rules.OfType<LabelRule>()];
        _pages = new PageData?[document.Pages.Count];
    }

    /// <summary>Runs <paramref name="template"/> over <paramref name="document"/>.</summary>
    public static ExtractionResult Run(PdfDocument document, ExtractionTemplate template, CancellationToken cancellationToken) =>
        new DataExtractor(document, template, cancellationToken).Run();

    private ExtractionResult Run()
    {
        var fields = new List<ExtractedField>();
        var tables = new List<ExtractedTable>();
        LayoutTree? layout = null;
        int labelIndex = 0;
        foreach (ExtractionRule rule in _template.Rules)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (rule)
            {
                case LabelRule label:
                    AddFields(fields, label.Name, FindLabelValues(label, labelIndex++));
                    break;
                case RegionRule region:
                    AddFields(fields, region.Name, FindRegionValues(region));
                    break;
                case TableRule table:
                    layout ??= _document.ExtractLayout(new LayoutOptions().WithContentOptions(new ContentOptions().WithCancellation(_cancellationToken)));
                    FindTables(layout, table, tables);
                    break;
            }
        }

        return new ExtractionResult(fields, tables);
    }

    /// <summary>Adds a rule's candidates, each with confidence 1/n, or one empty field when it has none.</summary>
    private static void AddFields(List<ExtractedField> fields, string name, List<Candidate> candidates)
    {
        if (candidates.Count == 0)
        {
            fields.Add(new ExtractedField(name, null, -1, null, 0));
            return;
        }

        double confidence = 1.0 / candidates.Count;
        foreach (Candidate candidate in candidates)
        {
            fields.Add(new ExtractedField(name, candidate.Value, candidate.PageIndex, candidate.Bounds, confidence));
        }
    }

    // ---- Label rules ------------------------------------------------------------------------------------------------------------

    private List<Candidate> FindLabelValues(LabelRule rule, int labelIndex)
    {
        var candidates = new List<Candidate>();
        for (int index = 0; index < _pages.Length; index++)
        {
            PageData page = Page(index);
            foreach (TextMatch match in page.LabelMatches[labelIndex])
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (FindLabelValue(page, match, rule) is { } candidate)
                {
                    candidates.Add(candidate);
                }
            }
        }

        return candidates;
    }

    /// <summary>The value one match of a label leads to, or <see langword="null"/>.</summary>
    private static Candidate? FindLabelValue(PageData page, TextMatch match, LabelRule rule)
    {
        LabelGeometry label = LabelGeometry.Of(page, match);
        if (rule.Direction is ValueDirection.Right or ValueDirection.RightOrBelow)
        {
            foreach (List<Piece> run in RightRuns(page, label, rule))
            {
                if (Accept(page, run, rule.ValuePattern) is { } candidate)
                {
                    return candidate;
                }
            }
        }

        if (rule.Direction is ValueDirection.Below or ValueDirection.RightOrBelow)
        {
            foreach (List<Piece> run in BelowRuns(page, label, rule))
            {
                if (Accept(page, run, rule.ValuePattern) is { } candidate)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The values to the right of a label: the run of words up to a wide gap or another label and, when a pattern will filter them,
    /// then every word on the line up to another label (a pattern may need to reach past a gap).
    /// </summary>
    private static IEnumerable<List<Piece>> RightRuns(PageData page, LabelGeometry label, LabelRule rule)
    {
        var line = new List<(int Word, Piece Piece)>();
        for (int word = 0; word < page.Words.Length; word++)
        {
            Piece piece = page.Words[word];
            if (word >= label.FirstWord && word <= label.LastWord)
            {
                continue;
            }

            if (Math.Abs(piece.Baseline - label.Baseline) <= label.Tolerance
                && piece.Left >= label.Right - (label.CharacterWidth / 2)
                && piece.Left - label.Right <= rule.MaxDistance)
            {
                line.Add((word, piece));
            }
        }

        line.Sort(static (a, b) => a.Piece.Left.CompareTo(b.Piece.Left));
        var run = new List<Piece>();
        var whole = new List<Piece>();
        if (label.Remainder is { } remainder)
        {
            run.Add(remainder);
            whole.Add(remainder);
        }

        double previous = run.Count > 0 ? run[^1].Right : label.Right;
        bool open = true;
        foreach ((int word, Piece piece) in line)
        {
            if (page.IsLabelWord[word])
            {
                break;
            }

            if (open && run.Count > 0 && piece.Left - previous > GapInCharacters * label.CharacterWidth)
            {
                open = false;
            }

            if (open)
            {
                run.Add(piece);
                previous = Math.Max(previous, piece.Right);
            }

            whole.Add(piece);
        }

        if (run.Count > 0)
        {
            yield return run;
        }

        if (rule.ValuePattern is not null && whole.Count > run.Count)
        {
            yield return whole;
        }
    }

    /// <summary>The runs of words below a label that overlap it horizontally, nearest line first.</summary>
    private static IEnumerable<List<Piece>> BelowRuns(PageData page, LabelGeometry label, LabelRule rule)
    {
        var below = new List<(int Word, Piece Piece)>();
        for (int word = 0; word < page.Words.Length; word++)
        {
            Piece piece = page.Words[word];
            double drop = piece.Baseline - label.Baseline;
            if ((word < label.FirstWord || word > label.LastWord) && drop > label.Tolerance && drop <= rule.MaxDistance)
            {
                below.Add((word, piece));
            }
        }

        below.Sort(static (a, b) => a.Piece.Baseline != b.Piece.Baseline ? a.Piece.Baseline.CompareTo(b.Piece.Baseline) : a.Piece.Left.CompareTo(b.Piece.Left));
        int start = 0;
        while (start < below.Count)
        {
            // One line: the words whose baseline is within half a height of the line's first.
            Piece first = below[start].Piece;
            double tolerance = Math.Max(label.Tolerance, (first.Bottom - first.Top) / 2);
            int end = start + 1;
            while (end < below.Count && below[end].Piece.Baseline - first.Baseline <= tolerance)
            {
                end++;
            }

            List<(int Word, Piece Piece)> line = below.GetRange(start, end - start);
            line.Sort(static (a, b) => a.Piece.Left.CompareTo(b.Piece.Left));
            start = end;

            var run = new List<Piece>();
            foreach ((int word, Piece piece) in line)
            {
                bool split = page.IsLabelWord[word] || (run.Count > 0 && piece.Left - run[^1].Right > GapInCharacters * label.CharacterWidth);
                if (split && run.Count > 0)
                {
                    if (Overlaps(run, label))
                    {
                        yield return run;
                    }

                    run = [];
                }

                if (!page.IsLabelWord[word])
                {
                    run.Add(piece);
                }
            }

            if (run.Count > 0 && Overlaps(run, label))
            {
                yield return run;
            }
        }
    }

    private static bool Overlaps(List<Piece> run, LabelGeometry label) => run[0].Left < label.Right && run[^1].Right > label.Left;

    /// <summary>A run of words as a value: all of it, or the part <paramref name="pattern"/> matches; <see langword="null"/> when the pattern does not match.</summary>
    private static Candidate? Accept(PageData page, List<Piece> run, Regex? pattern)
    {
        var text = new StringBuilder();
        var starts = new int[run.Count];
        for (int index = 0; index < run.Count; index++)
        {
            if (index > 0)
            {
                text.Append(' ');
            }

            starts[index] = text.Length;
            text.Append(run[index].Text);
        }

        string value = text.ToString();
        int from = 0, to = value.Length;
        if (pattern is not null)
        {
            Match match = pattern.Match(value);
            if (!match.Success || match.Length == 0)
            {
                return null;
            }

            from = match.Index;
            to = match.Index + match.Length;
        }

        value = value[from..to].Trim();
        if (value.Length == 0)
        {
            return null;
        }

        PdfRectangle? bounds = null;
        for (int index = 0; index < run.Count; index++)
        {
            if (starts[index] < to && starts[index] + run[index].Text.Length > from)
            {
                bounds = Union(bounds, run[index].User);
            }
        }

        return new Candidate(value, page.Index, ToQuad(bounds!.Value));
    }

    // ---- Region rules -----------------------------------------------------------------------------------------------------------

    private List<Candidate> FindRegionValues(RegionRule rule)
    {
        var candidates = new List<Candidate>();
        if (rule.AnchorQuery is null)
        {
            if (rule.PageIndex < _pages.Length && Collect(Page(rule.PageIndex), rule.Region, -1, -1) is { } candidate)
            {
                candidates.Add(candidate);
            }

            return candidates;
        }

        for (int index = 0; index < _pages.Length; index++)
        {
            PageData page = Page(index);
            foreach (TextMatch match in FindLiteral(page.Text, rule.AnchorQuery, index))
            {
                _cancellationToken.ThrowIfCancellationRequested();

                // The anchor's top-left corner as the page is displayed, back in user space.
                double left = double.PositiveInfinity, top = double.PositiveInfinity;
                foreach (Quad quad in match.Quads)
                {
                    Box box = page.Display.Map(quad);
                    left = Math.Min(left, box.Left);
                    top = Math.Min(top, box.Top);
                }

                PathPoint origin = page.Display.ToUser(new PathPoint(left, top));
                PdfRectangle region = new(
                    rule.Region.Left + origin.X, rule.Region.Bottom + origin.Y, rule.Region.Right + origin.X, rule.Region.Top + origin.Y);
                (int firstWord, int lastWord) = page.WordsOf(match);
                if (Collect(page, region, firstWord, lastWord) is { } candidate)
                {
                    candidates.Add(candidate);
                }
            }
        }

        return candidates;
    }

    /// <summary>The words whose center lies in <paramref name="region"/>, the words from <paramref name="skipFirst"/> to <paramref name="skipLast"/> left out.</summary>
    private static Candidate? Collect(PageData page, PdfRectangle region, int skipFirst, int skipLast)
    {
        var text = new StringBuilder();
        PdfRectangle? bounds = null;
        int line = -1;
        for (int word = 0; word < page.Words.Length; word++)
        {
            Piece piece = page.Words[word];
            double x = (piece.User.Left + piece.User.Right) / 2, y = (piece.User.Bottom + piece.User.Top) / 2;
            if ((word >= skipFirst && word <= skipLast) || x < region.Left || x > region.Right || y < region.Bottom || y > region.Top)
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.Append(piece.Line == line ? ' ' : '\n');
            }

            text.Append(piece.Text);
            line = piece.Line;
            bounds = Union(bounds, piece.User);
        }

        string value = text.ToString().Trim();
        return value.Length == 0 ? null : new Candidate(value, page.Index, ToQuad(bounds!.Value));
    }

    // ---- Table rules ------------------------------------------------------------------------------------------------------------

    private static void FindTables(LayoutTree layout, TableRule rule, List<ExtractedTable> tables)
    {
        string[] headers = [.. rule.Headers.Select(Normalize)];
        foreach (LayoutTable table in layout.Tables)
        {
            if (table.PreviousPart is not null)
            {
                // Part of a table that starts on an earlier page: its grid is the first part's.
                continue;
            }

            IReadOnlyList<IReadOnlyList<string>> grid = table.ToGrid();
            for (int row = 0; row < grid.Count; row++)
            {
                if (MatchHeaders(grid[row], headers) is not { } columns)
                {
                    continue;
                }

                var rows = new List<IReadOnlyList<string>>(grid.Count - row);
                for (int index = row; index < grid.Count; index++)
                {
                    IReadOnlyList<string> cells = grid[index];
                    rows.Add([.. columns.Select(column => column < cells.Count ? cells[column] : string.Empty)]);
                }

                tables.Add(new ExtractedTable(rule.Name, rows));
                break;
            }
        }
    }

    /// <summary>The column of each header in <paramref name="row"/>, or <see langword="null"/> when one is missing.</summary>
    private static int[]? MatchHeaders(IReadOnlyList<string> row, string[] headers)
    {
        var columns = new int[headers.Length];
        var used = new bool[row.Count];
        for (int header = 0; header < headers.Length; header++)
        {
            columns[header] = -1;
            for (int column = 0; column < row.Count; column++)
            {
                if (!used[column] && string.Equals(Normalize(row[column]), headers[header], StringComparison.OrdinalIgnoreCase))
                {
                    columns[header] = column;
                    used[column] = true;
                    break;
                }
            }

            if (columns[header] < 0)
            {
                return null;
            }
        }

        return columns;
    }

    /// <summary>A header's text with runs of white space folded to one space and the ends trimmed.</summary>
    private static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ---- Pages ------------------------------------------------------------------------------------------------------------------

    private PageData Page(int index)
    {
        if (_pages[index] is { } known)
        {
            return known;
        }

        PdfPage pdfPage = _document.Pages[index];
        TextPage text = pdfPage.ExtractText(_options);
        var display = new Display(pdfPage.CropBox, pdfPage.Rotation);
        IReadOnlyList<TextGlyph> glyphs = text.Glyphs;
        IReadOnlyList<TextWord> words = text.Words;
        IReadOnlyList<TextLine> lines = text.Lines;
        var wordOfGlyph = new int[glyphs.Count];
        wordOfGlyph.AsSpan().Fill(-1);
        var lineOfWord = new int[words.Count];
        for (int line = 0; line < lines.Count; line++)
        {
            lineOfWord.AsSpan(lines[line].WordStart, lines[line].WordCount).Fill(line);
        }

        var pieces = new Piece[words.Count];
        for (int word = 0; word < words.Count; word++)
        {
            TextWord textWord = words[word];
            wordOfGlyph.AsSpan(textWord.GlyphStart, textWord.GlyphCount).Fill(word);
            PathPoint origin = textWord.GlyphCount > 0 ? glyphs[textWord.GlyphStart].Origin : textWord.Quad.BottomLeft;
            pieces[word] = Piece.Of(display, text.GetWordText(textWord).ToString(), textWord.Quad, origin, lineOfWord[word]);
        }

        var page = new PageData(index, text, display, pieces, wordOfGlyph, new bool[words.Count], new IReadOnlyList<TextMatch>[_labels.Length]);
        for (int label = 0; label < _labels.Length; label++)
        {
            IReadOnlyList<TextMatch> matches = _labels[label].IsLiteral
                ? FindLiteral(text, _labels[label].Query, index)
                : text.Find(_labels[label].Query, index, _cancellationToken);
            page.LabelMatches[label] = matches;
            foreach (TextMatch match in matches)
            {
                (int first, int last) = page.WordsOf(match);
                for (int word = Math.Max(first, 0); word <= last; word++)
                {
                    page.IsLabelWord[word] = true;
                }
            }
        }

        _pages[index] = page;
        return page;
    }

    /// <summary>
    /// A literal's matches, without those inside a longer word: an end of the match that is a letter or digit shall not have one
    /// next to it ("Total" does not match in "Subtotal"), while an end that is punctuation may ("Total:" matches in "Total:12.50").
    /// </summary>
    private List<TextMatch> FindLiteral(TextPage text, TextQuery query, int index)
    {
        string searchable = text.Searchable.Text;
        var matches = new List<TextMatch>();
        foreach (TextMatch match in text.Find(query, index, _cancellationToken))
        {
            int start = match.TextStart, end = match.TextStart + match.Text.Length;
            bool inside = (start > 0 && SearchableText.IsWordCharacter(searchable[start]) && SearchableText.IsWordCharacter(searchable[start - 1]))
                || (end < searchable.Length && SearchableText.IsWordCharacter(searchable[end - 1]) && SearchableText.IsWordCharacter(searchable[end]));
            if (!inside)
            {
                matches.Add(match);
            }
        }

        return matches;
    }

    private static PdfRectangle Union(PdfRectangle? a, PdfRectangle b) => a is not { } r
        ? b
        : new PdfRectangle(Math.Min(r.Left, b.Left), Math.Min(r.Bottom, b.Bottom), Math.Max(r.Right, b.Right), Math.Max(r.Top, b.Top));

    private static Quad ToQuad(PdfRectangle r) => Quad.FromRectangle(Matrix.Identity, r.Left, r.Bottom, r.Right, r.Top);

    /// <summary>A rule's value on a page.</summary>
    private readonly record struct Candidate(string Value, int PageIndex, Quad Bounds);

    /// <summary>A box in display space: x to the right and y down from the displayed page's top-left corner.</summary>
    private readonly record struct Box(double Left, double Top, double Right, double Bottom);

    /// <summary>
    /// A word (or the rest of a word after a label): its text, its box and baseline in display space, its box in user space and its
    /// line in reading order.
    /// </summary>
    private readonly record struct Piece(string Text, double Left, double Top, double Right, double Bottom, double Baseline, PdfRectangle User, int Line)
    {
        public static Piece Of(Display display, string text, Quad quad, PathPoint origin, int line)
        {
            Box box = display.Map(quad);
            return new Piece(text, box.Left, box.Top, box.Right, box.Bottom, display.ToDisplay(origin).Y, quad.Bounds, line);
        }
    }

    /// <summary>
    /// Maps default user space to display space: the crop box turned by the page's rotation, origin at its displayed top-left corner,
    /// y down (ISO 32000-2 §7.7.3.3, Table 31, <c>CropBox</c> and <c>Rotate</c>, which turns the page clockwise).
    /// </summary>
    private readonly record struct Display(PdfRectangle Crop, int Rotation)
    {
        public PathPoint ToDisplay(PathPoint p) => Rotation switch
        {
            90 => new PathPoint(p.Y - Crop.Bottom, p.X - Crop.Left),
            180 => new PathPoint(Crop.Right - p.X, p.Y - Crop.Bottom),
            270 => new PathPoint(Crop.Top - p.Y, Crop.Right - p.X),
            _ => new PathPoint(p.X - Crop.Left, Crop.Top - p.Y),
        };

        public PathPoint ToUser(PathPoint d) => Rotation switch
        {
            90 => new PathPoint(Crop.Left + d.Y, Crop.Bottom + d.X),
            180 => new PathPoint(Crop.Right - d.X, Crop.Bottom + d.Y),
            270 => new PathPoint(Crop.Right - d.Y, Crop.Top - d.X),
            _ => new PathPoint(Crop.Left + d.X, Crop.Top - d.Y),
        };

        public Box Map(Quad quad)
        {
            PathPoint a = ToDisplay(quad.BottomLeft), b = ToDisplay(quad.BottomRight), c = ToDisplay(quad.TopRight), d = ToDisplay(quad.TopLeft);
            return new Box(
                Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)),
                Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)),
                Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)),
                Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)));
        }
    }

    /// <summary>One page's text, word boxes and label matches, kept for one call.</summary>
    private sealed record PageData(
        int Index,
        TextPage Text,
        Display Display,
        Piece[] Words,
        int[] WordOfGlyph,
        bool[] IsLabelWord,
        IReadOnlyList<TextMatch>[] LabelMatches)
    {
        /// <summary>The first and last word a match covers; -1 for a glyph outside any word.</summary>
        public (int First, int Last) WordsOf(TextMatch match)
        {
            int first = -1, last = -1;
            for (int glyph = match.GlyphStart; glyph < match.GlyphStart + match.GlyphCount; glyph++)
            {
                int word = WordOfGlyph[glyph];
                if (word >= 0)
                {
                    first = first < 0 ? word : first;
                    last = word;
                }
            }

            return (first, last);
        }
    }

    /// <summary>Where a label's match is, as the value search needs it.</summary>
    private readonly record struct LabelGeometry(
        double Left, double Right, double Baseline, double Tolerance, double CharacterWidth, int FirstWord, int LastWord, Piece? Remainder)
    {
        public static LabelGeometry Of(PageData page, TextMatch match)
        {
            IReadOnlyList<TextGlyph> glyphs = page.Text.Glyphs;
            double left = double.PositiveInfinity, width = 0;
            Box last = default;
            foreach (Quad quad in match.Quads)
            {
                last = page.Display.Map(quad);
                left = Math.Min(left, last.Left);
                width += last.Right - last.Left;
            }

            int lastGlyph = match.GlyphStart + match.GlyphCount - 1;
            double height = last.Bottom - last.Top;
            double baseline = page.Display.ToDisplay(glyphs[lastGlyph].Origin).Y;
            int characters = match.Text.Count(static c => !char.IsWhiteSpace(c));
            double characterWidth = characters > 0 && width > 0 ? width / characters : height / 2;
            (int firstWord, int lastWord) = page.WordsOf(match);

            // A label that ends inside a word ("Total:12.50"): the rest of the word starts the value.
            Piece? remainder = null;
            if (lastWord >= 0)
            {
                TextWord word = page.Text.Words[lastWord];
                int end = word.GlyphStart + word.GlyphCount;
                if (end > lastGlyph + 1)
                {
                    var text = new StringBuilder();
                    PdfRectangle? bounds = null;
                    Box box = new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
                    for (int glyph = lastGlyph + 1; glyph < end; glyph++)
                    {
                        text.Append(page.Text.GetGlyphText(glyphs[glyph]));
                        bounds = Union(bounds, glyphs[glyph].Quad.Bounds);
                        Box glyphBox = page.Display.Map(glyphs[glyph].Quad);
                        box = new Box(Math.Min(box.Left, glyphBox.Left), Math.Min(box.Top, glyphBox.Top), Math.Max(box.Right, glyphBox.Right), Math.Max(box.Bottom, glyphBox.Bottom));
                    }

                    string rest = text.ToString().Trim();
                    if (rest.Length > 0)
                    {
                        remainder = new Piece(rest, box.Left, box.Top, box.Right, box.Bottom, baseline, bounds!.Value, page.Words[lastWord].Line);
                    }
                }
            }

            return new LabelGeometry(left, last.Right, baseline, Math.Max(height / 2, 0.5), characterWidth, firstWord, lastWord, remainder);
        }
    }
}
