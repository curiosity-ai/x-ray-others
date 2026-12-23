using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Rendering;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Rendering;

/// <summary>
/// The limit on the glyph outline points the text clips of one display list add to the clipping path (ISO 32000-2 §9.3.6, issue
/// #992): past it the glyphs still paint but do not clip, as past the run's glyph limit, with one diagnostic.
/// </summary>
public sealed class TextClipPointLimitTests
{
    private const string Helvetica = "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>";

    [Fact]
    public void The_text_clips_of_a_display_list_add_at_most_the_point_limit_and_report_it_once()
    {
        // 60,000 glyphs O in mode 7, within the run's 262,144 clip glyphs but past the 1,048,576 points; then a second text object,
        // which adds no clip at all.
        var content = new StringBuilder("BT /F1 1 Tf 7 Tr ");
        string line = new('O', 1000);
        for (int i = 0; i < 60; i++)
        {
            content.Append('(').Append(line).Append(") Tj ");
        }

        content.Append("ET BT /F1 1 Tf 7 Tr (O) Tj ET");
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString()), Helvetica));
        var counter = new ClipCounter();

        document.Pages[0].CreateDisplayList().Replay(counter);

        Assert.Equal(1, counter.Clips);
        Assert.InRange(counter.Points, DisplayListBuilder.MaxTextClipPoints - 1000, DisplayListBuilder.MaxTextClipPoints);
        Assert.Equal(60_001, counter.Glyphs);
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentTextClipPointLimitExceeded");
    }

    [Fact]
    public void Text_clips_within_the_point_limit_clip_with_every_glyph()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes("BT /F1 10 Tf 7 Tr (OO) Tj ET BT /F1 10 Tf 7 Tr (O) Tj ET"), Helvetica));
        var counter = new ClipCounter();

        document.Pages[0].CreateDisplayList().Replay(counter);

        Assert.Equal(2, counter.Clips);
        Assert.True(counter.Points > 0);
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentTextClipPointLimitExceeded");
    }

    [Fact]
    public void Text_painted_in_a_pattern_after_the_limit_still_paints_and_charges_nothing_to_it()
    {
        // The text clips spend the limit first; then two glyphs filled in a shading pattern (§8.7.4.1), which are painted as paths of
        // their outlines through the same buffers but are no clip, so the limit neither stops them nor counts them.
        var content = new StringBuilder("BT /F1 1 Tf 7 Tr ");
        string line = new('O', 1000);
        for (int i = 0; i < 60; i++)
        {
            content.Append('(').Append(line).Append(") Tj ");
        }

        content.Append("ET /Pattern cs /P0 scn BT /F1 10 Tf 0 Tr (OO) Tj ET");
        string resources = Helvetica + " /Pattern << /P0 << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceGray "
            + "/Coords [0 0 612 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> >> >>";
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString()), resources));
        var counter = new ClipCounter();

        document.Pages[0].CreateDisplayList().Replay(counter);

        Assert.Equal(2, counter.PatternFills);
        Assert.Equal(1, counter.Clips);
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentTextClipPointLimitExceeded");
    }

    /// <summary>Counts the clip paths and their points, and the glyphs painted.</summary>
    private sealed class ClipCounter : IRenderingBackend
    {
        public int Clips { get; private set; }

        public long Points { get; private set; }

        public int Glyphs { get; private set; }

        public int PatternFills { get; private set; }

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
            Clips++;
            Points += path.Points.Length;
        }

        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
        {
        }

        public void DrawGlyphs(in GlyphRun run) => Glyphs += run.Glyphs.Length;

        public void DrawShading(in DisplayShading shading)
        {
        }

        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading) => PatternFills++;

        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading)
        {
        }

        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern)
        {
        }

        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern)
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

        public void DrawGroup(in DisplayGroup group)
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
