namespace XRay.Pdf.Text;

/// <summary>Where a <see cref="LabelRule"/> looks for its value, relative to the label, in the page's display orientation.</summary>
/// <remarks>ISO 32000-2 §9.10 and §7.7.3.3 (Table 31, <c>Rotate</c>): right and below are as the page is displayed, its rotation applied.</remarks>
public enum ValueDirection
{
    /// <summary>The words after the label on the same line; the default.</summary>
    Right = 0,

    /// <summary>The nearest line below the label whose words overlap the label horizontally.</summary>
    Below = 1,

    /// <summary>Right first; below when nothing on the right qualifies.</summary>
    RightOrBelow = 2,
}
