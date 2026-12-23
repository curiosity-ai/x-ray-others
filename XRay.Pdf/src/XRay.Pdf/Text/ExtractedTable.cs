namespace XRay.Pdf.Text;

/// <summary>A table a <see cref="TableRule"/> found: its header row first, then the rows after it, cut to the rule's columns.</summary>
/// <remarks>ISO 32000-2 §14.8.4.8.3 (Table 371); the cells are as <see cref="Layout.LayoutTable.ToGrid"/> gives them.</remarks>
/// <param name="Name">The rule's name.</param>
/// <param name="Rows">The rows, each with one cell per header of the rule, in the rule's order.</param>
public sealed record ExtractedTable(string Name, IReadOnlyList<IReadOnlyList<string>> Rows);
