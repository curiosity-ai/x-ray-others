using XRay.Pdf.Forms;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// The recognized format scripts: the display strings of <c>AFNumber_Format</c>, <c>AFPercent_Format</c>,
/// <c>AFDate_FormatEx</c> and <c>AFSpecial_Format</c>, and the script recognizer. Expected strings are those of the Acrobat
/// JavaScript API's <c>AForm</c> functions as the pdf.js reimplementation (<c>src/scripting_api/aform.js</c>) produces them.
/// </summary>
public sealed class FormFormatTests
{
    [Theory]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "1234.5", "$1,234.50")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "-1234.5", "-$1,234.50")]
    [InlineData("AFNumber_Format(2, 0, 1, 0, \"$\", true);", "-1234.5", "$1,234.50")]
    [InlineData("AFNumber_Format(2, 0, 2, 0, \"$\", true);", "-1234.5", "($1,234.50)")]
    [InlineData("AFNumber_Format(2, 0, 3, 0, \"$\", true);", "-1234.5", "($1,234.50)")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"€\", false);", "-3", "-3.00€")]
    [InlineData("AFNumber_Format(2, 1, 0, 0, \"\", true);", "1234567.891", "1234567.89")]
    [InlineData("AFNumber_Format(2, 2, 0, 0, \" €\", false);", "1234.5", "1.234,50 €")]
    [InlineData("AFNumber_Format(2, 3, 0, 0, \"\", true);", "1234.5", "1234,50")]
    [InlineData("AFNumber_Format(0, 4, 0, 0, \"\", true);", "1234567", "1'234'567")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"\", true);", "0.125", "0.13")]
    [InlineData("AFNumber_Format(0, 0, 0, 0, \"\", true);", "999.5", "1,000")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "$1,234.50", "$1,234.50")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "1,5", "$1.50")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "", "")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "abc", "")]
    [InlineData("AFPercent_Format(2, 0);", "0.25", "25.00%")]
    [InlineData("AFPercent_Format(1, 0);", "12.3456", "1,234.6%")]
    [InlineData("AFPercent_Format(0, 2, true);", "0.5", "%50")]
    [InlineData("AFPercent_Format(2, 0);", "", "%")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");", "1/5/2024", "01/05/2024")]
    [InlineData("AFDate_FormatEx(\"yyyy-mm-dd\");", "2024-3-7", "2024-03-07")]
    [InlineData("AFDate_FormatEx(\"mmmm d, yyyy\");", "3/7/2024", "March 7, 2024")]
    [InlineData("AFDate_FormatEx(\"dd mmm yyyy\");", "07 mar 2024", "07 Mar 2024")]
    [InlineData("AFDate_FormatEx(\"dddd, mmm d, yy\");", "7 March 2024", "Thursday, Mar 7, 24")]
    [InlineData("AFDate_FormatEx(\"m/d/yy h:MM tt\");", "3/7/24 1:05 pm", "3/7/24 1:05 pm")]
    [InlineData("AFDate_FormatEx(\"HH:MM\");", "1:5", "01:05")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yy\");", "12/31/49", "12/31/49")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");", "02/30/2024", "02/30/2024")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");", "soon", "soon")]
    [InlineData("AFSpecial_Format(0);", "123456789", "12345")]
    [InlineData("AFSpecial_Format(1);", "123456789", "12345-6789")]
    [InlineData("AFSpecial_Format(2);", "5551234567", "(555) 123-4567")]
    [InlineData("AFSpecial_Format(2);", "555-1234", "555-1234")]
    [InlineData("AFSpecial_Format(3);", "123 45 6789", "123-45-6789")]
    [InlineData("AFSpecial_Format(3);", "", "")]
    public void A_recognized_format_shows_the_acrobat_display_string(string script, string value, string expected)
    {
        Assert.True(FormScript.TryRecognize(script, out FormScript? format));

        Assert.Equal(expected, FormValueFormatter.Format(format, value, currentYear: 2024));
    }

    [Fact]
    public void A_text_field_with_a_recognized_format_reports_its_formatted_value_and_keeps_its_raw_value()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfTextField field = document.CreateAcroForm().AddTextField("date", document.Pages[0], new PdfRectangle(72, 700, 272, 720));
        field.SetValue("2/12/2024");
        Assert.Equal("2/12/2024", field.FormattedValue);

        field.SetAction(PdfFieldTrigger.Format, document.CreateJavaScriptAction(PdfFieldScripts.Date("dd/mm/yyyy").Format));

        Assert.Equal(("2/12/2024", "02/12/2024"), (field.Value, field.FormattedValue));
    }

    [Theory]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(\"a\", \"b.c\"));")]
    [InlineData("  AFSimple_Calculate ( 'PRD' , [ 'a' , 'b' ] ) ")]
    [InlineData("AFSimple_Calculate(\"AVG\", \"a, b,c\")")]
    [InlineData("AFSimple_Calculate(\"MIN\", new Array())")]
    [InlineData("AFSimple_Calculate(\"MAX\", new Array(\"say \\\"hi\\\"\", \"C:\\\\x\", \"a\\nb\", \"\\u0001\\u2028\", \"\\x41\"));")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);")]
    [InlineData("AFNumber_Keystroke(2, 0, 0, 0, \"\", 1);")]
    [InlineData("AFNumber_Format(+2.0, 1e0, -0, 0, '', false);")]
    [InlineData("AFPercent_Format(2, 0);")]
    [InlineData("AFPercent_Format(2, 0, false)")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");")]
    [InlineData("AFSpecial_Format(3);")]
    public void A_single_call_with_literal_arguments_is_recognized(string script)
    {
        Assert.True(FormScript.TryRecognize(script, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData(";")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(\"a\")); // total")]
    [InlineData("/* total */ AFSimple_Calculate(\"SUM\", new Array(\"a\"));")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(\"a\")); event.value = 1;")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(\"a\"));;")]
    [InlineData("AFSimple_Calculate(\"DIV\", new Array(\"a\"));")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(1, 2));")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(\"a\")")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(\"a)); ")]
    [InlineData("AFSimple_Calculate(\"SUM\", getFields());")]
    [InlineData("AFSimple_Calculate(\"SUM\");")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\");")]
    [InlineData("AFNumber_Format(-1, 0, 0, 0, \"$\", true);")]
    [InlineData("AFNumber_Format(101, 0, 0, 0, \"$\", true);")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, $, true);")]
    [InlineData("AFNumber_Format(2., 0, 0, 0, \"$\", true)x")]
    [InlineData("AFPercent_Format(-1, 0);")]
    [InlineData("AFDate_FormatEx(\"\");")]
    [InlineData("AFDate_FormatEx(\"\\101\");")]
    [InlineData("AFSpecial_Format(4);")]
    [InlineData("AFSpecial_Format(1.5);")]
    [InlineData("AFRange_Validate(true, 0, true, 100);")]
    [InlineData("AFDate_KeystrokeEx(\"mm/dd/yyyy\");")]
    [InlineData("app.alert(\"hi\");")]
    [InlineData("eval(\"AFSpecial_Format(0)\");")]
    public void Anything_else_is_not_recognized(string script)
    {
        Assert.False(FormScript.TryRecognize(script, out _));
    }

    [Theory]
    [InlineData(0.3, "0.3")]
    [InlineData(22, "22")]
    [InlineData(-0.0, "0")]
    [InlineData(1e21, "1e+21")]
    [InlineData(123456789012345680000d, "123456789012345680000")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(-1.5e-10, "-1.5e-10")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    public void A_result_is_written_as_javascript_writes_a_number(double value, string expected)
    {
        Assert.Equal(expected, FormValueFormatter.ToJavaScriptString(value));
    }
}
