using System.Buffers.Binary;
using XRay.Pdf;
using XRay.Pdf.Images;
using XRay.Pdf.Rendering;

namespace XRay.Publisher.Internal;

internal enum ImageKind
{
    Unknown,
    Png,
    Jpeg,
    Gif,
    Bmp,
    Tiff,
    Emf,
    Wmf,
}

/// <summary>The bytes of a picture and what they are.</summary>
internal sealed class ImageData(byte[] bytes, ImageKind kind)
{
    private const uint PlaceableWmf = 0x9AC6CDD7;

    public byte[] Bytes { get; } = bytes;

    public ImageKind Kind { get; } = kind;

    public static ImageKind Sniff(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]))
        {
            return ImageKind.Png;
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return ImageKind.Jpeg;
        }

        if (data.StartsWith("GIF8"u8))
        {
            return ImageKind.Gif;
        }

        if (data.Length > 26 && data.StartsWith("BM"u8))
        {
            return ImageKind.Bmp;
        }

        if (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8))
        {
            return ImageKind.Tiff;
        }

        if (data.Length > 88 && BinaryPrimitives.ReadUInt32LittleEndian(data) == 1 && data[40..].StartsWith(" EMF"u8))
        {
            return ImageKind.Emf;
        }

        if (data.Length > 18 && (BinaryPrimitives.ReadUInt32LittleEndian(data) == PlaceableWmf
            || (data[0] is 1 or 2 && data[1] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) == 9 && BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) is 0x100 or 0x300)))
        {
            return ImageKind.Wmf;
        }

        return ImageKind.Unknown;
    }

    /// <summary>
    /// Makes a file of a device-independent bitmap: a header, a colour table and pixels, as metafiles and older drawings hold them.
    /// Null when it is damaged.
    /// </summary>
    public static ImageData? FromDib(ReadOnlySpan<byte> info, ReadOnlySpan<byte> bits)
    {
        if (info.Length < 12)
        {
            return null;
        }

        var size = BinaryPrimitives.ReadInt32LittleEndian(info);
        int table, depth, compression = 0;
        if (size == 12)
        {
            depth = BinaryPrimitives.ReadUInt16LittleEndian(info[10..]);
            table = depth <= 8 ? 3 << depth : 0;
        }
        else if (size is >= 40 and <= 256 && info.Length >= 40)
        {
            depth = BinaryPrimitives.ReadUInt16LittleEndian(info[14..]);
            compression = BinaryPrimitives.ReadInt32LittleEndian(info[16..]);
            var used = BinaryPrimitives.ReadInt32LittleEndian(info[32..]);
            table = depth is > 0 and <= 8 ? 4 * (used is > 0 and <= 256 ? used : 1 << depth) : used is > 0 and <= 256 ? used * 4 : 0;
            table += size == 40 && compression == 3 ? 12 : size == 40 && compression == 6 ? 16 : 0;
        }
        else
        {
            return null;
        }

        var header = size + table;
        if (header > info.Length)
        {
            return null;
        }

        if (bits.IsEmpty)
        {
            bits = info[header..];
        }

        if (compression is 4 or 5)
        {
            // The pixels are a whole JPEG or PNG file.
            var kind = Sniff(bits);
            return kind is ImageKind.Jpeg or ImageKind.Png ? new ImageData(bits.ToArray(), kind) : null;
        }

        var file = new byte[14 + header + bits.Length];
        "BM"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), 14 + header);
        info[..header].CopyTo(file.AsSpan(14));
        bits.CopyTo(file.AsSpan(14 + header));
        return new ImageData(file, ImageKind.Bmp);
    }

    /// <summary>The picture as an image of a PDF document; null when it is damaged.</summary>
    public PdfImage? ToPdf(PdfDocument document)
    {
        try
        {
            return Kind switch
            {
                ImageKind.Png => document.CreateImageFromPng(Bytes),
                ImageKind.Jpeg => document.CreateImageFromJpeg(Bytes),
                ImageKind.Gif => document.CreateImageFromGif(Bytes),
                ImageKind.Bmp => document.CreateImageFromBmp(Bytes),
                ImageKind.Tiff => document.CreateImageFromTiff(Bytes, 0),
                _ => null,
            };
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or NotSupportedException or InvalidOperationException or OverflowException or IOException)
        {
            return null;
        }
    }

    /// <summary>The picture as a PNG file, for a browser that does not read its own format; null when that fails.</summary>
    public byte[]? ToPng(int maxPixels, CancellationToken token)
    {
        using var document = FontSet.CreateEngine([]).Create();
        if (ToPdf(document) is not { Width: > 0, Height: > 0 } image || (long)image.Width * image.Height > maxPixels || image.Width > 14_400 || image.Height > 14_400)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        var page = document.Pages.Add(new PdfRectangle(0, 0, image.Width, image.Height));
        using (var canvas = page.CreateCanvas())
        {
            canvas.DrawImage(image, 0, 0, image.Width, image.Height);
        }

        using var rasterizer = new SoftwareRasterizer();
        using var bitmap = rasterizer.Render(page, new RenderOptions().WithDpi(72).WithCancellation(token));
        using var output = new MemoryStream();
        bitmap.SavePng(output);
        return output.ToArray();
    }
}
