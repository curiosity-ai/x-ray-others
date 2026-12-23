using System.Text.Json;

namespace XRay.Pdf.Text;

/// <summary>What <see cref="PdfDocument.ExtractData"/> found for a template: its fields and tables, rule by rule.</summary>
/// <remarks>
/// ISO 32000-2 §9.10 and §14.8.4.8.3. <see cref="Fields"/> holds, for each label and region rule in template order, every candidate
/// value in reading order (the first is the one <see cref="this[string]"/> returns), or one field with a <see langword="null"/>
/// value when the document has none. <see cref="Tables"/> holds every table each table rule matched, in template order and then
/// reading order; a rule that matched none adds nothing.
/// </remarks>
public sealed class ExtractionResult
{
    internal ExtractionResult(IReadOnlyList<ExtractedField> fields, IReadOnlyList<ExtractedTable> tables)
    {
        Fields = fields;
        Tables = tables;
    }

    /// <summary>Gets the fields of the label and region rules.</summary>
    public IReadOnlyList<ExtractedField> Fields { get; }

    /// <summary>Gets the tables of the table rules.</summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.3.</remarks>
    public IReadOnlyList<ExtractedTable> Tables { get; }

    /// <summary>Gets the value of the first field with a name.</summary>
    /// <param name="name">The rule's name.</param>
    /// <returns>The value, or <see langword="null"/> when the field has none or no rule has the name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public string? this[string name]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            foreach (ExtractedField field in Fields)
            {
                if (string.Equals(field.Name, name, StringComparison.Ordinal))
                {
                    return field.Value;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Writes the result as JSON: <c>{"fields": [{"name", "value", "pageIndex", "bounds", "confidence"}], "tables": [{"name", "rows"}]}</c>,
    /// with <c>bounds</c> as <c>[left, bottom, right, top]</c> in default user space, rounded to thousandths of a point.
    /// </summary>
    /// <param name="stream">The stream to write UTF-8 JSON to; left open.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <remarks>The form is the library's own; no standard governs it.</remarks>
    public void SaveJson(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var form = new ExtractionResultJson();
        foreach (ExtractedField field in Fields)
        {
            PdfRectangle? bounds = field.Bounds?.Bounds;
            form.Fields.Add(new ExtractedFieldJson
            {
                Name = field.Name,
                Value = field.Value,
                PageIndex = field.PageIndex,
                Bounds = bounds is { } box ? [Round(box.Left), Round(box.Bottom), Round(box.Right), Round(box.Top)] : null,
                Confidence = field.Confidence,
            });
        }

        foreach (ExtractedTable table in Tables)
        {
            form.Tables.Add(new ExtractedTableJson { Name = table.Name, Rows = [.. table.Rows] });
        }

        JsonSerializer.Serialize(stream, form, ExtractionJsonContext.Default.ExtractionResultJson);
    }

    private static double Round(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);
}
