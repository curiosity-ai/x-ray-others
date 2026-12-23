namespace XRay.Publisher.Internal;

/// <summary>The properties of an OfficeArt shape ([MS-ODRAW] 2.3), over the defaults of the document.</summary>
internal sealed class ArtProperties(ArtProperties? defaults)
{
    private readonly Dictionary<int, uint> _values = [];
    private readonly Dictionary<int, byte[]> _arrays = [];

    public void Read(byte[] data, int start, int end, int count, ReadContext context)
    {
        long extra = start + (6L * count);
        for (var i = 0; i < count && start + (6L * i) + 6 <= end; i++)
        {
            context.CountRecord();
            var id = Bytes.U16(data, start + (6L * i));
            var value = Bytes.U32(data, start + (6L * i) + 2);
            if ((id & 0x8000) == 0)
            {
                Set(id & 0x3FFF, value);
                continue;
            }

            long length = value;
            if ((id & 0x3FFF) is 0x0145 or 0x0146 or 0x0151 or 0x0152 or 0x0155 or 0x0156 or 0x0157 or 0x0158 or 0x0197 or 0x0383 or 0x01CF && Bytes.U16(data, extra + 4) is var size)
            {
                // The length of an array may leave out its header.
                var whole = 6 + ((long)Bytes.U16(data, extra) * (size == 0xFFF0 ? 4 : size));
                length = length + 6 == whole ? whole : length;
            }

            var until = Math.Min(extra + length, end);
            if (until > extra)
            {
                _arrays[id & 0x3FFF] = data[(int)extra..(int)until];
            }

            extra += length;
        }
    }

    public uint? Get(int id) => _values.TryGetValue(id, out var value) ? value : defaults?.Get(id);

    public int Get(int id, int fallback) => Get(id) is { } value ? unchecked((int)value) : fallback;

    /// <summary>The value of the shape itself, not of the defaults.</summary>
    public uint? Own(int id) => _values.TryGetValue(id, out var value) ? value : null;

    public byte[]? Array(int id) => _arrays.GetValueOrDefault(id) ?? defaults?.Array(id);

    /// <summary>A length in points.</summary>
    public double Points(int id, int fallback) => Get(id, fallback) / 12700.0;

    /// <summary>A number with 16 bits after the point.</summary>
    public double Fixed(int id, double fallback) => Get(id) is { } value ? unchecked((int)value) / 65536.0 : fallback;

    /// <summary>One of the switches that share a value: the lower half has the switches, the upper half says which are set.</summary>
    public bool? Switch(int id, int bit)
    {
        if (_values.TryGetValue(id, out var value) && (value & (0x10000u << bit)) != 0)
        {
            return (value & (1u << bit)) != 0;
        }

        return defaults?.Switch(id, bit);
    }

    /// <summary>The entries of an array property: the count, the count of the room, the size of an entry, then the entries.</summary>
    public (byte[] Data, int Count, int Size)? Entries(int id)
    {
        if (Array(id) is not { Length: >= 6 } data)
        {
            return null;
        }

        int size = Bytes.U16(data, 4) is 0xFFF0 ? 4 : Bytes.U16(data, 4);
        return size is > 0 and <= 64 ? (data, Math.Min(Bytes.U16(data, 0), (data.Length - 6) / size), size) : null;
    }

    private void Set(int id, uint value)
    {
        // A second set of switches adds to the first.
        if ((id & 0x3F) == 0x3F && _values.TryGetValue(id, out var before))
        {
            var use = value >> 16;
            value = ((before | value) & 0xFFFF0000) | (before & ~use & 0xFFFF) | (value & use);
        }

        _values[id] = value;
    }
}
