namespace XRay.Pdf.Rendering;

/// <summary>Where a <see cref="DisplayGroup"/> comes from.</summary>
/// <remarks>ISO 32000-2 §11.4. Also §11.7.4.</remarks>
public enum DisplayGroupKind
{
    /// <summary>A transparency group XObject painted by <c>Do</c> (§11.6.6, Table 145).</summary>
    Transparency,

    /// <summary>
    /// The page group (§11.4.7): of a page whose dictionary has a transparency <c>Group</c> entry, or of one without when its content
    /// uses a blend mode other than Normal (the only content an isolated group composites differently from painting onto the page).
    /// </summary>
    Page,

    /// <summary>
    /// The implicit non-isolated knockout group around a combined fill and stroke (<c>B</c>, <c>B*</c>, <c>b</c>, <c>b*</c>, and a
    /// glyph in text rendering mode 2 or 6) painted with an alpha below 1 or a blend mode other than Normal (§11.7.4.4).
    /// </summary>
    FillAndStroke,

    /// <summary>
    /// The implicit non-isolated knockout group of a text object (<c>BT</c> to <c>ET</c>) shown with text knockout on (<c>TK</c>
    /// true, the initial value): each glyph is one element, so a later glyph replaces an earlier one where they overlap (§9.3.8).
    /// Recorded only when it changes the result: two glyphs or more, painted with an alpha below 1, a blend mode other than Normal
    /// or a soft mask.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.3.8.</remarks>
    Text,
}
