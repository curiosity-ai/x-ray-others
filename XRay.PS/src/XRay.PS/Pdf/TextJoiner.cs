// Not in the original: puts the pieces of a line of text back together.

using System.Text;
using XRay.PS.Internal;
using XRay.PS.Rendering;

namespace XRay.PS.Pdf;

/// <summary>Joins text commands that follow each other on a line into one, with the distances
/// between them as adjustments (the TJ operator).</summary>
/// <remarks>Programs place letters one at a time to kern them. Written as one text object per
/// letter, the page looks right, but a reader sees an advance that does not lead to the next letter
/// and may take the difference for the space between two words. Only the text of embedded fonts is
/// joined, whose advances are written in the file.</remarks>
internal static class TextJoiner
{
    // The longest join. A page of one letter after another is as many commands as letters.
    private const int MaxCharacters = 4096;

    // How far, in ems, the next piece may be from the end of this one.
    private const double MaxGap = 1.0;
    private const double MaxShift = 0.0005;

    public static IEnumerable<RenderCommand> Join(IEnumerable<RenderCommand> commands, Func<string, PdfEmbeddedFont?> fonts)
    {
        Piece? open = null;
        foreach (var command in commands)
        {
            if (command is TextCommand { Invisible: false, PdfTextAdjustments: null, GlyphId: null, FontSize: > 0 } text
                && !text.Text.AsSpan().ContainsAny('\n', '\r') && fonts(text.FontRef) is { } font)
            {
                if (open is not null && open.TryAdd(text, font))
                    continue;
                if (open is not null)
                    yield return open.Command();
                open = new Piece(text, font);
                continue;
            }
            if (open is not null)
            {
                yield return open.Command();
                open = null;
            }
            yield return command;
        }
        if (open is not null)
            yield return open.Command();
    }

    private sealed class Piece(TextCommand first, PdfEmbeddedFont font)
    {
        private readonly StringBuilder _text = new(first.Text);
        private readonly List<double> _adjustments = new(new double[Math.Max(0, Py.Len(first.Text) - 1)]);
        private double _end = Advance(first.Text, font); // in ems, from the origin of the first
        private bool _joined;

        private static double Advance(string text, PdfEmbeddedFont font)
        {
            long total = 0;
            foreach (string ch in Py.Chars(text))
            {
                int index = font.CharCodeMap.GetValueOrDefault(Py.Ord(ch), Py.Ord(ch)) - font.FirstChar;
                total += index >= 0 && index < font.Widths.Count ? font.Widths[index] : font.CidToGidMap is null ? 0 : 1000;
            }
            return total / 1000.0;
        }

        public bool TryAdd(TextCommand next, PdfEmbeddedFont nextFont)
        {
            var m = first.Matrix;
            var n = next.Matrix;
            if (!ReferenceEquals(font, nextFont) || next.FontRef != first.FontRef || next.FontSize != first.FontSize || next.FillOpacity != first.FillOpacity
                || (n.A, n.B, n.C, n.D) != (m.A, m.B, m.C, m.D) || !ValueEquality.ObjectEquals(next.Fill, first.Fill) || _text.Length + next.Text.Length > MaxCharacters)
                return false;
            double det = m.A * m.D - m.B * m.C;
            if (det == 0 || !double.IsFinite(det))
                return false;
            double dx = n.E - m.E, dy = n.F - m.F;
            double x = (m.D * dx - m.C * dy) / det / first.FontSize;
            double y = (m.A * dy - m.B * dx) / det / first.FontSize;
            double gap = x - _end;
            if (!(Math.Abs(y) <= MaxShift && Math.Abs(gap) <= MaxGap))
                return false;
            // Rounded as it is written, so that the errors do not add up.
            double adjustment = Math.Round(-gap * 1000.0, 2);
            _adjustments.Add(adjustment);
            _adjustments.AddRange(new double[Math.Max(0, Py.Len(next.Text) - 1)]);
            _text.Append(next.Text);
            _end += Advance(next.Text, font) - adjustment / 1000.0;
            _joined = true;
            return true;
        }

        public TextCommand Command() => _joined ? first with { Text = _text.ToString(), PdfTextAdjustments = _adjustments.Exists(a => a != 0) ? [.. _adjustments] : null } : first;
    }
}
