using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Layout;

/// <summary>The layout tree of untagged pages, detected from geometry: blocks, columns, paragraphs, reading order and running artifacts.</summary>
public sealed class LayoutDetectionTests
{
    [Fact]
    public void An_untagged_two_column_page_yields_the_tree_of_its_tagged_twin()
    {
        using PdfDocument tagged = PdfDocument.Open(Corpus.Path("layout-two-column-tagged.pdf"));
        using PdfDocument untagged = PdfDocument.Open(Corpus.Path("layout-two-column-untagged.pdf"));

        LayoutTree expected = tagged.ExtractLayout();
        LayoutTree detected = untagged.ExtractLayout();

        Assert.Equal(Shape(expected.Root), Shape(detected.Root));
        Assert.Equal(4, detected.Root.Children.Count);
        Assert.False(expected.Pages[0].IsDetected);
        Assert.True(detected.Pages[0].IsDetected);
    }

    [Fact]
    public void A_three_column_page_reads_its_full_width_title_first_then_the_columns_left_to_right()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-three-column.pdf"));

        LayoutTree tree = document.ExtractLayout();

        string[] firstPage = [.. tree.Root.Children.Where(static node => node.Extents[0].Page.PageIndex == 0).Select(static node => node.Text)];
        Assert.Equal(
            [
                "Three Columns Under One Title",
                "Column one opens page 1 with\na first paragraph of three\nshort lines.",
                "Its second paragraph follows\nright after the first one\nand closes the column.",
                "Column two opens page 1 with\na first paragraph of three\nshort lines.",
                "Its second paragraph follows\nright after the first one\nand closes the column.",
                "Column three opens page 1 with\na first paragraph of three\nshort lines.",
                "Its second paragraph follows\nright after the first one\nand closes the column.",
            ],
            firstPage);
        // The 18-point title over 9-point columns is a heading; the rest are paragraphs.
        Assert.Equal(1, Assert.IsType<LayoutHeading>(tree.Root.Children[0]).Level);
        Assert.All(tree.Root.Children.Skip(1), static node => Assert.Equal(LayoutNodeKind.Paragraph, node.Kind));
        Assert.Equal(19, tree.Root.Children.Count);
    }

    [Fact]
    public void Running_headers_and_footers_repeated_on_every_page_are_marked_as_artifacts()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-three-column.pdf"));

        LayoutTree tree = document.ExtractLayout();

        Assert.DoesNotContain(tree.Root.Children, static node => node.Text.Contains("Broadside Quarterly", StringComparison.Ordinal)
            || node.Text.Contains("Issue 7", StringComparison.Ordinal) || node.Text.StartsWith("Page ", StringComparison.Ordinal));
        foreach (LayoutPage page in tree.Pages)
        {
            string artifacts = string.Concat(page.Text.Glyphs
                .Where(static glyph => (glyph.Flags & TextGlyphFlags.Artifact) != 0)
                .Select(glyph => page.Text.GetGlyphText(glyph).ToString()));
            Assert.Equal($"BroadsideQuarterlyIssue7Page{page.PageIndex + 1}", artifacts.Replace(" ", string.Empty, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void One_page_alone_has_no_running_artifacts()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-three-column.pdf"));

        LayoutTree tree = document.Pages[1].ExtractLayout();

        Assert.Equal("Broadside Quarterly", tree.Root.Children[0].Text);
        Assert.Equal("Issue 7", tree.Root.Children[1].Text);
        Assert.Equal("Page 2", tree.Root.Children[^1].Text);
    }

    [Fact]
    public void Detection_can_be_turned_off_or_run_over_tagged_pages()
    {
        using PdfDocument untagged = PdfDocument.Open(Corpus.Path("layout-two-column-untagged.pdf"));
        using PdfDocument tagged = PdfDocument.Open(Corpus.Path("layout-two-column-tagged.pdf"));

        LayoutTree none = untagged.ExtractLayout(new LayoutOptions().WithDetection(LayoutDetection.None));
        LayoutTree all = tagged.ExtractLayout(new LayoutOptions().WithDetection(LayoutDetection.AllPages));

        Assert.Empty(none.Root.Children);
        Assert.False(none.Pages[0].IsDetected);
        Assert.True(all.Pages[0].IsDetected);
        Assert.Equal(Shape(untagged.ExtractLayout().Root), Shape(all.Root));
        Assert.All(all.Root.Children, static node => Assert.Null(node.StructureElement));
    }

    [Fact]
    public void Detection_is_deterministic()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-three-column.pdf"));

        Assert.Equal(Shape(document.ExtractLayout().Root), Shape(document.ExtractLayout().Root));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(3000)]
    public void A_date_set_a_few_points_before_a_long_description_is_its_own_column(int words)
    {
        // Issue 754 upstream: the descriptions start 5 points after the dates, too little for a gutter, but every row changes from a date to
        // text there. Fuzz finding (layout-detection, run 50101753899): with thousands of words in each row's description, judging
        // each gap between two words by reading every word of every row took seconds; each column is now swept once.
        string description = string.Concat(Enumerable.Repeat("word ", words));
        var content = new System.Text.StringBuilder();
        string[] dates = ["2024-01-05", "2024-01-12", "2024-01-19", "2024-01-26"];
        for (int row = 0; row < dates.Length; row++)
        {
            int y = 700 - (row * 14);
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 10 Tf 20 {y} Td ({row + 1}.50) Tj ET\n");
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 10 Tf 72 {y} Td ({dates[row]}) Tj ET\n");
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 10 Tf 125 {y} Td ({description}) Tj ET\n");
        }

        string text = content.ToString();
        byte[] file = new XRay.Pdf.Tests.Document.TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {128 + (words * 30)} 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {text.Length} >>\nstream\n{text}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        using PdfDocument document = PdfDocument.Open(file);

        LayoutTable table = Assert.Single(document.ExtractLayout().Tables);
        GeometryLayout detector = GeometryLayout.Rent();
        long steps = detector.KindGutterSteps;
        GeometryLayout.Return(detector);

        // Each word of the table is swept and judged once per column it lies in (three columns), whatever the number of words.
        Assert.InRange(steps, 1, 3 * 2 * 4 * (words + 2));
        IReadOnlyList<IReadOnlyList<string>> grid = table.ToGrid();
        Assert.Equal(4, grid.Count);
        Assert.All(grid, static row => Assert.Equal(3, row.Count));
        Assert.Equal(["1.50", "2024-01-05", description.Trim()], grid[0].Select(static cell => cell.Trim()));
    }

    [Fact]
    public void A_region_whose_bands_all_share_columns_is_not_cut_again_and_again()
    {
        // Fuzz finding (layout-detection, run 48654281359): the bands of this page all had the same columns, so they went back
        // together as the whole region, which was cut again columns first, failed the table and column searches again, and so on
        // to the depth limit: 64 table searches over the same fragments, a timeout with a long heading row in them.
        string content = string.Join('\n', new[]
        {
            "BT /F2 16 Tf 72 740 Td (Detected Tables) Tj ET",
            "BT /F2 16 Tf 155.552 740 Td ( 662 m) Tj ET",
            "BT /F2 16 Tf 205.36 740 Td ( 352 572 l S 432 680 m) Tj ET",
            "BT /F1 10 Tf 77 727 Td (Part 12) Tj ET",
            "BT /F1 10 Tf 257 727 Td (36) Tj ET",
            "BT /F1 10 Tf 83.67 712 Td (is page tests table detection from ruling lines and from) Tj ET",
            "BT /F1 10 Tf 77 709 Td (Part 13) Tj ET",
            "BT /F1 10 Tf 72 700 Td (aligned white space, with merged cells and header rows.) Tj ET",
            "BT /F1 10 Tf 277 595 Td (150) Tj ET",
            "BT /F1 10 Tf 357 595 Td (160) Tj ET",
            "BT /F1 10 Tf 357 577 Td (390) Tj ET",
        });
        byte[] file = new XRay.Pdf.Tests.Document.TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        using PdfDocument document = PdfDocument.Open(file);

        LayoutTree tree = document.ExtractLayout(new LayoutOptions().WithDetection(LayoutDetection.AllPages));
        GeometryLayout detector = GeometryLayout.Rent();
        int depth = detector.DeepestCut;
        GeometryLayout.Return(detector);

        Assert.True(tree.Pages[0].IsDetected);
        Assert.InRange(depth, 0, 4);
    }

    /// <summary>The node kinds and texts of a subtree, depth first.</summary>
    private static string Shape(LayoutNode node) =>
        $"{node.Kind}[{node.Text.Replace('\n', '|')}]({string.Join(", ", node.Children.Select(Shape))})";
}
