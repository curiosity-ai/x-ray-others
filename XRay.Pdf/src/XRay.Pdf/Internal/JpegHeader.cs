using System.Buffers.Binary;

namespace XRay.Pdf.Internal;

/// <summary>What a PDF has to say about a JPEG file it carries as it is.</summary>
internal readonly record struct JpegHeader(int Width, int Height, int Components, bool AdobeMarker, int Orientation)
{
    public static JpegHeader Read(ReadOnlySpan<byte> data)
    {
        bool adobe = false;
        int orientation = 1;
        for (int at = 2; at + 4 <= data.Length;)
        {
            if (data[at] != 0xFF) { at++; continue; }
            int marker = data[at + 1];
            if (marker == 0xFF) { at++; continue; }
            if (marker is 0 or 1 or (>= 0xD0 and <= 0xD8)) { at += 2; continue; }
            if (marker is 0xD9 or 0xDA) break;

            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            if (length < 2 || at + 2 + length > data.Length) break;
            var segment = data.Slice(at + 4, length - 2);

            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (marker is not (0xC0 or 0xC1 or 0xC2)) throw new PdfWriterException("Lossless and arithmetic-coded JPEG images cannot be put into a PDF.");
                if (segment.Length < 6 || segment[0] != 8) throw new PdfWriterException("Only JPEG images with 8 bits per component can be put into a PDF.");
                int height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]), width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]), components = segment[5];
                if (width == 0 || height == 0 || components is not (1 or 3 or 4)) break;
                return new JpegHeader(width, height, components, adobe, orientation);
            }

            if (marker == 0xEE && segment.StartsWith("Adobe"u8)) adobe = true;
            if (marker == 0xE1 && segment.StartsWith("Exif\0\0"u8)) orientation = ReadOrientation(segment[6..]);
            at += 2 + length;
        }

        throw new PdfWriterException("The JPEG image is damaged.");
    }

    /// <summary>The orientation (1 to 8) an Exif block states, 1 when it states none.</summary>
    public static int ReadOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 14) return 1;
        bool little = tiff[0] == 'I';
        int U16(ReadOnlySpan<byte> d) => little ? BinaryPrimitives.ReadUInt16LittleEndian(d) : BinaryPrimitives.ReadUInt16BigEndian(d);
        uint U32(ReadOnlySpan<byte> d) => little ? BinaryPrimitives.ReadUInt32LittleEndian(d) : BinaryPrimitives.ReadUInt32BigEndian(d);

        uint directory = U32(tiff[4..]);
        if (directory > tiff.Length - 2) return 1;
        int entries = U16(tiff[(int)directory..]);
        for (int i = 0; i < entries; i++)
        {
            int at = (int)directory + 2 + i * 12;
            if (at + 12 > tiff.Length) break;
            if (U16(tiff[at..]) == 0x0112) return U16(tiff[(at + 8)..]) is >= 1 and <= 8 and var value ? value : 1;
        }

        return 1;
    }
}
