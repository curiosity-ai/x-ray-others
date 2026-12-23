using System.Globalization;
using System.Text;
using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// Table detection from white space alone, measured cell for cell over the borderless-table corpus of
/// <c>tests/Corpus/borderless-tables/</c>: each file's detected tables (<see cref="LayoutTree.Tables"/>, as <see cref="LayoutTable.ToGrid"/>
/// lays them out) against the ground-truth CSV beside it. An empty CSV says the page holds no table.
/// </summary>
/// <remarks>
/// A ground-truth cell is found when the best-matching detected table has the same text at the same grid position, the whole table
/// shifted by at most <see cref="MaxShift"/> rows or columns (a title row taken into the table, say, moves every cell down one).
/// Recall is the share of the ground-truth cells found; precision the share of the detected tables' filled cells that are found
/// ones, so a table detected on a page with none, or a second table, costs precision. Text is compared with white space collapsed.
/// </remarks>
public sealed class BorderlessTableBenchmarkTests
{
    // Measured when the corpus landed (26 files: 24 tables of 1,085 ground-truth cells, and two pages with no table): 1,066 cells
    // detected, 1,051 found, precision 0.986 and recall 0.969; 24 files exact. The misses were bank-statement (dates 5 points from
    // the descriptions read as one column) and invoice-lines (the subtotal rows, their first column empty, read as lines continuing
    // the last item). Since issue 754 upstream a change of kind (dates, numbers, text) across narrow white space splits a column and a number
    // under a number starts a row: 1,085 cells detected, all found, precision and recall 1.000, every file exact. The floors hold
    // that, so a detection change that loses a cell, or finds one that is not there, fails here instead of going unnoticed.
    private const double MinimumPrecision = 1.0;
    private const double MinimumRecall = 1.0;
    private const int MinimumExact = 26;

    private const int MaxShift = 2;

    public static string Folder => Path.Combine(Corpus.Directory, "borderless-tables");

    [Fact]
    public void The_corpus_has_a_ground_truth_csv_beside_every_file()
    {
        string[] pdfs = [.. Directory.GetFiles(Folder, "*.pdf").Select(static file => Path.GetFileNameWithoutExtension(file)).Order(StringComparer.Ordinal)];
        string[] csvs = [.. Directory.GetFiles(Folder, "*.csv").Select(static file => Path.GetFileNameWithoutExtension(file)).Order(StringComparer.Ordinal)];

        Assert.Equal(pdfs, csvs);
        Assert.InRange(pdfs.Length, 20, 30);
    }

    [Fact]
    public void Detection_keeps_the_recorded_cell_precision_and_recall()
    {
        int truthCells = 0;
        int detectedCells = 0;
        int found = 0;
        int exact = 0;
        var report = new StringBuilder();
        foreach (string path in Directory.GetFiles(Folder, "*.pdf").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            List<string[]> truth = ParseCsv(File.ReadAllText(Path.ChangeExtension(path, ".csv")));
            using PdfDocument document = PdfDocument.Open(path);
            LayoutTree tree = document.ExtractLayout();
            List<IReadOnlyList<IReadOnlyList<string>>> grids = [.. tree.Tables.Select(static table => table.ToGrid())];

            int truthCount = Filled(truth).Count();
            int detectedCount = grids.Sum(static grid => Filled(grid).Count());
            int best = 0;
            IReadOnlyList<IReadOnlyList<string>>? bestGrid = null;
            foreach (IReadOnlyList<IReadOnlyList<string>> grid in grids)
            {
                int matched = Matched(truth, grid);
                if (matched > best)
                {
                    (best, bestGrid) = (matched, grid);
                }
            }

            bool same = truth.Count == 0 ? grids.Count == 0 : bestGrid is not null && grids.Count == 1 && SameGrid(truth, bestGrid);
            exact += same ? 1 : 0;
            truthCells += truthCount;
            detectedCells += detectedCount;
            found += best;
            report.AppendLine(CultureInfo.InvariantCulture, $"{name}: {grids.Count} table(s), found {best} of {truthCount} cells, {detectedCount} detected{(same ? ", exact" : string.Empty)}");
        }

        double precision = detectedCells == 0 ? 1 : (double)found / detectedCells;
        double recall = truthCells == 0 ? 1 : (double)found / truthCells;
        report.AppendLine(CultureInfo.InvariantCulture, $"{truthCells} ground-truth cells, {detectedCells} detected, {found} found: precision {precision:F3}, recall {recall:F3}; {exact} files exact");
        TestContext.Current.TestOutputHelper?.WriteLine(report.ToString());

        Assert.True(precision >= MinimumPrecision, $"precision {precision:F3} is below {MinimumPrecision:F3}\n{report}");
        Assert.True(recall >= MinimumRecall, $"recall {recall:F3} is below {MinimumRecall:F3}\n{report}");
        Assert.True(exact >= MinimumExact, $"{exact} files exact, below {MinimumExact}\n{report}");
    }

    [Theory]
    [InlineData("bank-statement")]
    [InlineData("invoice-lines")]
    public void A_date_close_to_its_description_and_subtotal_rows_with_an_empty_first_cell_read_as_the_ground_truth(string name)
    {
        // bank-statement: the descriptions start 5 points after the dates, too little for a gutter, but the words change from dates to
        // text across that white space in every row. invoice-lines: Subtotal, Tax and Total have an empty first cell and sit under the
        // last item's description, but their amounts are numbers under its amount, so they are rows of their own.
        string path = Path.Combine(Folder, name + ".pdf");
        List<string[]> truth = ParseCsv(File.ReadAllText(Path.ChangeExtension(path, ".csv")));
        using PdfDocument document = PdfDocument.Open(path);
        LayoutTable table = Assert.Single(document.ExtractLayout().Tables);

        IReadOnlyList<IReadOnlyList<string>> grid = table.ToGrid();

        Assert.Equal(truth.Select(static row => string.Join('|', row.Select(Normalize))), grid.Select(static row => string.Join('|', row.Select(Normalize))));
    }

    /// <summary>The most ground-truth cells the grid holds at their positions, over every shift of up to <see cref="MaxShift"/>.</summary>
    private static int Matched(List<string[]> truth, IReadOnlyList<IReadOnlyList<string>> grid)
    {
        int best = 0;
        for (int rows = -MaxShift; rows <= MaxShift; rows++)
        {
            for (int columns = -MaxShift; columns <= MaxShift; columns++)
            {
                int matched = 0;
                foreach ((int row, int column, string text) in Filled(truth))
                {
                    int r = row + rows;
                    int c = column + columns;
                    if (r >= 0 && r < grid.Count && c >= 0 && c < grid[r].Count && Normalize(grid[r][c]) == text)
                    {
                        matched++;
                    }
                }

                best = Math.Max(best, matched);
            }
        }

        return best;
    }

    private static bool SameGrid(List<string[]> truth, IReadOnlyList<IReadOnlyList<string>> grid) =>
        truth.Count == grid.Count && truth.Zip(grid).All(static pair => pair.First.Length == pair.Second.Count
            && pair.First.Zip(pair.Second).All(static cell => Normalize(cell.First) == Normalize(cell.Second)));

    private static IEnumerable<(int Row, int Column, string Text)> Filled(IEnumerable<IReadOnlyList<string>> grid) =>
        grid.SelectMany(static (row, r) => row.Select((text, c) => (r, c, Normalize(text)))).Where(static cell => cell.Item3.Length > 0);

    private static string Normalize(string text) =>
        string.Join(' ', text.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Reads RFC 4180 records: quoted fields with doubled quotation marks, records ended by CR LF (or a line feed alone).</summary>
    internal static List<string[]> ParseCsv(string text)
    {
        var records = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        bool any = false;
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (quoted)
            {
                if (c == '"' && index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            any = true;
            switch (c)
            {
                case '"':
                    quoted = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    records.Add([.. fields]);
                    fields.Clear();
                    any = false;
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (any)
        {
            fields.Add(field.ToString());
            records.Add([.. fields]);
        }

        return records;
    }
}
