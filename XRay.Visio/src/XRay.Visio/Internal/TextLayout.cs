using System.Globalization;
using System.Text;
using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>Lays the text of a shape out in its text block: lines, alignment, bullets, tabs and the order of right-to-left text.</summary>
internal sealed class TextLayout(ShapeNode shape, FontSet fonts, double lengthScale, CancellationToken token)
{
    private const double Endless = 1e6;

    private readonly Dictionary<int, CharFormat> _formats = [];

    /// <summary>The colour of a layer that replaces that of the text.</summary>
    public Rgba? ColourOverride { get; init; }

    /// <summary>The text as its characters are shown: without control characters, and without the line feed that ends the last paragraph.</summary>
    public static List<TextPiece> Clean(List<TextPiece> pieces)
    {
        var result = new List<TextPiece>(pieces.Count);
        foreach (var piece in pieces)
        {
            var text = piece.Text;
            if (text.AsSpan().IndexOfAnyInRange('\0', '\u001F') >= 0 || text.AsSpan().IndexOfAnyInRange('\uFFF9', '\uFFFF') >= 0 || HasLoneSurrogate(text))
            {
                var clean = new StringBuilder(text.Length);
                foreach (var rune in text.EnumerateRunes())
                {
                    if (rune.Value is '\v' or '\f')
                    {
                        clean.Append('\u2028');
                    }
                    else if (rune.Value is >= ' ' or '\t' or '\n' && rune.Value is not (>= 0xFFF9 and <= 0xFFFF))
                    {
                        clean.Append(rune.ToString());
                    }
                }

                text = clean.ToString();
            }

            if (text.Length > 0)
            {
                result.Add(piece with { Text = text });
            }
        }

        if (result.Count > 0 && result[^1].Text.EndsWith('\n'))
        {
            result[^1] = result[^1] with { Text = result[^1].Text[..^1] };
            if (result[^1].Text.Length == 0)
            {
                result.RemoveAt(result.Count - 1);
            }
        }

        return result;
    }

    /// <summary>Text as one line without control characters, for a title.</summary>
    public static string TitleOf(string text) => string.Concat(text.EnumerateRunes().Where(static r => r.Value is >= ' ' and not (0x2028 or 0x2029)));

    /// <summary>Draws text into a block of the given size in points; the matrix puts the block's top left corner on the page.</summary>
    public void Layout(List<TextPiece> pieces, double width, double height, Matrix toPage, List<DrawItem> output)
    {
        double left = shape.Number("LeftMargin", 4 / 72.0) * 72, right = shape.Number("RightMargin", 4 / 72.0) * 72;
        double top = shape.Number("TopMargin", 4 / 72.0) * 72, bottom = shape.Number("BottomMargin", 4 / 72.0) * 72;
        (left, right, top, bottom) = (Margin(left), Margin(right), Margin(top), Margin(bottom));
        if (shape.Integer("TextDirection", 0) == 1)
        {
            // Lines run down and follow each other from right to left.
            toPage = new Matrix(0, 1, -1, 0, width, 0) * toPage;
            (width, height) = (height, width);
        }

        var room = width - left - right;
        var lines = new List<Line>();
        var paragraphs = Paragraphs(pieces);
        for (var i = 0; i < paragraphs.Count; i++)
        {
            AddLines(paragraphs[i], room, lines, i == 0, i == paragraphs.Count - 1);
        }

        var total = 0.0;
        foreach (var line in lines)
        {
            total += line.Before + line.Height + line.After;
        }

        var y = shape.Integer("VerticalAlign", 1) switch
        {
            0 => top,
            2 => height - bottom - total,
            _ => top + ((height - top - bottom - total) / 2),
        };

        if (Background() is { } background)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (var line in lines)
            {
                min = Math.Min(min, left + line.X);
                max = Math.Max(max, left + line.X + line.Width);
            }

            if (max > min)
            {
                output.Add(new PathItem(PathData.Rectangle(min - left, y - top, max - min + left + right, total + top + bottom).Transform(toPage), new SolidPaint(background), null));
            }
        }

        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            y += line.Before;
            var baseline = y + (line.Height * line.Ascent / (line.Ascent + line.Descent));
            foreach (var (text, x) in line.Texts)
            {
                Emit(text, left + x, baseline, toPage, output);
            }

            y += line.Height + line.After;
        }

        static double Margin(double value) => Math.Clamp(value, -1e5, 1e5);
    }

    private static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    private Rgba? Background()
    {
        if (shape.Get("TextBkgnd") is not { } cell || cell.Text.Length == 0)
        {
            return null;
        }

        // A number is the index of the colour plus one; 0 and 255 stand for none.
        var colour = cell.Text[0] == '#' ? Rgba.ParseHex(cell.Text) : cell.Number is >= 1 and < 255 ? Rgba.FromIndex((int)cell.Number - 1, shape.Data.Colours) : null;
        var background = colour?.WithTransparency(shape.Number("TextBkgndTrans", 0));
        return background is { A: > 0 } ? background : null;
    }

    private static void Emit(Segment segment, double x, double baseline, Matrix toPage, List<DrawItem> output)
    {
        var format = segment.Format;
        var y = baseline - (format.Rise * format.LineSize);
        var width = segment.Width;
        if (segment.Face is { } face && segment.Text.AsSpan().ContainsAnyExcept(' ', '\t', '\u00A0'))
        {
            output.Add(new TextItem
            {
                Text = segment.Text,
                Face = face,
                Size = format.Size,
                Colour = format.Colour,
                Matrix = new Matrix(1, 0, 0, 1, x, y) * toPage,
                Width = width / format.Stretch,
                LetterSpacing = format.LetterSpacing,
                Stretch = format.Stretch,
                RightToLeft = (segment.Level & 1) == 1,
            });
        }

        var weight = format.Size * (format.Bold ? 0.09 : 0.06);
        if (format.Underline)
        {
            Line(y + (format.Size * 0.12), weight);
        }

        if (format.DoubleUnderline)
        {
            Line(y + (format.Size * 0.1), weight * 0.7);
            Line(y + (format.Size * 0.2), weight * 0.7);
        }

        if (format.Strike)
        {
            Line(y - (format.Size * 0.28), weight);
        }

        if (format.DoubleStrike)
        {
            Line(y - (format.Size * 0.23), weight * 0.7);
            Line(y - (format.Size * 0.33), weight * 0.7);
        }

        if (format.Overline)
        {
            Line(y - (format.Size * 0.85), weight);
        }

        void Line(double at, double thickness) =>
            output.Add(new PathItem(PathData.Rectangle(x, at - (thickness / 2), width, thickness).Transform(toPage), new SolidPaint(format.Colour), null));
    }

    private static List<Paragraph> Paragraphs(List<TextPiece> pieces)
    {
        var result = new List<Paragraph>();
        var current = new Paragraph();
        foreach (var piece in pieces)
        {
            var start = 0;
            while (true)
            {
                var end = piece.Text.IndexOf('\n', start);
                var part = end < 0 ? piece.Text[start..] : piece.Text[start..end];
                if (current.Runs.Count == 0)
                {
                    (current.Row, current.Tabs) = (piece.Paragraph, piece.Tabs);
                }

                if (part.Length > 0 || (current.Runs.Count == 0 && end >= 0))
                {
                    current.Runs.Add((part, piece.Character));
                }

                if (end < 0)
                {
                    break;
                }

                result.Add(current);
                current = new Paragraph();
                start = end + 1;
            }
        }

        if (current.Runs.Count > 0)
        {
            result.Add(current);
        }

        return result;
    }

    private void AddLines(Paragraph paragraph, double room, List<Line> lines, bool first, bool last)
    {
        token.ThrowIfCancellationRequested();
        var row = paragraph.Row;
        double Cell(string name, double fallback = 0) => shape.Get("Paragraph", row, name) is { } cell && !double.IsNaN(cell.Number) ? Math.Clamp(cell.Number, -1e4, 1e4) : fallback;

        double indentLeft = Cell("IndLeft") * 72, indentRight = Cell("IndRight") * 72, indentFirst = Cell("IndFirst") * 72;
        var spacing = Cell("SpLine", -1.2);
        var align = (int)Cell("HorzAlign", 1);
        var rightToLeft = ((int)Cell("Flags") & 1) == 1;
        var available = room - indentLeft - indentRight;
        if (room <= 0.01)
        {
            available = Endless;
        }

        var segments = Segments(paragraph, rightToLeft);
        var firstFormat = Format(paragraph.Runs.Count > 0 ? paragraph.Runs[0].Character : 0);
        var bullet = Bullet((int)Cell("Bullet"), row, firstFormat, rightToLeft);
        var firstOffset = indentFirst;
        if (bullet is not null)
        {
            // The text starts at the indent, or behind the bullet when that is further.
            var after = Cell("TextPosAfterBullet") * 72;
            firstOffset = Math.Max(indentFirst + (after > 0 ? after : Math.Max(18, bullet.Width * 1.2)), after > 0 ? double.MinValue : 0);
        }

        var firstLine = lines.Count;
        var at = 0;
        do
        {
            var isFirst = lines.Count == firstLine;
            var offset = isFirst ? firstOffset : 0;
            var limit = Math.Max(1, available - offset);
            var end = Fill(segments, at, limit, paragraph, offset, out var forced);
            var line = Place(segments, at, end, forced || end >= segments.Count, limit, offset, align, rightToLeft, available, firstFormat);
            line.X += rightToLeft ? indentRight : indentLeft;
            for (var i = 0; i < line.Texts.Count; i++)
            {
                line.Texts[i] = (line.Texts[i].Segment, line.Texts[i].X + (rightToLeft ? indentRight : indentLeft));
            }

            if (isFirst && bullet is not null)
            {
                var x = rightToLeft ? room - indentLeft - indentFirst - bullet.Width : indentLeft + indentFirst;
                line.Texts.Insert(0, (bullet, x));
            }

            line.Height = spacing > 0 ? spacing * 72 : (spacing == 0 ? 1.2 : -spacing) * line.Size;
            if (isFirst && !first)
            {
                line.Before = Math.Max(0, Cell("SpBefore") * 72);
            }

            lines.Add(line);
            at = end;
            while (at < segments.Count && segments[at].IsSkippable && !forced)
            {
                at++;
            }
        }
        while (at < segments.Count);

        if (!last)
        {
            lines[^1].After = Math.Max(0, Cell("SpAfter") * 72);
        }
    }

    /// <summary>Finds how many segments fit on a line, cutting a word that is wider than a whole line.</summary>
    private int Fill(List<Segment> segments, int start, double limit, Paragraph paragraph, double offset, out bool forced)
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
                segment.Width = Math.Max(0, NextTab(segments, at, x + offset, paragraph.Tabs) - x - offset);
            }

            if (x + segment.Width > limit + 0.01 && !segment.IsSkippable)
            {
                if (breakAt > start)
                {
                    return breakAt;
                }

                // Nothing on this line can be broken before here: cut the word where the line ends.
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

    /// <summary>Splits a segment so that its first part fits.</summary>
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
            if (Measure(segment.Face, segment.Format, text[..starts[middle]]) <= limit)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        var cut = starts[low];
        segments[index] = segment.With(text[..cut], Measure(segment.Face, segment.Format, text[..cut]), true);
        segments.Insert(index + 1, segment.With(text[cut..], Measure(segment.Face, segment.Format, text[cut..]), segment.BreakAfter));
    }

    /// <summary>Orders the segments of a line as they are seen and gives each its place.</summary>
    private static Line Place(List<Segment> segments, int start, int end, bool last, double limit, double offset, int align, bool rightToLeft, double available, CharFormat fallback)
    {
        var line = new Line { Size = 0 };
        var visible = end;
        while (visible > start && (segments[visible - 1].IsBreak || (segments[visible - 1].IsSkippable && visible > start)))
        {
            visible--;
        }

        var parts = new List<Segment>();
        double width = 0;
        var gaps = 0;
        var justify = align is 3 or 4 && (!last || align == 4);
        for (var i = start; i < visible; i++)
        {
            var segment = segments[i];
            width += segment.Width;
            gaps += segment.IsSkippable ? 1 : 0;

            // Spaces join the word before them, so that the text reads well when it is copied.
            if (parts.Count > 0 && parts[^1].Joins(segment) && !(justify && parts[^1].EndsInSpace && !segment.IsSkippable))
            {
                parts[^1] = parts[^1].With(parts[^1].Text + segment.Text, parts[^1].Width + segment.Width, segment.BreakAfter);
            }
            else
            {
                parts.Add(segment);
            }
        }

        for (var i = start; i < Math.Max(end, start); i++)
        {
            Grow(line, segments[i].Format, segments[i].Face);
        }

        if (line.Size == 0)
        {
            Grow(line, fallback, null);
        }

        Reorder(parts);
        var extra = justify && gaps > 0 && limit < Endless / 2 ? Math.Max(0, limit - width) / gaps : 0;
        var x = align switch
        {
            1 => limit >= Endless / 2 ? -width / 2 : (limit - width) / 2,
            2 => limit >= Endless / 2 ? -width : limit - width,
            _ => 0,
        };
        if (rightToLeft && extra == 0 && align is 3 or 4)
        {
            x = limit - width;
        }

        x += rightToLeft ? Math.Min(0, available - limit - offset) : offset;
        line.X = x;
        line.Width = width + (extra * gaps);
        foreach (var part in parts)
        {
            line.Texts.Add((part, x));
            x += part.Width + (extra > 0 && part.EndsInSpace ? extra * part.Spaces : 0);
        }

        return line;
    }

    private static void Grow(Line line, CharFormat format, Face? face)
    {
        line.Size = Math.Max(line.Size, format.LineSize);
        line.Ascent = Math.Max(line.Ascent, (face?.Ascent ?? 0.9) * format.LineSize);
        line.Descent = Math.Max(line.Descent, (face?.Descent ?? 0.22) * format.LineSize);
    }

    /// <summary>Reverses runs from the highest level down to the lowest odd one (UAX #9, rule L2).</summary>
    private static void Reorder(List<Segment> parts)
    {
        var highest = 0;
        foreach (var part in parts)
        {
            highest = Math.Max(highest, part.Level);
        }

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

    private double NextTab(List<Segment> segments, int index, double x, int row)
    {
        for (var i = 0; i < 60; i++)
        {
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            var position = shape.Get("Tabs", row, "Position" + suffix);
            if (position is null || double.IsNaN(position.Number))
            {
                break;
            }

            var stop = position.Number * 72;
            if (stop <= x + 0.01)
            {
                continue;
            }

            // The text up to the next tab is centred on the stop, ends at it, or has its decimal point there.
            var align = shape.Get("Tabs", row, "Alignment" + suffix)?.Number ?? 0;
            if (align is not (1 or 2 or 3))
            {
                return stop;
            }

            double width = 0;
            for (var j = index + 1; j < segments.Count && !segments[j].IsTab && !segments[j].IsBreak; j++)
            {
                var text = segments[j].Text;
                var point = align == 3 ? text.AsSpan().IndexOfAny('.', ',') : -1;
                if (point >= 0 && segments[j].Face is { } face)
                {
                    width += point == 0 ? 0 : Measure(face, segments[j].Format, text[..point]);
                    break;
                }

                width += segments[j].Width;
            }

            return Math.Max(x, stop - (align == 1 ? width / 2 : width));
        }

        var step = shape.Number("DefaultTabStop", 0.5) * 72;
        step = step is > 1 and < 1e5 ? step : 36;
        return (Math.Floor((x + 0.01) / step) + 1) * step;
    }

    private static double Measure(Face face, CharFormat format, string text) =>
        text.Length == 0 ? 0 : (FontSet.Measure(face, text, format.Size) + (format.LetterSpacing * text.Length)) * format.Stretch;

    private Segment? Bullet(int kind, int row, CharFormat format, bool rightToLeft)
    {
        if (kind <= 0)
        {
            return null;
        }

        var custom = shape.Get("Paragraph", row, "BulletStr")?.Text;
        var text = !string.IsNullOrWhiteSpace(custom) ? custom : kind switch
        {
            2 => "\u25C6",
            3 => "\u25AA",
            4 => "\u25A1",
            5 => "\u2756",
            6 => "\u27A2",
            7 => "\u2713",
            _ => "\u2022",
        };
        var size = shape.Get("Paragraph", row, "BulletFontSize")?.Number ?? double.NaN;
        var bulletFormat = format with
        {
            Size = size > 0 ? size * 72 : size < 0 ? Math.Min(-size, 10) * format.Size : format.Size,
            Underline = false,
            DoubleUnderline = false,
            Strike = false,
            DoubleStrike = false,
            Overline = false,
            Rise = 0,
        };
        var name = FontName(shape.Get("Paragraph", row, "BulletFont")) ?? format.Font;
        text = Symbols(text, name);
        foreach (var (part, face) in fonts.Split(text, name, null, null, format.Bold, false))
        {
            return new Segment(part, bulletFormat, face, rightToLeft ? 1 : 0) { Width = Measure(face, bulletFormat, part) };
        }

        return null;
    }

    /// <summary>Cuts a paragraph at every place a line may break, and where the format, the font or the direction changes.</summary>
    private List<Segment> Segments(Paragraph paragraph, bool rightToLeft)
    {
        var all = string.Concat(paragraph.Runs.Select(r => r.Text));
        var levels = Levels(all, rightToLeft);
        var result = new List<Segment>();
        var offset = 0;
        foreach (var (text, character) in paragraph.Runs)
        {
            var format = Format(character);
            var start = 0;
            while (start < text.Length)
            {
                var end = start + 1;
                var small = format.SmallCaps && char.IsLower(text[start]);
                if (text[start] is not ('\t' or '\u2028'))
                {
                    while (end < text.Length && text[end] is not ('\t' or '\u2028') && levels[offset + end] == levels[offset + start] && (!format.SmallCaps || char.IsLower(text[end]) == small))
                    {
                        end++;
                    }
                }

                var level = levels[offset + start];
                var part = text[start..end];
                if (part is "\t" or "\u2028")
                {
                    result.Add(new Segment(part, format, null, rightToLeft ? 1 : 0) { BreakAfter = true });
                }
                else
                {
                    part = Case(part, format, all, offset + start);
                    AddText(result, part, small ? format with { Size = format.Size * 0.8 } : format, level, all, offset + start);
                }

                start = end;
            }

            offset += text.Length;
        }

        return result;
    }

    private void AddText(List<Segment> result, string text, CharFormat format, int level, string all, int offset)
    {
        text = Symbols(text, format.Font);
        var at = 0;
        foreach (var (part, face) in fonts.Split(text, format.Font, format.AsianFont, format.ComplexFont, format.Bold, format.Italic))
        {
            token.ThrowIfCancellationRequested();
            var start = 0;
            for (var i = 1; i <= part.Length; i++)
            {
                var breaks = CanBreak(all, offset + at + i);
                var tooLong = i - start >= 512 && i < part.Length && !char.IsLowSurrogate(part[i]);
                if (i < part.Length && !breaks && !tooLong && (part[i] == ' ') == (part[i - 1] == ' '))
                {
                    continue;
                }

                var piece = part[start..i];
                result.Add(new Segment(piece, format, face, level) { Width = Measure(face, format, piece), BreakAfter = breaks });
                start = i;
            }

            at += part.Length;
        }
    }

    /// <summary>Whether a line may end before the character at an index: after a space or a hyphen, and between ideographs.</summary>
    private static bool CanBreak(string text, int index)
    {
        if (index <= 0 || index >= text.Length || char.IsLowSurrogate(text[index]))
        {
            return false;
        }

        char before = text[index - 1], after = text[index];
        if (before == ' ')
        {
            return after != ' ';
        }

        if (after is ' ' or '\u00A0' || before == '\u00A0' || CharUnicodeInfo.GetUnicodeCategory(after) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            return false;
        }

        if (before is '-' or '\u2010' or '\u2013' or '\u2014' or '\u00AD')
        {
            return char.IsLetter(after) && index > 1 && before != after;
        }

        if (before == '\u200B')
        {
            return true;
        }

        if (!IsWide(before) && !IsWide(after))
        {
            return false;
        }

        // Closing marks do not start a line and opening ones do not end it.
        return !"!%),.:;?]}\u00A2\u00B0\u2019\u201D\u2026\u3001\u3002\u3009\u300B\u300D\u300F\u3011\u3015\u3017\u309B\u309C\u30FB\u30FC\u3041\u3043\u3045\u3047\u3049\u3063\u3083\u3085\u3087\u30A1\u30A3\u30A5\u30A7\u30A9\u30C3\u30E3\u30E5\u30E7\uFF01\uFF05\uFF09\uFF0C\uFF0E\uFF1A\uFF1B\uFF1F\uFF3D\uFF5D".Contains(after, StringComparison.Ordinal)
            && !"$([{\u00A3\u00A5\u2018\u201C\u3008\u300A\u300C\u300E\u3010\u3014\u3016\uFF04\uFF08\uFF3B\uFF5B\uFFE5".Contains(before, StringComparison.Ordinal);
    }

    private static bool IsWide(char c) => c is (>= '\u2E80' and <= '\uA4CF') or (>= '\uAC00' and <= '\uD7A3') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFE30' and <= '\uFE4F') or (>= '\uFF00' and <= '\uFFEF') || (char.IsSurrogate(c) && c is >= '\uD840' and <= '\uD8BF');

    /// <summary>
    /// The direction level of each character. A reduced form of UAX #9: strong letters, numbers and what is between them; no explicit marks.
    /// </summary>
    private static int[] Levels(string text, bool rightToLeft)
    {
        var levels = new int[text.Length];
        var baseLevel = rightToLeft ? 1 : 0;
        var any = rightToLeft;
        foreach (var c in text)
        {
            any |= Direction(c) == 'R';
        }

        if (!any)
        {
            return levels;
        }

        var strong = rightToLeft ? 'R' : 'L';
        var kinds = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var kind = Direction(text[i]);
            if (kind is 'L' or 'R')
            {
                strong = kind;
            }

            // A number after right-to-left letters keeps its own direction within theirs.
            kinds[i] = kind == 'E' && strong == 'L' ? 'L' : kind;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (kinds[i] != 'N')
            {
                continue;
            }

            var end = i;
            while (end < text.Length && kinds[end] == 'N')
            {
                end++;
            }

            var before = i == 0 ? (rightToLeft ? 'R' : 'L') : kinds[i - 1] == 'E' ? 'R' : kinds[i - 1];
            var after = end == text.Length ? (rightToLeft ? 'R' : 'L') : kinds[end] == 'E' ? 'R' : kinds[end];
            var number = i > 0 && end < text.Length && end == i + 1 && kinds[i - 1] == 'E' && kinds[end] == 'E' && text[i] is '.' or ',' or ':' or '/';
            var fill = number ? 'E' : before == after ? before : rightToLeft ? 'R' : 'L';
            for (; i < end; i++)
            {
                kinds[i] = fill;
            }

            i--;
        }

        for (var i = 0; i < text.Length; i++)
        {
            levels[i] = kinds[i] switch
            {
                'R' => 1,
                'E' => 2,
                _ => baseLevel == 0 ? 0 : 2,
            };
        }

        return levels;
    }

    private static char Direction(char c)
    {
        if (c is (>= '\u0660' and <= '\u0669') or (>= '\u06F0' and <= '\u06F9') || char.IsAsciiDigit(c))
        {
            return 'E';
        }

        if (c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFC') or '\u200F')
        {
            return 'R';
        }

        return char.IsLetter(c) || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? 'L' : 'N';
    }

    private static string Case(string text, CharFormat format, string all, int offset)
    {
        if (format.Case == 1 || format.SmallCaps)
        {
            return string.Create(text.Length, text, static (span, source) => source.AsSpan().ToUpperInvariant(span));
        }

        if (format.Case != 2)
        {
            return text;
        }

        var characters = text.ToCharArray();
        for (var i = 0; i < characters.Length; i++)
        {
            if (offset + i == 0 || all[offset + i - 1] is ' ' or '\t' or '\u2028')
            {
                characters[i] = char.ToUpperInvariant(characters[i]);
            }
        }

        return new string(characters);
    }

    /// <summary>The characters of the usual symbol fonts by their Unicode equivalents, so that another font can show them.</summary>
    private static string Symbols(string text, string font)
    {
        var wingdings = font.Equals("Wingdings", StringComparison.OrdinalIgnoreCase);
        var symbol = font.Equals("Symbol", StringComparison.OrdinalIgnoreCase);
        if (!wingdings && !symbol)
        {
            return text;
        }

        return string.Create(text.Length, (text, wingdings), static (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var c = state.text[i];
                var code = c is >= '\uF000' and <= '\uF0FF' ? (char)(c - 0xF000) : c;
                span[i] = state.wingdings ? Wingding(code, c) : SymbolCharacter(code, c);
            }
        });

        static char Wingding(char code, char original) => code switch
        {
            '\x6C' => '\u25CF',
            '\x6E' => '\u25A0',
            '\x6F' => '\u25A1',
            '\x71' => '\u2751',
            '\x75' => '\u25C6',
            '\x76' => '\u2756',
            '\x9F' => '\u2022',
            '\xA7' => '\u25AA',
            '\xA8' => '\u25FB',
            '\xD8' => '\u27A2',
            '\xDF' => '\u2190',
            '\xE0' => '\u2192',
            '\xE1' => '\u2191',
            '\xE2' => '\u2193',
            '\xE8' => '\u2794',
            '\xF0' => '\u21E8',
            '\xFB' => '\u2717',
            '\xFC' => '\u2713',
            '\xFD' => '\u2612',
            '\xFE' => '\u2611',
            '\x4A' => '\u263A',
            '\x4C' => '\u2639',
            _ => original,
        };

        static char SymbolCharacter(char code, char original)
        {
            const string Upper = "\u0391\u0392\u03A7\u0394\u0395\u03A6\u0393\u0397\u0399\u03D1\u039A\u039B\u039C\u039D\u039F\u03A0\u0398\u03A1\u03A3\u03A4\u03A5\u03C2\u03A9\u039E\u03A8\u0396";
            const string Lower = "\u03B1\u03B2\u03C7\u03B4\u03B5\u03C6\u03B3\u03B7\u03B9\u03D5\u03BA\u03BB\u03BC\u03BD\u03BF\u03C0\u03B8\u03C1\u03C3\u03C4\u03C5\u03D6\u03C9\u03BE\u03C8\u03B6";
            return code switch
            {
                >= 'A' and <= 'Z' => Upper[code - 'A'],
                >= 'a' and <= 'z' => Lower[code - 'a'],
                '\xB7' => '\u2022',
                '\xB0' => '\u00B0',
                '\xB1' => '\u00B1',
                '\xB4' => '\u00D7',
                '\xA3' => '\u2264',
                '\xB3' => '\u2265',
                '\xB9' => '\u2260',
                '\xA5' => '\u221E',
                '\xAC' => '\u2190',
                '\xAD' => '\u2191',
                '\xAE' => '\u2192',
                '\xAF' => '\u2193',
                '\xD6' => '\u221A',
                '\xE5' => '\u2211',
                _ => original,
            };
        }
    }

    private string? FontName(Cell? cell)
    {
        if (cell is null || string.IsNullOrWhiteSpace(cell.Text))
        {
            return null;
        }

        // Older files name fonts by number, and 0 stands for "as the text" in cells that have no other way to say it.
        return double.IsNaN(cell.Number) ? cell.Text : shape.Data.Fonts.GetValueOrDefault((int)Math.Clamp(cell.Number, 0, int.MaxValue));
    }

    private CharFormat Format(int row)
    {
        if (_formats.TryGetValue(row, out var known))
        {
            return known;
        }

        Cell? Cell(string name) => shape.Get("Character", row, name);
        double Number(string name, double fallback) => Cell(name) is { } cell && !double.IsNaN(cell.Number) ? cell.Number : fallback;

        var size = Number("Size", 1 / 6.0) * 72 * lengthScale;
        size = size is > 0.01 and < 5000 ? size : size >= 5000 ? 5000 : 12;
        var style = (int)Math.Clamp(Number("Style", 0), 0, 255);
        var position = (int)Math.Clamp(Number("Pos", 0), 0, 2);
        var colour = ColourOverride ?? shape.Colour(Cell("Color")) ?? Rgba.Black;
        var stretch = Number("FontScale", 1);
        var format = new CharFormat
        {
            Font = FontName(Cell("Font")) ?? "Arial",
            AsianFont = Named(FontName(Cell("AsianFont"))),
            ComplexFont = Named(FontName(Cell("ComplexScriptFont"))),
            LineSize = size,
            Size = position == 0 ? size : size * 0.65,
            Rise = position switch { 1 => 0.33, 2 => -0.15, _ => 0 },
            Colour = colour.WithTransparency(Number("ColorTrans", 0)),
            Bold = (style & 1) != 0,
            Italic = (style & 2) != 0,
            Underline = (style & 4) != 0,
            SmallCaps = (style & 8) != 0,
            Case = (int)Math.Clamp(Number("Case", 0), 0, 2),
            DoubleUnderline = Number("DblUnderline", 0) != 0,
            Overline = Number("Overline", 0) != 0,
            Strike = Number("Strikethru", 0) != 0,
            DoubleStrike = Number("DoubleStrikethrough", 0) != 0,
            LetterSpacing = Math.Clamp(Number("Letterspace", 0) * 72, -size / 2, 500),
            Stretch = stretch is >= 0.01 and <= 10 ? stretch : 1,
        };
        return _formats[row] = format;

        static string? Named(string? name) => string.IsNullOrWhiteSpace(name) || name == "0" ? null : name;
    }

    private sealed record CharFormat
    {
        public required string Font { get; init; }

        public string? AsianFont { get; init; }

        public string? ComplexFont { get; init; }

        /// <summary>The size the characters are drawn at.</summary>
        public double Size { get; init; }

        /// <summary>The size that decides the height of the line.</summary>
        public double LineSize { get; init; }

        /// <summary>How far the baseline is raised, in parts of the size.</summary>
        public double Rise { get; init; }

        public Rgba Colour { get; init; }

        public bool Bold { get; init; }

        public bool Italic { get; init; }

        public bool Underline { get; init; }

        public bool DoubleUnderline { get; init; }

        public bool Strike { get; init; }

        public bool DoubleStrike { get; init; }

        public bool Overline { get; init; }

        public bool SmallCaps { get; init; }

        public int Case { get; init; }

        public double LetterSpacing { get; init; }

        public double Stretch { get; init; }
    }

    private sealed class Paragraph
    {
        public int Row { get; set; }

        public int Tabs { get; set; }

        public List<(string Text, int Character)> Runs { get; } = [];
    }

    private sealed class Segment(string text, CharFormat format, Face? face, int level)
    {
        public string Text { get; } = text;

        public CharFormat Format { get; } = format;

        public Face? Face { get; } = face;

        public int Level { get; } = level;

        public double Width { get; set; }

        public bool BreakAfter { get; init; }

        public bool IsTab => Face is null && Text == "\t";

        public bool IsBreak => Face is null && Text == "\u2028";

        /// <summary>Spaces, which vanish at the end of a line.</summary>
        public bool IsSkippable => Face is not null && !Text.AsSpan().ContainsAnyExcept(' ');

        public bool EndsInSpace => Face is not null && Text.EndsWith(' ');

        /// <summary>The number of gaps at the end that justification widens.</summary>
        public int Spaces => 1;

        public bool Joins(Segment next) => Face is not null && next.Face is not null && Face == next.Face && Format == next.Format && Level == next.Level;

        public Segment With(string newText, double width, bool breakAfter) => new(newText, Format, Face, Level) { Width = width, BreakAfter = breakAfter };
    }

    private sealed class Line
    {
        public List<(Segment Segment, double X)> Texts { get; } = [];

        public double X { get; set; }

        public double Width { get; set; }

        public double Height { get; set; }

        public double Size { get; set; }

        public double Ascent { get; set; }

        public double Descent { get; set; }

        public double Before { get; set; }

        public double After { get; set; }
    }
}
