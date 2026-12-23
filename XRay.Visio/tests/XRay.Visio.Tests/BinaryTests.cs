using System.Diagnostics;
using System.Xml.Linq;
using static XRay.Visio.Tests.TestBinary;

namespace XRay.Visio.Tests;

/// <summary>The binary format of Visio 5 to 2010.</summary>
public sealed class BinaryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The texts of a file of the corpus, or a skipped test; the folder "vsd" has the test files of libvisio and Apache POI.</summary>
    private static string Text(string file) => LoadFile(file).GetText(Token);

    private static VisioDocument LoadFile(string file) => VisioDocument.Load(File.ReadAllBytes(TestDocuments.FileOrSkip("vsd/" + file)), cancellationToken: Token);

    private static byte[] Drawing(params byte[][] shapes)
    {
        var file = new TestBinary();
        var size = file.Add(0x46, Records, PageSize(4, 3));
        var streams = shapes.Select((s, i) => file.Add(BitConverter.ToUInt32(s), Records, s)).ToArray();
        var page = file.Add(0x15, Tree, Pointers(null, [size, .. streams]));
        var pages = file.Add(0x27, Tree, Pointers(null, page));
        return file.Build(file.Add(0x14, Tree, Pointers(null, pages)));
    }

    [Fact]
    public void ReadsShapesAndGroups()
    {
        var data = Drawing(Shape(0x47, 1, None, 2, 1, 2, 1, "Group"), Shape(0x48, 2, 1, 0.5, 0.5, 1, 1, "Member ü 中"), Shape(0x48, 3, None, 3, 2, 1, 1, "Third"));
        Assert.True(VisioDocument.IsVisio(data));
        var document = VisioDocument.Load(data, cancellationToken: Token);
        var page = Assert.Single(document.Pages);
        Assert.Equal((4 * 72, 3 * 72), (page.Width, page.Height));
        Assert.Equal(["Group", "Third"], page.Shapes.Select(s => s.Text));
        var member = Assert.Single(page.Shapes[0].Children);
        Assert.Equal((2, "Member ü 中"), (member.Id, member.Text));
        Assert.Empty(document.Warnings);
        Assert.Contains("Third</text>", page.ToSvg(cancellationToken: Token), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    public void DrawsTheTextOfAGroupWhereItsSettingsSay(byte mode, bool drawn, bool behind)
    {
        // The text is two paragraphs; the line feed after the last one ends it and is no third.
        var svg = VisioDocument.Load(Drawing([.. Shape(0x47, 1, None, 2, 1, 2, 1, "Group\ntwo\n"), .. Record(0xBE, 1, 3, [1, mode, 6])], Shape(0x48, 2, 1, 0.5, 0.5, 1, 1, "Member\n")), cancellationToken: Token)
            .Pages[0].ToSvg(cancellationToken: Token);
        var member = svg.IndexOf(">Member</text>", StringComparison.Ordinal);
        Assert.True(member > 0);
        Assert.Equal(drawn, svg.Contains(">two</text>", StringComparison.Ordinal));
        if (drawn)
        {
            Assert.Equal(behind, svg.IndexOf(">Group</text>", StringComparison.Ordinal) < member);
        }
    }

    [Fact]
    public void DrawsAStraightLineForAConnectorWithoutGeometry()
    {
        var ends = Record(0x9D, 1, 3, Bytes((byte)65, 1.0, (byte)65, 1.0, (byte)65, 3.0, (byte)65, 2.0));
        var document = VisioDocument.Load(Drawing([.. Shape(0x48, 1, None, 2, 1.5, 2, 1, ""), .. ends]), cancellationToken: Token);
        var path = Assert.Single(XDocument.Parse(document.Pages[0].ToSvg(cancellationToken: Token)).Descendants(), e => e.Name.LocalName == "path");
        Assert.Equal("M72 144L216 72", path.Attribute("d")!.Value);
    }

    [Fact]
    public void DrawsAllShapesOfADrawingOfVersion5()
    {
        // Fifteen shapes: three groups of two boxes each, three lines across the page and three titles. The groups
        // draw nothing themselves, and there are no connectors, as in the thumbnail that Visio stored in the file.
        var document = LoadFile("v5_Connection_Types.vsd");
        var page = Assert.Single(document.Pages);
        Assert.Equal(15, page.AllShapes().Count());
        Assert.Equal([2, 2, 2, 0, 0, 0, 0, 0, 0], page.Shapes.Select(s => s.Children.Count));
        Assert.Equal(3, page.AllShapes().Count(s => s.IsConnector));
        var svg = XDocument.Parse(page.ToSvg(cancellationToken: Token));
        Assert.Equal(9, svg.Descendants().Count(e => e.Name.LocalName == "path" && e.Attribute("stroke") is not null));
        Assert.Equal(["Dynamic to Dynamic", "Dynamic to Static", "Static to Static"], page.Shapes.Select(s => s.Text).Where(t => t.Length > 0).Order());
        Assert.DoesNotContain(document.Warnings, w => w.Contains("draw nothing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("visio_with_embeded.vsd", false)]
    [InlineData("Visio11PlanWithDimensions.vsd", false)]
    [InlineData("44501b.vsd", true)]
    [InlineData("44501e.vsd", true)]
    public void SaysWhenShapesDrawNothing(string file, bool warned)
    {
        var document = LoadFile(file);
        document.Pages[0].ToSvg(cancellationToken: Token);
        Assert.Equal(warned, document.Warnings.Any(w => w.Contains("draw nothing", StringComparison.Ordinal)));
    }

    [Fact]
    public void DrawsTheSameAsTheXmlFileOfTheSameDrawing()
    {
        // Visio 2003 saved this drawing in all of its formats. In the binary one a transparency is a byte.
        var binary = Svg("vsd/pronom-visio2003.vsd");
        Assert.Equal(Svg("vsdx/pronom-visio2003.vdx"), binary);
        Assert.Equal(Svg("vsd/pronom-visio2003.vss"), binary);
        Assert.Equal(Svg("vsd/pronom-visio2003.vst"), binary);

        static string Svg(string file) => VisioDocument.Load(File.ReadAllBytes(TestDocuments.FileOrSkip(file)), cancellationToken: Token).Pages[0].ToSvg(cancellationToken: Token)
            .Replace("\"0.25098\"", "\"0.25\"", StringComparison.Ordinal).Replace("\"0.251\"", "\"0.25\"", StringComparison.Ordinal);
    }

    [Fact]
    public void EndsCycles()
    {
        // Groups that hold each other, and one that holds itself.
        var groups = VisioDocument.Load(Drawing(Shape(0x47, 1, 2, 1, 1, 1, 1, "a"), Shape(0x47, 2, 1, 1, 1, 1, 1, "b"), Shape(0x47, 3, 3, 1, 1, 1, 1, "c")), cancellationToken: Token);
        Assert.Equal(["a", "b", "c"], groups.Pages[0].AllShapes().Select(s => s.Text).Order());

        // A stream whose pointers lead back to it, many times.
        var file = new TestBinary();
        var self = new Pointer(0x27, file.Length, 28 + (18 * 1000), Tree);
        file.Add(0x27, Tree, Pointers(null, [.. Enumerable.Repeat(self, 1000)]));
        var watch = Stopwatch.StartNew();
        Assert.Empty(VisioDocument.Load(file.Build(self), cancellationToken: Token).Pages);

        // Streams nested deeper than any program writes them.
        file = new TestBinary();
        var inner = file.Add(0x15, Tree, Pointers(null));
        for (var i = 0; i < 20_000; i++)
        {
            inner = file.Add(0x27, Tree, Pointers(null, inner));
        }

        var document = VisioDocument.Load(file.Build(inner), cancellationToken: Token);
        Assert.Contains(document.Warnings, w => w.Contains("nested", StringComparison.Ordinal));
        Assert.True(watch.Elapsed.TotalSeconds < 10);
    }

    [Fact]
    public void RefusesWhatItCannotRead()
    {
        var file = new TestBinary(version: 7);
        Assert.Throws<VisioFormatException>(() => VisioDocument.Load(file.Build(file.Add(0x14, Tree, Pointers(null))), cancellationToken: Token));
        file = new TestBinary();
        Assert.Throws<VisioFormatException>(() => VisioDocument.Load(file.Build(new Pointer(0x14, 1 << 30, 100, Tree)), cancellationToken: Token));

        // More pointers than the stream has.
        var page = file.Add(0x15, Tree, Pointers(null));
        Assert.Empty(VisioDocument.Load(file.Build(file.Add(0x14, Tree, Pointers(0x7FFFFFFF, page))), cancellationToken: Token).Pages);

        // The pictures of one stream, counted each time a pointer leads to it.
        file = new TestBinary();
        var picture = file.Add(0x0C, Records, new byte[1 << 20]);
        var data = file.Build(file.Add(0x14, Tree, Pointers(null, [.. Enumerable.Repeat(picture, 5000)])));
        Assert.Throws<VisioFormatException>(() => VisioDocument.Load(data, new VisioLoadOptions { MaxDecompressedSize = 100 << 20 }, Token));
    }

    [Theory]
    [InlineData("Visio5TextFieldsWithUnits.vsd")]
    [InlineData("Visio6TextFieldsWithUnits.vsd")]
    public void OldVersionsHaveTheSameText(string file)
    {
        var text = Text(file);
        Assert.Contains("Text with [cm] units 1.0 cm", text, StringComparison.Ordinal);
        Assert.Contains("Number 1 formatted as degree 57.3 deg", text, StringComparison.Ordinal);
        Assert.Contains("1 elapsed minute 1 em.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Visio11TextFieldsWithUnits.vsd", "Number 1  with unit [mm] 1 mm", "Number 1 with [%] unit 1%", "Didots 1 d", "1 Ciceros 1 c", "1 sq Feet 1 ft^2", "1 Acre 1 acres", "1 miles 1 mi")]
    [InlineData("tdf76829-numeric-format.vsd", "Number of lines, percentage format: 100.00%", "Creation date, generic: 7/6/2019", "Upper case: BARTOSZ KOSIOREK", "lower case: bartosz kosiorek")]
    [InlineData("tdf76829-datetime-format.vsd", "Wednesday, 30. November 2005", "15/10/2003", "20. Oct. 2003 - 20. Oct. 2005")]
    [InlineData("Visio11PlanWithDimensions.vsd", "Geometry Height (Feet & Inches): 20' 6.000\"", "5'-10 1/8\"", "25'-0\"")]
    [InlineData("Visio11TextFieldsWithAngle.vsd", "GeometryAngleRadians -0.5236 rad", "GeometryAngleDegrees -30 deg")]
    public void ShowsFields(string file, params string[] expected)
    {
        var text = Text(file);
        Assert.All(expected, e => Assert.Contains(e, text, StringComparison.Ordinal));
    }

    [Fact]
    public void ReadsConnectorsAndProperties()
    {
        var lines = LoadFile("Visio11FormatLine.vsd");
        Assert.True(lines.Pages[0].Connections.Count > 40);
        var document = LoadFile("Test_Visio-Some_Random_Text.vsd");
        Assert.Contains("Some random text, on a page", document.GetText(Token), StringComparison.Ordinal);
        Assert.NotNull(document.Properties.Author ?? document.Properties.Title);
        Assert.True(LoadFile("SimpleMacro.vsd").HasMacros);
        Assert.False(document.HasMacros);
    }

    [Fact]
    public void DrawsThePreviewsOfEmbeddedObjects()
    {
        var document = LoadFile("visio_with_embeded.vsd");
        var svg = document.Pages[0].ToSvg(cancellationToken: Token);
        Assert.Contains("<image", svg, StringComparison.Ordinal);
        Assert.True(svg.Split("<path").Length > 100);
        Assert.Contains("ahorse", document.GetText(Token) + svg, StringComparison.Ordinal);
    }

    [Fact]
    public void SurvivesMutatedRecords()
    {
        // Uncompressed, so that a change reaches the record it is made in.
        var data = Drawing(Shape(0x47, 1, None, 2, 1, 2, 1, "Group"), Shape(0x48, 2, 1, 0.5, 0.5, 1, 1, "Member"), Shape(0x4E, 3, None, 3, 2, 1, 1, "Third"));
        var random = new Random(11);
        uint[] types = [0x0C, 0x15, 0x16, 0x1F, 0x2D, 0x34, 0x65, 0x6C, 0x85, 0x86, 0x87, 0x88, 0x8F, 0x90, 0x94, 0x95, 0x98, 0xA1, 0xA4, 0xA6, 0xA7, 0xA8, 0xC1, 0xC3, 0xC9, 0xD1, 0xD7];
        for (var round = 0; round < 3000; round++)
        {
            var copy = (byte[])data.Clone();
            copy[0x1A] = round % 4 == 0 ? (byte)5 : round % 4 == 1 ? (byte)6 : (byte)11;
            for (var i = 0; i <= round % 6; i++)
            {
                copy[random.Next(0x24, copy.Length)] = (byte)random.Next(256);
            }

            if (round % 2 == 0 && copy.AsSpan().LastIndexOf((byte)0x9B) is > 0 and var record)
            {
                copy[record] = (byte)types[random.Next(types.Length)];
            }

            try
            {
                var document = VisioDocument.Load(copy, new VisioLoadOptions { MaxShapes = 1000, MaxCells = 100_000, MaxDecompressedSize = 10 << 20 }, Token);
                _ = document.GetText(Token);
                document.WritePdf(Stream.Null, new VisioPdfOptions { MaxPages = 1 }, Token);
            }
            catch (VisioFormatException)
            {
            }
        }
    }
}
