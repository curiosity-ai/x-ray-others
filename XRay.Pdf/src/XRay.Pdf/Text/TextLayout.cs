using XRay.Pdf.Graphics;

namespace XRay.Pdf.Text;

/// <summary>
/// Assembles a sequence of extracted glyphs into words and lines and writes the plain text: words separated by one space, lines by
/// one line feed. Works on any glyph sequence, content order or another order, reusing its buffers; not thread-safe.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.2.6.2 (word breaks), §14.9.4 (no word break between consecutive <c>ActualText</c> sequences), §9.4.4 (glyph
/// positions) and §9.7.4.3 (vertical writing). Each break is decided between two neighbouring glyphs from their text rendering
/// matrices, origins and advances; see <see cref="TextWord"/> and <see cref="TextLine"/> for the rules.
/// <para>
/// §14.8.2.3: a soft hyphen (U+00AD) that ends a line after a letter, with a letter starting the next line, is the visible hyphen of
/// a word divided at the line end. The plain text leaves it out and joins the two parts: the next line follows with no line feed.
/// The words and the glyphs' text keep the soft hyphen, as the page shows it.
/// </para>
/// </remarks>
internal sealed class TextLayout
{
    /// <summary>A gap along the baseline wider than this many ems breaks the word (poppler and pdf.js use about 0.1).</summary>
    internal const double WordGap = 0.1;

    /// <summary>An offset across the baseline larger than this many ems starts a new line.</summary>
    internal const double LineOffset = 0.5;

    /// <summary>A move back along the baseline larger than this many ems starts a new line.</summary>
    internal const double LineBacktrack = 1.0;

    /// <summary>The cosine of the largest angle between two baselines of one line (about 5 degrees).</summary>
    internal const double SameDirection = 0.996;

    private const double Degenerate = 1e-9;

    /// <summary>U+00AD SOFT HYPHEN: the visible hyphen of a word divided at a line end (§14.8.2.3).</summary>
    private const char SoftHyphen = '\u00AD';

    /// <summary>The most words a layout <see cref="Return"/>ed to its thread may hold room for; a larger one is dropped.</summary>
    private const int SharedWordLimit = 1 << 14;

    /// <summary>
    /// The layout <see cref="TextPage"/> assembles with on this thread, so pages assembled one after another grow its
    /// buffers once; <see langword="null"/> while it is rented.
    /// </summary>
    [ThreadStatic]
    private static TextLayout? _shared;

    /// <summary>The flags of glyphs whose text an element's alternate description or expansion replaces, a whole word each (§14.9.3, §14.9.5).</summary>
    private const TextGlyphFlags Substituted = TextGlyphFlags.AlternateDescription | TextGlyphFlags.Expansion;

    private TextWord[] _words = new TextWord[16];
    private TextLine[] _lines = new TextLine[4];
    private char[] _plain = new char[64];
    private int _wordCount;
    private int _lineCount;
    private int _plainLength;

    /// <summary>Where the next line starts in the plain text: after the last line's line feed, or right after it when a soft hyphen joins them.</summary>
    private int _nextLineStart;

    /// <summary>Whether the line being assembled continues a word the line before divided with a soft hyphen (§14.8.2.3).</summary>
    private bool _joined;

    /// <summary>What separates a glyph from the one before it.</summary>
    internal enum Break
    {
        None,
        Word,
        Line,
    }

    private enum Kind
    {
        Text,
        Empty,
        WhiteSpace,
    }

    public ReadOnlySpan<TextWord> Words => _words.AsSpan(0, _wordCount);

    public ReadOnlySpan<TextLine> Lines => _lines.AsSpan(0, _lineCount);

    public ReadOnlySpan<char> PlainText => _plain.AsSpan(0, _plainLength);

    /// <summary>Takes this thread's shared layout, or a new one when it is in use or was dropped; give it back with <see cref="Return"/>.</summary>
    internal static TextLayout Rent()
    {
        TextLayout layout = _shared ?? new TextLayout();
        _shared = null;
        return layout;
    }

    /// <summary>Keeps <paramref name="layout"/> as this thread's shared layout unless its buffers grew past <see cref="SharedWordLimit"/>; it holds no references.</summary>
    internal static void Return(TextLayout layout)
    {
        if (layout._words.Length <= SharedWordLimit && layout._plain.Length <= SharedWordLimit * 16)
        {
            _shared = layout;
        }
    }

    /// <summary>Assembles <paramref name="glyphs"/>, whose text ranges index <paramref name="text"/>.</summary>
    public void Build(ReadOnlySpan<TextGlyph> glyphs, ReadOnlySpan<char> text)
    {
        _wordCount = 0;
        _lineCount = 0;
        _plainLength = 0;
        _nextLineStart = 0;
        _joined = false;
        int wordStart = -1;
        int wordEnd = -1;
        int lineWordStart = -1;
        int anchor = -1;
        Break pending = Break.Line;
        for (int index = 0; index < glyphs.Length; index++)
        {
            ref readonly TextGlyph glyph = ref glyphs[index];
            if (index > 0)
            {
                Break between = Separate(glyphs[index - 1], glyph, glyphs[anchor < 0 ? index - 1 : anchor]);
                if (between > pending)
                {
                    pending = between;
                }
            }

            Kind kind = Classify(glyph, text);
            if (kind == Kind.WhiteSpace)
            {
                if (pending < Break.Word)
                {
                    pending = Break.Word;
                }

                continue;
            }

            if (wordStart >= 0 && pending == Break.None)
            {
                wordEnd = index;
                continue;
            }

            if (kind == Kind.Empty)
            {
                // A glyph standing for no text extends the word it touches, and starts none.
                continue;
            }

            if (wordStart >= 0)
            {
                AddWord(glyphs, text, wordStart, wordEnd, lineWordStart);
            }

            if (pending == Break.Line && lineWordStart >= 0)
            {
                AddLine(glyphs, lineWordStart, DividesWord(text, wordStart, glyph));
                lineWordStart = -1;
            }

            if (lineWordStart < 0)
            {
                lineWordStart = _wordCount;
                anchor = index;
            }

            wordStart = index;
            wordEnd = index;
            pending = Break.None;
        }

        if (wordStart >= 0)
        {
            AddWord(glyphs, text, wordStart, wordEnd, lineWordStart);
            AddLine(glyphs, lineWordStart, joinsNext: false);
        }
    }

    /// <summary>
    /// Whether the last word added, which ends a line, ends in a soft hyphen that divides a word going on with
    /// <paramref name="next"/>, the first glyph of the next line: a letter before the soft hyphen and a letter after the break.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.2.3. A soft hyphen with no letter on both sides is kept: nothing says it divides a word.</remarks>
    private bool DividesWord(ReadOnlySpan<char> text, int wordStart, in TextGlyph next)
    {
        if (wordStart < 0 || _wordCount == 0 || next.TextLength == 0)
        {
            return false;
        }

        TextWord word = _words[_wordCount - 1];
        ReadOnlySpan<char> shown = text.Slice(word.TextStart, word.TextLength);
        return shown.Length >= 2 && shown[^1] == SoftHyphen && IsLetter(shown[^2]) && IsLetter(text[next.TextStart]);
    }

    /// <summary>Whether a UTF-16 unit is a letter or half of a supplementary character (which is taken for one).</summary>
    private static bool IsLetter(char unit) => char.IsLetter(unit) || char.IsSurrogate(unit);

    /// <summary>
    /// Decides what separates <paramref name="next"/> from <paramref name="previous"/>, the glyph before it in the sequence, on a line
    /// whose baseline is <paramref name="anchor"/>'s (the glyph that started the line, so a superscript followed by a subscript
    /// stays on it).
    /// </summary>
    internal static Break Separate(in TextGlyph previous, in TextGlyph next, in TextGlyph anchor)
    {
        bool replaced = (previous.Flags & next.Flags & TextGlyphFlags.ActualText) != 0;
        if (replaced && next.TextLength == 0)
        {
            // The rest of one ActualText sequence: the replacement on its first glyph stands for all of them.
            return Break.None;
        }

        TextGlyphFlags substituted = (previous.Flags | next.Flags) & Substituted;
        if (substituted != 0 && next.TextLength == 0 && (previous.Flags & next.Flags & Substituted) != 0)
        {
            // The rest of one element's Alt or E: the substitution on its first glyph stands for all of them.
            return Break.None;
        }

        Break geometric = Measure(previous, next, anchor);
        if (substituted != 0)
        {
            // §14.9.3 and §14.9.5: an alternate description or expansion is a whole word or phrase, set apart from its neighbours.
            return geometric == Break.None ? Break.Word : geometric;
        }

        // §14.9.4: consecutive ActualText sequences are read as if no word break were present between them.
        return replaced && geometric == Break.Word ? Break.None : geometric;
    }

    internal static Break Measure(in TextGlyph previous, in TextGlyph next, in TextGlyph anchor)
    {
        if (previous.IsVertical != next.IsVertical || anchor.IsVertical != next.IsVertical)
        {
            return Break.Line;
        }

        bool vertical = previous.IsVertical;
        (PathPoint along, double alongSize, double crossSize) = Axes(previous.TextRenderingMatrix, vertical);
        (PathPoint nextAlong, _, double nextCrossSize) = Axes(next.TextRenderingMatrix, vertical);
        (PathPoint anchorAlong, _, double anchorCrossSize) = Axes(anchor.TextRenderingMatrix, vertical);
        if (alongSize <= Degenerate || crossSize <= Degenerate || nextCrossSize <= Degenerate || anchorCrossSize <= Degenerate)
        {
            // No size to measure against: a glyph shown at size 0 or through a singular matrix.
            return previous.Origin == next.Origin ? Break.None : Break.Line;
        }

        if ((along.X * nextAlong.X) + (along.Y * nextAlong.Y) < SameDirection)
        {
            return Break.Line;
        }

        // §14.8.2.5.3: two glyphs of reversed show strings are in reading order, the reverse of the order they are laid out in, so
        // the gap between them runs from the end of the next glyph to the origin of the one before it.
        // A glyph on the left of the one before it, one of them reversed, is a number or a Latin word in a line from right to left.
        bool reversed = (previous.Flags & next.Flags & TextGlyphFlags.Reversed) != 0
            || (((previous.Flags | next.Flags) & TextGlyphFlags.Reversed) != 0
                && ((next.Origin.X - previous.Origin.X) * along.X) + ((next.Origin.Y - previous.Origin.Y) * along.Y) < 0);
        double dx = reversed ? previous.Origin.X - (next.Origin.X + next.Advance.X) : next.Origin.X - (previous.Origin.X + previous.Advance.X);
        double dy = reversed ? previous.Origin.Y - (next.Origin.Y + next.Advance.Y) : next.Origin.Y - (previous.Origin.Y + previous.Advance.Y);
        double gap = (dx * along.X) + (dy * along.Y);

        // How far off the line's baseline the glyph lies, across it.
        double offset = ((next.Origin.Y - anchor.Origin.Y) * anchorAlong.X) - ((next.Origin.X - anchor.Origin.X) * anchorAlong.Y);
        if (Math.Abs(offset) > LineOffset * Math.Max(anchorCrossSize, nextCrossSize) || gap < -LineBacktrack * alongSize)
        {
            return Break.Line;
        }

        return gap > WordGap * alongSize ? Break.Word : Break.None;
    }

    /// <summary>
    /// The unit writing direction in page space (the text space x axis; down the y axis for vertical writing) and the page-space
    /// length of one em along it and across it.
    /// </summary>
    private static (PathPoint Along, double AlongSize, double CrossSize) Axes(Matrix matrix, bool vertical)
    {
        PathPoint x = matrix.TransformVector(1, 0);
        PathPoint y = matrix.TransformVector(0, 1);
        double xLength = Math.Sqrt((x.X * x.X) + (x.Y * x.Y));
        double yLength = Math.Sqrt((y.X * y.X) + (y.Y * y.Y));
        return vertical
            ? (yLength > Degenerate ? new PathPoint(-y.X / yLength, -y.Y / yLength) : default, yLength, xLength)
            : (xLength > Degenerate ? new PathPoint(x.X / xLength, x.Y / xLength) : default, xLength, yLength);
    }

    private static Kind Classify(in TextGlyph glyph, ReadOnlySpan<char> text)
    {
        if (glyph.TextLength == 0)
        {
            return Kind.Empty;
        }

        foreach (char unit in text.Slice(glyph.TextStart, glyph.TextLength))
        {
            if (!char.IsWhiteSpace(unit))
            {
                return Kind.Text;
            }
        }

        return Kind.WhiteSpace;
    }

    private void AddWord(ReadOnlySpan<TextGlyph> glyphs, ReadOnlySpan<char> text, int first, int last, int lineWordStart)
    {
        int textStart = glyphs[first].TextStart;
        int textEnd = glyphs[last].TextStart + glyphs[last].TextLength;
        if (_wordCount == lineWordStart)
        {
            if (_lineCount > 0 && !_joined)
            {
                Append('\n');
            }
        }
        else
        {
            Append(' ');
        }

        Append(text[textStart..textEnd]);
        if (_wordCount == _words.Length)
        {
            Array.Resize(ref _words, _words.Length * 2);
        }

        _words[_wordCount++] = new TextWord
        {
            GlyphStart = first,
            GlyphCount = last - first + 1,
            TextStart = textStart,
            TextLength = textEnd - textStart,
            Quad = Bound(glyphs, first, last),
        };
    }

    /// <summary>
    /// Ends the line that starts at word <paramref name="firstWord"/>. When <paramref name="joinsNext"/>, its last word ends in a
    /// soft hyphen that divides a word (§14.8.2.3): the plain text drops the soft hyphen and the next line follows with no line feed.
    /// </summary>
    private void AddLine(ReadOnlySpan<TextGlyph> glyphs, int firstWord, bool joinsNext)
    {
        TextWord first = _words[firstWord];
        TextWord last = _words[_wordCount - 1];
        int glyphEnd = last.GlyphStart + last.GlyphCount;
        int plainStart = _nextLineStart;
        if (joinsNext)
        {
            _plainLength--;
        }

        _nextLineStart = joinsNext ? _plainLength : _plainLength + 1;
        _joined = joinsNext;
        if (_lineCount == _lines.Length)
        {
            Array.Resize(ref _lines, _lines.Length * 2);
        }

        _lines[_lineCount++] = new TextLine
        {
            GlyphStart = first.GlyphStart,
            GlyphCount = glyphEnd - first.GlyphStart,
            WordStart = firstWord,
            WordCount = _wordCount - firstWord,
            PlainTextStart = plainStart,
            PlainTextLength = _plainLength - plainStart,
            Quad = BoundLine(glyphs, firstWord),
            IsVertical = glyphs[first.GlyphStart].IsVertical,
        };
    }

    private Quad BoundLine(ReadOnlySpan<TextGlyph> glyphs, int firstWord)
    {
        var bounds = new Bounds(glyphs[_words[firstWord].GlyphStart]);
        for (int word = firstWord; word < _wordCount; word++)
        {
            TextWord current = _words[word];
            for (int index = current.GlyphStart; index < current.GlyphStart + current.GlyphCount; index++)
            {
                bounds.Add(glyphs[index].Quad);
            }
        }

        return bounds.ToQuad();
    }

    private static Quad Bound(ReadOnlySpan<TextGlyph> glyphs, int first, int last)
    {
        var bounds = new Bounds(glyphs[first]);
        for (int index = first; index <= last; index++)
        {
            bounds.Add(glyphs[index].Quad);
        }

        return bounds.ToQuad();
    }

    private void Append(char unit)
    {
        if (_plainLength == _plain.Length)
        {
            Array.Resize(ref _plain, _plain.Length * 2);
        }

        _plain[_plainLength++] = unit;
    }

    private void Append(ReadOnlySpan<char> units)
    {
        if (_plain.Length - _plainLength < units.Length)
        {
            Array.Resize(ref _plain, Math.Max(_plain.Length * 2, _plainLength + units.Length));
        }

        units.CopyTo(_plain.AsSpan(_plainLength));
        _plainLength += units.Length;
    }

    /// <summary>The smallest box, in the frame of one glyph's baseline, holding a set of quads.</summary>
    private struct Bounds
    {
        private readonly PathPoint _origin;
        private readonly PathPoint _along;
        private readonly PathPoint _up;
        private double _minAlong;
        private double _maxAlong;
        private double _minUp;
        private double _maxUp;
        private double _minX;
        private double _maxX;
        private double _minY;
        private double _maxY;

        public Bounds(in TextGlyph frame)
        {
            // An orthonormal frame on the baseline: x along the text space x axis, y perpendicular to it on the side text space y points to.
            Matrix matrix = frame.TextRenderingMatrix;
            PathPoint x = Direction(matrix.TransformVector(1, 0));
            PathPoint y = Direction(matrix.TransformVector(0, 1));
            if (x == default)
            {
                x = y == default ? new PathPoint(1, 0) : new PathPoint(y.Y, -y.X);
            }

            _along = x;
            _up = (-_along.Y * y.X) + (_along.X * y.Y) < 0 ? new PathPoint(_along.Y, -_along.X) : new PathPoint(-_along.Y, _along.X);
            _origin = frame.Quad.BottomLeft;
            _minAlong = double.PositiveInfinity;
            _maxAlong = double.NegativeInfinity;
            _minUp = double.PositiveInfinity;
            _maxUp = double.NegativeInfinity;
            _minX = double.PositiveInfinity;
            _maxX = double.NegativeInfinity;
            _minY = double.PositiveInfinity;
            _maxY = double.NegativeInfinity;
        }

        public void Add(Quad quad)
        {
            Add(quad.BottomLeft);
            Add(quad.BottomRight);
            Add(quad.TopRight);
            Add(quad.TopLeft);
        }

        /// <summary>
        /// The box in the baseline frame; should its corners not be finite (glyph quads that lie more than the largest number apart,
        /// so a distance between them overflows), the box along the page axes, whose corners are the quads' own coordinates.
        /// </summary>
        public readonly Quad ToQuad()
        {
            var quad = new Quad(At(_minAlong, _minUp), At(_maxAlong, _minUp), At(_maxAlong, _maxUp), At(_minAlong, _maxUp));
            return Finite(quad.BottomLeft) && Finite(quad.BottomRight) && Finite(quad.TopRight) && Finite(quad.TopLeft)
                ? quad
                : new Quad(new PathPoint(_minX, _minY), new PathPoint(_maxX, _minY), new PathPoint(_maxX, _maxY), new PathPoint(_minX, _maxY));
        }

        /// <summary>
        /// The unit vector along <paramref name="vector"/>, or <see langword="default"/> for one too short to have a direction; scaled
        /// by its largest component first, so a vector whose squared length overflows (a matrix near the largest number) keeps its
        /// direction.
        /// </summary>
        private static PathPoint Direction(PathPoint vector)
        {
            double scale = Math.Max(Math.Abs(vector.X), Math.Abs(vector.Y));
            if (!(scale > Degenerate) || !double.IsFinite(scale))
            {
                return default;
            }

            double x = vector.X / scale;
            double y = vector.Y / scale;
            double length = Math.Sqrt((x * x) + (y * y));
            return new PathPoint(x / length, y / length);
        }

        private static bool Finite(PathPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);

        private void Add(PathPoint point)
        {
            double dx = point.X - _origin.X;
            double dy = point.Y - _origin.Y;
            double along = (dx * _along.X) + (dy * _along.Y);
            double up = (dx * _up.X) + (dy * _up.Y);
            _minAlong = Math.Min(_minAlong, along);
            _maxAlong = Math.Max(_maxAlong, along);
            _minUp = Math.Min(_minUp, up);
            _maxUp = Math.Max(_maxUp, up);
            _minX = Math.Min(_minX, point.X);
            _maxX = Math.Max(_maxX, point.X);
            _minY = Math.Min(_minY, point.Y);
            _maxY = Math.Max(_maxY, point.Y);
        }

        private readonly PathPoint At(double along, double up) =>
            new(_origin.X + (along * _along.X) + (up * _up.X), _origin.Y + (along * _along.Y) + (up * _up.Y));
    }
}
