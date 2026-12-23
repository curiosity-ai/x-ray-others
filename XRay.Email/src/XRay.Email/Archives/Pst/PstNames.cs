using System.Buffers.Binary;
using XRay.Email.Cfb;
using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>The names behind the property ids from 0x8000 up, which are the store's own ([MS-PST] 2.4.7).</summary>
internal sealed class PstNames
{
    public const uint NodeId = 0x61;
    private const int MaxStream = 1 << 26;

    private readonly Dictionary<ushort, (uint Value, ushort Kind)> _entries = [];
    private readonly byte[] _guids = [];
    private readonly byte[] _strings = [];

    public PstNames(PstFile file)
    {
        try
        {
            if (!file.TryFindNode(NodeId, out var node))
            {
                return;
            }

            var properties = new PstProperties(file, node);
            _guids = Load(properties, 2);
            _strings = Load(properties, 4);
            var entries = Load(properties, 3);
            for (var offset = 0; offset + 8 <= entries.Length; offset += 8)
            {
                if (U16(entries, offset + 6) is var index and < 0x8000)
                {
                    _entries.TryAdd((ushort)(0x8000 + index), (U32(entries, offset), U16(entries, offset + 4)));
                }
            }
        }
        catch (MailArchiveException exception)
        {
            file.Report("named properties", exception.Message);
        }
    }

    /// <summary>
    /// The name of a property: its set (16 bytes, or empty for the two sets that <paramref name="wellKnownSet"/> numbers 1 and
    /// 2) and its text, or its number when the text is null.
    /// </summary>
    public bool TryGet(ushort id, out ReadOnlyMemory<byte> set, out int wellKnownSet, out byte[]? text, out uint number)
    {
        set = default;
        wellKnownSet = 0;
        text = null;
        number = 0;
        if (!_entries.TryGetValue(id, out var entry))
        {
            return false;
        }

        var index = entry.Kind >> 1;
        if (index >= 3)
        {
            var offset = (index - 3) * 16;
            if (offset + 16 > _guids.Length)
            {
                return false;
            }

            set = _guids.AsMemory(offset, 16);
        }
        else
        {
            wellKnownSet = index;
        }

        if ((entry.Kind & 1) == 0)
        {
            number = entry.Value;
            return true;
        }

        if (entry.Value > (uint)_strings.Length - 4 || _strings.Length < 4)
        {
            return false;
        }

        var length = U32(_strings, (int)entry.Value);
        if (length > _strings.Length - 4 - entry.Value)
        {
            return false;
        }

        text = _strings.AsSpan((int)entry.Value + 4, (int)length).ToArray();
        return true;
    }

    private static byte[] Load(PstProperties properties, ushort id)
    {
        var value = properties.Find(id)?.Load() ?? CfbPayload.Empty;
        return value is PstData data ? data.ToArray(MaxStream) : ReadAll(value);
    }

    private static byte[] ReadAll(CfbPayload value)
    {
        var result = new byte[value.Length];
        value.Read(0, result, CancellationToken.None);
        return result;
    }
}

/// <summary>The names used by one message, as its MSG file stores them ([MS-OXMSG] 2.2.3).</summary>
internal sealed class MsgNamesWriter(PstNames source)
{
    private readonly Dictionary<ushort, ushort?> _ids = [];
    private readonly List<byte> _entries = [];
    private readonly List<byte> _guids = [];
    private readonly List<byte> _strings = [];
    private readonly SortedDictionary<ushort, List<byte>> _buckets = [];
    private readonly Dictionary<string, int> _sets = [];
    private int _count;

    /// <summary>The id that the store's property gets in the message, or null when the store does not know its name.</summary>
    public ushort? Map(ushort id)
    {
        if (!_ids.TryGetValue(id, out var mapped))
        {
            mapped = _count < 0x7FFF && Add(id) ? (ushort)(0x8000 + _count++) : null;
            _ids.Add(id, mapped);
        }

        return mapped;
    }

    public CfbStorage Build()
    {
        var storage = new CfbStorage(Msg.MsgConstants.NamedPropertyMappingStorageName);
        storage.AddStream(new CfbStream("__substg1.0_00020102", [.. _guids]));
        storage.AddStream(new CfbStream("__substg1.0_00030102", [.. _entries]));
        storage.AddStream(new CfbStream("__substg1.0_00040102", [.. _strings]));
        foreach (var (bucket, content) in _buckets)
        {
            storage.AddStream(new CfbStream($"__substg1.0_{bucket:X4}0102", [.. content]));
        }

        return storage;
    }

    private bool Add(ushort id)
    {
        if (!source.TryGet(id, out var set, out var wellKnownSet, out var text, out var number))
        {
            return false;
        }

        var setIndex = wellKnownSet;
        if (!set.IsEmpty)
        {
            var key = Convert.ToHexString(set.Span);
            if (!_sets.TryGetValue(key, out setIndex))
            {
                setIndex = 3 + _sets.Count;
                _sets.Add(key, setIndex);
                _guids.AddRange(set.Span);
            }
        }

        var kind = (ushort)((setIndex << 1) | (text is null ? 0 : 1));
        var hash = number;
        if (text is not null)
        {
            number = (uint)_strings.Count;
            hash = PstCodec.Crc(text);
            _strings.AddRange(ToBytes((uint)text.Length));
            _strings.AddRange(text);
            _strings.AddRange(new byte[(4 - (text.Length % 4)) % 4]);
        }

        AddEntry(_entries, number, kind);
        var bucket = (ushort)(0x1000 + ((hash ^ kind) % 0x1F));
        if (!_buckets.TryGetValue(bucket, out var content))
        {
            _buckets.Add(bucket, content = []);
        }

        AddEntry(content, hash, kind);
        return true;
    }

    private static byte[] ToBytes(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private void AddEntry(List<byte> entries, uint value, ushort kind)
    {
        Span<byte> entry = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(entry, value);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], kind);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], (ushort)_count);
        entries.AddRange(entry);
    }
}
