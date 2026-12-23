using System.Buffers.Binary;
using System.IO.Compression;
using UglyToad.PdfPig;

namespace XRay.Pdf.Tests;

internal static class Samples
{
    public static byte[] Font { get; } = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fonts", "LiberationSerif-Regular.ttf"));

    public static byte[] Write(Action<PdfDocumentWriter> content, PdfWriterOptions? options = null)
    {
        using var stream = new MemoryStream();
        using var pdf = new PdfDocumentWriter(stream, options);
        content(pdf);
        pdf.Finish(TestContext.Current.CancellationToken);
        return stream.ToArray();
    }

    /// <summary>The letters of the first page in the order of the file.</summary>
    public static string TextOf(byte[] file)
    {
        using var pdf = PdfDocument.Open(file);
        return string.Concat(pdf.GetPage(1).Letters.Select(letter => letter.Value));
    }

    /// <summary>A baseline JPEG header with nothing after it: enough for a file that only carries the data.</summary>
    public static byte[] Jpeg(int width = 40, int height = 30, int components = 3, int orientation = 0, bool adobe = false, byte frame = 0xC0, byte precision = 8)
    {
        var data = new List<byte> { 0xFF, 0xD8 };
        if (orientation > 0) data.AddRange([0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM"u8, 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0]);
        if (adobe) data.AddRange([0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0]);
        data.AddRange([0xFF, frame, 0, (byte)(8 + components * 3), precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components]);
        for (int i = 0; i < components; i++) data.AddRange([(byte)i, 0x11, 0]);
        data.AddRange([0xFF, 0xD9]);
        return [.. data];
    }

    public static byte[] Png(int width, int height, int depth, int colorType, byte[] rows, bool interlaced = false, byte[]? palette = null, byte[]? transparency = null)
    {
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8]  = (byte)depth;
        header[9]  = (byte)colorType;
        header[12] = (byte)(interlaced ? 1 : 0);
        Chunk("IHDR"u8, header);
        if (palette is not null) Chunk("PLTE"u8, palette);
        if (transparency is not null) Chunk("tRNS"u8, transparency);
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(rows);
        Chunk("IDAT"u8, packed.ToArray());
        Chunk("IEND"u8, []);
        return file.ToArray();

        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            file.Write(length);
            file.Write(type);
            file.Write(data);
            file.Write(stackalloc byte[4]); // the checksum, which the reader does not look at
        }
    }

    /// <summary>A stream that can only be written, as a network response is.</summary>
    public sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
