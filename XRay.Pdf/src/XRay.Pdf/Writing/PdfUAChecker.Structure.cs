using System.Globalization;
using System.Text;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;

namespace XRay.Pdf.Writing;

/// <content>
/// The structure element checks issue 527 upstream adds: circular role mappings, the natural language of an element's text entries,
/// formulas, regular tables and their <c>Headers</c>, one widget per <c>Form</c>, one target per <c>Link</c>, and <c>math</c> in
/// <c>Formula</c>.
/// </content>
/// <remarks>
/// <para>ISO 14289-1 §7.1, §7.2, §7.5 and §7.7.</para>
/// <para>ISO 14289-2 §8.2.4, §8.2.5.20, §8.2.5.26, §8.2.5.29, §8.6 and §8.10.1.</para>
/// <para>Well-Tagged PDF 1.0 §8.2.4, §8.2.5.20, §8.2.5.26, §8.2.5.29, §8.6 and §8.10.1.</para>
/// </remarks>
internal sealed partial class PdfUAChecker
{
    /// <summary>The most cells a table's grid is laid out for; a larger table's regularity is not checked.</summary>
    private const int MaxTableCells = 1 << 20;

    private static readonly CosName ActualTextKey = new("ActualText");
    private static readonly CosName ColSpan = new("ColSpan");
    private static readonly CosName E = new("E");
    private static readonly CosName Lang = new("Lang");
    private static readonly CosName RowSpan = new("RowSpan");
    private static readonly CosName T = new("T");

    /// <summary>
    /// The checks of one structure element that issue 527 upstream adds, on its own entries: its role mapping, the language of its
    /// <c>ActualText</c>, <c>Alt</c> and <c>E</c>, a <c>Formula</c>'s description, and the PDF/UA-2 rules on text strings, forms,
    /// links and <c>math</c>.
    /// </summary>
    private void CheckElementEntries(PdfStructureElement element, string? type, string? parentType, CosReference? reference)
    {
        if (HasCircularMapping(element))
        {
            Report("7.1-6", $"the role mapping of the structure type {element.StructureType?.Value ?? "(none)"} is circular", reference);
        }

        // ISO 14289-1 §7.2: the language of an element's text entries is its own, an ancestor's or the catalog's (ISO 32000-2
        // §14.9.2); veraPDF rules 7.2-21 (ActualText), 7.2-22 (Alt) and 7.2-23 (E), Matterhorn 11-002.
        if (string.IsNullOrEmpty(element.EffectiveLanguage))
        {
            if (HasText(element.Dictionary, ActualTextKey))
            {
                Report("7.2-21", "the natural language of a structure element's ActualText cannot be determined: neither it, an ancestor nor the catalog has a Lang entry", reference);
            }

            if (HasText(element.Dictionary, Alt))
            {
                Report("7.2-22", "the natural language of a structure element's Alt cannot be determined: neither it, an ancestor nor the catalog has a Lang entry", reference);
            }

            if (HasText(element.Dictionary, E))
            {
                Report("7.2-23", "the natural language of a structure element's E (expansion text) cannot be determined: neither it, an ancestor nor the catalog has a Lang entry", reference);
            }
        }

        // ISO 14289-1 §7.7 asks for Alt; veraPDF rule 7.7-1 (Matterhorn 17-002) also accepts replacement text.
        if (type == "Formula" && !HasText(element.Dictionary, Alt) && !element.Dictionary.ContainsKey(ActualTextKey))
        {
            Report("7.7-1", "a Formula has no alternate text (Alt) or replacement text (ActualText)", reference);
        }

        if (_part != 2)
        {
            return;
        }

        CheckTextString(element.Dictionary, Alt, "a structure element's Alt", reference);
        CheckTextString(element.Dictionary, ActualTextKey, "a structure element's ActualText", reference);
        CheckTextString(element.Dictionary, E, "a structure element's E", reference);
        CheckTextString(element.Dictionary, T, "a structure element's T", reference);
        CheckTextString(element.Dictionary, Lang, "a structure element's Lang", reference);

        // ISO 14289-2 §8.2.5.29.1: the math structure type of the MathML namespace, used directly or through a role mapping,
        // occurs only as a child of a Formula.
        if (element.StandardType is { Name: "math", Namespace.Kind: PdfStructureNamespaceKind.MathML } && parentType != "Formula")
        {
            Report("8.2.5.29-1", "a math structure element (MathML) is not a child of a Formula structure element", reference);
        }

        switch (type)
        {
            // ISO 14289-2 §8.10.1: a Form structure element encloses at most one widget annotation.
            case "Form" when element.Children.OfType<PdfObjectReference>().Count(kid => Resolve(kid.ReferencedObject) is CosDictionary annotation && NameOf(annotation, Subtype) == "Widget") > 1:
                Report("8.10.1-2", "a Form structure element encloses more than one widget annotation", reference);
                break;

            // ISO 14289-2 §8.2.5.20: link annotations that target different locations are in separate Link or Reference elements.
            case "Link" or "Reference":
                string? first = null;
                foreach (PdfObjectReference kid in element.Children.OfType<PdfObjectReference>())
                {
                    if (Resolve(kid.ReferencedObject) is not CosDictionary annotation || NameOf(annotation, Subtype) != "Link" || LinkTarget(annotation) is not { } target)
                    {
                        continue;
                    }

                    if (first is not null && first != target)
                    {
                        Report("8.2.5.20-2", $"a {type} structure element encloses link annotations that target different locations", reference);
                        break;
                    }

                    first = target;
                }

                break;
        }
    }

    /// <summary>
    /// Whether following the root's <c>RoleMap</c> from the element's type returns to a type already visited (ISO 14289-1 §7.1: the
    /// mapping "shall terminate at a standard type"; veraPDF rule 7.1-6, Matterhorn 02-003), which includes a standard type mapped
    /// to itself; in PDF/UA-2 also a cycle through the namespaces' <c>RoleMapNS</c> (ISO 14289-2 §8.2.4, rule 8.2.4-2).
    /// </summary>
    private bool HasCircularMapping(PdfStructureElement element)
    {
        if (_part == 2 && element.RoleMappingEndsInCycle)
        {
            return true;
        }

        if (_root?.RoleMap is not { } roleMap || element.StructureType?.Value is not { } type || (_part == 2 && !element.Namespace.IsDefault))
        {
            return false;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (string? current = type; current is not null; current = (Resolve(roleMap.GetValueOrDefault(new CosName(current))) as CosName)?.Value)
        {
            if (!visited.Add(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What a link annotation targets, as text two links can be compared by: its <c>Dest</c>, or its action's type and target
    /// (<c>D</c>, <c>SD</c>, <c>URI</c>, <c>F</c>); <see langword="null"/> when it has neither.
    /// </summary>
    private string? LinkTarget(CosDictionary annotation)
    {
        var text = new StringBuilder();
        if (annotation.TryGetValue(Dest, out CosObject? destination))
        {
            Describe(destination, text, 0);
        }
        else if (Dictionary(annotation, A) is { } action)
        {
            text.Append(NameOf(action, S)).Append(':');
            foreach (CosName key in (ReadOnlySpan<CosName>)[SD, D, new CosName("URI"), F])
            {
                if (action.TryGetValue(key, out CosObject? value))
                {
                    Describe(value, text, 0);
                    break;
                }
            }
        }

        return text.Length == 0 ? null : text.ToString();
    }

    /// <summary>Writes a value so that equal targets compare equal: a dictionary reached by reference (a page, a structure element) by its reference.</summary>
    private void Describe(CosObject value, StringBuilder text, int depth)
    {
        CosObject resolved = Resolve(value);
        switch (resolved)
        {
            case CosDictionary or CosStream when value is CosReference reference:
                text.Append(CultureInfo.InvariantCulture, $"{reference.ObjectNumber} {reference.Generation} R ");
                break;
            case CosArray array when depth < 4:
                text.Append('[');
                foreach (CosObject item in array)
                {
                    Describe(item, text, depth + 1);
                }

                text.Append(']');
                break;
            case CosString bytes:
                text.Append('(').Append(Convert.ToHexString(bytes.Bytes)).Append(") ");
                break;
            case CosName name:
                text.Append('/').Append(name.Value).Append(' ');
                break;
            case CosInteger integer:
                text.Append(CultureInfo.InvariantCulture, $"{integer.Value} ");
                break;
            case CosReal real:
                text.Append(CultureInfo.InvariantCulture, $"{real.Value:R} ");
                break;
            case CosDictionary dictionary when depth < 4:
                text.Append("<<");
                foreach ((CosName key, CosObject item) in dictionary.OrderBy(entry => entry.Key.Value, StringComparer.Ordinal))
                {
                    text.Append('/').Append(key.Value).Append(' ');
                    Describe(item, text, depth + 1);
                }

                text.Append(">>");
                break;
            default:
                text.Append("null ");
                break;
        }
    }

    /// <summary>
    /// Whether a table is regular (ISO 14289-2 §8.2.5.26: "the number of logical cells is equal in each row after accounting for
    /// RowSpan and ColSpan attributes"; ISO 14289-1 §7.2 by way of ISO 32000-1 §14.8.4.3.4), laid out as veraPDF does: the first
    /// row gives the number of columns, each cell takes the next free column of its row, and a cell that overlaps another fails
    /// 7.2-15 (PDF/UA-2 8.2.5.26-1), one whose <c>RowSpan</c> runs past the last row 7.2-41, one whose <c>ColSpan</c> runs past
    /// the last column 7.2-42 (both 8.2.5.26-3), and a row left with a column no cell covers 7.2-43 (8.2.5.26-4). Matterhorn 09-004.
    /// </summary>
    private void CheckTableRegularity(PdfStructureElement table, CosReference? reference)
    {
        var rows = new List<List<PdfStructureElement>>();
        foreach (PdfStructureElement kid in table.Children.OfType<PdfStructureElement>())
        {
            switch (kid.StandardType?.Name)
            {
                case "TR":
                    rows.Add(Cells(kid));
                    break;
                case "THead" or "TBody" or "TFoot":
                    rows.AddRange(kid.Children.OfType<PdfStructureElement>().Where(row => row.StandardType?.Name == "TR").Select(Cells));
                    break;
            }
        }

        if (rows.Count == 0)
        {
            return;
        }

        long columns = rows[0].Sum(cell => (long)Span(cell, ColSpan));
        if (columns == 0 || columns * rows.Count > MaxTableCells)
        {
            return;
        }

        int width = (int)columns;
        bool[] covered = new bool[rows.Count * width];
        for (int row = 0; row < rows.Count; row++)
        {
            int column = 0;
            foreach (PdfStructureElement cell in rows[row])
            {
                while (column < width && covered[(row * width) + column])
                {
                    column++;
                }

                int rowSpan = Span(cell, RowSpan);
                int columnSpan = Span(cell, ColSpan);
                if (row + (long)rowSpan > rows.Count)
                {
                    Report("7.2-41", string.Create(CultureInfo.InvariantCulture, $"a cell in row {row + 1} of a table has RowSpan {rowSpan}, which runs past the table's {rows.Count} rows"), cell.Reference ?? reference);
                    return;
                }

                if (column + (long)columnSpan > columns)
                {
                    Report("7.2-42", string.Create(CultureInfo.InvariantCulture, $"row {row + 1} of a table spans more than the {columns} columns of its first row"), cell.Reference ?? reference);
                    return;
                }

                for (int y = row; y < row + rowSpan; y++)
                {
                    for (int x = column; x < column + columnSpan; x++)
                    {
                        if (covered[(y * width) + x])
                        {
                            Report("7.2-15", string.Create(CultureInfo.InvariantCulture, $"a cell in row {row + 1} of a table overlaps another cell"), cell.Reference ?? reference);
                            return;
                        }

                        covered[(y * width) + x] = true;
                    }
                }

                column += columnSpan;
            }
        }

        for (int row = 0; row < rows.Count; row++)
        {
            for (int column = 0; column < width; column++)
            {
                if (!covered[(row * width) + column])
                {
                    Report("7.2-43", string.Create(CultureInfo.InvariantCulture, $"row {row + 1} of a table spans fewer than the {columns} columns of its first row"), reference);
                    return;
                }
            }
        }
    }

    private static List<PdfStructureElement> Cells(PdfStructureElement row) =>
        [.. row.Children.OfType<PdfStructureElement>().Where(cell => cell.StandardType?.Name is "TH" or "TD")];

    /// <summary>A cell's <c>RowSpan</c> or <c>ColSpan</c> (ISO 32000-2 Table 384): 1 unless a positive integer says otherwise.</summary>
    private static int Span(PdfStructureElement cell, CosName attribute) =>
        cell.GetAttributeValue(Table, attribute) is CosInteger { Value: >= 1 and <= int.MaxValue } span ? (int)span.Value : 1;

    /// <summary>
    /// Every ID a cell's <c>Headers</c> names is that of a header cell of the same table (ISO 32000-2 §14.8.5.7; veraPDF rule
    /// 7.5-2, PDF/UA-2 8.2.5.26-6): the <c>ID</c> of one of its TH cells, or a name the root's <c>IDTree</c> maps to one
    /// (ISO 32000-2 Table 354), as veraPDF resolves it.
    /// </summary>
    private void CheckTableHeaders(List<PdfStructureElement> cells)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var headerCells = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        foreach (PdfStructureElement cell in cells)
        {
            if (cell.StandardType!.Name != "TH")
            {
                continue;
            }

            headerCells.Add(cell.Dictionary);
            if (cell.Id is { } id)
            {
                ids.Add(Encoding.Latin1.GetString(id.Bytes));
            }
        }

        PdfNameTree? idTree = null;
        bool idTreeRead = false;
        foreach (PdfStructureElement cell in cells)
        {
            if (cell.GetAttributeValue(Table, Headers) is not CosArray headers)
            {
                continue;
            }

            foreach (CosObject item in headers)
            {
                if (Resolve(item) is not CosString header || ids.Contains(Encoding.Latin1.GetString(header.Bytes)))
                {
                    continue;
                }

                if (!idTreeRead)
                {
                    idTree = _root?.IdTree;
                    idTreeRead = true;
                }

                if (idTree is null || !idTree.TryGetValue(header, out CosObject? target) || Resolve(target) is not CosDictionary named || !headerCells.Contains(named))
                {
                    Report("7.5-2", $"a table cell's Headers names '{header.DecodeText()}', which is not the ID of a header cell (TH) of its table", cell.Reference);
                    break;
                }
            }
        }
    }
}
