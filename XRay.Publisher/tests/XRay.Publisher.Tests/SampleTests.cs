using System.Xml.Linq;
using XRay.Pdf;
using static XRay.Publisher.Tests.Fixtures;

namespace XRay.Publisher.Tests;

/// <summary>What is known to be in the publications of the corpus.</summary>
public sealed class SampleTests
{
    private const string SampleText = """
        This is some text on the first page
        It’s in times new roman, font size 10, all normal

        This is in bold and italic
        It’s Arial, 20 point font
        It’s in the second textbox on the first page

        This is the second page

        It is also times new roman, 10 point

        Table on page 2	Top right
        P2 table left	P2 table right
        Bottom Left	Bottom Right
        """;

    [Theory]
    [InlineData("Sample.pub", PublisherFileFormat.Publisher2002)]
    [InlineData("Sample_2010.pub", PublisherFileFormat.Publisher2002)]
    [InlineData("Sample2000.pub", PublisherFileFormat.Publisher2000)]
    [InlineData("Sample98.pub", PublisherFileFormat.Publisher2000)]
    public void VersionsOfOnePublicationHaveTheSameContent(string file, PublisherFileFormat format)
    {
        var document = Load(file);
        Assert.Equal(format, document.Format);
        Assert.Equal(2, document.Pages.Count);
        Assert.StartsWith(SampleText.ReplaceLineEndings("\n"), document.GetText(Token), StringComparison.Ordinal);
        Assert.Equal("Nick Burch", document.Properties.Author);
        Assert.False(document.HasMacros);
        foreach (var page in document.Pages)
        {
            Assert.Equal(595.3, page.Width, 1);
            Assert.Equal(841.9, page.Height, 1);
            Assert.False(page.IsMaster);
        }
    }

    [Fact]
    public void ReadsPublisher97WithTheCodePageOfItsFonts()
    {
        var document = Load("fdo59355-1.pub");
        Assert.Equal(PublisherFileFormat.Publisher97, document.Format);
        Assert.StartsWith("Русский текст", Assert.Single(document.Pages).GetText(Token), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SampleBrochure.pub", 2, 8)]
    [InlineData("SampleNewsletter.pub", 4, 9)]
    public void FindsPicturesAndDrawsMetafilesAsPaths(string file, int pages, int pictures)
    {
        var document = Load(file);
        Assert.Equal(pages, document.Pages.Count);
        Assert.Equal(pictures, document.Pictures.Count);
        Assert.All(document.Pictures, p => Assert.False(p.Data.IsEmpty));
        Assert.Contains(document.Pictures, p => p.Extension == ".wmf" || p.Extension == ".emf");
        Assert.Contains(document.Pictures, p => p.ContentType is "image/jpeg" or "image/gif" or "image/png");
        Assert.Contains("<image", string.Concat(document.Pages.Select(p => p.ToSvg(cancellationToken: Token))), StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvesPageNumbersAndDropsTheMarksOfLinks()
    {
        var newsletter = Load("SampleNewsletter.pub");
        Assert.Contains("Page 2", newsletter.Pages[1].GetText(Token), StringComparison.Ordinal);
        Assert.Contains("Page 3", newsletter.Pages[2].GetText(Token), StringComparison.Ordinal);
        Assert.DoesNotContain("#", newsletter.GetText(Token), StringComparison.Ordinal);
        var sample = Load("Sample.pub").GetText(Token);
        Assert.Contains("\nThis is a link to Apache POI", sample, StringComparison.Ordinal);
        Assert.DoesNotContain("#", sample, StringComparison.Ordinal);
    }

    [Fact]
    public void ALinkedStoryIsGivenOnceAndDrawnInAllItsFrames()
    {
        var document = Load("pub/native/LinkedStory.pub");
        Assert.Equal(3, document.Pages.Count);
        Assert.Contains("Linked stories", document.Pages[0].GetText(Token), StringComparison.Ordinal);
        Assert.DoesNotContain("Linked stories", document.Pages[1].GetText(Token), StringComparison.Ordinal);
        Assert.Contains("order", TextOf(document.Pages[1]), StringComparison.Ordinal);
    }

    [Fact]
    public void AssignsMasterPages()
    {
        var document = Load("pub/native/MultipleMasters.pub");
        Assert.Equal(2, document.MasterPages.Count);
        Assert.Equal("Comparison Master B", document.MasterPages[1].Name);
        Assert.All(document.MasterPages, m => Assert.True(m.IsMaster));
        var used = document.Pages.Select(p => p.MasterPage).Distinct().ToList();
        Assert.Equal(2, used.Count);
        foreach (var page in document.Pages)
        {
            var own = page.MasterPage!.GetText(Token);
            Assert.NotEmpty(own);
            Assert.DoesNotContain(own, page.GetText(Token), StringComparison.Ordinal);
            Assert.Contains(own.Replace(" ", "", StringComparison.Ordinal), TextOf(page).Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain(own, TextOf(page, new PublisherSvgOptions { IncludeMasterPages = false }), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReadsMergedCells()
    {
        var text = Load("pub/native/GeneratedMergedTable.pub").GetText(Token);
        Assert.Contains("Horizontal\tR1C3\tR1C4\nVertical\tR2C2\tBlock Second line\nR3C2", text, StringComparison.Ordinal);
    }

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(All), MemberType = typeof(Fixtures))]
    public void SvgAndPdfHaveTheSameText(string file)
    {
        var document = Load(file);
        Assert.NotEmpty(document.Pages);
        using var pdf = new PdfEngine(new PdfOptions().UsePredefinedCMaps()).Open(document.ToPdf(cancellationToken: Token));
        Assert.Equal(document.Pages.Count, pdf.Pages.Count);
        foreach (var page in document.Pages)
        {
            Assert.Equal(page.Width, pdf.Pages[page.Index].MediaBox.Width, 0);
            Assert.Equal(Letters(TextOf(page)), Letters(pdf.Pages[page.Index].ExtractText().PlainText));
        }

        Assert.DoesNotContain(document.Warnings, w => w.Contains("damaged", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WritesOnlyThePagesAskedFor()
    {
        var document = Load("SampleNewsletter.pub");
        using var pdf = new PdfEngine().Open(document.ToPdf(new PublisherPdfOptions { MaxPages = 1 }, Token));
        Assert.Single(pdf.Pages);
        using var third = new PdfEngine().Open(document.Pages[2].ToPdf(cancellationToken: Token));
        Assert.Contains("Page3", Letters(third.Pages[0].ExtractText().PlainText, false), StringComparison.Ordinal);
    }

    private static string TextOf(PublisherPage page, PublisherSvgOptions? options = null) =>
        string.Concat(XDocument.Parse(page.ToSvg(options, Token)).Root!.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value));

    private static string Letters(string text, bool sorted = true)
    {
        var letters = text.Where(char.IsLetterOrDigit);
        return string.Concat(sorted ? letters.Order() : letters);
    }
}
