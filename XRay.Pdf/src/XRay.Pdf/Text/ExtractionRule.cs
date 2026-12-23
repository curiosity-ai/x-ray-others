namespace XRay.Pdf.Text;

/// <summary>
/// One field or table an <see cref="ExtractionTemplate"/> pulls out of a document: a value beside a label (<see cref="LabelRule"/>),
/// the text inside a region (<see cref="RegionRule"/>) or a table found by its header cells (<see cref="TableRule"/>).
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.10 (extraction of text content) and §14.8.2.5 (page content order): the rules read a page's extracted text, its
/// words and their positions, as <see cref="PdfPage.ExtractText()"/> returns them. No standard governs extraction templates; the
/// rules and their JSON form (<see cref="ExtractionTemplate.Save"/>) are the library's own.
/// </para>
/// <para>
/// A closed hierarchy, not an extension point: the three rule kinds are the ones a template can store. Rules are immutable once
/// built, so a template may be shared between threads.
/// </para>
/// </remarks>
public abstract class ExtractionRule
{
    private protected ExtractionRule(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the name the rule's result carries (<see cref="ExtractedField.Name"/>, <see cref="ExtractedTable.Name"/>).</summary>
    public string Name { get; }

    /// <summary>Returns the rule's kind and name.</summary>
    /// <returns>Such as <c>LabelRule InvoiceNumber</c>.</returns>
    public override string ToString() => $"{GetType().Name} {Name}";
}
