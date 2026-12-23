namespace XRay.Pdf.Layout;

/// <content>The logical tables of the layout tree: ISO 32000-2 §14.8.4.8.3.</content>
public sealed partial class LayoutTree
{
    /// <summary>
    /// Gets the tables of the tree in reading order, one for each logical table: a table split over pages is listed once, as its first
    /// part, whose <see cref="LayoutTable.ToGrid"/> and <see cref="LayoutTable.SaveCsv"/> take in the parts that continue it.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.8.4.8.3 (Table 371): a table broken across pages is one <c>Table</c> element. A table inside a cell of another
    /// is not listed; its text is in that cell's. A table with no columns is listed, and its grid is empty. The list is gathered from
    /// the tree on each read, so the tree carries nothing more for it. Safe to read from several threads.
    /// </remarks>
    public IReadOnlyList<LayoutTable> Tables
    {
        get
        {
            var found = new List<LayoutTable>();
            Collect(Root, found);
            return found;
        }
    }

    private void Collect(LayoutNode node, List<LayoutTable> found)
    {
        foreach (LayoutNode child in node.Children)
        {
            if (child is LayoutTable table)
            {
                if (table.PreviousPart is not { } previous || !InTree(previous))
                {
                    found.Add(table);
                }

                continue;
            }

            Collect(child, found);
        }
    }

    private bool InTree(LayoutNode node)
    {
        while (node.Parent is { } parent)
        {
            node = parent;
        }

        return ReferenceEquals(node, Root);
    }
}
