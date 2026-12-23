namespace XRay.Publisher.Internal;

/// <summary>What the readers share: the limits, the warnings and the caller's token.</summary>
internal sealed class ReadContext(PublisherLoadOptions options, CancellationToken token)
{
    /// <summary>Groups nested deeper than this are cut. Recursion follows groups, and a stack overflow cannot be caught.</summary>
    public const int MaxDepth = 64;

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private int _shapes;
    private long _records;
    private long _bytes;

    public PublisherLoadOptions Options { get; } = options;

    public CancellationToken Token { get; } = token;

    public List<string> Warnings { get; } = [];

    public void Warn(string message)
    {
        if (Warnings.Count < Options.MaxWarnings && _seen.Add(message))
        {
            Warnings.Add(message);
        }
    }

    public void CountShape()
    {
        Token.ThrowIfCancellationRequested();
        if (++_shapes > Options.MaxShapes)
        {
            throw new PublisherFormatException($"The file has more than {Options.MaxShapes} shapes (PublisherLoadOptions.MaxShapes).");
        }
    }

    /// <summary>Counts a field or a record, so that a small file cannot cost much time.</summary>
    public void CountRecord()
    {
        if ((++_records & 0x3FF) == 0)
        {
            Token.ThrowIfCancellationRequested();
            if (_records > Options.MaxRecords)
            {
                throw new PublisherFormatException($"The file has more than {Options.MaxRecords} records (PublisherLoadOptions.MaxRecords).");
            }
        }
    }

    /// <summary>Counts what was decompressed, so that a small file cannot fill the memory.</summary>
    public void CountBytes(long count)
    {
        Token.ThrowIfCancellationRequested();
        if ((_bytes += count) > Options.MaxDecompressedSize)
        {
            throw new PublisherFormatException("The file expands to more than PublisherLoadOptions.MaxDecompressedSize allows.");
        }
    }
}
