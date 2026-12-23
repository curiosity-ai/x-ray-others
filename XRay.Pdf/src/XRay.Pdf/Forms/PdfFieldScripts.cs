using System.Globalization;
using System.Text;

namespace XRay.Pdf.Forms;

/// <summary>
/// Builds the form scripts most interactive forms need, as calls to the <c>AF</c> functions of the Acrobat JavaScript API: number,
/// percent and date formatting with their keystroke filters, range validation, and simple totals.
/// </summary>
/// <remarks>
/// <para>
/// These are viewer conventions, not ISO behavior: ISO 32000-2 §12.6.3, Table 199, defines only the triggers (keystroke, format,
/// validate, calculate) a script runs on, and §12.6.4.17 the ECMAScript action holding it. The <c>AF</c> functions are defined by the
/// Acrobat JavaScript API, which viewers that run form scripts implement. X-Ray.Pdf writes the strings and never runs them.
/// </para>
/// <para>
/// Give each string to <see cref="PdfDocument.CreateJavaScriptAction"/> and the action to <see cref="PdfField.SetAction"/>: the
/// keystroke script on <see cref="PdfFieldTrigger.Keystroke"/>, the format script on <see cref="PdfFieldTrigger.Format"/>, a
/// validation on <see cref="PdfFieldTrigger.Validate"/>, a total on <see cref="PdfFieldTrigger.Calculate"/> (and the field in
/// <see cref="PdfAcroForm.SetCalculationOrder"/>). Text arguments, field names included, are written as escaped JavaScript string
/// literals.
/// </para>
/// </remarks>
public static class PdfFieldScripts
{
    /// <summary>Returns the keystroke and format scripts of a number field (<c>AFNumber_Keystroke</c>, <c>AFNumber_Format</c>).</summary>
    /// <param name="decimals">The number of decimal places shown.</param>
    /// <param name="groupDigits">Whether thousands are grouped with commas (<c>1,234.50</c>) rather than not (<c>1234.50</c>); the decimal separator is a period either way.</param>
    /// <param name="currency">A currency symbol shown with the number, such as <c>$</c>, or <see langword="null"/> for none.</param>
    /// <param name="currencyPrepended">Whether the currency symbol goes before the number rather than after it.</param>
    /// <returns>The keystroke script and the format script.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFNumber_Format(nDec, sepStyle, negStyle, currStyle, strCurrency, bCurrencyPrepend)</c>; negative numbers show a minus sign. Not ISO 32000-2.</remarks>
    public static (string Keystroke, string Format) Number(int decimals, bool groupDigits = true, string? currency = null, bool currencyPrepended = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        string arguments = string.Create(
            CultureInfo.InvariantCulture,
            $"{decimals}, {(groupDigits ? 0 : 1)}, 0, 0, {Literal(currency ?? string.Empty)}, {JsBool(currencyPrepended)}");
        return ($"AFNumber_Keystroke({arguments});", $"AFNumber_Format({arguments});");
    }

    /// <summary>Returns the keystroke and format scripts of a percent field (<c>AFPercent_Keystroke</c>, <c>AFPercent_Format</c>): the value 0.25 shows as <c>25.00%</c>.</summary>
    /// <param name="decimals">The number of decimal places shown.</param>
    /// <returns>The keystroke script and the format script.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFPercent_Format(nDec, sepStyle)</c>, with comma-grouped thousands. Not ISO 32000-2.</remarks>
    public static (string Keystroke, string Format) Percent(int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        string arguments = string.Create(CultureInfo.InvariantCulture, $"{decimals}, 0");
        return ($"AFPercent_Keystroke({arguments});", $"AFPercent_Format({arguments});");
    }

    /// <summary>Returns the keystroke and format scripts of a date field (<c>AFDate_KeystrokeEx</c>, <c>AFDate_FormatEx</c>).</summary>
    /// <param name="format">The date format in Acrobat's letters, such as <c>yyyy-mm-dd</c> or <c>mm/dd/yyyy</c> (<c>m</c> is the month, <c>M</c> the minute).</param>
    /// <returns>The keystroke script and the format script.</returns>
    /// <exception cref="ArgumentException"><paramref name="format"/> is null or empty.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFDate_FormatEx(cFormat)</c>. The format is not checked. Not ISO 32000-2.</remarks>
    public static (string Keystroke, string Format) Date(string format)
    {
        ArgumentException.ThrowIfNullOrEmpty(format);
        string argument = Literal(format);
        return ($"AFDate_KeystrokeEx({argument});", $"AFDate_FormatEx({argument});");
    }

    /// <summary>Returns a validation script that rejects values outside a range (<c>AFRange_Validate</c>); each bound is inclusive.</summary>
    /// <param name="minimum">The smallest value accepted, or <see langword="null"/> for no lower bound.</param>
    /// <param name="maximum">The largest value accepted, or <see langword="null"/> for no upper bound.</param>
    /// <returns>The validate script.</returns>
    /// <exception cref="ArgumentException">Both bounds are <see langword="null"/>, or <paramref name="minimum"/> is greater than <paramref name="maximum"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A bound is not finite.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFRange_Validate(bGreaterThan, nGreaterThan, bLessThan, nLessThan)</c>. Not ISO 32000-2.</remarks>
    public static string RangeValidate(double? minimum, double? maximum)
    {
        if (minimum is null && maximum is null)
        {
            throw new ArgumentException("A range needs a minimum, a maximum or both.", nameof(minimum));
        }

        if (minimum is { } low && !double.IsFinite(low))
        {
            throw new ArgumentOutOfRangeException(nameof(minimum), low, "The minimum shall be finite.");
        }

        if (maximum is { } high && !double.IsFinite(high))
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), high, "The maximum shall be finite.");
        }

        if (minimum > maximum)
        {
            throw new ArgumentException("The minimum shall not be greater than the maximum.", nameof(minimum));
        }

        return $"AFRange_Validate({JsBool(minimum is not null)}, {Numeral(minimum ?? 0)}, {JsBool(maximum is not null)}, {Numeral(maximum ?? 0)});";
    }

    /// <summary>Returns a calculate script that sets the field to the sum of other fields (<c>AFSimple_Calculate("SUM", …)</c>).</summary>
    /// <param name="fieldNames">The fully qualified names of the fields summed.</param>
    /// <returns>The calculate script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fieldNames"/> or one of its names is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fieldNames"/> is empty, or a name is empty.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFSimple_Calculate(cFunction, cFields)</c>. The names are not checked against the form. Not ISO 32000-2.</remarks>
    public static string Sum(params string[] fieldNames) => Simple("SUM", fieldNames);

    /// <summary>Returns a calculate script that sets the field to the average of other fields (<c>AFSimple_Calculate("AVG", …)</c>).</summary>
    /// <param name="fieldNames">The fully qualified names of the fields averaged.</param>
    /// <returns>The calculate script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fieldNames"/> or one of its names is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fieldNames"/> is empty, or a name is empty.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFSimple_Calculate(cFunction, cFields)</c>. Not ISO 32000-2.</remarks>
    public static string Average(params string[] fieldNames) => Simple("AVG", fieldNames);

    /// <summary>Returns a calculate script that sets the field to the product of other fields (<c>AFSimple_Calculate("PRD", …)</c>).</summary>
    /// <param name="fieldNames">The fully qualified names of the fields multiplied.</param>
    /// <returns>The calculate script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fieldNames"/> or one of its names is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fieldNames"/> is empty, or a name is empty.</exception>
    /// <remarks>Acrobat JavaScript API, <c>AFSimple_Calculate(cFunction, cFields)</c>. Not ISO 32000-2.</remarks>
    public static string Product(params string[] fieldNames) => Simple("PRD", fieldNames);

    /// <summary>Writes <paramref name="value"/> as a JavaScript string literal in double quotes, escaping quotes, backslashes and control and line-separator characters.</summary>
    internal static string Literal(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case < ' ' or '\u007F' or '\u2028' or '\u2029':
                    builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    private static string Simple(string function, string[] fieldNames)
    {
        ArgumentNullException.ThrowIfNull(fieldNames);
        if (fieldNames.Length == 0)
        {
            throw new ArgumentException("At least one field name is needed.", nameof(fieldNames));
        }

        var builder = new StringBuilder("AFSimple_Calculate(\"").Append(function).Append("\", new Array(");
        for (int i = 0; i < fieldNames.Length; i++)
        {
            string name = fieldNames[i] ?? throw new ArgumentNullException(nameof(fieldNames), "A field name is null.");
            if (name.Length == 0)
            {
                throw new ArgumentException("A field name is empty.", nameof(fieldNames));
            }

            builder.Append(i == 0 ? string.Empty : ", ").Append(Literal(name));
        }

        return builder.Append("));").ToString();
    }

    private static string JsBool(bool value) => value ? "true" : "false";

    private static string Numeral(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
