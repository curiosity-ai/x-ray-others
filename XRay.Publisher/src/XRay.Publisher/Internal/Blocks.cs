namespace XRay.Publisher.Internal;

/// <summary>A field of the Contents and Quill streams: a number, or a range that holds more fields.</summary>
/// <param name="Id">The number of the field; in an array the place of the entry.</param>
/// <param name="Type">The kind of its data, which gives its length.</param>
/// <param name="Value">Its number; the length of a range.</param>
/// <param name="Start">Where the content of a range starts.</param>
/// <param name="End">Where the field ends.</param>
internal readonly record struct Block(byte Id, byte Type, uint Value, int Start, int End)
{
    /// <summary>A length in points, stored in English Metric Units.</summary>
    public double Points => unchecked((int)Value) / 12700.0;

    /// <summary>Whether the field is a truth value that is set.</summary>
    public bool IsTrue => Type is not (0x02 or 0x00) || Value != 0;
}

/// <summary>Reads the fields that Publisher 2002 and later use in the Contents and Quill streams.</summary>
internal static class Blocks
{
    /// <summary>The fields of a chunk: a length that counts itself, then the fields.</summary>
    public static List<Block> Chunk(byte[] data, long offset, long limit, ReadContext context)
    {
        if (offset < 0 || offset + 4 > data.Length)
        {
            return [];
        }

        var length = Bytes.U32(data, offset);
        return Read(data, (int)offset + 4, Math.Min(Math.Min(limit, data.Length), offset + length), context);
    }

    public static List<Block> Children(byte[] data, Block block, ReadContext context) => block.Type >= 0x80 ? Read(data, block.Start, block.End, context) : [];

    public static Block? Find(List<Block> blocks, byte id)
    {
        foreach (var block in blocks)
        {
            if (block.Id == id)
            {
                return block;
            }
        }

        return null;
    }

    private static List<Block> Read(byte[] data, int at, long end, ReadContext context)
    {
        var result = new List<Block>();
        while (at + 2 <= end)
        {
            context.CountRecord();
            byte id = data[at], type = data[at + 1];
            at += 2;
            var fixedLength = Length(type);
            if (fixedLength == -2)
            {
                // The lowest three bits seem to be more of the number: a list of more than 32 entries goes on with them.
                fixedLength = Length((byte)(type & 0xF8));
            }

            if (fixedLength == -2)
            {
                context.Warn($"A record holds a field of the unknown type 0x{type:X2}; the rest of the record was skipped.");
                break;
            }

            long length = fixedLength >= 0 ? fixedLength : Bytes.U32(data, at);
            if ((fixedLength < 0 && length < 4) || at + length > end)
            {
                context.Warn("A record is shorter than its fields say; the rest of it was skipped.");
                break;
            }

            var value = fixedLength == 2 ? Bytes.U16(data, at) : fixedLength == 0 ? 0 : Bytes.U32(data, at);
            result.Add(new Block(id, type, value, fixedLength < 0 ? at + 4 : at, (int)(at + length)));
            at += (int)length;
        }

        return result;
    }

    /// <summary>The bytes after the two of the header; -1 for a range that starts with its length, -2 for an unknown type.</summary>
    private static int Length(byte type) => type switch
    {
        0x00 or 0x02 or 0x05 or 0x08 or 0x0A or 0x78 => 0,
        0x07 or 0x10 or 0x12 or 0x18 or 0x1A => 2,
        0x20 or 0x22 or 0x58 or 0x68 or 0x70 or 0xB8 => 4,
        0x28 => 8,
        0x38 => 16,
        0x48 => 24,
        0x80 or 0x82 or 0x88 or 0x8A or 0x90 or 0x98 or 0xA0 or 0xC0 => -1,
        _ => -2,
    };
}
