using System.Buffers.Binary;

namespace XRay.Pdf.Images.Import;

/// <summary>
/// Reads the pixel density that a JPEG file's JFIF <c>APP0</c> segment or a PNG file's <c>pHYs</c> chunk states, for sizing an image's
/// page (<see cref="PdfImagePageExtensions"/>). Neither reader throws: a file without a usable density reads as 0 (unknown).
/// </summary>
/// <remarks>
/// JFIF 1.02 (ITU-T T.871), the APP0 segment: units 1 are dots per inch, 2 dots per centimeter, 0 only an aspect ratio (ignored). ISO/IEC 15948
/// §11.3.5.3: unit 1 is pixels per meter, 0 only an aspect ratio (ignored).
/// <para>ISO 32000-2 §8.9.5 and §7.7.3.3 (the image XObject and the page it is sized for).</para>
/// </remarks>
internal static class ImageDensity
{
    /// <summary>The density of a JPEG file's JFIF segment, in pixels per inch, or zeros.</summary>
    public static ImportedPlacement Jpeg(ReadOnlySpan<byte> jpeg)
    {
        int at = 2;
        while (at + 4 <= jpeg.Length && jpeg[at] == 0xFF)
        {
            byte marker = jpeg[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                at += 2;
                continue;
            }

            // The JFIF segment comes first; any frame or scan header ends the search.
            if (marker is 0xDA or (>= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC))
            {
                break;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 2)..]);
            if (length < 2 || at + 2 + length > jpeg.Length)
            {
                break;
            }

            ReadOnlySpan<byte> segment = jpeg.Slice(at + 4, length - 2);
            if (marker == 0xE0 && segment.Length >= 12 && segment.StartsWith("JFIF\0"u8))
            {
                int units = segment[7];
                double x = BinaryPrimitives.ReadUInt16BigEndian(segment[8..]);
                double y = BinaryPrimitives.ReadUInt16BigEndian(segment[10..]);
                double scale = units switch
                {
                    1 => 1,
                    2 => 2.54,
                    _ => 0,
                };
                return scale > 0 && x > 0 && y > 0 ? new ImportedPlacement(x * scale, y * scale, 1) : new ImportedPlacement(0, 0, 1);
            }

            at += 2 + length;
        }

        return new ImportedPlacement(0, 0, 1);
    }

    /// <summary>The density of a PNG file's <c>pHYs</c> chunk, in pixels per inch, or zeros.</summary>
    public static ImportedPlacement Png(ReadOnlySpan<byte> png)
    {
        int at = 8;
        while (at + 12 <= png.Length)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(png[at..]);
            ReadOnlySpan<byte> type = png.Slice(at + 4, 4);
            if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8) || at + 12 + length > png.Length)
            {
                break;
            }

            if (type.SequenceEqual("pHYs"u8) && length == 9)
            {
                double x = BinaryPrimitives.ReadUInt32BigEndian(png[(at + 8)..]);
                double y = BinaryPrimitives.ReadUInt32BigEndian(png[(at + 12)..]);
                return png[at + 16] == 1 && x > 0 && y > 0 ? new ImportedPlacement(x * 0.0254, y * 0.0254, 1) : new ImportedPlacement(0, 0, 1);
            }

            at += 12 + (int)length;
        }

        return new ImportedPlacement(0, 0, 1);
    }
}
