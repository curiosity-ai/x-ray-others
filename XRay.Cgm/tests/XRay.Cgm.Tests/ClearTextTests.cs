using static XRay.Cgm.Tests.TestFiles;

namespace XRay.Cgm.Tests;

public sealed class ClearTextTests
{
    [Fact]
    public void ReadsTheMetafileDescriptor()
    {
        var document = Parse("BegMF 'a ''quoted'' name'; mfversion 3; %a comment; with a terminator% MFDesc \"described\"; fontlist 'Helvetica', 'Courier'; BegPic 'one'; BegPicBody; EndPic; BegPic 'two'; BegPicBody; EndPic; EndMF;");
        Assert.Equal(CgmEncoding.ClearText, document.Encoding);
        Assert.Equal("a 'quoted' name", document.Name);
        Assert.Equal(3, document.Version);
        Assert.Equal("described", document.Description);
        Assert.Equal(["Helvetica", "Courier"], document.Fonts);
        Assert.Equal(["one", "two"], document.Pictures.Select(p => p.Name));
        Assert.Empty(document.Warnings);
    }

    [Theory]
    [InlineData("LINE (0,0) (500,1000);")]
    [InlineData("line 0 0 500 1000;")]
    [InlineData("L_I$NE (0,0),(500,1000)/")]
    [InlineData("INCRLINE (0,0) (500,1000);")]
    [InlineData("LINE 16#0 0 16#1F4 16#3E8;")]
    public void ReadsTheWaysToWriteALine(string line)
    {
        var path = Assert.Single(Shapes(line));
        Assert.Equal("M0 1000L500 0", path.Attribute("d")!.Value);
        Assert.Equal("none", path.Attribute("fill")!.Value);
    }

    [Fact]
    public void IncrementalPointsAreRelativeToTheOneBefore()
    {
        var path = Assert.Single(Shapes("INCRLINE (100,100) (100,0) (0,100);"));
        Assert.Equal("M100 900L200 900 200 800", path.Attribute("d")!.Value);
    }

    [Fact]
    public void AnUnknownElementIsSkippedWithAWarning()
    {
        var document = Draw("NONSENSE 1 2 3; CIRCLE (500,500) 100;");
        Assert.Contains("NONSENSE", Assert.Single(document.Warnings), StringComparison.Ordinal);
        Assert.Contains("<path", document.Pictures[0].ToSvg(cancellationToken: TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingEndIsNotAnError() => Assert.Single(Parse("BEGMF 'x'; BEGPIC 'p'; BEGPICBODY; LINE (0,0) (1,1);").Pictures);
}
