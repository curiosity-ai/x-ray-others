using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// The CFF subset merger over hand-built programs. Adobe Technical Notes #5176 and #5177; ISO 32000-2 §9.9.2.
/// </summary>
public sealed class CffSubsetMergerTests
{
    [Fact]
    public void A_subset_with_a_glyph_that_uses_the_random_operator_is_refused_as_its_merged_glyph_id_would_draw_it_differently()
    {
        // Fuzz finding (cff-subset): the interpreter seeds random with the glyph id, so glyph 1 drew another outline as glyph 2 of the
        // merged program. 5177 §4.4.
        byte[] program = Program();
        CffMergeSource source = CffSubsetMerger.Open(program, out string? openRefusal)!;
        Assert.Null(openRefusal);

        CffSubsetMerger merger = CffSubsetMerger.NameKeyed();
        Assert.False(merger.TryAdd(source, [1], out string? refusal));
        Assert.Contains("random operator", refusal, StringComparison.Ordinal);
        Assert.Null(merger.Build());
    }

    [Fact]
    public void A_subset_whose_glyphs_do_not_use_the_random_operator_still_merges()
    {
        byte[] program = Program();
        CffMergeSource source = CffSubsetMerger.Open(program, out _)!;
        CffSubsetMerger merger = CffSubsetMerger.NameKeyed();

        Assert.True(merger.TryAdd(source, [2], out string? refusal), refusal);
        CffFontProgram merged = Parse(merger.Build()!);

        Assert.True(merged.Font.TryGetGlyphId("B", out int glyph));
        Assert.Equal(Outline(Parse(program), 2), Outline(merged, glyph));
    }

    [Fact]
    public void A_subset_with_two_glyphs_of_one_name_that_draw_differently_is_refused()
    {
        // Fuzz finding (cff-subset, issue 876 upstream): a charset named glyphs 1 and 2 both /O; the merged program keeps one glyph per name,
        // and it kept glyph 2's triangle for /O, which the original resolves to glyph 1's square. 5176 §13.
        var builder = new CffBuilder { Name = "RepeatedName" };
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("O", CffBuilder.T2(0, 0, "rmoveto", 500, 0, "rlineto", 0, 500, "rlineto", -500, 0, "rlineto", "endchar")));
        builder.Glyphs.Add(("O", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", 300, -700, "rlineto", "endchar")));
        CffMergeSource source = CffSubsetMerger.Open(builder.Build(), out _)!;

        CffSubsetMerger merger = CffSubsetMerger.NameKeyed();
        Assert.False(merger.TryAdd(source, [1, 2], out string? refusal));
        Assert.Contains("two of its glyphs are named /O", refusal, StringComparison.Ordinal);
        Assert.Null(merger.Build());
    }

    [Fact]
    public void A_subset_with_two_glyphs_of_one_name_that_draw_the_same_outline_still_merges()
    {
        var builder = new CffBuilder { Name = "RepeatedName" };
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("O", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", 300, -700, "rlineto", "endchar")));
        builder.Glyphs.Add(("O", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", 300, -700, "rlineto", "endchar")));
        byte[] program = builder.Build();
        CffMergeSource source = CffSubsetMerger.Open(program, out _)!;

        CffSubsetMerger merger = CffSubsetMerger.NameKeyed();
        Assert.True(merger.TryAdd(source, [1, 2], out string? refusal), refusal);
        CffFontProgram merged = Parse(merger.Build()!);

        Assert.Equal(2, merged.GlyphCount);
        Assert.True(merged.Font.TryGetGlyphId("O", out int glyph));
        Assert.Equal(Outline(Parse(program), 1), Outline(merged, glyph));
    }

    /// <summary>.notdef, A (a line whose end the random operator places) and B (a plain triangle).</summary>
    private static byte[] Program()
    {
        var builder = new CffBuilder { Name = "RandomGlyph" };
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("A", CffBuilder.T2(0, 300, "rmoveto", "random", 0, "rlineto", 0, 300, "rlineto", "endchar")));
        builder.Glyphs.Add(("B", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", 300, -700, "rlineto", "endchar")));
        return builder.Build();
    }

    private static CffFontProgram Parse(byte[] program) => Assert.IsType<CffFontProgram>(new CffFontProgramParser().Parse(program, new FontProgramContext()));

    private static string Outline(FontProgram program, int glyph)
    {
        var outline = new GlyphOutline();
        Assert.Equal(GlyphOutlineStatus.Complete, program.GetOutline(glyph, outline));
        return string.Join(' ', outline.Path.Verbs.ToArray()) + " " + string.Join(' ', outline.Path.Points.ToArray().Select(point => FormattableString.Invariant($"{point.X},{point.Y}")));
    }
}
