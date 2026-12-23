using XRay.Email.Cfb;
using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>
/// The data of a node: one block, or a list of them, or a list of lists ([MS-PST] 2.2.2.8.3.2). Only the list is held.
/// </summary>
internal sealed class PstData : CfbPayload
{
    private readonly PstFile _file;
    private readonly List<(ulong Block, int End)> _leaves = [];

    public PstData(PstFile file, ulong block)
    {
        _file = file;
        if (block != 0)
        {
            Add(block, listLevel: 2, new HashSet<ulong>());
        }
    }

    public override int Length => _leaves.Count == 0 ? 0 : _leaves[^1].End;

    public int LeafCount => _leaves.Count;

    /// <summary>One block's content. The array is shared: do not write to it.</summary>
    public byte[] ReadLeaf(int index) => index >= 0 && index < _leaves.Count
        ? _file.ReadBlock(_leaves[index].Block)
        : throw new MailArchiveException("The data of a node ends early.");

    /// <summary>
    /// Copies a part of the content. A block that cannot be read comes out as zeros and is reported, so that the rest of an
    /// attachment is not lost.
    /// </summary>
    public override void Read(int offset, Span<byte> buffer, CancellationToken cancellationToken)
    {
        int low = 0, high = _leaves.Count - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_leaves[middle].End > offset)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        for (var index = low; buffer.Length > 0; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = index == 0 ? 0 : _leaves[index - 1].End;
            var count = Math.Min(buffer.Length, _leaves[index].End - offset);
            try
            {
                PstBinary.Slice(_file.ReadBlock(_leaves[index].Block), offset - start, count).CopyTo(buffer);
            }
            catch (MailArchiveException exception)
            {
                buffer[..count].Clear();
                _file.Report($"block {_leaves[index].Block:x}", exception.Message + " Zeros take its place.");
            }

            buffer = buffer[count..];
            offset += count;
        }
    }

    public byte[] ToArray(int limit)
    {
        if (Length > limit)
        {
            throw new MailArchiveException("A value is too large.");
        }

        var result = new byte[Length];
        Read(0, result, CancellationToken.None);
        return result;
    }

    private void Add(ulong block, int listLevel, HashSet<ulong> lists)
    {
        if (!PstFile.IsInternal(block))
        {
            var end = (long)Length + _file.FindBlock(block).Length;
            if (end > int.MaxValue || end > _file.MaxMessageLength)
            {
                throw new MailArchiveException("The data of a node is larger than the store allows.");
            }

            _leaves.Add((block, (int)end));
            return;
        }

        if (listLevel == 0 || !lists.Add(block))
        {
            throw new MailArchiveException("The lists of a node's blocks are nested too deep or repeat.");
        }

        var data = _file.ReadBlock(block);
        if (PstBinary.Slice(data, 0, 8)[0] != 1)
        {
            throw new MailArchiveException("A list of a node's blocks is damaged.");
        }

        var size = _file.Wide ? 8 : 4;
        for (int index = 0, count = U16(data, 2); index < count; index++)
        {
            Add(Id(data, 8 + (index * size), _file.Wide), listLevel - 1, lists);
        }
    }
}

/// <summary>The nodes inside a node: a tree of one or two levels ([MS-PST] 2.2.2.8.3.3).</summary>
internal sealed class PstSubnodes(PstFile file, ulong root)
{
    private const int MaxLevel = 4;

    public PstNode? Find(uint id)
    {
        var block = root;
        for (var level = 0; block != 0; level++)
        {
            var (data, isLeaf, count) = Read(block, level);
            var size = EntrySize(isLeaf);
            int low = -1, high = count - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (U32(data, Header + (middle * size)) <= id)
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

            var offset = Header + (low * size);
            if (isLeaf)
            {
                return U32(data, offset) == id ? ReadEntry(data, offset) : null;
            }

            block = Id(data, offset + (file.Wide ? 8 : 4), file.Wide);
        }

        return null;
    }

    public IEnumerable<PstNode> Enumerate() => root == 0 ? [] : Enumerate(root, 0, []);

    private int Header => file.Wide ? 8 : 4;

    private int EntrySize(bool isLeaf) => (isLeaf ? 12 : 8) * (file.Wide ? 2 : 1);

    private IEnumerable<PstNode> Enumerate(ulong block, int level, HashSet<ulong> visited)
    {
        if (!visited.Add(block))
        {
            yield break;
        }

        var (data, isLeaf, count) = Read(block, level);
        for (var index = 0; index < count; index++)
        {
            var offset = Header + (index * EntrySize(isLeaf));
            if (isLeaf)
            {
                yield return ReadEntry(data, offset);
                continue;
            }

            foreach (var node in Enumerate(Id(data, offset + (file.Wide ? 8 : 4), file.Wide), level + 1, visited))
            {
                yield return node;
            }
        }
    }

    private PstNode ReadEntry(byte[] data, int offset) => file.Wide
        ? new PstNode(U32(data, offset), U64(data, offset + 8), U64(data, offset + 16), 0)
        : new PstNode(U32(data, offset), U32(data, offset + 4), U32(data, offset + 8), 0);

    private (byte[] Data, bool IsLeaf, int Count) Read(ulong block, int level)
    {
        var data = file.ReadBlock(block);
        var head = PstBinary.Slice(data, 0, 4);
        if (head[0] != 2 || head[1] > 1 || level > MaxLevel || !PstFile.IsInternal(block))
        {
            throw new MailArchiveException("The list of a node's subnodes is damaged.");
        }

        return (data, head[1] == 0, U16(head, 2));
    }
}
