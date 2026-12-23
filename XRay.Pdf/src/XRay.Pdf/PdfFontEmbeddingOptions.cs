namespace XRay.Pdf;

/// <summary>Options for <see cref="PdfDocument.EmbedFonts(PdfFontEmbeddingOptions)"/>: which fonts are embedded.</summary>
/// <remarks>ISO 32000-2 §9.6.2.2 (the standard 14 fonts) and §9.9.</remarks>
public sealed class PdfFontEmbeddingOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether a font named after one of the standard 14 fonts (Helvetica, Times-Roman, Courier,
    /// Symbol, ZapfDingbats and their styles, §9.6.2.2) is embedded too. The default is <see langword="true"/>. When
    /// <see langword="false"/>, those fonts are left as they are and are not listed in <see cref="PdfFontEmbedding.NotEmbedded"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.6.2.2: a name another font is known by (Arial for Helvetica) is not one of the fourteen.</remarks>
    public bool IncludeStandard14 { get; set; } = true;

    /// <summary>
    /// Gets or sets the pages whose fonts are embedded, by index; <see langword="null"/> (the default) for every page. The fonts in
    /// scope are those the pages' content, forms, patterns, Type 3 glyphs and annotation appearances use.
    /// </summary>
    public Range? Pages { get; set; }

    /// <summary>Sets <see cref="IncludeStandard14"/>.</summary>
    /// <param name="include">Whether fonts named after a standard 14 font are embedded.</param>
    /// <returns>These options.</returns>
    public PdfFontEmbeddingOptions WithStandard14(bool include = true)
    {
        IncludeStandard14 = include;
        return this;
    }

    /// <summary>Sets <see cref="Pages"/>.</summary>
    /// <param name="pages">The pages, by index; <see langword="null"/> for every page.</param>
    /// <returns>These options.</returns>
    public PdfFontEmbeddingOptions WithPages(Range? pages)
    {
        Pages = pages;
        return this;
    }
}
