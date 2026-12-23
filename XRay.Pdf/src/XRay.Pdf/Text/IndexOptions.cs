namespace XRay.Pdf.Text;

/// <summary>How <see cref="PdfPage.ExtractIndexText(IndexOptions?)"/> normalizes a page's text for a search index, set fluently with <c>With*</c> methods.</summary>
/// <remarks>
/// ISO 32000-2 §9.10 (extraction of text content) and §14.8.2.2 (artifacts). Case and diacritics fold as a literal
/// <see cref="TextQuery"/> folds them, from the compatibility decomposition table the library ships, so the result does not depend
/// on the host's globalization data. Index a document and normalize its queries (<see cref="PageIndexText.Normalize"/>) with options
/// of the same values.
/// </remarks>
public sealed class IndexOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether upper and lower case fold to lower case. Default <see langword="true"/>, as a
    /// <see cref="TextQuery"/> ignores case unless <see cref="TextQuery.MatchCase"/> is set.
    /// </summary>
    public bool FoldCase { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether accents and other combining marks are dropped ("é" indexes as "e"). Default
    /// <see langword="true"/>, as a <see cref="TextQuery"/> ignores them unless <see cref="TextQuery.MatchDiacritics"/> is set.
    /// Compatibility characters ("ﬁ", full-width "Ａ") always fold to what they stand for.
    /// </summary>
    public bool FoldDiacritics { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether a word hyphenated at a line end is joined: the hyphen and the line break go, so
    /// "exam-" at the end of one line and "ple" at the start of the next index as "example". A hyphen (U+002D or U+2010) joins
    /// when a letter precedes it and a lower-case letter starts the next line; a soft hyphen (U+00AD) when any letter does. Default
    /// <see langword="true"/>.
    /// </summary>
    public bool JoinHyphenation { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether artifacts (running heads, page numbers, decoration) are indexed. Default
    /// <see langword="false"/>, as <see cref="PdfPage.ExtractText()"/> leaves them out.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.2.2; <see cref="TextExtractionOptions.IncludeArtifacts"/>.</remarks>
    public bool IncludeArtifacts { get; set; }

    /// <summary>Sets <see cref="FoldCase"/>.</summary>
    /// <param name="fold">Whether case folds to lower case.</param>
    /// <returns>These options.</returns>
    public IndexOptions WithFoldCase(bool fold = true)
    {
        FoldCase = fold;
        return this;
    }

    /// <summary>Sets <see cref="FoldDiacritics"/>.</summary>
    /// <param name="fold">Whether combining marks are dropped.</param>
    /// <returns>These options.</returns>
    public IndexOptions WithFoldDiacritics(bool fold = true)
    {
        FoldDiacritics = fold;
        return this;
    }

    /// <summary>Sets <see cref="JoinHyphenation"/>.</summary>
    /// <param name="join">Whether words hyphenated at a line end are joined.</param>
    /// <returns>These options.</returns>
    public IndexOptions WithJoinHyphenation(bool join = true)
    {
        JoinHyphenation = join;
        return this;
    }

    /// <summary>Sets <see cref="IncludeArtifacts"/>.</summary>
    /// <param name="include">Whether artifacts are indexed.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §14.8.2.2.</remarks>
    public IndexOptions WithArtifacts(bool include = true)
    {
        IncludeArtifacts = include;
        return this;
    }
}
