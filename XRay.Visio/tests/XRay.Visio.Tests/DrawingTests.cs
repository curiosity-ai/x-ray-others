using System.Text;
using System.Xml.Linq;
using XRay.Pdf;
using XRay.Pdf.Graphics;
using XRay.Visio.Internal;
using static XRay.Visio.Tests.TestPackage;

namespace XRay.Visio.Tests;

public sealed class DrawingTests
{
    private const string Line = "<Section N='Geometry' IX='0'><Cell N='NoFill' V='1'/><Row T='RelMoveTo' IX='1'><Cell N='X' V='0'/><Cell N='Y' V='0'/></Row><Row T='RelLineTo' IX='2'><Cell N='X' V='1'/><Cell N='Y' V='0'/></Row></Section>";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static List<DrawItem> Items(VisioDocument document, int page = 0)
    {
        using var pdf = FontSet.CreateEngine([]).Create();
        var context = document.NewContext(Token);
        return document.Pages[page].Draw(new SceneBuilder(document.Data, new FontSet(pdf), context), true, context).Items;
    }

    private static Box Bounds(string shapes, string sheet = "") => Items(Load(shapes, sheet)).OfType<PathItem>().First().Path.Bounds()!.Value;

    private static void Same(Box box, double left, double top, double right, double bottom)
    {
        Assert.Equal(left, box.Left, 2);
        Assert.Equal(top, box.Top, 2);
        Assert.Equal(right, box.Right, 2);
        Assert.Equal(bottom, box.Bottom, 2);
    }

    [Fact]
    public void PlacesAShapeFromTheLowerLeftCorner() => Same(Bounds(Shape(1, 2, 1, 2, 1, Rectangle())), 72, 180, 216, 252);

    [Fact]
    public void AppliesTheScaleOfThePage()
    {
        // One inch on the page stands for ten in the drawing.
        var document = Load(Shape(1, 20, 10, 20, 10, Rectangle()), Cells(("PageWidth", 80), ("PageHeight", 40), ("PageScale", 1), ("DrawingScale", 10)));
        Assert.Equal(576, document.Pages[0].Width, 6);
        Same(Items(document).OfType<PathItem>().First().Path.Bounds()!.Value, 72, 180, 216, 252);
        Assert.Equal(144, document.Pages[0].Shapes[0].Width, 6);
    }

    [Fact]
    public void TurnsAndFlipsAroundThePin()
    {
        Same(Bounds(Shape(1, 2, 2, 2, 1, Cells(("Angle", Math.PI / 2)) + Rectangle())), 108, 72, 180, 216);

        // A line that starts at the lower left starts at the lower right when it is flipped.
        var start = Items(Load(Shape(1, 2, 1, 2, 1, Cells(("FlipX", 1), ("LinePattern", 1)) + Line))).OfType<PathItem>().First().Path.Points[0];
        Assert.Equal((216.0, 252.0), (Math.Round(start.X, 3), Math.Round(start.Y, 3)));
    }

    [Fact]
    public void PlacesTheMembersOfAGroupInIt()
    {
        var inner = Shape(2, 0.5, 0.5, 1, 1, Rectangle());
        Same(Bounds(Shape(1, 3, 2, 2, 1, Cells(("Angle", Math.PI)) + $"<Shapes>{inner}</Shapes>", "Type='Group'")), 216, 108, 288, 180);
    }

    [Fact]
    public void DerivesAConnectorFromItsEnds()
    {
        var document = Load("<Shape ID='1' Type='Shape'>" + Cells(("BeginX", 1), ("BeginY", 1), ("EndX", 4), ("EndY", 1), ("LinePattern", 1)) + Line + "</Shape>");
        Assert.True(document.Pages[0].Shapes[0].IsConnector);
        var points = Items(document).OfType<PathItem>().First().Path.Points;
        Assert.Equal((72.0, 216.0), (Math.Round(points[0].X, 3), Math.Round(points[0].Y, 3)));
        Assert.Equal((288.0, 216.0), (Math.Round(points[1].X, 3), Math.Round(points[1].Y, 3)));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("<Section N='Geometry' IX='0' Del='1'/>", false)]
    [InlineData("<Section N='Geometry' IX='0'><Cell N='NoShow' V='1'/></Section>", false)]
    public void DrawsAStraightLineForAConnectorWithoutGeometry(string section, bool drawn)
    {
        // Pin, size and flip are what Visio writes beside the ends; the line follows the ends alone.
        var document = Load(Shape(1, 2.5, 1.5, 3, 1, Cells(("BeginX", 4), ("BeginY", 2), ("EndX", 1), ("EndY", 1), ("FlipX", 1), ("LinePattern", 1), ("EndArrow", 4)) + section));
        var items = Items(document).OfType<PathItem>().ToList();
        Assert.Equal(drawn, items.Count > 0);
        if (drawn)
        {
            var points = items[0].Path.Points;
            Assert.Equal((288.0, 144.0), (Math.Round(points[0].X, 3), Math.Round(points[0].Y, 3)));
            Assert.True(items.Count > 1, "The arrowhead is missing.");
            Assert.Null(items[0].Fill);
            Assert.InRange(items[1].Path.Bounds()!.Value.Left, 71, 73);
        }
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("<Cell N='LinePattern' V='0'/><Cell N='FillPattern' V='0'/>#", 0)]
    [InlineData("<Section N='Geometry' IX='0'><Cell N='NoShow' V='1'/></Section>", 0)]
    [InlineData("<Text>seen</Text>", 0)]
    public void WarnsOnceAboutShapesWithNothingToDraw(string content, int warnings)
    {
        content = content.Replace("#", Rectangle(), StringComparison.Ordinal);
        var document = Load(Shape(1, 2, 2, 1, 1, content) + Shape(2, 4, 2, 1, 1, content));
        document.Pages[0].ToSvg(cancellationToken: Token);
        Assert.Equal(warnings, document.Warnings.Count(w => w.Contains("draw nothing", StringComparison.Ordinal)));
    }

    [Fact]
    public void InheritsFromTheMasterAndItsMembers()
    {
        var master = Shape(5, 1, 1, 2, 2, Cells(("FillPattern", 1), ("FillForegnd", "#112233")) + "<Text>Master text</Text><Shapes>" + Shape(6, 1, 1, 1, 1, Cells(("FillForegnd", "#445566")) + Rectangle() + "<Text>Member</Text>") + Shape(7, 1, 1, 1, 1, "<Text>Second</Text>") + "</Shapes>", "Type='Group'");
        var page = "<Shape ID='1' Type='Group' Master='3'>" + Cells(("PinX", 4), ("PinY", 2)) + "<Text>Own text</Text><Shapes><Shape ID='2' MasterShape='6'><Text>Changed</Text></Shape></Shapes></Shape>";
        var document = VisioDocument.Load(new TestPackage().Master(3, "Box", master).Page(page).Build(), cancellationToken: Token);
        Assert.Equal("Own text\nChanged\nSecond", document.Pages[0].GetText(Token));
        Assert.Equal("Box", document.Pages[0].Shapes[0].MasterName);
        Assert.Contains("#445566", document.Pages[0].ToSvg(cancellationToken: Token), StringComparison.Ordinal);
    }

    [Fact]
    public void TakesCellsFromStyleSheets()
    {
        var package = new TestPackage { Document = $"<StyleSheets><StyleSheet ID='0' Name='No Style'>{Cells(("LineColor", "#000000"), ("LinePattern", 1), ("FillPattern", 1), ("FillForegnd", "#ffffff"))}</StyleSheet><StyleSheet ID='1' Name='Blue' LineStyle='0' FillStyle='0' TextStyle='0'>{Cells(("FillForegnd", "#0000ff"))}</StyleSheet><StyleSheet ID='2' Name='Red' LineStyle='0' FillStyle='0' TextStyle='0'>{Cells(("LineColor", "#ff0000"))}</StyleSheet></StyleSheets>" };
        var svg = VisioDocument.Load(package.Page(Shape(1, 2, 2, 1, 1, Rectangle(), "Type='Shape' LineStyle='2' FillStyle='1' TextStyle='0'")).Build(), cancellationToken: Token).Pages[0].ToSvg(cancellationToken: Token);
        Assert.Contains("fill=\"#0000ff\"", svg, StringComparison.Ordinal);
        Assert.Contains("stroke=\"#ff0000\"", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesOutWhatIsNotShown()
    {
        var layers = "<Section N='Layer'><Row IX='0'><Cell N='Name' V='Shown'/><Cell N='Visible' V='1'/></Row><Row IX='1'><Cell N='Name' V='Hidden'/><Cell N='Visible' V='0'/></Row></Section>";
        var document = Load(
            Shape(1, 1, 1, 1, 1, Cells(("LayerMember", "1")) + Rectangle())
            + Shape(2, 1, 1, 1, 1, Cells(("LayerMember", "0;1"), ("HideText", 1)) + "<Text>hidden text</Text>")
            + Shape(3, 1, 1, 1, 1, Rectangle(Cells(("NoShow", 1))))
            + Shape(4, 1, 1, 1, 1, Rectangle(Cells(("NoFill", 1), ("NoLine", 1))))
            + Shape(5, 1, 1, 1, 1, Cells(("FillPattern", 0), ("LinePattern", 0)) + Rectangle())
            + Shape(6, 1, 1, 1, 1, Rectangle(), "Type='Guide'"),
            layers);
        Assert.Empty(Items(document));
        Assert.Equal(["Shown", "Hidden"], document.Pages[0].Layers.Select(l => l.Name));
        Assert.Equal(["Shown", "Hidden"], document.Pages[0].Shapes[1].Layers.Select(l => l.Name));
        Assert.Contains("hidden text", document.GetText(Token), StringComparison.Ordinal);
    }

    [Fact]
    public void DrawsBackgroundPagesFirst()
    {
        var bytes = new TestPackage()
            .Page(Shape(1, 1, 1, 1, 1, "<Text>front</Text>"), attributes: "BackPage='1'")
            .Page(Shape(1, 1, 1, 1, 1, "<Text>behind</Text>"), attributes: "Background='1' BackPage='2'")
            .Page(Shape(1, 1, 1, 1, 1, "<Text>last</Text>"), attributes: "Background='1' BackPage='1'")
            .Build();
        var document = VisioDocument.Load(bytes, cancellationToken: Token);
        Assert.Single(document.Pages);
        Assert.Equal(2, document.BackgroundPages.Count);
        Assert.Equal(["last", "behind", "front"], Items(document).OfType<TextItem>().Select(t => t.Text));
        _ = document.ToPdf(cancellationToken: Token);
        Assert.Contains(document.Warnings, w => w.Contains("refer to each other", StringComparison.Ordinal));
        Assert.DoesNotContain("behind", document.Pages[0].ToSvg(new VisioSvgOptions { IncludeBackgroundPages = false }, Token), StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesHiddenPagesOutOfThePdf()
    {
        var document = VisioDocument.Load(new TestPackage().Page("").Page("", Cells(("UIVisibility", 1))).Build(), cancellationToken: Token);
        Assert.True(document.Pages[1].IsHidden);
        Assert.Equal(1, PageCount(document.ToPdf(cancellationToken: Token)));
        Assert.Equal(2, PageCount(document.ToPdf(new VisioPdfOptions { IncludeHiddenPages = true }, Token)));

        static int PageCount(byte[] pdf)
        {
            using var document = new PdfEngine().Open(pdf);
            return document.Pages.Count;
        }
    }

    [Fact]
    public void WrapsAlignsAndNumbersText()
    {
        var document = Load(Shape(1, 2, 2, 1, 1, Cells(("VerticalAlign", 0)) + $"<Section N='Character'><Row IX='0'>{Cells(("Size", 0.1667), ("Font", "Arial"))}</Row></Section><Section N='Paragraph'><Row IX='0'>{Cells(("HorzAlign", 2))}</Row></Section><Text><pp IX='0'/>one two three four</Text>"));
        var lines = Items(document).OfType<TextItem>().ToList();
        Assert.Equal(["one two", "three four"], lines.Select(l => l.Text.Trim()));
        Assert.True(lines[1].Matrix.F > lines[0].Matrix.F);
        foreach (var line in lines.Skip(1))
        {
            // The right margin is 4 points.
            Assert.Equal(180 - 4, line.Matrix.E + (line.Width * line.Stretch), 1);
        }
    }

    [Fact]
    public void KeepsFieldsAndFormattedStretchesInOrder()
    {
        var document = Load(Shape(1, 2, 2, 3, 1, "<Section N='Character'><Row IX='0'><Cell N='Style' V='0'/></Row><Row IX='1'><Cell N='Style' V='1'/></Row></Section><Text><cp IX='0'/>Total: <fld IX='0'>12 kg</fld><cp IX='1'/> net\nsecond\n</Text>"));
        Assert.Equal("Total: 12 kg net\nsecond", document.Pages[0].Shapes[0].Text);
        Assert.Contains(Items(document).OfType<TextItem>(), t => t.Face.Bold && t.Text.Contains("net", StringComparison.Ordinal));
    }

    [Fact]
    public void EscapesEverythingInTheSvg()
    {
        var link = "<Section N='Hyperlink'><Row N='Row_1'><Cell N='Address' V='https://example.org/?a=1&amp;b=&quot;&gt;&lt;x'/><Cell N='Description' V='&lt;b&gt;'/></Row></Section>";
        var svg = Svg(Shape(1, 2, 2, 3, 1, link + "<Section N='Character'><Row IX='0'><Cell N='Font' V='A\"&gt;&lt;script&gt;;}\\'/></Row></Section><Text>&lt;script&gt;alert(1)&lt;/script&gt; &amp;amp; \"q\"</Text>") + Shape(2, 5, 2, 1, 1, Rectangle()));
        var root = XDocument.Parse(svg).Root!;
        Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName is "script" or "b" or "x");
        Assert.Contains(root.Descendants(), e => e.Name.LocalName == "a" && ((string?)e.Attribute("href"))!.StartsWith("https://example.org/", StringComparison.Ordinal));
        Assert.Contains("alert(1)", string.Concat(root.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://example.org/a b", true)]
    [InlineData("http://example.org", true)]
    [InlineData("mailto:a@example.org", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(" JaVaScRiPt:alert(1)", false)]
    [InlineData("data:text/html,x", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("other.vsdx", false)]
    [InlineData("//example.org/x", false)]
    [InlineData("vbscript:x", false)]
    public void WritesSafeLinksOnly(string address, bool written)
    {
        var document = Load(Shape(1, 2, 2, 3, 1, $"<Section N='Hyperlink'><Row N='Row_1'><Cell N='Address' V='{address}'/></Row></Section>" + Rectangle()));
        Assert.Equal(written, document.Pages[0].ToSvg(cancellationToken: Token).Contains("<a ", StringComparison.Ordinal));
        Assert.Equal(address, document.Pages[0].Shapes[0].Hyperlinks[0].Address);
        Assert.Equal(written, Encoding.Latin1.GetString(document.ToPdf(cancellationToken: Token)).Contains("/URI", StringComparison.Ordinal));
    }

    [Fact]
    public void LinksBetweenPages()
    {
        var link = Shape(1, 2, 2, 3, 1, "<Section N='Hyperlink'><Row N='Row_1'><Cell N='SubAddress' V='Second'/></Row></Section>" + Rectangle());
        var document = VisioDocument.Load(new TestPackage().Page(link).Page("", attributes: "Name='Second'").Build(), cancellationToken: Token);
        Assert.DoesNotContain("<a ", document.Pages[0].ToSvg(cancellationToken: Token), StringComparison.Ordinal);
        Assert.Contains("href=\"page2.svg\"", document.Pages[0].ToSvg(new VisioSvgOptions { PageLink = p => $"page{p.Index + 1}.svg" }, Token), StringComparison.Ordinal);
        Assert.DoesNotContain("<a ", document.Pages[0].ToSvg(new VisioSvgOptions { PageLink = _ => "javascript:x" }, Token), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsShapeDataCommentsAndConnections()
    {
        var package = new TestPackage
        {
            DocumentRelationships = "<Relationship Id='rId9' Type='http://schemas.microsoft.com/visio/2010/relationships/comments' Target='comments.xml'/>",
            RootRelationships = "<Relationship Id='rId2' Type='http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties' Target='docProps/core.xml'/><Relationship Id='rId3' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties' Target='docProps/app.xml'/><Relationship Id='rId4' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties' Target='docProps/custom.xml'/>",
        };
        package.Parts["visio/comments.xml"] = "<Comments xmlns='http://schemas.microsoft.com/office/visio/2012/main'><AuthorList><AuthorEntry ID='1' Name='Ann' Initials='A'/></AuthorList><CommentList><CommentEntry AuthorID='1' PageID='0' ShapeID='1' Date='2024-02-03T04:05:06Z' CommentID='1'>First</CommentEntry><CommentEntry AuthorID='1' PageID='0' CommentID='2'>Second</CommentEntry></CommentList></Comments>"u8.ToArray();
        package.Parts["docProps/core.xml"] = "<cp:coreProperties xmlns:cp='c' xmlns:dc='d' xmlns:dcterms='t'><dc:title>The title</dc:title><dc:creator>Ann</dc:creator><dcterms:created>2024-01-02T03:04:05Z</dcterms:created></cp:coreProperties>"u8.ToArray();
        package.Parts["docProps/app.xml"] = "<Properties><Company>Acme</Company><Application>Microsoft Visio</Application></Properties>"u8.ToArray();
        package.Parts["docProps/custom.xml"] = "<Properties xmlns:vt='v'><property name='Project'><vt:lpwstr>X</vt:lpwstr></property></Properties>"u8.ToArray();
        var data = "<Section N='Property'><Row N='Cost'><Cell N='Label' V='Unit cost'/><Cell N='Value' V='12.5'/></Row><Row N='Due'><Cell N='Type' V='5'/><Cell N='Value' V='45000'/><Cell N='Invisible' V='1'/></Row></Section>";
        var document = VisioDocument.Load(package.Page(Shape(1, 1, 1, 1, 1, data)).Build(), cancellationToken: Token);
        var page = document.Pages[0];
        Assert.Equal([new VisioShapeData("Cost", "Unit cost", "12.5", "", false), new VisioShapeData("Due", "Due", "2023-03-15", "", true)], page.Shapes[0].Data);
        Assert.Equal([new VisioComment("Ann", new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.Zero), "First", 1), new VisioComment("Ann", null, "Second", null)], page.Comments);
        Assert.Equal(("The title", "Ann", "Acme"), (document.Properties.Title, document.Properties.Author, document.Properties.Company));
        Assert.Equal("X", document.Properties.Custom["Project"]);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), document.Properties.Created);
        using var pdf = new PdfEngine().Open(document.ToPdf(cancellationToken: Token));
        Assert.Equal("The title", pdf.Properties.Title);
    }

    [Fact]
    public void ReadsVisio2003Xml()
    {
        const string Drawing = """
            <?xml version='1.0' encoding='utf-8'?><VisioDocument xmlns='urn:schemas-microsoft-com:visio:2003/core'><DocumentProperties><Title>Old</Title><Creator>Ann</Creator><TimeCreated>2004-05-06T07:08:09</TimeCreated></DocumentProperties>
            <Colors><ColorEntry IX='30' RGB='#ABCDEF'/></Colors><FaceNames><FaceName ID='4' Name='Arial'/></FaceNames>
            <StyleSheets><StyleSheet ID='0' NameU='No Style'><Line><LineWeight>0.01</LineWeight><LineColor>0</LineColor><LinePattern>1</LinePattern></Line><Fill><FillForegnd>1</FillForegnd><FillPattern>1</FillPattern></Fill></StyleSheet></StyleSheets>
            <Masters><Master ID='2' NameU='Box'><PageSheet/><Shapes><Shape ID='5' Type='Shape' LineStyle='0' FillStyle='0' TextStyle='0'><XForm><PinX>1</PinX><PinY>1</PinY><Width>2</Width><Height>1</Height><LocPinX F='Width*0.5'>1</LocPinX><LocPinY F='Height*0.5'>0.5</LocPinY></XForm><Geom IX='0'><NoFill>0</NoFill><MoveTo IX='1'><X F='Width*0'>0</X><Y F='Height*0'>0</Y></MoveTo><LineTo IX='2'><X F='Width*1'>2</X><Y F='Height*0'>0</Y></LineTo><LineTo IX='3'><X F='Width*1'>2</X><Y F='Height*1'>1</Y></LineTo><LineTo IX='4'><X F='Geometry1.X1'>0</X><Y F='Geometry1.Y1'>0</Y></LineTo></Geom></Shape></Shapes></Master></Masters>
            <Pages><Page ID='0' NameU='First'><PageSheet><PageProps><PageWidth Unit='IN'>8</PageWidth><PageHeight>4</PageHeight></PageProps></PageSheet><Shapes><Shape ID='1' Type='Shape' Master='2'><XForm><PinX>4</PinX><PinY>2</PinY></XForm><Fill><FillForegnd>30</FillForegnd></Fill><Char IX='0'><Font>4</Font><Size>0.2</Size><Style>1</Style></Char><Prop ID='1' NameU='Cost'><Value Unit='STR'>7</Value><Label>Price</Label></Prop><Text><cp IX='0'/>Hello
            </Text></Shape></Shapes><Connects><Connect FromSheet='9' FromCell='BeginX' ToSheet='1' ToCell='PinX'/><Connect FromSheet='9' FromCell='EndX' ToSheet='3'/></Connects></Page></Pages></VisioDocument>
            """;
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
        {
            var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(encoding == Encoding.UTF8 ? Drawing : Drawing.Replace("utf-8", "utf-16", StringComparison.Ordinal))).ToArray();
            Assert.True(VisioDocument.IsVisio(bytes));
            var document = VisioDocument.Load(bytes, cancellationToken: Token);
            Assert.Empty(document.Warnings);
            Assert.Equal((VisioFileFormat.Xml, "Old", "Ann"), (document.Format, document.Properties.Title, document.Properties.Author));
            var page = document.Pages[0];
            Assert.Equal("Hello", page.GetText(Token));
            Assert.Equal([new VisioConnection(9, 1, 3)], page.Connections);
            Assert.Equal([new VisioShapeData("Cost", "Price", "7", "", false)], page.Shapes[0].Data);
            var items = Items(document);
            Same(items.OfType<PathItem>().First().Path.Bounds()!.Value, 216, 108, 360, 180);
            Assert.Equal("#abcdef", ((SolidPaint)items.OfType<PathItem>().First().Fill!).Colour.Hex, ignoreCase: true);
            Assert.True(items.OfType<TextItem>().Single().Face.Bold);
            Assert.Equal(14.4, items.OfType<TextItem>().Single().Size, 3);
        }
    }

    [Fact]
    public void WritesAStencilAsItsMasters()
    {
        var document = VisioDocument.Load(new TestPackage().Master(1, "One", Shape(1, 1, 1, 1, 1, Rectangle())).Master(2, "Two", Shape(1, 1, 1, 2, 1, Rectangle())).Build(), cancellationToken: Token);
        using var pdf = new PdfEngine().Open(document.ToPdf(cancellationToken: Token));
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(144 + 8 + 0.72, pdf.Pages[1].MediaBox.Width, 1);
        Assert.Contains("<path", document.Masters[0].ToSvg(cancellationToken: Token), StringComparison.Ordinal);
    }

    [Fact]
    public void ShowsPicturesAndCropsThem()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var package = new TestPackage();
        package.Parts["visio/media/image1.png"] = png;
        var picture = Shape(1, 2, 2, 1, 1, Cells(("ImgOffsetX", -0.5), ("ImgOffsetY", 0), ("ImgWidth", 2), ("ImgHeight", 1)) + "<ForeignData ForeignType='Bitmap' CompressionType='PNG'><Rel r:id='rId1'/></ForeignData>", "Type='Foreign'");
        var document = VisioDocument.Load(package.Page(picture, relationships: "<Relationship Id='rId1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/image' Target='../media/image1.png'/>").Build(), cancellationToken: Token);
        var svg = document.Pages[0].ToSvg(cancellationToken: Token);
        Assert.Contains("data:image/png;base64," + Convert.ToBase64String(png), svg, StringComparison.Ordinal);
        Assert.Contains("clip-path", svg, StringComparison.Ordinal);
        Assert.True(document.Pages[0].Shapes[0].IsPicture);
        Assert.Contains("/Image", Encoding.Latin1.GetString(document.ToPdf(cancellationToken: Token)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(204, "двадцать", new byte[] { 0xE4, 0xE2, 0xE0, 0xE4, 0xF6, 0xE0, 0xF2, 0xFC })]
    [InlineData(134, "流程", new byte[] { 0xC1, 0xF7, 0xB3, 0xCC })]
    [InlineData(0, "déjà", new byte[] { 0x64, 0xE9, 0x6A, 0xE0 })]
    public void ReadsTheTextOfMetafilesInTheCharacterSetOfItsFont(byte charset, string expected, byte[] text)
    {
        byte[] font = [0xF4, 0xFF, .. new byte[11], charset, 0, 0, 0, 0, .. "Arial"u8, 0];
        byte[] metafile =
        [
            0xD7, 0xCD, 0xC6, 0x9A, 0, 0, 0, 0, 0, 0, 100, 0, 50, 0, 96, 0, 0, 0, 0, 0, 0, 0,
            1, 0, 9, 0, 0, 3, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
            .. Record(0x020B, 0, 0, 0, 0), .. Record(0x020C, 50, 0, 100, 0), .. Record(0x02FB, font), .. Record(0x012D, 0, 0),
            .. Record(0x0521, [(byte)text.Length, 0, .. text, 10, 0, 10, 0]), .. Record(0),
        ];
        var package = new TestPackage();
        package.Parts["visio/media/image1.wmf"] = metafile;
        var picture = Shape(1, 2, 2, 2, 1, "<ForeignData ForeignType='MetaFile'><Rel r:id='rId1'/></ForeignData>", "Type='Foreign'");
        var document = VisioDocument.Load(package.Page(picture, relationships: "<Relationship Id='rId1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/image' Target='../media/image1.wmf'/>").Build(), cancellationToken: Token);
        Assert.Contains(expected + "</text>", document.Pages[0].ToSvg(cancellationToken: Token), StringComparison.Ordinal);

        static byte[] Record(ushort function, params byte[] data) => [.. BitConverter.GetBytes(3 + (data.Length / 2)), .. BitConverter.GetBytes(function), .. data];
    }

    [Fact]
    public void PdfTextCanBeRead()
    {
        var document = Load(Shape(1, 2, 3, 3, 1, "<Text>Hello world</Text>") + Shape(2, 2, 1, 3, 1, "<Text>审批流程</Text>"));
        foreach (var fonts in new IReadOnlyList<string>?[] { null, [] })
        {
            // Without fonts for Chinese the characters are there all the same.
            using var pdf = new PdfEngine(new PdfOptions().UsePredefinedCMaps()).Open(document.ToPdf(new VisioPdfOptions { FontDirectories = fonts }, Token));
            var text = pdf.Pages[0].ExtractText().PlainText;
            Assert.Contains("Hello world", text, StringComparison.Ordinal);
            Assert.Contains("审批流程", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void GeometryFollowsTheSpecification()
    {
        // An arc with a bow of 0.5 over a chord of 1 is a half circle.
        static string Row(int index, string type, params (string, object)[] cells) => $"<Row T='{type}' IX='{index}'>{Cells(cells)}</Row>";
        static Box Of(string rows) => Bounds(Shape(1, 2, 2, 2, 2, Cells(("LinePattern", 1)) + $"<Section N='Geometry' IX='0'><Cell N='NoFill' V='1'/>{rows}</Section>"));
        Same(Of(Row(1, "MoveTo", ("X", 0), ("Y", 1)) + Row(2, "ArcTo", ("X", 1), ("Y", 1), ("A", 0.5))), 72, 144, 144, 180);
        Same(Of(Row(1, "Ellipse", ("X", 1), ("Y", 1), ("A", 2), ("B", 1), ("C", 1), ("D", 1.5))), 72, 108, 216, 180);
        Same(Of(Row(1, "RelMoveTo", ("X", 0), ("Y", 0)) + Row(2, "RelLineTo", ("X", 1), ("Y", 1))), 72, 72, 216, 216);
        Same(Of(Row(1, "MoveTo", ("X", 0), ("Y", 1)) + Row(2, "EllipticalArcTo", ("X", 2), ("Y", 1), ("A", 1), ("B", 1.5), ("C", 0), ("D", 2))), 72, 108, 216, 144);
        Same(Of(Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "PolylineTo", ("X", 2), ("Y", 0), ("A", "POLYLINE(0,0,0.5,1)"))), 72, 72, 216, 216);

        // One cubic segment: its control points at height 2 lift the curve to 1.5.
        Same(Of(Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "NURBSTo", ("X", 2), ("Y", 0), ("A", 0), ("B", 1), ("C", 0), ("D", 1), ("E", "NURBS(1,3,0,0,0,1,0,1,1,1,0,1)"))), 72, 108, 216, 216);
    }
}
