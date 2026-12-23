using System.Text;
using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>What a store says about itself, and its folders ([MS-PST] 2.4).</summary>
internal sealed class PstStore
{
    private const uint StoreNode = 0x21;
    private const uint RootFolder = 0x122;
    private const int FolderKind = 2;
    private const int MessageKind = 4;
    private const int HierarchyKind = 0x0D;
    private const int ContentsKind = 0x0E;
    private const int MaxFolderDepth = 128;
    private const int MaxNodeScans = 32;

    private readonly Lock _lock = new();
    private readonly bool _includeHidden;
    private readonly PstCache<uint, PstTable?> _tables = new(8);
    private readonly PstCache<uint, string?> _folders = new(1024);
    private readonly List<(uint Id, string Path)> _roots = []; // the folders that paths start below
    private int _nodeScans;

    static PstStore() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public PstStore(PstFile file, bool includeHidden, CancellationToken cancellationToken)
    {
        File = file;
        _includeHidden = includeHidden;
        Names = new PstNames(file);
        CodePage = Encoding.GetEncoding(1252);
        try
        {
            if (file.TryFindNode(StoreNode, out var node))
            {
                var properties = new PstProperties(file, node);
                CodePageId = properties.Int32(0x3FFD) ?? properties.Int32(0x66C3);
                CodePage = GetCodePage(CodePageId, CodePage);
                DisplayName = properties.Text(0x3001, CodePage);
                HasPassword = !file.IsCopyOfServer && properties.Int32(0x67FF) is not null and not 0;
                if (properties.Find(0x0FF9) is { Type: PstProperty.Binary } key && key.Load() is { Length: 16 } value)
                {
                    value.Read(0, RecordKey, cancellationToken);
                }

                // The folder whose folders the user sees. Next to it are search folders and views.
                if (properties.Find(0x35E0) is { Type: PstProperty.Binary } visible && visible.Load() is { Length: 24 } entryId)
                {
                    var bytes = new byte[24];
                    entryId.Read(0, bytes, cancellationToken);
                    if (U32(bytes, 20) is var id && Kind(id) == FolderKind && file.TryFindNode(id, out _))
                    {
                        _roots.Add((id, string.Empty));
                    }
                }
            }
        }
        catch (MailArchiveException exception)
        {
            file.Report("store", exception.Message);
        }

        // An .ost does not say which it is, but the names are always these
        if (_roots.Count == 0 && file.IsCopyOfServer)
        {
            FindUserFolders(RootFolder, isPublic: false, 2, cancellationToken);
        }

        if (_roots.Count == 0)
        {
            _roots.Add((RootFolder, string.Empty));
        }
    }

    public PstFile File { get; }

    public PstNames Names { get; }

    public string? DisplayName { get; }

    public bool HasPassword { get; }

    public byte[] RecordKey { get; } = new byte[16];

    public int? CodePageId { get; }

    public Encoding CodePage { get; }

    public static int Kind(uint nodeId) => (int)(nodeId & 0x1F);

    public IEnumerable<PstItem> EnumerateItems(CancellationToken cancellationToken)
    {
        var seen = new NodeSet();
        var pending = new Stack<(uint Id, int Depth)>();
        var visited = new HashSet<uint>();
        for (var index = _roots.Count - 1; index >= 0; index--)
        {
            visited.Add(_roots[index].Id);
            pending.Push((_roots[index].Id, 0));
        }

        while (pending.TryPop(out var folder))
        {
            var path = FolderPath(folder.Id);
            if (path is null)
            {
                continue; // hidden or damaged
            }

            foreach (var id in RowIds(folder.Id, ContentsKind, MessageKind, path, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (seen.Add(id) && ReadItem(id, folder.Id, path) is { } item)
                {
                    yield return item;
                }
            }

            var children = RowIds(folder.Id, HierarchyKind, FolderKind, path, cancellationToken).Where(visited.Add).ToList();
            if (children.Count > 0 && folder.Depth >= MaxFolderDepth)
            {
                File.Report(path, "Folders below this one are nested too deep and are left out.");
                continue;
            }

            for (var index = children.Count - 1; index >= 0; index--)
            {
                pending.Push((children[index], folder.Depth + 1));
            }
        }
    }

    /// <summary>The message with this node id, or null if there is none in a visible folder.</summary>
    public PstItem? FindItem(uint id)
    {
        try
        {
            return Kind(id) == MessageKind && File.TryFindNode(id, out var node) && Kind(node.Parent) == FolderKind && FolderPath(node.Parent) is { } path
                ? ReadItem(id, node.Parent, path)
                : null;
        }
        catch (MailArchiveException exception)
        {
            File.Report($"node {id:x}", exception.Message);
            return null;
        }
    }

    public Encoding CodePageOf(PstProperties message) => GetCodePage(message.Int32(0x3FFD) ?? message.Int32(0x3FDE), CodePage);

    /// <summary>
    /// The names from the top folder down, each followed by a slash; empty for the top folder. Null when the folder or one
    /// above it is hidden, or when it is not below the top folder.
    /// </summary>
    private string? FolderPath(uint id)
    {
        lock (_lock)
        {
            // Parents come from the folders' own entries, so that a path is the same whichever way the folder was reached
            var chain = new List<uint>();
            string? path;
            for (var current = id; ; )
            {
                if (_roots.FindIndex(root => root.Id == current) is var top and >= 0)
                {
                    path = _roots[top].Path;
                    break;
                }

                if (_folders.TryGet(current, out path))
                {
                    break;
                }

                if (chain.Count > MaxFolderDepth || Kind(current) != FolderKind || !File.TryFindNode(current, out var node) || node.Parent == current)
                {
                    File.Report($"folder {id:x}", "The folder is not below the top folder.");
                    return null;
                }

                chain.Add(current);
                current = node.Parent;
            }

            for (var index = chain.Count - 1; index >= 0; index--)
            {
                path = path is null ? null : ReadFolderName(chain[index]) is { } name ? $"{path}{name}/" : null;
                _folders.Add(chain[index], path);
            }

            return path;
        }
    }

    private void FindUserFolders(uint folder, bool isPublic, int depth, CancellationToken cancellationToken)
    {
        foreach (var child in RowIds(folder, HierarchyKind, FolderKind, "store", cancellationToken))
        {
            var name = ReadFolderName(child);
            if (name == "IPM_SUBTREE")
            {
                if (_roots.TrueForAll(root => root.Id != child))
                {
                    _roots.Add((child, isPublic ? "Public Folders/" : string.Empty));
                }
            }
            else if (depth > 1)
            {
                FindUserFolders(child, name == "Root - Public", depth - 1, cancellationToken);
            }
        }
    }

    private string? ReadFolderName(uint id)
    {
        try
        {
            if (File.TryFindNode(id, out var node))
            {
                var properties = new PstProperties(File, node);
                return properties.Find(0x10F4) is { Type: 0x0B } hidden && (byte)hidden.Inline != 0 && !_includeHidden
                    ? null
                    : EntryNames.Clean(properties.Text(0x3001, CodePage), $"folder {id:x}");
            }
        }
        catch (MailArchiveException exception)
        {
            File.Report($"folder {id:x}", exception.Message);
        }

        return $"folder {id:x}";
    }

    /// <summary>The ids in a folder's table of messages or folders. When the table is damaged, the tree of nodes is searched instead.</summary>
    private IEnumerable<uint> RowIds(uint folder, int tableKind, int rowKind, string path, CancellationToken cancellationToken)
    {
        var table = GetTable(folder, tableKind);
        var complete = false;
        if (table is not null)
        {
            using var rows = table.Rows().GetEnumerator();
            while (true)
            {
                try
                {
                    if (!rows.MoveNext())
                    {
                        complete = true;
                        break;
                    }
                }
                catch (MailArchiveException exception)
                {
                    File.Report(path, $"The list of what is in the folder is damaged: {exception.Message}");
                    break;
                }

                if (Kind(rows.Current.Id) == rowKind)
                {
                    yield return rows.Current.Id;
                }
            }
        }

        if (complete)
        {
            yield break;
        }

        if (Interlocked.Increment(ref _nodeScans) > MaxNodeScans)
        {
            File.Report(path, "The folder cannot be read.");
            yield break;
        }

        foreach (var node in File.EnumerateNodes(cancellationToken))
        {
            if (node.Parent == folder && Kind(node.Id) == rowKind)
            {
                yield return node.Id;
            }
        }
    }

    private PstTable? GetTable(uint folder, int kind)
    {
        lock (_lock)
        {
            var id = (folder & ~0x1Fu) | (uint)kind;
            if (!_tables.TryGet(id, out var table))
            {
                try
                {
                    table = File.TryFindNode(id, out var node) ? new PstTable(File, node) : throw new MailArchiveException("The table is missing.");
                }
                catch (MailArchiveException exception)
                {
                    File.Report($"node {id:x}", $"The list of what is in a folder is damaged: {exception.Message}");
                }

                _tables.Add(id, table);
            }

            return table;
        }
    }

    private PstItem? ReadItem(uint id, uint folder, string path)
    {
        try
        {
            if (!File.TryFindNode(id, out var node))
            {
                throw new MailArchiveException("Its node is missing.");
            }

            // The folder's table has what a listing needs, which saves opening the message. In ANSI stores its text is in the
            // message's code page, which the table does not have.
            if (File.Wide && GetTable(folder, ContentsKind) is { } table && table.HasColumn(0x0037) && table.HasColumn(0x001A) &&
                table.FindRow(id) is { } row)
            {
                try
                {
                    var cells = table.ReadRow(row);
                    return Describe(node, path, name => cells.FindIndex(cell => cell.Id == name) is var index and >= 0 ? cells[index] : null, CodePage);
                }
                catch (MailArchiveException)
                {
                    // The message has the same properties
                }
            }

            var properties = new PstProperties(File, node);
            return Describe(node, path, properties.Find, CodePageOf(properties));
        }
        catch (MailArchiveException exception)
        {
            File.Report(path, $"Message {id:x} cannot be read: {exception.Message}");
            return null;
        }
    }

    private static PstItem Describe(PstNode node, string path, Func<ushort, PstProperty?> find, Encoding codePage)
    {
        var subject = find(0x0037)?.ToText(codePage);
        if (subject is ['\x01', _, ..])
        {
            subject = subject[2..];
        }

        return new PstItem(
            node,
            path,
            subject,
            find(0x001A)?.ToText(codePage),
            find(0x0039)?.ToDate() ?? find(0x0E06)?.ToDate() ?? find(0x3008)?.ToDate() ?? find(0x3007)?.ToDate(),
            find(0x0E08) is { Type: 3 } size ? (uint)size.Inline : null);
    }

    private static Encoding GetCodePage(int? id, Encoding whenUnknown)
    {
        try
        {
            return id is > 0 and not 1200 and not 1201 ? Encoding.GetEncoding(id.Value) : whenUnknown;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return whenUnknown;
        }
    }

    /// <summary>A set of node ids in a bit each, so that a folder with millions of messages takes little memory.</summary>
    private sealed class NodeSet
    {
        private readonly Dictionary<uint, ulong[]> _pages = [];

        public bool Add(uint id)
        {
            var index = id >> 5;
            if (!_pages.TryGetValue(index >> 12, out var page))
            {
                _pages.Add(index >> 12, page = new ulong[64]);
            }

            ref var bits = ref page[(index >> 6) & 63];
            var bit = 1ul << (int)(index & 63);
            var added = (bits & bit) == 0;
            bits |= bit;
            return added;
        }
    }
}

/// <summary>What a listing shows of a message.</summary>
internal sealed record PstItem(PstNode Node, string Folder, string? Subject, string? MessageClass, DateTimeOffset? Date, long? Size);
