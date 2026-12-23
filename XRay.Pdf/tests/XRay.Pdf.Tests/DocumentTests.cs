using System.Text;
using UglyToad.PdfPig;
using XRay.Pdf.Internal;

namespace XRay.Pdf.Tests;

public class DocumentTests
{
    [Fact]
    public void Visible_text_is_measured_embedded_and_read_back()
    {
        byte[] file = Samples.Write(pdf =>
        {
            PdfFont font = pdf.AddFont(Samples.Font);
            Assert.Equal("LiberationSerif", font.Name);
            Assert.True(font.Contains(new Rune('é')));
            Assert.False(font.Contains(new Rune('中')));
            Assert.Equal(12 * (0.722 + 0.444), font.Measure("Aé", 12), 2);
            pdf.AddPage(300, 100).DrawText("Aé fi Привет (\\)", font, 12, 20, 30, new PdfColor(255, 0, 0));
        });

        Assert.Equal("Aé fi Привет (\\)", Samples.TextOf(file));
        Assert.True(file.Length < 25_000, $"The font is not reduced to its used glyphs: {file.Length} bytes.");
        using var read = PdfDocument.Open(file);
        var letter = read.GetPage(1).Letters[0];
        Assert.Equal((20, 70), (letter.StartBaseLine.X, letter.StartBaseLine.Y));
        Assert.EndsWith("+LiberationSerif", letter.FontName);
    }

    [Fact]
    public void Pages_properties_and_sizes_are_kept()
    {
        byte[] file = Samples.Write(pdf =>
        {
            pdf.AddPage(100, 200);
            pdf.AddPage(300, 50.5);
            Assert.Equal(2, pdf.PageCount);
        }, new PdfWriterOptions { Title = "Größe (1)", Author = "a\\b", Language = "de-DE", Created = new DateTimeOffset(2026, 12, 23, 1, 2, 3, TimeSpan.FromHours(1)) });

        using var read = PdfDocument.Open(file);
        Assert.Equal(2, read.NumberOfPages);
        Assert.Equal((300, 50.5), (read.GetPage(2).Width, read.GetPage(2).Height));
        Assert.Equal(("Größe (1)", "a\\b", "X-Ray.Pdf"), (read.Information.Title, read.Information.Author, read.Information.Producer));
        Assert.Equal("D:20261223000203Z", read.Information.CreationDate);
        Assert.Contains("/Lang (de-DE)", Encoding.Latin1.GetString(file));
    }

    [Fact]
    public void A_page_over_the_largest_size_states_a_larger_unit()
    {
        byte[] file = Samples.Write(pdf => pdf.AddPage(20_000, 40_000));
        Assert.Contains("/MediaBox [0 0 6666.66667 13333.33333] /UserUnit 3", Encoding.Latin1.GetString(file));
    }

    [Fact]
    public void The_same_input_gives_the_same_bytes_on_any_stream()
    {
        static void Content(PdfDocumentWriter pdf)
        {
            PdfFont font = pdf.AddFont(Samples.Font);
            PdfPageWriter page = pdf.AddPage(200, 200);
            page.DrawRectangle(new PdfBox(1, 2, 3, 4), new PdfColor(1, 2, 3, 80), PdfColor.Black, 0.5, 2);
            page.DrawLine(0, 0, 9, 9, PdfColor.White);
            page.DrawText("text", font, 10, 5, 20);
            page.AddHiddenText("hidden", new PdfBox(1, 1, 50, 10));
        }

        byte[] first = Samples.Write(Content);
        using var target = new MemoryStream();
        using (var pdf = new PdfDocumentWriter(new Samples.ForwardOnlyStream(target)))
        {
            Content(pdf);
            pdf.Finish(TestContext.Current.CancellationToken);
        }

        Assert.Equal(first, target.ToArray());
    }

    [Fact]
    public void Numbers_do_not_depend_on_the_culture()
    {
        Assert.Equal("0.5", PdfOutput.Number(0.5));
        Assert.Equal("0", PdfOutput.Number(-0.000001));
        Assert.Equal("123456789", PdfOutput.Number(123456789));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfOutput.Number(double.NaN));
    }

    [Fact]
    public void Misuse_is_reported()
    {
        using var pdf = new PdfDocumentWriter(new MemoryStream());
        using var other = new PdfDocumentWriter(new MemoryStream());
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidOperationException>(() => pdf.Finish(token));
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.AddPage(0, 10, token));
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.AddPage(10, double.NaN, token));

        PdfPageWriter first = pdf.AddPage(10, 10, token);
        Assert.Throws<ArgumentException>(() => first.DrawImage(other.AddImage(Samples.Jpeg(), token), new PdfBox(0, 0, 1, 1)));
        pdf.AddPage(10, 10, token);
        Assert.Throws<InvalidOperationException>(() => first.AddHiddenText("late", new PdfBox(0, 0, 1, 1)));
        pdf.Finish(token);
        Assert.Throws<InvalidOperationException>(() => pdf.AddPage(10, 10, token));
    }

    [Fact]
    public void Cancelling_ends_in_the_usual_exception()
    {
        var cancelled = new CancellationToken(true);
        using var pdf = new PdfDocumentWriter(new MemoryStream());
        pdf.AddPage(10, 10, TestContext.Current.CancellationToken).AddHiddenText("text", new PdfBox(0, 0, 5, 5));
        Assert.Throws<OperationCanceledException>(() => pdf.AddImage(Samples.Jpeg(), cancelled));
        Assert.Throws<OperationCanceledException>(() => pdf.Finish(cancelled));
    }

    [Fact]
    public void The_output_is_closed_only_when_asked()
    {
        var open = new MemoryStream();
        new PdfDocumentWriter(open).Dispose();
        Assert.True(open.CanWrite);
        var closed = new MemoryStream();
        new PdfDocumentWriter(closed, new PdfWriterOptions { LeaveOpen = false }).Dispose();
        Assert.False(closed.CanWrite);
    }

    [Fact]
    public void Damaged_fonts_end_in_a_file_or_in_the_packages_exception()
    {
        var random = new Random(1);
        for (int i = 0; i < 400; i++)
        {
            byte[] font = i % 4 == 0 ? Samples.Font[..random.Next(Samples.Font.Length)] : [.. Samples.Font];
            for (int change = 0; change < 40 && font.Length > 0; change++) font[random.Next(Math.Min(font.Length, change < 20 ? 400 : font.Length))] = (byte)random.Next(256);
            try { Samples.Write(pdf => pdf.AddPage(99, 99).DrawText("Aé fi Привет", pdf.AddFont(font), 12, 0, 20)); }
            catch (PdfWriterException) { }
        }
    }
}
