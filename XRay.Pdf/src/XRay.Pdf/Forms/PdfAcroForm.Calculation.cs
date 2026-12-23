using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Forms;

public sealed partial class PdfAcroForm
{
    /// <summary>The script characters a <c>FormScriptNotRecognized</c> message quotes.</summary>
    private const int QuotedScriptLength = 80;

    /// <summary>
    /// Recalculates the form's calculated fields from their recognized calculate scripts, in calculation order, then shows each text
    /// field with a recognized format script in its display format; writes the appearances.
    /// </summary>
    /// <returns>The fields calculated, the fields formatted, and the fields whose scripts were not recognized.</returns>
    /// <exception cref="InvalidOperationException">
    /// A character of a value or display string has no glyph in a field's default appearance font and no font program found by the
    /// engine's font resolvers has one either; that field is left as it was.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.3, Table 224 (<c>CO</c>), §12.6.3, Table 199 (the calculate <c>C</c> and format <c>F</c> triggers) and
    /// §12.7.4.3 (variable text). No JavaScript is executed: a script is recognized only when it is exactly one call, with
    /// literal arguments and an optional semicolon, to <c>AFSimple_Calculate</c> (<c>SUM</c>, <c>PRD</c>, <c>AVG</c>, <c>MIN</c>,
    /// <c>MAX</c>) for a calculation, or to <c>AFNumber_Format</c>, <c>AFPercent_Format</c>, <c>AFDate_FormatEx</c> or
    /// <c>AFSpecial_Format</c> (zip code, zip+4, phone, social security number) for a format. Those functions of the Acrobat JavaScript
    /// API are evaluated in C#, culture-invariant. Any other script, and a calculate script on a field that is not a text field, is
    /// left alone and recorded as a <c>FormScriptNotRecognized</c> information diagnostic naming the field and quoting the first 80
    /// characters of the script.
    /// </para>
    /// <para>
    /// Each field of <see cref="CalculationOrder"/> is calculated once, in that order, so a field computed from itself, directly or
    /// through others, reads the value it has at that point and nothing loops. An operand is read through its fully qualified name
    /// (every terminal field under it when it is a non-terminal field), as a number by the rules of its own <c>AFNumber_Format</c>
    /// or <c>AFNumber_Keystroke</c> script (separator style, currency); an empty or non-numeric operand counts as 0, as Acrobat
    /// counts it, and a name the form does not have counts as empty with a <c>FormScriptOperandMissing</c> warning. The result,
    /// rounded to six decimals, is stored through <see cref="PdfTextField.SetValue"/> as JavaScript writes the number, unless it is
    /// longer than the field's <c>MaxLen</c> (<c>FormScriptResultNotStored</c>). Fields with a calculate script but not in <c>CO</c>
    /// are not calculated, as in Acrobat.
    /// </para>
    /// <para>
    /// A formatted field keeps its raw value in <c>V</c> while its appearance shows <see cref="PdfTextField.FormattedValue"/>, as
    /// viewers do. Appearances are written also when <see cref="NeedAppearances"/> is set. Keystroke and validate scripts are not
    /// evaluated, and the red text of the negative styles 1 and 3 of <c>AFNumber_Format</c> is not applied (the text is). The
    /// diagnostics are recorded in strict mode too and never throw: a script is not a deviation of the file. A mutation.
    /// </para>
    /// </remarks>
    public PdfFormCalculation Recalculate()
    {
        var calculated = new List<PdfField>();
        var formatted = new List<PdfField>();
        var unrecognized = new List<PdfField>();
        // Field views are compared by dictionary: storing a value can rebuild the field tree and with it the views.
        var seen = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        var written = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        int currentYear = Document.TimeProvider.GetLocalNow().Year;

        foreach (PdfField field in CalculationOrder)
        {
            if (!seen.Add(field.Dictionary) || field.AdditionalActions?.Calculate is not { } action)
            {
                continue;
            }

            if (field is not PdfTextField text || Recognize(action) is not SimpleCalculation calculation)
            {
                ReportUnrecognized(field, "calculate", action, unrecognized);
                continue;
            }

            double result = calculation.Compute(OperandValues(field, calculation));
            string value = FormValueFormatter.ToJavaScriptString(result);
            calculated.Add(field);
            if (text.MaxLength is int maxLength && maxLength >= 0 && CountRunes(value) > maxLength)
            {
                Note(field, FormDiagnostics.FormScriptResultNotStored, DiagnosticSeverity.Warning,
                    $"The calculation of the field {field.FullyQualifiedName} produced {value}, longer than its MaxLen of {maxLength} (ISO 32000-2 §12.7.5.3, Table 232); the field keeps its value.");
                continue;
            }

            FormScript? format = DisplayFormat(text, unrecognized);
            string display = format is null ? value : FormValueFormatter.Format(format, value, currentYear);
            text.StoreValue(value, display);
            written.Add(field.Dictionary);
            if (format is not null)
            {
                formatted.Add(field);
            }
        }

        foreach (PdfTerminalField field in TerminalFields)
        {
            if (field is not PdfTextField text || written.Contains(field.Dictionary) || DisplayFormat(text, unrecognized) is not { } format)
            {
                continue;
            }

            string? display = FormValueFormatter.Format(format, text.Value, currentYear);
            (UpdateExistingAppearances ? TextFieldAppearance.BuildUpdate(text, display) : TextFieldAppearance.Build(text, display)).Apply();
            formatted.Add(field);
        }

        return new PdfFormCalculation(Current(calculated), Current(formatted), Current(unrecognized));
    }

    /// <summary>The views of the form's current field tree for <paramref name="fields"/>.</summary>
    private PdfField[] Current(List<PdfField> fields) => [.. fields.Select(field => FindField(field.Dictionary) ?? field)];

    /// <summary>Recognizes the script of a JavaScript action as one of the closed list of calls; <see langword="null"/> otherwise.</summary>
    internal static FormScript? Recognize(PdfAction? action) =>
        action is PdfJavaScriptAction javaScript && FormScript.TryRecognize(javaScript.Script, out FormScript? call) ? call : null;

    /// <summary>Returns the field's recognized format call; reports an unrecognized format script once per run.</summary>
    private FormScript? DisplayFormat(PdfTextField field, List<PdfField>? unrecognized)
    {
        if (field.AdditionalActions?.Format is not { } action)
        {
            return null;
        }

        FormScript? call = Recognize(action);
        if (call is NumberFormat { IsKeystroke: false } or PercentFormat or DateFormat or SpecialFormat)
        {
            return call;
        }

        if (unrecognized is not null)
        {
            ReportUnrecognized(field, "format", action, unrecognized);
        }

        return null;
    }

    /// <summary>Reads the operands of a calculation: every terminal field under each name, as a number (0 when empty or not a number).</summary>
    private List<double> OperandValues(PdfField target, SimpleCalculation calculation)
    {
        var values = new List<double>();
        foreach (string name in calculation.FieldNames)
        {
            if (FindField(name) is not { } operand)
            {
                Note(target, FormDiagnostics.FormScriptOperandMissing, DiagnosticSeverity.Warning,
                    $"The calculation of the field {target.FullyQualifiedName} names the field '{Quote(name)}', which the form does not have; it counts as empty (0).");
                values.Add(0);
                continue;
            }

            foreach (PdfTerminalField terminal in Terminals(operand))
            {
                values.Add(FormValueFormatter.ParseNumber(OperandText(terminal), NumberFormatOf(terminal)) ?? 0);
            }
        }

        return values;
    }

    /// <summary>The number format whose rules read a field's value: its format script's, else its keystroke script's.</summary>
    internal static NumberFormat? NumberFormatOf(PdfField field)
    {
        PdfFieldAdditionalActions? actions = field.AdditionalActions;
        return Recognize(actions?.Format) as NumberFormat ?? Recognize(actions?.Keystroke) as NumberFormat;
    }

    private static string? OperandText(PdfTerminalField field) => field switch
    {
        PdfTextField text => text.Value,
        PdfChoiceField choice => choice.Values is [var first, ..] ? first : null,
        PdfToggleButtonField toggle => toggle.ExportValue,
        _ => null,
    };

    private static IEnumerable<PdfTerminalField> Terminals(PdfField field)
    {
        if (field is PdfTerminalField terminal)
        {
            yield return terminal;
            yield break;
        }

        if (field is PdfNonTerminalField parent)
        {
            foreach (PdfField child in parent.Children)
            {
                foreach (PdfTerminalField descendant in Terminals(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    private void ReportUnrecognized(PdfField field, string trigger, PdfAction action, List<PdfField> unrecognized)
    {
        if (!unrecognized.Exists(listed => ReferenceEquals(listed.Dictionary, field.Dictionary)))
        {
            unrecognized.Add(field);
        }

        string what = action is PdfJavaScriptAction javaScript
            ? $"'{Quote(javaScript.Script ?? string.Empty)}'"
            : $"a {action.Kind} action";
        string why = field is PdfTextField || trigger != "calculate" ? "is not a recognized Acrobat call" : "is on a field that is not a text field";
        Note(field, FormDiagnostics.FormScriptNotRecognized, DiagnosticSeverity.Information,
            $"The {trigger} script of the field {field.FullyQualifiedName}, {what}, {why}; it is preserved and not run.");
    }

    private void Note(PdfField field, DiagnosticCode code, DiagnosticSeverity severity, string message) =>
        Document.DiagnosticSink.Note(code, severity, message, field.DiagnosticReference ?? Reference ?? Document.CatalogReference);

    private static string Quote(string text) => text.Length <= QuotedScriptLength ? text : string.Concat(text.AsSpan(0, QuotedScriptLength), "…");

    private static int CountRunes(string text)
    {
        int count = 0;
        foreach (System.Text.Rune _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }
}
