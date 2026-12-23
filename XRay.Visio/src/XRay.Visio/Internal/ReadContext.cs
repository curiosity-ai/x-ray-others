namespace XRay.Visio.Internal;

/// <summary>What the readers share: the limits, the warnings and the caller's token.</summary>
internal sealed class ReadContext(VisioLoadOptions options, CancellationToken token)
{
    /// <summary>Groups nested deeper than this are cut. Recursion follows groups, and a stack overflow cannot be caught.</summary>
    public const int MaxDepth = 64;

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private int _shapes;
    private long _cells;
    private long _bytes;

    public VisioLoadOptions Options { get; } = options;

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
            throw new VisioFormatException($"The drawing has more than {Options.MaxShapes} shapes (VisioLoadOptions.MaxShapes).");
        }
    }

    public void CountCell()
    {
        if ((++_cells & 0xFFF) == 0)
        {
            Token.ThrowIfCancellationRequested();
            if (_cells > Options.MaxCells)
            {
                throw new VisioFormatException($"The drawing has more than {Options.MaxCells} cells (VisioLoadOptions.MaxCells).");
            }
        }
    }

    /// <summary>Counts what was decompressed, so that a small file cannot fill the memory.</summary>
    public void CountBytes(long count)
    {
        Token.ThrowIfCancellationRequested();
        if ((_bytes += count) > Options.MaxDecompressedSize)
        {
            throw new VisioFormatException("The file expands to more than VisioLoadOptions.MaxDecompressedSize allows.");
        }
    }
}
