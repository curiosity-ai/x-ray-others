namespace XRay.Cab.Internal;

/// <summary>Reads one file out of its folder, forward only.</summary>
internal sealed class CabEntryStream(CabArchive archive, FolderReader reader, CabEntry entry, CancellationToken cancellationToken) : Stream
{
    private FolderReader? _reader = reader;
    private long _position;

    public override bool CanRead => _reader is not null;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => entry.Length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_reader is null, this);

        int wanted = (int)Math.Min(buffer.Length, entry.Length - _position);

        if (wanted == 0)
        {
            return 0;
        }

        _reader.SkipTo(entry.Offset + _position, cancellationToken);
        int read = _reader.Read(buffer[..wanted], cancellationToken);

        if (read == 0)
        {
            throw new CabFormatException($"The cabinet ends inside '{entry.Name}'.");
        }

        _position += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<int>(cancellationToken);
        }

        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _reader is { } reader)
        {
            _reader = null;
            archive.Return(reader);
        }

        base.Dispose(disposing);
    }
}
