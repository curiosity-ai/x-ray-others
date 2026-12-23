using XRay.Pdf.Annotations;
using XRay.Pdf.Forms;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// Parsing rich text strings and default style strings (ISO 32000-2 §12.7.4.3, Table 228; the elements and style attributes of
/// PDF Reference 1.7 §8.6.2, Tables 8.72 to 8.74).
/// </summary>
public sealed class RichTextStringTests
{
    private const string Xhtml = "xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\" xfa:contentType=\"text/html\" xfa:APIVersion=\"Acrobat:8.0.0\" xfa:spec=\"2.4\"";

    [Fact]
    public void The_example_of_the_reference_reads_as_two_paragraphs_in_the_styles_of_its_elements_and_default_style()
    {
        // PDF Reference 1.7, Example 8.15.
        const string richText = "<?xml version=\"1.0\"?><body " + Xhtml + ">\n"
            + "<p style=\"text-align:left\">\n<b>\n<i>\nHere is some bold italic text\n</i>\n</b>\n</p>\n"
            + "<p style= \"font-size:16pt\">\nThis text uses default text state parameters but changes the font size to 16.\n</p>\n</body>";

        RichTextString rich = RichTextString.Parse(richText, "font: 18pt Arial", out string? error)!;

        Assert.Null(error);
        Assert.Equal(18, rich.DefaultStyle.FontSize);
        Assert.Equal(["Arial"], rich.DefaultStyle.FontFamilies);
        Assert.Equal(2, rich.Paragraphs.Count);
        Assert.Equal(PdfTextJustification.Left, rich.Paragraphs[0].Style.TextAlign);
        RichTextRun first = Assert.Single(rich.Paragraphs[0].Runs);
        Assert.Equal("Here is some bold italic text", first.Text);
        Assert.True(first.Style.IsBold);
        Assert.True(first.Style.Italic);
        Assert.Equal(18, first.Style.FontSize);
        Assert.Equal(["Arial"], first.Style.FontFamilies);
        RichTextRun second = Assert.Single(rich.Paragraphs[1].Runs);
        Assert.Equal("This text uses default text state parameters but changes the font size to 16.", second.Text);
        Assert.False(second.Style.IsBold);
        Assert.Equal(16, second.Style.FontSize);
        Assert.Null(rich.Paragraphs[1].Style.TextAlign);
        Assert.Equal("Here is some bold italic text\rThis text uses default text state parameters but changes the font size to 16.", rich.PlainText);
    }

    [Fact]
    public void Every_style_attribute_of_the_table_is_read()
    {
        RichTextStyle style = RichTextStyle.Parse(
            "text-align: center; vertical-align: -3pt; font-size: 9.5pt; font-style: italic; font-weight: 600; font-family: 'Times New Roman', serif;"
            + " color: #FF8000; text-decoration: underline line-through; font-stretch: Condensed");

        Assert.Equal(PdfTextJustification.Centered, style.TextAlign);
        Assert.Equal(-3, style.BaselineShift);
        Assert.Equal(9.5, style.FontSize);
        Assert.True(style.Italic);
        Assert.Equal(600, style.FontWeight);
        Assert.True(style.IsBold);
        Assert.Equal(["Times New Roman", "serif"], style.FontFamilies);
        Assert.Equal((1.0, 128 / 255.0, 0.0), style.Color);
        Assert.True(style.Underline);
        Assert.True(style.LineThrough);
        Assert.Equal("condensed", style.FontStretch);
    }

    [Theory]
    [InlineData("font: italic bold 12pt Helvetica", true, 700, 12.0, "Helvetica")]
    [InlineData("font: 18pt Arial", null, null, 18.0, "Arial")]
    [InlineData("font: bold 10pt/12pt 'Courier New', monospace", null, 700, 10.0, "Courier New|monospace")]
    [InlineData("font: normal normal 8pt Times", null, null, 8.0, "Times")]
    public void The_font_shorthand_gives_style_weight_size_and_family(string declaration, bool? italic, int? weight, double size, string families)
    {
        RichTextStyle style = RichTextStyle.Parse(declaration);

        Assert.Equal(italic, style.Italic);
        Assert.Equal(weight, style.FontWeight);
        Assert.Equal(size, style.FontSize);
        Assert.Equal(families.Split('|'), style.FontFamilies);
    }

    [Theory]
    [InlineData("color: rgb(255, 0, 127.5)", 1.0, 0.0, 0.5)]
    [InlineData("color:#00f", 0.0, 0.0, 1.0)]
    public void A_color_is_read_in_both_forms(string declaration, double red, double green, double blue)
    {
        (double Red, double Green, double Blue) color = RichTextStyle.Parse(declaration).Color!.Value;

        Assert.Equal(red, color.Red, 6);
        Assert.Equal(green, color.Green, 6);
        Assert.Equal(blue, color.Blue, 6);
    }

    [Fact]
    public void A_property_or_value_outside_the_table_gives_no_attribute()
    {
        RichTextStyle style = RichTextStyle.Parse("font-size: huge; color: tomato; text-align: justify; font-weight: 450; vertical-align: 3em; margin: 4pt; nonsense");

        Assert.Equal(default, style);
    }

    [Fact]
    public void White_space_is_collapsed_across_runs_and_styles_are_inherited_and_overridden()
    {
        RichTextString rich = RichTextString.Parse(
            "<body><p style=\"color:#ff0000;font-size:10pt\">  one\n\t<span style=\"font-size:14pt\"> two </span><b>three</b>  </p></body>", null, out _)!;

        IReadOnlyList<RichTextRun> runs = Assert.Single(rich.Paragraphs).Runs;
        Assert.Equal(["one", " two", " three"], runs.Select(run => run.Text));
        Assert.Equal(new double[] { 10, 14, 10 }, runs.Select(run => run.Style.FontSize!.Value));
        Assert.All(runs, run => Assert.Equal((1.0, 0.0, 0.0), run.Style.Color));
        Assert.Equal([false, false, true], runs.Select(run => run.Style.IsBold));
        Assert.Equal("one two three", rich.PlainText);
    }

    [Fact]
    public void Text_outside_a_paragraph_a_line_break_and_an_unknown_element_are_read_leniently()
    {
        RichTextString rich = RichTextString.Parse("<body>loose<p>first<br/>second <u>under</u></p><p/>tail</body>", null, out _)!;

        Assert.Equal(4, rich.Paragraphs.Count);
        Assert.Equal(["loose"], rich.Paragraphs[0].Runs.Select(run => run.Text));
        Assert.Equal(["first", "\n", "second under"], rich.Paragraphs[1].Runs.Select(run => run.Text));
        Assert.Empty(rich.Paragraphs[2].Runs);
        Assert.Equal(["tail"], rich.Paragraphs[3].Runs.Select(run => run.Text));
        Assert.Equal("loose\rfirst\rsecond under\r\rtail", rich.PlainText);
    }

    [Theory]
    [InlineData("<body><p>unclosed</body>")]
    [InlineData("not xml at all")]
    [InlineData("<p>no body</p>")]
    [InlineData("")]
    public void A_string_that_is_not_well_formed_or_has_no_body_is_refused_with_the_reason(string richText)
    {
        Assert.Null(RichTextString.Parse(richText, null, out string? error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Elements_nested_deeper_than_the_limit_keep_their_text()
    {
        string richText = "<body><p>" + string.Concat(Enumerable.Repeat("<span>", 200)) + "deep" + string.Concat(Enumerable.Repeat("</span>", 200)) + "</p></body>";

        RichTextString rich = RichTextString.Parse(richText, null, out _)!;

        Assert.Equal("deep", rich.PlainText);
    }

    [Theory]
    [InlineData("Hello world\rsecond", true)]
    [InlineData("Hello world second", true)] // writers disagree on what separates paragraphs in the flat text
    [InlineData("Hello  world\r\nsecond ", true)]
    [InlineData("Hello there", false)]
    [InlineData(null, false)]
    public void The_flat_text_matches_the_field_value_white_space_apart(string? value, bool matches)
    {
        RichTextString rich = RichTextString.Parse("<body><p>Hello <b>world</b></p><p>second</p></body>", null, out _)!;

        Assert.Equal(matches, rich.Matches(value));
    }
}
