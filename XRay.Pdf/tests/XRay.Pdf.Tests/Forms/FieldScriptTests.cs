using XRay.Pdf.Forms;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// The Acrobat JavaScript calls <see cref="PdfFieldScripts"/> builds: viewer conventions for the triggers of ISO 32000-2
/// §12.6.3, Table 199, with text arguments escaped as JavaScript string literals.
/// </summary>
public sealed class FieldScriptTests
{
    [Fact]
    public void A_number_with_grouping_and_a_prepended_currency()
    {
        (string keystroke, string format) = PdfFieldScripts.Number(2, currency: "$");

        Assert.Equal("AFNumber_Keystroke(2, 0, 0, 0, \"$\", true);", keystroke);
        Assert.Equal("AFNumber_Format(2, 0, 0, 0, \"$\", true);", format);
    }

    [Fact]
    public void A_number_without_grouping_or_currency_and_an_appended_currency()
    {
        Assert.Equal("AFNumber_Format(0, 1, 0, 0, \"\", true);", PdfFieldScripts.Number(0, groupDigits: false).Format);
        Assert.Equal("AFNumber_Format(3, 0, 0, 0, \" €\", false);", PdfFieldScripts.Number(3, currency: " €", currencyPrepended: false).Format);
    }

    [Fact]
    public void A_percent()
    {
        Assert.Equal(("AFPercent_Keystroke(1, 0);", "AFPercent_Format(1, 0);"), PdfFieldScripts.Percent(1));
    }

    [Fact]
    public void A_date_passes_the_format_through_as_a_string_literal()
    {
        Assert.Equal(("AFDate_KeystrokeEx(\"yyyy-mm-dd\");", "AFDate_FormatEx(\"yyyy-mm-dd\");"), PdfFieldScripts.Date("yyyy-mm-dd"));
    }

    [Theory]
    [InlineData(0d, 100d, "AFRange_Validate(true, 0, true, 100);")]
    [InlineData(-2.5d, null, "AFRange_Validate(true, -2.5, false, 0);")]
    [InlineData(null, 0.1d, "AFRange_Validate(false, 0, true, 0.1);")]
    public void A_range_validation_writes_each_bound_that_is_given(double? minimum, double? maximum, string expected)
    {
        Assert.Equal(expected, PdfFieldScripts.RangeValidate(minimum, maximum));
    }

    [Fact]
    public void Totals_list_the_fields_in_an_array()
    {
        Assert.Equal("AFSimple_Calculate(\"SUM\", new Array(\"a\", \"b.c\"));", PdfFieldScripts.Sum("a", "b.c"));
        Assert.Equal("AFSimple_Calculate(\"AVG\", new Array(\"a\"));", PdfFieldScripts.Average("a"));
        Assert.Equal("AFSimple_Calculate(\"PRD\", new Array(\"qty\", \"price\"));", PdfFieldScripts.Product("qty", "price"));
    }

    [Fact]
    public void Field_names_with_quotes_backslashes_and_control_characters_are_escaped()
    {
        Assert.Equal(
            "AFSimple_Calculate(\"SUM\", new Array(\"say \\\"hi\\\"\", \"C:\\\\x\", \"a\\nb\", \"\\u0001\\u2028\"));",
            PdfFieldScripts.Sum("say \"hi\"", "C:\\x", "a\nb", "\u0001\u2028"));
        Assert.Equal("AFDate_FormatEx(\"d\\\"m\");", PdfFieldScripts.Date("d\"m").Format);
        Assert.Equal("AFNumber_Format(2, 0, 0, 0, \"\\\\\", true);", PdfFieldScripts.Number(2, currency: "\\").Format);
    }

    [Fact]
    public void Invalid_arguments_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfFieldScripts.Number(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfFieldScripts.Percent(-1));
        Assert.ThrowsAny<ArgumentException>(() => PdfFieldScripts.Date(null!));
        Assert.Throws<ArgumentException>(() => PdfFieldScripts.Date(string.Empty));
        Assert.Throws<ArgumentException>(() => PdfFieldScripts.RangeValidate(null, null));
        Assert.Throws<ArgumentException>(() => PdfFieldScripts.RangeValidate(5, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfFieldScripts.RangeValidate(double.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfFieldScripts.RangeValidate(0, double.PositiveInfinity));
        Assert.Throws<ArgumentException>(() => PdfFieldScripts.Sum());
        Assert.Throws<ArgumentException>(() => PdfFieldScripts.Sum("a", string.Empty));
        Assert.Throws<ArgumentNullException>(() => PdfFieldScripts.Sum("a", null!));
        Assert.Throws<ArgumentNullException>(() => PdfFieldScripts.Sum(null!));
    }
}
