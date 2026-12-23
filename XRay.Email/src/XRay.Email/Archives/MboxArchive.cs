using System.Buffers;
using System.Globalization;
using XRay.Email.Archives.Mbox;
using XRay.Email.Msg.Mime;

namespace XRay.Email.Archives;

/// <summary>A mailbox file (mbox), open for reading: its messages as files.</summary>
/// <remarks>
/// <para>
/// A message starts at a line <c>From sender date</c> that follows an empty line and is followed by a header. A line that has a date, or
/// is <c>From -</c>, and has a header after it also counts without the empty line; one without a date counts when a well-known header
/// follows. A Content-Length header is only used when it leads to the start of another message or to the end of the file.
/// </para>
/// <para>
/// The mailbox is read a part at a time and the messages are listed as they are found, so its size does not matter. Several
/// threads can use an archive and the streams opened from it.
/// </para>
/// </remarks>
public sealed class MboxArchive : IDisposable
{
    private const int FirstWindow = 1 << 12;
    private const int MaxWindow = 1 << 17;
    private const int FirstHeader = 1 << 12;
    private const int MaxHeader = 1 << 18;

    private readonly Lock _lock = new();
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly long _start;
    private readonly long _length;
    private readonly long _first;
    private readonly MboxVariant _variant;
    private bool _disposed;

    private MboxArchive(Stream stream, bool leaveOpen, MboxArchiveOptions options)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _start = stream.Position;
        _length = stream.Length - _start;
        _variant = options.Variant;

        var head = new byte[(int)Math.Min(_length, 4 * MboxFormat.MaxLine)];
        head = head[..ReadAt(0, head)];
        _first = MboxFormat.LeadingLength(head);
        if (!IsSeparator(_first))
        {
            throw new MailArchiveException("This is not a mailbox.");
        }
    }

    /// <summary>The messages in their order in the file, found as the list is walked.</summary>
    public IEnumerable<MboxEntry> Entries => GetEntries();

    /// <summary>
    /// Whether the data is the start of a mailbox: its first line is <c>From sender date</c> and a header follows. A few hundred bytes
    /// are enough. Plain text that starts with the word "From" is not taken for a mailbox.
    /// </summary>
    public static bool IsMbox(ReadOnlySpan<byte> data) => MboxFormat.IsSeparator(data[MboxFormat.LeadingLength(data)..], afterBlankLine: true, isWhole: true);

    /// <summary>Opens a mailbox.</summary>
    /// <exception cref="MailArchiveException">It is not a mailbox.</exception>
    public static MboxArchive Open(string path, MboxArchiveOptions? options = null, CancellationToken cancellationToken = default) =>
        Open(File.OpenRead(path), leaveOpen: false, options, cancellationToken);

    /// <summary>Opens a mailbox that starts at the current position of a stream, which has to be able to seek.</summary>
    /// <param name="stream">The mailbox. Nothing else may use it while the archive is open.</param>
    /// <param name="leaveOpen">Whether to leave the stream open when the archive is disposed.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="MailArchiveException">It is not a mailbox.</exception>
    public static MboxArchive Open(Stream stream, bool leaveOpen = false, CancellationToken cancellationToken = default) =>
        Open(stream, leaveOpen, null, cancellationToken);

    /// <summary>Opens a mailbox that starts at the current position of a stream, which has to be able to seek.</summary>
    /// <param name="stream">The mailbox. Nothing else may use it while the archive is open.</param>
    /// <param name="leaveOpen">Whether to leave the stream open when the archive is disposed.</param>
    /// <param name="options">How to read it.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="MailArchiveException">It is not a mailbox.</exception>
    public static MboxArchive Open(Stream stream, bool leaveOpen, MboxArchiveOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The stream has to be able to seek.", nameof(stream));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new MboxArchive(stream, leaveOpen, options ?? new MboxArchiveOptions());
        }
        catch when (!leaveOpen)
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>The same as <see cref="Entries"/>, with a token that stops the walk.</summary>
    public IEnumerable<MboxEntry> GetEntries(CancellationToken cancellationToken = default)
    {
        for (var offset = _first; offset < _length;)
        {
            var (entry, next) = ReadEntry(offset, cancellationToken);
            yield return entry;
            offset = next;
        }
    }

    /// <summary>The entry with this path, or null. The path has where the message is, so this does not depend on the size of the mailbox.</summary>
    public MboxEntry? GetEntry(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        return EntryNames.TryGetId(path, out var offset) && offset >= _first && offset < _length && IsSeparator(offset) &&
            ReadEntry(offset, cancellationToken).Entry is var entry && entry.Path == path
            ? entry
            : null;
    }

    /// <summary>Closes the mailbox. Streams of its entries cannot be read any more.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }

    internal int ReadAt(long offset, Span<byte> buffer)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _stream.Position = _start + offset;
            return _stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
    }

    internal Stream OpenContent(MboxEntry entry, CancellationToken cancellationToken)
    {
        var content = new MboxStream(this, entry.ContentOffset, entry.StoredLength, cancellationToken);
        return _variant is MboxVariant.Unknown or MboxVariant.Mboxcl2
            ? content
            : new MboxUnquotingStream(content, entry.HeaderLength, anyDepth: _variant == MboxVariant.Mboxrd);
    }

    internal bool IsStoredAsIs => _variant is MboxVariant.Unknown or MboxVariant.Mboxcl2;

    private (MboxEntry Entry, long Next) ReadEntry(long offset, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(FirstHeader);
        try
        {
            return ReadEntry(offset, ref buffer, cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private (MboxEntry Entry, long Next) ReadEntry(long offset, ref byte[] buffer, CancellationToken cancellationToken)
    {
        var data = buffer.AsMemory(0, ReadAt(offset, buffer));
        var line = data.Span.IndexOf((byte)'\n');
        var content = line < 0 ? data.Length : line + 1;
        var separator = data.Span[..content];
        var date = MboxFormat.ParseDate(separator);

        // The header, as far as it is of a sensible size
        var header = FindHeaderEnd(data.Span[content..]);
        while (header < 0 && data.Length == buffer.Length && buffer.Length < MaxHeader)
        {
            var size = buffer.Length * 4;
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = ArrayPool<byte>.Shared.Rent(size);
            data = buffer.AsMemory(0, ReadAt(offset, buffer));
            header = FindHeaderEnd(data.Span[content..]);
        }

        var hasHeader = header >= 0;
        header = hasHeader ? header : data.Length - content;
        var fields = HeaderParser.ParseHeaders(data.Slice(content, header).ToArray());
        string? Field(string name) => fields.FirstOrDefault(field => field.NormalizedName == name)?.Value;

        var start = offset + content;
        long next = -1, end = 0;
        if (hasHeader && long.TryParse(Field("content-length"), NumberStyles.None, CultureInfo.InvariantCulture, out var length) &&
            length <= _length - start - header)
        {
            end = start + header + length;
            next = SkipToNext(end);
        }

        if (next < 0)
        {
            next = FindNext(start, cancellationToken);
            end = next - TrailingLineLength(start, next);
        }

        if (end < start + header)
        {
            // Another message starts inside what looked like the header
            header = (int)(end - start);
            fields = HeaderParser.ParseHeaders(data.Slice(content, header).ToArray());
        }

        return (new MboxEntry(this, offset, start, header, end - start, Field("subject"), HeaderParser.ParseDateHeader(Field("date")) ?? date), next);
    }

    /// <summary>The length of the header with the empty line after it, or -1 if the data has no empty line.</summary>
    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (var offset = 0; ;)
        {
            var line = data[offset..];
            var end = line.IndexOf((byte)'\n');
            if (end < 0)
            {
                return -1;
            }

            offset += end + 1;
            if (end == 0 || (end == 1 && line[0] == (byte)'\r'))
            {
                return offset;
            }
        }
    }

    /// <summary>Where the next message starts when one ends here, or -1 when what follows is not one and not the end of the file.</summary>
    private long SkipToNext(long end)
    {
        Span<byte> between = stackalloc byte[4]; // the end of the last line and an empty line
        between = between[..ReadAt(end, between)];
        var count = between.IndexOfAnyExcept((byte)'\r', (byte)'\n');
        if (count < 0)
        {
            count = between.Length;
        }

        return end + count == _length || (count > 0 && IsSeparator(end + count)) || (count == 0 && IsSeparator(end)) ? end + count : -1;
    }

    private long FindNext(long offset, CancellationToken cancellationToken)
    {
        var window = ArrayPool<byte>.Shared.Rent(MaxWindow);
        try
        {
            // From the line end before the content, so that a message without a header is found
            var size = FirstWindow;
            for (var position = offset - 1; ; size = Math.Min(size * 4, MaxWindow))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = window.AsSpan(0, ReadAt(position, window.AsSpan(0, size)));
                for (var searched = 0; ;)
                {
                    var found = data[searched..].IndexOf("\nFrom "u8);
                    if (found < 0)
                    {
                        break;
                    }

                    searched += found + 1;
                    if (IsSeparator(position + searched))
                    {
                        return position + searched;
                    }
                }

                if (data.Length < size)
                {
                    return _length;
                }

                position += data.Length - 5;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(window);
        }
    }

    /// <summary>The length of the empty line that was put after the message.</summary>
    private int TrailingLineLength(long start, long end)
    {
        Span<byte> tail = stackalloc byte[4];
        tail = tail[^(int)Math.Min(4, end - start)..];
        if (ReadAt(end - tail.Length, tail) < tail.Length)
        {
            return 0;
        }

        return tail.EndsWith("\n\r\n"u8) ? 2 : tail.EndsWith("\n\n"u8) ? 1 : 0;
    }

    private bool IsSeparator(long offset)
    {
        Span<byte> before = stackalloc byte[3];
        before = before[..(int)Math.Min(3, offset - _first)];
        ReadAt(offset - before.Length, before);
        if (!before.IsEmpty && before[^1] != (byte)'\n')
        {
            return false;
        }

        Span<byte> data = stackalloc byte[MboxFormat.MaxLine + 256];
        var read = ReadAt(offset, data);
        var afterBlankLine = before.IsEmpty || before.EndsWith("\n\n"u8) || before.EndsWith("\n\r\n"u8);
        return MboxFormat.IsSeparator(data[..read], afterBlankLine, isWhole: read < data.Length);
    }
}
