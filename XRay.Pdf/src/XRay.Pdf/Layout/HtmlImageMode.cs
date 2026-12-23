namespace XRay.Pdf.Layout;

/// <summary>How <see cref="LayoutTree.SaveHtml"/> writes the image of a figure.</summary>
/// <remarks>ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>) and §14.9.3 (alternate descriptions, written as the <c>alt</c> attribute).</remarks>
public enum HtmlImageMode
{
    /// <summary>Each image is a <c>data:</c> URL in its <c>img</c> element, so the HTML stands alone.</summary>
    Embedded = 0,

    /// <summary>Each image is written to the stream <see cref="HtmlSaveOptions.ImageSink"/> returns, and its <c>img</c> element names the file.</summary>
    External,

    /// <summary>No image is written: a figure is its alternate description and its caption.</summary>
    None,
}
