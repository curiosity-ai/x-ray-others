using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// The hint tables beyond the page offset and shared object tables (ISO 32000-2 Annex F, F.4.4 to F.4.7; issue 530 upstream): written for
/// thumbnails, the outline, thread information, named destinations, the information dictionary and page labels, read back, and
/// agreeing with qpdf's own reading; and the checks of a linearized file's parts (F.3) and of an appended update (G.7).
/// </summary>
public sealed partial class LinearizationHintTablesTests
{
    /// <summary>The object numbers of <see cref="Source"/>'s objects whose place the hint tables give.</summary>
    private const int Outline = 9;
    private const int OutlineItem = 10;
    private const int DestinationTree = 11;
    private const int PageLabelTree = 12;
    private const int ThreadInformation = 17;
    private const int Information = 19;
    private const int InformationAuthor = 20;

    [Theory]
    [InlineData(PdfCrossReferenceLayout.Table)]
    [InlineData(PdfCrossReferenceLayout.Stream)]
    [InlineData(PdfCrossReferenceLayout.StreamWithObjectStreams)]
    public void Every_generic_table_and_the_thumbnail_table_are_written_pass_qpdf_and_read_back_where_their_objects_are(PdfCrossReferenceLayout layout)
    {
        byte[] saved = SaveLinearized(layout);
        LinearizedSaveTests.AssertQpdfAcceptsLinearization(saved);

        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument document = PdfDocument.Open(saved);
        PdfLinearizationHints hints = document.Linearization!.Hints!;

        AssertGroup(saved, document, hints.Outline, source, [Outline, OutlineItem]);
        AssertGroup(saved, document, hints.NamedDestinations, source, [DestinationTree]);
        AssertGroup(saved, document, hints.PageLabels, source, [PageLabelTree]);
        AssertGroup(saved, document, hints.Threads, source, [ThreadInformation]);
        AssertGroup(saved, document, hints.Information, source, [Information, InformationAuthor]);

        // Pages 0 and 1 have a thumbnail of their own; page 2 has none. The two share their color space (F.3.10).
        PdfThumbnailHints thumbnails = hints.Thumbnails!;
        Assert.Equal([0, 1], thumbnails.Thumbnails.Select(thumbnail => thumbnail.PageIndex));
        foreach (PdfThumbnailHint thumbnail in thumbnails.Thumbnails)
        {
            Assert.Equal(1, thumbnail.ObjectCount);
            AssertHeaderAt(saved, thumbnail.Offset, thumbnail.FirstObjectNumber);
            CosObject thumb = document.Pages[thumbnail.PageIndex].Dictionary[new CosName("Thumb")];
            Assert.Equal(thumbnail.FirstObjectNumber, Assert.IsType<CosReference>(thumb).ObjectNumber);
        }

        PdfGenericHint shared = thumbnails.SharedObjects!;
        Assert.Equal(1, shared.ObjectCount);
        AssertHeaderAt(saved, shared.Offset, shared.FirstObjectNumber);

        Assert.Null(hints.InteractiveForm);
        Assert.Null(hints.LogicalStructure);
        Assert.Null(hints.Renditions);
        Assert.Null(hints.EmbeddedFiles);
        Assert.Empty(document.Linearization.StructureProblems);
        Assert.Empty(document.Linearization.OutdatedObjects);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void The_tables_read_agree_with_qpdfs_linearization_report()
    {
        byte[] saved = SaveLinearized(PdfCrossReferenceLayout.Table);
        (int exitCode, string report) = ExternalTool.Run("qpdf", saved, "--show-linearization");
        if (exitCode == -1)
        {
            Assert.Skip("qpdf is not on the PATH.");
        }

        using PdfDocument document = PdfDocument.Open(saved);
        PdfLinearizationHints hints = document.Linearization!.Hints!;

        // qpdf reports file offsets, the primary hint stream added back in (F.4.1), as the reader does.
        Match outline = OutlineReport().Match(report);
        Assert.True(outline.Success, report);
        Assert.Equal(hints.Outline!.FirstObjectNumber, int.Parse(outline.Groups["first"].Value, CultureInfo.InvariantCulture));
        Assert.Equal(hints.Outline.Offset, long.Parse(outline.Groups["offset"].Value, CultureInfo.InvariantCulture));
        Assert.Equal(hints.Outline.ObjectCount, int.Parse(outline.Groups["count"].Value, CultureInfo.InvariantCulture));
        Assert.Equal(hints.Outline.Length, long.Parse(outline.Groups["length"].Value, CultureInfo.InvariantCulture));

        MatchCollection pages = PageReport().Matches(report);
        Assert.Equal(hints.Pages.Count, pages.Count);
        for (int page = 0; page < pages.Count; page++)
        {
            Assert.Equal(hints.Pages[page].ObjectCount, int.Parse(pages[page].Groups["objects"].Value, CultureInfo.InvariantCulture));
            Assert.Equal(hints.Pages[page].Length, long.Parse(pages[page].Groups["length"].Value, CultureInfo.InvariantCulture));
            Assert.Equal(hints.Pages[page].ContentLength, long.Parse(pages[page].Groups["contentLength"].Value, CultureInfo.InvariantCulture));
            Assert.Equal(hints.Pages[page].ContentOffset, long.Parse(pages[page].Groups["contentOffset"].Value, CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void A_qpdf_linearized_file_reads_items_5_to_7_and_passes_the_structure_check()
    {
        foreach (string name in (string[])["linearized.pdf", "linearized-xref-stream.pdf", "linearized-flate-hints.pdf"])
        {
            using PdfDocument document = PdfDocument.Open(Corpus.Bytes(name));
            PdfLinearizationHints hints = document.Linearization!.Hints!;

            // qpdf, as Acrobat: content offset 0, content length the page length, 0-bit numerators over 4 (Table F.3 items 6 to 13).
            Assert.Equal(4, hints.SharedObjectPositionDenominator);
            Assert.All(hints.Pages, page =>
            {
                Assert.Equal(0, page.ContentOffset);
                Assert.Equal(page.Length, page.ContentLength);
                Assert.Equal(page.SharedObjects.Count, page.SharedObjectPositions.Count);
                Assert.All(page.SharedObjectPositions, position => Assert.Equal(0, position));
            });
            Assert.Null(hints.Thumbnails);
            Assert.Null(hints.Outline);
            Assert.Empty(document.Linearization.StructureProblems);
            Assert.Empty(document.Diagnostics);
        }
    }

    [Fact]
    public void A_first_page_end_that_disagrees_with_the_hints_is_a_structure_problem_found_on_request_that_changes_nothing_read()
    {
        // linearized.pdf's first page is 359 bytes at 720, so it ends at 1079 (Table F.1 E, Table F.4 item 2).
        byte[] original = Corpus.Bytes("linearized.pdf");
        byte[] file = Replace(original, "/E 1079", "/E 1078");

        using PdfDocument document = PdfDocument.Open(file);
        using PdfDocument reference = PdfDocument.Open(original);

        // Reading the hints does not run the check: only reading StructureProblems does, and reports what it finds.
        Assert.NotNull(document.Linearization!.Hints);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == "LinearizationStructureInvalid");
        string problem = Assert.Single(document.Linearization.StructureProblems);
        Assert.Contains("E is not where the page offset hint table ends the first page", problem, StringComparison.Ordinal);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "LinearizationStructureInvalid" && diagnostic.Message == problem);
        Assert.Equal(PageTexts(reference), PageTexts(document));
    }

    [Fact]
    public void A_page_the_hints_misplace_is_a_structure_problem_and_the_page_still_reads_through_the_cross_reference_section()
    {
        // Page 2's page object, object 1, is at 1079; a page offset hint table that says page 1 is a byte longer moves page 2 to 1080.
        byte[] original = Corpus.Bytes("linearized.pdf");
        using PdfDocument reference = PdfDocument.Open(original);
        byte[] file = (byte[])original.Clone();
        int stream = Encoding.Latin1.GetString(original).IndexOf("stream\n", 590, StringComparison.Ordinal) + "stream\n".Length;

        // Table F.3 item 4, the least page length, is the 32-bit field at byte 10 of the page offset table.
        uint least = (uint)((file[stream + 10] << 24) | (file[stream + 11] << 16) | (file[stream + 12] << 8) | file[stream + 13]);
        least++;
        file[stream + 10] = (byte)(least >> 24);
        file[stream + 11] = (byte)(least >> 16);
        file[stream + 12] = (byte)(least >> 8);
        file[stream + 13] = (byte)least;

        using PdfDocument document = PdfDocument.Open(file);

        Assert.NotNull(document.Linearization!.Hints);
        Assert.Contains(document.Linearization.StructureProblems, problem => problem.Contains("Page 1 does not start with its page object", StringComparison.Ordinal));
        Assert.Equal(PageTexts(reference), PageTexts(document));
    }

    [Fact]
    public void An_update_that_changes_a_hinted_object_makes_the_hints_outdated_for_that_object()
    {
        // G.7: object 11 is a shared object group of linearized.pdf's hint tables (groups 0 to 4 are objects 8 to 12).
        byte[] original = Corpus.Bytes("linearized.pdf");
        string text = Encoding.Latin1.GetString(original);
        int id = text.IndexOf("/ID ", StringComparison.Ordinal);
        string idEntry = text[id..text.IndexOf(">>", id, StringComparison.Ordinal)];
        byte[] file = TestPdf.AppendUpdate(original, $"/Size 14 /Root 6 0 R {idEntry}", (11, 0, "[0 0 595 842]"), (13, 0, "(new)"));

        using PdfDocument document = PdfDocument.Open(file);

        Assert.False(document.IsLinearized);
        Assert.NotNull(document.Linearization!.Hints);
        Assert.Equal([11], document.Linearization.OutdatedObjects);
        Assert.Empty(document.Linearization.StructureProblems);
        Diagnostic diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal("LinearizationHintsOutdated", diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Information, diagnostic.Severity);
        Assert.All(document.Pages, page => Assert.Equal(new PdfRectangle(0, 0, 595, 842), page.MediaBox));
    }

    [Fact]
    public void An_update_that_only_adds_objects_leaves_the_hints_describing_the_file()
    {
        byte[] original = Corpus.Bytes("linearized.pdf");
        string text = Encoding.Latin1.GetString(original);
        int id = text.IndexOf("/ID ", StringComparison.Ordinal);
        string idEntry = text[id..text.IndexOf(">>", id, StringComparison.Ordinal)];
        byte[] file = TestPdf.AppendUpdate(original, $"/Size 14 /Root 6 0 R {idEntry}", (13, 0, "(new)"));

        using PdfDocument document = PdfDocument.Open(file);

        Assert.NotNull(document.Linearization!.Hints);
        Assert.Empty(document.Linearization.OutdatedObjects);
        Assert.Empty(document.Diagnostics);
    }

    /// <summary>
    /// Three pages: pages 0 and 1 with thumbnails sharing a color space, page 0 with a bead of the one thread (whose information
    /// dictionary is object 17); an outline, a <c>Dests</c> name tree, page labels and an information dictionary.
    /// </summary>
    internal static byte[] Source()
    {
        static string Content(string text) => Format($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        const string page = "/Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>";
        const string thumbnail = "<< /Width 2 /Height 1 /ColorSpace 18 0 R /BitsPerComponent 8 /Length 2 >>\nstream\n\u0000\u0001\nendstream";
        return new TestPdf { TrailerEntries = "/Info 19 0 R" }.Build(
            "<< /Type /Catalog /Pages 2 0 R /Outlines 9 0 R /Names << /Dests 11 0 R >> /PageLabels 12 0 R /Threads [13 0 R] >>",
            "<< /Type /Pages /Kids [3 0 R 5 0 R 7 0 R] /Count 3 >>",
            $"<< {page} /Contents 4 0 R /Thumb 15 0 R /B [14 0 R] >>",
            Content("BT /F1 24 Tf 72 700 Td (Page 1) Tj ET"),
            $"<< {page} /Contents 6 0 R /Thumb 16 0 R >>",
            Content("BT /F1 24 Tf 72 700 Td (Page 2) Tj ET"),
            $"<< {page} /Contents 8 0 R >>",
            Content("BT /F1 24 Tf 72 700 Td (Page 3) Tj ET"),
            "<< /Type /Outlines /First 10 0 R /Last 10 0 R /Count 1 >>",
            "<< /Title (Two) /Parent 9 0 R /Dest [5 0 R /Fit] >>",
            "<< /Names [(three) [7 0 R /Fit]] >>",
            "<< /Nums [0 << /S /D >>] >>",
            "<< /Type /Thread /F 14 0 R /I 17 0 R >>",
            "<< /Type /Bead /T 13 0 R /N 14 0 R /V 14 0 R /P 3 0 R /R [72 600 300 720] >>",
            thumbnail,
            thumbnail,
            "<< /Title (Thread) >>",
            "[/Indexed /DeviceRGB 1 <000000FFFFFF>]",
            "<< /Title (Hint tables) /Author 20 0 R >>",
            "(Broadside)");
    }

    private static byte[] SaveLinearized(PdfCrossReferenceLayout layout)
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using var stream = new MemoryStream();
        source.Save(stream, new PdfSaveOptions().WithLinearize(true).WithCrossReferenceLayout(layout));
        return stream.ToArray();
    }

    /// <summary>The group starts with the header of its first object where the table says, and holds the source's objects, in order.</summary>
    private static void AssertGroup(byte[] file, PdfDocument document, PdfGenericHint? group, PdfDocument source, int[] sourceNumbers)
    {
        Assert.NotNull(group);
        Assert.Equal(sourceNumbers.Length, group.ObjectCount);
        AssertHeaderAt(file, group.Offset, group.FirstObjectNumber);
        int end = Encoding.Latin1.GetString(file, (int)group.Offset, (int)group.Length).LastIndexOf("endobj", StringComparison.Ordinal);
        Assert.True(end > 0, "The group's bytes do not end with an object.");
        for (int index = 0; index < sourceNumbers.Length; index++)
        {
            string written = document.Resolve(new CosReference(group.FirstObjectNumber + index, 0)).ToString()!;
            string expected = source.Resolve(new CosReference(sourceNumbers[index], 0)).ToString()!;
            Assert.Equal(Shape(expected), Shape(written));
        }
    }

    /// <summary>An object's text with references blanked out, since the save renumbers them.</summary>
    private static string Shape(string value) => ReferencePattern().Replace(value, "R");

    private static void AssertHeaderAt(byte[] file, long offset, int number)
    {
        string header = Format($"{number} 0 obj");
        Assert.Equal(header, Encoding.Latin1.GetString(file, (int)offset, header.Length));
    }

    private static string[] PageTexts(PdfDocument document) => [.. document.Pages.Select(page => page.ExtractText().Text)];

    private static byte[] Replace(byte[] file, string from, string to)
    {
        Assert.Equal(from.Length, to.Length);
        string text = Encoding.Latin1.GetString(file);
        int at = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0);
        byte[] copy = (byte[])file.Clone();
        Encoding.Latin1.GetBytes(to).CopyTo(copy, at);
        return copy;
    }

    private static string Format(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\d+ \d+ R")]
    private static partial Regex ReferencePattern();

    [GeneratedRegex(@"Outlines Hint Table[^\n]*\n\s*first_object: (?<first>\d+)\s*\n\s*first_object_offset: (?<offset>\d+)\s*\n\s*nobjects: (?<count>\d+)\s*\n\s*group_length: (?<length>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex OutlineReport();

    [GeneratedRegex(@"Page \d+:\s*\n\s*nobjects: (?<objects>\d+)\s*\n\s*length: (?<length>\d+)\s*\n\s*content_offset: (?<contentOffset>\d+)\s*\n\s*content_length: (?<contentLength>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PageReport();
}
