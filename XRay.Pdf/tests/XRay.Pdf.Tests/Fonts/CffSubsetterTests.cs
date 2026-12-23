using System.Text;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

#pragma warning disable CA5394 // Reproducible test data, not security.

/// <summary>
/// The CFF subsetter over seeded random subroutine-heavy programs: more than 1,240 local and global subroutines (bias
/// 1131), nested calls across both INDEXes, <c>hintmask</c> operators inside subroutines whose mask length depends on the calling
/// glyph's stems, and mask bytes that read as operators. Every glyph of every random subset draws as in the original, the subset
/// has no subroutines left to dangle, and only the Font DICTs used survive. Adobe Technical Notes #5176 and #5177; ISO 32000-2
/// §9.7.4.2 and §9.9.2.
/// </summary>
public sealed class CffSubsetterTests
{
    private const int Glyphs = 400;
    private const int Subrs = 1300;

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void Random_subsets_of_a_subroutine_heavy_program_draw_every_glyph_as_the_original_with_no_subroutines_left(int seed, bool cidKeyed)
    {
        byte[] program = Program(seed, cidKeyed, computedCall: false);
        CffFontProgram original = Parse(program);
        var random = new Random(seed);
        for (int round = 0; round < 8; round++)
        {
            int[] glyphs = [.. Enumerable.Range(0, 1 + random.Next(40)).Select(_ => random.Next(Glyphs))];
            SubsetProgram subset = CffSubsetter.Subset(program, glyphs)!;
            CffFontProgram result = Parse(subset.Program);

            int[] expected = [0, .. glyphs.Where(glyph => glyph != 0).Distinct().Order()];
            Assert.Equal(expected, subset.Glyphs);
            Assert.Equal(subset.Glyphs.Length, result.GlyphCount);
            Assert.True(result.Font.IsCidKeyed);
            Assert.Equal(0, result.Font.GlobalSubrs.Count);
            for (int glyph = 0; glyph < subset.Glyphs.Length; glyph++)
            {
                Assert.Equal(0, result.Font.GetPrivate(glyph).Subrs.Count);
                Assert.True(result.Font.TryGetGlyphForCid(subset.Glyphs[glyph], out int found) && found == glyph);
                Assert.Equal(Outline(original, subset.Glyphs[glyph]), Outline(result, glyph));
                Assert.Equal(original.GetMetrics(subset.Glyphs[glyph]).AdvanceWidth, result.GetMetrics(glyph).AdvanceWidth);
            }

            // Font DICTs (CID-keyed: one per third of the glyphs) are renumbered in FDArray order, keeping only those used.
            int[] usedDicts = [.. subset.Glyphs.Select(original.Font.GetFontDict).Distinct().Order()];
            for (int glyph = 0; glyph < subset.Glyphs.Length; glyph++)
            {
                Assert.Equal(Array.IndexOf(usedDicts, original.Font.GetFontDict(subset.Glyphs[glyph])), result.Font.GetFontDict(glyph));
            }
        }
    }

    [Fact]
    public void CFF_data_after_junk_that_reads_OTTO_subsets_as_the_shifted_CFF_data_the_parser_does_not_take()
    {
        // 1.1.0-rc.1 fuzz run 48654281359 (cff-subset): a "CFF " table whose junk before the header is "OTTO". The subsetter reads it as
        // CFF data shifted by junk (as pdf.js does); the parser, given the same bytes, takes them for an OpenType program and finds
        // none, so the fuzz target reads the original through CffFont.Read, as the subsetter does.
        byte[] program = [.. "OTTO"u8, .. Program(6, cidKeyed: false, computedCall: false)];
        var context = new FontProgramContext();
        var original = new CffFontProgram(CffFont.Read(program, context)!, context, FontProgramFormat.Cff, null, []);

        SubsetProgram subset = CffSubsetter.Subset(program, [1, 2, 3])!;
        CffFontProgram result = Parse(subset.Program);

        Assert.Null(new CffFontProgramParser().Parse(program, new FontProgramContext()));
        Assert.Equal([0, 1, 2, 3], subset.Glyphs);
        for (int glyph = 0; glyph < subset.Glyphs.Length; glyph++)
        {
            Assert.Equal(Outline(original, subset.Glyphs[glyph]), Outline(result, glyph));
        }
    }

    [Fact]
    public void A_subroutine_number_computed_by_arithmetic_keeps_every_subroutine_and_charstring_as_it_is()
    {
        byte[] program = Program(5, cidKeyed: false, computedCall: true);
        CffFontProgram original = Parse(program);
        int[] glyphs = [1, 2, 3, 50, 399];
        SubsetProgram subset = CffSubsetter.Subset(program, glyphs)!;
        CffFontProgram result = Parse(subset.Program);

        Assert.Equal(original.Font.GlobalSubrs.Count, result.Font.GlobalSubrs.Count);
        for (int glyph = 0; glyph < subset.Glyphs.Length; glyph++)
        {
            Assert.Equal(Outline(original, subset.Glyphs[glyph]), Outline(result, glyph));
        }
    }

    [Fact]
    public void An_accent_after_a_call_out_of_range_keeps_its_components_as_the_interpreter_skips_the_call()
    {
        // Fuzz finding (cff-subset): the interpreter pops the operand of a call out of range and goes on, here to an endchar accent.
        var builder = new CffBuilder { Name = "SkippedCall" };
        builder.GlobalSubrs.Add(CffBuilder.T2(0, 0, "rmoveto", 10, 10, "rlineto", "return"));
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("A", CffBuilder.T2(600, 0, 0, "rmoveto", 300, 700, "rlineto", 300, -700, "rlineto", "endchar")));
        builder.Glyphs.Add(("acute", CffBuilder.T2(300, 0, 750, "rmoveto", 100, 100, "rlineto", 50, -50, "rlineto", "endchar")));
        builder.Glyphs.Add(("Aacute", CffBuilder.T2(-48, -76, -30, "callgsubr", 750, 65, 194, "endchar")));
        byte[] program = builder.Build();
        CffFontProgram original = Parse(program);
        Assert.StartsWith("Complete MoveTo LineTo LineTo Close MoveTo LineTo LineTo Close ", Outline(original, 3), StringComparison.Ordinal);

        SubsetProgram subset = CffSubsetter.Subset(program, [3])!;
        CffFontProgram result = Parse(subset.Program);
        Assert.Equal(Outline(original, 3), Outline(result, subset.NewId(3)));
    }

    [Fact]
    public void A_glyph_draws_as_the_original_when_the_subset_drops_a_first_font_dictionary_whose_matrix_cannot_be_inverted()
    {
        // Fuzz finding: the original drew every glyph in FD 0's singular matrix; the subset, without FD 0, in FD 1's.
        // Glyphs 0 and 2 use FD 1, so a subset of glyph 2 drops FD 0.
        CffBuilder builder = CidCffProgramTests.TwoFontDicts([0, 1, 0, 1]);
        builder.FontMatrix = [1, 0, 0, 1, 0, 0];
        builder.FontDicts[0].FontMatrix = [-91, -91, -91, -91, -91, -91];
        builder.FontDicts[1].FontMatrix = [0.001, 0, 0, 0.001, 0, 0];
        byte[] program = builder.Build();
        CffFontProgram original = Parse(program);

        SubsetProgram subset = CffSubsetter.Subset(program, [2])!;
        CffFontProgram result = Parse(subset.Program);

        Assert.Equal([0, 2], subset.Glyphs);
        Assert.Equal(Outline(original, 2), Outline(result, 1));
        Assert.Equal(original.GetMetrics(2).AdvanceWidth * original.FontMatrix.A, result.GetMetrics(1).AdvanceWidth * result.FontMatrix.A, 12);
        Assert.Equal(Outline(original, 0), Outline(result, 0));
    }

    [Fact]
    public void A_name_keyed_glyph_draws_as_the_original_when_its_font_matrix_cannot_be_inverted()
    {
        // Fuzz finding: the CID-keyed subset carries the singular matrix, translation included, in the glyph's outline.
        var builder = new CffBuilder { Name = "SingularMatrix", FontMatrix = [-91, -91, -91, -91, -91, -91] };
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("A", CffBuilder.T2(400, 50, 0, "rmoveto", 400, 0, "rlineto", 0, 700, "rlineto", -400, 0, "rlineto", "endchar")));
        byte[] program = builder.Build();
        CffFontProgram original = Parse(program);

        SubsetProgram subset = CffSubsetter.Subset(program, [1])!;
        CffFontProgram result = Parse(subset.Program);

        Assert.True(result.Font.IsCidKeyed);
        Assert.Equal(Outline(original, 1), Outline(result, 1));
        Assert.Equal(original.GetMetrics(1).AdvanceWidth * original.FontMatrix.A, result.GetMetrics(1).AdvanceWidth * result.FontMatrix.A, 6);
    }

    [Fact]
    public void A_glyph_that_uses_random_in_its_charstring_a_subroutine_or_an_accent_is_known_to_draw_otherwise_under_another_id()
    {
        // Fuzz finding (1.1.0-rc.1, cff-subset): random (5177 §4.4) is drawn from the glyph id, which a subset renumbers, so the
        // subset's glyph may draw otherwise; the oracle leaves out the glyphs this reports.
        var builder = new CffBuilder { Name = "Random" };
        builder.GlobalSubrs.Add(CffBuilder.T2("random", 100, "rlineto", "return"));
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("plain", CffBuilder.T2(0, 0, "rmoveto", 10, 100, "rlineto", "endchar")));
        builder.Glyphs.Add(("direct", CffBuilder.T2(0, 0, "rmoveto", "random", 100, "rlineto", "endchar")));
        builder.Glyphs.Add(("called", CffBuilder.T2(0, 0, "rmoveto", -107, "callgsubr", "endchar")));
        builder.Glyphs.Add(("A", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", "endchar")));
        builder.Glyphs.Add(("acute", CffBuilder.T2(300, 750, "rmoveto", "random", 100, "rlineto", "endchar")));
        builder.Glyphs.Add(("Aacute", CffBuilder.T2(0, 0, 65, 194, "endchar")));
        builder.Glyphs.Add(("B", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", "endchar")));
        byte[] program = builder.Build();
        CffFontProgram original = Parse(program);

        Assert.False(original.UsesRandom(1));
        Assert.True(original.UsesRandom(2));
        Assert.True(original.UsesRandom(3));
        Assert.False(original.UsesRandom(4));
        Assert.True(original.UsesRandom(6));
        Assert.False(original.UsesRandom(7));
        Assert.False(original.UsesRandom(99));

        // In a CID-keyed program glyph 2 becomes glyph 1 of the subset, where random draws another value.
        CffBuilder cid = CidCffProgramTests.TwoFontDicts(null);
        cid.Glyphs[2] = ("cid3284", CffBuilder.T2(0, 0, "rmoveto", "random", 100, "rlineto", "endchar"));
        byte[] cidProgram = cid.Build();
        CffFontProgram cidOriginal = Parse(cidProgram);
        SubsetProgram subset = CffSubsetter.Subset(cidProgram, [2])!;
        Assert.True(cidOriginal.UsesRandom(2));
        Assert.Equal(1, subset.NewId(2));
        Assert.NotEqual(Outline(cidOriginal, 2), Outline(Parse(subset.Program), 1));
    }

    [Fact]
    public void A_program_that_is_not_cff_or_has_type_1_charstrings_is_not_subset()
    {
        Assert.Null(CffSubsetter.Subset(new byte[] { 0, 1, 0, 0, 0, 0 }, [1]));
        var builder = new CffBuilder { TopDictPrefix = [.. CffBuilder.DictInteger(1), 12, 6] };
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        Assert.Null(CffSubsetter.Subset(builder.Build(), [0]));
    }

    [Fact]
    public void A_program_whose_index_objects_overlap_is_not_subset_rather_than_copied_many_times_over()
    {
        // Fuzz finding (#620, type1-to-cff): offsets that go back make every other object span the whole INDEX, so a subset that
        // copied each one grew a 172 KB program to gigabytes. Here 100 global subroutines of 7 bytes each read as 50 of 700.
        var builder = new CffBuilder { Name = "Overlapping" };
        builder.GlobalSubrs.AddRange(Enumerable.Range(0, 100).Select(_ => CffBuilder.T2(100, 100, "rlineto", 100, -100, "rlineto", "return")));
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("A", CffBuilder.T2(0, 0, "rmoveto", 300, 700, "rlineto", "endchar")));
        byte[] program = builder.Build();
        Assert.NotNull(CffSubsetter.Subset(program, [1]));

        CffIndex names = CffIndex.Read(program, program[2], out _);
        CffIndex strings = CffIndex.Read(program, CffIndex.Read(program, names.End, out _).End, out _);
        int globals = strings.End;
        int offSize = program[globals + 2];
        Assert.Equal(100, (program[globals] << 8) | program[globals + 1]);
        int last = 0;
        for (int at = globals + 3 + (100 * offSize), end = at + offSize; at < end; at++)
        {
            last = (last << 8) | program[at];
        }

        for (int item = 0; item < 100; item++)
        {
            int value = item % 2 == 0 ? 1 : last;
            for (int index = 0; index < offSize; index++)
            {
                program[globals + 3 + (item * offSize) + index] = (byte)(value >> ((offSize - 1 - index) * 8));
            }
        }

        Assert.True(CffFont.Read(program, new FontProgramContext())!.GlobalSubrs.Get(program, 0).Length >= 700);
        Assert.Null(CffSubsetter.Subset(program, [1]));
    }

    /// <summary>
    /// A random program: subroutine i (local or global) is at level (i / 2) % 3 and calls only lower levels of the same parity;
    /// even subroutines serve glyphs with at most 8 stems (one mask byte), odd ones glyphs with 9 to 16 (two).
    /// </summary>
    private static byte[] Program(int seed, bool cidKeyed, bool computedCall)
    {
        var random = new Random(seed);
        int bias = 1131;
        byte[] Segment() => random.Next(2) == 0
            ? CffBuilder.T2(random.Next(-200, 200), random.Next(-200, 200), "rlineto")
            : CffBuilder.T2(random.Next(-200, 200), random.Next(-200, 200), random.Next(-200, 200), random.Next(-200, 200), random.Next(-200, 200), random.Next(-200, 200), "rrcurveto");
        byte[] Mask(int bytes) => [.. Enumerable.Range(0, bytes).Select(_ => (byte)(random.Next(3) == 0 ? 0x0A : random.Next(256)))];
        int Callee(int parity, int belowLevel)
        {
            int level = random.Next(belowLevel);
            int block = random.Next(Subrs / 6);
            return (block * 6) + (level * 2) + parity;
        }

        byte[] Subr(int index)
        {
            int parity = index % 2;
            int level = (index / 2) % 3;
            var body = new List<byte>();
            if (random.Next(2) == 0)
            {
                body.AddRange(CffBuilder.T2("hintmask", Mask(parity + 1)));
            }

            for (int segment = random.Next(1, 4); segment > 0; segment--)
            {
                body.AddRange(Segment());
            }

            if (level > 0)
            {
                body.AddRange(CffBuilder.T2(Callee(parity, level) - bias, random.Next(2) == 0 ? "callsubr" : "callgsubr"));
            }

            body.Add(11);
            return [.. body];
        }

        var builder = new CffBuilder { Name = "RandomSubrs", NominalWidthX = 500 };
        builder.GlobalSubrs.AddRange(Enumerable.Range(0, Subrs).Select(Subr));
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        for (int glyph = 1; glyph < Glyphs; glyph++)
        {
            int stems = random.Next(2, 17);
            int horizontal = random.Next(1, stems);
            int parity = stems > 8 ? 1 : 0;
            var code = new List<object> { random.Next(-100, 600) };
            code.AddRange(Enumerable.Range(0, horizontal * 2).Select(_ => (object)random.Next(1, 40)));
            code.Add("hstemhm");
            code.AddRange(Enumerable.Range(0, (stems - horizontal) * 2).Select(_ => (object)random.Next(1, 40)));
            code.Add("hintmask");
            code.Add(Mask((stems + 7) / 8));
            code.AddRange([random.Next(-50, 50), random.Next(-50, 50), "rmoveto"]);
            for (int call = random.Next(0, 5); call > 0; call--)
            {
                code.AddRange([Callee(parity, 3) - bias, random.Next(2) == 0 ? "callsubr" : "callgsubr"]);
            }

            if (computedCall && glyph % 7 == 0)
            {
                // A subroutine number the walk cannot read: (n - bias - 1) + 1.
                code.AddRange([Callee(parity, 3) - bias - 1, 1, "add", "callgsubr"]);
            }

            code.Add("endchar");
            builder.Glyphs.Add(($"g{glyph}", CffBuilder.T2([.. code])));
        }

        double[] matrix = [0.001, 0, 0, 0.001, 0, 0];
        if (cidKeyed)
        {
            builder.Ros = ("Adobe", "Japan1", 4);
            for (int dict = 0; dict < 3; dict++)
            {
                var fontDict = new CffFontDict { FontMatrix = matrix, NominalWidthX = 500 };
                fontDict.LocalSubrs.AddRange(Enumerable.Range(0, Subrs).Select(Subr));
                builder.FontDicts.Add(fontDict);
            }

            builder.Charset = CffBuilder.CharsetFormat0([.. Enumerable.Range(1, Glyphs - 1).Select(glyph => glyph * 3)]);
            builder.FdSelect = CffBuilder.FdSelectFormat3(Glyphs, (0, 0), (Glyphs / 3, 1), (2 * Glyphs / 3, 2));
        }
        else
        {
            builder.FontMatrix = matrix;
            builder.LocalSubrs.AddRange(Enumerable.Range(0, Subrs).Select(Subr));
        }

        return builder.Build();
    }

    private static CffFontProgram Parse(byte[] program) => Assert.IsType<CffFontProgram>(new CffFontProgramParser().Parse(program, new FontProgramContext()));

    /// <summary>A glyph's outline in text space (through the program's whole matrix) as text, so equal outlines compare equal.</summary>
    private static string Outline(FontProgram program, int glyph)
    {
        var outline = new GlyphOutline();
        GlyphOutlineStatus status = program.GetOutline(glyph, outline);
        Assert.True(status is GlyphOutlineStatus.Complete or GlyphOutlineStatus.Empty, $"glyph {glyph}: {status}");
        var description = new StringBuilder().Append(status).Append(' ');
        foreach (PathVerb verb in outline.Path.Verbs)
        {
            description.Append(verb).Append(' ');
        }

        Matrix matrix = program.FontMatrix;
        foreach (PathPoint point in outline.Path.Points)
        {
            description.Append(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round((point.X * matrix.A) + (point.Y * matrix.C) + matrix.E, 9):R},{Math.Round((point.X * matrix.B) + (point.Y * matrix.D) + matrix.F, 9):R} ");
        }

        return description.ToString();
    }
}
