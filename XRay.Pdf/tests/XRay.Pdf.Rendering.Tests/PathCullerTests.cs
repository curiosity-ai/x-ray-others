#pragma warning disable CA5394 // a seeded Random draws the test paths, not anything secret
using System.Globalization;
using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The culling every backend applies before it strokes, fills or clips (<see cref="PathCuller"/>; ISO 32000-2 §8.5.3.2, §8.5.3.3,
/// §8.5.4, §8.4.3): what it keeps and drops, and that the software rasterizer's tiles are bit for bit the same with and without it.
/// </summary>
public sealed class PathCullerTests
{
    /// <summary>The tiles every pixel comparison renders: a 4 x 4 grid of 64-pixel tiles at 2 px/pt, over the content's area.</summary>
    private const int TileSize = 64;

    // Tile(1, 0, y: 116) shows user space x 32..64 and y 84..116 (2 px/pt). A 1 pt pen with round joins reaches 3.5 px, 1.75 pt.

    [Fact]
    public void An_open_polyline_keeps_only_the_pieces_near_the_tile()
    {
        // A 2 pt pen reaches 4.5 px (2.25 pt): x 29.75..66.25 can touch the tile.
        Captured stroke = CaptureStroke("1 j 2 w 0 100 m 20 100 l 40 100 l 60 100 l 70 100 l 90 100 l 110 100 l 200 100 l S", Tile(1, 0, y: 116));

        Assert.Equal("M 20 100 L 40 100 L 60 100 L 70 100", stroke.Kept);
        Assert.Equal(0, stroke.CulledSubpaths);
        Assert.Equal(4, stroke.CulledSegments);
    }

    [Fact]
    public void A_run_cut_out_of_the_middle_splits_the_subpath_into_pieces()
    {
        // Out to the right of the tile and back: the run outside is cut, and the subpath goes on as a second piece.
        Captured stroke = CaptureStroke("1 j 1 w 40 100 m 60 100 l 70 100 l 100 100 l 100 90 l 70 90 l 60 90 l 40 90 l S", Tile(1, 0, y: 116));

        Assert.Equal("M 40 100 L 60 100 L 70 100 M 70 90 L 60 90 L 40 90", stroke.Kept);
        Assert.Equal(3, stroke.CulledSegments);
    }

    [Fact]
    public void Subpaths_wholly_outside_are_dropped_and_those_inside_kept_without_a_copy()
    {
        Captured stroke = CaptureStroke("1 j 1 w 0 0 m 10 10 l 40 100 m 50 105 l 500 500 m 510 510 l S", Tile(1, 0, y: 116));

        Assert.Equal("M 40 100 L 50 105", stroke.Kept);
        Assert.Equal(2, stroke.CulledSubpaths);

        Captured inside = CaptureStroke("1 j 1 w 40 100 m 50 105 l 45 101 l S", Tile(1, 0, y: 116));
        Assert.True(inside.Unchanged);
    }

    [Fact]
    public void A_dashed_stroke_is_never_culled()
    {
        // Cutting would move the dash pattern's phase; dashed strokes come back as they went in (PathCuller remarks).
        Captured stroke = CaptureStroke("[3 2] 1 d 1 j 1 w 0 100 m 20 100 l 60 100 l 200 100 l 900 900 m 910 910 l S", Tile(1, 0, y: 116));

        Assert.True(stroke.Unchanged);
        Assert.Equal(0, stroke.CulledSubpaths + stroke.CulledSegments);
    }

    [Fact]
    public void A_closed_subpath_keeps_its_joins_and_is_dropped_only_whole()
    {
        // The first square crosses the tile: closed, so none of its far sides is cut. The second lies wholly outside.
        Captured stroke = CaptureStroke("1 j 1 w 40 60 m 300 60 l 300 300 l 40 300 l h 400 400 m 450 400 l 450 450 l h S", Tile(1, 0, y: 116));

        Assert.Equal("M 40 60 L 300 60 L 300 300 L 40 300 Z", stroke.Kept);
        Assert.Equal(1, stroke.CulledSubpaths);
        Assert.Equal(0, stroke.CulledSegments);
    }

    [Fact]
    public void Stroke_adjustment_and_the_thinnest_line_drop_only_whole_subpaths()
    {
        const string path = "0 100 m 20 100 l 60 100 l 200 100 l 600 600 m 610 610 l S";
        Captured adjusted = CaptureStroke("/G gs 1 j 1 w " + path, Tile(1, 0, y: 116), resources: "/ExtGState << /G << /SA true >> >>");
        Captured thinnest = CaptureStroke("1 j 0 w " + path, Tile(1, 0, y: 116));

        Assert.Equal("M 0 100 L 20 100 L 60 100 L 200 100", adjusted.Kept);
        Assert.Equal("M 0 100 L 20 100 L 60 100 L 200 100", thinnest.Kept);
        Assert.Equal(1, thinnest.CulledSubpaths);
        Assert.Equal(0, thinnest.CulledSegments + adjusted.CulledSegments);
    }

    [Fact]
    public void Curves_outside_the_tile_are_cut_by_their_control_points()
    {
        // The first curve's points all lie left of the tile, the last one's right of it.
        Captured stroke = CaptureStroke("1 j 1 w 0 100 m 10 120 20 80 30 100 c 40 100 l 60 100 l 70 100 l 80 400 90 -200 100 100 c S", Tile(1, 0, y: 116));

        Assert.Equal("M 30 100 L 40 100 L 60 100 L 70 100", stroke.Kept);
        Assert.Equal(2, stroke.CulledSegments);

        // A curve from outside to outside whose control points straddle the tile is kept.
        Captured through = CaptureStroke("1 j 1 w 0 100 m 10 100 l 20 300 40 -100 80 300 c S", Tile(1, 0, y: 116));
        Assert.Equal("M 10 100 C 20 300 40 -100 80 300", through.Kept);
    }

    [Fact]
    public void A_huge_width_keeps_segments_far_from_the_tile()
    {
        // A 200 pt pen reaches 202.5 px (101.25 pt): only what lies beyond that is cut.
        Captured stroke = CaptureStroke("1 j 200 w 0 100 m 20 100 l 60 100 l 200 100 l 400 100 l S", Tile(1, 0, y: 116));

        Assert.Equal("M 0 100 L 20 100 L 60 100 L 200 100", stroke.Kept);
        Assert.Equal(1, stroke.CulledSegments);
    }

    [Fact]
    public void The_miter_limit_widens_the_reach()
    {
        // A sharp vertex 24 pt above the tile: its miter (limit 50) can spike into it, so nothing is culled; a round join cannot.
        const string path = "4 w 40 300 m 48 140 l 56 300 l S";
        Captured miter = CaptureStroke("0 j 50 M " + path, Tile(1, 0, y: 116));
        Captured round = CaptureStroke("1 j " + path, Tile(1, 0, y: 116));

        Assert.Equal("M 40 300 L 48 140 L 56 300", miter.Kept);
        Assert.Equal(0, miter.CulledSubpaths + miter.CulledSegments);
        Assert.Equal(1, round.CulledSubpaths);
        Assert.Equal("", round.Kept);
    }

    [Theory]
    [InlineData("1 J 1 j 3 w", true)]
    [InlineData("2 J 0 j 3 w 10 M", true)]
    [InlineData("0 J 2 j 6 w", true)]
    [InlineData("2 J 0 j 0.4 w 4 M", true)]
    [InlineData("0 w", false)]
    [InlineData("1 J 1 j 3 w [6 3] 2 d", false)]
    [InlineData("0 j 50 M 4 w 40 300 m 48 140 l 56 300 l 100 -40 m 104 60 l 108 -40 l S", true)]
    public void Open_polylines_render_the_same_tiles_culled_and_unculled(string style, bool culled)
    {
        // A contour-like zigzag in and out of every tile, caps near the tile edges included. Dashed strokes are not culled, and the
        // thinnest line drops only whole subpaths, which these all reach the grid with.
        var content = new StringBuilder(style).Append(" 0 0 1 RG ");
        var random = new Random(7);
        for (int line = 0; line < 12; line++)
        {
            content.Append(Number(random.NextDouble() * 140)).Append(' ').Append(Number(random.NextDouble() * 140)).Append(" m ");
            for (int point = 0; point < 40; point++)
            {
                content.Append(Number((random.NextDouble() * 180) - 20)).Append(' ').Append(Number((random.NextDouble() * 180) - 20)).Append(" l ");
            }
        }

        content.Append('S');
        AssertTilesIdentical(content.ToString(), expectCulling: culled);
    }

    [Theory]
    [InlineData("1 0 0 1 0 0")]
    [InlineData("0.8 0.6 -0.6 0.8 40 -20")]
    [InlineData("2 0 0.7 0.5 -30 10")]
    [InlineData("0.2 0 0 3 10 -40")]
    public void Curves_and_closed_subpaths_render_the_same_tiles_under_any_transform(string matrix)
    {
        string content =
            $"{matrix} cm 1 j 1 J 2.5 w 1 0 0 RG "
            + "-20 10 m 10 80 40 -30 70 50 c 100 120 130 0 160 60 c 200 100 l S "
            + "20 20 m 60 20 l 60 60 l 20 60 l h 100 100 m 150 100 l 150 150 l h 300 300 m 320 300 l 320 320 l h S "
            + "0 0 1 rg 10 10 m 30 10 l 30 30 l h 90 90 m 120 90 l 105 130 l h 500 10 m 520 10 l 510 30 l h f "
            + "0 1 0 rg 0 100 m 140 100 l 140 140 l 0 140 l h 20 110 m 120 110 l 120 130 l 20 130 l h f*";
        AssertTilesIdentical(content, expectCulling: true);
    }

    [Fact]
    public void Clips_with_subpaths_outside_clip_the_same_tiles()
    {
        // The clip path lies outside some tiles: those must stay blank, the rest are clipped as before.
        const string content = "q 10 10 m 40 10 l 40 40 l 10 40 l h 300 300 m 320 300 l 320 320 l h W n 1 0 0 rg 0 0 200 200 re f Q "
            + "q 100 100 m 130 100 l 130 130 l h W* n 0 0 1 rg 0 0 200 200 re f Q";
        AssertTilesIdentical(content, expectCulling: true);
    }

    [Fact]
    public void A_clip_with_every_subpath_outside_becomes_a_rectangle_outside()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes("300 300 m 320 300 l 320 330 l h 400 400 m 410 410 l 400 420 l h W n")));
        var capture = new Capture(Tile(0, 0, y: 150));
        document.Pages[0].CreateDisplayList().Replay(capture);

        // Every subpath was outside: the first one's bounding rectangle, outside too, still leaves nothing inside the clip.
        Assert.Equal("M 300 300 L 320 300 L 320 330 L 300 330 Z", capture.Clipped);
    }

    [Fact]
    public void Fills_drop_subpaths_wholly_outside_under_either_rule()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes("0 0 10 10 re 40 120 10 10 re 400 400 10 10 re f*")));
        var capture = new Capture(Tile(1, 0, y: 150));
        document.Pages[0].CreateDisplayList().Replay(capture);

        Assert.Equal("M 40 120 L 50 120 L 50 130 L 40 130 Z", capture.Filled);
        Assert.Equal(2, capture.FillCulledSubpaths);
    }

    [Theory]
    [InlineData(0, 0, false)] // The glyph lies inside the 100 x 100 rectangle.
    [InlineData(-11, 0, false)] // Its right edge at -1: within the two pixels a paint may reach.
    [InlineData(-13, 0, true)] // Its right edge at -3: wholly outside.
    [InlineData(103, 0, true)] // Its left edge at 103, past the right edge by more than two pixels.
    [InlineData(101, 0, false)] // Its left edge at 101.
    [InlineData(0, -13, true)] // Above.
    [InlineData(0, 103, true)] // Below.
    public void A_glyph_is_missed_only_when_its_outline_lies_outside_by_more_than_the_margin(double x, double y, bool missed)
    {
        // A 10 x 10 em square with a curve whose control point reaches 2 more to the right: curves are bounded by their control points.
        ReadOnlySpan<PathVerb> verbs = [PathVerb.MoveTo, PathVerb.LineTo, PathVerb.CubicTo, PathVerb.LineTo, PathVerb.Close];
        ReadOnlySpan<PathPoint> points = [new(0, 0), new(8, 0), new(10, 0), new(10, 10), new(8, 10), new(0, 10)];
        var outline = new PathView(verbs, points);
        var culler = new PathCuller();

        Assert.Equal(missed, culler.MissesGlyph(outline, Matrix.CreateTranslation(x, y), 0, 0, 100, 100));
        culler.Enabled = false;
        Assert.False(culler.MissesGlyph(outline, Matrix.CreateTranslation(x, y), 0, 0, 100, 100));
    }

    [Fact]
    public void A_glyph_that_cannot_be_bounded_or_has_no_outline_is_never_missed()
    {
        var culler = new PathCuller();
        ReadOnlySpan<PathVerb> verbs = [PathVerb.MoveTo, PathVerb.LineTo, PathVerb.Close];
        ReadOnlySpan<PathPoint> points = [new(0, 0), new(double.NaN, double.NaN)];

        Assert.False(culler.MissesGlyph(new PathView(verbs, points), Matrix.CreateTranslation(500, 500), 0, 0, 100, 100));
        Assert.False(culler.MissesGlyph(default, Matrix.CreateTranslation(500, 500), 0, 0, 100, 100));
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The transform of a 64-pixel tile at (<paramref name="column"/>, <paramref name="row"/>) of a page drawn at 2 px/pt with y flipped at <paramref name="y"/> pt.</summary>
    internal static Matrix Tile(int column, int row, double y) =>
        new Matrix(2, 0, 0, -2, 0, 2 * y) * Matrix.CreateTranslation(-column * TileSize, -row * TileSize);

    private static Captured CaptureStroke(string content, in Matrix tile, string resources = "")
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content), resources));
        var capture = new Capture(tile);
        document.Pages[0].CreateDisplayList().Replay(capture);
        return new Captured(capture.Stroked, capture.StrokeUnchanged, capture.StrokeCulledSubpaths, capture.StrokeCulledSegments);
    }

    /// <summary>Renders a 4 x 4 grid of tiles of <paramref name="content"/> with culling off and on and asserts every pixel is the same.</summary>
    private static void AssertTilesIdentical(string content, bool expectCulling)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content)));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.Culler.MinimumPoints = 0;
        using var tile = new Bitmap(TileSize, TileSize);
        var capture = new Capture(default) { Record = false };
        bool painted = false;
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 4; column++)
            {
                Matrix transform = Tile(column, row, y: 150);
                tile.Pixels.Clear();
                rasterizer.CullPaths = false;
                rasterizer.Render(list, tile, transform);
                byte[] expected = tile.Pixels.ToArray();
                tile.Pixels.Clear();
                rasterizer.CullPaths = true;
                rasterizer.Render(list, tile, transform);

                Assert.True(expected.AsSpan().SequenceEqual(tile.Pixels), $"Tile ({column}, {row}) differs with culling.");
                painted |= expected.AsSpan().ContainsAnyExcept((byte)0);
                capture.Reset(transform);
                list.Replay(capture);
            }
        }

        Assert.True(painted);
        Assert.Equal(expectCulling, capture.StrokeCulledSubpaths + capture.StrokeCulledSegments + capture.FillCulledSubpaths + capture.ClipCulledSubpaths > 0);
    }

    private readonly record struct Captured(string Kept, bool Unchanged, int CulledSubpaths, int CulledSegments);

    /// <summary>Runs every path of a replay through a <see cref="PathCuller"/> for a 64-pixel tile and records what it keeps.</summary>
    internal sealed class Capture(Matrix device) : IRenderingBackend
    {
        private readonly PathCuller _culler = new() { MinimumPoints = 0 };
        private readonly Stack<Matrix> _saved = new();
        private Matrix _device = device;
        private Matrix _toDevice = device;

        public bool Record { get; init; } = true;

        public string Stroked { get; private set; } = "";

        public bool StrokeUnchanged { get; private set; }

        public int StrokeCulledSubpaths { get; private set; }

        public int StrokeCulledSegments { get; private set; }

        public string Filled { get; private set; } = "";

        public int FillCulledSubpaths { get; private set; }

        public string Clipped { get; private set; } = "";

        public int ClipCulledSubpaths { get; private set; }

        public void Reset(in Matrix device)
        {
            _device = device;
            _toDevice = device;
            _saved.Clear();
        }

        public void SaveState() => _saved.Push(_toDevice);

        public void RestoreState() => _toDevice = _saved.Count > 0 ? _saved.Pop() : _device;

        public void SetTransform(in Matrix transform) => _toDevice = transform * _device;

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
        {
            PathView kept = _culler.Stroke(path, style, _toDevice, 0, 0, TileSize, TileSize);
            StrokeCulledSubpaths += _culler.CulledSubpaths;
            StrokeCulledSegments += _culler.CulledSegments;
            if (Record)
            {
                StrokeUnchanged = kept.Verbs == path.Verbs && kept.Points == path.Points;
                Stroked = Describe(kept);
            }
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color)
        {
            PathView kept = _culler.Fill(path, _toDevice, 0, 0, TileSize, TileSize);
            FillCulledSubpaths += _culler.CulledSubpaths;
            if (Record)
            {
                Filled = Describe(kept);
            }
        }

        public void IntersectClip(PathView path, FillRule rule)
        {
            PathView kept = _culler.Clip(path, _toDevice, 0, 0, TileSize, TileSize);
            ClipCulledSubpaths += _culler.CulledSubpaths;
            if (Record)
            {
                Clipped = Describe(kept);
            }
        }

        public void DrawGlyphs(in GlyphRun run)
        {
        }

        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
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

        private static string Describe(PathView path)
        {
            var text = new StringBuilder();
            ReadOnlySpan<PathPoint> points = path.Points;
            int p = 0;
            foreach (PathVerb verb in path.Verbs)
            {
                (string name, int count) = verb switch
                {
                    PathVerb.MoveTo => ("M", 1),
                    PathVerb.LineTo => ("L", 1),
                    PathVerb.QuadTo => ("Q", 2),
                    PathVerb.CubicTo => ("C", 3),
                    _ => ("Z", 0),
                };
                text.Append(text.Length > 0 ? " " : "").Append(name);
                for (int k = 0; k < count; k++, p++)
                {
                    text.Append(CultureInfo.InvariantCulture, $" {points[p].X:0.###} {points[p].Y:0.###}");
                }
            }

            return text.ToString();
        }
    }
}

/// <summary>The culler on the hot path allocates nothing once its buffers have grown (CLAUDE.md, "Code conventions").</summary>
[Collection(HeavyTestCollection.Name)]
public sealed class PathCullerAllocationTests
{
    [Fact]
    public void Culling_a_warm_path_allocates_nothing()
    {
        // The pieces go into buffers the culler keeps; once they have grown, no call allocates.
        var content = new StringBuilder("1 j 1 J 1 w ");
        for (int line = 0; line < 20; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"{line * 7} 0 m ");
            for (int x = 0; x < 600; x += 5)
            {
                content.Append(CultureInfo.InvariantCulture, $"{x} {(line * 30) + ((x / 5) % 2 * 4)} l ");
            }
        }

        content.Append("S 0 0 m 600 0 l 600 600 l h 50 50 m 80 50 l 80 80 l h f 10 10 m 500 10 l 500 500 l h W n");
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content.ToString())));
        DisplayList list = document.Pages[0].CreateDisplayList();
        var capture = new PathCullerTests.Capture(PathCullerTests.Tile(2, 2, y: 600)) { Record = false };
        Action replay = () => list.Replay(capture);

        long allocated = Allocations.Measure(replay);

        Assert.Equal(0, allocated);
        Assert.True(capture.StrokeCulledSegments > 0);
    }

    [Fact]
    public void Rendering_tiles_of_a_page_spanning_stroke_allocates_nothing_once_warm()
    {
        // The software rasterizer culls through its culler on every stroke, fill and clip: a warm tile render allocates nothing.
        var content = new StringBuilder("1 j 1 J 0.7 w ");
        for (int line = 0; line < 20; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"0 {line * 30} m ");
            for (int x = 0; x < 600; x += 3)
            {
                content.Append(CultureInfo.InvariantCulture, $"{x} {(line * 30) + ((x / 3) % 2 * 4)} l ");
            }
        }

        content.Append('S');
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content.ToString())));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        using var tile = new Bitmap(64, 64);
        Matrix transform = PathCullerTests.Tile(5, 3, y: 600);
        Action render = () => rasterizer.Render(list, tile, transform);

        long allocated = Allocations.Measure(render, warmUpCalls: 5);

        Assert.Equal(0, allocated);
        Assert.True(tile.Pixels.ContainsAnyExcept((byte)0));
    }
}
