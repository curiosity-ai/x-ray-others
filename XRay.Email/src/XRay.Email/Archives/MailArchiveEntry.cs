namespace XRay.Email.Archives;

/// <summary>One message of an archive, as a file.</summary>
public abstract class MailArchiveEntry
{
    private protected MailArchiveEntry(string path, string? subject, DateTimeOffset? date)
    {
        Path = path;
        Subject = subject;
        Date = date;
    }

    /// <summary>
    /// The folders and the file name, separated by <c>/</c>. It is unique in the archive, the same every time the archive is
    /// opened, and safe to use as a file path. The name ends with where the message is, in brackets, so that the archive's
    /// <c>GetEntry</c> finds it without reading the rest.
    /// </summary>
    public string Path { get; }

    /// <summary>The subject as it is stored, or null.</summary>
    public string? Subject { get; }

    /// <summary>When the message was sent, else received, else changed; null when none is known.</summary>
    public DateTimeOffset? Date { get; }

    /// <summary>The size of the file if it is known without building it, else null; see <see cref="GetLength"/>.</summary>
    public abstract long? Length { get; }

    /// <summary>The size of the file that <see cref="Open"/> returns.</summary>
    /// <exception cref="MailArchiveException">The message is damaged.</exception>
    public abstract long GetLength(CancellationToken cancellationToken = default);

    /// <summary>
    /// The message as a file. Its bytes are the same on every call, in every process and on every machine. Streams of one
    /// archive can be read at the same time, until the archive is disposed.
    /// </summary>
    /// <param name="cancellationToken">Stops this call and later reads of the stream.</param>
    /// <exception cref="MailArchiveException">The message is damaged.</exception>
    public abstract Stream Open(CancellationToken cancellationToken = default);

    /// <summary>The path.</summary>
    public override string ToString() => Path;
}
