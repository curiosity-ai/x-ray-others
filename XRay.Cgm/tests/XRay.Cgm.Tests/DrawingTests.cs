using System.Xml.Linq;
using static XRay.Cgm.Tests.TestFiles;

namespace XRay.Cgm.Tests;

public sealed class DrawingTests
{
    private static string Value(XElement element, string attribute) => element.Attribute(attribute)?.Value ?? "";

    [Fact]
    public void FillsWithDirectAndIndexedColours()
    {
        var shapes = Shapes("INTSTYLE SOLID; COLRTABLE 1 255 0 0; FILLCOLR 1; RECT (0,0) (100,100); COLRTABLE 1 0 0 255; RECT (0,0) (100,100);");
        Assert.Equal(["#ff0000", "#0000ff"], shapes.Select(s => Value(s, "fill")));
        Assert.Equal("#00ff00", Value(Assert.Single(Shapes("INTSTYLE SOLID; FILLCOLR 0 255 0; RECT (0,0) (100,100);", picture: "COLRMODE DIRECT;")), "fill"));
    }

    [Theory]
    [InlineData("BACKCOLR 0 0 0; COLRTABLE 0 255 255 255;", "#ffffff")]
    [InlineData("COLRTABLE 0 255 255 255; BACKCOLR 1 2 3;", "#010203")]
    public void TheLastBackgroundBeforeTheBodyWins(string picture, string expected) =>
        Assert.Equal(expected, Draw("COLRTABLE 0 9 9 9; LINE (0,0) (1,1);", picture: picture).Pictures[0].Background);

    [Fact]
    public void AnAbsoluteWidthIsInVdcAndAScaledOneFollowsTheNominalWidth()
    {
        Assert.Equal("20", Value(Assert.Single(Shapes("LINEWIDTH 20; LINE (0,0) (1000,1000);", picture: "LINEWIDTHMODE ABS;")), "stroke-width"));
        Assert.Equal("5", Value(Assert.Single(Shapes("LINEWIDTH 5.0; LINE (0,0) (1000,1000);", picture: "LINEWIDTHMODE SCALED;")), "stroke-width"));
    }

    [Fact]
    public void ALineOfNoLengthIsADot() => Assert.Equal("round", Value(Assert.Single(Shapes("LINECAP 1 1; LINE (500,500) (500,500);")), "stroke-linecap"));

    [Fact]
    public void AClipRectangleBecomesAClipGroup()
    {
        var group = Assert.Single(Shapes("CLIPRECT (100,100) (200,200); CLIP ON; LINE (0,0) (1000,1000);"));
        Assert.StartsWith("url(#", Value(group, "clip-path"), StringComparison.Ordinal);
        Assert.Single(group.Elements());
    }

    [Fact]
    public void AFigureIsOnePathWithItsHoles()
    {
        var path = Assert.Single(Shapes("INTSTYLE SOLID; BEGFIGURE; RECT (0,0) (900,900); NEWREGION; CIRCLE (450,450) 100; ENDFIGURE;"));
        Assert.Equal("evenodd", Value(path, "fill-rule"));
        Assert.Equal(2, Value(path, "d").Count(c => c == 'M'));
    }

    [Fact]
    public void HatchesArePatternsAndTheSameHatchIsWrittenOnce()
    {
        var svg = ToXml(Draw("INTSTYLE HATCH; HATCHINDEX 3; RECT (0,0) (100,100); RECT (200,200) (300,300);"));
        Assert.Single(svg.Descendants(Svg + "pattern"));
    }

    [Fact]
    public void ACellArrayKeepsItsRowsAndColours()
    {
        var group = Assert.Single(Shapes("CELLARRAY (0,1000) (1000,0) (1000,1000) 2 2 255 (255 0 0 0 255 0) (0 0 255 255 255 0);", picture: "COLRMODE DIRECT;"));
        Assert.Equal(["#ff0000", "#00ff00", "#0000ff", "#ffff00"], group.Descendants().Where(e => e.Attribute("fill") is not null).Select(e => Value(e, "fill")));
    }

    [Fact]
    public void ACopiedSegmentIsMoved()
    {
        var shapes = Shapes("BEGSEG 1; LINE (0,0) (100,0); ENDSEG; COPYSEG 1 1 0 0 1 200 300 NO;");
        Assert.Contains("M200 700L300 700", shapes.Select(s => Value(s, "d")));
    }

    [Fact]
    public void TextCarriesItsContentAndPosition()
    {
        var document = Draw("CHARHEIGHT 50; TEXT (100,200) FINAL 'a < b & c';");
        var text = Assert.Single(document.Pictures[0].Texts);
        Assert.Equal("a < b & c", text.Value);
        Assert.Equal((100, 200, 50), (text.X, text.Y, text.Height));
        var element = Assert.Single(ToXml(document).Elements(Svg + "text"));
        Assert.Equal("a < b & c", element.Value);
        Assert.Equal(("100", "800"), (Value(element, "x"), Value(element, "y")));
    }

    [Fact]
    public void AnAppendedTextIsOneText()
    {
        var document = Draw("CHARHEIGHT 50; TEXT (100,200) NOTFINAL 'one '; TEXTCOLR 1; APNDTEXT FINAL 'two';");
        Assert.Equal("one two", document.Pictures[0].GetText().Trim());
    }

    [Fact]
    public void StructuresBecomeGroupsWithTheirAttributes()
    {
        const string Body = "BEGAPS 'pump' 'grobject' STLIST; APSATTR 'name' \"14 1 'The pump'\"; APSATTR 'linkuri' \"14 3 'https://example.com/a' 'A' ''\"; BEGAPSBODY; CIRCLE (500,500) 100; TEXT (0,0) FINAL 'inside'; ENDAPS;";
        var document = Draw(Body);
        var structure = Assert.Single(document.Pictures[0].AllStructures());
        Assert.Equal(("pump", "grobject", "The pump"), (structure.Id, structure.Type, structure.Name));
        Assert.Equal("https://example.com/a", Assert.Single(structure.Links).Uri);
        Assert.Same(structure, Assert.Single(document.Pictures[0].Texts).Structure);
        Assert.Empty(ToXml(document).Descendants(Svg + "a"));
        Assert.Single(ToXml(document, new CgmSvgOptions { IncludeLinks = true }).Descendants(Svg + "a"));
        Assert.Contains(ToXml(document).Descendants(Svg + "g"), g => Value(g, "id") == "pump");
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("  JaVaScRiPt:alert(1)")]
    [InlineData("data:text/html,x")]
    public void AScriptIsNeverALinkInTheSvg(string uri)
    {
        var document = Draw($"BEGAPS 'a' 'grobject' STLIST; APSATTR 'linkuri' \"14 3 '{uri}' 'A' ''\"; BEGAPSBODY; CIRCLE (500,500) 100; ENDAPS;");
        Assert.Empty(ToXml(document, new CgmSvgOptions { IncludeLinks = true }).Descendants(Svg + "a"));
    }

    [Fact]
    public void AMetricPictureHasAPhysicalSize()
    {
        var document = Draw("LINE (0,0) (1000,1000);", picture: "SCALEMODE METRIC 0.1;");
        Assert.Equal(0.1, document.Pictures[0].MillimetresPerUnit);
        Assert.Equal("100mm", Value(ToXml(document), "width"));
        Assert.Null(ToXml(document, new CgmSvgOptions { IncludePhysicalSize = false }).Attribute("width"));
    }
}
