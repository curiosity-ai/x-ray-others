using static XRay.Visio.Tests.TestPackage;

namespace XRay.Visio.Tests;

/// <summary>One page with most of what a shape can do. Set XRAY_VISIO_DUMP to a directory to get it as a file and compare renderers by eye.</summary>
public sealed class KitchenSink
{
    [Fact]
    public void DrawsWithoutAWarningAboutTheFile()
    {
        var bytes = Create();
        if (Environment.GetEnvironmentVariable("XRAY_VISIO_DUMP") is { Length: > 0 } directory)
        {
            File.WriteAllBytes(Path.Combine(directory, "sink.vsdx"), bytes);
        }

        var document = VisioDocument.Load(bytes, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEmpty(document.ToPdf(cancellationToken: TestContext.Current.CancellationToken));
        Assert.DoesNotContain(document.Warnings, w => !w.Contains("font", StringComparison.OrdinalIgnoreCase));
    }

    internal static byte[] Create()
    {
        var shapes = new System.Text.StringBuilder();
        var id = 0;

        // Row 1: fill patterns 2 to 24 and 25 to 40.
        for (var i = 2; i <= 40; i++)
        {
            int column = (i - 2) % 20, row = (i - 2) / 20;
            shapes.Append(Shape(++id, 0.4 + (column * 0.6), 10.6 - (row * 0.6), 0.5, 0.5, Cells(("FillPattern", i), ("FillForegnd", "#c00000"), ("FillBkgnd", "#ffe699")) + Rectangle() + $"<Text>{i}</Text>"));
        }

        // Row 2: gradients of Visio 2013 and later.
        var stops = $"<Section N='FillGradient'><Row IX='0'>{Cells(("GradientStopColor", "#ff0000"), ("GradientStopPosition", 0))}</Row><Row IX='1'>{Cells(("GradientStopColor", "#ffff00"), ("GradientStopPosition", 0.5))}</Row><Row IX='2'>{Cells(("GradientStopColor", "#0000ff"), ("GradientStopColorTrans", 0.8), ("GradientStopPosition", 1))}</Row></Section>";
        for (var i = 0; i <= 13; i++)
        {
            shapes.Append(Shape(++id, 0.6 + (i * 0.85), 9.3, 0.7, 0.5, Cells(("FillPattern", 1), ("FillGradientEnabled", 1), ("FillGradientDir", i), ("FillGradientAngle", i == 13 ? 0.785 : 0)) + stops + Rectangle()));
        }

        // Row 3: line patterns, then arrows.
        for (var i = 1; i <= 23; i++)
        {
            shapes.Append(Line(++id, 0.3, 8.7 - (i * 0.1), 2.8, 8.7 - (i * 0.1), Cells(("LinePattern", i), ("LineWeight", 0.0208))));
        }

        for (var i = 1; i <= 45; i++)
        {
            double x = 3.2 + ((i - 1) / 15 * 1.6), y = 8.7 - ((i - 1) % 15 * 0.16);
            shapes.Append(Line(++id, x, y, x + 1.3, y, Cells(("LinePattern", 1), ("LineWeight", 0.0139), ("EndArrow", i), ("BeginArrow", i), ("BeginArrowSize", 2), ("EndArrowSize", 4))));
        }

        // Row 4: geometry.
        string Geometry(string rows) => $"<Section N='Geometry' IX='0'>{Cells(("NoFill", 0))}{rows}</Section>";
        static string Row(int index, string type, params (string, object)[] cells) => $"<Row T='{type}' IX='{index}'>{Cells(cells)}</Row>";
        string[] geometries =
        [
            Row(1, "Ellipse", ("X", 0.5), ("Y", 0.4), ("A", 1), ("B", 0.4), ("C", 0.5), ("D", 0.8)),
            Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "ArcTo", ("X", 1), ("Y", 0), ("A", 0.3)) + Row(3, "ArcTo", ("X", 1), ("Y", 0.8), ("A", -0.2)) + Row(4, "LineTo", ("X", 0), ("Y", 0.8)) + Row(5, "LineTo", ("X", 0), ("Y", 0)),
            Row(1, "MoveTo", ("X", 0), ("Y", 0.4)) + Row(2, "EllipticalArcTo", ("X", 1), ("Y", 0.4), ("A", 0.5), ("B", 0.8), ("C", 0), ("D", 2)) + Row(3, "EllipticalArcTo", ("X", 0), ("Y", 0.4), ("A", 0.5), ("B", 0.2), ("C", 0), ("D", 1)),
            Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "PolylineTo", ("X", 1), ("Y", 0), ("A", "POLYLINE(0,0,0.2,0.7,0.5,0.1,0.8,0.7)")) + Row(3, "LineTo", ("X", 0), ("Y", 0)),
            Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "NURBSTo", ("X", 1), ("Y", 0), ("A", 0), ("B", 1), ("C", 0), ("D", 1), ("E", "NURBS(1,3,0,0,0,1.0,0,1,1,1.0,0,1)")),
            Row(1, "MoveTo", ("X", 0), ("Y", 0.4)) + Row(2, "SplineStart", ("X", 0.25), ("Y", 0.8), ("A", 0), ("B", 0), ("C", 1), ("D", 3)) + Row(3, "SplineKnot", ("X", 0.5), ("Y", 0), ("A", 0)) + Row(4, "SplineKnot", ("X", 0.75), ("Y", 0.8), ("A", 0)) + Row(5, "SplineKnot", ("X", 1), ("Y", 0.4), ("A", 0.5)),
            Row(1, "RelMoveTo", ("X", 0), ("Y", 0)) + Row(2, "RelCubBezTo", ("X", 1), ("Y", 0), ("A", 0), ("B", 1), ("C", 1), ("D", 1)) + Row(3, "RelQuadBezTo", ("X", 0), ("Y", 0), ("A", 0.5), ("B", 0.5)),
            Row(1, "RelMoveTo", ("X", 0), ("Y", 0.5)) + Row(2, "RelEllipticalArcTo", ("X", 1), ("Y", 0.5), ("A", 0.5), ("B", 1), ("C", 0), ("D", 1.25)) + Row(3, "RelEllipticalArcTo", ("X", 0), ("Y", 0.5), ("A", 0.5), ("B", 0), ("C", 0), ("D", 1.25)),
        ];
        for (var i = 0; i < geometries.Length; i++)
        {
            shapes.Append(Shape(++id, 1 + (i * 1.4), 5.5, 1, 0.8, Cells(("FillPattern", 1), ("FillForegnd", "#cfe2f3"), ("LinePattern", 1), ("LineWeight", 0.0139)) + Geometry(geometries[i])));
        }

        // Row 5: transforms, groups, shadows, transparency, rounding.
        var marker = Cells(("FillPattern", 1), ("FillForegnd", "#d9ead3"), ("LinePattern", 1)) + $"<Section N='Geometry' IX='0'>{Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "LineTo", ("X", 1), ("Y", 0)) + Row(3, "LineTo", ("X", 1), ("Y", 0.3)) + Row(4, "LineTo", ("X", 0), ("Y", 0.6)) + Row(5, "LineTo", ("X", 0), ("Y", 0))}</Section><Text>Text</Text>";
        (string, object)[][] turns = [[], [("FlipX", 1)], [("FlipY", 1)], [("Angle", 0.5236)], [("FlipX", 1), ("Angle", 0.5236)], [("FlipX", 1), ("FlipY", 1)]];
        for (var i = 0; i < turns.Length; i++)
        {
            shapes.Append(Shape(++id, 1 + (i * 1.3), 4.3, 1, 0.6, Cells(turns[i]) + marker));
        }

        shapes.Append(Shape(++id, 9, 4.3, 1.2, 0.8, Cells(("Angle", 0.3)) + "<Shapes>" + Shape(++id, 0.3, 0.4, 0.6, 0.8, Cells(("FillPattern", 1), ("FillForegnd", "#ff0000"), ("FillForegndTrans", 0.5)) + Rectangle() + "<Text>A</Text>") + Shape(++id, 0.8, 0.4, 0.7, 0.4, Cells(("FillPattern", 1), ("FillForegnd", "#0000ff"), ("FillForegndTrans", 0.5), ("Angle", 0.7854)) + Rectangle() + "<Text>B</Text>") + "</Shapes>", "Type='Group'"));
        shapes.Append(Shape(++id, 10.6, 4.3, 1, 0.6, Cells(("FillPattern", 1), ("FillForegnd", "#ffffff"), ("LinePattern", 1), ("Rounding", 0.15), ("ShdwPattern", 1), ("ShdwForegnd", "#000000"), ("ShdwForegndTrans", 0.5), ("ShapeShdwType", 1), ("ShapeShdwOffsetX", 0.06), ("ShapeShdwOffsetY", -0.06), ("ShapeShdwBlur", 0.05)) + Rectangle() + "<Text>Shadow</Text>"));

        // Row 6: text.
        static string Character(int index, params (string, object)[] cells) => $"<Row IX='{index}'>{Cells(cells)}</Row>";
        shapes.Append(Shape(++id, 1.6, 2.6, 2.6, 1.8, Cells(("LinePattern", 1), ("VerticalAlign", 0)) + Rectangle(Cells(("NoFill", 1)))
            + $"<Section N='Character'>{Character(0, ("Size", 0.1389), ("Font", "Liberation Sans"))}{Character(1, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Style", 1), ("Color", "#c00000"))}{Character(2, ("Size", 0.1389), ("Font", "Liberation Serif"), ("Style", 6))}{Character(3, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Pos", 1))}{Character(4, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Pos", 2))}{Character(5, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Strikethru", 1))}{Character(6, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Case", 1))}{Character(7, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Style", 8))}{Character(8, ("Size", 0.1389), ("Font", "Liberation Sans"), ("Letterspace", 0.03))}</Section>"
            + $"<Section N='Paragraph'><Row IX='0'>{Cells(("HorzAlign", 0))}</Row></Section>"
            + "<Text><cp IX='0'/>Plain <cp IX='1'/>bold red <cp IX='2'/>serif italic underlined <cp IX='0'/>x<cp IX='3'/>sup<cp IX='0'/>y<cp IX='4'/>sub <cp IX='5'/>struck <cp IX='6'/>capitals <cp IX='7'/>Small Caps <cp IX='8'/>spaced</Text>"));
        shapes.Append(Shape(++id, 4.6, 2.6, 2.6, 1.8, Cells(("LinePattern", 1), ("VerticalAlign", 1)) + Rectangle(Cells(("NoFill", 1)))
            + $"<Section N='Character'>{Character(0, ("Size", 0.125), ("Font", "Liberation Sans"))}</Section><Section N='Paragraph'><Row IX='0'>{Cells(("HorzAlign", 0), ("Bullet", 1), ("IndLeft", 0.25), ("IndFirst", -0.25))}</Row><Row IX='1'>{Cells(("HorzAlign", 2), ("SpBefore", 0.1), ("SpLine", -1.5))}</Row><Row IX='2'>{Cells(("HorzAlign", 3))}</Row></Section>"
            + "<Text><pp IX='0'/>First point that is long enough to need a second line\nSecond point\n<pp IX='1'/>To the right\nwith wide lines\n<pp IX='2'/>Justified text fills the whole line except for the last one of the paragraph</Text>"));
        shapes.Append(Shape(++id, 7.6, 2.6, 2.6, 1.8, Cells(("LinePattern", 1), ("VerticalAlign", 2)) + Rectangle(Cells(("NoFill", 1)))
            + $"<Section N='Character'>{Character(0, ("Size", 0.1389), ("Font", "DejaVu Sans"))}</Section><Section N='Paragraph'><Row IX='0'>{Cells(("HorzAlign", 0))}</Row><Row IX='1'>{Cells(("HorzAlign", 0), ("Flags", 1))}</Row></Section><Section N='Tabs'><Row IX='0'>{Cells(("Position0", 1), ("Alignment0", 0), ("Position1", 2), ("Alignment1", 2))}</Row></Section>"
            + "<Text><pp IX='0'/><tp IX='0'/>a\tb\tright\nlonger\tword\t12.50\n<pp IX='1'/>שלום עולם 123 abc\nمرحبا بالعالم\n<pp IX='0'/>中文和English混排 日本語 한국어</Text>"));
        shapes.Append(Shape(++id, 10.4, 2.6, 1.4, 1.4, Cells(("LinePattern", 1), ("TxtAngle", 1.5708), ("TxtPinX", 0.7), ("TxtPinY", 0.7), ("TxtLocPinX", 0.7), ("TxtLocPinY", 0.7), ("TxtWidth", 1.4), ("TxtHeight", 1.4), ("TextBkgnd", "#ffff00")) + Rectangle(Cells(("NoFill", 1))) + "<Text>Turned with background</Text>"));

        // Row 7: rounding of a line, an infinite line's stub, wide lines with caps.
        shapes.Append(Shape(++id, 1.2, 0.8, 2, 0.8, Cells(("LinePattern", 1), ("LineWeight", 0.04), ("Rounding", 0.2), ("EndArrow", 4)) + $"<Section N='Geometry' IX='0'>{Cells(("NoFill", 1))}{Row(1, "MoveTo", ("X", 0), ("Y", 0)) + Row(2, "LineTo", ("X", 1), ("Y", 0)) + Row(3, "LineTo", ("X", 1), ("Y", 0.8)) + Row(4, "LineTo", ("X", 2), ("Y", 0.8))}</Section>"));
        for (var i = 0; i < 3; i++)
        {
            shapes.Append(Line(++id, 3, 0.5 + (i * 0.25), 5, 0.5 + (i * 0.25), Cells(("LinePattern", 1), ("LineWeight", 0.1), ("LineCap", i), ("LineColor", "#6aa84f"), ("LineColorTrans", 0.4))));
        }

        return new TestPackage().Page(shapes.ToString(), Cells(("PageWidth", 12.5), ("PageHeight", 11))).Build();
    }

    private static string Line(int id, double x0, double y0, double x1, double y1, string cells)
    {
        double w = x1 - x0;
        return FormattableString.Invariant($"<Shape ID='{id}' Type='Shape'>") + Cells(("PinX", (x0 + x1) / 2), ("PinY", (y0 + y1) / 2), ("Width", w), ("Height", 0), ("LocPinX", w / 2), ("LocPinY", 0), ("BeginX", x0), ("BeginY", y0), ("EndX", x1), ("EndY", y1)) + cells
            + $"<Section N='Geometry' IX='0'>{Cells(("NoFill", 1))}<Row T='MoveTo' IX='1'>{Cells(("X", 0), ("Y", 0))}</Row><Row T='LineTo' IX='2'>{Cells(("X", w), ("Y", 0))}</Row></Section></Shape>";
    }
}
