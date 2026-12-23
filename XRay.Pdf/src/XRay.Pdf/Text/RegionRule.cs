namespace XRay.Pdf.Text;

/// <summary>A field whose value is the text inside a region of a page, fixed or placed relative to an anchor text.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.10 and §14.8.2.5. The value is the words whose quad's center lies in the region, in reading order, joined by a
/// space within a line and a line feed between lines.
/// </para>
/// <para>
/// Without <see cref="AnchorText"/>, <see cref="Region"/> is in the default user space (§8.3.2.3) of page <see cref="PageIndex"/>.
/// With one, the anchor is searched in the whole document as a literal label is (case and diacritics ignored, not inside a longer word), and every match
/// in reading order is a candidate: the region is translated by the point at the match's top-left corner as the page is displayed,
/// so its coordinates are offsets in user-space units from that corner (a region below the anchor has negative y on an unrotated
/// page). The anchor's own words are left out of the value. A template with an anchor keeps working when the layout shifts.
/// </para>
/// </remarks>
public sealed class RegionRule : ExtractionRule
{
    private readonly string? _anchorText;

    /// <summary>Creates a rule for a region.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="region">The region: in default user space, or offsets from the anchor when <see cref="AnchorText"/> is set.</param>
    /// <param name="pageIndex">The zero-based page of a fixed region; ignored when <see cref="AnchorText"/> is set.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/>, empty or white space.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is negative.</exception>
    /// <remarks>ISO 32000-2 §8.3.2.3 (user space) and §7.9.5 (rectangles).</remarks>
    public RegionRule(string name, PdfRectangle region, int pageIndex = 0)
        : base(name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        Region = region;
        PageIndex = pageIndex;
    }

    /// <summary>Gets the region, in default user space or relative to the anchor.</summary>
    /// <remarks>ISO 32000-2 §8.3.2.3 and §7.9.5.</remarks>
    public PdfRectangle Region { get; }

    /// <summary>Gets the zero-based page of a fixed region.</summary>
    public int PageIndex { get; }

    /// <summary>Gets the text that places the region, or <see langword="null"/> (the default) for a fixed region.</summary>
    /// <exception cref="ArgumentException">The value is empty or white space.</exception>
    public string? AnchorText
    {
        get => _anchorText;
        init
        {
            if (value is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                AnchorQuery = new TextQuery(value);
            }

            _anchorText = value;
        }
    }

    /// <summary>The anchor's query, built once.</summary>
    internal TextQuery? AnchorQuery { get; private init; }
}
