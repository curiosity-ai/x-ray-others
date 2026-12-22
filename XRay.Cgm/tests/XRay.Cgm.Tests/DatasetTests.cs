using System.Text;
using System.Xml.Linq;
using static XRay.Cgm.Tests.TestFiles;

namespace XRay.Cgm.Tests;

public sealed class DatasetTests
{
    [Theory]
    [MemberData(nameof(TestFiles.All), MemberType = typeof(TestFiles))]
    public void ConvertsWithoutAWarningToWellFormedSvg(string name)
    {
        Assert.True(CgmDocument.IsCgm(Bytes(name)));
        var document = Load(name);
        Assert.Empty(document.Warnings);
        var svg = XElement.Parse(Assert.Single(document.Pictures).ToSvg(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(Svg + "svg", svg.Name);
        Assert.DoesNotContain(svg.Descendants().Attributes(), a => a.Name.LocalName != "href" && (a.Value.Contains("NaN", StringComparison.Ordinal) || a.Value.Contains("Infinity", StringComparison.Ordinal)));
        Assert.Contains(svg.Descendants(), e => e.Name.LocalName is "path" or "text" or "image");
        var ids = svg.Descendants().Select(e => e.Attribute("id")?.Value).OfType<string>().ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("utf8-chinese-v20", "这是用中文的仿宋体写的")]
    [InlineData("utf16-chinese-v20", "这是用中文的仿宋体写的")]
    [InlineData("utf16-japanese-v10", "日本")]
    [InlineData("AppAttContent", "There once was a man from Nantucket,")]
    [InlineData("subString", "link first first first")]
    [InlineData("zCompress", "")]
    public void ReadsTheText(string name, string expected) => Assert.Contains(expected, Load(name).Pictures[0].GetText(), StringComparison.Ordinal);

    [Fact]
    public void ReadsScreenTipsAndLinks()
    {
        Assert.Contains(Load("AppStructure-screentip").Pictures[0].AllStructures(), s => s.ScreenTip is { Length: > 0 });
        Assert.Contains(Load("AppStructure-linkuri").Pictures[0].AllStructures(), s => s.Links.Count > 0);
    }

    [Fact]
    public void TheTwoFaxCompressionsHoldTheSamePicture()
    {
        // TABTNL01 is the picture uncompressed or in T.4, TABTNL02 in T.6.
        static string Image(string name) => ToXml(Load(name)).Element(Svg + "image")!.Attributes().Single(a => a.Name.LocalName == "href").Value;
        Assert.Equal(Image("TABTNL01"), Image("TABTNL02"));
    }

    [Fact]
    public void ReadsAGzippedFileAndAStream()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(Bytes("CLIPNG05"));
        }

        buffer.Position = 0;
        var document = CgmDocument.Load(buffer, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(Load("CLIPNG05").Pictures[0].ToSvg(cancellationToken: TestContext.Current.CancellationToken), document.Pictures[0].ToSvg(cancellationToken: TestContext.Current.CancellationToken));
        var limit = new CgmLoadOptions { MaxDecompressedSize = 100 };
        Assert.Throws<CgmFormatException>(() => CgmDocument.Load(buffer.ToArray(), limit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WritesTheSameSvgToAStream()
    {
        var picture = Load("SCHEMA04").Pictures[0];
        using var output = new MemoryStream();
        picture.WriteSvg(output, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(picture.ToSvg(cancellationToken: TestContext.Current.CancellationToken), Encoding.UTF8.GetString(output.ToArray()));
    }
}
