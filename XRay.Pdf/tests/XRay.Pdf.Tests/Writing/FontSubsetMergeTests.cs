using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// A full save that merges font subsets (<see cref="PdfSaveOptions.MergeFontSubsets"/>, issue 731 upstream): Type 0 fonts over subsets of
/// one TrueType program are written as one font whose program holds every glyph they show, and fonts that cannot merge are left alone
/// with a diagnostic. ISO 32000-2 §9.9.2, §9.7.4 and §9.10.3.
/// </summary>
public sealed class FontSubsetMergeTests
{
    private static readonly CosName Resources = new("Resources");
    private static readonly CosName Font = new("Font");

    [Fact]
    public void Subsets_from_merged_documents_become_one_font_that_draws_and_extracts_every_page_as_before()
    {
        byte[] program = Program();
        using PdfDocument first = PdfDocument.Open(Show(program, "ABC"));
        using PdfDocument second = PdfDocument.Open(Show(program, "CDE"));
        using PdfDocument combined = PdfDocument.Merge(first, second);

        byte[] plain = Save(combined, new PdfSaveOptions());
        byte[] merged = Save(combined, Merging());

        Assert.True(merged.Length < plain.Length, $"Merged {merged.Length} bytes, not merged {plain.Length}.");
        AssertQpdfCheck(merged);
        using PdfDocument reopened = PdfDocument.Open(merged);
        Assert.Equal(FontReference(reopened, 0), FontReference(reopened, 1));
        Assert.Equal("ABC", reopened.Pages[0].ExtractText().Text);
        Assert.Equal("CDE", reopened.Pages[1].ExtractText().Text);

        // Every glyph either page shows draws its original outline from the merged program; a CID is the original glyph id.
        FontProgram original = new TrueTypeFontProgramParser().Parse(program, new FontProgramContext())!;
        PdfCidFont descendant = Assert.IsType<PdfType0Font>(reopened.Pages[1].ExtractText().Glyphs[0].Font).DescendantFont!;
        foreach (int cid in (int[])[1, 2, 3, 4, 5])
        {
            Assert.Equal(Outline(original, cid), Outline(descendant.Program!, descendant.GetGlyphId(cid)));
        }

        // Every glyph advances as before: the merged W array gives each CID the width its own font gave it.
        for (int index = 0; index < 2; index++)
        {
            Assert.Equal(Geometry(combined, index), Geometry(reopened, index));
        }

        // .notdef, A to E and the component C is built from.
        Assert.Equal(7, descendant.Program!.GlyphCount);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Diagnostic diagnostic = Assert.Single(combined.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetsMerged.Name);
        Assert.Contains("2 font subset(s) into 1 font(s)", diagnostic.Message, StringComparison.Ordinal);

        // The document itself is unchanged: each page keeps its own font.
        Assert.NotEqual(FontReference(combined, 0), FontReference(combined, 1));
    }

    [Theory]
    [InlineData(PdfCrossReferenceLayout.Table, PdfObjectNumbering.Automatic, false, false)]
    [InlineData(PdfCrossReferenceLayout.StreamWithObjectStreams, PdfObjectNumbering.Automatic, false, true)]
    [InlineData(PdfCrossReferenceLayout.Table, PdfObjectNumbering.Compact, false, false)]
    [InlineData(PdfCrossReferenceLayout.Table, PdfObjectNumbering.Automatic, true, true)]
    public void Three_subsets_merge_in_every_layout_and_with_duplicate_merging(PdfCrossReferenceLayout layout, PdfObjectNumbering numbering, bool linearize, bool duplicates)
    {
        byte[] program = Program();
        using PdfDocument first = PdfDocument.Open(Show(program, "AB"));
        using PdfDocument second = PdfDocument.Open(Show(program, "DE"));
        using PdfDocument third = PdfDocument.Open(Show(program, "EA"));
        using PdfDocument combined = PdfDocument.Merge(first, second, third);
        PdfSaveOptions Options() => new PdfSaveOptions().WithCrossReferenceLayout(layout).WithObjectNumbering(numbering).WithLinearize(linearize).WithMergeDuplicateObjects(duplicates);

        byte[] plain = Save(combined, Options());
        byte[] merged = Save(combined, Options().WithMergeFontSubsets(true));

        Assert.True(merged.Length < plain.Length, $"Merged {merged.Length} bytes, not merged {plain.Length}.");
        AssertQpdfCheck(merged);
        using PdfDocument reopened = PdfDocument.Open(merged);
        Assert.Single(Enumerable.Range(0, 3).Select(index => FontReference(reopened, index)).Distinct());
        Assert.Equal(["AB", "DE", "EA"], reopened.Pages.Select(page => page.ExtractText().Text));
        Assert.Empty(reopened.Diagnostics);
        if (linearize)
        {
            (int exitCode, string output) = ExternalTool.Run("qpdf", merged, "--check-linearization");
            Assert.True(exitCode == 0, output);
        }
    }

    [Fact]
    public void Subsets_with_an_Identity_map_merge_into_a_program_whose_glyph_ids_are_the_CIDs()
    {
        // Two sparse subsets that keep the original glyph ids, blank where a glyph was left out: A and C (with C's components B
        // and glyph 6), then C and E.
        byte[] program = Program();
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddType0(document, "AAAAAA+BroadsideTest", Program(blank: [4, 5]), map: null, [1, 3], "AC");
        CosReference right = AddType0(document, "BBBBBB+BroadsideTest", Program(blank: [1, 4]), map: null, [3, 5], "CE");
        ShowCids(document, 0, left, [1, 3]);
        ShowCids(document, 1, right, [3, 5]);

        byte[] merged = Save(document, Merging());

        using PdfDocument reopened = PdfDocument.Open(merged);
        Assert.Equal(left, FontReference(reopened, 0));
        Assert.Equal(left, FontReference(reopened, 1));
        Assert.Equal("AC", reopened.Pages[0].ExtractText().Text);
        Assert.Equal("CE", reopened.Pages[1].ExtractText().Text);
        PdfCidFont descendant = Assert.IsType<PdfType0Font>(reopened.Pages[1].ExtractText().Glyphs[0].Font).DescendantFont!;
        var cidFont = descendant.Dictionary;
        Assert.Equal(new CosName("Identity"), cidFont[new CosName("CIDToGIDMap")]);
        FontProgram original = new TrueTypeFontProgramParser().Parse(program, new FontProgramContext())!;
        foreach (int cid in (int[])[1, 3, 5])
        {
            Assert.Equal(cid, descendant.GetGlyphId(cid));
            Assert.Equal(Outline(original, cid), Outline(descendant.Program!, cid));
        }

        AssertQpdfCheck(merged);
    }

    [Fact]
    public void A_blank_CID_no_font_shows_keeps_the_text_its_program_cmap_gives_it()
    {
        // 1.1.0-rc.1 fuzz run 48654281359 (font-subset-merge): CID 4 is blank in both subsets and neither W nor ToUnicode lists it,
        // so neither shows it, but extraction reads "D" for it through the program's own cmap. The merged program has no cmap, so
        // the merged ToUnicode CMap must carry that text.
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddType0(document, "AAAAAA+BroadsideTest", Program(blank: [4, 5]), map: null, [1, 3], "AC");
        CosReference right = AddType0(document, "BBBBBB+BroadsideTest", Program(blank: [1, 4]), map: null, [3, 5], "CE");
        ShowCids(document, 0, left, [1, 3, 4]);
        ShowCids(document, 1, right, [3, 5, 4]);
        Assert.Equal("ACD", document.Pages[0].ExtractText().Text);

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(left, FontReference(reopened, 1));
        Assert.Equal("ACD", reopened.Pages[0].ExtractText().Text);
        Assert.Equal("CED", reopened.Pages[1].ExtractText().Text);
    }

    [Fact]
    public void An_invalid_one_byte_code_shows_CID_0_and_the_merge_keeps_every_valid_code_and_advance()
    {
        // Issue 1014 upstream (font-subset-merge fuzz finding): the odd last byte of a string shown in an Identity-H font is a code in no
        // codespace range, so it shows CID 0 (§9.7.6.3), which no font shows. Its value (1) is not CID 1: the merge keeps the glyph,
        // width and text of every CID a font shows, and each valid code here extracts and advances as before. Text extraction reads
        // the invalid code's value in the merged ToUnicode CMap under another code length, so its text may change (known limitation).
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddType0(document, "AAAAAA+BroadsideTest", Program(blank: [4, 5]), map: null, [1, 3], "AC");
        CosReference right = AddType0(document, "BBBBBB+BroadsideTest", Program(blank: [1, 4]), map: null, [3, 5], "CE");
        ShowCids(document, 0, left, [1, 3]);
        CosReference content = document.AddObject(new CosStream(new CosDictionary(), "BT /F1 20 Tf 72 700 Td <0003000501> Tj ET"u8.ToArray()));
        ShowCids(document, 1, right, [3, 5]);
        document.Pages[1].Dictionary[new CosName("Contents")] = content;
        XRay.Pdf.Text.TextPage before = document.Pages[1].ExtractText();
        Assert.Equal(1u, before.Glyphs[2].CharacterCode);
        Assert.Equal(1, before.Glyphs[2].CodeLength);

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(left, FontReference(reopened, 1));
        XRay.Pdf.Text.TextPage after = reopened.Pages[1].ExtractText();
        Assert.Equal(before.Glyphs.Count, after.Glyphs.Count);
        Assert.Equal("CE", after.Text[..(after.Glyphs[1].TextStart + after.Glyphs[1].TextLength)]);
        Assert.Equal(Geometry(document, 1), Geometry(reopened, 1));
        Assert.Equal("AC", reopened.Pages[0].ExtractText().Text);
    }

    [Fact]
    public void A_subset_whose_glyph_for_a_shared_CID_differs_is_left_alone_with_a_diagnostic()
    {
        using PdfDocument first = PdfDocument.Open(Show(Program(), "AC"));
        using PdfDocument second = PdfDocument.Open(Show(Program(differentC: true), "CE"));
        using PdfDocument combined = PdfDocument.Merge(first, second);

        using PdfDocument reopened = PdfDocument.Open(Save(combined, Merging()));

        Assert.NotEqual(FontReference(reopened, 0), FontReference(reopened, 1));
        Diagnostic diagnostic = Assert.Single(combined.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains("CID 3 has another outline", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(combined.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetsMerged.Name);
    }

    [Fact]
    public void A_subset_whose_width_for_a_shared_CID_differs_is_left_alone()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddType0(document, "AAAAAA+BroadsideTest", Program(blank: [4, 5]), map: null, [1, 3], "AC");
        CosReference right = AddType0(document, "BBBBBB+BroadsideTest", Program(blank: [1, 4]), map: null, [3, 5], "CE", width: 640);
        ShowCids(document, 0, left, [1, 3]);
        ShowCids(document, 1, right, [3, 5]);

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(right, FontReference(reopened, 1));
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains("CID 3 has the width 640", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_subset_whose_W_array_the_font_view_ignores_merges_only_with_the_widths_it_advances_by()
    {
        // 1.1.0-rc.1 fuzz run 48928970216 (font-subset-merge): a W group that starts with a real (3.0) is malformed, so the font
        // view ignores the array and every CID advances by DW (§9.7.4.3). The merge read the group as CID 3 of width 700, matched
        // the other subset and gave CID 3 the width 700 the merged font then advanced by.
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddType0(document, "AAAAAA+BroadsideTest", Program(blank: [4, 5]), map: null, [1, 3], "AC");
        CosReference right = AddType0(document, "BBBBBB+BroadsideTest", Program(blank: [1, 4]), map: null, [3, 5], "CE");
        var descendant = (CosDictionary)document.Resolve(((CosArray)((CosDictionary)document.Resolve(right))[new CosName("DescendantFonts")])[0]);
        descendant[new CosName("W")] = new CosArray([new CosReal(3), new CosArray([new CosInteger(700)])]);
        ShowCids(document, 0, left, [1, 3]);
        ShowCids(document, 1, right, [3, 5]);
        double before = document.Pages[1].ExtractText().Glyphs[0].Advance.X;

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(20, before, 6);
        Assert.Equal(before, reopened.Pages[1].ExtractText().Glyphs[0].Advance.X, 6);
        Assert.Equal(right, FontReference(reopened, 1));
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains("CID 3 has the width 1000, not 700", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_subset_whose_text_for_a_shared_CID_differs_is_left_alone()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddType0(document, "AAAAAA+BroadsideTest", Program(blank: [4, 5]), map: null, [1, 3], "AC");
        CosReference right = AddType0(document, "BBBBBB+BroadsideTest", Program(blank: [1, 4]), map: null, [3, 5], "XE");
        ShowCids(document, 0, left, [1, 3]);
        ShowCids(document, 1, right, [3, 5]);

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(right, FontReference(reopened, 1));
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains("CID 3 maps to other text", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Fonts_without_a_program_and_Type_3_fonts_that_share_a_name_are_left_alone_naming_why()
    {
        using PdfDocument document = PdfDocument.Create();
        CosReference simple = document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = Font,
            [new CosName("Subtype")] = new CosName("TrueType"),
            [new CosName("BaseFont")] = new CosName("AAAAAA+Shared"),
        });
        CosReference type3 = document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = Font,
            [new CosName("Subtype")] = new CosName("Type3"),
            [new CosName("BaseFont")] = new CosName("BBBBBB+Shared"),
        });
        document.Pages[0].Dictionary[Resources] = new CosDictionary { [Font] = new CosDictionary { [new CosName("F1")] = simple, [new CosName("F2")] = type3 } };

        _ = Save(document, Merging());

        Diagnostic[] refusals = [.. document.Diagnostics.Where(item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name)];
        Assert.Equal(2, refusals.Length);
        Assert.Contains("it has no font descriptor", refusals[0].Message, StringComparison.Ordinal);
        Assert.Contains("Type 3 font", refusals[1].Message, StringComparison.Ordinal);
        Assert.All(refusals, refusal => Assert.Equal(DiagnosticSeverity.Information, refusal.Severity));
    }

    [Fact]
    public void Nothing_merges_without_the_option_and_an_incremental_save_refuses_it()
    {
        byte[] program = Program();
        using PdfDocument first = PdfDocument.Open(Show(program, "AB"));
        using PdfDocument second = PdfDocument.Open(Show(program, "DE"));
        using PdfDocument combined = PdfDocument.Merge(first, second);

        using (PdfDocument reopened = PdfDocument.Open(Save(combined, new PdfSaveOptions())))
        {
            Assert.NotEqual(FontReference(reopened, 0), FontReference(reopened, 1));
        }

        Assert.DoesNotContain(combined.Diagnostics, item => item.Code.StartsWith("FontSubset", StringComparison.Ordinal));
        using PdfDocument opened = PdfDocument.Open(Save(combined, new PdfSaveOptions()));
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => opened.Save(output, Merging().WithIncrementalUpdate(true)));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void The_duplicate_font_subsets_corpus_file_merges_to_one_font_and_shrinks()
    {
        byte[] original = Corpus.Bytes("duplicate-font-subsets.pdf");
        using PdfDocument document = PdfDocument.Open(original);
        string[] texts = [.. document.Pages.Select(page => page.ExtractText().Text)];

        byte[] merged = Save(document, Merging().WithUpdateModificationDate(false));

        Assert.True(merged.Length < original.Length, $"Merged {merged.Length} bytes, the corpus file {original.Length}.");
        AssertQpdfCheck(merged);
        using PdfDocument reopened = PdfDocument.Open(merged);
        Assert.Single(Enumerable.Range(0, reopened.Pages.Count).Select(index => FontReference(reopened, index)).Distinct());
        Assert.Equal(texts, reopened.Pages.Select(page => page.ExtractText().Text));
        Assert.Empty(reopened.Diagnostics);
    }

    [Theory]
    [InlineData(SimpleKind.TrueType)]
    [InlineData(SimpleKind.Type1C)]
    [InlineData(SimpleKind.Type1)]
    public void Simple_font_subsets_merge_into_one_font_that_draws_advances_and_extracts_every_page_as_before(SimpleKind kind)
    {
        // Two subsets that keep the glyph ids, blank where a glyph was left out: A, B and C (C built from B and glyph 6), then C and E.
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddSimple(document, "AAAAAA+BroadsideTest", kind, Program(blank: [4, 5]));
        CosReference right = AddSimple(document, "BBBBBB+BroadsideTest", kind, Program(blank: [1, 4]));
        ShowText(document, 0, left, "ABC");
        ShowText(document, 1, right, "CE");
        string[] drawn = [Drawn(document, 0), Drawn(document, 1)];
        string[] geometry = [Geometry(document, 0), Geometry(document, 1)];

        byte[] merged = Save(document, Merging());

        AssertQpdfCheck(merged);
        using PdfDocument reopened = PdfDocument.Open(merged);
        Assert.Equal(left, FontReference(reopened, 0));
        Assert.Equal(left, FontReference(reopened, 1));
        Assert.Equal("ABC", reopened.Pages[0].ExtractText().Text);
        Assert.Equal("CE", reopened.Pages[1].ExtractText().Text);
        Assert.Equal(drawn, (string[])[Drawn(reopened, 0), Drawn(reopened, 1)]);
        Assert.Equal(geometry, (string[])[Geometry(reopened, 0), Geometry(reopened, 1)]);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetsMerged.Name);
        Assert.Contains("2 font subset(s) into 1 font(s)", diagnostic.Message, StringComparison.Ordinal);

        PdfSimpleFont font = Assert.IsAssignableFrom<PdfSimpleFont>(reopened.Pages[1].ExtractText().Glyphs[0].Font);
        CosDictionary descriptor = (CosDictionary)reopened.Resolve(font.Dictionary[new CosName("FontDescriptor")]);
        if (kind == SimpleKind.TrueType)
        {
            // Symbolic, with no encoding: the merged program's (3, 0) and (1, 0) subtables select each code's glyph.
            Assert.False(font.Dictionary.ContainsKey(new CosName("Encoding")));
            Assert.Equal(4, ((CosInteger)descriptor[new CosName("Flags")]).Value & 36);
        }
        else
        {
            // A Type1C program whose glyphs the Differences name: .notdef and A to E (D, blank in both, as a blank).
            var program = (CosStream)reopened.Resolve(descriptor[new CosName("FontFile3")]);
            Assert.Equal(new CosName("Type1C"), program.Dictionary[new CosName("Subtype")]);
            Assert.False(descriptor.ContainsKey(new CosName("FontFile")));
            Assert.Equal(6, font.Program!.GlyphCount);
        }

        // The document itself is unchanged: each page keeps its own font.
        Assert.NotEqual(FontReference(document, 0), FontReference(document, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CFF_CID_font_subsets_from_merged_documents_become_one_font_that_draws_and_extracts_every_page_as_before(bool cidKeyed)
    {
        // The OpenType wrapper takes the TrueType program's OS/2 table: version 4, installable (fsType 0), the rest zero.
        byte[] os2 = new byte[96];
        os2[1] = 4;
        byte[] program = CffTestFonts.OpenType(Program(os2: os2), cidKeyed);
        using PdfDocument first = PdfDocument.Open(ShowEmbedded(program, "ABC"));
        using PdfDocument second = PdfDocument.Open(ShowEmbedded(program, "CDE"));
        using PdfDocument combined = PdfDocument.Merge(first, second);
        PdfCidFont source = Assert.IsType<PdfType0Font>(combined.Pages[0].ExtractText().Glyphs[0].Font).DescendantFont!;
        Assert.Equal(new CosName("CIDFontType0"), source.Dictionary[new CosName("Subtype")]);
        string[] drawn = [Drawn(combined, 0), Drawn(combined, 1)];

        byte[] plain = Save(combined, new PdfSaveOptions());
        byte[] merged = Save(combined, Merging());

        Assert.True(merged.Length < plain.Length, $"Merged {merged.Length} bytes, not merged {plain.Length}.");
        AssertQpdfCheck(merged);
        using PdfDocument reopened = PdfDocument.Open(merged);
        Assert.Equal(FontReference(reopened, 0), FontReference(reopened, 1));
        Assert.Equal("ABC", reopened.Pages[0].ExtractText().Text);
        Assert.Equal("CDE", reopened.Pages[1].ExtractText().Text);
        Assert.Equal(drawn, (string[])[Drawn(reopened, 0), Drawn(reopened, 1)]);
        for (int index = 0; index < 2; index++)
        {
            Assert.Equal(Geometry(combined, index), Geometry(reopened, index));
        }

        PdfCidFont descendant = Assert.IsType<PdfType0Font>(reopened.Pages[1].ExtractText().Glyphs[0].Font).DescendantFont!;
        var descriptor = (CosDictionary)reopened.Resolve(descendant.Dictionary[new CosName("FontDescriptor")]);
        var stream = (CosStream)reopened.Resolve(descriptor[new CosName("FontFile3")]);
        Assert.Equal(new CosName("CIDFontType0C"), stream.Dictionary[new CosName("Subtype")]);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.Single(combined.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetsMerged.Name);
    }

    [Fact]
    public void Simple_subsets_whose_codes_collide_stay_separate_with_a_diagnostic()
    {
        // The second font's encoding gives code 65 the glyph C: the codes cannot be told apart without rewriting content streams.
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddSimple(document, "AAAAAA+BroadsideTest", SimpleKind.TrueType, Program());
        var encoding = new CosDictionary
        {
            [new CosName("BaseEncoding")] = new CosName("WinAnsiEncoding"),
            [new CosName("Differences")] = new CosArray([new CosInteger(65), new CosName("C")]),
        };
        CosReference right = AddSimple(document, "BBBBBB+BroadsideTest", SimpleKind.TrueType, Program(), encoding);
        ShowText(document, 0, left, "AC");
        ShowText(document, 1, right, "A");

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(right, FontReference(reopened, 1));
        Assert.Equal("C", reopened.Pages[1].ExtractText().Text);
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains("code 65 maps to other text", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetsMerged.Name);
    }

    [Theory]
    [InlineData(SimpleKind.TrueType, "code 67 has another outline")]
    [InlineData(SimpleKind.Type1C, "its glyph /C has another outline")]
    public void Simple_subsets_whose_glyph_for_a_shared_code_differs_stay_separate(SimpleKind kind, string reason)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddSimple(document, "AAAAAA+BroadsideTest", kind, Program());
        CosReference right = AddSimple(document, "BBBBBB+BroadsideTest", kind, Program(differentC: true));
        ShowText(document, 0, left, "AC");
        ShowText(document, 1, right, "CE");

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(right, FontReference(reopened, 1));
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(800, false)]
    [InlineData(0, true)]
    public void A_blank_code_gives_way_to_a_glyph_only_when_it_has_no_width_of_its_own(int blankWidth, bool merges)
    {
        // Fuzz finding (1.1.0-rc.1, font-subset-merge): the first font draws A as a blank 800 wide, which a page shows; it gave way
        // to the second font's A, 500 wide, and the text after it moved. A blank of width 0 is a code a subset left out.
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddSimple(document, "AAAAAA+BroadsideTest", SimpleKind.TrueType, Program(blank: [1]), widths: [blankWidth, 510, 520, 530, 540]);
        CosReference right = AddSimple(document, "BBBBBB+BroadsideTest", SimpleKind.TrueType, Program());
        ShowText(document, 0, left, "AB");
        ShowText(document, 1, right, "AB");
        string[] geometry = [Geometry(document, 0), Geometry(document, 1)];

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(merges ? left : right, FontReference(reopened, 1));
        if (merges)
        {
            Assert.Equal(geometry[1], Geometry(reopened, 1));
        }
        else
        {
            Assert.Equal(geometry, (string[])[Geometry(reopened, 0), Geometry(reopened, 1)]);
            Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
            Assert.Contains("code 65 has the width", diagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_TrueType_and_a_Type_1_subset_of_one_name_stay_separate()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(document.Pages[0].MediaBox);
        CosReference left = AddSimple(document, "AAAAAA+BroadsideTest", SimpleKind.TrueType, Program());
        CosReference right = AddSimple(document, "BBBBBB+BroadsideTest", SimpleKind.Type1C, Program());
        ShowText(document, 0, left, "AC");
        ShowText(document, 1, right, "CE");

        using PdfDocument reopened = PdfDocument.Open(Save(document, Merging()));

        Assert.Equal(right, FontReference(reopened, 1));
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.Contains("it is a Type 1 font and the others are TrueType fonts", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_duplicate_simple_font_subsets_corpus_file_merges_each_kind_to_one_font_and_shrinks()
    {
        byte[] original = Corpus.Bytes("duplicate-simple-font-subsets.pdf");
        using PdfDocument document = PdfDocument.Open(original);
        string[] texts = [.. document.Pages.Select(page => page.ExtractText().Text)];
        string[] drawn = [Drawn(document, 0), Drawn(document, 1)];
        string[] geometry = [Geometry(document, 0), Geometry(document, 1)];

        byte[] merged = Save(document, Merging().WithUpdateModificationDate(false));

        Assert.True(merged.Length < original.Length, $"Merged {merged.Length} bytes, the corpus file {original.Length}.");
        AssertQpdfCheck(merged);
        using PdfDocument reopened = PdfDocument.Open(merged);
        for (int index = 0; index < 2; index++)
        {
            Assert.Equal(texts[index], reopened.Pages[index].ExtractText().Text);
            Assert.Equal(drawn[index], Drawn(reopened, index));
            Assert.Equal(geometry[index], Geometry(reopened, index));
        }
        var first = (CosDictionary)reopened.Resolve(reopened.Pages[0].Dictionary[Resources]);
        var second = (CosDictionary)reopened.Resolve(reopened.Pages[1].Dictionary[Resources]);
        Assert.True(CosObject.DeepEquals(reopened.Resolve(first[Font]), reopened.Resolve(second[Font])), "The pages use other fonts.");
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetsMerged.Name);
        Assert.Contains("6 font subset(s) into 3 font(s)", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Diagnostics, item => item.Code == SavingDiagnostics.FontSubsetNotMerged.Name);
        Assert.DoesNotContain(reopened.Diagnostics, item => item.Severity != DiagnosticSeverity.Information);
    }

    private static PdfSaveOptions Merging() => new PdfSaveOptions().WithMergeFontSubsets(true);

    /// <summary>
    /// Adds a simple font over <paramref name="trueType"/> (as a TrueType font, or as the Type1C or Type 1 program converted from it),
    /// codes 65 to 69 with the widths 500 to 540, nonsymbolic, with <c>WinAnsiEncoding</c> or <paramref name="encoding"/>.
    /// </summary>
    private static CosReference AddSimple(PdfDocument document, string name, SimpleKind kind, byte[] trueType, CosObject? encoding = null, int[]? widths = null)
    {
        CosReference fontFile;
        string key;
        switch (kind)
        {
            case SimpleKind.TrueType:
                fontFile = document.AddObject(new CosStream(new CosDictionary { [new CosName("Length1")] = new CosInteger(trueType.Length) }, trueType));
                key = "FontFile2";
                break;
            case SimpleKind.Type1C:
                fontFile = document.AddObject(new CosStream(new CosDictionary { [new CosName("Subtype")] = new CosName("Type1C") }, CffTestFonts.Cff(trueType)));
                key = "FontFile3";
                break;
            default:
                byte[] type1 = UnwrapPfb(Type1TestFonts.FromCff(CffTestFonts.Cff(trueType)), out int length1, out int length2);
                fontFile = document.AddObject(new CosStream(
                    new CosDictionary
                    {
                        [new CosName("Length1")] = new CosInteger(length1),
                        [new CosName("Length2")] = new CosInteger(length2),
                        [new CosName("Length3")] = new CosInteger(type1.Length - length1 - length2),
                    },
                    type1));
                key = "FontFile";
                break;
        }

        CosReference descriptor = document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = new CosName("FontDescriptor"),
            [new CosName("FontName")] = new CosName(name),
            [new CosName("Flags")] = new CosInteger(32),
            [new CosName("FontBBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(700), new CosInteger(700)]),
            [new CosName("ItalicAngle")] = new CosInteger(0),
            [new CosName("Ascent")] = new CosInteger(800),
            [new CosName("Descent")] = new CosInteger(-200),
            [new CosName("CapHeight")] = new CosInteger(700),
            [new CosName("StemV")] = new CosInteger(80),
            [new CosName(key)] = fontFile,
        });
        return document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = Font,
            [new CosName("Subtype")] = new CosName(kind == SimpleKind.TrueType ? "TrueType" : "Type1"),
            [new CosName("BaseFont")] = new CosName(name),
            [new CosName("FirstChar")] = new CosInteger(65),
            [new CosName("LastChar")] = new CosInteger(69),
            [new CosName("Widths")] = new CosArray([.. (widths ?? [500, 510, 520, 530, 540]).Select(width => (CosObject)new CosInteger(width))]),
            [new CosName("Encoding")] = encoding ?? new CosName("WinAnsiEncoding"),
            [new CosName("FontDescriptor")] = descriptor,
        });
    }

    /// <summary>A Type 1 program as a PDF font file holds it: a PFB file's clear-text and binary segments, without their headers.</summary>
    private static byte[] UnwrapPfb(byte[] pfb, out int length1, out int length2)
    {
        var clear = new List<byte>();
        var binary = new List<byte>();
        var rest = new List<byte>();
        int position = 0;
        while (position + 6 <= pfb.Length && pfb[position] == 0x80 && pfb[position + 1] is 1 or 2)
        {
            int length = BitConverter.ToInt32(pfb, position + 2);
            byte[] segment = pfb[(position + 6)..(position + 6 + length)];
            (pfb[position + 1] == 2 ? binary : binary.Count == 0 ? clear : rest).AddRange(segment);
            position += 6 + length;
        }

        length1 = clear.Count;
        length2 = binary.Count;
        return [.. clear, .. binary, .. rest];
    }

    /// <summary>Gives page <paramref name="page"/> the font as <c>F1</c> and a content stream showing <paramref name="text"/> as one-byte codes.</summary>
    private static void ShowText(PdfDocument document, int page, CosReference font, string text)
    {
        CosReference content = document.AddObject(new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes($"BT /F1 20 Tf 72 700 Td ({text}) Tj ET")));
        PdfPage target = document.Pages[page];
        target.Dictionary[new CosName("Contents")] = content;
        target.Dictionary[Resources] = new CosDictionary { [Font] = new CosDictionary { [new CosName("F1")] = font } };
    }

    /// <summary>A one-page document that shows <paramref name="text"/> in a subset of <paramref name="program"/> embedded by <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte})"/>, saved.</summary>
    private static byte[] ShowEmbedded(byte[] program, string text)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedFont(program);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 20);
            canvas.MoveText(72, 700);
            canvas.ShowText(text);
            canvas.EndText();
        }

        return Save(document, new PdfSaveOptions().WithUpdateModificationDate(false));
    }

    /// <summary>The outline of every glyph a page shows, through its font's own glyph selection, rounded to thousandths of a unit.</summary>
    private static string Drawn(PdfDocument document, int page) => string.Join(
        " | ",
        document.Pages[page].ExtractText().Glyphs.Select(glyph => glyph.Font switch
        {
            PdfTrueTypeFont font => Outline(font.Program!, font.GetGlyphId((byte)glyph.CharacterCode), 3),
            PdfType1Font font => Outline(font.Program!, font.GetGlyphId((byte)glyph.CharacterCode), 3),
            PdfType0Font font => Outline(font.DescendantFont!.Program!, font.DescendantFont!.GetGlyphId((int)glyph.CharacterCode), 3),
            _ => throw new InvalidOperationException("Unexpected font."),
        }));

    /// <summary>The reference of the one font in a page's resources.</summary>
    private static CosObject FontReference(PdfDocument document, int page)
    {
        var resources = (CosDictionary)document.Resolve(document.Pages[page].Dictionary[Resources]);
        var fonts = (CosDictionary)document.Resolve(resources[Font]);
        return Assert.Single(fonts.Values);
    }

    /// <summary>Each glyph a page shows: its code, origin and advance.</summary>
    private static string Geometry(PdfDocument document, int page) => string.Join(
        ' ',
        document.Pages[page].ExtractText().Glyphs.Select(glyph => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{glyph.CharacterCode}@{glyph.Origin.X:F3},{glyph.Origin.Y:F3}+{glyph.Advance.X:F3}")));

    /// <summary>A one-page document that shows <paramref name="text"/> in a subset of <paramref name="program"/>, saved.</summary>
    private static byte[] Show(byte[] program, string text)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedTrueTypeFont(program);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 20);
            canvas.MoveText(72, 700);
            canvas.ShowText(text);
            canvas.EndText();
        }

        return Save(document, new PdfSaveOptions().WithUpdateModificationDate(false));
    }

    /// <summary>
    /// Seven glyphs: 0 .notdef; 1 to 5 'A' to 'E' (3, 'C', a composite of 6 and 2); 6 a rectangle no character maps to. With
    /// <paramref name="differentC"/>, 'C' is a plain rectangle instead; the descriptions of <paramref name="blank"/> are left empty,
    /// as a subset that keeps the original glyph ids writes them.
    /// </summary>
    private static byte[] Program(bool differentC = false, byte[]? os2 = null, params int[] blank)
    {
        var builder = new TrueTypeBuilder
        {
            Cmap = TrueTypeBuilder.CmapTable((3, 1, TrueTypeBuilder.Format4((65, 69, -64)))),
            Metrics = [(500, 50), (600, 50), (600, 100), (700, 100), (500, 60), (550, 60), (300, 0)],
        };
        builder.Glyphs.AddRange(
        [
            TrueTypeBuilder.Rectangle(50, 0, 450, 700),
            TrueTypeBuilder.Rectangle(50, 0, 550, 700),
            TrueTypeBuilder.Rectangle(100, 0, 500, 600),
            differentC
                ? TrueTypeBuilder.Rectangle(100, 0, 600, 300)
                : TrueTypeBuilder.Composite((100, 0, 650, 700), (0x0003, 6, 0, 0, []), (0x0003, 2, 50, 100, [])),
            TrueTypeBuilder.Rectangle(60, 0, 440, 700),
            TrueTypeBuilder.Rectangle(60, 0, 490, 500),
            TrueTypeBuilder.Rectangle(0, 0, 300, 300),
        ]);
        foreach (int glyph in blank)
        {
            builder.Glyphs[glyph] = [];
        }

        if (os2 is not null)
        {
            builder.Overrides["OS/2"] = os2;
        }

        return builder.Build();
    }

    /// <summary>
    /// Adds a Type 0 font (Identity-H) over a CIDFontType2 with <paramref name="program"/>, an Identity or stream <c>CIDToGIDMap</c>,
    /// a <c>W</c> entry for each of <paramref name="cids"/> (<paramref name="width"/> for CID 3) and a ToUnicode CMap mapping each
    /// to the matching character of <paramref name="text"/>.
    /// </summary>
    private static CosReference AddType0(PdfDocument document, string name, byte[] program, byte[]? map, int[] cids, string text, int width = 700)
    {
        CosReference fontFile = document.AddObject(new CosStream(new CosDictionary { [new CosName("Length1")] = new CosInteger(program.Length) }, program));
        CosReference descriptor = document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = new CosName("FontDescriptor"),
            [new CosName("FontName")] = new CosName(name),
            [new CosName("Flags")] = new CosInteger(32),
            [new CosName("FontBBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(700), new CosInteger(700)]),
            [new CosName("ItalicAngle")] = new CosInteger(0),
            [new CosName("Ascent")] = new CosInteger(800),
            [new CosName("Descent")] = new CosInteger(-200),
            [new CosName("CapHeight")] = new CosInteger(700),
            [new CosName("StemV")] = new CosInteger(80),
            [new CosName("FontFile2")] = fontFile,
        });
        var widths = new CosArray();
        foreach (int cid in cids)
        {
            widths.Add(new CosInteger(cid));
            widths.Add(new CosArray([new CosInteger(cid == 3 ? width : 500 + (cid * 10))]));
        }

        var descendant = new CosDictionary
        {
            [KnownNames.Type] = Font,
            [new CosName("Subtype")] = new CosName("CIDFontType2"),
            [new CosName("BaseFont")] = new CosName(name),
            [new CosName("CIDSystemInfo")] = new CosDictionary
            {
                [new CosName("Registry")] = new CosString("Adobe"u8),
                [new CosName("Ordering")] = new CosString("Identity"u8),
                [new CosName("Supplement")] = new CosInteger(0),
            },
            [new CosName("FontDescriptor")] = descriptor,
            [new CosName("W")] = widths,
            [new CosName("CIDToGIDMap")] = map is null ? new CosName("Identity") : document.AddObject(new CosStream(new CosDictionary(), map)),
        };
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CMapName /Test-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"{cids.Length} beginbfchar\n");
        for (int index = 0; index < cids.Length; index++)
        {
            cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"<{cids[index]:X4}> <{(int)text[index]:X4}>\n");
        }

        cmap.Append("endbfchar\nendcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        CosReference toUnicode = document.AddObject(new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes(cmap.ToString())));
        return document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = Font,
            [new CosName("Subtype")] = new CosName("Type0"),
            [new CosName("BaseFont")] = new CosName(name),
            [new CosName("Encoding")] = new CosName("Identity-H"),
            [new CosName("DescendantFonts")] = new CosArray([document.AddObject(descendant)]),
            [new CosName("ToUnicode")] = toUnicode,
        });
    }

    /// <summary>Gives page <paramref name="page"/> the font as <c>F1</c> and a content stream showing <paramref name="cids"/>.</summary>
    private static void ShowCids(PdfDocument document, int page, CosReference font, int[] cids)
    {
        string codes = string.Concat(cids.Select(cid => cid.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
        CosReference content = document.AddObject(new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes($"BT /F1 20 Tf 72 700 Td <{codes}> Tj ET")));
        PdfPage target = document.Pages[page];
        target.Dictionary[new CosName("Contents")] = content;
        target.Dictionary[Resources] = new CosDictionary { [Font] = new CosDictionary { [new CosName("F1")] = font } };
    }

    /// <summary>A glyph's outline as text: its status, every verb and every point.</summary>
    private static string Outline(FontProgram program, int glyph, int? digits = null)
    {
        var outline = new GlyphOutline();
        var description = new StringBuilder().Append(program.GetOutline(glyph, outline)).Append(' ');
        foreach (PathVerb verb in outline.Path.Verbs)
        {
            description.Append(verb).Append(' ');
        }

        foreach (PathPoint point in outline.Path.Points)
        {
            if (digits is { } places)
            {
                description.Append(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(point.X, places)},{Math.Round(point.Y, places)} ");
            }
            else
            {
                description.Append(System.Globalization.CultureInfo.InvariantCulture, $"{point.X:R},{point.Y:R} ");
            }
        }

        return description.ToString();
    }

    private static void AssertQpdfCheck(byte[] file)
    {
        (int exitCode, string output) = ExternalTool.Run("qpdf", file, "--check");
        Assert.True(exitCode == 0, output);
    }

    private static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }
}

/// <summary>The kind of a simple test font: TrueType (<c>FontFile2</c>), Type 1 with a CFF program (<c>FontFile3</c>) or a Type 1 program (<c>FontFile</c>).</summary>
public enum SimpleKind
{
    TrueType,
    Type1C,
    Type1,
}
