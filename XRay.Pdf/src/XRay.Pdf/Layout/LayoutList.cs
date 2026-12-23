using XRay.Pdf.Structure;

namespace XRay.Pdf.Layout;

/// <summary>
/// A list of a layout tree: its items are its <see cref="LayoutNodeKind.ListItem"/> children, each with an optional
/// <see cref="LayoutNodeKind.Label"/> and a <see cref="LayoutNodeKind.ListBody"/> that holds any nested list.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.8.2, Table 370 (<c>L</c>, <c>LI</c>, <c>LBody</c>) and Table 368 (<c>Lbl</c>); §14.8.5.5, Table 382
/// (<c>ListNumbering</c>, <c>ContinuedList</c>, <c>ContinuedFrom</c>).
/// </remarks>
public sealed class LayoutList : LayoutNode
{
    internal LayoutList(PdfStructureElement? element, string numbering)
        : base(LayoutNodeKind.List, element)
    {
        Numbering = numbering;
    }

    /// <summary>
    /// Gets how the items are numbered, as a <c>ListNumbering</c> value: <c>None</c>, <c>Unordered</c>, <c>Description</c>,
    /// <c>Disc</c>, <c>Circle</c>, <c>Square</c>, <c>Ordered</c>, <c>Decimal</c>, <c>UpperRoman</c>, <c>LowerRoman</c>,
    /// <c>UpperAlpha</c> or <c>LowerAlpha</c>. For a tagged list it is the element's attribute in effect (<c>None</c> by default, or
    /// whatever name the file holds); for a detected list it is read from the items' markers (<c>Unordered</c> for a bullet that is
    /// not a disc, circle or square).
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.5.5, Table 385 (<c>ListNumbering</c>; PDF 2.0 adds <c>Unordered</c>, <c>Description</c> and <c>Ordered</c>).</remarks>
    public string Numbering { get; }

    /// <summary>
    /// Gets the list this one continues, so their items number as one list: the list its <c>ContinuedFrom</c> attribute names by
    /// element ID, else, when <c>ContinuedList</c> is <see langword="true"/>, the list before it in reading order at the same level
    /// of list nesting. <see langword="null"/> when the list continues none, or the list it continues is not in the tree.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.8.5.5, Table 382 (<c>ContinuedList</c>, <c>ContinuedFrom</c>, PDF 2.0): "If the ContinuedFrom attribute is
    /// not present, the continuation is from the preceding list at the same level in the structure hierarchy." The level is the
    /// number of lists the list is nested in. A <c>ContinuedFrom</c> that names no list is taken as absent. Lists detected from a
    /// page's geometry continue none.
    /// </remarks>
    public LayoutList? ContinuedFrom { get; internal set; }
}
