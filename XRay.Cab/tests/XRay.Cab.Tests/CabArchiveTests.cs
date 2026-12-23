using System.Security.Cryptography;
using System.Text;

namespace XRay.Cab.Tests;

public class CabArchiveTests
{
    private static readonly byte[] Mixed = MixedData(200_003);

    public static TheoryData<CabCompression> Compressions => [CabCompression.None, CabCompression.MSZip, CabCompression.Lzx];

    [Theory]
    [MemberData(nameof(Compressions))]
    public void ReadsFilesOfAFolder(CabCompression compression)
    {
        CabWriter.Source[] files =
        [
            new("a.txt", "first"u8.ToArray(), 0x21),
            new("dir\\größe.bin", Mixed, 0xA0),
            new("empty", []),
            new("last.txt", "last"u8.ToArray()),
        ];

        using CabArchive cab = CabArchive.Open(CabWriter.Write(files, compression), Token);

        Assert.Equal(files.Select(f => f.Name), cab.Entries.Select(e => e.Name));
        Assert.Equal(files.Select(f => (long)f.Data.Length), cab.Entries.Select(e => e.Length));
        Assert.All(cab.Entries, e => Assert.Equal(compression, e.Compression));
        Assert.Equal(new DateTime(2026, 12, 23, 7, 45, 10), cab.Entries[0].LastWriteTime);
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Archive, cab.Entries[0].Attributes);
        Assert.Equal(77, cab.SetId);

        foreach ((CabEntry entry, CabWriter.Source file) in cab.Entries.Zip(files))
        {
            Assert.Equal(file.Data, Read(entry));
        }

        // Out of order, and two at once
        Assert.Equal(files[1].Data, Read(cab.Entries[1]));
        using Stream one = cab.Entries[1].Open(Token);
        Assert.Equal(files[1].Data[0], one.ReadByte());
        Assert.Equal(files[3].Data, Read(cab.Entries[3]));
        Assert.Equal(files[1].Data[1], one.ReadByte());
    }

    public static TheoryData<string, int, int> LzxLayouts()
    {
        var data = new TheoryData<string, int, int>();

        foreach (int window in new[] { 15, 16, 17, 18, 19, 20, 21 })
        {
            data.Add("1:200003", window, 0);
            data.Add("2:200003", window, 0);
        }

        data.Add("3:200003", 15, 0);
        data.Add("3:32768 1:167235", 15, 0);
        data.Add("3:101 1:1000 3:1 2:40000 3:99999 3:7 1:58895", 16, 0);
        data.Add("1:32768 3:32767 2:1 3:1 1:134466", 16, 0);
        data.Add("1:200003", 17, 200_003);
        data.Add("3:50001 2:150002", 17, 12_000_000);
        return data;
    }

    [Theory]
    [MemberData(nameof(LzxLayouts))]
    public void ReadsEveryKindOfLzxBlock(string layout, int windowBits, int translationSize)
    {
        (int, int)[] blocks = layout.Split(' ').Select(b => b.Split(':')).Select(b => (int.Parse(b[0]), int.Parse(b[1]))).ToArray();
        byte[] cab = CabWriter.Write([new("a", Mixed)], CabCompression.Lzx, windowBits, blocks, translationSize);

        if (Environment.GetEnvironmentVariable("XRAY_CAB_DUMP") is { Length: > 0 } folder)
        {
            // To check the writer with another reader, such as cabextract
            File.WriteAllBytes(Path.Combine(folder, $"{layout.Replace(':', '-').Replace(' ', '_')}-{windowBits}-{translationSize}.cab"), cab);
        }

        using CabArchive archive = CabArchive.Open(cab, Token);
        Assert.Equal(Mixed, Read(archive.Entries[0]));
    }

    [Theory]
    [MemberData(nameof(Compressions))]
    public void DamagedDataIsRefused(CabCompression compression)
    {
        byte[] whole = CabWriter.Write([new("a", Mixed)], compression);
        byte[] damaged = whole.ToArray();
        damaged[^100] ^= 0x40;

        Assert.Throws<CabFormatException>(() => ReadAll(damaged));
        Assert.Throws<CabFormatException>(() => ReadAll(whole[..^1]));
        Assert.Throws<CabFormatException>(() => CabArchive.Open(whole[..50], Token));
        Assert.Throws<CabFormatException>(() => CabArchive.Open("PK not a cabinet, but long enough to be one"u8.ToArray(), Token));
        Assert.Throws<CabFormatException>(() => CabArchive.Open([], Token));
    }

    [Theory]
    [MemberData(nameof(Compressions))]
    public void DamagedFilesThrowNothingElse(CabCompression compression)
    {
        // Without checksums, so that the damage reaches the decoders
        (int, int)[] blocks = [(1, 20_000), (3, 5_001), (2, 14_999)];
        byte[] whole = CabWriter.Write([new("a", Mixed[..15_000]), new("b", Mixed[..25_000])], compression, 15, blocks, 40_000, checksums: false);
        var random = new Random(7);

        for (int i = 0; i < 3000; i++)
        {
            byte[] damaged = whole.ToArray();
            int changes = 1 + random.Next(4);

            for (int j = 0; j < changes; j++)
            {
                damaged[random.Next(i % 2 == 0 ? 120 : damaged.Length)] = (byte)random.Next(256);
            }

            if (i % 5 == 0)
            {
                damaged = damaged[..random.Next(damaged.Length)];
            }

            try
            {
                ReadAll(damaged);
            }
            catch (CabFormatException)
            {
            }
        }
    }

    [Fact]
    public void AFileStartingAfterItsFolderIsRefused()
    {
        byte[] cab = CabWriter.Write([new("a", new byte[10])], CabCompression.None);
        cab[36 + 8 + 4] = 200;
        Assert.Throws<CabFormatException>(() => ReadAll(cab));
    }

    [Fact]
    public void AnEntryClaimingMoreThanItsFolderHoldsIsRefused()
    {
        byte[] cab = CabWriter.Write([new("a", new byte[10])], CabCompression.None);
        cab[36 + 8 + 3] = 0x7F; // about 2 GB: nothing may be reserved for it
        using CabArchive archive = CabArchive.Open(cab, Token);
        Assert.Equal(0x7F00000A, archive.Entries[0].Length);
        long before = GC.GetAllocatedBytesForCurrentThread();
        using Stream stream = archive.Entries[0].Open(Token);
        Assert.Throws<CabFormatException>(() => stream.CopyTo(Stream.Null));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1_000_000);
    }

    [Theory]
    [InlineData(0xFFFD)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    public void AFileSpreadOverCabinetsIsListedOnly(int folder)
    {
        using CabArchive cab = CabArchive.Open(CabWriter.Write([new("a", new byte[10], Folder: folder)], CabCompression.None), Token);
        Assert.True(cab.Entries[0].IsSpanned);
        Assert.Throws<CabFormatException>(() => cab.Entries[0].Open(Token));
    }

    [Fact]
    public void ReadsFromAPositionAndLeavesTheStreamOpen()
    {
        using var stream = new MemoryStream();
        stream.Write("stub"u8);
        stream.Write(CabWriter.Write([new("a", Mixed)], CabCompression.MSZip));
        stream.Position = 4;

        using (CabArchive cab = CabArchive.Open(stream, leaveOpen: true, Token))
        {
            Assert.Equal(Mixed, Read(cab.Entries[0]));
        }

        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Cancels()
    {
        byte[] cab = CabWriter.Write([new("a", Mixed)], CabCompression.Lzx);
        using var source = new CancellationTokenSource();
        using CabArchive archive = CabArchive.Open(cab, source.Token);
        using Stream stream = archive.Entries[0].Open(source.Token);
        Assert.NotEqual(0, stream.Read(new byte[10]));
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => stream.CopyTo(Stream.Null));
        Assert.Throws<OperationCanceledException>(() => CabArchive.Open(cab, source.Token));
    }

    // Written by gcab 1.6 (see the README of the folder). The hashes are those of the files before packing.
    [Theory]
    [InlineData("gcab-mszip.cab", CabCompression.MSZip)]
    [InlineData("gcab-stored.cab", CabCompression.None)]
    public void ReadsCabinetsOfAnotherWriter(string file, CabCompression compression)
    {
        using CabArchive cab = CabArchive.Open(TestDocuments.RequireFile("cab/" + file), Token);

        Assert.Equal(["lines.txt", "zeros.bin", "ünï.txt"], cab.Entries.Select(e => e.Name));
        Assert.All(cab.Entries, e => Assert.Equal(compression, e.Compression));

        string lines = string.Concat(Enumerable.Range(1, 30_000).Select(i => $"{i}\n"));
        Assert.Equal(SHA256.HashData(Encoding.ASCII.GetBytes(lines)), SHA256.HashData(Read(cab.Entries[0])));
        Assert.Equal(new byte[70_000], Read(cab.Entries[1]));
        Assert.Equal("hi\n"u8.ToArray(), Read(cab.Entries[2]));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void ReadAll(byte[] data)
    {
        using CabArchive cab = CabArchive.Open(data, Token);

        foreach (CabEntry entry in cab.Entries)
        {
            using Stream stream = entry.Open(Token);
            stream.CopyTo(Stream.Null);
        }
    }

    private static byte[] Read(CabEntry entry)
    {
        using Stream stream = entry.Open(Token);
        using var copy = new MemoryStream();
        stream.CopyTo(copy, 1000);
        return copy.ToArray();
    }

    /// <summary>Text that repeats, noise, zeros and x86 CALL opcodes.</summary>
    private static byte[] MixedData(int length)
    {
        var random = new Random(42);
        var output = new MemoryStream();

        while (output.Length < length)
        {
            switch (random.Next(4))
            {
                case 0:
                    output.Write(Encoding.ASCII.GetBytes($"The line number {random.Next(50)} of the file repeats itself. "));
                    break;
                case 1:
                    var noise = new byte[random.Next(200)];
                    random.NextBytes(noise);
                    output.Write(noise);
                    break;
                case 2:
                    output.Write(new byte[random.Next(600)]);
                    break;
                default:
                    output.WriteByte(0xE8);
                    output.Write(BitConverter.GetBytes(random.Next(-100_000, 220_000)));
                    break;
            }
        }

        return output.ToArray()[..length];
    }
}
