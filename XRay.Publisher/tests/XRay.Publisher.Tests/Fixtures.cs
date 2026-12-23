using System.Buffers.Binary;
using System.Text;

namespace XRay.Publisher.Tests;

/// <summary>Publications of the corpus, and a writer of small compound files.</summary>
internal static class Fixtures
{
    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> All => [.. TestDocuments.Files("pub", ".pub")];

    public static TheoryData<string> Native => [.. TestDocuments.Files("pub/native", ".pub").Where(f => File.Exists(Path.ChangeExtension(Path.Combine(TestDocuments.Root!, f), ".pdf")))];

    public static byte[] Bytes(string file) => File.ReadAllBytes(TestDocuments.FileOrSkip(file.Contains('/', StringComparison.Ordinal) ? file : "pub/" + file));

    public static PublisherDocument Load(string file, PublisherLoadOptions? options = null) => PublisherDocument.Load(Bytes(file), options, Token);

    /// <summary>A compound file with streams in its root, each of 4096 bytes or more so that none needs the small sectors.</summary>
    public static byte[] Compound(params (string Name, byte[] Data)[] streams)
    {
        const uint End = 0xFFFFFFFE, Free = 0xFFFFFFFF;
        var sectors = new List<byte[]>();
        var fat = new List<uint>();
        var directory = new byte[512 * (1 + (streams.Length / 4))];
        Entry(0, "Root Entry", 5, streams.Length > 0 ? 1 : Free, Free, End, 0);
        for (var i = 0; i < streams.Length; i++)
        {
            var data = streams[i].Data;
            if (data.Length < 4096)
            {
                Array.Resize(ref data, 4096);
            }

            Entry(i + 1, streams[i].Name, 2, Free, i + 2 <= streams.Length ? (uint)(i + 2) : Free, Add(data), data.Length);
        }

        var directoryStart = Add(directory);
        var fatStart = (uint)sectors.Count;
        var fatSectors = 1;
        while ((sectors.Count + fatSectors) * 4 > fatSectors * 512)
        {
            fatSectors++;
        }

        for (var i = 0; i < fatSectors; i++)
        {
            fat.Add(0xFFFFFFFD);
        }

        var table = new byte[fatSectors * 512];
        table.AsSpan().Fill(0xFF);
        for (var i = 0; i < fat.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 4), fat[i]);
        }

        var header = new byte[512];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 0x0003003E);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 6);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44), fatSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), directoryStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), End);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), End);
        header.AsSpan(76).Fill(0xFF);
        for (var i = 0; i < fatSectors; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + (4 * i)), fatStart + (uint)i);
        }

        return [.. header, .. sectors.SelectMany(static s => s), .. table];

        uint Add(byte[] data)
        {
            var start = (uint)sectors.Count;
            for (var at = 0; at < data.Length; at += 512)
            {
                var sector = new byte[512];
                data.AsSpan(at, Math.Min(512, data.Length - at)).CopyTo(sector);
                sectors.Add(sector);
                fat.Add(at + 512 < data.Length ? (uint)sectors.Count : End);
            }

            return start;
        }

        void Entry(int index, string name, byte type, uint child, uint right, uint start, int size)
        {
            var entry = directory.AsSpan(index * 128, 128);
            Encoding.Unicode.GetBytes(name, entry);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)((name.Length + 1) * 2));
            entry[66] = type;
            entry[67] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], Free);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], right);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[76..], child);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[116..], start);
            BinaryPrimitives.WriteInt32LittleEndian(entry[120..], size);
        }
    }
}
