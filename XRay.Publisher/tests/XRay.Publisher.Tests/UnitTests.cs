using XRay.Publisher.Internal;

namespace XRay.Publisher.Tests;

/// <summary>Parts that need no publication.</summary>
public sealed class UnitTests
{
    [Theory]
    [InlineData("publication.", "pub-li-ca-tion.")]
    [InlineData("distinguishes", "dis-tin-guishes")]
    [InlineData("(publication)", "(pub-li-ca-tion)")]
    [InlineData("table", "ta-ble")]
    [InlineData("project", "project")]
    [InlineData("the", "the")]
    [InlineData("x-ray-others", "x-ray-others")]
    [InlineData("naïveté", "naïveté")]
    [InlineData("", "")]
    public void DividesWords(string word, string expected)
    {
        var result = word;
        foreach (var point in Hyphenation.Points(word).Reverse())
        {
            result = result.Insert(point, "-");
        }

        Assert.Equal(expected, result);
    }

    [Fact]
    public void ReadsColumnsWithinBands()
    {
        (string Name, Box Box)[] items =
        [
            ("right", new Box(110, 30, 200, 100)), ("title", new Box(0, 0, 200, 20)), ("left below", new Box(0, 70, 100, 100)), ("left", new Box(0, 30, 100, 60)), ("foot", new Box(0, 110, 200, 120)),
        ];
        Assert.Equal(["title", "left", "left below", "right", "foot"], ReadingOrder.Sort([.. items], static i => i.Box).Select(i => i.Name));
    }

    [Fact]
    public void ReadsBlocksOnlyWithinTheirLimit()
    {
        var context = new ReadContext(new PublisherLoadOptions(), default);

        // A length, then a number of two bytes, a nested block with one of four, and one whose length is longer than the data.
        byte[] data = [28, 0, 0, 0, 1, 0x18, 7, 0, 2, 0x88, 10, 0, 0, 0, 3, 0x20, 5, 0, 0, 0, 4, 0xC0, 255, 255, 255, 127, 1, 2];
        var blocks = Blocks.Chunk(data, 0, data.Length, context);
        Assert.Equal(7u, Blocks.Find(blocks, 1)?.Value);
        Assert.Equal(5u, Blocks.Find(Blocks.Children(data, Blocks.Find(blocks, 2)!.Value, context), 3)?.Value);
        Assert.True(Blocks.Find(blocks, 4) is not { } last || last.End <= data.Length);
    }

    [Fact]
    public void PageNumbersReplaceTheirMark()
    {
        var paragraph = new Paragraph();
        paragraph.Runs.Add(($"Page {Paragraph.PageNumber}", new CharFormat()));
        Assert.Equal("Page 12", paragraph.On(12).Text);
        Assert.Equal("Page #", paragraph.On(0).Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1a")]
    [InlineData("a\"b")]
    public void RefusesUnsafePrefixes(string prefix) => Assert.ThrowsAny<ArgumentException>(() => new PublisherSvgOptions { IdPrefix = prefix });
}
