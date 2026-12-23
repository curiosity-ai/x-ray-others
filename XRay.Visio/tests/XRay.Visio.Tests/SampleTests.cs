using System.Text.Json;
using System.Xml.Linq;
using XRay.Pdf;

namespace XRay.Visio.Tests;

/// <summary>The drawings of the corpus. The nine samples have a JSON source that says what is in them.</summary>
public sealed class SampleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Samples => [.. TestDocuments.Files("vsdx", ".vsdx").Where(f => Path.GetFileName(f)[0] == '0')];

    public static TheoryData<string> All => [.. TestDocuments.Files("vsdx", ".vsdx", ".vsdm", ".vssx", ".vssm", ".vstx", ".vstm", ".vdx", ".vsx", ".vtx").Concat(TestDocuments.Files("vsd", ".vsd", ".vss", ".vst"))];

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit).Order());

    [Fact]
    public void TheCorpusHasTheSamples()
    {
        TestDocuments.RequireRoot();
        Assert.Equal(9, Samples.Count);
    }

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(Samples))]
    public void HasTheTextOfItsSource(string file)
    {
        var path = TestDocuments.RequireFile(file);
        var document = VisioDocument.Load(File.ReadAllBytes(path), cancellationToken: Token);
        var text = document.GetText(Token).Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        using var source = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")));
        var labels = new List<string>();
        Collect(source.RootElement);
        Assert.NotEmpty(labels);
        Assert.All(labels, l => Assert.Contains(l.Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal), text, StringComparison.Ordinal));

        void Collect(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item);
                }
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name is "label" or "title" && property.Value.ValueKind == JsonValueKind.String)
                    {
                        labels.Add(property.Value.GetString()!);
                    }

                    Collect(property.Value);
                }
            }
        }
    }

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(All))]
    public void SvgAndPdfHaveAllVisibleText(string file)
    {
        VisioDocument document;
        try
        {
            document = VisioDocument.Load(File.ReadAllBytes(TestDocuments.FileOrSkip(file)), cancellationToken: Token);
        }
        catch (VisioFormatException)
        {
            // The corpus has damaged files as well; that they fail this way is all that is asked.
            return;
        }

        using var pdf = new PdfEngine(new PdfOptions().UsePredefinedCMaps()).Open(document.ToPdf(new VisioPdfOptions { IncludeHiddenPages = true, IncludeMastersOfStencils = false }, Token));
        Assert.Equal(Math.Max(1, document.Pages.Count), pdf.Pages.Count);
        foreach (var page in document.Pages)
        {
            var root = XDocument.Parse(page.ToSvg(cancellationToken: Token)).Root!;
            var svg = string.Concat(root.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value));
            Assert.Equal(page.Width, pdf.Pages[page.Index].MediaBox.Width * Math.Max(1, Math.Max(page.Width, page.Height) / 14_400), 0);
            Assert.Equal(Letters(svg), Letters(pdf.Pages[page.Index].ExtractText().PlainText));
        }
    }
}
