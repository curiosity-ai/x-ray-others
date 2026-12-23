using System.Buffers.Binary;
using System.Text;

namespace XRay.Visio.Tests;

/// <summary>Writes the "VisioDocument" stream of a binary drawing of version 11, without compression and without the compound file around it.</summary>
internal sealed class TestBinary
{
    public const uint None = 0xFFFFFFFF;

    /// <summary>A stream of records, and one that has records and pointers to more streams.</summary>
    public const ushort Records = 0xD0, Tree = 0x51;

    private readonly MemoryStream _file = new();

    public TestBinary(byte version = 11)
    {
        _file.Write("Visio (TM) Drawing\r\n"u8);
        _file.Write(new byte[0x36 - _file.Length]);
        _file.GetBuffer()[0x1A] = version;
    }

    public readonly record struct Pointer(uint Type, long Offset, int Length, ushort Format);

    public long Length => _file.Length;

    public Pointer Add(uint type, ushort format, byte[] stream)
    {
        var offset = _file.Length;
        _file.Position = offset;
        _file.Write(stream);
        return new Pointer(type, offset, stream.Length, format);
    }

    public byte[] Build(Pointer trailer)
    {
        var file = _file.ToArray();
        Write(trailer).CopyTo(file, 0x24);
        return file;
    }

    private static byte[] Write(Pointer pointer)
    {
        var bytes = new byte[18];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, pointer.Type);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)pointer.Offset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)pointer.Length);
        bytes.AsSpan(16)[0] = (byte)pointer.Format;
        return bytes;
    }

    /// <summary>A stream of pointers. Its first bytes can also be read as the record of a page without a background.</summary>
    public static byte[] Pointers(uint? count, params Pointer[] pointers) =>
        [.. Bytes(20u, 0u, None, 0u, 0u, count ?? (uint)pointers.Length, 0u), .. pointers.SelectMany(Write)];

    public static byte[] Record(uint type, uint id, ushort level, byte[] data) => [.. Bytes(type, id, 0u, (uint)data.Length, level, (byte)0x50), .. data];

    public static byte[] Shape(uint type, uint id, uint parent, double x, double y, double width, double height, string text) =>
    [
        .. Record(type, id, 1, [.. new byte[10], .. Bytes(parent, 0u, None, 0u, None, 0u, None, 0u, None, 0u, None)]),
        .. Record(0x9B, 0, 3, Bytes((byte)65, x, (byte)65, y, (byte)65, width, (byte)65, height, (byte)65, width / 2, (byte)65, height / 2, (byte)80, 0.0, (byte)0, (byte)0)),
        .. Record(0x0E, 0, 3, [.. new byte[8], .. Encoding.Unicode.GetBytes(text), 0, 0]),
    ];

    public static byte[] PageSize(double width, double height) => Record(0x92, 0, 2, Bytes((byte)65, width, (byte)65, height, (byte)65, 0.0, (byte)65, 0.0, (byte)65, 1.0, (byte)65, 1.0));

    public static byte[] Bytes(params object[] values)
    {
        var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        foreach (var value in values)
        {
            switch (value)
            {
                case byte number:
                    writer.Write(number);
                    break;
                case ushort number:
                    writer.Write(number);
                    break;
                case uint number:
                    writer.Write(number);
                    break;
                case double number:
                    writer.Write(number);
                    break;
                default:
                    throw new ArgumentException(value.GetType().Name);
            }
        }

        return output.ToArray();
    }
}
