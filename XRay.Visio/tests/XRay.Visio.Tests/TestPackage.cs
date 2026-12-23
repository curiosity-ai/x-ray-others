using System.IO.Compression;
using System.Text;

namespace XRay.Visio.Tests;

/// <summary>Writes small drawings, for tests that need no corpus.</summary>
internal sealed class TestPackage
{
    private const string Main = "http://schemas.microsoft.com/office/visio/2012/main";
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Visio = "http://schemas.microsoft.com/visio/2010/relationships";

    private readonly List<(string Attributes, string Sheet, string Shapes, string Relationships)> _pages = [];
    private readonly List<(string Attributes, string Shapes)> _masters = [];

    public Dictionary<string, byte[]> Parts { get; } = [];

    public string Document { get; set; } = "";

    public string DocumentRelationships { get; set; } = "";

    public string RootRelationships { get; set; } = "";

    public static string Cells(params (string Name, object Value)[] cells) =>
        string.Concat(cells.Select(c => FormattableString.Invariant($"<Cell N='{c.Name}' V='{c.Value}'/>")));

    /// <summary>A shape with its pin in its middle.</summary>
    public static string Shape(int id, double x, double y, double width, double height, string content, string attributes = "Type='Shape'") =>
        FormattableString.Invariant($"<Shape ID='{id}' {attributes}>") + Cells(("PinX", x), ("PinY", y), ("Width", width), ("Height", height), ("LocPinX", width / 2), ("LocPinY", height / 2)) + content + "</Shape>";

    public static string Rectangle(string cells = "") =>
        $"<Section N='Geometry' IX='0'>{cells}<Row T='RelMoveTo' IX='1'>{Cells(("X", 0), ("Y", 0))}</Row><Row T='RelLineTo' IX='2'>{Cells(("X", 1), ("Y", 0))}</Row><Row T='RelLineTo' IX='3'>{Cells(("X", 1), ("Y", 1))}</Row><Row T='RelLineTo' IX='4'>{Cells(("X", 0), ("Y", 1))}</Row><Row T='RelLineTo' IX='5'>{Cells(("X", 0), ("Y", 0))}</Row></Section>";

    public static VisioDocument Load(string shapes, string sheet = "", VisioLoadOptions? options = null) =>
        VisioDocument.Load(new TestPackage().Page(shapes, sheet).Build(), options, TestContext.Current.CancellationToken);

    public static string Svg(string shapes, string sheet = "") => Load(shapes, sheet).Pages[0].ToSvg(cancellationToken: TestContext.Current.CancellationToken);

    public TestPackage Page(string shapes, string sheet = "", string attributes = "", string relationships = "")
    {
        _pages.Add(($"ID='{_pages.Count}' {(attributes.Contains("Name=", StringComparison.Ordinal) ? "" : $"Name='Page-{_pages.Count + 1}'")} {attributes}", Cells(("PageWidth", 8), ("PageHeight", 4)) + sheet, shapes, relationships));
        return this;
    }

    public TestPackage Master(int id, string name, string shapes)
    {
        _masters.Add(($"ID='{id}' Name='{name}'", shapes));
        return this;
    }

    public byte[] Build()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            static string Relationships(string inner) => $"<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>{inner}</Relationships>";

            Add("[Content_Types].xml", "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Default Extension='png' ContentType='image/png'/><Override PartName='/visio/document.xml' ContentType='application/vnd.ms-visio.drawing.main+xml'/></Types>");
            Add("_rels/.rels", Relationships($"<Relationship Id='rId1' Type='{Visio}/document' Target='visio/document.xml'/>{RootRelationships}"));
            Add("visio/document.xml", $"<VisioDocument xmlns='{Main}' xmlns:r='{Office}'>{Document}</VisioDocument>");
            Add("visio/_rels/document.xml.rels", Relationships($"<Relationship Id='rId1' Type='{Visio}/pages' Target='pages/pages.xml'/><Relationship Id='rId2' Type='{Visio}/masters' Target='masters/masters.xml'/>{DocumentRelationships}"));
            Write("page", "Page", [.. _pages]);
            Write("master", "Master", [.. _masters.Select(m => (m.Attributes, "", m.Shapes, ""))]);
            foreach (var (name, data) in Parts)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                entry.Write(data);
            }

            void Write(string folder, string element, List<(string Attributes, string Sheet, string Shapes, string Relationships)> pages)
            {
                Add($"visio/{folder}s/{folder}s.xml", $"<{element}s xmlns='{Main}' xmlns:r='{Office}'>{string.Concat(pages.Select((p, i) => $"<{element} {p.Attributes}><PageSheet>{p.Sheet}</PageSheet><Rel r:id='rId{i + 1}'/></{element}>"))}</{element}s>");
                Add($"visio/{folder}s/_rels/{folder}s.xml.rels", Relationships(string.Concat(pages.Select((_, i) => $"<Relationship Id='rId{i + 1}' Type='{Visio}/{folder}' Target='{folder}{i + 1}.xml'/>"))));
                for (var i = 0; i < pages.Count; i++)
                {
                    Add($"visio/{folder}s/{folder}{i + 1}.xml", $"<{element}Contents xmlns='{Main}' xmlns:r='{Office}'><Shapes>{pages[i].Shapes}</Shapes></{element}Contents>");
                    if (pages[i].Relationships.Length > 0)
                    {
                        Add($"visio/{folder}s/_rels/{folder}{i + 1}.xml.rels", Relationships(pages[i].Relationships));
                    }
                }
            }
        }

        return output.ToArray();
    }
}
