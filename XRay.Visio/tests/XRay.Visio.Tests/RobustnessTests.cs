using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using static XRay.Visio.Tests.TestPackage;

namespace XRay.Visio.Tests;

public sealed class RobustnessTests
{
    private static readonly VisioLoadOptions Limits = new() { MaxShapes = 20_000, MaxCells = 1_000_000, MaxDrawItems = 20_000, MaxDecompressedSize = 64 << 20, MaxPartSize = 32 << 20, MaxImagePixels = 4_000_000 };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Files => ["sink", .. TestDocuments.Files("vsdx", ".vsdx", ".vsdm", ".vdx", ".vsx", ".vtx"), .. TestDocuments.Files("vsd", ".vsd", ".vss", ".vst")];

    private static byte[] Bytes(string file) => file == "sink" ? KitchenSink.Create() : File.ReadAllBytes(TestDocuments.FileOrSkip(file));

    /// <summary>Damaged input either loads or raises the package's own exception, and then draws.</summary>
    private static VisioDocument? Try(byte[] data, bool pdf = false)
    {
        VisioDocument document;
        try
        {
            document = VisioDocument.Load(data, Limits, Token);
        }
        catch (VisioFormatException)
        {
            return null;
        }

        _ = document.GetText(Token);
        foreach (var page in document.Pages.Take(3))
        {
            _ = page.AllShapes().Count(s => s.Data.Count + s.Hyperlinks.Count + s.Layers.Count > 0);
            page.WriteSvg(TextWriter.Null, cancellationToken: Token);
        }

        if (pdf)
        {
            document.WritePdf(Stream.Null, new VisioPdfOptions { MaxPages = 3 }, Token);
        }

        return document;
    }

    private static byte[] Rewrite(byte[] package, Func<string, byte[], byte[]> change)
    {
        using var output = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(package)))
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var copy = new MemoryStream();
                using (var input = entry.Open())
                {
                    input.CopyTo(copy);
                }

                using var stream = target.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
                stream.Write(change(entry.FullName, copy.ToArray()));
            }
        }

        return output.ToArray();
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesTruncation(string file)
    {
        var data = Bytes(file);
        var step = Math.Max(1, data.Length / 25);
        for (var length = 0; length < data.Length; length += step)
        {
            Try(data[..length]);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesMutation(string file)
    {
        var data = Bytes(file);
        var random = new Random(file.Length * 397);
        for (var round = 0; round < 25; round++)
        {
            var copy = (byte[])data.Clone();
            for (var i = 0; i < 1 + (round % 8); i++)
            {
                copy[random.Next(copy.Length)] = round % 3 == 0 ? (byte)0xFF : (byte)random.Next(256);
            }

            Try(copy, round % 5 == 0);
        }
    }

    /// <summary>Changes inside the parts, which a change of the compressed bytes hardly ever makes.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesMutatedParts(string file)
    {
        var data = Bytes(file);
        if (!data.AsSpan().StartsWith("PK"u8))
        {
            return;
        }

        try
        {
            using var check = new ZipArchive(new MemoryStream(data));
            _ = check.Entries.Count;
        }
        catch (InvalidDataException)
        {
            return;
        }

        string[] values = ["-1", "0", "1", "254", "1E308", "-1E308", "NaN", "99999999999999999999", "", "Themed", "NURBS(1,99999,0,0,0,0,0,0)", "POLYLINE(1", "1E-300", "4294967295"];
        var random = new Random(file.Length);
        for (var round = 0; round < 20; round++)
        {
            Try(Rewrite(data, (name, bytes) =>
            {
                if (!name.Contains("page", StringComparison.Ordinal) && !name.Contains("master", StringComparison.Ordinal) && !name.Contains("document", StringComparison.Ordinal) && !name.Contains("theme", StringComparison.Ordinal))
                {
                    if (bytes.Length > 0 && name.Contains("media", StringComparison.Ordinal))
                    {
                        bytes[random.Next(bytes.Length)] ^= (byte)random.Next(1, 256);
                    }

                    return bytes;
                }

                // Values change in one round of two, and elements in the other.
                var text = Encoding.UTF8.GetString(bytes);
                var result = new StringBuilder(text.Length);
                var at = 0;
                var chance = 1 + random.Next(40);
                while (text.IndexOf(round % 2 == 0 ? "V='" : "<", at, StringComparison.Ordinal) is >= 0 and var next || (next = text.IndexOf(round % 2 == 0 ? "V=\"" : "<", at, StringComparison.Ordinal)) >= 0)
                {
                    var start = next + (round % 2 == 0 ? 3 : 1);
                    result.Append(text, at, start - at);
                    at = start;
                    if (random.Next(chance) == 0 && round % 2 == 0)
                    {
                        result.Append(values[random.Next(values.Length)]);
                        while (at < text.Length && text[at] is not ('\'' or '"'))
                        {
                            at++;
                        }
                    }
                    else if (random.Next(chance * 200) == 0 && round % 2 == 1)
                    {
                        result.Append('/');
                    }
                }

                result.Append(text, at, text.Length - at);
                return Encoding.UTF8.GetBytes(result.ToString());
            }), round % 5 == 0);
        }
    }

    [Fact]
    public void RejectsWhatIsNotADrawing()
    {
        foreach (var data in new byte[][] { [], [0], "PK"u8.ToArray(), "%PDF-1.7"u8.ToArray(), "<svg/>"u8.ToArray(), new byte[600] })
        {
            Assert.False(VisioDocument.IsVisio(data));
            Assert.Throws<VisioFormatException>(() => VisioDocument.Load(data, cancellationToken: Token));
        }

        var other = new MemoryStream();
        using (var zip = new ZipArchive(other, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("word/document.xml");
        }

        Assert.False(VisioDocument.IsVisio(other.ToArray()));
        Assert.Throws<VisioFormatException>(() => VisioDocument.Load(other.ToArray(), cancellationToken: Token));
    }

    [Fact]
    public void RefusesAZipBomb()
    {
        var package = new TestPackage();
        package.Parts["visio/media/image1.png"] = new byte[40 << 20];
        var picture = Shape(1, 2, 2, 1, 1, "<ForeignData ForeignType='Bitmap' CompressionType='PNG'><Rel r:id='rId1'/></ForeignData>", "Type='Foreign'");
        var bytes = package.Page(picture, relationships: "<Relationship Id='rId1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/image' Target='../media/image1.png'/>").Build();
        Assert.True(bytes.Length < 1 << 20);
        Assert.Throws<VisioFormatException>(() => VisioDocument.Load(bytes, new VisioLoadOptions { MaxPartSize = 1 << 20 }, Token));
        Assert.Throws<VisioFormatException>(() => VisioDocument.Load(bytes, new VisioLoadOptions { MaxDecompressedSize = 1 << 20 }, Token));
    }

    [Fact]
    public void CountsShapesAndCells()
    {
        var many = string.Concat(Enumerable.Range(1, 200).Select(i => Shape(i, 1, 1, 1, 1, Rectangle())));
        Assert.Throws<VisioFormatException>(() => Load(many, options: new VisioLoadOptions { MaxShapes = 100 }));
        Assert.Throws<VisioFormatException>(() => Load(string.Concat(Enumerable.Repeat(many, 5)), options: new VisioLoadOptions { MaxCells = 1000 }));
        var cut = Load(many, options: new VisioLoadOptions { MaxDrawItems = 50 });
        Assert.InRange(cut.Pages[0].ToSvg(cancellationToken: Token).Split("<path").Length, 2, 60);
        Assert.Contains(cut.Warnings, w => w.Contains("MaxDrawItems", StringComparison.Ordinal));
    }

    [Fact]
    public void ProhibitsDocumentTypes()
    {
        var package = new TestPackage().Page(Shape(1, 1, 1, 1, 1, "<Text>x</Text>")).Build();
        var changed = Rewrite(package, (name, bytes) => name.EndsWith("page1.xml", StringComparison.Ordinal)
            ? [.. "<!DOCTYPE PageContents [<!ENTITY a 'aaaaaaaaaa'><!ENTITY f SYSTEM 'file:///etc/passwd'>]>"u8, .. Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(">x<", ">&a;&f;<", StringComparison.Ordinal))]
            : bytes);
        var document = VisioDocument.Load(changed, cancellationToken: Token);
        Assert.Equal("", document.Pages[0].GetText(Token));
        Assert.Contains(document.Warnings, w => w.Contains("damaged", StringComparison.Ordinal));

        var old = "<!DOCTYPE x [<!ENTITY a 'aaaaaaaaaa'>]><VisioDocument xmlns='urn:schemas-microsoft-com:visio:2003/core'><DocumentProperties><Title>&a;</Title></DocumentProperties></VisioDocument>"u8.ToArray();
        Assert.Null(Try(old)?.Properties.Title);
    }

    [Fact]
    public void NeverFetchesExternalParts()
    {
        var picture = Shape(1, 2, 2, 1, 1, "<ForeignData ForeignType='Bitmap' CompressionType='PNG'><Rel r:id='rId1'/></ForeignData>", "Type='Foreign'");
        foreach (var target in new[] { "http://127.0.0.1:9/x.png", "file:///etc/hostname", "../../../../../../etc/hostname" })
        {
            var external = target.StartsWith("..", StringComparison.Ordinal) ? "" : "TargetMode='External'";
            var document = VisioDocument.Load(new TestPackage().Page(picture, relationships: $"<Relationship Id='rId1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/image' Target='{target}' {external}/>").Build(), cancellationToken: Token);
            var svg = document.Pages[0].ToSvg(cancellationToken: Token);
            Assert.DoesNotContain("<image", svg, StringComparison.Ordinal);
            Assert.DoesNotContain("hostname", svg, StringComparison.Ordinal);
            Assert.NotEmpty(document.ToPdf(cancellationToken: Token));
        }
    }

    [Fact]
    public void EndsReferenceCycles()
    {
        // Masters whose members use each other, a shape that is its own master shape, and styles that are based on each other.
        var package = new TestPackage { Document = "<StyleSheets><StyleSheet ID='0' LineStyle='1' FillStyle='1' TextStyle='1'/><StyleSheet ID='1' LineStyle='0' FillStyle='0' TextStyle='0'/></StyleSheets>" }
            .Master(1, "A", Shape(1, 1, 1, 1, 1, "<Shapes>" + Shape(2, 1, 1, 1, 1, Rectangle(), "Type='Group' Master='2'") + "</Shapes>", "Type='Group' LineStyle='0' FillStyle='1' TextStyle='0'"))
            .Master(2, "B", Shape(1, 1, 1, 1, 1, "<Shapes>" + Shape(2, 1, 1, 1, 1, Rectangle(), "Type='Group' Master='1'") + "</Shapes>", "Type='Group' MasterShape='1'"))
            .Page(Shape(1, 1, 1, 1, 1, "", "Type='Group' Master='1' LineStyle='1'"));
        var watch = Stopwatch.StartNew();
        Assert.NotNull(Try(package.Build(), pdf: true));
        Assert.True(watch.Elapsed.TotalSeconds < 20);
    }

    [Fact]
    public void LimitsMastersThatMultiply()
    {
        // Ten members a master, each of the next master: 10^12 shapes if nobody counts.
        var package = new TestPackage();
        for (var i = 1; i <= 12; i++)
        {
            var members = string.Concat(Enumerable.Range(2, 10).Select(id => $"<Shape ID='{id}' Type='Group'" + (i < 12 ? $" Master='{i + 1}'" : "") + "/>"));
            package.Master(i, "M" + i, Shape(1, 1, 1, 1, 1, $"<Shapes>{members}</Shapes>", "Type='Group'"));
        }

        var watch = Stopwatch.StartNew();
        Try(package.Page("<Shape ID='1' Type='Group' Master='1'/>").Build());
        Assert.True(watch.Elapsed.TotalSeconds < 20);
    }

    [Fact]
    public void SurvivesDeepNesting()
    {
        // On a small stack, as a thread of a server may have.
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Nest();
            }
            catch (Exception e)
            {
                error = e;
            }
        }, 1 << 20);
        thread.Start();
        thread.Join();
        Assert.Null(error);

        static void Nest()
        {
            const int Depth = 50_000;
            var deep = string.Concat(Enumerable.Repeat("<Shape ID='1' Type='Group'><Shapes>", Depth)) + string.Concat(Enumerable.Repeat("</Shapes></Shape>", Depth));
            Assert.NotNull(Try(new TestPackage().Page(deep).Build(), pdf: true));
            var unknown = string.Concat(Enumerable.Repeat("<x>", Depth)) + string.Concat(Enumerable.Repeat("</x>", Depth));
            Assert.NotNull(Try(new TestPackage { Document = unknown }.Page(unknown + $"<Shape ID='1'><Text>{unknown}</Text></Shape>").Build()));
            Try(Encoding.UTF8.GetBytes($"<VisioDocument><Pages><Page ID='0'><Shapes>{deep}</Shapes></Page></Pages>{unknown}</VisioDocument>"), pdf: true);
            var formula = new string('(', Depth) + "1" + new string(')', Depth);
            Assert.NotNull(Try(new TestPackage().Page($"<Shape ID='1'><Cell N='PinX' V='' F='{formula}'/><Cell N='FillForegnd' V='' F='{string.Concat(Enumerable.Repeat("GUARD(", Depth))}'/>{Rectangle()}</Shape>").Build()));
        }
    }

    [Fact]
    public void LimitsCurves()
    {
        static string Row(string type, params (string, object)[] cells) => $"<Row T='{type}' IX='2'>{Cells(cells)}</Row>";
        var start = $"<Row T='MoveTo' IX='1'>{Cells(("X", 0), ("Y", 0))}</Row>";
        var points = string.Concat(Enumerable.Range(0, 60_000).Select(i => FormattableString.Invariant($",{i % 7 / 7.0},{i % 5 / 5.0},{i},1")));
        string[] rows =
        [
            Row("NURBSTo", ("X", 1), ("Y", 1), ("A", 1), ("B", 1), ("C", 0), ("D", 1), ("E", $"NURBS(1,3,0,0{points})")),
            Row("NURBSTo", ("X", 1), ("Y", 1), ("A", 1), ("B", 1), ("C", 0), ("D", 1), ("E", $"NURBS(1,2147483647,0,0{points})")),
            Row("NURBSTo", ("X", 1), ("Y", 1), ("A", "NaN"), ("B", -1), ("C", 1e300), ("D", 0), ("E", "NURBS(1e308,-3,0,0,1e308,-1e308,NaN,0)")),
            Row("PolylineTo", ("X", 1), ("Y", 1), ("A", $"POLYLINE(0,0{points})")),
            Row("SplineStart", ("X", 1), ("Y", 1), ("A", 0), ("B", 0), ("C", 1), ("D", 1e9)) + string.Concat(Enumerable.Range(3, 5000).Select(i => $"<Row T='SplineKnot' IX='{i}'>{Cells(("X", i % 3), ("Y", i % 2), ("A", i))}</Row>")),
            Row("EllipticalArcTo", ("X", 1), ("Y", 0), ("A", 0.5), ("B", 1e-300), ("C", 1e300), ("D", 0)),
            Row("ArcTo", ("X", 1), ("Y", 0), ("A", 1e300)),
            Row("InfiniteLine", ("X", 0), ("Y", 0), ("A", 1e-9), ("B", 1e-9)),
        ];
        var watch = Stopwatch.StartNew();
        foreach (var row in rows)
        {
            Assert.NotNull(Try(new TestPackage().Page(Shape(1, 1, 1, 1, 1, Cells(("LinePattern", 3), ("LineWeight", 1e-7), ("Rounding", 0.01), ("EndArrow", 4)) + $"<Section N='Geometry' IX='0'>{start}{row}</Section>")).Build(), pdf: true));
        }

        Assert.True(watch.Elapsed.TotalSeconds < 30, watch.Elapsed.ToString());
    }

    [Fact]
    public void CanBeCancelled()
    {
        var bytes = KitchenSink.Create();
        var document = VisioDocument.Load(bytes, cancellationToken: Token);
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => VisioDocument.Load(bytes, cancellationToken: source.Token));
        Assert.Throws<OperationCanceledException>(() => document.GetText(source.Token));
        Assert.Throws<OperationCanceledException>(() => document.Pages[0].ToSvg(cancellationToken: source.Token));
        Assert.Throws<OperationCanceledException>(() => document.ToPdf(cancellationToken: source.Token));
    }

    [Fact]
    public async Task ReadsStreams()
    {
        var bytes = new TestPackage().Page(Shape(1, 1, 1, 1, 1, "<Text>x</Text>")).Build();
        using var stream = new MemoryStream(bytes);
        Assert.Equal("x", VisioDocument.Load(stream, cancellationToken: Token).Pages[0].GetText(Token));
        stream.Position = 0;
        Assert.Equal("x", (await VisioDocument.LoadAsync(stream, cancellationToken: Token)).Pages[0].GetText(Token));
    }
}
