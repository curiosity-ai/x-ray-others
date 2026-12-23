using XRay.Pdf.Graphics;

namespace XRay.Pdf.Text;

/// <summary>
/// A page's text ready for a search index: the normalized text, its word tokens with their offsets, and the way back from a stored
/// hit (an offset and a length) to the quads to highlight. Lucene.NET, SQLite FTS5, Azure AI Search or Elasticsearch can index the
/// tokens; the library ships no index of its own.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.10 (extraction of text content), §14.8.2.2 (artifacts), §14.8.2.4 (hidden content) and §14.8.2.6 (Unicode mapping
/// in tagged PDF); UAX #29 (word boundaries). The text is <see cref="SearchableText.Text"/> (the page's words in reading order joined by
/// single spaces) folded as a literal <see cref="TextQuery"/> folds it, so a query normalized with <see cref="Normalize"/> matches
/// what was indexed and <see cref="GetQuads"/> lands on the glyphs core search highlights for the same text.
/// </para>
/// <para>
/// Invisible text (an OCR layer over a scanned image) is indexed. Text hidden by optional content is not, and neither is the text of
/// form fields and annotations, which is not part of the page's content. Immutable; safe to share between threads.
/// </para>
/// </remarks>
public sealed class PageIndexText
{
    private readonly SearchableText _searchable;
    private readonly int[] _source;

    private PageIndexText(int pageIndex, string text, int[] source, SearchableText searchable, IndexToken[] tokens)
    {
        PageIndex = pageIndex;
        Text = text;
        _source = source;
        _searchable = searchable;
        Tokens = tokens;
    }

    /// <summary>Gets the zero-based page the text is from, or -1 when the page is no longer in its document.</summary>
    public int PageIndex { get; }

    /// <summary>Gets the normalized page text that <see cref="IndexToken.Start"/> and <see cref="GetQuads"/> offsets index.</summary>
    /// <remarks>ISO 32000-2 §9.10 and §14.8.2.6.2.</remarks>
    public string Text { get; }

    /// <summary>
    /// Gets the word tokens of <see cref="Text"/>, in order: the word segments of UAX #29 (Unicode 16.0.0, every rule) that hold a
    /// letter, a digit or an ideograph, so each Han ideograph and Hiragana character is a token and emoji and flags are none. There is
    /// no dictionary segmentation: a run of Thai, Lao, Myanmar or Khmer letters (scripts written without spaces) is one token.
    /// Empty for a page without text.
    /// </summary>
    /// <remarks>UAX #29 §4.1.1, with the run of Line_Break SA letters as its one tailoring.</remarks>
    public IReadOnlyList<IndexToken> Tokens { get; }

    /// <summary>Gets the quads that show a stretch of <see cref="Text"/>: a stored hit back to the geometry to highlight.</summary>
    /// <param name="start">Where the stretch starts in <see cref="Text"/>.</param>
    /// <param name="length">Its length; 0 for none.</param>
    /// <returns>
    /// The quads in default user space, one per line the stretch covers, each from its first glyph's left edge to its last glyph's
    /// right edge, as <see cref="TextMatch.Quads"/> has them for a match of the same text; empty when no glyph shows the stretch.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> or <paramref name="length"/> is negative, or the stretch ends past <see cref="Text"/>.</exception>
    /// <remarks>ISO 32000-2 §9.4.4 (glyph boxes) and §14.9.4 (a replacement covers every glyph it stands for).</remarks>
    public IReadOnlyList<Quad> GetQuads(int start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Text.Length - start);
        return length == 0 ? [] : _searchable.GetTextQuads(_source[start], _source[start + length - 1]);
    }

    /// <summary>Normalizes a query as page text is normalized for the index, so the two compare equal.</summary>
    /// <param name="text">The query.</param>
    /// <param name="options">The options the index was built with; <see langword="null"/> for the defaults.</param>
    /// <returns>The text folded as <see cref="Text"/> is, with runs of white space collapsed to single spaces and trimmed, as a literal <see cref="TextQuery"/> folds its text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static string Normalize(string text, IndexOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new IndexOptions();
        return SearchableText.FoldText(text, !options.FoldCase, !options.FoldDiacritics);
    }

    /// <summary>Normalizes a query (<see cref="Normalize"/>) and splits it into tokens as page text is split.</summary>
    /// <param name="text">The query.</param>
    /// <param name="options">The options the index was built with; <see langword="null"/> for the defaults.</param>
    /// <returns>The tokens, each with <see cref="IndexToken.PageIndex"/> -1 and offsets into the normalized query.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<IndexToken> Tokenize(string text, IndexOptions? options = null)
    {
        var tokens = new List<IndexToken>();
        WordSegmenter.Tokenize(Normalize(text, options), -1, tokens);
        return tokens;
    }

    /// <summary>Normalizes and tokenizes a page's extracted text.</summary>
    internal static PageIndexText Create(TextPage page, int pageIndex, IndexOptions options)
    {
        SearchableText searchable = page.Searchable;
        (string text, int[] source) = searchable.FoldForIndex(!options.FoldCase, !options.FoldDiacritics, options.JoinHyphenation ? page.PlainText : null);
        var tokens = new List<IndexToken>();
        WordSegmenter.Tokenize(text, pageIndex, tokens);
        return new PageIndexText(pageIndex, text, source, searchable, [.. tokens]);
    }
}
