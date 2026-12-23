using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// Tables as dense grids and CSV: RFC 4180 quoting, spans repeated or in their first cell only, ragged rows padded,
/// nested tables flattened, and a table split over pages written once without the header its later parts repeat.
/// </summary>
public sealed class TableCsvTests
{
    [Fact]
    public void Fields_holding_the_delimiter_or_a_quotation_mark_are_quoted_and_line_breaks_fold_to_a_space()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", Table(
            Row(Cell("TH", "Name"), Cell("TH", "Comment")),
            Row(Cell("TD", "Smith, Jane"), Cell("TD", "Said \"yes\"")),
            Row(Cell("TD", "Ito"), Cell("TD", "first line\nsecond line"))))));
        LayoutTable table = SingleTable(document);

        Assert.Equal("Name,Comment\r\n\"Smith, Jane\",\"Said \"\"yes\"\"\"\r\nIto,first line second line\r\n", table.ToCsv());
        Assert.Equal(
            "Name;Comment\nSmith, Jane;\"Said \"\"yes\"\"\"\nIto;first line second line\n",
            table.ToCsv(new CsvSaveOptions().WithDelimiter(';').WithNewLine("\n")));
    }

    [Fact]
    public void Spans_are_repeated_or_left_empty_after_their_first_cell()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", Table(
            Row(Cell("TH", "Name", "/A << /O /Table /RowSpan 2 >>"), Cell("TH", "Half", "/A << /O /Table /ColSpan 2 >>")),
            Row(Cell("TH", "Q1"), Cell("TH", "Q2")),
            Row(Cell("TD", "Alpha"), Cell("TD", "1"), Cell("TD", "2"))))));
        LayoutTable table = SingleTable(document);

        Assert.Equal("Name,Half,\r\n,Q1,Q2\r\nAlpha,1,2\r\n", table.ToCsv());
        Assert.Equal("Name,Half,Half\r\nName,Q1,Q2\r\nAlpha,1,2\r\n", table.ToCsv(new CsvSaveOptions().WithSpans(CsvSpanMode.Repeat)));
        Assert.Equal("Alpha,1,2\r\n", table.ToCsv(new CsvSaveOptions().WithHeader(false)));
        Assert.Equal([["Name", "Half", "Half"], ["Name", "Q1", "Q2"], ["Alpha", "1", "2"]], table.ToGrid(CsvSpanMode.Repeat));
        Assert.Equal([["Name", "Half", ""], ["", "Q1", "Q2"], ["Alpha", "1", "2"]], table.ToGrid());
    }

    [Fact]
    public void Ragged_rows_are_padded_and_the_grid_is_built_again_on_each_call()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", Table(
            Row(Cell("TD", "a"), Cell("TD", "b"), Cell("TD", "c")),
            Row(Cell("TD", "d"))))));
        LayoutTable table = SingleTable(document);

        Assert.Equal("a,b,c\r\nd,,\r\n", table.ToCsv());
        Assert.NotSame(table.ToGrid(), table.ToGrid());
    }

    [Fact]
    public void A_table_inside_a_cell_is_flattened_into_its_text_and_not_listed_on_its_own()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", Table(
            Row(Cell("TH", "Key"), Cell("TH", "Value")),
            Row(Cell("TD", "inner"), new Element("TD", Table(Row(Cell("TD", "x"), Cell("TD", "y")), Row(Cell("TD", "z"), Cell("TD", "w")))))))));

        LayoutTree tree = document.ExtractLayout();

        LayoutTable table = Assert.Single(tree.Tables);
        Assert.Equal("Key,Value\r\ninner,x y z w\r\n", table.ToCsv());
    }

    [Fact]
    public void A_table_with_no_columns_writes_nothing()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", new Element("Table"), new Element("P", new Run("After.")))));

        LayoutTree tree = document.ExtractLayout();

        foreach (LayoutTable table in tree.Tables)
        {
            Assert.Equal(0, table.ColumnCount);
            Assert.Empty(table.ToGrid());
            Assert.Equal(string.Empty, table.ToCsv());
        }
    }

    [Fact]
    public void A_table_split_over_pages_is_listed_once_and_written_whole()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-tables.pdf"));

        LayoutTree tree = document.ExtractLayout();

        // Page 1 holds two tables; the table of pages 2 and 3 is one logical table, listed as its first part.
        Assert.Equal(3, tree.Tables.Count);
        LayoutTable split = tree.Tables[2];
        Assert.NotNull(split.NextPart);
        Assert.DoesNotContain(split.NextPart, tree.Tables);
        string[] records = split.ToCsv().Split("\r\n");
        Assert.Equal(18, records.Length);
        Assert.Equal("Item,Qty,Price", records[0]);
        Assert.Equal("Part 01,3,1.25", records[1]);
        Assert.Equal("Part 12,36,15.00", records[12]);
        Assert.Equal("Part 16,48,20.00", records[16]);
        Assert.Equal(string.Empty, records[17]);

        // Called on the later part, the grid starts there.
        Assert.Equal("Part 12,36,15.00", split.NextPart.ToCsv().Split("\r\n")[0]);
    }

    [Fact]
    public void A_header_repeated_on_the_next_page_is_written_once()
    {
        string folder = Path.Combine(Corpus.Directory, "borderless-tables");
        using PdfDocument document = PdfDocument.Open(Path.Combine(folder, "bank-statement-two-pages.pdf"));

        LayoutTree tree = document.ExtractLayout();

        LayoutTable table = Assert.Single(tree.Tables);
        Assert.NotNull(table.NextPart);
        string csv = table.ToCsv();
        Assert.Equal(File.ReadAllText(Path.Combine(folder, "bank-statement-two-pages.csv")), csv);
        Assert.Single(csv.Split("\r\n"), static record => record.StartsWith("Date,", StringComparison.Ordinal));
    }

    [Fact]
    public void Options_reject_what_would_break_the_records()
    {
        var options = new CsvSaveOptions();

        Assert.Equal((',', CsvSpanMode.FirstCellOnly, true, "\r\n"), (options.Delimiter, options.Spans, options.IncludeHeader, options.NewLine));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithDelimiter('"'));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithDelimiter('\n'));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithSpans((CsvSpanMode)7));
        Assert.Throws<ArgumentException>(() => options.WithNewLine(string.Empty));
        Assert.Throws<ArgumentException>(() => options.WithNewLine(","));
        Assert.Equal('\t', options.WithDelimiter('\t').Delimiter);
        Assert.Equal(',', options.Delimiter);
    }

    private static LayoutTable SingleTable(PdfDocument document)
    {
        LayoutTree tree = document.ExtractLayout();
        Assert.Empty(document.Diagnostics);
        return Assert.Single(tree.Tables);
    }

    private static Element Table(params Element[] rows) => new("Table", rows);

    private static Element Row(params Element[] cells) => new("TR", cells);

    private static Element Cell(string type, string text, string entries = "") => new(type, new Run(text)) { Entries = entries };
}
