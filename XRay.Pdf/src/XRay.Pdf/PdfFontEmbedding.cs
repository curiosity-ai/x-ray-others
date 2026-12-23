namespace XRay.Pdf;

/// <summary>The outcome of <see cref="PdfDocument.EmbedFonts()"/>: the fonts it embedded and those it could not, with the reason.</summary>
/// <remarks>
/// ISO 32000-2 §9.9.1 and §9.9.2. A font that is not embedded is also recorded on <see cref="PdfDocument.Diagnostics"/> as a
/// <c>FontNotEmbeddable</c> warning, which strict mode throws.
/// </remarks>
public sealed class PdfFontEmbedding
{
    internal PdfFontEmbedding(IReadOnlyList<string> embedded, IReadOnlyList<string> notEmbedded)
    {
        Embedded = embedded;
        NotEmbedded = notEmbedded;
    }

    /// <summary>
    /// Gets the fonts embedded, one each, with the program and how much of it: <c>Helvetica (TrueType subset of LiberationSans, 41 glyphs)</c>.
    /// </summary>
    public IReadOnlyList<string> Embedded { get; }

    /// <summary>Gets the fonts in scope left unembedded, one each, with the font name and the reason.</summary>
    public IReadOnlyList<string> NotEmbedded { get; }

    /// <summary>Gets a value indicating whether every non-embedded font in scope was embedded: <see cref="NotEmbedded"/> is empty.</summary>
    public bool IsComplete => NotEmbedded.Count == 0;
}
