using XRay.Pdf.Objects;
using XRay.Pdf.Structure;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.StructureTree;

/// <summary>
/// Tagged-PDF validation of a structure tree as read: the parent-child relationships of ISO 32000-2 Annex L and ISO/TS
/// 32005 Table 5, each breach cited by its clause, and the namespace rules of ISO/TS 32005 clauses 4 to 6. ISO 32000-2 §14.8.1,
/// §14.8.4.1 to §14.8.4.3, §14.8.4.7.3, §14.8.5, §14.8.6.2.
/// </summary>
public sealed class TaggedPdfValidationTests
{
    /// <summary>Object 5 of every file built here: the PDF 2.0 standard structure namespace.</summary>
    private const string Pdf20 = "<< /Type /Namespace /NS (http://iso.org/pdf2/ssn) >>";

    /// <summary>
    /// The two corpus files whose trees do break Annex L: both put a Span, which spans two pages, directly in the Document (their
    /// subject is content spanning pages, not nesting). Their structure is relied on by extraction, layout and viewer tests, so they
    /// are kept as written and pinned by <see cref="The_corpus_files_with_a_Span_directly_in_the_Document_report_exactly_that"/>.
    /// </summary>
    private static readonly string[] SpanInDocumentFiles = ["text-tagged-spanning.pdf", "text-tagged-spanning-image.pdf"];

    /// <summary>The corpus's tagged files: marked (ISO 32000-2 §14.8.1) and with a structure tree.</summary>
    public static TheoryData<string> TaggedFiles =>
        [.. Corpus.WellFormedFileNames.Where(name => !SpanInDocumentFiles.Contains(name) && IsTagged(name))];

    [Theory]
    [MemberData(nameof(TaggedFiles))]
    public void The_tagged_corpus_files_report_nothing(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));

        PdfTaggedPdfValidation validation = document.ValidateTaggedPdf();

        Assert.Equal(PdfTaggedPdfConformance.TaggedPdf, validation.Conformance);
        Assert.Empty(validation.Violations);
        Assert.True(validation.IsConformant);
    }

    [Fact]
    public void The_corpus_files_with_a_Span_directly_in_the_Document_report_exactly_that()
    {
        foreach (string fileName in SpanInDocumentFiles)
        {
            using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));

            PdfTaggedPdfRuleViolation violation = Assert.Single(document.ValidateTaggedPdf().Violations);

            Assert.Equal(("ISO 32000-2 Annex L Document-Span", "Annex L"), (violation.Rule, violation.Clause));
        }
    }

    [Fact]
    public void The_theory_covers_the_tagged_corpus()
    {
        Assert.True(TaggedFiles.Count >= 5, $"only {TaggedFiles.Count} tagged corpus files");
        Assert.Contains(TaggedFiles, row => row.Data == "tagged-structure.pdf");
    }

    [Fact]
    public void A_tree_nested_as_Annex_L_allows_reports_nothing()
    {
        // Document > [H1, P > Span, L > LI > [Lbl, LBody > P], Table > [THead > TR > TH, TBody > TR > TD > P], Figure], content in the leaves.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R 8 0 R 10 0 R 15 0 R 23 0 R"),
            Leaf("H1"),
            E("P", "9 0 R 0"),
            Leaf("Span"),
            E("L", "11 0 R"),
            E("LI", "12 0 R 13 0 R"),
            Leaf("Lbl"),
            E("LBody", "14 0 R"),
            Leaf("P"),
            E("Table", "16 0 R 19 0 R"),
            E("THead", "17 0 R"),
            E("TR", "18 0 R"),
            Leaf("TH"),
            E("TBody", "20 0 R"),
            E("TR", "21 0 R"),
            E("TD", "22 0 R"),
            Leaf("P"),
            Leaf("Figure")));

        PdfTaggedPdfValidation validation = document.ValidateTaggedPdf();

        Assert.Empty(validation.Violations);
        Assert.True(validation.IsClaimed);
        Assert.False(validation.UsesOnlyPdf17Namespace);
        Assert.Contains("ISO 32000-2 14.8.2", validation.RulesNotChecked);
    }

    [Fact]
    public void A_child_Annex_L_does_not_list_for_its_parent_is_reported_with_the_clause_and_the_element()
    {
        // Document > L > P: a list holds list items, not paragraphs.
        using PdfDocument document = PdfDocument.Open(Build("/K [6 0 R]", E("Document", "7 0 R"), E("L", "8 0 R"), Leaf("P")));

        PdfTaggedPdfRuleViolation violation = Assert.Single(document.ValidateTaggedPdf().Violations);

        Assert.Equal("ISO 32000-2 Annex L L-P", violation.Rule);
        Assert.Equal("ISO 32000-2", violation.Standard);
        Assert.Equal("Annex L", violation.Clause);
        Assert.Equal("a P element is in a L element", violation.Message);
        Assert.Equal(new CosReference(8, 0), violation.Reference);
    }

    [Fact]
    public void Content_held_directly_by_an_element_that_may_hold_none_is_reported()
    {
        using PdfDocument document = PdfDocument.Open(Build("/K [6 0 R]", E("Document", "7 0 R"), Leaf("Sect")));

        PdfTaggedPdfRuleViolation violation = Assert.Single(document.ValidateTaggedPdf().Violations);

        Assert.Equal("ISO 32000-2 Annex L Sect-content item", violation.Rule);
        Assert.Equal(new CosReference(7, 0), violation.Reference);
    }

    [Fact]
    public void Part_Div_and_NonStruct_take_the_containment_rules_of_their_parent()
    {
        // Document > [Div > Part > Span, Table > NonStruct > [TR > TD, P]]: Span is judged against Document, TR and P against Table.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R 10 0 R"),
            E("Div", "8 0 R"),
            E("Part", "9 0 R"),
            Leaf("Span"),
            E("Table", "11 0 R"),
            E("NonStruct", "12 0 R 14 0 R"),
            E("TR", "13 0 R"),
            Leaf("TD"),
            Leaf("P")));

        IReadOnlyList<PdfTaggedPdfRuleViolation> violations = document.ValidateTaggedPdf().Violations;

        // Part lists no Span at all; the P under NonStruct is not a child a Table may have.
        Assert.Equal(["ISO 32000-2 Annex L Part-Span", "ISO 32000-2 Annex L NonStruct-P"], violations.Select(violation => violation.Rule));
        Assert.Equal("a P element is in a NonStruct element, which takes the containment rules of the Table above it", violations[1].Message);
    }

    [Fact]
    public void A_child_that_may_occur_once_is_reported_the_second_time()
    {
        // Document > [Sect > [H, H], Table > [THead, THead, TBody]]
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R 10 0 R"),
            E("Sect", "8 0 R 9 0 R"),
            Leaf("H"),
            Leaf("H"),
            E("Table", "11 0 R 12 0 R 13 0 R"),
            E("THead", string.Empty),
            E("THead", string.Empty),
            E("TBody", string.Empty)));

        IReadOnlyList<PdfTaggedPdfRuleViolation> violations = document.ValidateTaggedPdf().Violations;

        Assert.Equal(["ISO 32000-2 Annex L Sect-H", "ISO 32000-2 Annex L Table-THead"], violations.Select(violation => violation.Rule));
        Assert.Equal([new CosReference(9, 0), new CosReference(12, 0)], violations.Select(violation => violation.Reference!));
        Assert.Equal("a Sect element has more than one H", violations[0].Message);
    }

    [Fact]
    public void The_structure_tree_root_holds_exactly_one_Document()
    {
        using PdfDocument two = PdfDocument.Open(Build("/K [6 0 R 7 0 R]", E("Document", string.Empty), E("Document", string.Empty)));
        using PdfDocument none = PdfDocument.Open(Build("/K [6 0 R]", E("Sect", string.Empty)));

        Assert.Equal(["ISO 32000-2 Annex L StructTreeRoot-Document"], two.ValidateTaggedPdf().Violations.Select(violation => violation.Rule));
        Assert.Equal(
            [("ISO 32000-2 Annex L StructTreeRoot-Sect", "a Sect element is a child of the structure tree root"), ("ISO 32000-2 Annex L StructTreeRoot-Document", "the structure tree root has no Document element")],
            none.ValidateTaggedPdf().Violations.Select(violation => (violation.Rule, violation.Message)));
    }

    [Fact]
    public void An_element_role_mapped_into_the_PDF_2_0_namespace_nests_as_the_type_it_is_mapped_to()
    {
        // Document > L > Para, where Para of a custom namespace is role mapped to P of the PDF 2.0 namespace.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R] /Namespaces [5 0 R 9 0 R]",
            E("Document", "7 0 R"),
            E("L", "8 0 R"),
            "<< /Type /StructElem /S /Para /NS 9 0 R /Pg 3 0 R /K [0] >>",
            "<< /Type /Namespace /NS (urn:example:custom) /RoleMapNS << /Para [/P 5 0 R] >> >>"));

        Assert.Equal(["ISO 32000-2 Annex L L-P"], document.ValidateTaggedPdf().Violations.Select(violation => violation.Rule));
    }

    [Fact]
    public void A_child_allowed_only_in_a_parent_used_at_the_grouping_level_is_not_reported()
    {
        // Document > Link > DocumentFragment: "shall not occur unless the parent element is used as a grouping level element".
        using PdfDocument document = PdfDocument.Open(Build("/K [6 0 R]", E("Document", "7 0 R"), E("Link", "8 0 R"), E("DocumentFragment", string.Empty)));

        PdfTaggedPdfValidation validation = document.ValidateTaggedPdf();

        Assert.Empty(validation.Violations);
        Assert.Contains(validation.RulesNotChecked, rule => rule.StartsWith("ISO 32000-2 Annex L", StringComparison.Ordinal));
    }

    [Fact]
    public void MathML_inside_a_Formula_is_outside_the_containment_table()
    {
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R] /Namespaces [5 0 R 10 0 R]",
            E("Document", "7 0 R"),
            E("Formula", "8 0 R"),
            "<< /Type /StructElem /S /math /NS 10 0 R /K [9 0 R] >>",
            "<< /Type /StructElem /S /mi /NS 10 0 R /Pg 3 0 R /K [0] >>",
            "<< /Type /Namespace /NS (http://www.w3.org/1998/Math/MathML) >>"));

        Assert.Empty(document.ValidateTaggedPdf().Violations);
    }

    [Fact]
    public void A_ruby_or_warichu_assembly_out_of_order_is_reported()
    {
        // Document > P > [Ruby > [RB, RT], Ruby > [RB, RP, RT, RP], Ruby > [RT, RB], Warichu > [WP, WT, WP], Warichu > [WP, WT]]
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R"),
            E("P", "8 0 R 11 0 R 16 0 R 19 0 R 23 0 R"),
            E("Ruby", "9 0 R 10 0 R"),
            Leaf("RB"),
            Leaf("RT"),
            E("Ruby", "12 0 R 13 0 R 14 0 R 15 0 R"),
            Leaf("RB"),
            Leaf("RP"),
            Leaf("RT"),
            Leaf("RP"),
            E("Ruby", "17 0 R 18 0 R"),
            Leaf("RT"),
            Leaf("RB"),
            E("Warichu", "20 0 R 21 0 R 22 0 R"),
            Leaf("WP"),
            Leaf("WT"),
            Leaf("WP"),
            E("Warichu", "24 0 R 25 0 R"),
            Leaf("WP"),
            Leaf("WT")));

        IReadOnlyList<PdfTaggedPdfRuleViolation> violations = document.ValidateTaggedPdf().Violations;

        Assert.Equal(["ISO 32000-2 14.8.4.7.3", "ISO 32000-2 14.8.4.7.3"], violations.Select(violation => violation.Rule));
        Assert.Equal([new CosReference(16, 0), new CosReference(23, 0)], violations.Select(violation => violation.Reference!));
        Assert.Equal("a Ruby element's children (RT, RB) are not RB followed by RT, or by RP, RT and RP", violations[0].Message);
    }

    [Fact]
    public void H_and_numbered_headings_in_one_Document_are_reported_once_on_the_Document()
    {
        // Document > [H, H2, H3, DocumentFragment > H1]: the fragment's own headings are all numbered.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R 8 0 R 9 0 R 10 0 R"),
            Leaf("H"),
            Leaf("H2"),
            Leaf("H3"),
            E("DocumentFragment", "11 0 R"),
            Leaf("H1")));

        PdfTaggedPdfRuleViolation violation = Assert.Single(document.ValidateTaggedPdf().Violations);

        Assert.Equal(("ISO 32000-2 14.8.4.3", "14.8.4.3", new CosReference(6, 0)), (violation.Rule, violation.Clause, violation.Reference));
    }

    [Fact]
    public void A_type_that_resolves_to_no_standard_type_and_an_undeclared_namespace_are_reported()
    {
        // Document > [Chapter (no role map), P in a namespace missing from Namespaces]
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R 8 0 R"),
            "<< /Type /StructElem /S /Chapter /NS 5 0 R /K [] >>",
            "<< /Type /StructElem /S /P /NS 9 0 R /Pg 3 0 R /K [0] >>",
            Pdf20));

        IReadOnlyList<PdfTaggedPdfRuleViolation> violations = document.ValidateTaggedPdf().Violations;

        Assert.Equal(["ISO 32000-2 14.8.4.1", "ISO 32000-2 14.8.6.2"], violations.Select(violation => violation.Rule));
        Assert.Equal("the structure type Chapter of the namespace http://iso.org/pdf2/ssn is not a standard structure type and is not role mapped to one", violations[0].Message);
        Assert.Equal(new CosReference(8, 0), violations[1].Reference);
    }

    [Fact]
    public void A_document_that_is_not_marked_or_has_no_structure_tree_is_not_tagged()
    {
        using PdfDocument unmarked = PdfDocument.Open(new TestPdf { Header = "%PDF-2.0", TrailerEntries = "/ID [<00> <00>]" }.Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 612 792] >>",
            "<< /Type /StructTreeRoot /K [] >>"));
        using PdfDocument untagged = PdfDocument.Open(TestPdf.OnePage(string.Empty));

        PdfTaggedPdfValidation first = unmarked.ValidateTaggedPdf();
        PdfTaggedPdfValidation second = untagged.ValidateTaggedPdf();

        Assert.False(first.IsClaimed);
        Assert.Equal(["ISO 32000-2 14.8.1"], first.Violations.Select(violation => violation.Rule));
        Assert.Null(first.Violations[0].Reference);
        Assert.Equal(["ISO 32000-2 14.8.1", "ISO 32000-2 14.7.2"], second.Violations.Select(violation => violation.Rule));
        Assert.False(second.UsesOnlyPdf17Namespace);
    }

    [Fact]
    public void Attributes_that_are_not_inheritable_are_reported_on_element_types_they_do_not_apply_to()
    {
        // Document > [Table > TR > [TH, TD], P, L]; the class C1 puts a Table Summary on the P.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R] /ClassMap << /C1 << /O /Table /Summary (Totals) >> >>",
            E("Document", "7 0 R 11 0 R 12 0 R"),
            E("Table", "8 0 R", "/A << /O /Table /Summary (Totals) >>"),
            E("TR", "9 0 R 10 0 R"),
            Leaf("TH", "/A [<< /O /Table /Scope /Column /RowSpan 2 >> << /O /Layout /Width 40 /BlockAlign /Middle >>]"),
            Leaf("TD", "/A << /O /Table /Scope /Row /ColSpan 2 /Headers [(h)] >>"),
            Leaf("P", "/C /C1 /A [<< /O /Layout /Width 40 /TextAlign /Center >> << /O /List /ListNumbering /Decimal /ContinuedList true >> << /O /NSO /NS 5 0 R /Scope /Row >>]"),
            E("L", string.Empty, "/A [<< /O /List /ContinuedList true >> << /O /PrintField /Role /cb >> << /O /Artifact /Type /Pagination >>]")));

        IReadOnlyList<PdfTaggedPdfRuleViolation> violations = document.ValidateTaggedPdf().Violations;

        Assert.Equal(
            [
                ("ISO 32000-2 14.8.5.7", "the Table attribute Scope is on a TD element; it applies only to TH", 10),
                ("ISO 32000-2 14.8.5.4.3", "the Layout attribute Width is on a P element; it applies only to Figure, Form, Formula, Table, TH, TD", 11),
                ("ISO 32000-2 14.8.5.5", "the List attribute ContinuedList is on a P element; it applies only to L", 11),
                ("ISO 32000-2 14.8.5.7", "the Table attribute Summary is on a P element; it applies only to Table", 11),
                ("ISO 32000-2 14.8.5.6", "the PrintField attribute Role is on a L element; it applies only to Form", 12),
                ("ISO 32000-2 14.8.5.8", "the Artifact attribute Type is on a L element; it applies only to Artifact", 12),
            ],
            violations.Select(violation => (violation.Rule, violation.Message, violation.Reference!.ObjectNumber)));
    }

    [Fact]
    public void A_document_of_PDF_1_7_elements_alone_is_held_to_no_containment_table()
    {
        // Document > L > P without a namespace, Para role mapped to P: Annex L is about the PDF 2.0 namespace, and ISO/TS 32005 5.2 exempts the file.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R] /RoleMap << /Para /P >>",
            E("Document", "7 0 R", pdf20: false),
            E("L", "8 0 R 9 0 R", pdf20: false),
            Leaf("P", pdf20: false),
            Leaf("Para", pdf20: false)));

        PdfTaggedPdfValidation tagged = document.ValidateTaggedPdf();
        PdfTaggedPdfValidation inclusion = document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion);

        Assert.True(tagged.UsesOnlyPdf17Namespace);
        Assert.Empty(tagged.Violations);
        Assert.Equal(PdfTaggedPdfConformance.NamespaceInclusion, inclusion.Conformance);
        Assert.False(inclusion.IsClaimed);
        Assert.True(inclusion.UsesOnlyPdf17Namespace);
        Assert.Empty(inclusion.Violations);
    }

    [Fact]
    public void Namespace_inclusion_needs_a_PDF_2_0_file_even_for_PDF_1_7_elements_alone()
    {
        using PdfDocument document = PdfDocument.Open(new TestPdf { Header = "%PDF-1.7" }.Build(
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 612 792] /StructParents 0 >>",
            "<< /Type /StructTreeRoot /K [5 0 R] >>",
            "<< /Type /StructElem /S /Document /K [] >>"));

        Assert.Empty(document.ValidateTaggedPdf(PdfTaggedPdfConformance.TaggedPdf).Violations);
        PdfTaggedPdfRuleViolation violation = Assert.Single(document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion).Violations);
        Assert.Equal(("ISO/TS 32005 5.1", "ISO/TS 32005", "5.1"), (violation.Rule, violation.Standard, violation.Clause));
    }

    [Fact]
    public void Elements_of_the_PDF_1_7_namespace_among_PDF_2_0_elements_are_judged_by_namespace_inclusion_only()
    {
        // Document (2.0) > Sect (no namespace) > Em (2.0): Annex L says nothing about the Sect; ISO/TS 32005 wants it in the PDF 2.0
        // namespace (5.3) and its Table 5 lists no Em in a Sect.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R"),
            E("Sect", "8 0 R", pdf20: false),
            Leaf("Em")));

        PdfTaggedPdfValidation tagged = document.ValidateTaggedPdf();
        PdfTaggedPdfValidation inclusion = document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion);

        Assert.Empty(tagged.Violations);
        Assert.False(tagged.UsesOnlyPdf17Namespace);
        Assert.Equal(
            [("ISO/TS 32005 5.3", "5.3", 7), ("ISO/TS 32005 7.2 Sect-Em", "7.2", 8)],
            inclusion.Violations.Select(violation => (violation.Rule, violation.Clause, violation.Reference!.ObjectNumber)));
        Assert.All(inclusion.Violations, violation => Assert.Equal("ISO/TS 32005", violation.Standard));
    }

    [Fact]
    public void The_types_only_the_PDF_1_7_namespace_defines_nest_by_Table_5()
    {
        // Document > [TOC > [TOCI > Reference, P], Art > Art]: TOC, TOCI, Reference and Art are PDF 1.7 elements Table 5 adds to Annex L.
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R]",
            E("Document", "7 0 R 11 0 R"),
            E("TOC", "8 0 R 10 0 R", pdf20: false),
            E("TOCI", "9 0 R", pdf20: false),
            Leaf("Reference", pdf20: false),
            Leaf("P"),
            E("Art", "12 0 R", pdf20: false),
            E("Art", string.Empty, pdf20: false)));

        Assert.Empty(document.ValidateTaggedPdf().Violations);
        Assert.Equal(
            [("ISO/TS 32005 7.2 TOC-P", 10), ("ISO/TS 32005 7.2 Art-Art", 12)],
            document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion).Violations.Select(violation => (violation.Rule, violation.Reference!.ObjectNumber)));
    }

    [Fact]
    public void A_PDF_2_0_type_without_its_namespace_and_a_custom_type_without_any_are_reported_by_namespace_inclusion()
    {
        // Document (2.0) > [Aside (no namespace), Chapter (no namespace, role mapped to Sect), Box (explicit PDF 1.7 namespace, mapped to Art)]
        using PdfDocument document = PdfDocument.Open(Build(
            "/K [6 0 R] /Namespaces [5 0 R 10 0 R] /RoleMap << /Chapter /Sect >>",
            E("Document", "7 0 R 8 0 R 9 0 R"),
            E("Aside", string.Empty, pdf20: false),
            E("Chapter", string.Empty, pdf20: false),
            "<< /Type /StructElem /S /Box /NS 10 0 R /K [] >>",
            "<< /Type /Namespace /NS (http://iso.org/pdf/ssn) /RoleMapNS << /Box /Art >> >>"));

        IReadOnlyList<PdfTaggedPdfRuleViolation> inclusion = document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion).Violations;

        Assert.Equal(["ISO 32000-2 14.8.4.1"], document.ValidateTaggedPdf().Violations.Select(violation => violation.Rule));
        Assert.Equal(
            [("ISO 32000-2 14.8.4.1", 7), ("ISO/TS 32005 5.4", 7), ("ISO/TS 32005 5.6", 8), ("ISO/TS 32005 5.3", 8)],
            inclusion.Select(violation => (violation.Rule, violation.Reference!.ObjectNumber)));
        Assert.Equal("the custom structure type Chapter has no explicit namespace", inclusion[2].Message);
    }

    [Fact]
    public void A_file_that_declares_ISO_TS_32005_is_checked_against_it_by_default()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("declarations.pdf"));

        PdfTaggedPdfValidation validation = document.ValidateTaggedPdf();

        Assert.Contains(document.Declarations, declaration => declaration.ConformsTo == PdfDeclaration.StructureNamespaceInclusion);
        Assert.Equal(PdfTaggedPdfConformance.NamespaceInclusion, validation.Conformance);
        Assert.True(validation.IsClaimed);
        Assert.Equal(PdfTaggedPdfConformance.TaggedPdf, document.ValidateTaggedPdf(PdfTaggedPdfConformance.TaggedPdf).Conformance);
    }

    [Fact]
    public void Validation_changes_nothing_and_refuses_an_undefined_conformance()
    {
        using PdfDocument document = PdfDocument.Open(Build("/K [6 0 R]", E("Document", "7 0 R"), E("L", "8 0 R"), Leaf("P")));
        using var before = new MemoryStream();
        document.Save(before);

        _ = document.ValidateTaggedPdf();
        _ = document.ValidateTaggedPdf(PdfTaggedPdfConformance.NamespaceInclusion);

        using var after = new MemoryStream();
        document.Save(after);
        Assert.Equal(before.ToArray(), after.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ValidateTaggedPdf((PdfTaggedPdfConformance)7));
    }

    [Fact]
    public void The_containment_table_has_the_cells_of_Annex_L_and_Table_5()
    {
        static StructureOccurrence Cell(string parent, string child) => StructureNestingTable.Get(
            parent == "StructTreeRoot" ? StructureNestingTable.StructTreeRoot : StructureNestingTable.IndexOf(parent),
            child == "content item" ? StructureNestingTable.ContentItem : StructureNestingTable.IndexOf(child));

        Assert.Equal(54, StructureNestingTable.Count);
        Assert.Equal(-1, StructureNestingTable.IndexOf("Chapter"));
        Assert.Equal(StructureNestingTable.IndexOf("H1"), StructureNestingTable.IndexOf("H12"));
        Assert.Equal("Hn", StructureNestingTable.Name(StructureNestingTable.IndexOf("H3")));

        // Annex L, Table L.2.
        Assert.Equal(StructureOccurrence.ExactlyOnce, Cell("StructTreeRoot", "Document"));
        Assert.Equal(StructureOccurrence.Never, Cell("StructTreeRoot", "Sect"));
        Assert.Equal(StructureOccurrence.Any, Cell("Document", "Document"));
        Assert.Equal(StructureOccurrence.AtMostOnce, Cell("Document", "H"));
        Assert.Equal(StructureOccurrence.Never, Cell("Document", "content item"));
        Assert.Equal(StructureOccurrence.ByDescription, Cell("Part", "P"));
        Assert.Equal(StructureOccurrence.Never, Cell("Part", "Span"));
        Assert.Equal(StructureOccurrence.ByDescription, Cell("NonStruct", "content item"));
        Assert.Equal(StructureOccurrence.Never, Cell("Div", "content item"));
        Assert.Equal(StructureOccurrence.NeverUnlessGrouping, Cell("Link", "DocumentFragment"));
        Assert.Equal(StructureOccurrence.Ruby, Cell("Ruby", "RB"));
        Assert.Equal(StructureOccurrence.Warichu, Cell("Warichu", "WT"));
        Assert.Equal(StructureOccurrence.Any, Cell("Table", "TR"));
        Assert.Equal(StructureOccurrence.AtMostOnce, Cell("Table", "THead"));
        Assert.Equal(StructureOccurrence.AtMostOnce, Cell("Table", "Caption"));
        Assert.Equal(StructureOccurrence.Never, Cell("Table", "TD"));
        Assert.Equal(StructureOccurrence.Any, Cell("LI", "LBody"));
        Assert.Equal(StructureOccurrence.Never, Cell("L", "P"));
        Assert.Equal(StructureOccurrence.Any, Cell("P", "content item"));

        // The two cells taken from the matrix attached to ISO 32000-2 (errata of July 2024).
        Assert.Equal(StructureOccurrence.Any, Cell("P", "Table"));
        Assert.Equal(StructureOccurrence.Any, Cell("WP", "Figure"));

        // ISO/TS 32005 Table 5: the types only the PDF 1.7 namespace defines.
        Assert.Equal(StructureOccurrence.Any, Cell("TOC", "TOCI"));
        Assert.Equal(StructureOccurrence.Never, Cell("TOC", "P"));
        Assert.Equal(StructureOccurrence.AtMostOnce, Cell("TOC", "Caption"));
        Assert.Equal(StructureOccurrence.Never, Cell("Art", "Art"));
        Assert.Equal(StructureOccurrence.Any, Cell("Document", "Art"));
        Assert.Equal(StructureOccurrence.Any, Cell("Private", "content item"));
        Assert.Equal(StructureOccurrence.NeverUnlessGrouping, Cell("Note", "DocumentFragment"));
        Assert.Equal(StructureOccurrence.Any, Cell("P", "Quote"));
    }

    [Fact]
    public void The_nesting_check_a_PDF_UA_check_shares_names_the_parent_the_row_that_decided_and_the_child()
    {
        // Document > Div > [H3, H, H]: the Div takes Document's row, which allows one H.
        using PdfDocument document = PdfDocument.Open(Build("/K [6 0 R]", E("Document", "7 0 R"), E("Div", "8 0 R 9 0 R 10 0 R"), Leaf("H3"), Leaf("H"), Leaf("H")));
        PdfStructureTreeRoot root = document.StructureTree!;

        StructureNestingFinding finding = Assert.Single(StructureNestingValidator.Check(root, StructureNestingScope.Pdf17AndPdf20));

        Assert.Equal((StructureNestingKind.TooMany, "Div", "Document", "H", true), (finding.Kind, finding.Parent, finding.EffectiveParent, finding.Child, finding.BothPdf20));
        Assert.Equal(new CosReference(10, 0), finding.Reference);
        Assert.False(StructureNestingValidator.UsesOnlyPdf17(root));
    }

    private static bool IsTagged(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));
        return document.MarkInfo.Marked && document.StructureTree is not null;
    }

    /// <summary>A one-page PDF 2.0 tagged file: object 5 the PDF 2.0 namespace (declared unless the root names its own), then the elements as 6, 7, and so on.</summary>
    private static byte[] Build(string rootEntries, params string[] elements) =>
        TaggedPdf.Build(rootEntries.Contains("/Namespaces", StringComparison.Ordinal) ? rootEntries : rootEntries + " /Namespaces [5 0 R]", [Pdf20, .. elements]);

    /// <summary>A structure element with element kids, in the PDF 2.0 namespace or in none.</summary>
    private static string E(string type, string kids, string entries = "", bool pdf20 = true) =>
        $"<< /Type /StructElem /S /{type}{(pdf20 ? " /NS 5 0 R" : string.Empty)} /K [{kids}] {entries} >>";

    /// <summary>A structure element holding content (a marked-content sequence of the page).</summary>
    private static string Leaf(string type, string entries = "", bool pdf20 = true) => E(type, "0", "/Pg 3 0 R " + entries, pdf20);
}
