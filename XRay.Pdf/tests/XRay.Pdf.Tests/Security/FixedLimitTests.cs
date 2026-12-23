using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Fonts.Resolution;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Fonts.Type1;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images.Png;
using XRay.Pdf.IO;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;
using XRay.Pdf.Signatures;
using XRay.Pdf.Signatures.Validation;
using XRay.Pdf.Structure;
using XRay.Pdf.Tests.Colors;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.Tests.Filters;
using XRay.Pdf.Tests.Fonts;
using XRay.Pdf.Tests.Graphics;
using XRay.Pdf.Tests.OptionalContent;
using XRay.Pdf.Tests.Signatures;
using XRay.Pdf.Tests.StructureTree;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;
using PngImage = XRay.Pdf.Images.Png.PngImage;

namespace XRay.Pdf.Tests.Security;

/// <summary>
/// The fixed internal limits of the threat model (docs/threat-model.md) that only fuzzing reached before: each test
/// crafts the structure that runs into one limit, reaches it, and checks the repair or the diagnostic, with the structure just inside
/// the limit read whole where that is cheap to build.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class FixedLimitTests
{
    // C7: HintTableReader.MaxEntries (2^20).
    [Fact]
    public void Hint_tables_for_more_pages_than_the_entry_limit_are_invalid()
    {
        // ISO 32000-2 Annex F.4.2: the page offset hint table has an entry per page, N of them; more than 2^20 is refused before any
        // column is read, even in a file long enough to hold them.
        var layout = new HintTableLayout(HeaderOffset: 0, HintOffset: 2000, HintLength: 0, FirstPageObjectNumber: 1, PageCount: (1 << 20) + 1, FileLength: long.MaxValue);

        Assert.Null(HintTableReader.Parse(HintTables(sharedEntries: 0), HintPageTableLength, layout, out string? error));
        Assert.Equal("The linearization parameter dictionary's N entry is too large for a hint table.", error);
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData((1 << 20) + 1, "The shared object hint table is truncated or malformed.")]
    public void A_shared_object_hint_table_with_more_entries_than_the_limit_is_invalid(int entries, string? expected)
    {
        // Annex F.4.3, Table F.5 item 4: the number of shared object entries; more than 2^20 is refused before its columns are read.
        var layout = new HintTableLayout(HeaderOffset: 0, HintOffset: 2000, HintLength: 0, FirstPageObjectNumber: 1, PageCount: 1, FileLength: 1000);

        PdfLinearizationHints? hints = HintTableReader.Parse(HintTables(entries), HintPageTableLength, layout, out string? error);

        Assert.Equal(expected, error);
        Assert.Equal(expected is null ? entries : -1, hints?.SharedObjects.Count ?? -1);
    }

    // C8: HintObjectLocator.MaxRangeLength (16 MiB).
    [Theory]
    [InlineData(0L, true)]
    [InlineData((16L << 20) + 1, false)]
    public void A_hinted_range_longer_than_the_limit_is_not_searched(long length, bool found)
    {
        // A hinted group whose length passes 16 MiB is left to the cross-reference section: its bytes are never read for the search.
        byte[] file = "1 0 obj\nnull\nendobj\n2 0 obj\nnull\nendobj\n"u8.ToArray();
        using PdfSource source = PdfSource.FromMemory(file);
        var hints = new PdfLinearizationHints([], [new PdfSharedObjectHint(1, 2, 0, length == 0 ? file.Length : length)]);
        var locator = new HintObjectLocator(source, 0, () => hints);

        Assert.Equal(found, locator.TryLocate(2, out XrefEntry entry));
        Assert.Equal(found ? 20 : 0, entry.Offset);
    }

    // C11: HttpRangeSource.MaxExtentFetch (8 MiB).
    [Theory]
    [InlineData(3L << 20, 2L << 20)]
    [InlineData(20L << 20, 8L << 20)]
    public async Task A_miss_inside_an_object_fetches_up_to_the_next_boundary_but_never_more_than_the_extent_limit(long boundary, long fetched)
    {
        // A miss at 1 MiB with the next object boundary at 3 MiB fetches the 2 MiB up to it in one request; with the boundary at 20 MiB
        // the fetch stops 8 MiB on, so a hostile cross-reference offset cannot make one miss download the file.
        byte[] file = new byte[24 << 20];
        using var server = new RangeServer(file);
        using HttpClient client = server.CreateClient();
        var source = (HttpRangeSource)await HttpRangeSource.OpenAsync(
            client, new Uri("http://broadside.test/large.pdf"), new RangeSourceSettings(4096, 64L << 20, SynchronousFetch: true), 64L << 20, TestContext.Current.CancellationToken);
        using (source)
        {
            source.AddObjectBoundaries([1L << 20, boundary]);
            long before = server.BytesServed;

            await source.FetchMissAsync(new PdfRangeNotLoadedException(1L << 20, 16), TestContext.Current.CancellationToken);

            Assert.Equal(fetched, server.BytesServed - before);
        }
    }

    // I5: JpxTileDecoder.MaxStructures (2^21).
    [Fact]
    public void A_JPEG_2000_tile_with_more_precincts_than_the_limit_is_not_decoded()
    {
        // ITU-T T.800 B.6: a 4,096 x 4,096 tile at one level with 1 x 1 precincts at resolution 0 declares 2,048^2 = 2^22 of them.
        byte[] codestream = WithPrecincts(JpxSamples.WorkedExample, 0x00, 0x11);
        WriteBigEndian(codestream, 8, 4096);   // Xsiz
        WriteBigEndian(codestream, 12, 4096);  // Ysiz
        WriteBigEndian(codestream, 24, 4096);  // XTsiz
        WriteBigEndian(codestream, 28, 4096);  // YTsiz

        (byte[] decoded, string[] codes) = JpxTesting.Decode(codestream);

        // The tile is refused before its precincts are allocated; the image is the tile's mid-grey fill.
        Assert.Equal(4096 * 4096, decoded.Length);
        Assert.All(decoded, static sample => Assert.Equal(128, sample));
        Assert.Contains("JpxLimitExceeded", codes);
    }

    // I5: JpxCodeBlockDecoder.MaxBlockSamples (4,096 samples, 1,024 a side, Table A.18).
    [Theory]
    [InlineData(0x04, 0x04)] // 64 x 64
    [InlineData(0x08, 0x00)] // 1,024 x 4: the longest side allowed
    [InlineData(0x05, 0x05)] // 128 x 128: exponents 7 + 7 = 14 > 12
    [InlineData(0x09, 0x00)] // 2,048 x 4: a side past 1,024
    public void A_JPEG_2000_code_block_size_past_Table_A18_is_refused(byte xcb, byte ycb)
    {
        // Table A.18: code-block width and height exponents xcb, ycb each at most 10 and xcb + ycb at most 12 (so 4,096 samples).
        byte[] codestream = (byte[])JpxSamples.WorkedExample.Clone();
        codestream[64] = xcb;
        codestream[65] = ycb;
        bool valid = (xcb + 2) <= 10 && (ycb + 2) <= 10 && xcb + ycb + 4 <= 12;

        (byte[] decoded, string[] codes) = JpxTesting.Decode(codestream);

        Assert.Equal(valid, decoded.Length > 0);
        Assert.Equal(valid, codes.Length == 0);
    }

    // I7: PngReader.MaxProfileLength (16 MiB).
    [Theory]
    [InlineData(1000, true)]
    [InlineData((16 << 20) + 1, false)]
    public void A_PNG_profile_that_inflates_past_the_limit_is_ignored(int length, bool kept)
    {
        // ISO/IEC 15948 §11.3.3.3: iCCP holds a zlib-compressed profile; one that inflates past 16 MiB is dropped and the image kept.
        byte[] png = Png(Zlib(new byte[length]));

        using PngImage? image = PngReader.Read(png, 1 << 20, keepSamples: false, out string? error);

        Assert.Null(error);
        Assert.NotNull(image);
        Assert.Equal(kept ? length : -1, image.IccProfile?.Length ?? -1);
    }

    // F5: Type1ProgramReader.MaxSubrs (65,536).
    [Theory]
    [InlineData(65535, false)]
    [InlineData(65536, true)]
    public void A_Type_1_subroutine_number_past_the_limit_is_ignored_with_a_diagnostic(int number, bool ignored)
    {
        // Type 1 Font Format §10.5: Subrs is an array indexed by subroutine number; numbers past 65,535 are not stored.
        var builder = new Type1Builder();
        builder.Glyph(".notdef", "0 250 hsbw endchar");
        builder.Subrs.AddRange(Enumerable.Repeat<byte[]?>(null, number));
        builder.Subr("return");
        var context = new FontProgramContext();

        Assert.NotNull(new Type1FontProgramParser().Parse(builder.Build().Program, context));

        Assert.Equal(ignored, context.Diagnostics.Any(diagnostic => diagnostic.Code == "FontType1EntryInvalid" && diagnostic.Message.Contains($"Subrs entry {number}", StringComparison.Ordinal)));
    }

    // F5: Type1ProgramReader.MaxGlyphs (65,536).
    [Fact]
    public void Type_1_glyphs_past_the_limit_are_ignored_with_a_diagnostic()
    {
        var builder = new Type1Builder();
        builder.Glyph(".notdef", "0 250 hsbw endchar");
        byte[] charstring = Type1Builder.Charstring("0 500 hsbw endchar");
        for (int glyph = 1; glyph <= 65536; glyph++)
        {
            builder.Glyphs.Add(($"g{glyph}", charstring));
        }

        var context = new FontProgramContext();
        FontProgram program = Assert.IsAssignableFrom<FontProgram>(new Type1FontProgramParser().Parse(builder.Build().Program, context));

        Assert.Equal(65536, program.GlyphCount);
        Diagnostic diagnostic = Assert.Single(context.Diagnostics);
        Assert.Equal("FontType1EntryInvalid", diagnostic.Code);
        Assert.Contains("more than 65536 glyphs", diagnostic.Message, StringComparison.Ordinal);
    }

    // F6: TrueTypeFontProgram.MaxComponentsPerGlyph (4,096).
    [Theory]
    [InlineData(63, false)]
    [InlineData(64, true)]
    public void A_TrueType_glyph_with_more_components_than_the_limit_skips_the_rest_with_a_diagnostic(int fanOut, bool cut)
    {
        // OpenType "glyf": a composite of 63 composites of 63 squares counts 63 + 3,969 components; 64 of 64 count 4,160, past 4,096.
        TrueTypeBuilder builder = SquareFont();
        builder.Glyphs.Add(TrueTypeBuilder.Composite((0, 0, 100, 100), [.. Enumerable.Repeat((0x0002, 1, 0, 0, Array.Empty<byte>()), fanOut)]));
        builder.Glyphs.Add(TrueTypeBuilder.Composite((0, 0, 100, 100), [.. Enumerable.Repeat((0x0002, 2, 0, 0, Array.Empty<byte>()), fanOut)]));
        builder.Metrics = [.. Enumerable.Repeat(((ushort)500, (short)0), builder.Glyphs.Count)];
        var context = new FontProgramContext();
        FontProgram program = ParseTrueType(builder, context);

        _ = OutlineText.Of(program, 3);

        Assert.Equal(cut, context.Diagnostics.Any(diagnostic => diagnostic.Code == "FontGlyphInvalid" && diagnostic.Message.Contains("more than 4096 components", StringComparison.Ordinal)));
    }

    // F6: TrueTypeFontProgram.MaxAncestorDepth (256): the composite depth option is clamped to it.
    [Fact]
    public void A_composite_depth_option_past_the_ancestor_limit_is_clamped_to_255_levels()
    {
        // FontProgramContext.MaxCompositeDepth may ask for any depth; the ancestors of one glyph are kept on the stack, so at most 255.
        TrueTypeBuilder builder = SquareFont();
        for (int level = 0; level < 300; level++)
        {
            builder.Glyphs.Add(TrueTypeBuilder.Composite((0, 0, 100, 100), (0x0002, builder.Glyphs.Count - 1, 0, 0, [])));
        }

        builder.Metrics = [.. Enumerable.Repeat(((ushort)500, (short)0), builder.Glyphs.Count)];
        var context = new FontProgramContext { MaxCompositeDepth = 100_000 };
        FontProgram program = ParseTrueType(builder, context);

        Assert.Equal(Square, OutlineText.Of(program, 1 + 255));
        Assert.Empty(context.Diagnostics);
        Assert.Equal("Empty", OutlineText.Of(program, 1 + 256));
        Assert.Contains("deeper than 255 levels", Assert.Single(context.Diagnostics).Message, StringComparison.Ordinal);
    }

    // F7: CffFont.MaxFontDicts (256).
    [Theory]
    [InlineData(255, true)]
    [InlineData(256, false)]
    public void Font_dictionaries_past_the_256_FDSelect_can_reach_are_not_read(int broken, bool reported)
    {
        // Adobe Technical Note #5176 §19: FDSelect values are Card8, so a Font DICT past the 256th is unreachable and is not read; a
        // Font DICT without a Private DICT is a diagnostic only when it is one of the first 256.
        CffBuilder builder = CidCffProgramTests.TwoFontDicts(null);
        while (builder.FontDicts.Count < 300)
        {
            builder.FontDicts.Add(new CffFontDict { NominalWidthX = 500, WritePrivate = builder.FontDicts.Count != broken });
        }

        var context = new FontProgramContext();
        Assert.NotNull(new CffFontProgramParser().Parse(builder.Build(), context));

        Assert.Equal(reported, context.Diagnostics.Count > 0);
    }

    // F8: LayoutApplier.MaxNesting (6).
    [Theory]
    [InlineData(6, 2)]
    [InlineData(7, 1)]
    public void Contextual_lookups_nested_deeper_than_the_limit_do_not_apply_the_innermost_lookup(int contexts, int expected)
    {
        // OpenType "GSUB" lookup type 5: each contextual lookup applies the next; the sixth level applies the single substitution, a
        // seventh does not.
        var gsub = new GsubBuilder();
        int next = gsub.Lookup(1, 0, GsubBuilder.SingleMap(new Dictionary<int, int> { [1] = 2 }));
        for (int level = 0; level < contexts; level++)
        {
            next = gsub.Lookup(5, 0, GsubBuilder.ContextGlyphs([1], (0, next)));
        }

        PdfCanvasFont font = EmbedLayoutFont(gsub.Feature("calt", next), gsub, out PdfDocument document);
        using (document)
        {
            Assert.Equal([expected], Glyphs(font.Shape("a", TextShaping.Default)));
        }
    }

    // F8: LayoutApplier.MaxContext (64).
    [Theory]
    [InlineData(64, 2)]
    [InlineData(65, 1)]
    public void An_input_sequence_longer_than_the_context_limit_does_not_match(int length, int expected)
    {
        var gsub = new GsubBuilder();
        int single = gsub.Lookup(1, 0, GsubBuilder.SingleMap(new Dictionary<int, int> { [1] = 2 }));
        int context = gsub.Lookup(5, 0, GsubBuilder.ContextGlyphs([.. Enumerable.Repeat(1, length)], (0, single)));

        PdfCanvasFont font = EmbedLayoutFont(gsub.Feature("calt", context), gsub, out PdfDocument document);
        using (document)
        {
            int[] glyphs = Glyphs(font.Shape(new string('a', length), TextShaping.Default));

            Assert.Equal(expected, glyphs[0]);
            Assert.All(glyphs[1..], glyph => Assert.Equal(1, glyph));
        }
    }

    // F9: CffSubsetter.Budget (2^20 charstring bytes walked per glyph).
    [Theory]
    [InlineData(2, 0)]
    [InlineData(6, 7)]
    public void A_glyph_whose_subroutines_fan_out_past_the_walk_budget_keeps_every_subroutine(int levels, int kept)
    {
        // Each global subroutine calls the next ten times: two levels inline into 100 lines; six would be 10^6 calls, past 2^20 bytes,
        // so the subsetter stops walking and keeps the subroutines instead of inlining them.
        var builder = new CffBuilder { Name = "FanOut" };
        for (int level = 0; level < levels; level++)
        {
            builder.GlobalSubrs.Add(CffBuilder.T2([.. Enumerable.Repeat<object>(new object[] { level + 1 - 107, "callgsubr" }, 10).SelectMany(static pair => (object[])pair), "return"]));
        }

        builder.GlobalSubrs.Add(CffBuilder.T2(1, 0, "rlineto", "return"));
        builder.Glyphs.Add((".notdef", CffBuilder.T2("endchar")));
        builder.Glyphs.Add(("x", CffBuilder.T2(0, 0, "rmoveto", -107, "callgsubr", "endchar")));
        byte[] program = builder.Build();

        SubsetProgram subset = CffSubsetter.Subset(program, [1])!;

        Assert.Equal(levels + 1, CffFont.Read(program, new FontProgramContext())!.GlobalSubrs.Count);
        Assert.Equal(kept, CffFont.Read(subset.Program, new FontProgramContext())!.GlobalSubrs.Count);
    }

    // G4: FunctionEvaluator.MaxArity (32).
    [Theory]
    [InlineData(32, false)]
    [InlineData(33, true)]
    public void A_function_with_more_inputs_than_the_limit_is_invalid(int inputs, bool invalid)
    {
        // ISO 32000-2 §7.10.1 sets no arity limit; inputs and outputs are held on the stack, at most 32 of each.
        using PdfDocument document = PdfDocument.Create();
        string program = "{ " + string.Concat(Enumerable.Repeat("pop ", inputs - 1)) + "}";

        PdfFunction function = document.Function(FunctionTesting.Calculator(program, inputs, 1));
        _ = function.At(new float[inputs]);

        Assert.Equal(invalid, document.Diagnostics.Any());
    }

    [Theory]
    [InlineData(32, false)]
    [InlineData(33, true)]
    public void A_sampled_function_with_more_outputs_than_the_limit_is_invalid(int outputs, bool invalid)
    {
        using PdfDocument document = PdfDocument.Create();
        string range = string.Join(' ', Enumerable.Repeat("0 1", outputs));
        CosStream sampled = FunctionTesting.Stream($"<< /FunctionType 0 /Domain [0 1] /Range [{range}] /Size [2] /BitsPerSample 8 >>", new byte[2 * outputs]);

        PdfFunction function = document.Function(sampled);
        _ = function.At(0.5f);

        Assert.Equal(invalid, document.Diagnostics.Any(diagnostic => diagnostic.Message.Contains("at most 32", StringComparison.Ordinal)));
    }

    // G9: DocumentObjectWalker.MaxColorSpaceDepth (8).
    [Theory]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public void The_object_walk_stops_at_a_colour_space_nested_past_the_depth_limit(int levels, bool reached)
    {
        // §8.6.6.3: an Indexed space names its base; the walk that finds every object (images, profiles) follows bases 8 deep.
        string space = "[/ICCBased 5 0 R]";
        for (int level = 0; level < levels; level++)
        {
            space = $"[/Indexed {space} 0 <00>]";
        }

        byte[] file = ColorTesting.Page($"<< /ColorSpace << /X {space} >> >>", "/X cs 0 sc 0 0 10 10 re f", "<< /N 1 /Length 0 >>\nstream\n\nendstream");
        using PdfDocument document = PdfDocument.Open(file);

        ObjectVisit[] visits = [.. new DocumentObjectWalker(document).Walk()];

        Assert.Equal(reached, visits.Any(static visit => visit.Role == ObjectRole.IccProfile && visit.Reference is { ObjectNumber: 5 }));
    }

    [Fact]
    public void The_object_walk_ends_on_a_colour_space_that_contains_itself()
    {
        byte[] file = ColorTesting.Page("<< /ColorSpace << /X 5 0 R >> >>", "0 0 10 10 re f", "[/Indexed 5 0 R 0 <00>]");
        using PdfDocument document = PdfDocument.Open(file);

        Assert.NotEmpty(new DocumentObjectWalker(document).Walk());
    }

    // D6: StructureContext.MaxRoleSteps (32).
    [Theory]
    [InlineData(32, "P")]
    [InlineData(33, null)]
    public void A_role_map_chain_longer_than_the_step_limit_resolves_to_no_standard_type(int steps, string? expected)
    {
        // §14.7.3: a role map entry names another type, followed as a chain; T0 to T(n-1) map one to the next and the last to P. The
        // chain is followed 32 steps: T0 to T32 are listed, and P is reached only when it is the 32nd step.
        string roleMap = string.Concat(Enumerable.Range(0, steps).Select(step => step == steps - 1 ? $"/T{step} /P " : $"/T{step} /T{step + 1} "));
        using PdfDocument document = PdfDocument.Open(TaggedPdf.Build($"/K [5 0 R] /RoleMap << {roleMap}>>", "<< /S /T0 /P 4 0 R >>"));
        PdfStructureElement element = Assert.Single(document.StructureTree!.Children);

        Assert.Equal(expected, element.StandardType?.Name);
        Assert.Equal(33, element.RoleMapping.Count);
        Assert.Equal(expected is null, document.Diagnostics.Any(diagnostic => diagnostic.Code == "StructureTypeUnresolved"));
    }

    // D6: StructureContext.MaxParentTreeArray (1,000,000).
    [Theory]
    [InlineData(999_999, true)]
    [InlineData(1_000_000, false)]
    public void A_parent_tree_array_is_read_up_to_the_length_limit(int mcid, bool found)
    {
        // §14.7.5.4, Table 359: the page's parent tree entry is an array indexed by MCID; entries past the first million are not read.
        string array = "[5 0 R " + string.Concat(Enumerable.Repeat("null ", mcid - 1)) + "5 0 R]";
        using PdfDocument document = PdfDocument.Open(TaggedPdf.Build(
            "/K [5 0 R] /ParentTree << /Nums [0 6 0 R] >>", $"<< /S /P /P 4 0 R /Pg 3 0 R /K [0 {mcid}] >>", array));
        PdfStructureTreeRoot root = document.StructureTree!;

        Assert.NotNull(root.FindElement(document.Pages[0], 0));
        Assert.Equal(found, root.FindElement(document.Pages[0], mcid) is not null);
    }

    // D7: PdfOptionalContentProperties.MaxExpressionNodes (4,096); the depth (32) is OptionalContentRepairTests.
    [Theory]
    [InlineData(4095, false)]
    [InlineData(4096, true)]
    public void A_visibility_expression_with_more_nodes_than_the_limit_falls_back_to_OCGs_and_P(int operands, bool fallback)
    {
        // §8.11.2.2, Table 98: VE is an array of arrays; [/Or [/Not A] [/Not A] ...] has one node per operand and one for the Or.
        // A is OFF, so the expression is visible; the fallback (OCGs [A], AllOn) is hidden.
        string expression = "[/Or " + string.Concat(Enumerable.Repeat("[/Not 4 0 R] ", operands)) + "]";
        using PdfDocument document = PdfDocument.Open(OptionalContentPdf.Build(
            "/OCGs [4 0 R] /D << /OFF [4 0 R] >>", "<< /Type /OCG /Name (A) >>", $"<< /Type /OCMD /OCGs [4 0 R] /P /AllOn /VE {expression} >>"));
        PdfOptionalContentProperties optionalContent = document.OptionalContent!;

        Assert.Equal(!fallback, optionalContent.IsVisible(new CosReference(5, 0), optionalContent.GetDefaultStates()));
        Assert.Equal(fallback, document.Diagnostics.Any(diagnostic => diagnostic.Code == "VisibilityExpressionInvalid"));
    }

    // D7: PdfOptionalContentConfiguration.MaxOrderDepth (32).
    [Theory]
    [InlineData(31, 31, false)]
    [InlineData(32, 32, true)]
    [InlineData(40, 32, true)]
    public void Order_arrays_nested_deeper_than_the_limit_are_cut_with_a_warning(int levels, int read, bool cut)
    {
        // Table 99: an Order array may hold labelled sub-arrays, nested without limit in the file. The top array and 31 levels below
        // it are read; a label deeper than that is kept with its members cut, and the cut is reported.
        string order = string.Concat(Enumerable.Range(0, levels).Select(level => $"[(L{level}) ")) + "4 0 R" + new string(']', levels);
        using PdfDocument document = PdfDocument.Open(OptionalContentPdf.Build($"/OCGs [4 0 R] /D << /Order [{order}] >>", "<< /Type /OCG /Name (A) >>"));

        int depth = 0;
        IReadOnlyList<PdfOptionalContentOrderItem> level = document.OptionalContent!.DefaultConfiguration.Order;
        while (level.Count > 0)
        {
            PdfOptionalContentOrderItem item = Assert.Single(level);
            if (item.Label is null)
            {
                break;
            }

            Assert.Equal($"L{depth}", item.Label);
            depth++;
            level = item.Children;
        }

        Assert.Equal(read, depth);
        Assert.Equal(cut, document.Diagnostics.Any(static diagnostic => diagnostic.Code == "OptionalContentOrderInvalid"));
    }

    [Fact]
    public void An_Order_array_listed_twice_is_read_once_with_a_warning()
    {
        // Table 99: the same sub-array named twice (or a cycle) would repeat its groups; the second mention is read as empty.
        using PdfDocument document = PdfDocument.Open(OptionalContentPdf.Build(
            "/OCGs [4 0 R] /D << /Order [5 0 R 5 0 R] >>", "<< /Type /OCG /Name (A) >>", "[(Shared) 4 0 R]"));

        IReadOnlyList<PdfOptionalContentOrderItem> order = document.OptionalContent!.DefaultConfiguration.Order;

        Assert.Equal(2, order.Count);
        Assert.Single(order[0].Children);
        Assert.Empty(order[1].Children);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "OptionalContentOrderInvalid");
    }

    // D8: PdfEmbeddedTarget.MaxDepth (64).
    [Fact]
    public void An_embedded_go_to_target_chain_deeper_than_the_limit_is_refused_with_a_warning()
    {
        // §12.6.4.4, Table 205: a target dictionary's T names the next one; a chain of 100 distinct dictionaries is cut at 64.
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"));
        var root = (CosDictionary)ColorTesting.Cos("<< /S /GoToE /D (x) >>");
        CosDictionary current = root;
        var target = new CosName("T");
        for (int level = 0; level < 100; level++)
        {
            var next = (CosDictionary)ColorTesting.Cos("<< /R /C /N (a) >>");
            current[target] = next;
            current = next;
        }

        PdfEmbeddedTarget? step = ((PdfEmbeddedGoToAction)document.GetAction(root, new CosReference(1, 0))!).Target;
        int depth = 0;
        while (step is not null)
        {
            depth++;
            step = step.Target;
        }

        Assert.Equal(64, depth);
        Assert.Equal("ActionTargetCycle", Assert.Single(document.Diagnostics).Code);
    }

    // D9: XmpPacketReader.MaxCharacters (16 Mi).
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void An_XMP_packet_longer_than_the_limit_is_read_only_up_to_it(bool longValue, bool read)
    {
        // ISO 16684-1: the packet is read through its rdf:RDF element; 16 Mi characters are read, so an rdf:RDF that ends after them is
        // malformed and the packet ignored, and trailing white-space past them is never read.
        string padding = new(' ', (16 << 20) + 16);
        string value = longValue ? padding : "Broadside";
        string text =
            "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
            + $"<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:format>{value}</dc:format></rdf:Description>"
            + "</rdf:RDF></x:xmpmeta>" + (longValue ? string.Empty : padding);
        var codes = new List<string>();

        XmpPacket? packet = XmpPacketReader.Read(Encoding.UTF8.GetBytes(text), (code, _, _) => codes.Add(code.Name));

        Assert.Equal(read, packet is not null);
        Assert.Equal(read ? [] : ["XmpMalformed"], codes);
    }

    // D11: PdfPageLabelRange.MaxNumeralLength (64 characters).
    [Theory]
    [InlineData("/A", 1664, false)]   // 64 letters Z
    [InlineData("/A", 1665, true)]    // 65 letters A
    [InlineData("/R", 32999, false)]  // 32 Ms, then CMXCIX
    [InlineData("/R", 33000, true)]   // 33 Ms
    public void A_page_number_past_the_numeral_limit_is_written_in_decimal_with_a_warning(string style, int number, bool decimalLabel)
    {
        // §12.4.2, Table 161: letters repeat past Z (AA, AAA, ...) and roman numerals add an M per thousand, so a large St would make a
        // label as long as the number; past 64 letters or 32 thousands the label is the decimal number instead.
        byte[] file = new TestPdf().Build(
            $"<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /S {style} /St {number} >>] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 612 792] >>");
        using PdfDocument document = PdfDocument.Open(file);

        string label = document.PageLabels!.GetLabel(0);

        Assert.Equal(decimalLabel, label == number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(label.Length <= 64, label);
        Assert.Equal(decimalLabel ? ["PageLabelTooLong"] : [], document.Diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    // S3: CertificatePath.MaxLength (16).
    [Theory]
    [InlineData(14, true)]
    [InlineData(15, false)]
    public void A_certificate_path_longer_than_the_limit_is_incomplete(int intermediates, bool complete)
    {
        // RFC 5280 §6.1: the path from the signer to a trust anchor; with 14 intermediates it holds 16 certificates, with 15 it would
        // need 17.
        var authorities = new List<X509Certificate2> { ValidationCertificates.Authority("CN=Broadside path root") };
        try
        {
            for (int index = 0; index < intermediates; index++)
            {
                authorities.Add(ValidationCertificates.IssueAuthority(authorities[^1], $"CN=Broadside path intermediate {index}"));
            }

            using X509Certificate2 signer = ValidationCertificates.IssueRsaSigner(authorities[^1], "CN=Broadside path signer");
            var problems = new List<PdfSignatureProblem>();

            IReadOnlyList<X509Certificate2> path = CertificatePath.Build(signer, authorities[1..], [authorities[0]], DateTimeOffset.UtcNow, problems, out int anchor);

            Assert.Equal(complete ? intermediates + 2 : 16, path.Count);
            Assert.Equal(complete ? intermediates + 1 : -1, anchor);
            Assert.Equal(complete ? [] : [PdfSignatureProblemKind.ChainIncomplete], problems.Select(static problem => problem.Kind));
        }
        finally
        {
            authorities.ForEach(static certificate => certificate.Dispose());
        }
    }

    // S4: RevocationFetcher.MaxRequests (32).
    [Fact]
    public async Task One_validation_sends_no_more_revocation_requests_than_the_limit()
    {
        // RFC 5280 §4.2.1.13: each certificate names its CRL distribution points; 40 certificates with distinct points get 32 requests.
        using var handler = new CountingHandler(static _ => new byte[16]);
        using var client = new HttpClient(handler);
        var fetcher = new RevocationFetcher(client);
        using X509Certificate2 root = ValidationCertificates.EcdsaAuthority("CN=Broadside fetch root", ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256);

        for (int index = 0; index < 40; index++)
        {
            using X509Certificate2 certificate = CertificateWithCrl(root, new Uri($"http://crl{index}.broadside.test/list.crl"));
            _ = await fetcher.FetchCrlsAsync(certificate, asynchronous: true, TestContext.Current.CancellationToken);
        }

        Assert.Equal(RevocationFetcher.MaxRequests, handler.Count);
    }

    // S5: RevocationFetcher.MaxCrlLength (16 MiB).
    [Theory]
    [InlineData(16 << 20, true, true)]
    [InlineData((16 << 20) + 1, true, false)]
    [InlineData((16 << 20) + 1, false, false)]
    public async Task A_CRL_longer_than_the_limit_is_not_used(int length, bool declared, bool used)
    {
        // A response that declares more than 16 MiB is refused unread, and one without a length is read no further than the limit.
        using var handler = new CountingHandler(_ => new byte[length]) { DeclareLength = declared };
        using var client = new HttpClient(handler);
        using X509Certificate2 root = ValidationCertificates.EcdsaAuthority("CN=Broadside CRL root", ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256);
        using X509Certificate2 certificate = CertificateWithCrl(root, new Uri("http://crl.broadside.test/large.crl"));

        List<byte[]> lists = await new RevocationFetcher(client).FetchCrlsAsync(certificate, asynchronous: true, TestContext.Current.CancellationToken);

        Assert.Equal(used ? 1 : 0, lists.Count);
    }

    // S5: RevocationFetcher.MaxOcspLength (1 MiB).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_OCSP_response_longer_than_the_limit_is_not_used(bool asynchronous)
    {
        // RFC 6960: a response past 1 MiB is not decoded; the fetch yields nothing, as for a responder that does not answer.
        using var handler = new CountingHandler(static _ => new byte[(1 << 20) + 1]);
        using var client = new HttpClient(handler);
        using X509Certificate2 root = ValidationCertificates.Authority("CN=Broadside OCSP root");
        using X509Certificate2 certificate = ValidationCertificates.IssueRsaSigner(root, "CN=Broadside OCSP signer", revocationAddresses: true);

        byte[]? response = await new RevocationFetcher(client).FetchOcspAsync(certificate, root, asynchronous, TestContext.Current.CancellationToken);

        Assert.Null(response);
        Assert.Equal(1, handler.Count);
    }

    // S6: PdfTimestampClient.MaximumResponseLength (1 MiB).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_time_stamp_response_longer_than_the_limit_fails_the_time_stamp(bool declared)
    {
        // RFC 3161 §3.4: the authority's TimeStampResp; one past 1 MiB is refused before it is decoded, with or without a length.
        using var handler = new CountingHandler(static _ => new byte[(1 << 20) + 1]) { DeclareLength = declared, ContentType = "application/timestamp-reply" };
        using var http = new HttpClient(handler);
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("empty-page.pdf"));
        using var output = new MemoryStream();

        PdfTimestampException exception = Assert.Throws<PdfTimestampException>(() => document.Timestamp(output, new PdfTimestampClient(http, new Uri("http://tsa.broadside.test/"))));

        Assert.Contains("longer than 1048576 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    // S8: SystemFontResolver.MaxFileLength (256 MiB).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_system_font_file_longer_than_the_limit_is_not_loaded(bool large)
    {
        // The face is found by reading the file's tables in place, but a file past 256 MiB is never read whole into memory. The file is
        // extended with SetLength, which file systems store sparsely, so the test writes a few kilobytes.
        string directory = Directory.CreateTempSubdirectory("xray-pdf-large-font-").FullName;
        try
        {
            string path = Path.Combine(directory, "large.ttf");
            File.WriteAllBytes(path, SystemFontBuilder.Font("BroadsideLarge", "Broadside Large"));
            if (large)
            {
                using FileStream stream = File.OpenWrite(path);
                stream.SetLength((256L << 20) + 1);
            }

            FontResolution? resolution = new SystemFontResolver([directory]).ResolveFont(new FontQuery("BroadsideLarge"));

            Assert.Equal(large ? null : "BroadsideLarge", resolution?.Name);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // S9: FontFaceScanner.MaxFaces (256).
    [Fact]
    public void A_font_collection_with_more_faces_than_the_limit_is_scanned_up_to_it()
    {
        // OpenType "ttcf" header: numFonts, then an offset per face; a collection that claims 1,000 faces of one font yields 256.
        byte[] font = SystemFontBuilder.Font("BroadsideFace", "Broadside Face");
        const int count = 1000;
        int start = 12 + (4 * count);
        byte[] collection = new byte[start + font.Length];
        "ttcf"u8.CopyTo(collection);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(8), count);
        for (int index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(12 + (4 * index)), (uint)start);
        }

        font.CopyTo(collection, start);

        // A collection's table offsets count from the start of the file (OpenType "Font Collections").
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int table = 0; table < tables; table++)
        {
            Span<byte> offset = collection.AsSpan(start + 12 + (16 * table) + 8, 4);
            BinaryPrimitives.WriteUInt32BigEndian(offset, BinaryPrimitives.ReadUInt32BigEndian(offset) + (uint)start);
        }

        List<SystemFontFace> faces = FontFaceScanner.Scan(new MemoryFontFileReader(collection), "collection.ttc");

        Assert.Equal(256, faces.Count);
        Assert.Equal(255, faces[^1].FaceIndex);
    }

    // S9: SystemFontIndexFile limits: 1,024 directories, 100,000 files, 256 faces a file, 64 MiB.
    [Theory]
    [InlineData(1024, 1, 1, true)]
    [InlineData(1025, 1, 1, false)]
    [InlineData(1, 100_000, 1, true)]
    [InlineData(1, 100_001, 1, false)]
    [InlineData(1, 1, 256, true)]
    [InlineData(1, 1, 257, false)]
    public void An_index_file_with_counts_past_the_limits_is_ignored(int directories, int files, int faces, bool read)
    {
        // The index kept between processes is untrusted input too: a store the writer made with a count past a limit reads as no index
        // (it is then rebuilt from the directories), and no table is sized from the count.
        string[] covered = [.. Enumerable.Range(0, directories).Select(static index => $"/fonts/{index}")];
        SystemFontFace face = new("/fonts/0/a.ttf", 0, "Face", "Family", null, null, 400, 5, false, false, false, false);
        IEnumerable<(FontFileEntry, SystemFontFace[])> entries = Enumerable.Range(0, files).Select(index =>
            (new FontFileEntry($"/fonts/0/{index}.ttf", "face", 10, 0), Enumerable.Repeat(face, faces).ToArray()));
        using var data = new MemoryStream();
        SystemFontIndexFile.Write(data, covered, entries);

        Dictionary<string, StoredFontFile>? stored = SystemFontIndexFile.Read(data.ToArray(), covered);

        Assert.Equal(read ? files : -1, stored?.Count ?? -1);
        Assert.Equal(read ? faces : -1, stored?.Values.First().Faces.Length ?? -1);
    }

    [Fact]
    public void An_index_file_larger_than_64_MiB_is_ignored_unread()
    {
        byte[] data = new byte[(64 << 20) + 1];
        "BSFI"u8.CopyTo(data);

        Assert.Null(SystemFontIndexFile.Read(data, []));
    }

    private const string Square = "M 0,0 L 0,100 L 100,100 L 100,0 Z";

    /// <summary>The page offset hint table header's length (Table F.3): 32-bit items 1, 2, 4, 6 and 8, 16-bit items 3, 5, 7, 9 to 13.</summary>
    private const int HintPageTableLength = (5 * 4) + (8 * 2);

    /// <summary>
    /// A page offset hint table (Table F.3) for one page of one object and 10 bytes, every per-page item 0 bits wide, then a shared
    /// object hint table (Table F.5) of <paramref name="sharedEntries"/> groups of one object and 100 bytes each, every item 0 bits wide.
    /// </summary>
    private static byte[] HintTables(int sharedEntries)
    {
        var bytes = new List<byte>();
        Add32(bytes, 1);
        Add32(bytes, 0);
        bytes.AddRange([0, 0]);
        Add32(bytes, 10);
        bytes.AddRange([0, 0]);
        Add32(bytes, 0);
        bytes.AddRange([0, 0]);
        Add32(bytes, 0);
        bytes.AddRange([0, 0, 0, 0, 0, 0, 0, 0, 0, 4]);

        Add32(bytes, 1); // 1: first shared object number
        Add32(bytes, 0); // 2: its location
        Add32(bytes, 0); // 3: entries for the first page
        Add32(bytes, sharedEntries); // 4: total entries
        bytes.AddRange([0, 0]); // 5: bits for the object count
        Add32(bytes, 100); // 6: least group length
        bytes.AddRange([0, 0]); // 7: bits for the length difference
        bytes.AddRange(new byte[16]); // the one-bit signature flag column (Table F.6 item 2), zero for each group
        return [.. bytes];

        static void Add32(List<byte> bytes, long value) =>
            bytes.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
    }

    /// <summary>The codestream with COD's Scod precinct flag set and a precinct size byte per resolution level (T.800 A.6.1).</summary>
    private static byte[] WithPrecincts(byte[] codestream, params byte[] sizes)
    {
        const int cod = 54;
        byte[] result = [.. codestream[..(cod + 14)], .. sizes, .. codestream[(cod + 14)..]];
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(cod + 2), (ushort)(12 + sizes.Length));
        result[cod + 4] |= 0x01;
        return result;
    }

    private static void WriteBigEndian(byte[] data, int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);

    private static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>A 1 x 1 8-bit gray PNG with an iCCP chunk holding <paramref name="profile"/> (already compressed).</summary>
    private static byte[] Png(byte[] profile)
    {
        var png = new List<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0]);
        Chunk("iCCP", [.. "icc"u8, 0, 0, .. profile]);
        Chunk("IDAT", Zlib([0, 128]));
        Chunk("IEND", []);
        return [.. png];

        void Chunk(string type, byte[] data)
        {
            byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. data];
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            png.AddRange(number.ToArray());
            png.AddRange(typed);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typed));
            png.AddRange(number.ToArray());
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    private static TrueTypeBuilder SquareFont() => new() { Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(0, 0, 100, 100) } };

    private static FontProgram ParseTrueType(TrueTypeBuilder builder, FontProgramContext context) =>
        Assert.IsAssignableFrom<FontProgram>(new TrueTypeFontProgramParser().Parse(builder.Build(), context));

    /// <summary>Embeds a font whose glyph 1 is "a" and glyph 2 is another rectangle, with <paramref name="gsub"/> under one feature.</summary>
    private static PdfCanvasFont EmbedLayoutFont(int feature, GsubBuilder gsub, out PdfDocument document)
    {
        var builder = new TrueTypeBuilder
        {
            Name = "BroadsideLimits",
            Cmap = TrueTypeBuilder.CmapTable((3, 10, TrueTypeBuilder.Format12(12, (0x61, 0x61, 1)))),
            Metrics = [(500, 0), (501, 0), (502, 0)],
        };
        builder.Glyphs.AddRange([TrueTypeBuilder.Rectangle(0, 0, 10, 10), TrueTypeBuilder.Rectangle(0, 0, 20, 20), TrueTypeBuilder.Rectangle(0, 0, 30, 30)]);
        builder.Overrides["GSUB"] = gsub.Script("DFLT", [feature]).Script("latn", [feature]).Build();
        document = PdfDocument.Create();
        return document.EmbedTrueTypeFont(builder.Build());
    }

    private static int[] Glyphs(ShapedText shaped) => [.. shaped.Glyphs.ToArray().Select(static glyph => glyph.Code)];

    private static X509Certificate2 CertificateWithCrl(X509Certificate2 issuer, Uri crl)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=Broadside CRL {crl.Host}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([crl.AbsoluteUri]));
        byte[] serial = RandomNumberGenerator.GetBytes(8);
        serial[0] &= 0x7F;
        return request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(1), serial);
    }

    /// <summary>A server that answers every request with the bytes <paramref name="body"/> makes, counting the requests.</summary>
    private sealed class CountingHandler(Func<HttpRequestMessage, byte[]> body) : HttpMessageHandler
    {
        private int _count;

        public int Count => _count;

        public bool DeclareLength { get; init; } = true;

        public string ContentType { get; init; } = "application/octet-stream";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            byte[] data = body(request);
            HttpContent content = DeclareLength ? new ByteArrayContent(data) : new StreamContent(new UnseekableStream(data));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(ContentType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    /// <summary>A stream over bytes that cannot seek, so its content has no length.</summary>
    private sealed class UnseekableStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();
    }
}
