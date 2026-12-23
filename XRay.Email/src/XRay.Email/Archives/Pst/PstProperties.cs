using System.Buffers.Binary;
using System.Text;
using XRay.Email.Cfb;
using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>
/// One MAPI property. A value of up to 8 bytes is in <paramref name="Inline"/>, else it is in the heap or a subnode of
/// <paramref name="Heap"/> under <paramref name="ValueId"/>.
/// </summary>
internal readonly record struct PstProperty(ushort Id, ushort Type, ulong Inline, uint ValueId, PstHeap Heap)
{
    public const ushort String8 = 0x1E;
    public const ushort Unicode = 0x1F;
    public const ushort Time = 0x40;
    public const ushort Object = 0x0D;
    public const ushort Binary = 0x102;
    private const int MaxText = 1 << 20;

    /// <summary>How many bytes a value of a type has, or 0 when it varies. Values of up to 8 bytes are stored in place in a table.</summary>
    public static int FixedSize(int type) => type switch
    {
        0x02 or 0x0B => 2,
        0x03 or 0x04 or 0x0A => 4,
        0x05 or 0x06 or 0x07 or 0x14 or 0x40 => 8,
        0x48 => 16,
        _ => 0,
    };

    public CfbPayload? Load() => Heap.GetValue(ValueId);

    public string? ToText(Encoding codePage)
    {
        if (Type is not String8 and not Unicode || Load() is not { } value)
        {
            return null;
        }

        var bytes = new byte[Math.Min(value.Length, MaxText)];
        value.Read(0, bytes, CancellationToken.None);
        return (Type == Unicode ? Encoding.Unicode : codePage).GetString(bytes).TrimEnd('\0');
    }

    public DateTimeOffset? ToDate() => Type == Time && Inline > 0 && Inline <= (ulong)(DateTime.MaxValue.Ticks - new DateTime(1601, 1, 1).Ticks)
        ? new DateTimeOffset(DateTime.FromFileTimeUtc((long)Inline))
        : null;
}

/// <summary>The properties of a folder, message or attachment ([MS-PST] 2.3.3).</summary>
internal sealed class PstProperties
{
    private readonly Dictionary<ushort, PstProperty> _properties = [];

    public PstProperties(PstFile file, PstNode node)
    {
        var heap = new PstHeap(file, node, 0xBC);
        Subnodes = heap.Subnodes;
        foreach (var record in heap.EnumerateTree(heap.Root, 2, 6))
        {
            var id = U16(record.Span, 0);
            var type = U16(record.Span, 2);
            var value = U32(record.Span, 4);
            var size = PstProperty.FixedSize(type);
            ulong inline = value;
            if (size == 8)
            {
                try
                {
                    inline = U64(heap.Get(value).Span, 0);
                }
                catch (MailArchiveException exception)
                {
                    file.Report($"node {node.Id:x}", $"Property {id:x4} is damaged: {exception.Message}");
                    continue;
                }
            }

            _properties.TryAdd(id, new PstProperty(id, type, inline, value, heap));
        }
    }

    public PstSubnodes Subnodes { get; }

    /// <summary>In the order of their ids.</summary>
    public IEnumerable<PstProperty> All => _properties.Values;

    public PstProperty? Find(ushort id) => _properties.TryGetValue(id, out var property) ? property : null;

    public int? Int32(ushort id) => Find(id) is { Type: 3 } property ? (int)property.Inline : null;

    public string? Text(ushort id, Encoding codePage) => Find(id)?.ToText(codePage);
}

/// <summary>A table: the messages of a folder, the folders of a folder, or the recipients or attachments of a message ([MS-PST] 2.3.4).</summary>
internal sealed class PstTable
{
    private const uint RowIdTag = 0x67F20003;

    private readonly PstHeap _heap;
    private readonly PstData _rows;
    private readonly uint _index;
    private readonly int _rowSize;
    private readonly int _bitmap;
    private readonly int _rowsPerBlock;
    private readonly List<(ushort Id, ushort Type, int Offset, int Size, int Bit)> _columns = [];

    public PstTable(PstFile file, PstNode node)
    {
        _heap = new PstHeap(file, node, 0x7C);
        var info = _heap.Get(_heap.Root).Span;
        if (PstBinary.Slice(info, 0, 22)[0] != 0x7C)
        {
            throw new MailArchiveException($"The table in node {node.Id:x} is damaged.");
        }

        _bitmap = U16(info, 6);
        _rowSize = U16(info, 8);
        _index = U32(info, 10);
        for (var index = 0; index < info[1]; index++)
        {
            var column = PstBinary.Slice(info, 22 + (index * 8), 8);
            var tag = U32(column, 0);
            if (tag != RowIdTag)
            {
                _columns.Add(((ushort)(tag >> 16), (ushort)tag, U16(column, 4), column[6], column[7]));
            }
        }

        _columns.Sort((left, right) => left.Id.CompareTo(right.Id));
        var rows = U32(info, 14);
        _rows = (rows & 0x1F) == 0 || _heap.Subnodes.Find(rows) is not { } matrix ? new PstData(file, 0) : new PstData(file, matrix.Data);
        if (rows != 0 && (rows & 0x1F) == 0)
        {
            SmallRows = _heap.Get(rows);
        }

        // Rows do not go over the end of a block
        if (_rowSize < 4 || _bitmap > _rowSize)
        {
            throw new MailArchiveException($"The table in node {node.Id:x} is damaged.");
        }

        _rowsPerBlock = _rows.LeafCount > 0 ? Math.Max(1, _rows.ReadLeaf(0).Length / _rowSize) : int.MaxValue;
    }

    private ReadOnlyMemory<byte> SmallRows { get; }

    private int IndexValueSize => _heap.File.Wide ? 4 : 2;

    public bool HasColumn(ushort id) => _columns.Exists(column => column.Id == id);

    /// <summary>The ids of the rows (of a folder's messages: the ids of their nodes) in order, and where the rows are.</summary>
    public IEnumerable<(uint Id, int Row)> Rows()
    {
        foreach (var record in _heap.EnumerateTree(_index, 4, IndexValueSize))
        {
            yield return (U32(record.Span, 0), ReadRowNumber(record.Span));
        }
    }

    public int? FindRow(uint id)
    {
        var record = _heap.FindInTree(_index, id, IndexValueSize);
        return record.IsEmpty ? null : ReadRowNumber(record.Span);
    }

    /// <summary>The cells of a row that have a value.</summary>
    public List<PstProperty> ReadRow(int row)
    {
        var data = ReadRowData(row);
        var result = new List<PstProperty>(_columns.Count);
        Span<byte> value = stackalloc byte[8];
        foreach (var column in _columns)
        {
            // A cell without a value has its bit clear
            if ((PstBinary.Slice(data, _bitmap + (column.Bit / 8), 1)[0] & (0x80 >> (column.Bit % 8))) == 0)
            {
                continue;
            }

            var cell = PstBinary.Slice(data, column.Offset, column.Size);
            value.Clear();
            cell[..Math.Min(8, cell.Length)].CopyTo(value);
            var inline = BinaryPrimitives.ReadUInt64LittleEndian(value);
            result.Add(new PstProperty(column.Id, column.Type, inline, (uint)inline, _heap));
        }

        return result;
    }

    private int ReadRowNumber(ReadOnlySpan<byte> record) => _heap.File.Wide ? (int)U32(record, 4) : U16(record, 4);

    private ReadOnlySpan<byte> ReadRowData(int row)
    {
        if (row < 0)
        {
            throw new MailArchiveException("A table points to a row that it does not have.");
        }

        return _rows.LeafCount > 0
            ? PstBinary.Slice(_rows.ReadLeaf(row / _rowsPerBlock), (row % _rowsPerBlock) * _rowSize, _rowSize)
            : PstBinary.Slice(SmallRows.Span, checked((int)Math.Min(int.MaxValue / 2, (long)row * _rowSize)), _rowSize);
    }
}
