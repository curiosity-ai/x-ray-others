using System.Text;
using UglyToad.PdfPig;
using XRay.Pdf.Internal;

namespace XRay.Pdf.Tests;

public class HiddenTextTests
{
    private static byte[] OneLine(string text, PdfBox box, double rotation = 0) =>
        Samples.Write(pdf => pdf.AddPage(600, 800).AddHiddenText(text, box, rotation));

    [Theory]
    [InlineData("Invoice No. 4711 – total €1,234.50")]
    [InlineData("Größe naïve Łódź Ελληνικά Привет")]
    [InlineData("中文测试文本 日本語テスト 한국어")]
    [InlineData("नमस्ते दुनिया ภาษาไทย")]
    [InlineData("emoji 😀 math 𝒳 end")]
    public void Text_of_any_script_is_read_back(string text) =>
        Assert.Equal(text, Samples.TextOf(OneLine(text, new PdfBox(50, 100, 400, 20))));

    [Fact]
    public void Right_to_left_text_is_written_as_it_is_seen()
    {
        Assert.Equal(new string("שלום עולם".Reverse().ToArray()), Samples.TextOf(OneLine("שלום עולם", new PdfBox(50, 100, 400, 20))));
        Assert.Equal("123 םלוע", Samples.TextOf(OneLine("עולם 123", new PdfBox(50, 100, 400, 20))));
        Assert.Equal("mixed תירבע text", Samples.TextOf(OneLine("mixed עברית text", new PdfBox(50, 100, 400, 20))));
    }

    [Fact]
    public void Characters_fill_the_box_evenly()
    {
        using var pdf = PdfDocument.Open(OneLine("abcde", new PdfBox(50, 100, 400, 20)));
        var letters = pdf.GetPage(1).Letters;

        for (int i = 0; i < 5; i++) Assert.Equal(50 + i * 80, letters[i].StartBaseLine.X, 1);
        Assert.Equal(450, letters[4].EndBaseLine.X, 1);
        Assert.All(letters, letter => Assert.InRange(letter.StartBaseLine.Y, 680, 700)); // the box, counted from the bottom
    }

    [Fact]
    public void A_turned_line_turns_about_the_center_of_its_box()
    {
        using var pdf = PdfDocument.Open(OneLine("abcde", new PdfBox(100, 300, 200, 20), 90));
        var letters = pdf.GetPage(1).Letters;

        // The center is (200, 310) from the top; clockwise, the text runs downwards over 200 points.
        Assert.Equal(800 - 310 + 100, letters[0].StartBaseLine.Y, 1);
        Assert.Equal(800 - 310 - 100, letters[4].EndBaseLine.Y, 1);
        Assert.All(letters, letter => Assert.InRange(letter.StartBaseLine.X, 190, 210));
    }

    [Fact]
    public void Line_breaks_become_spaces_and_control_characters_go() =>
        Assert.Equal("a b c", Samples.TextOf(OneLine("a\nb\t\u0001c\r", new PdfBox(0, 0, 100, 10))));

    [Fact]
    public void Text_without_characters_or_room_is_left_out()
    {
        Assert.Equal("", Samples.TextOf(OneLine("  \n ", new PdfBox(0, 0, 100, 10))));
        Assert.Equal("", Samples.TextOf(OneLine("text", new PdfBox(0, 0, 0, 10))));
        Assert.Equal("", Samples.TextOf(OneLine("text", new PdfBox(0, 0, double.NaN, 10))));
    }

    [Fact]
    public void A_lone_surrogate_does_not_break_the_file() =>
        Assert.Equal("a\uFFFDb", Samples.TextOf(OneLine("a\uD83Db", new PdfBox(0, 0, 100, 10))));

    [Fact]
    public void More_characters_than_one_font_has_codes_take_a_second_font()
    {
        var all = Enumerable.Range(0x4E00, 0x5000).Concat(Enumerable.Range(0x20000, 0xC000)).Select(c => new Rune(c)).Chunk(5000).ToArray();
        byte[] file = Samples.Write(pdf =>
        {
            foreach (var line in all) pdf.AddPage(600, 800).AddHiddenText(string.Concat(line), new PdfBox(0, 0, 600, 10));
        });

        using var read = PdfDocument.Open(file);
        Assert.Equal(string.Concat(all[0]), string.Concat(read.GetPage(1).Letters.Select(letter => letter.Value)));
        Assert.Equal(string.Concat(all[^1]), string.Concat(read.GetPage(all.Length).Letters.Select(letter => letter.Value)));
        Assert.True(Encoding.Latin1.GetString(file).Split("/Subtype /Type0").Length - 1 == 2);
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("שלום", "<שלום>")]
    [InlineData("עולם 123!", "< !>|123|<עולם >")]
    [InlineData("one עברית two", "one |<עברית>| two")]
    public void Lines_split_into_runs(string line, string expected)
    {
        var runs = TextRuns.Split(line).Select(run => run.RightToLeft ? $"<{string.Concat(run.Text)}>" : string.Concat(run.Text));
        Assert.Equal(expected.Replace("< !>", "<!>"), string.Join('|', runs));
    }
}
