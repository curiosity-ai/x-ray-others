using XRay.Email.Archives.Pst;

namespace XRay.Email.Archives;

/// <summary>
/// An Outlook store (.pst, .ost), open for reading: its messages, contacts, appointments, tasks, notes and journal entries as
/// files in folders.
/// </summary>
/// <remarks>
/// The store is read a block at a time and the messages are listed as they are found, so its size does not matter. The format
/// is [MS-PST]. Several threads can use an archive and the streams opened from it.
/// </remarks>
public sealed class PstArchive : IDisposable
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly PstStore _store;
    private readonly MailArchiveIssues _issues = new();
    private readonly PstArchiveOptions _options;
    private readonly PstFile _file;

    private PstArchive(Stream stream, bool leaveOpen, PstArchiveOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _stream = stream;
        _leaveOpen = leaveOpen;
        _options = options;
        _file = new PstFile(stream, _issues);
        _store = new PstStore(_file, options.IncludeHiddenFolders, cancellationToken);
    }

    /// <summary>
    /// The messages, folder by folder, found as the list is walked. Deleted items and the other folders of the user are
    /// included; search folders, hidden folders and hidden items are not.
    /// </summary>
    public IEnumerable<PstEntry> Entries => GetEntries();

    /// <summary>The name of the store, or null.</summary>
    public string? DisplayName => _store.DisplayName;

    /// <summary>The version of the format: 14 and 15 are ANSI stores, 23 Unicode ones, 36 those of Outlook 2013 and later.</summary>
    public int FormatVersion => _file.Version;

    /// <summary>Whether Outlook asks for a password. It does not protect the content, so the store is read without it.</summary>
    public bool HasPassword => _store.HasPassword;

    /// <summary>What was found damaged so far. It grows while entries are listed and read, up to 1000.</summary>
    public IReadOnlyList<MailArchiveIssue> Issues => _issues.Snapshot();

    /// <summary>Whether the data, which needs its first 12 bytes, starts like an Outlook store.</summary>
    public static bool IsPst(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data.StartsWith("!BDN"u8) && data[8] == (byte)'S' && data[9] is (byte)'M' or (byte)'O';

    /// <summary>Opens a store.</summary>
    /// <exception cref="MailArchiveException">It is not an Outlook store, or it is damaged.</exception>
    public static PstArchive Open(string path, PstArchiveOptions? options = null, CancellationToken cancellationToken = default) =>
        Open(File.OpenRead(path), leaveOpen: false, options, cancellationToken);

    /// <summary>Opens a store that starts at the current position of a stream, which has to be able to seek.</summary>
    /// <param name="stream">The store. Nothing else may use it while the archive is open.</param>
    /// <param name="leaveOpen">Whether to leave the stream open when the archive is disposed.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="MailArchiveException">It is not an Outlook store, or it is damaged.</exception>
    public static PstArchive Open(Stream stream, bool leaveOpen = false, CancellationToken cancellationToken = default) =>
        Open(stream, leaveOpen, null, cancellationToken);

    /// <summary>Opens a store that starts at the current position of a stream, which has to be able to seek.</summary>
    /// <param name="stream">The store. Nothing else may use it while the archive is open.</param>
    /// <param name="leaveOpen">Whether to leave the stream open when the archive is disposed.</param>
    /// <param name="options">How to read it.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="MailArchiveException">It is not an Outlook store, or it is damaged.</exception>
    public static PstArchive Open(Stream stream, bool leaveOpen, PstArchiveOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The stream has to be able to seek.", nameof(stream));
        }

        try
        {
            return new PstArchive(stream, leaveOpen, options ?? new PstArchiveOptions(), cancellationToken);
        }
        catch when (!leaveOpen)
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>The same as <see cref="Entries"/>, with a token that stops the walk.</summary>
    public IEnumerable<PstEntry> GetEntries(CancellationToken cancellationToken = default)
    {
        foreach (var item in _store.EnumerateItems(cancellationToken))
        {
            yield return new PstEntry(this, item);
        }
    }

    /// <summary>
    /// The entry with this path, or null. The path has where the message is, so this does not depend on the size of the store.
    /// The options have to be the ones that the path was listed with.
    /// </summary>
    public PstEntry? GetEntry(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!EntryNames.TryGetId(path, out var id) || id > uint.MaxValue)
        {
            return null;
        }

        if (GetEntry((uint)id) is { } entry && entry.Path == path)
        {
            return entry;
        }

        // A damaged store can list a message in a folder that the message does not name
        return GetEntries(cancellationToken).FirstOrDefault(candidate => candidate.Path == path);
    }

    /// <summary>The entry of a node, or null when the node is not a message in a folder that is listed.</summary>
    /// <param name="nodeId">See <see cref="PstEntry.NodeId"/>.</param>
    public PstEntry? GetEntry(uint nodeId) => _store.FindItem(nodeId) is { } item ? new PstEntry(this, item) : null;

    /// <summary>Closes the store. Streams of its entries cannot be read any more.</summary>
    public void Dispose()
    {
        _file.Close();
        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }

    internal PstStore Store => _store;

    internal bool IsEml(string? messageClass) => _options.Format == PstMessageFormat.Eml && (string.IsNullOrEmpty(messageClass) ||
        IsClass(messageClass, "IPM.Note") || IsClass(messageClass, "IPM.Post") || messageClass.StartsWith("REPORT.", StringComparison.OrdinalIgnoreCase));

    private static bool IsClass(string value, string name) => value.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
        (value.Length == name.Length || value[name.Length] == '.');
}
