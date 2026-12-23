namespace XRay.Email.Archives;

/// <summary>One message of a mailbox as an Internet message (.eml).</summary>
public sealed class MboxEntry : MailArchiveEntry
{
    private readonly MboxArchive _archive;

    internal MboxEntry(MboxArchive archive, long offset, long contentOffset, int headerLength, long storedLength, string? subject, DateTimeOffset? date)
        : base(EntryNames.File(subject, offset, "eml"), subject, date)
    {
        _archive = archive;
        Offset = offset;
        ContentOffset = contentOffset;
        HeaderLength = headerLength;
        StoredLength = storedLength;
    }

    /// <summary>Where the message starts in the mailbox, at its line <c>From sender date</c>.</summary>
    public long Offset { get; }

    /// <summary>The size of the message; null when marks have to be taken off its lines, see <see cref="MboxVariant"/>.</summary>
    public override long? Length => _archive.IsStoredAsIs ? StoredLength : null;

    internal long ContentOffset { get; }

    internal int HeaderLength { get; }

    internal long StoredLength { get; }

    /// <inheritdoc/>
    public override long GetLength(CancellationToken cancellationToken = default)
    {
        if (Length is { } length)
        {
            return length;
        }

        using var stream = Open(cancellationToken);
        var buffer = new byte[64 * 1024];
        var total = 0L;
        for (int read; (read = stream.Read(buffer)) > 0;)
        {
            total += read;
        }

        return total;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The line <c>From sender date</c> and the empty line after the message are not part of it. The stream can seek unless marks have to
    /// be taken off, see <see cref="MboxVariant"/>.
    /// </remarks>
    public override Stream Open(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _archive.OpenContent(this, cancellationToken);
    }
}
