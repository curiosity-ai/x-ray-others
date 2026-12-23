using System.Text;
using XRay.ThreeD.Formats.Cad;
using XRay.ThreeD.Formats.Step;

namespace XRay.ThreeD.Tests;

/// <summary>
/// The drawings in test_documents/dgn (its README has their origin). The counts were checked by looking at the pictures; the dimensions are held
/// against the range their elements state, which MicroStation computed from what it drew.
/// </summary>
public class DgnCorpusTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static LoadOptions Options => new() { Cancellation = Token };

    private static byte[] Read(string file) => File.ReadAllBytes(TestDocuments.RequireFile("dgn/" + file));

    [Theory]
    [InlineData("v7-offices-map.dgn", 1, 52, 0, 168, 0)]
    [InlineData("v8-b-spline-curves.dgn", 1, 20, 0, 6601, 0)]
    [InlineData("v8-constructed-tags.dgn", 1, 0, 0, 1, 0)]
    [InlineData("v8-curve-primitives.dgn", 1, 30, 9, 3067, 630)]
    [InlineData("v8-digital-signature.dgn", 1, 1, 0, 0, 0)]
    [InlineData("v8-dimension-centre-mark.dgn", 1, 0, 0, 74, 0)]
    [InlineData("v8-dimension-custom-text.dgn", 1, 1, 2, 6, 2)]
    [InlineData("v8-dimension-kinds.dgn", 1, 44, 84, 964, 84)]
    [InlineData("v8-dimension-ordinate.dgn", 1, 0, 0, 5, 0)]
    [InlineData("v8-dimension-radial-note.dgn", 1, 0, 1, 74, 1)]
    [InlineData("v8-dimension-text-and-tag.dgn", 1, 2, 2, 8, 2)]
    [InlineData("v8-empty-metric-seed.dgn", 1, 0, 0, 0, 0)]
    [InlineData("v8-filled-shapes.dgn", 1, 17, 18, 272, 190)]
    [InlineData("v8-four-models.dgn", 4, 0, 0, 76, 0)]
    [InlineData("v8-line-style-table.dgn", 1, 39, 0, 71, 0)]
    [InlineData("v8-many-ellipses.dgn", 1, 0, 648, 46871, 45360)]
    [InlineData("v8-materials.dgn", 1, 0, 0, 84, 0)]
    [InlineData("v8-mesh-earth.dgn", 1, 0, 0, 288, 1024)]
    [InlineData("v8-meshes-and-arcs.dgn", 1, 0, 0, 435, 4608)]
    [InlineData("v8-meshes-and-surface.dgn", 1, 0, 0, 378, 432)]
    [InlineData("v8-meshes-ellipsoids.dgn", 1, 0, 0, 2676, 2304)]
    [InlineData("v8-models-and-attachments.dgn", 11, 8, 5, 638, 85)]
    [InlineData("v8-note-leader.dgn", 1, 2, 1, 2, 1)]
    [InlineData("v8-raster-frame.dgn", 5, 0, 0, 0, 0)]
    [InlineData("v8-region-booleans.dgn", 1, 7, 0, 8085, 0)]
    [InlineData("v8-shared-cells-hidden-texts.dgn", 2, 0, 0, 19, 0)]
    [InlineData("v8-sheet-frame.dgn", 2, 9, 0, 16, 0)]
    [InlineData("v8-solids-and-dimensions.dgn", 2, 159, 21, 8931, 213)]
    [InlineData("v8-solids.dgn", 1, 1, 0, 3790, 0)]
    [InlineData("v8-spirals.dgn", 1, 28, 0, 8509, 0)]
    [InlineData("v8-system-cells.dgn", 10, 2, 0, 0, 0)]
    [InlineData("v8-tags.dgn", 1, 1, 0, 12, 0)]
    [InlineData("v8-three-models-millimetres.dgn", 3, 0, 0, 1, 0)]
    [InlineData("v8-tolerances.dgn", 1, 67, 18, 2635, 2042)]
    public void Every_file_reads_and_writes(string file, int models, int texts, int fills, int segments, int triangles)
    {
        var model = ModelLoader.Load(Read(file), file, Options);
        Assert.Equal((models, texts, fills, segments, triangles),
            (model.Metadata.Sheets.Count, model.Texts.Count, model.Fills.Count, model.Meshes.Sum(m => m.EdgeIndices.Length) / 2, model.Meshes.Sum(m => m.Indices.Length) / 3));
        GlbValidation.Validate(GlbWriter.ToArray(model));
        var svg = SvgWriter.ToString(model, new SvgWriteOptions { ProjectFlat = true });
        Assert.Equal(segments > 0 || texts > 0, svg.Contains("<path", StringComparison.Ordinal) || svg.Contains("<text", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("v8-dimension-kinds.dgn", 46, 28)]
    [InlineData("v8-dimension-custom-text.dgn", 1, 0)]
    [InlineData("v8-dimension-text-and-tag.dgn", 1, 0)]
    [InlineData("v8-dimension-radial-note.dgn", 1, 0)]
    [InlineData("v8-dimension-centre-mark.dgn", 1, 0)]
    [InlineData("v8-note-leader.dgn", 1, 0)]
    [InlineData("v8-tolerances.dgn", 9, 0)]
    public void Dimensions_fill_the_range_their_element_states(string file, int drawn, int notDrawn)
    {
        var data = new DgnV8(Read(file), Encoding.Latin1, Token);
        var count = 0;
        var left = 0;
        foreach (var model in data.Models)
        {
            foreach (var element in model.Elements)
            {
                var h = DgnV8.Header(element.Span);
                if (h.Type != DgnType.Dimension || data.Decode(element.Span, h) is not DgnDimension d)
                {
                    continue;
                }

                var drawing = new DgnDimensionDrawing(d) { MetersPerUor = 1, UnitMeters = 1 };
                if (!drawing.Draw())
                {
                    left++;
                    continue;
                }

                count++;

                // The lines and arrows must be inside; the width of a text depends on the font, so it is left out.
                var (low, high) = d.Range!.Value;
                foreach (var p in drawing.Strokes.SelectMany(s => s).Concat(drawing.Arrows.SelectMany(a => a)))
                {
                    var slack = Math.Max(d.TextHeight, d.TerminatorHeight) * 0.1 + 2;
                    Assert.True(p.X >= low.X - slack && p.X <= high.X + slack && p.Y >= low.Y - slack && p.Y <= high.Y + slack,
                        $"{file}: kind {d.Kind} draws ({p.X}, {p.Y}) outside ({low.X}, {low.Y}) - ({high.X}, {high.Y})");
                }
            }
        }

        Assert.Equal((drawn, notDrawn), (count, left));
    }

    [Fact]
    public void Known_texts_of_real_files()
    {
        static string[] Texts(string file) => [.. ModelLoader.Load(Read(file), file).Texts.Select(t => t.Text)];
        Assert.Contains("MAINTENANCE", Texts("v7-offices-map.dgn"));
        Assert.Contains("ISSUE FOR PERMIT", Texts("v8-sheet-frame.dgn"));
        var tolerances = Texts("v8-tolerances.dgn");
        Assert.Contains("maxEdgeLenth", tolerances);
        Assert.Contains("angle", tolerances);
    }

    /// <summary>The drawing marks the ends of the spans of its curves with small circles, so MicroStation's own points say where the curves are.</summary>
    [Fact]
    public void B_spline_curves_pass_through_the_marks_at_their_knots()
    {
        var file = new DgnV8(Read("v8-b-spline-curves.dgn"), Encoding.Latin1, Token);
        var data = file.Models[0];
        var marks = new List<V3>();
        for (var i = 0; i < data.Elements.Count; i++)
        {
            var h = DgnV8.Header(data.Elements[i].Span);
            if (h.Type == DgnType.Arc && file.Decode(data.Elements[i].Span, h) is DgnConic arc)
            {
                marks.Add(arc.Center);
            }
        }

        var model = ModelLoader.Load(Read("v8-b-spline-curves.dgn"), "a.dgn", Options);
        var scale = 1 / data.UorPerMaster;
        var on = marks.Count(m => model.Meshes.Any(mesh => Enumerable.Range(0, mesh.EdgeIndices.Length / 2).Any(e => Distance(mesh, e, m * scale) < 0.05)));
        // At the other 35 the drawing leaves the curve out inside the circle.
        Assert.Equal((50, 15), (marks.Count, on));

        static double Distance(MeshData mesh, int edge, V3 p)
        {
            V3 At(uint i) => new(mesh.Positions[3 * i], mesh.Positions[3 * i + 1], 0);
            V3 a = At(mesh.EdgeIndices[2 * edge]), ab = At(mesh.EdgeIndices[2 * edge + 1]) - a, ap = p with { Z = 0 } - a;
            var t = ab.Dot(ab) > 0 ? Math.Clamp(ap.Dot(ab) / ab.Dot(ab), 0, 1) : 0;
            return (ap - ab * t).Length;
        }
    }
}
