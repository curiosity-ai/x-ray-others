using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using XRay.Pdf.Filters;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>One page of a TIFF file as the test reader saw it: its tags and its strips decoded into rows.</summary>
internal sealed record TiffPage(long Offset, IReadOnlyDictionary<int, uint[]> Tags, byte[] Samples)
{
    public int Width => (int)Tags[256][0];

    public int Height => (int)Tags[257][0];

    public int Compression => (int)Tags[259][0];

    public int Photometric => (int)Tags[262][0];

    public int SamplesPerPixel => (int)Tags[277][0];

    public int BitsPerSample => (int)Tags[258][0];

    public int RowBytes => BitsPerSample == 1 ? (Width + 7) / 8 : Width * SamplesPerPixel;
}

/// <summary>
/// A small, independent TIFF reader for the writer's tests: walks the IFD chain of a little-endian file and decodes strips with the
/// core's PDF filters (LZW, Group 4, JPEG), the BCL's zlib and a PackBits loop. TIFF 6.0 §2.
/// </summary>
internal static class TiffTestReader
{
    public static IReadOnlyList<TiffPage> Read(byte[] file)
    {
        Assert.Equal("II*\0"u8.ToArray(), file[..4]);
        var pages = new List<TiffPage>();
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        while (offset != 0)
        {
            Assert.Equal(0u, offset & 1);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan((int)offset));
            var tags = new Dictionary<int, uint[]>();
            int previous = -1;
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> entry = file.AsSpan((int)offset + 2 + (12 * i), 12);
                int tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
                Assert.True(tag > previous, "Tags are sorted in ascending order.");
                previous = tag;
                int type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
                int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                int size = type switch { 3 => 2, 4 => 4, 5 => 8, _ => 1 } * n;
                ReadOnlySpan<byte> values = size <= 4 ? entry[8..] : file.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), size);
                uint[] parsed = new uint[type == 5 ? n * 2 : n];
                for (int v = 0; v < parsed.Length; v++)
                {
                    parsed[v] = type == 3 ? BinaryPrimitives.ReadUInt16LittleEndian(values[(2 * v)..]) : BinaryPrimitives.ReadUInt32LittleEndian(values[(4 * v)..]);
                }

                tags[tag] = parsed;
            }

            pages.Add(new TiffPage(offset, tags, Decode(file, tags)));
            offset = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)offset + 2 + (12 * count)));
        }

        return pages;
    }

    private static byte[] Decode(byte[] file, Dictionary<int, uint[]> tags)
    {
        int width = (int)tags[256][0];
        int height = (int)tags[257][0];
        int compression = (int)tags[259][0];
        uint[] offsets = tags[273];
        uint[] counts = tags[279];
        Assert.Equal(offsets.Length, counts.Length);
        var output = new ArrayBufferWriter<byte>();
        for (int s = 0; s < offsets.Length; s++)
        {
            ReadOnlyMemory<byte> strip = file.AsMemory((int)offsets[s], (int)counts[s]);
            switch (compression)
            {
                case 1:
                    output.Write(strip.Span);
                    break;
                case 5:
                    new LzwDecodeFilter().Decode(strip, output, new FilterContext());
                    break;
                case 8:
                    using (var zlib = new ZLibStream(new MemoryStream(strip.ToArray()), CompressionMode.Decompress))
                    using (var target = new BufferStream(output))
                    {
                        zlib.CopyTo(target);
                    }

                    break;
                case 32773:
                    UnpackBits(strip.Span, output);
                    break;
                case 4:
                    new CcittFaxDecodeFilter().Decode(strip, output, new FilterContext
                    {
                        Parameters = new CosDictionary
                        {
                            [new CosName("K")] = new CosInteger(-1),
                            [new CosName("Columns")] = new CosInteger(width),
                            [new CosName("BlackIs1")] = CosBoolean.True,
                        },
                        StreamDictionary = new CosDictionary
                        {
                            [new CosName("Width")] = new CosInteger(width),
                            [new CosName("Height")] = new CosInteger(height),
                        },
                    });
                    break;
                case 7:
                    new DctDecodeFilter().Decode(strip, output, new FilterContext());
                    break;
                default:
                    throw new UnreachableException($"Compression {compression}.");
            }
        }

        return output.WrittenSpan.ToArray();
    }

    private static void UnpackBits(ReadOnlySpan<byte> data, ArrayBufferWriter<byte> output)
    {
        int i = 0;
        while (i < data.Length)
        {
            int n = (sbyte)data[i++];
            if (n >= 0)
            {
                output.Write(data.Slice(i, n + 1));
                i += n + 1;
            }
            else if (n != -128)
            {
                Span<byte> run = output.GetSpan(1 - n)[..(1 - n)];
                run.Fill(data[i++]);
                output.Advance(1 - n);
            }
        }
    }

    /// <summary>Runs <c>tiffinfo -D</c> (libtiff) over the file when it is on the PATH; returns its output, or null when it is not.</summary>
    public static string? TiffInfo(byte[] file)
    {
        string? executable = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, "tiffinfo"))
            .FirstOrDefault(File.Exists);
        if (executable is null)
        {
            return null;
        }

        string path = Path.Combine(Path.GetTempPath(), $"xray-pdf-{Guid.NewGuid():N}.tif");
        File.WriteAllBytes(path, file);
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("-D");
            start.ArgumentList.Add(path);
            using Process process = Process.Start(start)!;
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            string errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0 && errors.Length == 0, $"tiffinfo -D failed ({process.ExitCode}): {errors}");
            return standardOutput.Result;
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class BufferStream(ArrayBufferWriter<byte> output) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
