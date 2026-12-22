using System.Text;

namespace XRay.Cgm.Internal;

/// <summary>Where the pieces of a text go, worked out with the built-in font metrics. Lengths are VDC along the character base and up vectors.</summary>
internal static class TextLayout
{
    /// <param name="Width">Along the base vector.</param>
    /// <param name="Left">From the text position to the left edge of the text.</param>
    /// <param name="Baseline">From the text position to the baseline, along the up vector.</param>
    /// <param name="HeightScale">What the character height is multiplied by to fit a restriction box.</param>
    /// <param name="FitWidth">The width the text is stretched or squeezed to; null when it takes its natural one.</param>
    /// <param name="FitSpacing">Reach that width with the space between the characters only.</param>
    public readonly record struct Layout(double Width, double Left, double Baseline, double HeightScale, double? FitWidth, bool FitSpacing);

    /// <summary>The size of the em of a run. CHARACTER HEIGHT is the height of a capital letter.</summary>
    public static double EmSize(TextRun run) => run.Height * EmPerHeight(run.Font.Metrics);

    public static double EmPerHeight(FontMetrics metrics) => 1 / metrics.CapHeight;

    public static double NaturalWidth(TextRun run) =>
        (run.Font.Metrics.Width(run.Text) * EmSize(run) * run.Expansion) + (run.Text.EnumerateRunes().Count() * run.Spacing * run.Height);

    public static Layout Measure(TextItem item)
    {
        var width = item.Runs.Sum(NaturalWidth);
        var tallest = item.Runs.MaxBy(r => r.Height)!;
        var metrics = tallest.Font.Metrics;
        var em = EmSize(tallest);
        double heightScale = 1;
        double? fit = null;
        var spacing = false;
        if (item.Box is { X: > 0 } box && item.Direction <= 1 && width > 0)
        {
            var capital = metrics.CapHeight * em;
            var body = (metrics.Ascent + metrics.Descent) * em;
            var (boxWidth, boxHeight) = (box.X, box.Y > 0 ? box.Y : double.PositiveInfinity);
            switch (item.RestrictionType)
            {
                case 2 or 3 when double.IsFinite(boxHeight):
                    heightScale = boxHeight / (item.RestrictionType == 2 ? capital : body);
                    fit = boxWidth;
                    break;
                case 4 or 5:
                    heightScale = Math.Min(boxWidth / width, boxHeight / (item.RestrictionType == 4 ? capital : body));
                    width *= heightScale;
                    break;
                case 6:
                    fit = boxWidth;
                    spacing = true;
                    break;
                default:
                    if (capital > boxHeight)
                    {
                        heightScale = boxHeight / capital;
                        width *= heightScale;
                    }

                    if (width > boxWidth)
                    {
                        fit = boxWidth;
                    }

                    break;
            }

            em *= heightScale;
            width = fit ?? width;
        }

        var vertical = item.Direction >= 2;
        var left = item.Horizontal switch
        {
            1 => 0,
            2 => -0.5,
            3 => -1,
            4 => -item.ContinuousHorizontal,
            _ => vertical ? -0.5 : item.Direction == 1 ? -1 : 0,
        };
        var alignment = item.Vertical;
        if (alignment == 0)
        {
            alignment = item.Direction == 3 ? 1 : 4;
        }

        var baseline = alignment switch
        {
            1 => -metrics.Ascent * em,
            2 => -metrics.CapHeight * em,
            3 => -metrics.CapHeight * em / 2,
            5 => metrics.Descent * em,
            6 => (metrics.Descent - (item.ContinuousVertical * (metrics.Ascent + metrics.Descent))) * em,
            _ => 0,
        };
        return new Layout(width, left * width, baseline, heightScale, fit, spacing);
    }

    /// <summary>Joins texts that continue the line of the text before them; every other text starts a line of its own.</summary>
    public static string ToLines(List<CgmText> texts)
    {
        var lines = new StringBuilder();
        CgmText? previous = null;
        foreach (var text in texts)
        {
            if (previous is not null)
            {
                var gap = Gap(previous, text);
                if (gap is null)
                {
                    lines.Append('\n');
                }
                else if (gap > 0.15 * previous.Height && lines[^1] != ' ' && !text.Value.StartsWith(' '))
                {
                    lines.Append(' ');
                }
            }

            lines.Append(text.Value);
            previous = text;
        }

        return lines.ToString();
    }

    /// <summary>The space between the end of one text and the start of the next one on the same line; null when they are not on one line.</summary>
    private static double? Gap(CgmText a, CgmText b)
    {
        if (Math.Abs(a.Angle - b.Angle) > 1 || a.Advance <= 0 || b.Height > a.Height * 1.5 || a.Height > b.Height * 1.5)
        {
            return null;
        }

        var (sin, cos) = Math.SinCos(a.Angle * Math.PI / 180);
        var d = b.Position - a.Position;
        var along = (d.X * cos) + (d.Y * sin);
        var across = (d.Y * cos) - (d.X * sin);
        var gap = along - a.Advance;
        return Math.Abs(across) < 0.4 * a.Height && gap > -0.5 * a.Height && gap < 1.2 * a.Height ? gap : null;
    }
}
