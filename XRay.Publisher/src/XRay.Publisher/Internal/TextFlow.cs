using System.Globalization;
using XRay.Pdf.Graphics;

namespace XRay.Publisher.Internal;

/// <summary>Lays text out in columns and frames: lines, alignment, bullets, tabs, and the space that objects take from it.</summary>
internal sealed class TextFlow(FontSet fonts, double defaultTab, ReadContext context)
{
    /// <summary>The narrowest space beside an object that text is put in.</summary>
    private const double Narrowest = 18;

    /// <summary>An area that is filled with lines from the top down.</summary>
    /// <param name="Owner">A number for the frame it belongs to; areas of one frame are filled together.</param>
    /// <param name="Box">Its place in the space of the frame.</param>
    /// <param name="Obstacles">What text goes around, in the same space.</param>
    /// <param name="VerticalAlignment">0 for the top, 1 for the middle, 2 for the bottom.</param>
    /// <param name="ToPage">Puts the space of the frame on the page.</param>
    public sealed record Area(int Owner, Box Box, IReadOnlyList<(Box Box, WrapSide Side)> Obstacles, int VerticalAlignment, Matrix ToPage);

    /// <summary>What the layout gave: the items of each frame, by the number of the frame, and whether text was left over.</summary>
    public sealed record Result(Dictionary<int, List<DrawItem>> Items, bool HasOverflow);

    /// <summary>
    /// Fills areas with text. A replacement for a missing font is often wider than the original: then text that does not fit is made smaller, down to two thirds; when that is not enough, four fifths.
    /// </summary>
    public Result Layout(IReadOnlyList<Paragraph> paragraphs, IReadOnlyList<Area> areas, bool keepsAll, bool hyphenates)
    {
        Run? fallback = null;
        for (var scale = 1.0; ; scale -= 0.04)
        {
            var run = new Run(fonts, defaultTab, context, areas, scale, keepsAll, hyphenates);
            var fits = run.Fill(paragraphs);
            if (fits || !run.HasSubstitutes)
            {
                return new Result(run.Place(), !fits);
            }

            if (scale > 0.8)
            {
                fallback = run;
            }

            if (scale < 0.7)
            {
                return new Result((fallback ?? run).Place(), true);
            }
        }
    }

    private sealed class Run(FontSet fonts, double defaultTab, ReadContext context, IReadOnlyList<Area> areas, double scale, bool keepsAll, bool hyphenates)
    {
        private readonly List<List<Line>> _lines = [.. areas.Select(static _ => new List<Line>())];
        private readonly Dictionary<CharFormat, Format> _formats = [];
        private int _area;
        private double _y = areas.Count > 0 ? areas[0].Box.Top : 0;

        public bool HasSubstitutes { get; private set; }

        /// <summary>How much of a line may stand below the end of its frame. Publisher allows nothing, but the heights of a replacement are a guess.</summary>
        private double Tolerance => HasSubstitutes ? 0.3 : 0.01;

        /// <summary>Makes the lines. Returns false when some found no room.</summary>
        public bool Fill(IReadOnlyList<Paragraph> paragraphs)
        {
            var fits = true;
            double after = 0;
            for (var i = 0; i < paragraphs.Count; i++)
            {
                context.Token.ThrowIfCancellationRequested();
                if (_area >= areas.Count)
                {
                    // What is left matters only when it can be seen.
                    return fits && !paragraphs.Skip(i).Any(p => p.Runs.Exists(r => r.Text.AsSpan().ContainsAnyExcept(' ', '\t', '\u2028')));
                }

                var paragraph = paragraphs[i];
                if (i == 0 || _y > areas[_area].Box.Top)
                {
                    _y += (after + paragraph.Format.Before) * scale;
                }

                fits &= Fill(paragraph);
                after = paragraph.Format.After;
            }

            if (keepsAll && _lines.Count > 0 && _lines[^1].Count > 0)
            {
                fits &= _lines[^1][^1].Bottom <= areas[^1].Box.Bottom + 1;
            }

            return fits;
        }

        private bool Fill(Paragraph paragraph)
        {
            var format = paragraph.Format;
            var segments = Segments(paragraph, out var isRightToLeft);
            var firstFormat = Get(paragraph.Runs.Count > 0 ? paragraph.Runs[0].Format : new CharFormat());
            var bullet = Bullet(format, firstFormat, isRightToLeft);
            double indentLeft = format.Left * scale, indentRight = format.Right * scale, indentFirst = format.FirstLine * scale;
            var firstOffset = indentFirst;
            if (bullet is not null)
            {
                firstOffset = Math.Max(indentFirst + bullet.Width + (firstFormat.LineSize * 0.15), (format.TextAfterBullet * scale ?? indentLeft) - indentLeft);
            }

            var at = 0;
            var isFirst = true;
            do
            {
                context.Token.ThrowIfCancellationRequested();
                if (_area >= areas.Count)
                {
                    return segments.Skip(at).All(static s => s.IsSkippable || s.IsBreak);
                }

                var area = areas[_area];
                var height = Height(format, at < segments.Count ? segments[at] : null, firstFormat);
                if (!keepsAll && _y + (height * (1 - Tolerance)) > area.Box.Bottom && (_lines[_area].Count > 0 || _y > area.Box.Top))
                {
                    _area++;
                    _y = _area < areas.Count ? areas[_area].Box.Top : 0;
                    continue;
                }

                var spaces = Spaces(area, _y, height, out var next);
                var offset = isFirst ? firstOffset : 0;
                var line = new Line { Y = _y };
                var start = at;
                var forced = false;
                for (var i = 0; i < spaces.Count && !forced && (at < segments.Count || segments.Count == 0); i++)
                {
                    var (left, right) = spaces[i];
                    var isWhole = right - left > area.Box.Width - 0.01;
                    left += isRightToLeft ? indentRight : indentLeft;
                    right -= isRightToLeft ? indentLeft : indentRight;
                    var limit = Math.Max(isWhole ? 1 : 0, right - left - offset);
                    var end = Fit(segments, at, limit, format, offset, isWhole, out forced);
                    if (end == at && segments.Count > 0)
                    {
                        continue;
                    }

                    var isLast = forced || end >= segments.Count;
                    Place(line, segments, at, end, isLast, limit, isRightToLeft ? left : left + offset, format.Align, isRightToLeft, firstFormat);
                    if (offset != 0 || bullet is not null)
                    {
                        if (bullet is not null)
                        {
                            line.Grow(bullet.Format, bullet.Face);
                            line.Texts.Insert(0, (bullet, isRightToLeft ? right - indentFirst - bullet.Width : left + indentFirst));
                            bullet = null;
                        }

                        offset = 0;
                    }

                    line.IsUsed = true;
                    at = end;
                    while (at < segments.Count && segments[at].IsSkippable && !forced)
                    {
                        at++;
                    }

                    if (segments.Count == 0)
                    {
                        break;
                    }
                }

                if (!line.IsUsed)
                {
                    // No word fits beside the objects here: go on below the first of them that ends.
                    at = start;
                    _y = next > _y + 0.01 ? next : area.Box.Bottom + 1;
                    if (_y > area.Box.Bottom)
                    {
                        if (keepsAll)
                        {
                            return false;
                        }

                        _area++;
                        _y = _area < areas.Count ? areas[_area].Box.Top : 0;
                    }

                    continue;
                }

                line.Height = format.LineHeight * scale ?? (line.Ascent + line.Descent) * format.LineFactor;

                // What a line has beyond single spacing lies below it.
                var natural = line.Ascent + line.Descent;
                line.Baseline = _y + (line.Height < natural ? line.Height * line.Ascent / natural : format.LineHeight is null ? line.Ascent : line.Height - line.Descent);
                _lines[_area].Add(line);
                _y += line.Height;
                isFirst = false;
            }
            while (at < segments.Count);

            return true;
        }

        private double Height(ParagraphFormat paragraph, Segment? segment, Format fallback)
        {
            var format = segment?.Format ?? fallback;
            var (ascent, descent) = LineMetrics.Of(format.Source.Font, segment?.Face);
            return paragraph.LineHeight * scale ?? (ascent + descent) * format.LineSize * paragraph.LineFactor;
        }

        /// <summary>The free spaces beside objects for a line.</summary>
        private static List<(double Left, double Right)> Spaces(Area area, double y, double height, out double next)
        {
            next = double.MaxValue;
            var result = new List<(double Left, double Right)> { (area.Box.Left, area.Box.Right) };
            foreach (var (box, side) in area.Obstacles)
            {
                if (box.Top >= y + height - 0.01 || box.Bottom <= y + 0.01 || box.Left >= area.Box.Right || box.Right <= area.Box.Left)
                {
                    continue;
                }

                next = Math.Min(next, box.Bottom);
                var isLeft = side == WrapSide.Larger ? box.Left - area.Box.Left >= area.Box.Right - box.Right : side == WrapSide.Left;
                var isRight = side == WrapSide.Larger ? !isLeft : side == WrapSide.Right;
                var rest = new List<(double, double)>();
                foreach (var (left, right) in result)
                {
                    if (!isRight && Math.Min(right, box.Left) - left >= Narrowest)
                    {
                        rest.Add((left, Math.Min(right, box.Left)));
                    }

                    if (!isLeft && right - Math.Max(left, box.Right) >= Narrowest)
                    {
                        rest.Add((Math.Max(left, box.Right), right));
                    }
                }

                result = rest;
            }

            return result;
        }

        /// <summary>Puts the lines of each frame on the page, moved down as the frame asks.</summary>
        public Dictionary<int, List<DrawItem>> Place()
        {
            var result = new Dictionary<int, List<DrawItem>>();

            // The columns of a frame move together, by the room below the fullest of them.
            var shifts = new Dictionary<int, double>();
            for (var i = 0; i < areas.Count; i++)
            {
                var area = areas[i];
                var shift = 0.0;
                if (area.VerticalAlignment != 0 && area.Obstacles.Count == 0 && _lines[i].Count > 0)
                {
                    var last = _lines[i][^1];
                    var room = area.Box.Bottom - Math.Min(last.Bottom, last.Baseline + last.Descent);
                    shift = area.VerticalAlignment == 1 ? room / 2 : room;
                    shift = keepsAll ? Math.Max(0, shift) : shift;
                }
                else if (_lines[i].Count == 0 && shifts.ContainsKey(area.Owner))
                {
                    continue;
                }

                shifts[area.Owner] = shifts.TryGetValue(area.Owner, out var other) ? Math.Min(shift, other) : shift;
            }

            for (var i = 0; i < areas.Count; i++)
            {
                var area = areas[i];
                if (!result.TryGetValue(area.Owner, out var items))
                {
                    result.Add(area.Owner, items = []);
                }

                var lines = _lines[i];
                if (lines.Count == 0)
                {
                    continue;
                }

                var shift = shifts[area.Owner];
                foreach (var line in lines)
                {
                    foreach (var (text, x) in line.Texts)
                    {
                        Emit(text, x, line.Baseline + shift, area.ToPage, items);
                    }
                }
            }

            return result;
        }

        private static void Emit(Segment segment, double x, double baseline, Matrix toPage, List<DrawItem> output)
        {
            var format = segment.Format;
            var source = format.Source;
            var y = baseline - (format.Rise * format.LineSize);
            var isVisible = segment.Text.AsSpan().ContainsAnyExcept(' ', '\t', '\u00A0');
            if (segment.Face is { } face && isVisible)
            {
                output.Add(new TextItem
                {
                    Text = segment.Text,
                    Face = face,
                    Size = format.Size,
                    Colour = source.Colour,
                    Matrix = new Matrix(1, 0, 0, 1, x, y) * toPage,
                    Width = segment.Width,
                    RightToLeft = (segment.Level & 1) == 1,
                });
            }

            var weight = format.Size * (source.Bold ? 0.09 : 0.06);
            var under = y + (format.Size * 0.12);
            switch (source.Underline)
            {
                case UnderlineKind.None:
                    break;
                case UnderlineKind.Words when !isVisible:
                    break;
                case UnderlineKind.Double:
                    Rule(under - (format.Size * 0.02), weight * 0.7);
                    Rule(under + (format.Size * 0.08), weight * 0.7);
                    break;
                case UnderlineKind.Dotted or UnderlineKind.Dashed or UnderlineKind.Wavy:
                    var path = new PathData();
                    path.MoveTo(x, under);
                    if (source.Underline == UnderlineKind.Wavy)
                    {
                        var step = Math.Max(format.Size * 0.12, segment.Width / 2000);
                        for (var i = 1; i * step <= segment.Width; i++)
                        {
                            path.LineTo(x + (i * step), under + ((i & 1) == 0 ? 0 : format.Size * 0.08));
                        }
                    }
                    else
                    {
                        path.LineTo(x + segment.Width, under);
                    }

                    var thin = weight * 0.8;
                    double[]? dashes = source.Underline switch { UnderlineKind.Dotted => [thin, thin], UnderlineKind.Dashed => [thin * 4, thin * 2], _ => null };
                    if (!path.IsEmpty)
                    {
                        output.Add(new PathItem(path.Transform(toPage), null, new Stroke(source.Colour, thin, Cap.Butt, dashes)));
                    }

                    break;
                default:
                    Rule(under, weight);
                    break;
            }

            if (source.Strike)
            {
                Rule(y - (format.Size * 0.28), weight);
            }

            void Rule(double at, double thickness) =>
                output.Add(new PathItem(PathData.Rectangle(x, at - (thickness / 2), segment.Width, thickness).Transform(toPage), new SolidPaint(source.Colour), null));
        }

        /// <summary>Finds how many segments fit in a space. With <paramref name="cuts"/> a word that is wider than the space is cut.</summary>
        private int Fit(List<Segment> segments, int start, double limit, ParagraphFormat paragraph, double offset, bool cuts, out bool forced)
        {
            double x = 0;
            var at = start;
            forced = false;
            var breakAt = start;
            while (at < segments.Count)
            {
                var segment = segments[at];
                if (segment.IsBreak)
                {
                    forced = true;
                    return at + 1;
                }

                if (segment.IsTab)
                {
                    segment.Width = Math.Max(0, NextTab(x + offset, paragraph) - x - offset);
                }

                if (x + segment.Width > limit + 0.01 && !segment.IsSkippable)
                {
                    if (at == Math.Max(breakAt, start) && hyphenates && !paragraph.KeepsWords && limit - x > Hyphenation.Zone && Divide(segments, at, limit - x))
                    {
                        return at + 1;
                    }

                    if (breakAt > start)
                    {
                        return breakAt;
                    }

                    if (!cuts)
                    {
                        return start;
                    }

                    if (at == start)
                    {
                        Cut(segments, at, limit);
                        return at + 1;
                    }

                    return at;
                }

                x += segment.Width;
                at++;
                if (at < segments.Count && (segment.BreakAfter || segments[at].IsTab))
                {
                    breakAt = at;
                }
            }

            return at;
        }

        /// <summary>Divides a word at the last place where its beginning and a hyphen still fit.</summary>
        private static bool Divide(List<Segment> segments, int index, double limit)
        {
            var segment = segments[index];
            if (segment.Face is null || !segment.Format.Source.IsEnglish)
            {
                return false;
            }

            foreach (var point in Hyphenation.Points(segment.Text).Reverse())
            {
                var start = segment.Text[..point] + "-";
                var width = FontSet.Measure(segment.Face, start, segment.Format.Size);
                if (width <= limit)
                {
                    var rest = segment.Text[point..];
                    segments[index] = segment.With(start, width, true);
                    segments.Insert(index + 1, segment.With(rest, FontSet.Measure(segment.Face, rest, segment.Format.Size), segment.BreakAfter));
                    return true;
                }
            }

            return false;
        }

        private static void Cut(List<Segment> segments, int index, double limit)
        {
            var segment = segments[index];
            if (segment.Face is null || segment.Text.Length < 2)
            {
                return;
            }

            var text = segment.Text;
            var starts = StringInfo.ParseCombiningCharacters(text);
            if (starts.Length < 2)
            {
                return;
            }

            int low = 1, high = starts.Length - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (FontSet.Measure(segment.Face, text[..starts[middle]], segment.Format.Size) <= limit)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            var cut = starts[low];
            segments[index] = segment.With(text[..cut], FontSet.Measure(segment.Face, text[..cut], segment.Format.Size), true);
            segments.Insert(index + 1, segment.With(text[cut..], FontSet.Measure(segment.Face, text[cut..], segment.Format.Size), segment.BreakAfter));
        }

        /// <summary>Orders the segments of a space as they are seen and gives each its place.</summary>
        private static void Place(Line line, List<Segment> segments, int start, int end, bool isLast, double limit, double left, TextAlign align, bool isRightToLeft, Format fallback)
        {
            var visible = end;
            while (visible > start && (segments[visible - 1].IsBreak || segments[visible - 1].IsSkippable))
            {
                visible--;
            }

            var justifies = align == TextAlign.Justify && !isLast;
            var parts = new List<Segment>();
            double width = 0;
            var gaps = 0;
            for (var i = start; i < visible; i++)
            {
                var segment = segments[i];
                width += segment.Width;
                gaps += segment.IsSkippable ? 1 : 0;

                // Spaces join the word before them, so that the text reads well when it is copied.
                if (parts.Count > 0 && parts[^1].Joins(segment) && !(justifies && parts[^1].EndsInSpace && !segment.IsSkippable))
                {
                    parts[^1] = parts[^1].With(parts[^1].Text + segment.Text, parts[^1].Width + segment.Width, segment.BreakAfter);
                }
                else
                {
                    parts.Add(segment);
                }
            }

            for (var i = start; i < end; i++)
            {
                line.Grow(segments[i].Format, segments[i].Face);
            }

            if (line.Ascent == 0)
            {
                line.Grow(fallback, null);
            }

            Reorder(parts);
            var extra = justifies && gaps > 0 ? Math.Max(0, limit - width) / gaps : 0;
            var x = left + align switch
            {
                TextAlign.Centre => (limit - width) / 2,
                TextAlign.Right => limit - width,
                _ => isRightToLeft && extra == 0 ? limit - width : 0,
            };
            foreach (var part in parts)
            {
                line.Texts.Add((part, x));
                x += part.Width + (extra > 0 && part.EndsInSpace ? extra : 0);
            }
        }

        /// <summary>Reverses runs from the highest level down to the lowest odd one (UAX #9, rule L2).</summary>
        private static void Reorder(List<Segment> parts)
        {
            var highest = parts.Count == 0 ? 0 : parts.Max(static p => p.Level);
            for (var level = highest; level > 0; level--)
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    if (parts[i].Level < level)
                    {
                        continue;
                    }

                    var end = i;
                    while (end < parts.Count && parts[end].Level >= level)
                    {
                        end++;
                    }

                    parts.Reverse(i, end - i);
                    i = end;
                }
            }
        }

        private double NextTab(double x, ParagraphFormat paragraph)
        {
            // Tab stops count from the edge of the column, the place on the line from the indent.
            var from = x + (paragraph.Left * scale);
            foreach (var stop in paragraph.Tabs)
            {
                if (stop * scale > from + 0.01)
                {
                    return x + (stop * scale) - from;
                }
            }

            var step = defaultTab * scale;
            return x + ((Math.Floor((from + 0.01) / step) + 1) * step) - from;
        }

        private Segment? Bullet(ParagraphFormat paragraph, Format format, bool isRightToLeft)
        {
            if (paragraph.Bullet is not { } text)
            {
                return null;
            }

            var source = format.Source with
            {
                Font = paragraph.BulletFont ?? format.Source.Font,
                Size = paragraph.BulletSize > 0 ? paragraph.BulletSize : format.Source.Size,
                Italic = false,
                Strike = false,
                Script = 0,
                Underline = UnderlineKind.None,
            };
            foreach (var (part, face) in fonts.Split(TextRules.Symbols(text, source.Font), source.Font, null, null, source.Bold, false))
            {
                var bullet = Get(source);
                return new Segment(part, bullet, face, isRightToLeft ? 1 : 0) { Width = FontSet.Measure(face, part, bullet.Size) };
            }

            return null;
        }

        /// <summary>Cuts a paragraph at every place a line may break, and where the format, the font or the direction changes.</summary>
        private List<Segment> Segments(Paragraph paragraph, out bool isRightToLeft)
        {
            var all = paragraph.Text;
            isRightToLeft = TextRules.IsRightToLeft(all);
            var levels = TextRules.Levels(all, isRightToLeft);
            var result = new List<Segment>();
            var offset = 0;
            foreach (var (text, character) in paragraph.Runs)
            {
                var format = Get(character);
                var start = 0;
                while (start < text.Length)
                {
                    var end = start + 1;
                    if (text[start] is '\t' or '\u2028')
                    {
                        result.Add(new Segment(text[start..end], format, null, isRightToLeft ? 1 : 0) { BreakAfter = true });
                    }
                    else
                    {
                        while (end < text.Length && text[end] is not ('\t' or '\u2028') && levels[offset + end] == levels[offset + start])
                        {
                            end++;
                        }

                        AddText(result, text[start..end], format, levels[offset + start], all, offset + start);
                    }

                    start = end;
                }

                offset += text.Length;
            }

            return result;
        }

        private void AddText(List<Segment> result, string text, Format format, int level, string all, int offset)
        {
            var source = format.Source;
            var at = 0;
            foreach (var (part, face) in fonts.Split(TextRules.Symbols(text, source.Font), source.Font, null, null, source.Bold, source.Italic))
            {
                context.Token.ThrowIfCancellationRequested();
                HasSubstitutes |= face.Substitute is not null && !FontSet.HasSameWidths(face);
                var start = 0;
                for (var i = 1; i <= part.Length; i++)
                {
                    var breaks = TextRules.CanBreak(all, offset + at + i);
                    var isLong = i - start >= 512 && i < part.Length && !char.IsLowSurrogate(part[i]);
                    if (i < part.Length && !breaks && !isLong && (part[i] == ' ') == (part[i - 1] == ' '))
                    {
                        continue;
                    }

                    var piece = part[start..i];
                    result.Add(new Segment(piece, format, face, level) { Width = FontSet.Measure(face, piece, format.Size), BreakAfter = breaks });
                    start = i;
                }

                at += part.Length;
            }
        }

        private Format Get(CharFormat source)
        {
            if (!_formats.TryGetValue(source, out var format))
            {
                var size = Math.Clamp(source.Size, 0.5, 5000) * scale;
                format = new Format(source, source.Script == 0 ? size : size * 0.6, size, source.Script switch { > 0 => 0.35, < 0 => -0.12, _ => 0 });
                _formats.Add(source, format);
            }

            return format;
        }
    }

    /// <summary>A format as it is drawn.</summary>
    /// <param name="Source">The format of the file.</param>
    /// <param name="Size">The size of the characters.</param>
    /// <param name="LineSize">The size that decides the height of the line.</param>
    /// <param name="Rise">How far the baseline is raised, in parts of the line size.</param>
    private sealed record Format(CharFormat Source, double Size, double LineSize, double Rise);

    private sealed class Segment(string text, Format format, Face? face, int level)
    {
        public string Text { get; } = text;

        public Format Format { get; } = format;

        public Face? Face { get; } = face;

        public int Level { get; } = level;

        public double Width { get; set; }

        public bool BreakAfter { get; init; }

        public bool IsTab => Face is null && Text == "\t";

        public bool IsBreak => Face is null && Text == "\u2028";

        /// <summary>Spaces, which vanish at the end of a line.</summary>
        public bool IsSkippable => Face is not null && !Text.AsSpan().ContainsAnyExcept(' ');

        public bool EndsInSpace => Face is not null && Text.EndsWith(' ');

        public bool Joins(Segment next) => Face is not null && next.Face is not null && Face == next.Face && ReferenceEquals(Format, next.Format) && Level == next.Level;

        public Segment With(string newText, double width, bool breakAfter) => new(newText, Format, Face, Level) { Width = width, BreakAfter = breakAfter };
    }

    private sealed class Line
    {
        public List<(Segment Segment, double X)> Texts { get; } = [];

        public double Y { get; init; }

        public double Height { get; set; }

        public double Bottom => Y + Height;

        public double Baseline { get; set; }

        public double Ascent { get; private set; }

        public double Descent { get; private set; }

        public bool IsUsed { get; set; }

        public void Grow(Format format, Face? face)
        {
            var (ascent, descent) = LineMetrics.Of(format.Source.Font, face);
            Ascent = Math.Max(Ascent, ascent * format.LineSize);
            Descent = Math.Max(Descent, descent * format.LineSize);
        }
    }
}
