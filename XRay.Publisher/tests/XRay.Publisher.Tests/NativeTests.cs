using XRay.Pdf;
using static XRay.Publisher.Tests.Fixtures;

namespace XRay.Publisher.Tests;

/// <summary>Compares positions with the PDF files that Microsoft Publisher exported from the same publications.</summary>
public sealed class NativeTests
{
    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(Native), MemberType = typeof(Fixtures))]
    public void WordsStandWherePublisherPutThem(string file)
    {
        var expected = File.ReadAllBytes(Path.ChangeExtension(TestDocuments.RequireFile(file), ".pdf"));
        var engine = new PdfEngine(new PdfOptions().UsePredefinedCMaps());
        using var native = engine.Open(expected);
        using var ours = engine.Open(Load(file).ToPdf(cancellationToken: Token));
        Assert.Equal(native.Pages.Count, ours.Pages.Count);
        List<double> across = [], down = [];
        int words = 0, found = 0;
        for (var i = 0; i < native.Pages.Count; i++)
        {
            var own = Words(ours.Pages[i]);
            foreach (var (text, x, y) in Words(native.Pages[i]))
            {
                words++;
                var same = own.Where(w => w.Text == text).ToList();
                if (same.Count == 0)
                {
                    continue;
                }

                found++;
                var nearest = same.MinBy(w => Math.Abs(w.X - x) + Math.Abs(w.Y - y));
                across.Add(Math.Abs(nearest.X - x));
                down.Add(Math.Abs(nearest.Y - y));
            }
        }

        if (words == 0)
        {
            return;
        }

        // Words that Publisher divides elsewhere are not found again.
        Assert.InRange(found / (double)words, 0.85, 1);
        Assert.InRange(Median(down), 0, 1);

        // Where a word stands in its line follows from the fonts of the machine.
        Assert.InRange(Median(across), 0, 12);
    }

    private static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);

    private static List<(string Text, double X, double Y)> Words(PdfPage page)
    {
        var text = page.ExtractText();
        var height = page.MediaBox.Height;
        return [.. text.Words.Select(w => (text.GetWordText(w).ToString(), text.Glyphs[w.GlyphStart].Origin.X, height - text.Glyphs[w.GlyphStart].Origin.Y))];
    }
}
