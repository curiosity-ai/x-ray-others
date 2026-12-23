using System.IO.Compression;
using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>An entry of the tree of nodes: where a node's data and its subnodes are.</summary>
internal readonly record struct PstNode(uint Id, ulong Data, ulong Subnodes, uint Parent);

/// <summary>An entry of the tree of blocks. <paramref name="Stored"/> differs from <paramref name="Length"/> when the block is compressed.</summary>
internal readonly record struct PstBlock(ulong Id, long Offset, int Stored, int Length);

/// <summary>
/// The lowest layer of a store, [MS-PST] 2.2: the header, the two B-trees and the blocks. Pages and blocks are read when
/// they are needed and the last used ones are kept, so the size of the file does not matter.
/// </summary>
/// <remarks>
/// Stores of Outlook 2013 and later (.ost, version 36) are not in the specification. They have the same structures in pages
/// of 4096 bytes, blocks up to 64 KB that may be compressed, and wider counts and trailers.
/// </remarks>
internal sealed class PstFile
{
    private const int NodePage = 0x81;
    private const int BlockPage = 0x80;
    private const int MaxLevel = 16; // a tree of 512-byte pages needs 8 for the largest file

    private readonly Lock _lock = new();
    private readonly Stream _stream;
    private readonly long _start;
    private readonly MailArchiveIssues _issues;
    private readonly PstCache<long, Page> _pages = new(256);
    private readonly PstCache<ulong, byte[]> _blocks = new(64);
    private readonly int _crypt;
    private readonly long _nodeRoot;
    private readonly long _blockRoot;
    private readonly int _pageSize = 512;
    private readonly int _pageTrailer;
    private readonly int _blockTrailer;
    private readonly int _blockAlignment = 64;
    private bool _disposed;

    public PstFile(Stream stream, MailArchiveIssues issues)
    {
        _stream = stream;
        _start = stream.Position;
        _issues = issues;
        Length = stream.Length - _start;

        var header = new byte[(int)Math.Min(Length, 564)];
        ReadAt(0, header);
        if (!PstArchive.IsPst(header))
        {
            throw new MailArchiveException("This is not an Outlook store.");
        }

        Version = U16(header, 10);
        IsCopyOfServer = header[9] == (byte)'O';
        Wide = Version switch
        {
            14 or 15 => false,
            >= 21 and <= 37 => true,
            _ => throw new MailArchiveException($"Version {Version} of Outlook stores is not supported."),
        };

        var root = Wide ? 180 : 164;
        _nodeRoot = (long)Id(header, root + (Wide ? 44 : 24), Wide);
        _blockRoot = (long)Id(header, root + (Wide ? 60 : 32), Wide);
        _crypt = PstBinary.Slice(header, Wide ? 513 : 461, 1)[0];
        _pageTrailer = _blockTrailer = Wide ? 16 : 12;
        if (_crypt > 2)
        {
            throw new MailArchiveException(_crypt == 0x10
                ? "The store is encrypted with Windows Information Protection."
                : $"The store is encoded in an unknown way ({_crypt}).");
        }

        // The version does not say it for certain: 37 has been used for both
        if (Wide && Version >= 36 && HasPageType(_nodeRoot, 4096 - 24))
        {
            _pageSize = 4096;
            _pageTrailer = _blockTrailer = 24;
            _blockAlignment = 512;
            LargePages = true;
        }

        ReadPage(_nodeRoot, NodePage);
        ReadPage(_blockRoot, BlockPage);
    }

    public long Length { get; }

    public int Version { get; }

    /// <summary>Whether it is an .ost, Outlook's copy of a mailbox on a server.</summary>
    public bool IsCopyOfServer { get; }

    /// <summary>Whether ids are 8 bytes and text is UTF-16, else 4 bytes and a code page.</summary>
    public bool Wide { get; }

    public bool LargePages { get; }

    /// <summary>How much content a message can hold in a file of this size, so that a few blocks used again and again end somewhere.</summary>
    public long MaxMessageLength => ((LargePages ? 128 : 4) * Length) + (1 << 24);

    public void Report(string location, string message) => _issues.Add(location, message);

    public void Close()
    {
        lock (_lock)
        {
            _disposed = true;
        }
    }

    public bool TryFindNode(uint id, out PstNode node)
    {
        if (Find(_nodeRoot, NodePage, id, Wide ? 32 : 16) is var (page, offset))
        {
            node = ReadNode(page.Data, offset);
            return true;
        }

        node = default;
        return false;
    }

    /// <summary>All nodes, in the order of their ids.</summary>
    public IEnumerable<PstNode> EnumerateNodes(CancellationToken cancellationToken)
    {
        // Pages still to read, the next one last. A page is read once, whatever points to it.
        var pending = new Stack<(long Offset, int Level)>();
        var visited = new HashSet<long>();
        pending.Push((_nodeRoot, int.MaxValue));
        while (pending.TryPop(out var next))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Page page;
            try
            {
                page = ReadPage(next.Offset, NodePage);
                if (page.Level >= next.Level || !visited.Add(next.Offset))
                {
                    throw new MailArchiveException("The tree of nodes runs in a circle.");
                }
            }
            catch (MailArchiveException exception)
            {
                Report("nodes", exception.Message);
                continue;
            }

            if (page.Level > 0)
            {
                for (var index = page.Count - 1; index >= 0; index--)
                {
                    pending.Push((ReadChild(page, index), page.Level));
                }

                continue;
            }

            for (var index = 0; index < page.Count && page.EntrySize >= (Wide ? 28 : 16); index++)
            {
                yield return ReadNode(page.Data, index * page.EntrySize);
            }
        }
    }

    /// <summary>Bit 0 of an id is not part of it; bit 1 says that the block holds structure and not data.</summary>
    public static bool IsInternal(ulong blockId) => (blockId & 2) != 0;

    public PstBlock FindBlock(ulong id)
    {
        if (Find(_blockRoot, BlockPage, id & ~1ul, Wide ? 24 : 12) is not var (page, offset))
        {
            throw new MailArchiveException($"Block {id:x} is not in the store.");
        }

        var data = page.Data;
        var stored = U16(data, offset + (Wide ? 16 : 8));
        var length = LargePages ? U16(data, offset + 18) : stored;
        return new PstBlock(Id(data, offset, Wide), (long)Id(data, offset + (Wide ? 8 : 4), Wide), stored, length == 0 ? stored : length);
    }

    /// <summary>The content of a block, decoded. The array is shared: do not write to it.</summary>
    public byte[] ReadBlock(ulong id)
    {
        lock (_lock)
        {
            if (_blocks.TryGet(id & ~1ul, out var data))
            {
                return data;
            }

            data = LoadBlock(FindBlock(id));
            _blocks.Add(id & ~1ul, data);
            return data;
        }
    }

    private byte[] LoadBlock(PstBlock block)
    {
        var size = block.Stored + _blockTrailer;
        size += (_blockAlignment - (size % _blockAlignment)) % _blockAlignment;
        var raw = new byte[size];
        ReadAt(block.Offset, raw);

        // The trailer says which block it is. If it is another one, the tree is wrong and the content is not what was asked for.
        var trailer = raw.AsSpan(size - _blockTrailer);
        if ((Id(trailer, Wide ? 8 : 4, Wide) & ~1ul) != (block.Id & ~1ul))
        {
            throw new MailArchiveException($"Block {block.Id:x} is not where the store says.");
        }

        var data = raw.AsSpan(0, block.Stored);
        if (U32(trailer, Wide ? 4 : 8) != PstCodec.Crc(data))
        {
            Report($"block {block.Id:x}", "The checksum is wrong; the content may be damaged.");
        }

        if (block.Length != block.Stored)
        {
            data = Inflate(raw, block);
        }

        if (!IsInternal(block.Id))
        {
            if (_crypt == 1)
            {
                PstCodec.DecodePermute(data);
            }
            else if (_crypt == 2)
            {
                PstCodec.DecodeCyclic(data, (uint)block.Id);
            }
        }

        return data.ToArray();
    }

    private static byte[] Inflate(byte[] raw, PstBlock block)
    {
        var data = new byte[block.Length];
        try
        {
            using var inflater = new ZLibStream(new MemoryStream(raw, 0, block.Stored), CompressionMode.Decompress);
            if (inflater.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) == data.Length)
            {
                return data;
            }
        }
        catch (InvalidDataException)
        {
            // Reported below
        }

        throw new MailArchiveException($"Block {block.Id:x} cannot be decompressed.");
    }

    private PstNode ReadNode(byte[] data, int offset) => Wide
        ? new PstNode(U32(data, offset), U64(data, offset + 8), U64(data, offset + 16), U32(data, offset + 24))
        : new PstNode(U32(data, offset), U32(data, offset + 4), U32(data, offset + 8), U32(data, offset + 12));

    private (Page Page, int Offset)? Find(long root, int type, ulong key, int entrySize)
    {
        var offset = root;
        for (var level = int.MaxValue; ;)
        {
            var page = ReadPage(offset, type);
            if (page.Level >= level)
            {
                throw new MailArchiveException("A tree of the store runs in a circle.");
            }

            level = page.Level;

            // The last entry that is not past the key
            int low = -1, high = page.Count - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (ReadKey(page, middle, type) <= key)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            if (low < 0)
            {
                return null;
            }

            if (level == 0)
            {
                return ReadKey(page, low, type) == key && ((low * page.EntrySize) + entrySize) <= page.Data.Length ? (page, low * page.EntrySize) : null;
            }

            offset = ReadChild(page, low);
        }
    }

    private ulong ReadKey(Page page, int index, int type)
    {
        var key = Id(page.Data, index * page.EntrySize, Wide);
        return type == BlockPage ? key & ~1ul : (uint)key;
    }

    // An entry of a page above the leaves: a key, a page id and the page's position
    private long ReadChild(Page page, int index) => (long)Id(page.Data, (index * page.EntrySize) + (Wide ? 16 : 8), Wide);

    private bool HasPageType(long offset, int typeOffset)
    {
        var data = new byte[2];
        if (offset <= 0 || offset > Length - 4096)
        {
            return false;
        }

        ReadAt(offset + typeOffset, data);
        return data[0] == NodePage && data[1] == NodePage;
    }

    private Page ReadPage(long offset, int type)
    {
        lock (_lock)
        {
            if (!_pages.TryGet(offset, out var page))
            {
                page = LoadPage(offset);
                _pages.Add(offset, page);
            }

            return page.Type == type ? page : throw new MailArchiveException($"The page at {offset:x} is not of the expected kind.");
        }
    }

    private Page LoadPage(long offset)
    {
        var data = new byte[_pageSize];
        ReadAt(offset, data);
        var trailer = _pageSize - _pageTrailer;
        var counts = trailer - (LargePages ? 16 : Wide ? 8 : 4);
        var count = LargePages ? U16(data, counts) : data[counts];
        var entrySize = data[counts + (LargePages ? 4 : 2)];
        var level = data[counts + (LargePages ? 5 : 3)];
        if (data[trailer] != data[trailer + 1] || level > MaxLevel || entrySize < (level > 0 ? (Wide ? 24 : 12) : 1) || count * entrySize > counts)
        {
            throw new MailArchiveException($"The page at {offset:x} is damaged.");
        }

        if (U32(data, trailer + (Wide ? 4 : 8)) != PstCodec.Crc(data.AsSpan(0, trailer)))
        {
            Report($"page {offset:x}", "The checksum is wrong; messages may be missing.");
        }

        return new Page(data, data[trailer], level, count, entrySize);
    }

    private void ReadAt(long offset, Span<byte> buffer)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(PstArchive));
            if (offset >= 0 && offset <= Length - buffer.Length)
            {
                _stream.Position = _start + offset;
                if (_stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length)
                {
                    return;
                }
            }
        }

        throw new MailArchiveException("The file ends early.");
    }

    private sealed record Page(byte[] Data, int Type, int Level, int Count, int EntrySize);
}
