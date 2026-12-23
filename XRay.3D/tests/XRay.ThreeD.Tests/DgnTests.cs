using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using XRay.ThreeD.Formats;
using XRay.ThreeD.Formats.Cad;
using XRay.ThreeD.Formats.Step;
using static XRay.ThreeD.Tests.DgnBuilder;

namespace XRay.ThreeD.Tests;

public class DgnTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Model3D Load(string file) => ModelLoader.Load(File.ReadAllBytes(DatasetPaths.File("dgn/" + file)), file);

    private static Model3D Load(byte[] data, LoadOptions? options = null) => ModelLoader.Load(data, "a.dgn", options);

    private static List<Vector3> Lines(Model3D model) =>
        model.Meshes.Where(m => m.EdgeIndices.Length > 0).SelectMany(m => m.EdgeIndices.Select(i => new Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]))).ToList();

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) => Assert.True((expected - actual).Length() < tolerance, $"expected {expected}, got {actual}");

    private static (Vector3 Min, Vector3 Max) Bounds(IEnumerable<Vector3> points) => (points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));

    private static string Property(Model3D model, string group, string name) => Assert.Single(model.Metadata.Properties, p => p.Group == group && p.Name == name).Value;

    // ------------------------------------------------------------------------------------------------------------
    // GDAL's samples.

    [Fact]
    public void The_V7_sample_has_the_values_GDAL_reads()
    {
        var model = Load("smalltest.dgn");
        Assert.Equal("V7", model.Metadata.FormatVersion);
        Assert.True(model.Is2D);
        Assert.Equal(["Level 1", "Level 2"], model.Metadata.LayerNames);

        // ogrinfo: Demo Text at (0.7365 4.2198), height 1; the line and the shape in colour 83, #b40000.
        var text = Assert.Single(model.Texts);
        Assert.Equal("Demo Text", text.Text);
        Near(new Vector3(0.7365f, 4.2198f, 0), text.Position);
        Assert.Equal(1, text.Height, 3);
        Assert.Equal("Demo Text", Property(model, "text", "text"));
        var fill = Assert.Single(model.Fills);
        Assert.Equal(0xB40000, fill.Rgb);
        Near(new Vector3(4.5355f, 3.317f, 0), fill.Loops[0][0]);
        var red = Assert.Single(model.Meshes, m => m.EdgeIndices.Length > 0 && model.Materials[m.EdgeMaterial].Name == "#B40000");
        Near(new Vector3(2.5562f, 5.7218f, 0), Assert.Single(Enumerable.Range(0, red.Positions.Length / 3).Select(i => new Vector3(red.Positions[3 * i], red.Positions[3 * i + 1], 0)), p => Math.Abs(p.X - 2.5562f) < 1e-4));

        // The ellipse: extent (0.3285 -0.0961) - (9.6878 9.2631).
        var (min, max) = Bounds(Lines(model));
        Near(new Vector3(0.3285f, -0.0961f, 0), min, 1e-3f);
        Near(new Vector3(9.6878f, 9.2631f, 0), max, 1e-3f);
    }

    [Theory]
    [InlineData("seed_2d.dgn", LengthUnit.Foot, "ft", "tf")]
    [InlineData("seed_3d.dgn", LengthUnit.Meter, "m", "mm")]
    public void Seed_files_are_empty_drawings_with_units(string file, LengthUnit unit, string master, string sub)
    {
        var model = Load(file);
        Assert.Equal(unit, model.Metadata.Units);
        Assert.Equal(master, Property(model, "model", "master unit"));
        Assert.Equal(sub, Property(model, "model", "sub unit"));
        Assert.False(model.Metadata.HasGeometry);
    }

    [Fact]
    public void A_knot_count_beyond_the_record_does_no_harm()
    {
        var model = Load("knot_oob.dgn");
        Assert.False(model.Metadata.HasGeometry);
        Assert.Equal("1", Property(model, "entities", "B-spline knots"));
    }

    /// <summary>
    /// Element by element against <c>test_dgnv8_ref.csv</c>, GDAL's reading of the file with another implementation. GDAL lists curves as points on
    /// them, so the test asks that each of those points lies on what the reader draws, and that both have the same extent.
    /// </summary>
    [Fact]
    public void The_V8_sample_agrees_with_the_GDAL_reference()
    {
        var data = File.ReadAllBytes(DatasetPaths.File("dgn/test_dgnv8.dgn"));
        var file = new DgnV8(data, DgnText.ForCodePage(1252)!, Token);
        var elements = Assert.Single(file.Models).Elements;
        var end = DgnV8.BuildTree(elements, 64, Token);
        var rows = File.ReadAllLines(DatasetPaths.File("dgn/test_dgnv8_ref.csv")).Skip(1).Where(l => l.Length > 0)
            .Select(l => Regex.Matches(l, "(?:^|,)(?:\"((?:[^\"]|\"\")*)\"|([^,]*))").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToArray()).ToList();
        Assert.Equal(34, rows.Count);
        var row = 0;
        var compared = 0;
        for (var i = 0; i < elements.Count; i = end[i])
        {
            var h = DgnV8.Header(elements[i].Span);
            if (!h.HasDisplay || h.Type == DgnType.Tag)
            {
                continue;
            }

            var expected = rows[row++];
            if (h.Type == DgnType.TextNode)
            {
                h = DgnV8.Header(elements[++i].Span);
            }

            Assert.Equal(expected[1], h.Type.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(expected[2], h.Level.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(expected[4], h.Color.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(expected[5], h.Weight.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(expected[6], h.Style.ToString(CultureInfo.InvariantCulture));
            var points = Points(expected[0]);
            switch (file.Decode(elements[i].Span, h))
            {
                case DgnTextBody text:
                    Assert.Equal(expected[7], text.Text);
                    Same(points[0], text.Origin * 1e-4);
                    Assert.Equal(1, text.Height * 1e-4, 9);
                    compared++;
                    break;
                case DgnSharedCell cell:
                    Assert.Equal(expected[7], cell.Name);
                    Same(points[0], cell.Origin * 1e-4);
                    compared++;
                    break;
                case DgnPoints p when h.Type != DgnType.Curve:
                {
                    var drawn = p.Points.Select(v => v * 1e-4).ToList();
                    if (points.Count == 1)
                    {
                        // GDAL makes a point of a line without length.
                        Assert.All(drawn, d => Same(points[0], d));
                    }
                    else
                    {
                        Assert.Equal(points.Count, drawn.Count);
                        Assert.All(points.Zip(drawn), z => Same(z.First, z.Second));
                    }

                    compared++;
                    break;
                }

                case null:
                    Assert.Equal(36, h.Type);
                    break;
                default:
                {
                    // Curves, and groups of them: through the public result of a file with this element alone would need a writer, so ask the curve code.
                    if (h.Type is DgnType.Ellipse or DgnType.Arc)
                    {
                        var path = DgnCurves.Conic((DgnConic)file.Decode(elements[i].Span, h)!).Select(v => v * 1e-4).ToList();
                        Assert.All(points, q => Assert.True(Distance(path, q) < 2e-3, $"row {row}: {q} is {Distance(path, q)} off"));
                        compared++;
                    }
                    else if (h.Type == DgnType.Curve)
                    {
                        var path = DgnCurves.Interpolated(((DgnPoints)file.Decode(elements[i].Span, h)!).Points, Token).Select(v => v * 1e-4).ToList();
                        Assert.All(points, q => Assert.True(Distance(path, q) < 1e-3, $"row {row}: {q} is {Distance(path, q)} off"));
                        compared++;
                    }
                    else if (h.Type == DgnType.BSplineCurve)
                    {
                        var poles = new List<V3>();
                        for (var c = i + 1; c < end[i]; c++)
                        {
                            if (file.Decode(elements[c].Span, DgnV8.Header(elements[c].Span)) is DgnPoints p)
                            {
                                poles.AddRange(p.Points);
                            }
                        }

                        var path = DgnCurves.Spline((DgnSpline)file.Decode(elements[i].Span, h)!, poles, [], [], Token, out _).Select(v => v * 1e-4).ToList();
                        Assert.All(points, q => Assert.True(Distance(path, q) < 5e-3, $"row {row}: {q} is {Distance(path, q)} off"));
                        compared++;
                    }
                    else
                    {
                        // Chains, complex shapes and the cells that hold a shape with a hole: the end points of the components.
                        var vertices = new List<V3>();
                        for (var c = i + 1; c < end[i]; c++)
                        {
                            switch (file.Decode(elements[c].Span, DgnV8.Header(elements[c].Span)))
                            {
                                case DgnPoints p:
                                    vertices.AddRange(p.Points.Select(v => v * 1e-4));
                                    break;
                                case DgnConic conic:
                                    vertices.AddRange(DgnCurves.Conic(conic).Select(v => v * 1e-4));
                                    break;
                            }
                        }

                        Assert.All(points, q => Assert.True(Distance(vertices, q) < 2e-3, $"row {row}: {q} is {Distance(vertices, q)} off"));
                        compared++;
                    }

                    break;
                }
            }
        }

        Assert.Equal(34, row);
        Assert.Equal(33, compared);

        static void Same(V3 a, V3 b) => Assert.True((a - b).Length < 1e-6, $"{a} is not {b}");

        static List<V3> Points(string wkt) => Regex.Matches(wkt, @"-?[\d.]+(?:e-?\d+)?(?: -?[\d.]+(?:e-?\d+)?)+").Select(m =>
        {
            var v = m.Value.Split(' ').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            return new V3(v[0], v[1], v.Length > 2 ? v[2] : 0);
        }).ToList();

        static double Distance(List<V3> path, V3 q)
        {
            var best = (path[0] - q).Length;
            for (var i = 1; i < path.Count; i++)
            {
                V3 a = path[i - 1], d = path[i] - a;
                var t = d.Length > 0 ? Math.Clamp((q - a).Dot(d) / d.Dot(d), 0, 1) : 0;
                best = Math.Min(best, (a + d * t - q).Length);
            }

            return best;
        }
    }

    [Fact]
    public void The_V8_sample_gives_metadata_texts_and_colours()
    {
        var model = Load("test_dgnv8.dgn");
        var m = model.Metadata;
        Assert.Equal("V8", m.FormatVersion);
        Assert.Equal(LengthUnit.Meter, m.Units);
        Assert.Equal(["my_model"], m.Sheets);
        Assert.StartsWith("Teigha", m.Application);
        Assert.Equal("my_description", Property(model, "model", "description"));
        Assert.Equal("Arial", Property(model, "fonts", "font 1024"));
        Assert.Contains("Default", m.LayerNames);
        Assert.Contains("Named definition", m.PartNames);
        Assert.Equal(["myTéxt", "x", "z", "z"], m.Properties.Where(p => p.Group == "text").Select(p => p.Value));
        Assert.Contains(m.Notes, n => n.Contains("multiline", StringComparison.Ordinal));

        // Colours 256 and 512 are true colours: GDAL's reference says #ffc896 and #c8ff96.
        var text = Assert.Single(model.Texts, t => t.Text == "myTéxt");
        Assert.Equal(0xFFC896, text.Rgb);
        Assert.Equal(-45, text.Rotation, 3);
        Assert.Equal(0xC8FF96, Assert.Single(model.Fills).Rgb);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Detection.

    [Fact]
    public void Files_are_known_by_their_bytes_alone()
    {
        foreach (var file in new[] { "smalltest.dgn", "seed_2d.dgn", "seed_3d.dgn", "test_dgnv8.dgn" })
        {
            var data = File.ReadAllBytes(DatasetPaths.File("dgn/" + file));
            Assert.Equal("dgn", ModelFormats.Detect(data, "file.bin", Token).Id);
            Assert.Equal("dgn", ModelFormats.Detect(data, null, Token).Id);
            Assert.Equal("dgn", ModelFormats.Detect(data, "file.stl", Token).Id);
        }
    }

    [Theory]
    [InlineData("sldprt/servo-mount.sldprt", "solidworks")]
    [InlineData("synthetic/scene.usdz", "usd")]
    [InlineData("synthetic/drawing.dxf", "dxf")]
    [InlineData("synthetic/cube-binary.stl", "stl")]
    public void Other_files_are_not_taken_for_DGN_whatever_their_name(string file, string id)
    {
        var data = File.ReadAllBytes(DatasetPaths.File(file));
        Assert.Equal(id, ModelFormats.Detect(data, Path.GetFileName(file), Token).Id);
        Assert.Equal(id, ModelFormats.Detect(data, "renamed.dgn", Token).Id);
    }

    [Theory]
    [InlineData("synthetic/part.ipt")]
    [InlineData("synthetic/model.rvt")]
    public void Compound_files_of_other_programs_keep_their_format(string file)
    {
        var data = File.ReadAllBytes(DatasetPaths.File(file));
        Assert.False(DgnReader.Sniff(data, Token));
        Assert.NotEqual("dgn", ModelFormats.Detect(data, Path.GetFileName(file), Token).Id);
        Assert.Contains("not a DGN", Assert.Throws<ModelFormatException>(() => Load(data)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Four_matching_bytes_do_not_make_a_V7_file()
    {
        var data = new byte[4096];
        new Random(1).NextBytes(data);
        new byte[] { 0x08, 0x09, 0xFE, 0x02 }.CopyTo(data, 0);
        Assert.NotEqual("dgn", ModelFormats.Detect(data, "a.bin", Token).Id);
        new byte[] { 0x08, 0x05, 0x17, 0x00 }.CopyTo(data, 0);
        Assert.NotEqual("dgn", ModelFormats.Detect(data, "a.bin", Token).Id);
    }

    [Fact]
    public void A_file_named_dgn_that_is_something_unknown_fails_cleanly() =>
        Assert.ThrowsAny<ModelFormatException>(() => Load("nothing of the kind, only some text"u8.ToArray()));

    // ------------------------------------------------------------------------------------------------------------
    // V7 elements.

    [Fact]
    public void V7_symbology_levels_and_shapes()
    {
        var model = Load(V7File([
            V7Element(3, 5, V7Points((0, 0), (10_000, 0)), color: 3, weight: 4, style: 2),
            V7Element(4, 6, V7Counted((0, 0), (1000, 0), (1000, 1000))),
            V7Element(6, 6, V7Counted((0, 0), (1000, 0), (1000, 1000), (0, 0)), linkages: Join([7, 0x10], U16(0x41), U16(0x0802), U16(1), [4, 0], new byte[6])),
        ]));
        Assert.Equal(["Level 5", "Level 6"], model.Metadata.LayerNames);
        var line = Assert.Single(model.Meshes, m => m.Name == "Level 5");
        Assert.Equal([0, 0, 0, 10, 0, 0], line.Positions);
        Assert.Equal(3, line.EdgeWidth);
        Assert.Equal([8, 4], line.EdgeDash);
        Assert.Equal(Hex(DgnPalette.Default()[3]), model.Materials[line.EdgeMaterial].Name);
        Assert.Equal(DgnPalette.Default()[4], Assert.Single(model.Fills).Rgb);
        var svg = SvgWriter.ToString(model);
        Assert.Contains("stroke-dasharray", svg, StringComparison.Ordinal);

        static string Hex(int rgb) => "#" + rgb.ToString("X6", CultureInfo.InvariantCulture);
    }

    [Fact]
    public void V7_conics_text_and_groups()
    {
        // A cell holding a chain (line and arc), a text node with two lines, and a B-spline; the arc is a quarter turn of radius 1.
        var arc = V7Element(16, 1, Join(Mid(0), Mid(90 * 360_000), Vax(1000), Vax(1000), Mid(0), Vax(5000), Vax(0)), component: true);
        var chain = V7Group(12, 1, Join(U16(2), new byte[8]), [V7Element(3, 1, V7Points((0, 0), (6000, 0)), component: true), arc], component: true);
        var node = V7Group(7, 1, Join(U16(2), new byte[40]), [V7Element(17, 1, V7Text("first", 0, 3000, 500), component: true), V7Element(17, 1, V7Text("second", 0, 2000, 500), component: true)], component: true);
        var poles = V7Element(21, 1, V7Counted((0, 0), (0, 2000), (4000, 2000), (4000, 0)), component: true);
        var spline = V7Element(27, 1, Join(Mid((V7Element(27, 1, new byte[10]).Length - 40 + poles.Length) / 2), [2, 0], U16(4), U16(0), U16(0)), component: true);
        var cell = V7Group(2, 1, Join(U16(3 * 1600 + 5 * 40 + 12), U16(0), new byte[52]), [chain, node, spline, poles]);
        var model = Load(V7File([cell]));
        Assert.Equal(["first", "second"], model.Texts.Select(t => t.Text));
        Near(new Vector3(0, 3, 0), model.Texts[0].Position);
        Assert.Equal(0.5, model.Texts[0].Height, 2);
        Assert.Equal(["CEL"], model.Metadata.PartNames);
        var (min, max) = Bounds(Lines(model));
        Near(Vector3.Zero, min, 1e-3f);

        // The spline's top is at 3/4 of its poles' height.
        Near(new Vector3(6, 1.5f, 0), max, 1e-2f);
        Assert.Contains(Lines(model), p => (p - new Vector3(5, 1, 0)).Length() < 1e-3);
        Assert.Empty(model.Metadata.Notes);
    }

    [Fact]
    public void V7_deleted_and_unknown_elements_are_counted_not_fatal()
    {
        var deleted = V7Element(3, 1, V7Points((0, 0), (9_000_000, 0)));
        deleted[1] |= 0x80;
        var model = Load(V7File([deleted, V7Element(23, 1, new byte[80]), V7Element(4, 1, U16(1)), V7Element(3, 1, V7Points((0, 0), (1000, 0)))]));
        Assert.Equal(1, model.ComputeBounds()!.Value.Size.X, 5);
        Assert.Contains(model.Metadata.Notes, n => n.StartsWith("1 deleted", StringComparison.Ordinal));
        Assert.Contains(model.Metadata.Notes, n => n.Contains("type 23", StringComparison.Ordinal));
        Assert.Contains(model.Metadata.Notes, n => n.Contains("type 4", StringComparison.Ordinal) && n.Contains("damaged", StringComparison.Ordinal));
    }

    [Fact]
    public void V7_text_takes_the_assumed_code_page()
    {
        var file = V7File([V7Element(17, 1, V7Text("\u00CF\u00F0", 0, 0, 1000))]);
        Assert.Equal("Ïð", Assert.Single(Load(file).Texts).Text);
        Assert.Equal("Пр", Assert.Single(Load(file, new LoadOptions { AssumedCodePage = 1251 }).Texts).Text);
        Assert.Throws<ModelFormatException>(() => Load(file, new LoadOptions { AssumedCodePage = 5 }));
    }

    [Theory]
    [InlineData("mm", LengthUnit.Millimeter)]
    [InlineData("in", LengthUnit.Inch)]
    [InlineData("ft", LengthUnit.Foot)]
    [InlineData("m ", LengthUnit.Meter)]
    public void V7_units_come_from_the_label(string label, LengthUnit unit)
    {
        var model = Load(V7File([V7Element(3, 1, V7Points((0, 0), (2_000, 0)))], sub: 10, uor: 100, master: label));
        Assert.Equal(unit, model.Metadata.Units);
        Assert.Equal(2, model.ComputeBounds()!.Value.Size.X, 5);
    }

    [Fact]
    public void V7_unit_names_that_say_nothing_leave_the_assumed_unit()
    {
        var file = V7File([V7Element(3, 1, V7Points((0, 0), (2_000, 0)))], master: "mu", subLabel: "su");
        Assert.Null(Load(file).Metadata.Units);
        Assert.Equal(LengthUnit.Inch, Load(file, new LoadOptions { AssumedUnits = LengthUnit.Inch }).Metadata.Units);
    }

    // ------------------------------------------------------------------------------------------------------------
    // V8 elements.

    [Fact]
    public void V8_levels_with_names_visibility_and_colour()
    {
        var model = Load(V8File([[V8Line(0, 0, 1000, 0, level: 70, color: 0xFFFFFFFF), V8Line(0, 0, 0, 1000, level: 71)]],
            [V8Level(70, "Walls", color: 3), V8Level(71, "Off", visible: false)]));
        Assert.Equal(["Walls", "Off"], model.Layers.Select(l => l.Name));
        Assert.Equal([true, false], model.Layers.Select(l => l.Visible));
        var walls = Assert.Single(model.Meshes, m => m.Name == "Walls");
        Assert.Equal("#" + DgnPalette.Default()[3].ToString("X6", CultureInfo.InvariantCulture), model.Materials[walls.EdgeMaterial].Name);
        Assert.Contains("display", SvgWriter.ToString(model), StringComparison.Ordinal);
    }

    [Fact]
    public void V8_hidden_elements_are_left_out_and_counted()
    {
        var model = Load(V8File([[V8Line(0, 0, 1000, 0), V8Line(0, 0, 9000, 0, properties: 0x80), V8Group(2, [V8Line(0, 0, 0, 8000, 3 | ComponentBit)], Name("C"), properties: 0x80)]]));
        Assert.Equal(1, model.ComputeBounds()!.Value.Size.X, 5);
        Assert.Contains(model.Metadata.Notes, n => n.StartsWith("2 elements are marked as not displayed", StringComparison.Ordinal));
    }

    [Fact]
    public void V8_components_take_level_and_colour_of_their_cell()
    {
        var model = Load(V8File([[V8Group(2, [V8Line(0, 0, 1000, 0, 3 | ComponentBit, level: 0, color: 0xFFFFFFFE, weight: 0xFFFFFFFE, style: 0x7FFFFFFE)], Name("Door"), color: 5)]], [V8Level(64, "Default")]));
        var mesh = Assert.Single(model.Meshes);
        Assert.Equal("Default", mesh.Name);
        Assert.Equal("#" + DgnPalette.Default()[5].ToString("X6", CultureInfo.InvariantCulture), model.Materials[mesh.EdgeMaterial].Name);
        Assert.Equal(["Door"], model.Metadata.PartNames);
    }

    [Fact]
    public void V8_shared_cells_are_placed_turned_and_scaled()
    {
        // The definition's origin is (1000, 0); twice the size, turned by 90 degrees, at (5000, 5000).
        var definition = V8SharedCell(34, "Tree", [1, 0, 0, 0, 1, 0, 0, 0, 1], [1000, 0, 0], [V8Line(1000, 0, 2000, 0, 3 | ComponentBit)]);
        var model = Load(V8File([[V8SharedCell(35, "Tree", [0, -2, 0, 2, 0, 0, 0, 0, 2], [5000, 5000, 0]), V8SharedCell(35, "Gone", [1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 0, 0])]], [definition]));
        var line = Lines(model);
        Assert.Equal(2, line.Count);
        Near(new Vector3(5, 5, 0), line[0]);
        Near(new Vector3(5, 7, 0), line[1]);
        Assert.Contains(model.Metadata.Notes, n => n.StartsWith("1 shared cells have no definition", StringComparison.Ordinal));
        GlbValidation.Validate(GlbWriter.ToArray(model));
    }

    [Fact]
    public void V8_holes_cut_the_area_they_are_in()
    {
        byte[] Square(double at, double size, uint properties, byte[]? linkages) =>
            V8Element(6 | ComponentBit, V8Points(at, at, at + size, at, at + size, at + size, at, at + size, at, at), properties: properties, linkages: linkages);
        var model = Load(V8File([[V8Group(2, [Square(0, 10_000, 0, Fill(3)), Square(2000, 5000, 0x8000, null)], Name("Plate"))]]));
        var fill = Assert.Single(model.Fills);
        Assert.Equal(2, fill.Loops.Count);
        Assert.Equal(100 - 25, model.Metadata.Statistics!.SurfaceArea, 3);
    }

    [Fact]
    public void V8_unnamed_units_become_metres()
    {
        // The US survey foot: 3937 units in 1200 metres.
        var model = Load(V8File([[V8Line(0, 0, 3_937_000, 0)]], numerator: 3937, denominator: 1200));
        Assert.Equal(LengthUnit.Meter, model.Metadata.Units);
        Assert.Equal(1200, model.ComputeBounds()!.Value.Size.X, 2);
        Assert.Contains(model.Metadata.Notes, n => n.Contains("not a named unit", StringComparison.Ordinal));
        var millimetres = Load(V8File([[V8Line(0, 0, 5000, 0)]], numerator: 1000, denominator: 1));
        Assert.Equal(LengthUnit.Millimeter, millimetres.Metadata.Units);
        Assert.Equal(5, millimetres.ComputeBounds()!.Value.Size.X, 5);
    }

    [Fact]
    public void V8_models_are_listed_and_one_is_drawn()
    {
        var file = V8File([[], [V8Line(0, 0, 1000, 0)], [V8Line(0, 0, 7000, 0)]]);
        var model = Load(file);
        Assert.Equal(["Model 1", "Model 2", "Model 3"], model.Metadata.Sheets);
        Assert.Equal(1, model.ComputeBounds()!.Value.Size.X, 5);
        Assert.Contains(model.Metadata.Notes, n => n.Contains("'Model 2' is drawn", StringComparison.Ordinal));
        Assert.Equal(7, Load(file, new LoadOptions { SheetIndex = 2 }).ComputeBounds()!.Value.Size.X, 5);
        Assert.Throws<ModelFormatException>(() => Load(file, new LoadOptions { SheetIndex = 3 }));
    }

    [Fact]
    public void Map_coordinates_keep_their_precision()
    {
        var model = Load(V8File([[V8Line(500_000_000, 5_400_000_000, 500_000_250, 5_400_000_000)]]));
        Assert.Equal([500_000d, 5_400_000d, 0d], model.Metadata.Origin!);
        Assert.Equal(0.25, model.ComputeBounds()!.Value.Size.X, 6);
    }

    [Fact]
    public void V8_surfaces_and_unknown_types_draw_what_is_known()
    {
        var surface = V8Group(18, [V8Line(0, 0, 1000, 0, 3 | ComponentBit), V8Line(0, 1000, 1000, 1000, 3 | ComponentBit)]);
        var model = Load(V8File([[surface, V8Element(105, new byte[40]), V8Element(4242, new byte[40])]]));
        Assert.Equal(4, Lines(model).Count);
        Assert.Contains(model.Metadata.Notes, n => n.Contains("mesh", StringComparison.Ordinal));
        Assert.Contains(model.Metadata.Notes, n => n.Contains("4242", StringComparison.Ordinal));
    }

    [Fact]
    public void Rational_and_knotted_splines_are_exact()
    {
        // A quarter circle as a rational quadratic, and a degree 1 curve with an interior knot.
        var quarter = DgnCurves.Spline(new DgnSpline(3, true, false, 0), [new V3(1, 0, 0), new V3(1, 1, 0), new V3(0, 1, 0)], [], [1, Math.Sqrt(0.5), 1], Token, out _);
        Assert.All(quarter, p => Assert.Equal(1, p.Length, 12));
        var bent = DgnCurves.Spline(new DgnSpline(2, false, false, 1), [new V3(0, 0, 0), new V3(1, 5, 0), new V3(2, 0, 0)], [0.25], [], Token, out var mismatch);
        Assert.False(mismatch);
        Assert.Equal([new V3(0, 0, 0), new V3(1, 5, 0), new V3(2, 0, 0)], bent);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Hostile files.

    [Fact]
    public void Cells_in_cells_have_a_depth_limit()
    {
        const int Depth = 20_000;
        var records = new byte[Depth + 1][];
        for (var i = 0; i < Depth; i++)
        {
            records[i] = V8Element(2 | HeaderBit | (i > 0 ? ComponentBit : 0), U32(1, 0));
        }

        records[Depth] = V8Line(0, 0, 1000, 0, 3 | ComponentBit);
        OnASmallStack(() => Load(V8File([records])));

        // V7 nests by length; every cell here reaches to the end of the file.
        var v7 = new byte[Depth][];
        for (var i = 0; i < Depth; i++)
        {
            v7[i] = V7Element(2, 1, Join(U16(Math.Min(65535, (Depth - i) * 46)), new byte[54]), component: i > 0);
        }

        OnASmallStack(() => Load(V7File(v7)));
    }

    [Fact]
    public void Shared_cells_that_contain_themselves_end()
    {
        double[] one = [1, 0, 0, 0, 1, 0, 0, 0, 1], zero = [0, 0, 0];
        var a = V8SharedCell(34, "A", one, zero, [V8Line(0, 0, 1000, 0, 3 | ComponentBit), V8SharedCell(35, "B", one, zero, component: true)]);
        var b = V8SharedCell(34, "B", one, zero, [V8SharedCell(35, "A", one, zero, component: true)]);
        Model3D? model = null;
        OnASmallStack(() => model = Load(V8File([[V8SharedCell(35, "A", one, zero)]], [a, b])));
        Assert.Equal(2, Lines(model!).Count);
        Assert.Contains(model!.Metadata.Notes, n => n.Contains("contain themselves", StringComparison.Ordinal));
    }

    [Fact]
    public void Shared_cells_that_multiply_hit_the_geometry_limit()
    {
        // 30 definitions, each with ten instances of the next one: 10^30 lines.
        double[] one = [1, 0, 0, 0, 1, 0, 0, 0, 1], zero = [0, 0, 0];
        var definitions = Enumerable.Range(0, 30)
            .Select(i => V8SharedCell(34, "C" + i, one, zero, Enumerable.Range(0, 10).Select(_ => V8SharedCell(35, "C" + (i + 1), one, zero, component: true)).ToArray()))
            .Append(V8SharedCell(34, "C30", one, zero, [V8Line(0, 0, 1000, 0, 3 | ComponentBit)])).ToArray();
        OnASmallStack(() => Assert.Throws<ModelFormatException>(() => Load(V8File([[V8SharedCell(35, "C0", one, zero)]], definitions), new LoadOptions { MaxTriangles = 100_000 })));
    }

    /// <summary>Damage to a V8 file mostly hits its compression, so the elements are damaged before they are packed.</summary>
    [Fact]
    public void Damaged_V8_elements_fail_cleanly()
    {
        var sample = new DgnV8(File.ReadAllBytes(DatasetPaths.File("dgn/test_dgnv8.dgn")), DgnText.ForCodePage(1252)!, Token);
        var graphic = sample.Models[0].Elements.Select(e => e.Bytes.ToArray()).ToArray();
        var named = sample.Named.Select(e => e.Bytes.ToArray()).ToArray();
        Assert.Equal(4, Load(V8File([graphic], named)).Texts.Count);
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("XRAY_3D_MUTATIONS"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 300;
        var random = new Random(7);
        byte[] interesting = [0, 1, 2, 0x7F, 0x80, 0xFE, 0xFF];
        for (var round = 0; round < rounds; round++)
        {
            byte[][] g = [.. graphic.Select(e => (byte[])e.Clone())], t = [.. named.Select(e => (byte[])e.Clone())];
            for (var hits = random.Next(1, 12); hits > 0; hits--)
            {
                var list = random.Next(4) == 0 ? t : g;
                var e = list[random.Next(list.Length)];
                var at = random.Next(e.Length);

                // The length word frames the page the builder writes; everything else is fair game.
                if (at is < 4 or > 7)
                {
                    e[at] = random.Next(2) == 0 ? interesting[random.Next(interesting.Length)] : (byte)random.Next(256);
                }
            }

            try
            {
                var model = Load(V8File([g], t), new LoadOptions { MaxTriangles = 200_000 });
                SvgWriter.ToString(model, new SvgWriteOptions { ProjectFlat = true });
                GlbWriter.ToArray(model);
            }
            catch (ModelFormatException)
            {
            }
        }
    }

    private static void OnASmallStack(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            512 * 1024);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Null(failure);
    }
}
