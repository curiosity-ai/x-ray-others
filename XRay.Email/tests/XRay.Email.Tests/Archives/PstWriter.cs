using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using XRay.Email.Archives.Pst;

namespace XRay.Email.Tests.Archives;

internal enum PstKind
{
    Ansi,
    Unicode,
    Large,
}

internal sealed record TestAttachment(string Name, byte[] Data);

internal sealed record TestMessage(string Subject, string Body = "body", string Class = "IPM.Note")
{
    public DateTime Date { get; init; } = new(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);

    public string[] Recipients { get; init; } = [];

    public TestAttachment[] Attachments { get; init; } = [];

    public TestMessage? Embedded { get; init; }

    public string[] Categories { get; init; } = [];
}

internal sealed record TestFolder(string Name, IEnumerable<TestMessage>? Messages = null, params TestFolder[] Folders)
{
    public bool Hidden { get; init; }

    public bool IsSearch { get; init; }
}

/// <summary>
/// Writes small Outlook stores from [MS-PST], for the forms that no sample file has: ANSI, the cyclic encoding, trees of more
/// than one level. It holds the list of blocks in memory and nothing else, so it also writes large ones.
/// </summary>
internal sealed class PstWriter
{
    private readonly Stream _output;
    private readonly PstKind _kind;
    private readonly int _crypt;
    private readonly byte[] _permute = new byte[256];
    private readonly List<(ulong Id, long Offset, int Stored, int Length)> _blocks = [];
    private readonly List<(uint Id, ulong Data, ulong Subnodes, uint Parent)> _nodes = [];
    private readonly bool _wide;
    private readonly Encoding _text;
    private ulong _nextBlock = 4;
    private uint _nextFolder = 0x400;
    private uint _nextMessage = 0x10000;
    private uint _nextValue = 0x800;

    private PstWriter(Stream output, PstKind kind, int crypt)
    {
        _output = output;
        _kind = kind;
        _crypt = crypt;
        _wide = kind != PstKind.Ansi;
        _text = _wide ? Encoding.Unicode : Encoding.Latin1;
        for (var value = 0; value < 256; value++)
        {
            Span<byte> one = [(byte)value];
            PstCodec.DecodePermute(one);
            _permute[one[0]] = (byte)value;
        }
    }

    public static byte[] Write(PstKind kind, int crypt, params TestFolder[] folders)
    {
        var output = new MemoryStream();
        Write(output, kind, crypt, folders);
        return output.ToArray();
    }

    public static void Write(Stream output, PstKind kind, int crypt, params TestFolder[] folders) => new PstWriter(output, kind, crypt).WriteStore(folders);

    /// <summary>Changes bytes before the checksums are made, so that the damage gets to the readers behind them.</summary>
    public static byte[] WriteDamaged(PstKind kind, Random random, params TestFolder[] folders)
    {
        var output = new MemoryStream();
        new PstWriter(output, kind, 0) { _damage = random }.WriteStore(folders);
        return output.ToArray();
    }

    private Random? _damage;

    private void Damage(byte[] data)
    {
        if (_damage is not null && _damage.Next(40) == 0)
        {
            for (var flip = _damage.Next(1, 6); flip > 0; flip--)
            {
                // The start and the end hold the counts and offsets; small and extreme values do the most
                var place = _damage.Next(3) switch { 0 => _damage.Next(Math.Min(64, data.Length)), 1 => data.Length - 1 - _damage.Next(Math.Min(64, data.Length)), _ => _damage.Next(data.Length) };
                data[place] = _damage.Next(3) switch { 0 => 0, 1 => 0xFF, _ => (byte)_damage.Next(256) };
            }
        }
    }

    private int MaxBlock => _kind switch { PstKind.Ansi => 8180, PstKind.Unicode => 8176, _ => 65512 };

    private int IdSize => _wide ? 8 : 4;

    private uint StringType => _wide ? 0x1Fu : 0x1Eu;

    private void WriteStore(TestFolder[] folders)
    {
        _output.SetLength(0);
        _output.Position = 0x5000;
        var top = AddFolder(new TestFolder("Top of Personal Folders", null, folders), 0x122);
        var root = new TestFolder("Root");
        AddFolderNodes(0x122, 0x122, root, [], [(top, "Top of Personal Folders")]);

        var entryId = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(entryId.AsSpan(20), top);
        AddNode(0x21, 0, (0x0FF90102, new byte[16].Select((_, index) => (byte)index).ToArray()), (0x30010000 | StringType, "Test store"), (0x35E00102, entryId), (0x67FF0003, 0x1234));

        // One named property: Keywords in PS_PUBLIC_STRINGS, which holds the categories
        var name = Encoding.Unicode.GetBytes("Keywords");
        AddNode(0x61, 0, (0x00010003, 1), (0x00020102, new byte[16]), (0x00030102, new byte[] { 0, 0, 0, 0, 5, 0, 0, 0 }), (0x00040102, (byte[])[.. BitConverter.GetBytes(name.Length), .. name]));

        var nodes = _nodes.OrderBy(node => node.Id).Select(node =>
        {
            var entry = new byte[_wide ? 32 : 16];
            WriteId(entry, 0, node.Id);
            WriteId(entry, IdSize, node.Data);
            WriteId(entry, IdSize * 2, node.Subnodes);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(IdSize * 3), node.Parent);
            return ((ulong)node.Id, entry);
        });
        var nodeRoot = WriteTree(nodes, 0x81);
        var blocks = _blocks.OrderBy(block => block.Id).Select(block =>
        {
            var entry = new byte[_wide ? 24 : 12];
            WriteId(entry, 0, block.Id);
            WriteId(entry, IdSize, (ulong)block.Offset);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(IdSize * 2), (ushort)block.Stored);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan((IdSize * 2) + 2), (ushort)(_kind == PstKind.Large ? block.Length : 2));
            return (block.Id, entry);
        });
        var blockRoot = WriteTree(blocks, 0x80);

        var header = new byte[_wide ? 564 : 512];
        "!BDN"u8.CopyTo(header);
        header[8] = (byte)'S';
        header[9] = (byte)(_kind == PstKind.Large ? 'O' : 'M');
        header[10] = (byte)(_kind switch { PstKind.Ansi => 14, PstKind.Unicode => 23, _ => 36 });
        header[12] = 19;
        header[14] = header[15] = 1;
        var place = _wide ? 180 : 164;
        WriteId(header, place + 4, (ulong)_output.Length);
        WriteId(header, place + (_wide ? 36 : 20), 1);
        WriteId(header, place + (_wide ? 44 : 24), (ulong)nodeRoot);
        WriteId(header, place + (_wide ? 52 : 28), 2);
        WriteId(header, place + (_wide ? 60 : 32), (ulong)blockRoot);
        header[_wide ? 512 : 460] = 0x80;
        header[_wide ? 513 : 461] = (byte)_crypt;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), PstCodec.Crc(header.AsSpan(8, 471)));
        _output.Position = 0;
        _output.Write(header);
        _output.Flush();
    }

    private uint AddFolder(TestFolder folder, uint parent)
    {
        var id = (_nextFolder++ << 5) | (folder.IsSearch ? 3u : 2u);
        var messages = new List<(uint Id, TestMessage Message)>();
        foreach (var message in folder.Messages ?? [])
        {
            var messageId = (_nextMessage++ << 5) | 4;
            var (data, subnodes) = BuildMessage(message);
            _nodes.Add((messageId, data, subnodes, id));
            messages.Add((messageId, message with { Body = string.Empty, Attachments = [], Embedded = null }));
        }

        AddFolderNodes(id, parent, folder, messages, folder.Folders.Select(child => (AddFolder(child, id), child.Name)).ToList());
        return id;
    }

    private void AddFolderNodes(uint id, uint parent, TestFolder folder, List<(uint Id, TestMessage Message)> messages, List<(uint Id, string Name)> children)
    {
        AddNode(id, parent, (0x30010000 | StringType, folder.Name), (0x36020003, messages.Count), (0x10F4000B, folder.Hidden));
        var (hierarchy, hierarchySubnodes) = BuildTable([0x30010000 | StringType, 0x67F20003], children.Select(child => (child.Id, new object?[] { child.Name, (int)child.Id })));
        _nodes.Add(((id & ~0x1Fu) | 0x0D, hierarchy, hierarchySubnodes, 0));
        var (contents, contentsSubnodes) = BuildTable(
            [0x001A0000 | StringType, 0x00370000 | StringType, 0x00390040, 0x0E080003, 0x67F20003],
            messages.Select(message => (message.Id, new object?[] { message.Message.Class, Subject(message.Message.Subject), message.Message.Date, 1000, (int)message.Id })));
        _nodes.Add(((id & ~0x1Fu) | 0x0E, contents, contentsSubnodes, 0));
    }

    private static string Subject(string subject) =>
        subject.StartsWith("Re: ", StringComparison.Ordinal) ? "\u0001\u0005" + subject : "\u0001\u0001" + subject;

    private (ulong Data, ulong Subnodes) BuildMessage(TestMessage message)
    {
        var subnodes = new List<(uint Id, ulong Data, ulong Subnodes)>();
        var properties = new List<(uint Tag, object Value)>
        {
            (0x001A0000 | StringType, message.Class),
            (0x00370000 | StringType, Subject(message.Subject)),
            (0x00390040, message.Date),
            (0x0E070003, 1),
            (0x10000000 | StringType, message.Body),
        };
        if (!_wide)
        {
            properties.Add((0x3FFD0003, 28591));
        }

        if (message.Categories.Length > 0)
        {
            properties.Add((0x80001000 | StringType, message.Categories));
        }

        if (message.Recipients.Length > 0)
        {
            var (data, sub) = BuildTable(
                [0x0C150003, 0x30010000 | StringType, 0x39FE0000 | StringType, 0x67F20003],
                message.Recipients.Select((recipient, index) => ((uint)index, new object?[] { 1, recipient, recipient, index })));
            subnodes.Add((0x692, data, sub));
        }

        var attachments = new List<(uint Id, ulong Data, ulong Subnodes)>();
        foreach (var attachment in message.Attachments)
        {
            var (data, sub) = BuildProperties([], (0x0E200003, attachment.Data.Length), (0x37010102, attachment.Data), (0x37070000 | StringType, attachment.Name), (0x37050003, 1));
            attachments.Add((NextValue(5), data, sub));
        }

        if (message.Embedded is { } embedded)
        {
            var (inner, innerSubnodes) = BuildMessage(embedded);
            var id = NextValue(4);
            var reference = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(reference, id);
            var (data, sub) = BuildProperties([(id, inner, innerSubnodes)], (0x3701000D, reference), (0x30010000 | StringType, embedded.Subject), (0x37050003, 5));
            attachments.Add((NextValue(5), data, sub));
        }

        if (attachments.Count > 0)
        {
            var (data, sub) = BuildTable([0x0E200003, 0x67F20003], attachments.Select(attachment => (attachment.Id, new object?[] { 1, (int)attachment.Id })));
            subnodes.Add((0x671, data, sub));
            subnodes.AddRange(attachments);
        }

        return BuildProperties(subnodes, [.. properties]);
    }

    private void AddNode(uint id, uint parent, params (uint Tag, object Value)[] properties)
    {
        var (data, subnodes) = BuildProperties([], properties);
        _nodes.Add((id, data, subnodes, parent));
    }

    private uint NextValue(uint kind) => (_nextValue++ << 5) | kind;

    private (ulong Data, ulong Subnodes) BuildProperties(List<(uint Id, ulong Data, ulong Subnodes)> subnodes, params (uint Tag, object Value)[] properties)
    {
        var heap = new Heap(this, 0xBC);
        var records = properties.OrderBy(property => property.Tag >> 16).Select(property =>
        {
            var record = new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(record, (ushort)(property.Tag >> 16));
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), (ushort)property.Tag);
            var value = Encode(property.Value);
            if (value.Length <= 4 && property.Tag % 0x10000 is 3 or 0x0B)
            {
                value.CopyTo(record.AsSpan(4));
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), AddValue(heap, subnodes, value));
            }

            return record;
        }).ToList();
        return (heap.Finish(heap.AddTree(records, 2, 6)), AddSubnodes(subnodes));
    }

    private (ulong Data, ulong Subnodes) BuildTable(uint[] tags, IEnumerable<(uint Id, object?[] Cells)> rows)
    {
        var heap = new Heap(this, 0x7C);
        var subnodes = new List<(uint Id, ulong Data, ulong Subnodes)>();

        // Row id, row version, then the cells: 8 bytes first, then 4
        var offsets = new int[tags.Length];
        var next = 8;
        foreach (var size in new[] { 8, 4 })
        {
            for (var index = 0; index < tags.Length; index++)
            {
                if ((tags[index] == 0x67F20003 ? 0 : (ushort)tags[index] == 0x40 ? 8 : 4) == size)
                {
                    offsets[index] = next;
                    next += size;
                }
            }
        }

        var bitmap = next;
        var rowSize = bitmap + ((tags.Length + 7) / 8);
        var matrix = new MemoryStream();
        var index0 = new List<byte[]>();
        var rowsPerBlock = MaxBlock / rowSize;
        foreach (var (id, cells) in rows)
        {
            var row = new byte[rowSize];
            BinaryPrimitives.WriteUInt32LittleEndian(row, id);
            for (var column = 0; column < tags.Length; column++)
            {
                if (cells[column] is not { } cell)
                {
                    continue;
                }

                row[bitmap + (column / 8)] |= (byte)(0x80 >> (column % 8));
                var value = Encode(cell);
                if ((ushort)tags[column] is 0x1E or 0x1F)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(offsets[column]), AddValue(heap, subnodes, value));
                }
                else if (tags[column] != 0x67F20003)
                {
                    value.CopyTo(row.AsSpan(offsets[column]));
                }
            }

            if (index0.Count > 0 && index0.Count % rowsPerBlock == 0)
            {
                matrix.Write(new byte[MaxBlock - (rowsPerBlock * rowSize)]);
            }

            matrix.Write(row);
            var record = new byte[4 + (_wide ? 4 : 2)];
            BinaryPrimitives.WriteUInt32LittleEndian(record, id);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)index0.Count);
            if (_wide)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), (uint)index0.Count);
            }

            index0.Add(record);
        }

        var info = new byte[22 + (tags.Length * 8)];
        info[0] = 0x7C;
        info[1] = (byte)tags.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(2), (ushort)bitmap);
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(4), (ushort)bitmap);
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(6), (ushort)bitmap);
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(8), (ushort)rowSize);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(10), heap.AddTree(index0, 4, _wide ? 4 : 2));
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(14), matrix.Length == 0 ? 0 : AddValue(heap, subnodes, matrix.ToArray()));
        for (var column = 0; column < tags.Length; column++)
        {
            var place = info.AsSpan(22 + (column * 8));
            BinaryPrimitives.WriteUInt32LittleEndian(place, tags[column]);
            BinaryPrimitives.WriteUInt16LittleEndian(place[4..], (ushort)offsets[column]);
            place[6] = (byte)((ushort)tags[column] == 0x40 ? 8 : 4);
            place[7] = (byte)column;
        }

        return (heap.Finish(heap.Add(info)), AddSubnodes(subnodes));
    }

    private uint AddValue(Heap heap, List<(uint Id, ulong Data, ulong Subnodes)> subnodes, byte[] value)
    {
        if (value.Length == 0)
        {
            return 0;
        }

        if (value.Length <= 3580)
        {
            return heap.Add(value);
        }

        var id = NextValue(0x1F);
        subnodes.Add((id, AddData(value), 0));
        return id;
    }

    private byte[] Encode(object value)
    {
        switch (value)
        {
            case string text:
                return _text.GetBytes(text);
            case string[] texts:
                var items = texts.Select(_text.GetBytes).ToArray();
                var output = new MemoryStream();
                output.Write(BitConverter.GetBytes(items.Length));
                var offset = 4 + (4 * items.Length);
                foreach (var item in items)
                {
                    output.Write(BitConverter.GetBytes(offset));
                    offset += item.Length;
                }

                Array.ForEach(items, item => output.Write(item));
                return output.ToArray();
            case int number:
                return BitConverter.GetBytes(number);
            case bool flag:
                return [(byte)(flag ? 1 : 0), 0, 0, 0];
            case DateTime date:
                return BitConverter.GetBytes(date.ToFileTimeUtc());
            default:
                return (byte[])value;
        }
    }

    private ulong AddData(ReadOnlySpan<byte> data)
    {
        if (data.Length <= MaxBlock)
        {
            return AddBlock(data.ToArray(), isInternal: false);
        }

        var total = data.Length;
        var leaves = new List<(ulong Id, int Length)>();
        while (data.Length > 0)
        {
            var count = Math.Min(MaxBlock, data.Length);
            leaves.Add((AddBlock(data[..count].ToArray(), isInternal: false), count));
            data = data[count..];
        }

        var perList = (MaxBlock - 8) / IdSize;
        if (leaves.Count <= perList)
        {
            return AddList(1, total, leaves.Select(leaf => leaf.Id));
        }

        return AddList(2, total, leaves.Chunk(perList).Select(part => AddList(1, part.Sum(leaf => leaf.Length), part.Select(leaf => leaf.Id))).ToList());
    }

    private ulong AddList(byte level, int length, IEnumerable<ulong> blocks)
    {
        var ids = blocks.ToArray();
        var data = new byte[8 + (ids.Length * IdSize)];
        data[0] = 1;
        data[1] = level;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)ids.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), length);
        for (var index = 0; index < ids.Length; index++)
        {
            WriteId(data, 8 + (index * IdSize), ids[index]);
        }

        return AddBlock(data, isInternal: true);
    }

    private ulong AddSubnodes(List<(uint Id, ulong Data, ulong Subnodes)> subnodes)
    {
        if (subnodes.Count == 0)
        {
            return 0;
        }

        var header = _wide ? 8 : 4;
        ulong AddNodes(byte level, List<ulong[]> entries)
        {
            var data = new byte[header + (entries.Count * entries[0].Length * IdSize)];
            data[0] = 2;
            data[1] = level;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)entries.Count);
            for (var index = 0; index < entries.Count; index++)
            {
                for (var field = 0; field < entries[index].Length; field++)
                {
                    WriteId(data, header + (((index * entries[index].Length) + field) * IdSize), entries[index][field]);
                }
            }

            return AddBlock(data, isInternal: true);
        }

        var sorted = subnodes.OrderBy(node => node.Id).ToList();
        var leaves = sorted.Chunk(300).Select(part => new ulong[] { part[0].Id, AddNodes(0, part.Select(node => new ulong[] { node.Id, node.Data, node.Subnodes }).ToList()) }).ToList();
        return leaves.Count == 1 ? leaves[0][1] : AddNodes(1, leaves);
    }

    private ulong AddBlock(byte[] data, bool isInternal)
    {
        var id = _nextBlock | (isInternal ? 2ul : 0);
        _nextBlock += 4;
        Damage(data);
        var length = data.Length;
        if (!isInternal && _crypt == 1)
        {
            data = Array.ConvertAll(data, value => _permute[value]);
        }
        else if (!isInternal && _crypt == 2)
        {
            data = data.ToArray();
            PstCodec.DecodeCyclic(data, (uint)id); // it undoes itself
        }

        if (_kind == PstKind.Large)
        {
            var compressed = new MemoryStream();
            using (var deflater = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                deflater.Write(data);
            }

            data = compressed.Length < data.Length ? compressed.ToArray() : data;
        }

        var trailerSize = _kind switch { PstKind.Ansi => 12, PstKind.Unicode => 16, _ => 24 };
        var alignment = _kind == PstKind.Large ? 512 : 64;
        var block = new byte[(data.Length + trailerSize + alignment - 1) / alignment * alignment];
        data.CopyTo(block, 0);
        var trailer = block.AsSpan(block.Length - trailerSize);
        BinaryPrimitives.WriteUInt16LittleEndian(trailer, (ushort)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[(_wide ? 4 : 8)..], PstCodec.Crc(data));
        WriteId(trailer, _wide ? 8 : 4, id);
        if (_kind == PstKind.Large)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(trailer[18..], (ushort)length);
        }

        _blocks.Add((id, _output.Position, data.Length, length));
        _output.Write(block);
        return id;
    }

    private long WriteTree(IEnumerable<(ulong Key, byte[] Entry)> entries, byte type)
    {
        var pageSize = _kind == PstKind.Large ? 4096 : 512;
        var trailerSize = _kind switch { PstKind.Ansi => 12, PstKind.Unicode => 16, _ => 24 };
        var counts = pageSize - trailerSize - (_kind switch { PstKind.Ansi => 4, PstKind.Unicode => 8, _ => 16 });
        _output.Position = (_output.Position + pageSize - 1) / pageSize * pageSize;
        for (byte level = 0; ; level++)
        {
            var pages = new List<(ulong Key, byte[] Entry)>();
            foreach (var part in Chunks(entries, counts))
            {
                var page = new byte[pageSize];
                var size = part[0].Entry.Length;
                for (var index = 0; index < part.Count; index++)
                {
                    part[index].Entry.CopyTo(page, index * size);
                }

                var fields = page.AsSpan(counts);
                if (_kind == PstKind.Large)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(fields, (ushort)part.Count);
                    BinaryPrimitives.WriteUInt16LittleEndian(fields[2..], (ushort)(counts / size));
                    fields = fields[2..];
                }
                else
                {
                    fields[0] = (byte)part.Count;
                    fields[1] = (byte)(counts / size);
                }

                fields[2] = (byte)size;
                fields[3] = level;
                Damage(page);
                var trailer = page.AsSpan(pageSize - trailerSize);
                trailer[0] = trailer[1] = type;
                BinaryPrimitives.WriteUInt32LittleEndian(trailer[(_wide ? 4 : 8)..], PstCodec.Crc(page.AsSpan(0, pageSize - trailerSize)));
                var pageId = _nextBlock;
                _nextBlock += 4;
                WriteId(trailer, _wide ? 8 : 4, pageId);

                var entry = new byte[IdSize * 3];
                WriteId(entry, 0, part[0].Key);
                WriteId(entry, IdSize, pageId);
                WriteId(entry, IdSize * 2, (ulong)_output.Position);
                pages.Add((part[0].Key, entry));
                _output.Write(page);
            }

            if (pages.Count == 1)
            {
                return _output.Position - pageSize;
            }

            entries = pages;
        }
    }

    private static IEnumerable<List<(ulong Key, byte[] Entry)>> Chunks(IEnumerable<(ulong Key, byte[] Entry)> entries, int room)
    {
        var part = new List<(ulong Key, byte[] Entry)>();
        foreach (var entry in entries)
        {
            if ((part.Count + 1) * entry.Entry.Length > room)
            {
                yield return part;
                part = [];
            }

            part.Add(entry);
        }

        yield return part;
    }

    private void WriteId(Span<byte> data, int offset, ulong value)
    {
        if (_wide)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(data[offset..], value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], (uint)value);
        }
    }

    private sealed class Heap(PstWriter writer, byte kind)
    {
        private readonly List<List<byte[]>> _pages = [[]];
        private int _used = 12;

        public uint Add(byte[] value)
        {
            if (_used + value.Length + 4 + ((_pages[^1].Count + 2) * 2) > writer.MaxBlock)
            {
                _pages.Add([]);
                _used = 2;
            }

            _used += value.Length;
            _pages[^1].Add(value);
            return ((uint)_pages[^1].Count << 5) | ((uint)(_pages.Count - 1) << (writer._kind == PstKind.Large ? 19 : 16));
        }

        public uint AddTree(List<byte[]> records, int keySize, int valueSize)
        {
            var header = new byte[8];
            header[0] = 0xB5;
            header[1] = (byte)keySize;
            header[2] = (byte)valueSize;
            if (records.Count > 0)
            {
                while (true)
                {
                    var parts = records.Chunk(3580 / records[0].Length).Select(part =>
                    {
                        var entry = new byte[keySize + 4];
                        part[0].AsSpan(0, keySize).CopyTo(entry);
                        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(keySize), Add(part.SelectMany(record => record).ToArray()));
                        return entry;
                    }).ToList();
                    if (parts.Count == 1)
                    {
                        parts[0].AsSpan(keySize).CopyTo(header.AsSpan(4));
                        break;
                    }

                    records = parts;
                    header[3]++;
                }
            }

            return Add(header);
        }

        public ulong Finish(uint root)
        {
            var data = new MemoryStream();
            for (var index = 0; index < _pages.Count; index++)
            {
                var values = _pages[index];
                var start = index == 0 ? 12 : 2;
                var map = start + values.Sum(value => value.Length);
                map += map % 2;
                var last = index == _pages.Count - 1;
                var page = new byte[last ? map + 4 + ((values.Count + 1) * 2) : writer.MaxBlock];
                BinaryPrimitives.WriteUInt16LittleEndian(page, (ushort)map);
                if (index == 0)
                {
                    page[2] = 0xEC;
                    page[3] = kind;
                    BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(4), root);
                }

                BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(map), (ushort)values.Count);
                for (var item = 0; item <= values.Count; item++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(map + 4 + (item * 2)), (ushort)start);
                    if (item < values.Count)
                    {
                        values[item].CopyTo(page, start);
                        start += values[item].Length;
                    }
                }

                data.Write(page);
            }

            return writer.AddData(data.ToArray());
        }
    }
}
