namespace XRay.Pdf;

/// <summary>The order in which the annotations of a page are visited with the keyboard: the page's <c>Tabs</c> entry.</summary>
/// <remarks>ISO 32000-2 §12.5.1 and §7.7.3.3, Table 31 (PDF 1.5; <see cref="Annotations"/> and <see cref="Widgets"/> PDF 2.0).</remarks>
public enum PdfTabOrder
{
    /// <summary>The page has no <c>Tabs</c> entry: the order is the processor's choice.</summary>
    Unspecified,

    /// <summary>Row order (<c>R</c>): rows running horizontally across the page, from the topmost row down.</summary>
    Row,

    /// <summary>Column order (<c>C</c>): columns running vertically, each from its top down.</summary>
    Column,

    /// <summary>Structure order (<c>S</c>): the order in which the annotations appear in the structure tree.</summary>
    Structure,

    /// <summary>Annotations array order (<c>A</c>, PDF 2.0): the order of the page's <c>Annots</c> array.</summary>
    Annotations,

    /// <summary>Widget order (<c>W</c>, PDF 2.0): widget annotations in <c>Annots</c> array order, then the other annotations in row order.</summary>
    Widgets,
}
