using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>
/// The heap that a node's data is divided into, and the small B-trees in it ([MS-PST] 2.3.1 and 2.3.2). Values that do not
/// fit in the heap are subnodes.
/// </summary>
internal sealed class PstHeap
{
    private const int MaxTreeLevel = 8;

    private readonly PstData _data;
    private readonly int _indexBits;

    public PstHeap(PstFile file, PstNode node, byte expectedKind)
    {
        File = file;
        Subnodes = new PstSubnodes(file, node.Subnodes);
        _data = new PstData(file, node.Data);
        _indexBits = file.LargePages ? 14 : 11;
        var header = PstBinary.Slice(_data.ReadLeaf(0), 0, 12);
        if (header[2] != 0xEC || header[3] != expectedKind)
        {
            throw new MailArchiveException($"Node {node.Id:x} is damaged or of another kind.");
        }

        Root = U32(header, 4);
    }

    public PstFile File { get; }

    public PstSubnodes Subnodes { get; }

    public uint Root { get; }

    /// <summary>The bytes of an allocation. They belong to a shared array: do not write to them.</summary>
    public ReadOnlyMemory<byte> Get(uint id)
    {
        if (id == 0)
        {
            return default;
        }

        var index = (int)(id >> 5) & ((1 << _indexBits) - 1);
        var block = _data.ReadLeaf((int)(id >> (5 + _indexBits)));
        int map = U16(block, 0);
        if ((id & 0x1F) != 0 || index == 0 || index > U16(block, map))
        {
            throw new MailArchiveException("A value is not in its node.");
        }

        int start = U16(block, map + 2 + (index * 2)), end = U16(block, map + 4 + (index * 2));
        PstBinary.Slice(block, start, end - start);
        return block.AsMemory(start, end - start);
    }

    /// <summary>
    /// A value that is an allocation if the lowest five bits of its id are clear, else a subnode. Null when there is none.
    /// </summary>
    public Cfb.CfbPayload? GetValue(uint id)
    {
        if (id == 0)
        {
            return null;
        }

        return (id & 0x1F) == 0
            ? Cfb.CfbPayload.Of(Get(id).ToArray())
            : new PstData(File, (Subnodes.Find(id) ?? throw new MailArchiveException("A value is not in its node.")).Data);
    }

    /// <summary>The records of a tree whose header is at <paramref name="header"/>, in the order of their keys.</summary>
    public IEnumerable<ReadOnlyMemory<byte>> EnumerateTree(uint header, int keySize, int valueSize)
    {
        var (root, levels) = ReadTreeHeader(header, keySize, valueSize);
        var pending = new Stack<(uint Id, int Level)>();
        var visited = new HashSet<uint>();
        pending.Push((root, levels));
        while (pending.TryPop(out var next))
        {
            if (next.Id == 0)
            {
                continue;
            }

            if (!visited.Add(next.Id))
            {
                throw new MailArchiveException("A tree in a node runs in a circle.");
            }

            var records = Get(next.Id);
            if (next.Level > 0)
            {
                for (var offset = ((records.Length / (keySize + 4)) - 1) * (keySize + 4); offset >= 0; offset -= keySize + 4)
                {
                    pending.Push((U32(records.Span, offset + keySize), next.Level - 1));
                }

                continue;
            }

            for (var offset = 0; offset + keySize + valueSize <= records.Length; offset += keySize + valueSize)
            {
                yield return records.Slice(offset, keySize + valueSize);
            }
        }
    }

    /// <summary>The record of a key of 4 bytes, or nothing.</summary>
    public ReadOnlyMemory<byte> FindInTree(uint header, uint key, int valueSize)
    {
        var (id, levels) = ReadTreeHeader(header, 4, valueSize);
        for (var level = levels; id != 0; level--)
        {
            var records = Get(id);
            var size = level > 0 ? 8 : 4 + valueSize;
            int low = -1, high = (records.Length / size) - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (U32(records.Span, middle * size) <= key)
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
                break;
            }

            if (level == 0)
            {
                return U32(records.Span, low * size) == key ? records.Slice(low * size, size) : default;
            }

            id = U32(records.Span, (low * size) + 4);
        }

        return default;
    }

    private (uint Root, int Levels) ReadTreeHeader(uint id, int keySize, int valueSize)
    {
        var header = PstBinary.Slice(Get(id).Span, 0, 8);
        if (header[0] != 0xB5 || header[1] != keySize || header[2] != valueSize || header[3] > MaxTreeLevel)
        {
            throw new MailArchiveException("A tree in a node is damaged.");
        }

        return (U32(header, 4), header[3]);
    }
}
