using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.StructureTree;

/// <summary>
/// The PDF/UA and Well-Tagged PDF checks issue 527 upstream adds, each with a file that fails the rule and one that passes it: role map
/// cycles, natural language, regular tables and their headers, formulas, optional content, embedded files, security, media clips,
/// file attachments, printer's marks, XObjects, fonts, text strings, structure destinations, links, forms and math.
/// ISO 14289-1 clause 7; ISO 14289-2 and Well-Tagged PDF 1.0 clause 8.
/// </summary>
public sealed class PdfUARemainingChecksTests
{
    private const string Language = "/Lang (en-US)";
    private const string Viewer = "/ViewerPreferences << /DisplayDocTitle true >> /Metadata 7 0 R";
    private const string Square = "/Artifact BMC 0 0 10 10 re f EMC";

    [Fact]
    public void A_role_map_that_runs_in_a_circle_fails_and_one_that_ends_at_a_standard_type_passes()
    {
        const string structElement = "<< /Type /StructElem /S /Fancy /P 5 0 R >>";
        byte[] circular = Tagged(root: "/RoleMap << /Fancy /Other /Other /Fancy >>", kids: "[9 0 R]", extra: [structElement]);
        byte[] mapped = Tagged(root: "/RoleMap << /Fancy /P >>", kids: "[9 0 R]", extra: [structElement]);

        Assert.Equal("02-003", Assert.Single(Violations(circular, 1), violation => violation.Rule == "7.1-6").Checkpoint);
        Assert.Contains("8.2.4-2", Rules(circular, 2));
        Assert.DoesNotContain("7.1-6", Rules(mapped, 1));
        Assert.DoesNotContain("8.2.4-2", Rules(mapped, 2));
    }

    [Fact]
    public void An_outline_title_with_no_catalog_language_fails_PDF_UA_1()
    {
        string[] outline = ["<< /Type /Outlines /First 10 0 R /Last 10 0 R /Count 1 >>", "<< /Title (Chapter one) /Parent 9 0 R >>"];
        byte[] unknown = Tagged(catalog: "/Outlines 9 0 R", extra: outline);
        byte[] known = Tagged(catalog: $"{Language} /Outlines 9 0 R", extra: outline);

        Assert.Equal("11-003", Assert.Single(Violations(unknown, 1), violation => violation.Rule == "7.2-2").Checkpoint);
        Assert.DoesNotContain("7.2-2", Rules(known, 1));
    }

    [Fact]
    public void A_structure_elements_text_entries_need_a_language_from_it_an_ancestor_or_the_catalog()
    {
        byte[] unknown = Tagged(catalog: string.Empty, kids: "[9 0 R]", extra: ["<< /Type /StructElem /S /P /P 5 0 R /ActualText (a) /Alt (b) /E (c) >>"]);
        byte[] own = Tagged(catalog: string.Empty, kids: "[9 0 R]", extra: ["<< /Type /StructElem /S /P /P 5 0 R /ActualText (a) /Alt (b) /E (c) /Lang (en) >>"]);
        byte[] inherited = Tagged(catalog: string.Empty, document: "/Lang (en)", kids: "[9 0 R]", extra: ["<< /Type /StructElem /S /P /P 5 0 R /ActualText (a) /Alt (b) /E (c) >>"]);

        Assert.Equal(
            [("7.2-21", "11-002"), ("7.2-22", "11-002"), ("7.2-23", "11-002")],
            Violations(unknown, 1).Where(violation => violation.Rule is "7.2-21" or "7.2-22" or "7.2-23").Select(violation => (violation.Rule, violation.Checkpoint)));
        Assert.DoesNotContain(Rules(own, 1), rule => rule is "7.2-21" or "7.2-22" or "7.2-23");
        Assert.DoesNotContain(Rules(inherited, 1), rule => rule is "7.2-21" or "7.2-22" or "7.2-23");
    }

    [Fact]
    public void Page_content_and_its_property_lists_need_a_language_from_a_sequence_an_element_or_the_catalog()
    {
        const string fontResource = "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>";
        static string Content(string properties) => $"/P << /MCID 0 {properties} >> BDC BT /F1 12 Tf (Hi) Tj ET EMC";
        const string paragraph = "<< /Type /StructElem /S /P /P 5 0 R /Pg 3 0 R /K 0 >>";
        byte[] unknown = Tagged(catalog: string.Empty, resources: fontResource, content: Content("/ActualText (a) /Alt (b) /E (c)"), kids: "[9 0 R]", nums: "[0 [9 0 R]]", extra: [paragraph]);
        byte[] sequence = Tagged(catalog: string.Empty, resources: fontResource, content: Content("/ActualText (a) /Alt (b) /E (c) /Lang (en)"), kids: "[9 0 R]", nums: "[0 [9 0 R]]", extra: [paragraph]);
        byte[] element = Tagged(catalog: string.Empty, resources: fontResource, content: Content("/ActualText (a) /Alt (b) /E (c)"), kids: "[9 0 R]", nums: "[0 [9 0 R]]", extra: [paragraph.Replace("/K 0", "/K 0 /Lang (en)", StringComparison.Ordinal)]);
        byte[] catalog = Tagged(resources: fontResource, content: Content("/ActualText (a) /Alt (b) /E (c)"), kids: "[9 0 R]", nums: "[0 [9 0 R]]", extra: [paragraph]);

        Assert.Equal(
            [("7.2-30", "11-002"), ("7.2-31", "11-002"), ("7.2-32", "11-002"), ("7.2-34", "11-001")],
            Violations(unknown, 1).Where(violation => violation.Rule is "7.2-30" or "7.2-31" or "7.2-32" or "7.2-34").Select(violation => (violation.Rule, violation.Checkpoint)));
        foreach (byte[] file in (byte[][])[sequence, element, catalog])
        {
            Assert.DoesNotContain(Rules(file, 1), rule => rule is "7.2-30" or "7.2-31" or "7.2-32" or "7.2-34");
        }
    }

    [Fact]
    public void A_property_list_Lang_that_is_not_a_language_tag_fails()
    {
        byte[] malformed = Tagged(content: "/Span << /Lang (not a language) >> BDC EMC " + Square);
        byte[] wellFormed = Tagged(content: "/Span << /Lang (de-CH) >> BDC EMC " + Square);

        Assert.Contains("7.2-29", Rules(malformed, 1));
        Assert.Contains("8.4.4-2", Rules(malformed, 2));
        Assert.DoesNotContain("7.2-29", Rules(wellFormed, 1));
        Assert.DoesNotContain("8.4.4-2", Rules(wellFormed, 2));
    }

    [Fact]
    public void An_annotations_Contents_and_a_fields_TU_need_a_language()
    {
        const string pageEntries = "/Annots [9 0 R 10 0 R] /Tabs /S";
        string[] annotations =
        [
            "<< /Type /Annot /Subtype /Square /Rect [0 0 10 10] /Contents (A box) >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /TU (Your name) /Rect [20 20 80 40] >>",
        ];
        byte[] unknown = Tagged(catalog: string.Empty, page: pageEntries, extra: annotations);
        byte[] known = Tagged(page: pageEntries, extra: annotations);

        Assert.Equal(
            [("7.2-24", "11-004"), ("7.2-25", "11-005")],
            Violations(unknown, 1).Where(violation => violation.Rule is "7.2-24" or "7.2-25").Select(violation => (violation.Rule, violation.Checkpoint)).Distinct());
        Assert.DoesNotContain(Rules(known, 1), rule => rule is "7.2-24" or "7.2-25");
    }

    [Theory]
    [InlineData("", "", "14 0 R 15 0 R", null, null)]
    [InlineData("/A << /O /Table /RowSpan 3 >>", "", "14 0 R 15 0 R", "7.2-41", "8.2.5.26-3")]
    [InlineData("", "/A << /O /Table /ColSpan 2 >>", "14 0 R 15 0 R", "7.2-42", "8.2.5.26-3")]
    [InlineData("", "", "14 0 R", "7.2-43", "8.2.5.26-4")]
    [InlineData("/A << /O /Table /RowSpan 2 >>", "/A << /O /Table /ColSpan 2 >>", "14 0 R", "7.2-15", "8.2.5.26-1")]
    [InlineData("/A << /O /Table /RowSpan 2 >>", "", "14 0 R", null, null)]
    public void A_table_is_regular_after_its_row_and_column_spans(string secondCell, string thirdCell, string secondRow, string? part1, string? part2)
    {
        // Two rows of two cells: 12 and 13, then 14 and 15. The span of 13 runs into the second row.
        byte[] file = Tagged(kids: "[9 0 R]", extra:
        [
            "<< /Type /StructElem /S /Table /P 5 0 R /K [10 0 R 11 0 R] >>",
            "<< /Type /StructElem /S /TR /P 9 0 R /K [12 0 R 13 0 R] >>",
            $"<< /Type /StructElem /S /TR /P 9 0 R /K [{secondRow}] >>",
            "<< /Type /StructElem /S /TD /P 10 0 R >>",
            $"<< /Type /StructElem /S /TD /P 10 0 R {secondCell} >>",
            $"<< /Type /StructElem /S /TD /P 11 0 R {thirdCell} >>",
            "<< /Type /StructElem /S /TD /P 11 0 R >>",
        ]);
        string[] regularity1 = ["7.2-15", "7.2-41", "7.2-42", "7.2-43"];
        string[] regularity2 = ["8.2.5.26-1", "8.2.5.26-3", "8.2.5.26-4"];

        Assert.Equal(part1 is null ? [] : [part1], Rules(file, 1).Intersect(regularity1));
        Assert.Equal(part2 is null ? [] : [part2], Rules(file, 2).Intersect(regularity2));
        if (part1 is not null)
        {
            Assert.Equal("09-004", Violations(file, 1).First(violation => violation.Rule == part1).Checkpoint);
        }
    }

    [Fact]
    public void A_cells_Headers_names_the_ID_of_a_header_cell_of_its_table()
    {
        static string[] Table(string headers) =>
        [
            "<< /Type /StructElem /S /Table /P 5 0 R /K [10 0 R 11 0 R] >>",
            "<< /Type /StructElem /S /TR /P 9 0 R /K [12 0 R] >>",
            "<< /Type /StructElem /S /TR /P 9 0 R /K [13 0 R] >>",
            "<< /Type /StructElem /S /TH /P 10 0 R /ID (h1) /A << /O /Table /Scope /Column >> >>",
            $"<< /Type /StructElem /S /TD /P 11 0 R /A << /O /Table /Headers [{headers}] >> >>",
        ];
        byte[] unknown = Tagged(kids: "[9 0 R]", extra: Table("(h2)"));
        byte[] known = Tagged(kids: "[9 0 R]", extra: Table("(h1)"));

        PdfUARuleViolation violation = Assert.Single(Violations(unknown, 1), violation => violation.Rule == "7.5-2");
        Assert.Null(violation.Checkpoint);
        Assert.Equal(new CosReference(13, 0), violation.Reference);
        Assert.Contains("8.2.5.26-6", Rules(unknown, 2));
        Assert.DoesNotContain("7.5-2", Rules(known, 1));
        Assert.DoesNotContain("8.2.5.26-6", Rules(known, 2));
    }

    [Fact]
    public void A_Formula_needs_alternate_or_replacement_text_in_PDF_UA_1()
    {
        byte[] bare = Tagged(kids: "[9 0 R]", extra: ["<< /Type /StructElem /S /Formula /P 5 0 R >>"]);
        byte[] described = Tagged(kids: "[9 0 R]", extra: ["<< /Type /StructElem /S /Formula /P 5 0 R /Alt (E equals m c squared) >>"]);
        byte[] replaced = Tagged(kids: "[9 0 R]", extra: ["<< /Type /StructElem /S /Formula /P 5 0 R /ActualText (E = mc2) >>"]);

        Assert.Equal("17-002", Assert.Single(Violations(bare, 1), violation => violation.Rule == "7.7-1").Checkpoint);
        Assert.DoesNotContain("7.7-1", Rules(described, 1));
        Assert.DoesNotContain("7.7-1", Rules(replaced, 1));
    }

    [Fact]
    public void Optional_content_configurations_have_a_Name_and_no_AS()
    {
        byte[] unnamed = Tagged(catalog: $"{Language} /OCProperties << /OCGs [] /D << /AS [] >> /Configs [<< /Name () >>] >>");
        byte[] named = Tagged(catalog: $"{Language} /OCProperties << /OCGs [] /D << /Name (Default) >> /Configs [<< /Name (Print) >>] >>");

        Assert.Equal(
            [("7.10-1", "20-002"), ("7.10-2", "20-003"), ("7.10-1", "20-001")],
            Violations(unnamed, 1).Where(violation => violation.Rule.StartsWith("7.10-", StringComparison.Ordinal)).Select(violation => (violation.Rule, violation.Checkpoint)));
        Assert.Equal(["8.7-1", "8.7-2", "8.7-1"], Rules(unnamed, 2).Where(rule => rule.StartsWith("8.7-", StringComparison.Ordinal)));
        Assert.DoesNotContain(Rules(named, 1), rule => rule.StartsWith("7.10-", StringComparison.Ordinal));
        Assert.DoesNotContain(Rules(named, 2), rule => rule.StartsWith("8.7-", StringComparison.Ordinal));

        // ISO 14289-2 §8.7 asks for the names only when Configs lists a configuration; for PDF/UA-1 the default one always needs it.
        byte[] alone = Tagged(catalog: $"{Language} /OCProperties << /OCGs [] /D << >> /Configs [] >>");
        Assert.Contains("7.10-1", Rules(alone, 1));
        Assert.DoesNotContain(Rules(alone, 2), rule => rule.StartsWith("8.7-", StringComparison.Ordinal));
    }

    [Fact]
    public void An_embedded_files_specification_has_F_and_UF_and_in_PDF_UA_2_a_Desc()
    {
        const string nameTrees = "/Names << /EmbeddedFiles << /Names [(notes.txt) 9 0 R] >> >>";
        string file = Stream("notes");
        byte[] bare = Tagged(catalog: $"{Language} {nameTrees}", extra: ["<< /Type /Filespec /F (notes.txt) /EF << /F 10 0 R >> >>", file]);
        byte[] complete = Tagged(catalog: $"{Language} {nameTrees}", extra: ["<< /Type /Filespec /F (notes.txt) /UF (notes.txt) /Desc (Meeting notes) /EF << /F 10 0 R >> >>", file]);

        PdfUARuleViolation violation = Assert.Single(Violations(bare, 1), violation => violation.Rule == "7.11-1");
        Assert.Equal(("21-001", new CosReference(9, 0)), (violation.Checkpoint, violation.Reference));
        Assert.Contains("8.14.1-1", Rules(bare, 2));
        Assert.DoesNotContain("7.11-1", Rules(complete, 1));
        Assert.DoesNotContain("8.14.1-1", Rules(complete, 2));
    }

    [Fact]
    public void An_encrypted_file_permits_extraction_for_accessibility_in_PDF_UA_1()
    {
        var permissions = new CosName("P");
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("encrypted-rc4-128.pdf"));
        CosDictionary encryption = document.Security!.EncryptionDictionary;
        long allowed = ((CosInteger)encryption[permissions]).Value;
        Assert.NotEqual(0, allowed & 512);

        Assert.DoesNotContain(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.16-1");

        encryption[permissions] = new CosInteger(allowed & ~512L);
        Assert.Equal("26-002", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.16-1").Checkpoint);

        encryption.Remove(permissions);
        Assert.Equal("26-001", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.16-1").Checkpoint);
    }

    [Fact]
    public void Media_clip_data_has_a_content_type_and_an_alternate_description_in_PDF_UA_1()
    {
        static string Screen(string clip) => $"<< /Type /Annot /Subtype /Screen /Rect [0 0 10 10] /Contents (A film) /A << /S /Rendition /OP 0 /R << /S /MR /C << /S /MCD {clip} >> >> >> >>";
        byte[] bare = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: [Screen(string.Empty)]);
        byte[] described = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: [Screen("/CT (video/mp4) /Alt [() (A film of the launch)]")]);

        Assert.Equal(
            [("7.18.6.2-1", "28-014"), ("7.18.6.2-2", "28-015")],
            Violations(bare, 1).Where(violation => violation.Rule.StartsWith("7.18.6.2-", StringComparison.Ordinal)).Select(violation => (violation.Rule, violation.Checkpoint)));
        Assert.DoesNotContain(Rules(described, 1), rule => rule.StartsWith("7.18.6.2-", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_attachment_annotations_specification_has_F_and_UF_and_in_PDF_UA_2_an_AFRelationship()
    {
        static string Attachment(string specification) => $"<< /Type /Annot /Subtype /FileAttachment /Rect [0 0 10 10] /Contents (Notes) /FS << /Type /Filespec {specification} >> >>";
        byte[] bare = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: [Attachment("/F (notes.txt)")]);
        byte[] complete = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: [Attachment("/F (notes.txt) /UF (notes.txt) /AFRelationship /Supplement")]);

        Assert.Equal("28-016", Assert.Single(Violations(bare, 1), violation => violation.Rule == "7.18.7-1").Checkpoint);
        Assert.Contains("8.9.2.4.10-1", Rules(bare, 2));
        Assert.DoesNotContain("7.18.7-1", Rules(complete, 1));
        Assert.DoesNotContain("8.9.2.4.10-1", Rules(complete, 2));
    }

    [Fact]
    public void A_PrinterMark_annotation_is_not_in_the_structure_tree_in_PDF_UA_1()
    {
        byte[] tagged = Tagged(
            page: "/Annots [9 0 R] /Tabs /S",
            kids: "[10 0 R]",
            nums: "[1 10 0 R]",
            extra: ["<< /Type /Annot /Subtype /PrinterMark /Rect [0 0 10 10] /StructParent 1 >>", "<< /Type /StructElem /S /Annot /P 5 0 R /Pg 3 0 R /K << /Type /OBJR /Obj 9 0 R >> >>"]);
        byte[] artifact = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: ["<< /Type /Annot /Subtype /PrinterMark /Rect [0 0 10 10] >>"]);

        Assert.Equal("28-017", Assert.Single(Violations(tagged, 1), violation => violation.Rule == "7.18.8-1").Checkpoint);
        Assert.DoesNotContain("7.18.8-1", Rules(artifact, 1));
    }

    [Fact]
    public void A_reference_XObject_and_a_form_with_MCIDs_drawn_twice_fail_PDF_UA_1()
    {
        const string xobjects = "/XObject << /X1 9 0 R >>";
        static string Form(string entries, string content) =>
            string.Create(CultureInfo.InvariantCulture, $"<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] {entries} /Length {content.Length} >>\nstream\n{content}\nendstream");
        byte[] reference = Tagged(resources: xobjects, content: "/Artifact BMC /X1 Do EMC", extra: [Form("/Ref << /F (other.pdf) /Page 0 >>", "0 0 10 10 re f")]);
        byte[] twice = Tagged(resources: xobjects, content: "/X1 Do /X1 Do", extra: [Form(string.Empty, "/P << /MCID 0 >> BDC 0 0 10 10 re f EMC")]);
        byte[] once = Tagged(resources: xobjects, content: "/X1 Do", extra: [Form(string.Empty, "/P << /MCID 0 >> BDC 0 0 10 10 re f EMC")]);
        byte[] untagged = Tagged(resources: xobjects, content: "/Artifact BMC /X1 Do /X1 Do EMC", extra: [Form(string.Empty, "0 0 10 10 re f")]);

        Assert.Equal("30-001", Assert.Single(Violations(reference, 1), violation => violation.Rule == "7.20-1").Checkpoint);
        Assert.Equal("30-002", Assert.Single(Violations(twice, 1), violation => violation.Rule == "7.20-2").Checkpoint);
        Assert.DoesNotContain(Rules(once, 1), rule => rule is "7.20-1" or "7.20-2");
        Assert.DoesNotContain(Rules(untagged, 1), rule => rule is "7.20-1" or "7.20-2");
        Assert.DoesNotContain(Rules(reference, 2), rule => rule.StartsWith("7.20", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Type_2_CIDFont_has_a_CIDToGIDMap_that_is_a_stream_or_Identity()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-cid-identity-h.pdf"));
        CosDictionary descendant = Descendant(document);
        Assert.DoesNotContain("7.21.3.2-1", Rules(document, 1));
        Assert.DoesNotContain("8.4.5.3.2-1", Rules(document, 2));

        descendant[new CosName("CIDToGIDMap")] = new CosName("Other");
        Assert.Equal("31-004", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.3.2-1").Checkpoint);
        Assert.Contains("8.4.5.3.2-1", Rules(document, 2));

        descendant.Remove(new CosName("CIDToGIDMap"));
        Assert.Equal("31-005", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.3.2-1").Checkpoint);
    }

    [Fact]
    public void A_composite_fonts_CMap_is_predefined_or_embedded_and_agrees_with_its_CIDFont()
    {
        using PdfDocument predefined = PdfDocument.Open(Corpus.Bytes("text-cidcff-predefined-cmap.pdf"));
        string[] cmapRules = ["7.21.3.1-1", "7.21.3.3-1", "7.21.3.3-2", "7.21.3.3-3"];
        Assert.Empty(Rules(predefined, 1).Intersect(cmapRules));

        CosDictionary font = Font(predefined);
        CosDictionary collection = (CosDictionary)predefined.Resolve(Descendant(predefined)[new CosName("CIDSystemInfo")]);
        CosObject ordering = collection[new CosName("Ordering")];
        collection[new CosName("Ordering")] = new CosString("Elsewhere"u8.ToArray());
        Assert.Equal("31-002", Assert.Single(predefined.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.3.1-1").Checkpoint);
        Assert.Contains("8.4.5.3.1-1", Rules(predefined, 2));
        collection[new CosName("Ordering")] = ordering;

        font[new CosName("Encoding")] = new CosName("NoSuchCMap-H");
        Assert.Equal("31-006", Assert.Single(predefined.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.3.3-1").Checkpoint);
        Assert.Contains("8.4.5.4-1", Rules(predefined, 2));

        using PdfDocument embedded = PdfDocument.Open(Corpus.Bytes("text-cid-embedded-cmap.pdf"));
        // The corpus file's CMap uses a parent CMap of its own (UseCMap is a stream), which is not a predefined one.
        Assert.Equal(["7.21.3.3-3"], Rules(embedded, 1).Intersect(cmapRules));
        Assert.Equal("31-008", Assert.Single(embedded.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.3.3-3").Checkpoint);
        Assert.Contains("8.4.5.4-3", Rules(embedded, 2));
        var cmap = (CosStream)embedded.Resolve(Font(embedded)[new CosName("Encoding")]);
        cmap.Dictionary[new CosName("WMode")] = new CosInteger(1);
        Assert.Equal("31-007", Assert.Single(embedded.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.3.3-2").Checkpoint);
        Assert.Contains("8.4.5.4-2", Rules(embedded, 2));
        cmap.Dictionary.Remove(new CosName("WMode"));

        cmap.Dictionary[new CosName("UseCMap")] = new CosName("90ms-RKSJ-H");
        Assert.DoesNotContain("7.21.3.3-3", Rules(embedded, 1));
    }

    [Fact]
    public void A_CharSet_or_CIDSet_lists_the_glyphs_of_the_embedded_program_in_PDF_UA_1()
    {
        using PdfDocument simple = PdfDocument.Open(Corpus.Bytes("text-type1-embedded.pdf"));
        Assert.DoesNotContain("7.21.4.2-1", Rules(simple, 1));
        var descriptor = (CosDictionary)simple.Resolve(Font(simple)[new CosName("FontDescriptor")]);
        descriptor[new CosName("CharSet")] = new CosString("/nosuchglyph"u8.ToArray());
        Assert.Equal("31-012", Assert.Single(simple.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.4.2-1").Checkpoint);
        Assert.DoesNotContain(Rules(simple, 2), rule => rule.StartsWith("7.21.4.2", StringComparison.Ordinal));

        using PdfDocument composite = PdfDocument.Open(Corpus.Bytes("text-cid-identity-h.pdf"));
        Assert.DoesNotContain("7.21.4.2-2", Rules(composite, 1));
        descriptor = (CosDictionary)composite.Resolve(Descendant(composite)[new CosName("FontDescriptor")]);
        descriptor[new CosName("CIDSet")] = new CosStream(new CosDictionary(), new byte[] { 0x80 });
        Assert.Equal("31-014", Assert.Single(composite.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.4.2-2").Checkpoint);
    }

    [Fact]
    public void Text_does_not_show_the_notdef_glyph()
    {
        // The corpus file shows CIDs 1, 3 and 2 of a program of three glyphs: CID 3 selects the .notdef glyph.
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-cid-identity-h.pdf"));
        Assert.Equal("31-030", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.8-1").Checkpoint);
        Assert.Contains("8.4.5.9-1", Rules(document, 2));

        document.Pages[0].Dictionary[new CosName("Contents")] = new CosStream(new CosDictionary(), "BT /F1 24 Tf 72 700 Td <00010002> Tj ET"u8.ToArray());
        Assert.DoesNotContain("7.21.8-1", Rules(document, 1));
        Assert.DoesNotContain("8.4.5.9-1", Rules(document, 2));
    }

    [Fact]
    public void A_symbolic_TrueType_font_has_no_Encoding()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-truetype-symbolic.pdf"));
        Assert.DoesNotContain("7.21.6-3", Rules(document, 1));

        Font(document)[new CosName("Encoding")] = new CosName("WinAnsiEncoding");

        Assert.Equal("31-024", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.6-3").Checkpoint);
        Assert.Contains("8.4.5.7-3", Rules(document, 2));
    }

    [Fact]
    public void A_non_symbolic_TrueType_fonts_encoding_is_checked_in_PDF_UA_2_as_in_PDF_UA_1()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-truetype-embedded.pdf"));
        Assert.DoesNotContain("7.21.6-2", Rules(document, 1));
        Assert.DoesNotContain("8.4.5.7-2", Rules(document, 2));

        Font(document)[new CosName("Encoding")] = new CosName("StandardEncoding");

        Assert.Contains("7.21.6-2", Rules(document, 1));
        Assert.Contains("8.4.5.7-2", Rules(document, 2));
    }

    [Fact]
    public void A_glyphs_width_in_the_font_dictionary_is_the_embedded_programs()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-truetype-embedded.pdf"));
        Assert.DoesNotContain("7.21.5-1", Rules(document, 1));
        Assert.DoesNotContain("8.4.5.6-1", Rules(document, 2));

        var widths = (CosArray)document.Resolve(Font(document)[new CosName("Widths")]);
        for (int index = 0; index < widths.Count; index++)
        {
            widths[index] = new CosInteger(((CosInteger)document.Resolve(widths[index])).Value + 37);
        }

        Assert.Equal("31-016", Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.5-1").Checkpoint);
        Assert.Contains("8.4.5.6-1", Rules(document, 2));
    }

    [Theory]
    [InlineData("/F1 24 Tf q /F2 24 Tf Q BT (HI) Tj ET", false)]
    [InlineData("/F1 24 Tf q /F2 24 Tf BT (HI) Tj ET Q", true)]
    public void Text_after_a_restored_graphics_state_is_checked_in_the_font_it_restores(string content, bool reported)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-truetype-embedded.pdf"));
        CosDictionary font = Font(document);
        var other = new CosDictionary();
        foreach ((CosName key, CosObject value) in font)
        {
            other[key] = value;
        }

        // F2 is F1 with widths that are not the program's.
        other[new CosName("Widths")] = new CosArray([.. Enumerable.Repeat<CosObject>(new CosInteger(5), ((CosArray)document.Resolve(font[new CosName("Widths")])).Count)]);
        ((CosDictionary)document.Resolve(document.Pages[0].Resources![new CosName("Font")]))[new CosName("F2")] = other;
        document.Pages[0].Dictionary[new CosName("Contents")] = new CosStream(new CosDictionary(), System.Text.Encoding.ASCII.GetBytes(content));

        Assert.Equal(reported, Rules(document, 1).Contains("7.21.5-1"));
    }

    [Theory]
    [InlineData("text-cid-identity-h.pdf", true)] // CID 3 has no glyph: glyph 0, drawn in its place, has another width.
    [InlineData("text-truetype-loca-long.pdf", true)] // Its only cmap is (3,10), which ISO 32000-2 §9.6.5.4 does not use: glyph 0 again.
    [InlineData("text-type3-recursive.pdf", true)] // A glyph procedure without d0 or d1 sets no width.
    [InlineData("text-type3.pdf", false)]
    public void The_width_of_a_missing_glyph_and_of_a_Type_3_glyph_is_compared(string file, bool reported)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));

        Assert.Equal(reported, Rules(document, 1).Contains("7.21.5-1"));
        Assert.Equal(reported, Rules(document, 2).Contains("8.4.5.6-1"));
    }

    [Fact]
    public void A_text_string_uses_no_private_use_code_point_in_PDF_UA_2()
    {
        static string[] Outline(string title) => ["<< /Type /Outlines /First 10 0 R /Last 10 0 R /Count 1 >>", $"<< /Title {title} /Parent 9 0 R >>", "<< /Type /StructElem /S /P /P 5 0 R /Alt <FEFFE0000041> >>"];
        byte[] privateUse = Tagged(catalog: $"{Language} /Outlines 9 0 R", kids: "[11 0 R]", extra: Outline("<FEFF0041F8FF>"));
        byte[] plain = Tagged(catalog: $"{Language} /Outlines 9 0 R", extra: Outline("(Chapter one)")[..2]);

        Assert.Equal(
            [new CosReference(10, 0), new CosReference(11, 0)],
            Violations(privateUse, 2).Where(violation => violation.Rule == "8.6-1").Select(violation => violation.Reference).OrderBy(reference => reference!.ObjectNumber));
        Assert.DoesNotContain("8.6-1", Rules(plain, 2));
        Assert.DoesNotContain(Rules(privateUse, 1), rule => rule.StartsWith("8.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/Dest PAGE", "8.8-1")]
    [InlineData("/A << /S /GoTo /D PAGE >>", "8.8-2")]
    [InlineData("/Dest ELEMENT", null)]
    [InlineData("/A << /S /GoTo /D PAGE /SD ELEMENT >>", null)]
    [InlineData("/A << /S /URI /URI (mailto:someone@example.com) >>", null)]
    [InlineData("/Dest PAGE /A << /S /URI /URI (mailto:someone@example.com) >>", null)]
    public void A_destination_in_the_document_is_a_structure_destination_in_PDF_UA_2(string target, string? rule)
    {
        // PAGE is a destination to the page, ELEMENT a structure destination to the Document element.
        target = target.Replace("PAGE", "[3 0 R /Fit]", StringComparison.Ordinal).Replace("ELEMENT", "[5 0 R /Fit]", StringComparison.Ordinal);
        byte[] outline = Tagged(catalog: $"{Language} /Outlines 9 0 R", extra: ["<< /Type /Outlines /First 10 0 R /Last 10 0 R /Count 1 >>", $"<< /Title (Chapter one) /Parent 9 0 R {target} >>"]);
        byte[] link = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: [$"<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Contents (Chapter one) {target} >>"]);

        foreach (byte[] file in (byte[][])[outline, link])
        {
            Assert.Equal(rule is null ? [] : [rule], Rules(file, 2).Where(found => found.StartsWith("8.8-", StringComparison.Ordinal)).Distinct());
            Assert.DoesNotContain(Rules(file, 1), found => found.StartsWith("8.8-", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Links_to_different_targets_are_in_separate_Link_elements_in_PDF_UA_2()
    {
        static string Link(string uri) => $"<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Contents (A link) /StructParent 1 /A << /S /URI /URI ({uri}) >> >>";
        const string structElement = "<< /Type /StructElem /S /Link /P 5 0 R /Pg 3 0 R /K [<< /Type /OBJR /Obj 9 0 R >> << /Type /OBJR /Obj 10 0 R >>] >>";
        byte[] different = Tagged(page: "/Annots [9 0 R 10 0 R] /Tabs /S", kids: "[11 0 R]", nums: "[1 11 0 R]", extra: [Link("https://example.com/a"), Link("https://example.com/b"), structElement]);
        byte[] same = Tagged(page: "/Annots [9 0 R 10 0 R] /Tabs /S", kids: "[11 0 R]", nums: "[1 11 0 R]", extra: [Link("https://example.com/a"), Link("https://example.com/a"), structElement]);

        Assert.Contains("8.2.5.20-2", Rules(different, 2));
        Assert.DoesNotContain("8.2.5.20-2", Rules(same, 2));
    }

    [Fact]
    public void A_Form_element_holds_one_widget_which_has_a_label_or_Contents_in_PDF_UA_2()
    {
        static string Widget(string entries) => $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /Rect [20 20 80 40] /StructParent 1 {entries} >>";
        static string Form(string kids) => $"<< /Type /StructElem /S /Form /P 5 0 R /Pg 3 0 R /K [{kids}] >>";
        const string first = "<< /Type /OBJR /Obj 9 0 R >>";
        const string second = "<< /Type /OBJR /Obj 10 0 R >>";
        const string pageEntries = "/Annots [9 0 R 10 0 R] /Tabs /S";
        byte[] two = Tagged(page: pageEntries, kids: "[11 0 R]", nums: "[1 11 0 R]", extra: [Widget(string.Empty), Widget(string.Empty), Form($"{first} {second}")]);
        byte[] described = Tagged(page: "/Annots [9 0 R] /Tabs /S", kids: "[11 0 R]", nums: "[1 11 0 R]", extra: [Widget("/Contents (Your name)"), "<< >>", Form(first)]);
        byte[] labeled = Tagged(page: "/Annots [9 0 R] /Tabs /S", kids: "[11 0 R]", nums: "[1 11 0 R]", extra: [Widget(string.Empty), "<< /Type /StructElem /S /Lbl /P 11 0 R >>", Form($"10 0 R {first}")]);

        Assert.Contains("8.10.1-2", Rules(two, 2));
        Assert.Contains("8.10.2.3-1", Rules(two, 2));
        Assert.DoesNotContain(Rules(described, 2), rule => rule is "8.10.1-2" or "8.10.2.3-1");
        Assert.DoesNotContain(Rules(labeled, 2), rule => rule is "8.10.1-2" or "8.10.2.3-1");

        byte[] untagged = Tagged(page: "/Annots [9 0 R] /Tabs /S", extra: [Widget(string.Empty)]);
        // Artifact is a standard type of the PDF 2.0 namespace only (ISO 32000-2 Annex M): object 11, after the extras.
        byte[] artifact = Tagged(pdf2: true, page: "/Annots [9 0 R] /Tabs /S", kids: "[10 0 R]", nums: "[1 10 0 R]", extra: [Widget(string.Empty), $"<< /Type /StructElem /S /Artifact /NS 11 0 R /P 5 0 R /Pg 3 0 R /K [{first}] >>"]);
        Assert.Contains("8.10.2.3-1", Rules(untagged, 2));
        Assert.DoesNotContain("8.10.2.3-1", Rules(artifact, 2));
    }

    [Fact]
    public void An_invisible_annotation_is_an_artifact_in_PDF_UA_2()
    {
        static string Highlight(int flags) => string.Create(CultureInfo.InvariantCulture, $"<< /Type /Annot /Subtype /Highlight /Rect [0 0 10 10] /Contents (Marked) /F {flags} /StructParent 1 >>");
        const string structElement = "<< /Type /StructElem /S /Annot /P 5 0 R /Pg 3 0 R /K << /Type /OBJR /Obj 9 0 R >> >>";
        byte[] invisible = Tagged(page: "/Annots [9 0 R] /Tabs /S", kids: "[10 0 R]", nums: "[1 10 0 R]", extra: [Highlight(1), structElement]);
        byte[] noView = Tagged(page: "/Annots [9 0 R] /Tabs /S", kids: "[10 0 R]", nums: "[1 10 0 R]", extra: [Highlight(32), structElement]);
        byte[] toggled = Tagged(page: "/Annots [9 0 R] /Tabs /S", kids: "[10 0 R]", nums: "[1 10 0 R]", extra: [Highlight(32 | 256), structElement]);
        byte[] printed = Tagged(page: "/Annots [9 0 R] /Tabs /S", kids: "[10 0 R]", nums: "[1 10 0 R]", extra: [Highlight(4), structElement]);

        Assert.Contains("8.9.2.2-1", Rules(invisible, 2));
        Assert.Contains("8.9.2.2-1", Rules(noView, 2));
        Assert.DoesNotContain("8.9.2.2-1", Rules(toggled, 2));
        Assert.DoesNotContain("8.9.2.2-1", Rules(printed, 2));
    }

    [Fact]
    public void A_math_element_is_a_child_of_a_Formula_in_PDF_UA_2()
    {
        const string mathNamespace = "<< /Type /Namespace /NS (http://www.w3.org/1998/Math/MathML) >>";
        byte[] loose = Tagged(root: "/Namespaces [9 0 R]", kids: "[10 0 R]", extra: [mathNamespace, "<< /Type /StructElem /S /math /NS 9 0 R /P 5 0 R >>"]);
        byte[] inFormula = Tagged(root: "/Namespaces [9 0 R]", kids: "[11 0 R]", extra: [mathNamespace, "<< /Type /StructElem /S /math /NS 9 0 R /P 11 0 R >>", "<< /Type /StructElem /S /Formula /P 5 0 R /Alt (x) /K [10 0 R] >>"]);

        Assert.Contains("8.2.5.29-1", Rules(loose, 2));
        Assert.DoesNotContain("8.2.5.29-1", Rules(inFormula, 2));
    }

    [Theory]
    [InlineData(1, "/OCProperties << /OCGs NONE /D << >> >>", "7.10-1")]
    [InlineData(2, "/OCProperties << /OCGs NONE /D << /AS NONE >> >>", "8.7-2")]
    [InlineData(2, "/OpenAction << /S /GoTo /D PAGE >>", "8.8-2")]
    public void A_strict_save_refuses_a_document_that_fails_a_new_rule(int part, string catalog, string rule)
    {
        catalog = catalog.Replace("NONE", "[]", StringComparison.Ordinal).Replace("PAGE", "[3 0 R /Fit]", StringComparison.Ordinal);
        using PdfDocument document = PdfDocument.Open(Tagged(catalog: $"{Language} {catalog}", metadata: false, pdf2: part == 2), new PdfOptions().UseStrict());
        document.Properties.Title = "Annual report";
        PdfSaveOptions options = new PdfSaveOptions().WithPdfUAConformance(part == 1 ? PdfUAConformance.PdfUA1 : PdfUAConformance.PdfUA2);

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => document.Save(new MemoryStream(), options));

        Assert.Equal("PdfUANonConformant", refused.Diagnostic.Code);
        Assert.Contains($"veraPDF rule {rule},", refused.Diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_document_that_passes_the_new_rules_saves_strictly_and_validates(int part)
    {
        PdfUAConformance conformance = part == 1 ? PdfUAConformance.PdfUA1 : PdfUAConformance.PdfUA2;
        string catalog = $"{Language} /OCProperties << /OCGs [] /D << /Name (Default) >> >> /Outlines 9 0 R";
        string[] outline = ["<< /Type /Outlines /First 10 0 R /Last 10 0 R /Count 1 >>", "<< /Title (Chapter one) /Parent 9 0 R /A << /S /GoTo /D [3 0 R /Fit] /SD [5 0 R /Fit] >> >>"];
        using PdfDocument document = PdfDocument.Open(Tagged(catalog: catalog, metadata: false, pdf2: part == 2, extra: outline), new PdfOptions().UseStrict());
        document.Properties.Title = "Annual report";
        using var stream = new MemoryStream();

        document.Save(stream, new PdfSaveOptions().WithPdfUAConformance(conformance));

        using PdfDocument reopened = PdfDocument.Open(stream.ToArray());
        Assert.Empty(reopened.ValidatePdfUA(conformance).Violations);
    }

    private static CosDictionary Font(PdfDocument document)
    {
        var resources = (CosDictionary)document.Resolve(document.Pages[0].Dictionary[new CosName("Resources")]);
        var fonts = (CosDictionary)document.Resolve(resources[new CosName("Font")]);
        return (CosDictionary)document.Resolve(fonts.First().Value);
    }

    private static CosDictionary Descendant(PdfDocument document) =>
        (CosDictionary)document.Resolve(((CosArray)document.Resolve(Font(document)[new CosName("DescendantFonts")]))[0]);

    private static IReadOnlyList<PdfUARuleViolation> Violations(byte[] file, int part)
    {
        using PdfDocument document = PdfDocument.Open(file);
        return document.ValidatePdfUA(part == 1 ? PdfUAConformance.PdfUA1 : PdfUAConformance.PdfUA2).Violations;
    }

    private static string[] Rules(byte[] file, int part) => [.. Violations(file, part).Select(violation => violation.Rule)];

    private static string[] Rules(PdfDocument document, int part) =>
        [.. document.ValidatePdfUA(part == 1 ? PdfUAConformance.PdfUA1 : PdfUAConformance.PdfUA2).Violations.Select(violation => violation.Rule)];

    /// <summary>
    /// A one-page tagged file: 1 catalog, 2 pages, 3 page, 4 structure tree root, 5 the Document element with <paramref name="kids"/>,
    /// 6 the content, 7 the XMP metadata, 8 the parent tree, then <paramref name="extra"/> from 9.
    /// </summary>
    private static byte[] Tagged(
        string catalog = Language,
        string page = "",
        string resources = "",
        string root = "",
        string document = "",
        string kids = "[]",
        string content = Square,
        string nums = "[]",
        bool metadata = true,
        bool pdf2 = false,
        string[]? extra = null)
    {
        // The PDF 2.0 namespace, for a Document element PDF/UA-2 accepts (ISO 14289-2 §8.2.5.2), goes after the extras.
        int ns = 9 + (extra?.Length ?? 0);
        if (pdf2)
        {
            root += string.Create(CultureInfo.InvariantCulture, $" /Namespaces [{ns} 0 R]");
            document += string.Create(CultureInfo.InvariantCulture, $" /NS {ns} 0 R");
        }

        List<string> objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 4 0 R {catalog} {(metadata ? Viewer : string.Empty)} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /Resources << {resources} >> /MediaBox [0 0 612 792] /Contents 6 0 R /StructParents 0 {page} >>",
            $"<< /Type /StructTreeRoot /K [5 0 R] /ParentTree 8 0 R {root} >>",
            $"<< /Type /StructElem /S /Document /P 4 0 R /K {kids} {document} >>",
            Stream(content),
            metadata ? Metadata() : "<< >>",
            $"<< /Nums {nums} >>",
        ];
        objects.AddRange(extra ?? []);
        if (pdf2)
        {
            objects.Add("<< /Type /Namespace /NS (http://iso.org/pdf2/ssn) >>");
        }

        return new TestPdf { Header = pdf2 ? "%PDF-2.0" : "%PDF-1.7", TrailerEntries = pdf2 ? "/ID [<0123456789ABCDEF0123456789ABCDEF> <0123456789ABCDEF0123456789ABCDEF>]" : string.Empty }.Build([.. objects]);
    }

    private static string Stream(string data) => string.Create(CultureInfo.InvariantCulture, $"<< /Length {data.Length} >>\nstream\n{data}\nendstream");

    private static string Metadata()
    {
        const string xmp =
            "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">"
            + "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" "
            + "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:pdfuaid=\"http://www.aiim.org/pdfua/ns/id/\">"
            + "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Annual report</rdf:li></rdf:Alt></dc:title>"
            + "<pdfuaid:part>1</pdfuaid:part>"
            + "</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";
        return string.Create(CultureInfo.InvariantCulture, $"<< /Type /Metadata /Subtype /XML /Length {xmp.Length} >>\nstream\n{xmp}\nendstream");
    }
}
