namespace XRay.Email.Archives.Mbox;

/// <summary>A stretch of the mailbox. It keeps its own position, so several can be read at the same time.</summary>
internal sealed class MboxStream(MboxArchive archive, long start, long length, CancellationToken openToken) : Stream
{
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(Span<byte> buffer)
    {
        openToken.ThrowIfCancellationRequested();
        var count = (int)Math.Clamp(length - _position, 0, buffer.Length);
        if (count == 0)
        {
            return 0;
        }

        var read = archive.ReadAt(start + _position, buffer[..count]);
        if (read == 0)
        {
            throw new MailArchiveException("The mailbox ends early.");
        }

        _position += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => length + offset,
    };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Takes one <c>&gt;</c> off the lines that got it because they start with <c>From </c>. In the mboxrd form lines that
/// already had some got one too.
/// </summary>
internal sealed class MboxUnquotingStream(Stream source, long headerLength, bool anyDepth) : Stream
{
    private const int MaxQuotes = 1024;

    private readonly byte[] _buffer = new byte[32 * 1024];
    private int _start;
    private int _end;
    private long _header = headerLength; // what is left of the header, which is not changed
    private bool _atLineStart = true;
    private bool _sourceEnded;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        var total = 0;
        while (total < buffer.Length)
        {
            if (_end - _start <= MaxQuotes + 5 && !_sourceEnded)
            {
                Fill();
            }

            var data = _buffer.AsSpan(_start, _end - _start);
            if (data.IsEmpty)
            {
                break;
            }

            if (_header == 0 && _atLineStart && IsQuoted(data))
            {
                _start++;
                _atLineStart = false;
                continue;
            }

            int count;
            if (_header > 0)
            {
                count = (int)Math.Min(_header, data.Length);
            }
            else
            {
                var newLine = data.IndexOf((byte)'\n');
                count = newLine < 0 ? data.Length : newLine + 1;
            }

            count = Math.Min(count, buffer.Length - total);
            data[..count].CopyTo(buffer[total..]);
            _header -= Math.Min(_header, count);
            _atLineStart = data[count - 1] == (byte)'\n';
            _start += count;
            total += count;
        }

        return total;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            source.Dispose();
        }

        base.Dispose(disposing);
    }

    private bool IsQuoted(ReadOnlySpan<byte> line)
    {
        var quotes = line.IndexOfAnyExcept((byte)'>');
        return quotes > 0 && (quotes == 1 || (anyDepth && quotes <= MaxQuotes)) && line[quotes..].StartsWith("From "u8);
    }

    private void Fill()
    {
        _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
        _end -= _start;
        _start = 0;
        var read = source.ReadAtLeast(_buffer.AsSpan(_end), _buffer.Length - _end, throwOnEndOfStream: false);
        _sourceEnded = read < _buffer.Length - _end;
        _end += read;
    }
}
