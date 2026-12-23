namespace XRay.Pdf.Layout;

/// <summary>
/// Options for splitting a layout tree into chunks (<see cref="LayoutTree.Chunk"/>). Immutable: each <c>With*</c> member returns a
/// changed copy, so one instance is safe to share between threads.
/// </summary>
/// <remarks>ISO 32000-2 §14.8.4 (the structure types that bound chunks) and §14.8.2.5 (logical content order).</remarks>
public sealed class ChunkOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ChunkOptions"/> class with the defaults: at most 2,000 characters a chunk, 200
    /// characters of overlap, tables kept whole, plain text.
    /// </summary>
    public ChunkOptions()
    {
    }

    private ChunkOptions(ChunkOptions other)
    {
        MaxCharacters = other.MaxCharacters;
        OverlapCharacters = other.OverlapCharacters;
        KeepTablesWhole = other.KeepTablesWhole;
        Format = other.Format;
    }

    /// <summary>
    /// Gets the most UTF-16 units of <see cref="LayoutChunk.Text"/> a chunk holds. Default 2,000. A chunk is longer only when one table
    /// row with the table's header row is.
    /// </summary>
    public int MaxCharacters { get; private init; } = 2000;

    /// <summary>
    /// Gets how many UTF-16 units at most a chunk repeats at its start of the last whole sentences of the previous chunk, when a section
    /// is too long for one chunk and the previous chunk ends with a paragraph. Default 200; at most half of <see cref="MaxCharacters"/>
    /// is used. 0 repeats nothing.
    /// </summary>
    public int OverlapCharacters { get; private init; } = 200;

    /// <summary>
    /// Gets a value indicating whether a table that fits in a chunk is never split: it starts a new chunk when the current one has no
    /// room for it. A table longer than <see cref="MaxCharacters"/> is split between rows either way, each part repeating the header
    /// row. When <see langword="false"/>, a table's rows fill the room left in the current chunk. Default <see langword="true"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.3.</remarks>
    public bool KeepTablesWhole { get; private init; } = true;

    /// <summary>Gets how the chunks' text is written. Default <see cref="ChunkFormat.PlainText"/>.</summary>
    public ChunkFormat Format { get; private init; }

    /// <summary>Returns a copy whose chunks hold at most <paramref name="max"/> UTF-16 units of text.</summary>
    /// <param name="max">The limit, at least 1.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> is less than 1.</exception>
    public ChunkOptions WithMaxCharacters(int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        return new(this) { MaxCharacters = max };
    }

    /// <summary>Returns a copy whose chunks repeat at most <paramref name="characters"/> UTF-16 units of the previous chunk's last sentences.</summary>
    /// <param name="characters">The overlap, 0 for none.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="characters"/> is negative.</exception>
    public ChunkOptions WithOverlap(int characters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characters);
        return new(this) { OverlapCharacters = characters };
    }

    /// <summary>Returns a copy that keeps a table that fits in a chunk whole, or lets its rows fill the room left in the current chunk.</summary>
    /// <param name="keep">Whether to keep tables whole.</param>
    /// <returns>The changed copy.</returns>
    /// <remarks>ISO 32000-2 §14.8.4.8.3.</remarks>
    public ChunkOptions WithTablesWhole(bool keep) => new(this) { KeepTablesWhole = keep };

    /// <summary>Returns a copy whose chunks' text is written in <paramref name="format"/>.</summary>
    /// <param name="format">The format.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is not a defined value.</exception>
    public ChunkOptions WithFormat(ChunkFormat format)
    {
        if (format is not (ChunkFormat.PlainText or ChunkFormat.Markdown))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "Not a defined chunk format.");
        }

        return new(this) { Format = format };
    }
}
