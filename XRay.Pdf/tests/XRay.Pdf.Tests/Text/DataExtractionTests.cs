using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using XRay.Pdf.Tests.Content;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>
/// Rule- and template-based data extraction: label, region and table rules, anchors under a shifted layout, ambiguous
/// and missing values, rotated pages, the template's JSON form and the results of the <c>tests/Corpus/data-extraction/</c> files.
/// ISO 32000-2 §9.10, §14.8.2.5, §7.7.3.3 and §14.8.4.8.3.
/// </summary>
public sealed class DataExtractionTests
{
    private static string Folder => Path.Combine(Corpus.Directory, "data-extraction");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A template for invoice layout A: labels with values on the right, the "Bill To" block below its anchor, the line items.</summary>
    private static ExtractionTemplate InvoiceA => new("Invoice A",
    [
        new LabelRule("InvoiceNumber", "Invoice No.:"),
        new LabelRule("IssueDate", new Regex(@"(?<!Due )Date:", RegexOptions.IgnoreCase)) { ValuePattern = new Regex(@"\d{4}-\d{2}-\d{2}") },
        new LabelRule("DueDate", "Due Date:"),
        new LabelRule("Total", "Total Due") { ValuePattern = new Regex(@"\d[\d,]*\.\d{2}") },
        new RegionRule("BillTo", new PdfRectangle(0, -60, 250, -10)) { AnchorText = "Bill To" },
        new TableRule("Lines", ["Description", "Qty", "Amount"]),
    ]);

    [Fact]
    public void A_label_rule_takes_the_words_to_the_right_of_the_label()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-a.pdf"));

        ExtractionResult result = document.ExtractData(InvoiceA, Token);

        Assert.Equal("INV-2026-0042", result["InvoiceNumber"]);
        Assert.Equal("2026-03-14", result["IssueDate"]);
        Assert.Equal("2026-04-13", result["DueDate"]);
        ExtractedField number = result.Fields.Single(field => field.Name == "InvoiceNumber");
        Assert.Equal(0, number.PageIndex);
        Assert.Equal(1, number.Confidence);
        PdfRectangle bounds = number.Bounds!.Value.Bounds;
        Assert.InRange(bounds.Left, 439, 441); // the value is drawn at x 440 on the baseline at y 730
        Assert.InRange(bounds.Bottom, 726, 731);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_value_pattern_keeps_the_part_it_matches_and_rejects_candidates_it_does_not()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-a.pdf"));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new LabelRule("Total", "Total Due") { ValuePattern = new Regex(@"\d[\d,]*\.\d{2}") },
            new LabelRule("Currency", "Total Due") { ValuePattern = new Regex("[A-Z]{3}") },
            new LabelRule("NoDate", "Invoice No.:") { ValuePattern = new Regex(@"^\d{4}-\d{2}-\d{2}$") },
        ]), Token);

        Assert.Equal("270.81", result["Total"]);
        Assert.Equal("USD", result["Currency"]);
        Assert.Null(result["NoDate"]);
    }

    [Fact]
    public void An_ambiguous_label_reports_every_candidate_in_reading_order_with_a_lower_confidence()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-a.pdf"));

        // "Date:" matches on its own and inside "Due Date:".
        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t", [new LabelRule("Date", "Date:")]), Token);

        Assert.Equal(["2026-03-14", "2026-04-13"], result.Fields.Select(field => field.Value));
        Assert.All(result.Fields, field => Assert.Equal(0.5, field.Confidence));
        Assert.Equal("2026-03-14", result["Date"]);
    }

    [Fact]
    public void A_below_rule_takes_the_nearest_line_under_the_label_that_overlaps_it()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-b.pdf"));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("Invoice B",
        [
            new LabelRule("InvoiceNumber", "Invoice Number") { Direction = ValueDirection.Below },
            new LabelRule("IssueDate", "Invoice Date") { Direction = ValueDirection.Below },
            new LabelRule("AmountDue", "Amount Due") { Direction = ValueDirection.Below },
            new LabelRule("Customer", "Customer") { Direction = ValueDirection.Below },
            new LabelRule("BalanceDue", "Balance Due") { Direction = ValueDirection.RightOrBelow },
        ]), Token);

        Assert.Equal("B-77810", result["InvoiceNumber"]);
        Assert.Equal("March 14, 2026", result["IssueDate"]);
        Assert.Equal("$1,234.50", result["AmountDue"]);
        Assert.Equal("Initech LLC", result["Customer"]);
        Assert.Equal("$1,234.50", result["BalanceDue"]);
    }

    [Fact]
    public void Right_or_below_falls_back_to_below_when_nothing_on_the_right_qualifies()
    {
        using PdfDocument document = PdfDocument.Open(Positioned((72, 700, "Reference"), (72, 686, "R-1001"), (300, 700, "Note: none")));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new LabelRule("Right", "Reference") { MaxDistance = 100 },
            new LabelRule("Either", "Reference") { Direction = ValueDirection.RightOrBelow, MaxDistance = 100 },
        ]), Token);

        Assert.Null(result["Right"]);
        Assert.Equal("R-1001", result["Either"]);
    }

    [Fact]
    public void A_value_on_the_right_stops_at_a_wide_gap_or_at_another_label()
    {
        using PdfDocument document = PdfDocument.Open(Positioned(
            (72, 700, "Name: Ada Lovelace Phone: 555-0100"),
            (72, 680, "City: London"), (300, 680, "Country"),
            (72, 660, "Subtotal 10.00"),
            (72, 640, "Total:12.50")));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new LabelRule("Name", "Name:"),
            new LabelRule("Phone", "Phone:"),
            new LabelRule("City", "City:"),
            new LabelRule("Total", "Total:"),
            new LabelRule("Word", "Total"),
        ]), Token);

        Assert.Equal("Ada Lovelace", result["Name"]);
        Assert.Equal("555-0100", result["Phone"]);
        Assert.Equal("London", result["City"]); // "Country" is far beyond three character widths
        Assert.Equal("12.50", result["Total"]); // the rest of the word the label ends in

        // "Total" does not match inside "Subtotal", and "Total:" goes on with a colon, so it has one candidate: ":12.50".
        Assert.Equal(":12.50", Assert.Single(result.Fields, field => field.Name == "Word").Value);
    }

    [Fact]
    public void Max_distance_limits_how_far_a_value_may_start()
    {
        using PdfDocument document = PdfDocument.Open(Positioned((72, 700, "Code"), (400, 700, "X-9")));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new LabelRule("Near", "Code"),
            new LabelRule("Far", "Code") { MaxDistance = 400 },
        ]), Token);

        Assert.Null(result["Near"]);
        Assert.Equal("X-9", result["Far"]);
    }

    [Fact]
    public void An_anchored_region_follows_its_anchor_when_the_layout_shifts_and_a_fixed_region_does_not()
    {
        (double X, double Y, string Text)[] block = [(0, 0, "Bill To"), (0, -14, "Northwind Traders"), (0, -28, "12 Harbor Road")];
        RegionRule anchored = new("BillTo", new PdfRectangle(0, -40, 200, -4)) { AnchorText = "bill to" };
        RegionRule fixedRegion = new("Fixed", new PdfRectangle(70, 650, 270, 690));
        var template = new ExtractionTemplate("t", [anchored, fixedRegion]);

        using PdfDocument original = PdfDocument.Open(Positioned([.. block.Select(item => (item.X + 72, item.Y + 700, item.Text))]));
        using PdfDocument shifted = PdfDocument.Open(Positioned([.. block.Select(item => (item.X + 300, item.Y + 520, item.Text))]));
        ExtractionResult before = original.ExtractData(template, Token);
        ExtractionResult after = shifted.ExtractData(template, Token);

        Assert.Equal("Northwind Traders\n12 Harbor Road", before["BillTo"]);
        Assert.Equal("Northwind Traders\n12 Harbor Road", after["BillTo"]);
        Assert.Equal("Northwind Traders\n12 Harbor Road", before["Fixed"]);
        Assert.Null(after["Fixed"]);
        Assert.InRange(after.Fields[0].Bounds!.Value.Bounds.Left, 299, 301);
    }

    [Fact]
    public void A_fixed_region_reads_its_page_and_a_page_past_the_end_is_missing()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/statement.pdf"));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new RegionRule("Title", new PdfRectangle(60, 720, 400, 760)),
            new RegionRule("Elsewhere", new PdfRectangle(60, 720, 400, 760), pageIndex: 3),
        ]), Token);

        Assert.Equal("First Example Bank", result["Title"]);
        ExtractedField missing = result.Fields[1];
        Assert.Equal(new ExtractedField("Elsewhere", null, -1, null, 0), missing);
    }

    [Fact]
    public void A_table_rule_finds_a_table_by_its_headers_and_keeps_the_rule_columns_in_order()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-a.pdf"));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new TableRule("Lines", ["  AMOUNT ", "description"]),
            new TableRule("Missing", ["Description", "Discount"]),
        ]), Token);

        ExtractedTable table = Assert.Single(result.Tables);
        Assert.Equal("Lines", table.Name);
        Assert.Equal(
            [["Amount", "Description"], ["86.00", "Copy paper, A4, box"], ["128.00", "Toner cartridge"], ["36.75", "Desk organizer"]],
            table.Rows.Select(row => row.ToArray()));
    }

    [Fact]
    public void Missing_fields_are_null_and_nothing_throws_for_absent_data()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-b.pdf"));

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new LabelRule("PurchaseOrder", "Purchase Order"),
            new RegionRule("Remit", new PdfRectangle(0, -40, 200, 0)) { AnchorText = "Remit To" },
            new TableRule("Taxes", ["Tax Code", "Rate"]),
        ]), Token);

        Assert.Equal(
            [new ExtractedField("PurchaseOrder", null, -1, null, 0), new ExtractedField("Remit", null, -1, null, 0)],
            result.Fields);
        Assert.Empty(result.Tables);
        Assert.Null(result["PurchaseOrder"]);
        Assert.Null(result["NoSuchRule"]);
    }

    [Fact]
    public void A_page_without_text_gives_an_empty_result()
    {
        using PdfDocument document = PdfDocument.Open(ContentPdf.Build("0 0 1 rg 72 72 200 200 re f"));

        ExtractionResult result = document.ExtractData(InvoiceA, Token);

        Assert.All(result.Fields, field => Assert.Null(field.Value));
        Assert.Empty(result.Tables);
    }

    [Fact]
    public void A_rotated_page_is_read_in_its_display_orientation()
    {
        // /Rotate 90 turns the page clockwise; text drawn turned 90 degrees anticlockwise reads upright, running up the user-space y axis.
        string content = string.Join('\n',
            "BT /F1 10 Tf 0 1 -1 0 300 100 Tm (Ref:) Tj ET",
            "BT /F1 10 Tf 0 1 -1 0 300 140 Tm (42) Tj ET",
            "BT /F1 10 Tf 0 1 -1 0 314 100 Tm (Next) Tj ET",
            "BT /F1 10 Tf 0 1 -1 0 286 100 Tm (Previous) Tj ET");
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate 90 /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            ContentPdf.Stream(content),
            ContentPdf.Helvetica);
        using PdfDocument document = PdfDocument.Open(file);

        ExtractionResult result = document.ExtractData(new ExtractionTemplate("t",
        [
            new LabelRule("Right", "Ref:"),
            new LabelRule("Below", "Ref:") { Direction = ValueDirection.Below },
        ]), Token);

        // Right as displayed is up the user-space y axis; below is toward larger user-space x, so "Previous" (smaller x) is above.
        Assert.Equal("42", result["Right"]);
        Assert.Equal("Next", result["Below"]);
    }

    [Fact]
    public void Concurrent_extractions_of_an_unmutated_document_agree()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-a.pdf"));
        string expected = Json(document.ExtractData(InvoiceA, Token));

        string[] results = new string[16];
        Parallel.For(0, results.Length, index => results[index] = Json(document.ExtractData(InvoiceA, Token)));

        Assert.All(results, json => Assert.Equal(expected, json));
    }

    [Fact]
    public void A_canceled_token_stops_the_extraction()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("data-extraction/invoice-a.pdf"));

        Assert.ThrowsAny<OperationCanceledException>(() => document.ExtractData(InvoiceA, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Rules_validate_their_arguments()
    {
        Assert.ThrowsAny<ArgumentException>(() => new LabelRule(" ", "x"));
        Assert.ThrowsAny<ArgumentException>(() => new LabelRule("n", ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LabelRule("n", "x") { MaxDistance = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LabelRule("n", "x") { Direction = (ValueDirection)7 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegionRule("n", default, -1));
        Assert.ThrowsAny<ArgumentException>(() => new RegionRule("n", default) { AnchorText = " " });
        Assert.ThrowsAny<ArgumentException>(() => new TableRule("n", []));
        Assert.ThrowsAny<ArgumentException>(() => new TableRule("n", ["a", " "]));
        Assert.Throws<ArgumentException>(() => new ExtractionTemplate("t", [new LabelRule("n", "a"), new TableRule("n", ["b"])]));
    }

    [Fact]
    public void A_template_round_trips_through_json()
    {
        var template = new ExtractionTemplate("Everything",
        [
            new LabelRule("Literal", "Invoice No.:") { Direction = ValueDirection.RightOrBelow, MaxDistance = 120.5 },
            new LabelRule("Pattern", new Regex(@"Total\s+Due")) { ValuePattern = new Regex(@"\d+\.\d{2}") },
            new RegionRule("Fixed", new PdfRectangle(10, 20, 30, 40), pageIndex: 2),
            new RegionRule("Anchored", new PdfRectangle(0, -40, 200, 0)) { AnchorText = "Bill To" },
            new TableRule("Lines", ["Description", "Amount"]),
        ]);

        string json = Save(template);
        ExtractionTemplate loaded = Load(json);

        Assert.Equal(json, Save(loaded));
        Assert.Equal("Everything", loaded.Name);
        LabelRule literal = Assert.IsType<LabelRule>(loaded.Rules[0]);
        Assert.Equal(("Literal", "Invoice No.:", ValueDirection.RightOrBelow, 120.5), (literal.Name, literal.Label, literal.Direction, literal.MaxDistance));
        LabelRule pattern = Assert.IsType<LabelRule>(loaded.Rules[1]);
        Assert.Equal(@"Total\s+Due", pattern.LabelPattern!.ToString());
        Assert.True(pattern.LabelPattern.Options.HasFlag(RegexOptions.NonBacktracking));
        Assert.True(pattern.LabelPattern.Options.HasFlag(RegexOptions.IgnoreCase));
        Assert.Equal(@"\d+\.\d{2}", pattern.ValuePattern!.ToString());
        Assert.True(pattern.ValuePattern.Options.HasFlag(RegexOptions.NonBacktracking));
        RegionRule fixedRegion = Assert.IsType<RegionRule>(loaded.Rules[2]);
        Assert.Equal((new PdfRectangle(10, 20, 30, 40), 2, (string?)null), (fixedRegion.Region, fixedRegion.PageIndex, fixedRegion.AnchorText));
        Assert.Equal("Bill To", Assert.IsType<RegionRule>(loaded.Rules[3]).AnchorText);
        Assert.Equal(["Description", "Amount"], Assert.IsType<TableRule>(loaded.Rules[4]).Headers);
    }

    [Fact]
    public void A_hand_written_template_loads_with_defaults()
    {
        ExtractionTemplate template = Load("""
            {
              // comments and trailing commas are allowed
              "name": "Minimal",
              "rules": [
                { "kind": "label", "name": "Number", "label": "Invoice No.:" },
                { "kind": "region", "name": "Header", "region": [0, 700, 612, 792] },
                { "kind": "table", "name": "Lines", "headers": ["Description"] },
              ],
            }
            """);

        LabelRule label = Assert.IsType<LabelRule>(template.Rules[0]);
        Assert.Equal((ValueDirection.Right, 200.0, (Regex?)null), (label.Direction, label.MaxDistance, label.ValuePattern));
        Assert.Equal(0, Assert.IsType<RegionRule>(template.Rules[1]).PageIndex);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"version": 2, "name": "t", "rules": []}""")]
    [InlineData("""{"rules": []}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "label": "x"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "lable", "name": "n", "label": "x"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "label": "x", "labelPattern": "x"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "label": "x", "direction": "left"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "label": "x", "maxDistance": -1}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "label": "x", "headers": ["a"]}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "label": "x", "colour": "red"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "labelPattern": "(a"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "labelPattern": "(a)\\1"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "label", "name": "n", "label": "x", "valuePattern": "(?<=a)b"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "region", "name": "n", "region": [1, 2, 3]}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "region", "name": "n", "region": [1, 2, 3, 4], "pageIndex": -1}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "table", "name": "n"}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "table", "name": "n", "headers": []}]}""")]
    [InlineData("""{"name": "t", "rules": [{"kind": "table", "name": "n", "headers": ["a"]}, {"kind": "table", "name": "n", "headers": ["b"]}]}""")]
    [InlineData("""{"name": "t", "rules": [null]}""")]
    public void An_invalid_template_json_throws_format_exception(string json)
    {
        Assert.Throws<FormatException>(() => Load(json));
    }

    [Fact]
    public void A_pathological_pattern_in_a_loaded_template_does_not_hang()
    {
        // (a+)+$ backtracks exponentially on a run of a's that does not end the text; a loaded template runs it without backtracking.
        ExtractionTemplate template = Load("""
            {"name": "t", "rules": [
              {"kind": "label", "name": "Label", "labelPattern": "(a+)+$"},
              {"kind": "label", "name": "Value", "label": "Code:", "valuePattern": "(x+x+)+y"}
            ]}
            """);
        string run = new('a', 40);
        using PdfDocument document = PdfDocument.Open(Positioned((72, 700, run + "!"), (72, 680, "Code: " + new string('x', 60))));

        var watch = Stopwatch.StartNew();
        ExtractionResult result = document.ExtractData(template, Token);
        watch.Stop();

        Assert.Null(result["Value"]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Extraction took {watch.Elapsed}.");
    }

    [Theory]
    [InlineData("invoice-a.pdf", InvoiceATemplate)]
    [InlineData("invoice-b.pdf", InvoiceBTemplate)]
    [InlineData("statement.pdf", StatementTemplate)]
    public async Task A_corpus_document_extracts_the_expected_json(string fileName, string templateJson)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Path.Combine(Folder, fileName), Token);

        ExtractionResult result = document.ExtractData(Load(templateJson), Token);

        Assert.Empty(document.Diagnostics);
        await Verify(Json(result), "json").UseParameters(fileName);
    }

    [Fact]
    public void The_layout_a_template_is_written_for_does_not_carry_over_to_another_layout()
    {
        using PdfDocument document = PdfDocument.Open(Path.Combine(Folder, "invoice-b.pdf"));

        // Invoice A's rules read nothing from invoice B: its layout needs a template of its own.
        ExtractionResult result = document.ExtractData(Load(InvoiceATemplate), Token);

        Assert.All(result.Fields, field => Assert.Null(field.Value));
        Assert.Empty(result.Tables);
    }

    private const string InvoiceATemplate = """
        {
          "version": 1,
          "name": "Invoice layout A",
          "rules": [
            { "kind": "label", "name": "invoiceNumber", "label": "Invoice No.:" },
            { "kind": "label", "name": "issueDate", "label": "Date:", "valuePattern": "\\d{4}-\\d{2}-\\d{2}" },
            { "kind": "label", "name": "dueDate", "label": "Due Date:" },
            { "kind": "label", "name": "total", "label": "Total Due", "valuePattern": "\\d[\\d,]*\\.\\d{2}" },
            { "kind": "region", "name": "billTo", "region": [0, -60, 250, -10], "anchorText": "Bill To" },
            { "kind": "table", "name": "lines", "headers": ["Description", "Qty", "Unit Price", "Amount"] }
          ]
        }
        """;

    private const string InvoiceBTemplate = """
        {
          "version": 1,
          "name": "Invoice layout B",
          "rules": [
            { "kind": "label", "name": "invoiceNumber", "label": "Invoice Number", "direction": "below" },
            { "kind": "label", "name": "issueDate", "label": "Invoice Date", "direction": "below" },
            { "kind": "label", "name": "total", "label": "Balance Due", "valuePattern": "\\d[\\d,]*\\.\\d{2}" },
            { "kind": "region", "name": "customer", "region": [0, -50, 250, -8], "anchorText": "Customer" },
            { "kind": "table", "name": "lines", "headers": ["Item", "Quantity", "Price", "Total"] }
          ]
        }
        """;

    private const string StatementTemplate = """
        {
          "version": 1,
          "name": "Account statement",
          "rules": [
            { "kind": "label", "name": "accountNumber", "label": "Account Number:" },
            { "kind": "label", "name": "periodStart", "label": "Statement Period:", "valuePattern": "\\d{4}-\\d{2}-\\d{2}" },
            { "kind": "label", "name": "period", "label": "Statement Period:" },
            { "kind": "label", "name": "openingBalance", "label": "Opening Balance" },
            { "kind": "label", "name": "closingBalance", "label": "Closing Balance" },
            { "kind": "table", "name": "transactions", "headers": ["Date", "Description", "Debit", "Credit", "Balance"] }
          ]
        }
        """;

    private static string Json(ExtractionResult result)
    {
        using var stream = new MemoryStream();
        result.SaveJson(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Save(ExtractionTemplate template)
    {
        using var stream = new MemoryStream();
        template.Save(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static ExtractionTemplate Load(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return ExtractionTemplate.Open(stream);
    }

    /// <summary>A Letter page showing each text in Helvetica 10 with its baseline starting at the point given.</summary>
    private static byte[] Positioned(params (double X, double Y, string Text)[] items) => ContentPdf.BuildWith(
        ContentPdf.HelveticaResources,
        string.Join('\n', items.Select(item => string.Create(CultureInfo.InvariantCulture, $"BT /F1 10 Tf {item.X} {item.Y} Td ({item.Text}) Tj ET"))),
        ContentPdf.Helvetica);
}
