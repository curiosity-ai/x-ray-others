using System.Buffers.Binary;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// The TrueType subsetter over programs built in memory: a subset re-parses with exactly the glyphs it kept. ISO 32000-2
/// §9.9 (Table 124) and §9.9.2.
/// </summary>
public sealed class TrueTypeSubsetterTests
{
    [Theory]
    [InlineData(6)]
    [InlineData(32)]
    public void A_damaged_table_version_does_not_move_the_subset_tables(int maxpLength)
    {
        // A fuzzing finding (truetype-subset, issue 343 upstream): "maxp" version 0x01000000 and an empty .notdef. In the subset the byte
        // before "maxp" is the zero low byte of the last "loca" offset, so a copied version read as a valid one a byte early and
        // numGlyphs as 0. Damaged "head" and "hhea" versions are copied the same way.
        byte[] maxp = new byte[maxpLength];
        maxp[0] = 0x01;
        maxp[5] = 2;
        byte[] program = new TrueTypeBuilder
        {
            Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(0, 0, 100, 100) },
            LongOffsets = true,
            Overrides = { ["maxp"] = maxp },
        }.Build();
        program[Offset(program, "head") + 1] = 0x02;
        program[Offset(program, "hhea") + 1] = 0x02;
        Assert.Equal(2, Parse(program).GlyphCount);

        foreach (int[] glyphs in (int[][])[[], [1]])
        {
            SubsetProgram subset = Assert.IsType<SubsetProgram>(TrueTypeSubsetter.Subset(SfntFile.Open(program, new FontProgramContext())!, glyphs));
            var context = new FontProgramContext { IsCidFont = true };
            FontProgram result = Parse(subset.Program, context);

            Assert.Equal(subset.Glyphs.Length, result.GlyphCount);
            Assert.Empty(context.Diagnostics);
        }
    }

    [Fact]
    public void A_program_whose_loca_offsets_make_glyphs_overlap_is_not_subset_rather_than_copied_many_times_over()
    {
        // Fuzz finding (1.1.0-rc.1, truetype-subset and type1-to-cff): loca offsets that go back made every glyph span most of glyf,
        // so the whole-program subset a canvas font embeds first copied a 150 KB table once per glyph, gigabytes in all. Here 100
        // glyphs of 12 bytes each read, every other one, as the whole 1,200-byte table.
        var builder = new TrueTypeBuilder { LongOffsets = true };
        builder.Glyphs.Add([]);
        builder.Glyphs.AddRange(Enumerable.Range(0, 100).Select(index => TrueTypeBuilder.Rectangle(index, 0, index + 100, 100)));
        byte[] program = builder.Build();
        int[] even = [.. Enumerable.Range(1, 50).Select(index => index * 2)];
        Assert.NotNull(TrueTypeSubsetter.Subset(SfntFile.Open(program, new FontProgramContext())!, even));

        int loca = Offset(program, "loca");
        int end = BinaryPrimitives.ReadInt32BigEndian(program.AsSpan(loca + (101 * 4)));
        for (int glyph = 1; glyph <= 100; glyph++)
        {
            BinaryPrimitives.WriteInt32BigEndian(program.AsSpan(loca + (glyph * 4)), glyph % 2 == 0 || glyph == 1 ? 0 : end);
        }

        SfntFile damaged = SfntFile.Open(program, new FontProgramContext())!;
        Assert.Equal(end, TrueTypeGlyphTable.Open(damaged)!.Value.Data(2).Length);
        Assert.Null(TrueTypeSubsetter.Subset(damaged, even));

        // One glyph that spans the whole table overlaps no other: it is kept.
        Assert.Equal([0, 2], TrueTypeSubsetter.Subset(damaged, [2])!.Glyphs);
    }

    [Fact]
    public void A_subset_of_a_font_whose_hhea_states_no_maximum_advance_keeps_advances_and_bearings()
    {
        // Issue 1000 upstream: the source's "hmtx" was read one byte late, and a subset kept the wrong advances and bearings for good. The
        // subset copies the 0 maximum, so it is read again (and subset again) under the same limits.
        byte[] program = new TrueTypeBuilder
        {
            Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(11, 0, 240, 200), TrueTypeBuilder.Rectangle(10, 0, 240, 200), TrueTypeBuilder.Rectangle(15, 0, 240, 200) },
            Metrics = [(256, 0), (256, 11), (256, 10), (256, 15)],
            HorizontalMetricCount = 1,
            AdvanceWidthMax = 0,
        }.Build();

        var context = new FontProgramContext { IsCidFont = true };
        SubsetProgram subset = TrueTypeSubsetter.Subset(SfntFile.Open(program, context)!, [1, 3])!;
        SubsetProgram again = TrueTypeSubsetter.Subset(SfntFile.Open(subset.Program, context)!, [2])!;
        FontProgram once = Parse(subset.Program, context);
        FontProgram twice = Parse(again.Program, context);

        Assert.Equal([new GlyphMetrics(256, 0), new GlyphMetrics(256, 11), new GlyphMetrics(256, 15)], Enumerable.Range(0, 3).Select(once.GetMetrics));
        Assert.Equal([new GlyphMetrics(256, 0), new GlyphMetrics(256, 15)], Enumerable.Range(0, 2).Select(twice.GetMetrics));
        Assert.Equal(OutlineText.Of(Parse(program), 3), OutlineText.Of(twice, 1));
        Assert.Empty(context.Diagnostics);
    }

    private static FontProgram Parse(byte[] program, FontProgramContext? context = null) =>
        Assert.IsAssignableFrom<FontProgram>(new TrueTypeFontProgramParser().Parse(program, context ?? new FontProgramContext()));

    private static int Offset(byte[] font, string tag)
    {
        int count = (font[4] << 8) | font[5];
        for (int index = 0; index < count; index++)
        {
            int record = 12 + (16 * index);
            if (System.Text.Encoding.ASCII.GetString(font, record, 4) == tag)
            {
                return (font[record + 8] << 24) | (font[record + 9] << 16) | (font[record + 10] << 8) | font[record + 11];
            }
        }

        throw new InvalidOperationException(tag);
    }
}
