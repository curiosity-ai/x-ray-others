using XRay.Visio.Internal;

namespace XRay.Visio.Tests;

public sealed class ThemeTests
{
    public static TheoryData<string> Files => [.. TestDocuments.Files("vsdx", ".vsdx", ".vsdm")];

    /// <summary>
    /// Visio writes the value of an inherited or themed cell next to its formula. Working the cell out from the theme must give the same. FillBkgnd is
    /// left out: Visio caches #4d4d4d for it whatever the accent, and only patterns show it.
    /// </summary>
    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(Files))]
    public void AgreesWithTheValuesThatVisioCached(string file)
    {
        // The values in this one were cached before its quick style cells were changed by hand: they contradict each other.
        Assert.SkipWhen(file.EndsWith("qs-box.vsdx", StringComparison.Ordinal), "Its cached values are stale.");
        VisioDocument document;
        try
        {
            document = VisioDocument.Load(File.ReadAllBytes(TestDocuments.FileOrSkip(file)), cancellationToken: TestContext.Current.CancellationToken);
        }
        catch (VisioFormatException)
        {
            return;
        }

        var data = document.Data;
        int same = 0, compared = 0;
        var output = new List<string>();
        foreach (var page in data.Pages)
        {
            var stack = new Stack<ShapeNode>(new NodeBuilder(data, document.NewContext(TestContext.Current.CancellationToken)).Build(page));
            while (stack.TryPop(out var shape))
            {
                shape.Children.ForEach(stack.Push);
                foreach (var name in new[] { "FillForegnd", "LineColor", "LineWeight", "LinePattern", "FillPattern", "EndArrow", "Rounding", "FillGradientEnabled", "ShdwPattern", "ShapeShdwOffsetX", "ShapeShdwOffsetY", "ShapeShdwBlur", "ShdwForegnd", "ShdwForegndTrans" })
                {
                    if (shape.Levels[0].Cells.TryGetValue(name, out var cell))
                    {
                        Compare(shape, name, cell);
                    }
                }

                if (shape.Levels[0].Find("Character")?.Rows.FirstOrDefault()?["Color"] is { } colour)
                {
                    Compare(shape, "Color", colour);
                }
            }
        }

        void Compare(ShapeNode shape, string name, Cell cell)
        {
            var themed = cell.Formula?.StartsWith("THEMEVAL(", StringComparison.Ordinal) == true;
            if (!themed && !(cell.Formula == "Inh" && shape.Levels.Count == 1))
            {
                return;
            }

            if (!themed)
            {
                var kind = ShapeNode.KindOf(name);
                if (name == "Color")
                {
                    kind = StyleKind.Text;
                }

                var style = name == "Color"
                    ? shape.FromStyles(kind, s => s.Find("Character")?.Rows.FirstOrDefault()?["Color"])
                    : shape.FromStyles(kind, s => s.Cells.GetValueOrDefault(name));
                if (style is null || !(style.IsThemed || style.Formula?.StartsWith("THEMEVAL(", StringComparison.Ordinal) == true))
                {
                    return;
                }
            }

            if (shape.Theme.Evaluate(name) is not { } own)
            {
                return;
            }

            compared++;
            var equal = double.IsNaN(cell.Number) || double.IsNaN(own.Number)
                ? Rgba.ParseHex(cell.Text) is { } a && Rgba.ParseHex(own.Text) is { } b && Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) <= 6
                : Math.Abs(cell.Number - own.Number) < 1e-3;
            if (equal)
            {
                same++;
            }
            else
            {
                string Q(string c) => shape.Raw(c, out _)?.Text ?? "-";
                output.Add($"{shape.Id} 1D={shape.Is1D} {name}: cached {cell.Text} ({cell.Formula}), theme {own.Text} | colours L{Q("QuickStyleLineColor")} F{Q("QuickStyleFillColor")} T{Q("QuickStyleFontColor")} matrix L{Q("QuickStyleLineMatrix")} F{Q("QuickStyleFillMatrix")} T{Q("QuickStyleFontMatrix")} var {Q("QuickStyleVariation")} type {Q("QuickStyleType")}");
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{same} of {compared}\n{string.Join('\n', output.Take(40))}");
        Assert.Equal(compared, same);
    }
}
