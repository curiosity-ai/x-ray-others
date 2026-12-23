namespace XRay.Pdf.Text;

/// <summary>One word of a page's normalized text, as a search index stores it: the word, its page and where it is in the page's text.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.10 and §14.8.2.6.2. Store the page, start and length with the word; <see cref="PageIndexText.GetQuads"/> turns them
/// back into the quads to highlight.
/// </para>
/// <para>
/// A token is a view over the normalized text it came from, so tokenizing allocates nothing per word. <see cref="Span"/> reads the
/// word in place; <see cref="Text"/> makes a string of it each time it is read. Two tokens are equal when their words, pages and
/// offsets are.
/// </para>
/// </remarks>
public readonly struct IndexToken : IEquatable<IndexToken>
{
    private readonly string? _source;
    private readonly int _offset;

    /// <summary>Initializes a token of a word given on its own.</summary>
    /// <param name="text">The word, normalized.</param>
    /// <param name="pageIndex">The zero-based page, or -1 for a token of a text tokenized on its own.</param>
    /// <param name="start">Where the word starts in <see cref="PageIndexText.Text"/>, in UTF-16 code units.</param>
    /// <param name="length">The word's length in UTF-16 code units: the length of <paramref name="text"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="length"/> is not the length of <paramref name="text"/>.</exception>
    public IndexToken(string text, int pageIndex, int start, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (length != text.Length)
        {
            throw new ArgumentException("The length must be the length of the text.", nameof(length));
        }

        (_source, _offset, PageIndex, Start, Length) = (text, 0, pageIndex, start, length);
    }

    /// <summary>A token over <paramref name="source"/> from <paramref name="start"/>, without copying the word.</summary>
    internal IndexToken(string source, int pageIndex, int start, int length, bool view)
    {
        _ = view;
        (_source, _offset, PageIndex, Start, Length) = (source, start, pageIndex, start, length);
    }

    /// <summary>Gets the word, normalized: <see cref="PageIndexText.Text"/> from <see cref="Start"/> for <see cref="Length"/> characters.</summary>
    /// <remarks>A new string each time it is read; <see cref="Span"/> reads the word without allocating.</remarks>
    public string Text => _source is null ? string.Empty : _offset == 0 && Length == _source.Length ? _source : _source.Substring(_offset, Length);

    /// <summary>Gets the word in place, without allocating.</summary>
    public ReadOnlySpan<char> Span => _source is null ? [] : _source.AsSpan(_offset, Length);

    /// <summary>Gets the zero-based page, or -1 for a token of a text tokenized on its own (<see cref="PageIndexText.Tokenize"/>).</summary>
    public int PageIndex { get; }

    /// <summary>Gets where the word starts in <see cref="PageIndexText.Text"/>, in UTF-16 code units.</summary>
    public int Start { get; }

    /// <summary>Gets the word's length in UTF-16 code units.</summary>
    public int Length { get; }

    /// <summary>Whether two tokens have the same word, page and offsets.</summary>
    public static bool operator ==(IndexToken left, IndexToken right) => left.Equals(right);

    /// <summary>Whether two tokens differ in their word, page or offsets.</summary>
    public static bool operator !=(IndexToken left, IndexToken right) => !left.Equals(right);

    /// <summary>Deconstructs the token into its word, page and offsets.</summary>
    /// <param name="text">The word (<see cref="Text"/>).</param>
    /// <param name="pageIndex">The page.</param>
    /// <param name="start">The start.</param>
    /// <param name="length">The length.</param>
    public void Deconstruct(out string text, out int pageIndex, out int start, out int length) =>
        (text, pageIndex, start, length) = (Text, PageIndex, Start, Length);

    /// <inheritdoc/>
    public bool Equals(IndexToken other) =>
        PageIndex == other.PageIndex && Start == other.Start && Length == other.Length && Span.SequenceEqual(other.Span);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is IndexToken other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(string.GetHashCode(Span, StringComparison.Ordinal), PageIndex, Start, Length);

    /// <inheritdoc/>
    public override string ToString() => $"IndexToken {{ Text = {Text}, PageIndex = {PageIndex}, Start = {Start}, Length = {Length} }}";
}
