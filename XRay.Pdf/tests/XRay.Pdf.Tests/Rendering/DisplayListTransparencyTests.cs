using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Rendering;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Rendering;

/// <summary>
/// What the display list records of the transparency model beyond group XObjects: the page group of a page without a <c>Group</c>
/// entry (ISO 32000-2 §11.4.7), the implicit knockout group of a text object (§9.3.8) and the alpha is shape flag (§11.6.4.4).
/// </summary>
public sealed class DisplayListTransparencyTests
{
    private const string States =
        "/ExtGState << /Half << /ca 0.5 >> /Screen << /BM /Screen >> /NoKnockout << /TK false >> /Shape << /ca 0.5 /CA 0.25 /AIS true >> "
        + "/Opacity << /AIS false >> /ShapeOnly << /AIS true >> >>";

    [Fact]
    public void A_page_without_a_group_whose_content_blends_paints_in_an_isolated_page_group()
    {
        List<string> operations = Record("/Screen gs 0 0 1 1 re f");

        // §11.4.7: the page group is isolated, so the blend does not see the page's white.
        Assert.Equal(
            [
                "group Page isolated",
                "save",
                "compositing 1 1 Screen",
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | DeviceGray 0",
                "restore",
                "end group",
            ],
            operations);
    }

    [Fact]
    public void A_page_without_a_group_whose_content_does_not_blend_records_no_page_group()
    {
        // Normal alone composites the same onto the page as in an isolated group composited onto it (§11.4.5): nothing is recorded.
        Assert.Equal(
            ["compositing 1 0.5 Normal", "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | DeviceGray 0"],
            Record("/Half gs 0 0 1 1 re f"));
        Assert.Empty(Record("0 0 1 1 re n"));
    }

    [Fact]
    public void A_blend_mode_inside_a_tiling_cell_or_at_a_group_keeps_the_page_group()
    {
        string cell = ContentSamples.Stream(
            "/Screen gs 0 0 5 5 re f",
            "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << " + States + " >>");
        List<string> tiled = Record("/Pattern cs /P0 scn 0 0 100 100 re f", "/Pattern << /P0 5 0 R >>", cell);
        string form = ContentSamples.Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 1 1] /Group << /S /Transparency >>");
        List<string> grouped = Record("/Screen gs /Fm0 Do", "/XObject << /Fm0 5 0 R >>", form);

        Assert.Equal("group Page isolated", tiled[0]);
        Assert.Equal("group Page isolated", grouped[0]);
    }

    [Fact]
    public void Annotations_are_recorded_after_the_page_group_closes()
    {
        byte[] file = ContentSamples.File(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << " + States + " >> /Contents 4 0 R /Annots [5 0 R] >>",
            ContentSamples.Stream("/Screen gs 0 0 1 1 re f"),
            "<< /Type /Annot /Subtype /Square /Rect [10 10 20 20] /F 4 /AP << /N 6 0 R >> >>",
            ContentSamples.Stream("0 0 10 10 re f", "/Type /XObject /Subtype /Form /BBox [0 0 10 10]"),
        ]);
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList(DisplayLayers.Content | DisplayLayers.Annotations).Replay(recorder);

        // §11.4.7 and §12.5.5: the annotation composites over the page group's result, not inside the group.
        List<string> operations = recorder.Operations;
        int end = operations.IndexOf("end group");
        int annotation = operations.FindIndex(line => line.StartsWith("annotation Square", StringComparison.Ordinal));
        Assert.Contains("group Page isolated", operations);
        Assert.True(end >= 0 && annotation > end, string.Join('\n', operations));
    }

    [Fact]
    public void The_glyphs_of_a_translucent_text_object_paint_in_one_knockout_group()
    {
        List<string> operations = RecordText("/Half gs BT /F1 10 Tf 100 300 Td (II) Tj (I) Tj ET BT /F1 10 Tf 100 200 Td (II) Tj ET");

        // §9.3.8: each text object is one non-isolated knockout group, composited at alpha 1 with Normal; its glyphs carry the alpha.
        string[] groups = [.. operations.Where(line => line.StartsWith("group", StringComparison.Ordinal))];
        Assert.Equal(2, groups.Length);
        Assert.All(groups, line => Assert.StartsWith("group Text knockout bbox [", line));
        Assert.Equal(2, operations.Count(line => line == "end group"));
        int first = operations.IndexOf(groups[0]);
        Assert.Equal("save", operations[first + 1]);
        Assert.Equal("compositing 1 0.5 Normal", operations[first + 2]);
        Assert.Equal(2, operations.Count(line => line.StartsWith("glyphs", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_text_group_is_bounded_by_its_glyphs()
    {
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(Encoding.ASCII.GetBytes("/Half gs BT /F1 10 Tf 100 300 Td (II) Tj ET"), States));
        var recorder = new BoundsBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // Two glyphs 6 units apart at 10 units, from (100, 300): the box holds both outlines and nothing far from them.
        PdfRectangle box = Assert.Single(recorder.Boxes);
        Assert.InRange(box.Left, 99, 101);
        Assert.InRange(box.Right, 106, 113);
        Assert.InRange(box.Bottom, 297, 301);
        Assert.InRange(box.Top, 301, 311);
    }

    [Theory]
    [InlineData("BT /F1 10 Tf 100 300 Td (II) Tj ET")]
    [InlineData("/Half gs BT /F1 10 Tf 100 300 Td (I) Tj ET")]
    [InlineData("/Half gs /NoKnockout gs BT /F1 10 Tf 100 300 Td (II) Tj ET")]
    [InlineData("/Half gs BT /F1 10 Tf 3 Tr 100 300 Td (II) Tj ET")]
    public void Opaque_text_a_single_glyph_text_knockout_off_and_invisible_text_need_no_group(string content)
    {
        // Opaque glyphs replace one another anyway; one glyph has nothing to knock out; TK false composites glyph over glyph.
        List<string> operations = RecordText(content);

        Assert.DoesNotContain(operations, line => line.StartsWith("group", StringComparison.Ordinal));
        Assert.DoesNotContain("save", operations);
    }

    [Fact]
    public void Text_knockout_set_inside_a_text_object_is_ignored_until_the_next_one()
    {
        // §9.3.8: TK applies to entire text objects, so the gs between BT and ET changes nothing for this one.
        List<string> inside = RecordText("/Half gs BT /NoKnockout gs /F1 10 Tf 100 300 Td (II) Tj ET");
        List<string> before = RecordText("/Half gs /NoKnockout gs BT /F1 10 Tf 100 300 Td (II) Tj ET BT 100 200 Td (II) Tj ET");

        Assert.Single(inside, line => line.StartsWith("group Text", StringComparison.Ordinal));
        Assert.DoesNotContain(before, line => line.StartsWith("group", StringComparison.Ordinal));
    }

    [Fact]
    public void A_single_translucent_glyph_is_recorded_as_without_text_knockout()
    {
        // The group opened for the glyph leaves the list when the text object ends with nothing to knock out.
        Assert.Equal(
            RecordText("/Half gs /NoKnockout gs BT /F1 10 Tf 100 300 Td (I) Tj ET 0 0 1 1 re f"),
            RecordText("/Half gs BT /F1 10 Tf 100 300 Td (I) Tj ET 0 0 1 1 re f"));
    }

    [Fact]
    public void Alpha_is_shape_reaches_the_backend_with_the_alpha_constants()
    {
        List<string> operations = Record("/Shape gs 0 0 1 1 re f /Opacity gs 0 0 1 1 re f");

        // §11.6.4.4: AIS says whether CA and ca are shape or opacity; the flag follows the alpha constants it applies to.
        Assert.Equal(
            [
                "compositing 0.25 0.5 Normal",
                "alpha is shape",
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | DeviceGray 0",
                "compositing 0.25 0.5 Normal",
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | DeviceGray 0",
            ],
            operations);
    }

    [Fact]
    public void Alpha_is_shape_with_both_alphas_at_one_records_nothing()
    {
        Assert.Equal(["fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | DeviceGray 0"], Record("/ShapeOnly gs 0 0 1 1 re f"));
    }

    [Fact]
    public void A_group_painted_with_alpha_is_shape_carries_the_flag_with_its_opacity()
    {
        string form = ContentSamples.Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 1 1] /Group << /S /Transparency /I true >>");
        List<string> shape = Record("/Shape gs /Fm0 Do", "/XObject << /Fm0 5 0 R >>", form);
        List<string> opacity = Record("/Half gs /Fm0 Do", "/XObject << /Fm0 5 0 R >>", form);

        Assert.Contains(shape, line => line.StartsWith("group Transparency isolated opacity 0.5 shape", StringComparison.Ordinal));
        Assert.Contains(opacity, line => line.StartsWith("group Transparency isolated opacity 0.5 bbox", StringComparison.Ordinal));
    }

    private static List<string> Record(string content, string resources = "", params string[] objects)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content), States + " " + resources, objects));
        var recorder = new RecordingBackend();
        document.Pages[0].CreateDisplayList().Replay(recorder);
        return recorder.Operations;
    }

    private static List<string> RecordText(string content)
    {
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(Encoding.ASCII.GetBytes(content), States));
        var recorder = new RecordingBackend();
        document.Pages[0].CreateDisplayList().Replay(recorder);
        return [.. recorder.Operations.Select(line => line.StartsWith("glyphs", StringComparison.Ordinal) ? "glyphs" : line)];
    }

    /// <summary>Keeps the bounding boxes of the groups it is handed, in default user space.</summary>
    private sealed class BoundsBackend : IRenderingBackend
    {
        public List<PdfRectangle> Boxes { get; } = [];

        public void DrawGroup(in DisplayGroup group)
        {
            Assert.True(group.HasBoundingBox);
            PdfRectangle box = group.BoundingBox;
            PathPoint low = group.Matrix.Transform(box.Left, box.Bottom);
            PathPoint high = group.Matrix.Transform(box.Right, box.Top);
            Boxes.Add(new PdfRectangle(low.X, low.Y, high.X, high.Y));
        }

        public void SaveState()
        {
        }

        public void RestoreState()
        {
        }

        public void SetTransform(in Matrix transform)
        {
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color)
        {
        }

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
        {
        }

        public void IntersectClip(PathView path, FillRule rule)
        {
        }

        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
        {
        }

        public void DrawGlyphs(in GlyphRun run)
        {
        }

        public void DrawShading(in DisplayShading shading)
        {
        }

        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading)
        {
        }

        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading)
        {
        }

        public void FillImageMask(DisplayImageMask mask, in DisplayColor color)
        {
        }

        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode)
        {
        }

        public void SetSoftMask(in DisplaySoftMask mask)
        {
        }

        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern)
        {
        }

        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern)
        {
        }

        public void BeginAnnotation(in DisplayAnnotation annotation)
        {
        }

        public void EndAnnotation()
        {
        }

        public void SetDeviceParameters(in DisplayDeviceParameters parameters)
        {
        }
    }
}
