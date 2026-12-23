using XRay.Pdf.Annotations;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Redaction;

/// <summary>
/// Blanks the samples of an image that redaction areas cover in part: decodes the image (and its soft mask or explicit mask), sets
/// every sample whose square in the unit square meets an area to the fill, and encodes the result again, so the covered samples
/// leave the file and the others stay.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.9.3 (sample layout), §8.9.4 (image space: sample (i, j) covers [i/W, (i+1)/W] × [1 − (j+1)/H, 1 − j/H] of the unit
/// square), §8.9.5.1 and §8.9.5.2 (Table 87, the <c>Decode</c> array), §8.9.6.2 and §8.9.6.3 (stencil and explicit masks),
/// §11.6.5.2 (soft-mask images), §12.5.6.23 (Table 195).
/// </para>
/// <para>
/// The areas are given in the unit square, already mapped through the inverse of the image's CTM, so any image matrix (scaled,
/// rotated, skewed or flipped) is honored. Clipping does not shrink what is blanked: a sample under an area that a clip hides is
/// still in the file, so it is blanked too.
/// </para>
/// <para>
/// A covered color sample becomes the fill converted to the image's color space (white when there is no fill), mapped through the
/// image's <c>Decode</c> array; for an Indexed space, the nearest entry of the table. A covered sample of a soft mask becomes opaque
/// when there is a fill and transparent when there is none; of an explicit mask, painted or masked out the same way. A stencil
/// mask painted by itself has its covered samples masked out. A DCT image is encoded again with DCT, every other one with Flate (an
/// inline image with ASCII hexadecimal over it).
/// </para>
/// </remarks>
internal static class ImageBlanker
{
    private static readonly CosName[] DroppedEntries =
    [
        FilterNames.Filter, FilterNames.DecodeParms, FilterNames.F, new("FFilter"), new("FDecodeParms"), FilterNames.DL, KnownNames.Length,
        ImageNames.Alternates, ImageNames.SMask, ImageNames.SMaskInData, ImageNames.Metadata, new("OPI"),
    ];

    private static readonly CosName[] InlineEncodingEntries =
        [ImageNames.F, ImageNames.Filter, ImageNames.DP, ImageNames.DecodeParms, ImageNames.L, ImageNames.Length];

    private static readonly CosName[] InlineGeometryEntries = [ImageNames.W, ImageNames.Width, ImageNames.H, ImageNames.Height];

    private static readonly CosName[] InlineDepthEntries = [ImageNames.Bpc, ImageNames.BitsPerComponent];

    /// <summary>What a blanked image's samples stand for, which sets the value a covered sample takes.</summary>
    private enum Role
    {
        /// <summary>Color samples, or a stencil mask painted by itself.</summary>
        Base,

        /// <summary>The <c>SMask</c> of an image.</summary>
        SoftMask,

        /// <summary>The <c>Mask</c> image mask of an image.</summary>
        ExplicitMask,
    }

    /// <summary>
    /// Returns a new image XObject stream: <paramref name="image"/> with the samples under <paramref name="areas"/> blanked, and its
    /// soft mask or explicit mask blanked the same way as new streams; or <see langword="null"/>, with the reason, when it cannot be.
    /// </summary>
    /// <param name="document">The document the new streams are added to.</param>
    /// <param name="image">The image, an XObject.</param>
    /// <param name="areas">The areas in the image's unit square, each a convex quadrilateral.</param>
    /// <param name="fills">The fill of each area, <see langword="null"/> for none.</param>
    /// <param name="failure">Why the image could not be blanked.</param>
    public static CosStream? BlankXObject(PdfDocument document, PdfImage image, ReadOnlySpan<Quad> areas, PdfDeviceColor?[] fills, out string? failure)
    {
        if (!TryBlank(image, areas, Role.Base, fills, out Blanked blanked, out failure))
        {
            return null;
        }

        CosStream? mask = null;
        PdfImageMaskKind kind = image.IsImageMask ? PdfImageMaskKind.None : image.MaskKind;
        if (kind is PdfImageMaskKind.Soft or PdfImageMaskKind.Explicit)
        {
            if (image.Mask is not { } maskImage)
            {
                failure = "its mask cannot be read";
                return null;
            }

            if (!TryBlank(maskImage, areas, kind == PdfImageMaskKind.Soft ? Role.SoftMask : Role.ExplicitMask, fills, out Blanked blankedMask, out failure))
            {
                failure = "its mask cannot be blanked: " + failure;
                return null;
            }

            mask = Encode(document, maskImage.Dictionary, blankedMask, maskImage.IsImageMask);
        }

        CosStream stream = Encode(document, image.Dictionary, blanked, image.IsImageMask);
        if (mask is not null)
        {
            stream.Dictionary[kind == PdfImageMaskKind.Soft ? ImageNames.SMask : ImageNames.Mask] = document.AddObject(mask);
        }

        return stream;
    }

    /// <summary>
    /// Returns the content bytes of an inline image (<c>BI</c> … <c>EI</c>) that is <paramref name="image"/> with the samples under
    /// <paramref name="areas"/> blanked: its dictionary as written (abbreviations and named color spaces included), with the width,
    /// height and depth the samples were decoded at, and the data Flate-encoded, then ASCII hexadecimal; or <see langword="null"/>,
    /// with the reason, when it cannot be.
    /// </summary>
    /// <param name="document">The document whose encoders compress the data.</param>
    /// <param name="image">The inline image.</param>
    /// <param name="written">The inline dictionary as the content wrote it.</param>
    /// <param name="areas">The areas in the image's unit square.</param>
    /// <param name="fills">The fill of each area, <see langword="null"/> for none.</param>
    /// <param name="failure">Why the image could not be blanked.</param>
    /// <remarks>
    /// ISO 32000-2 §8.9.7, Tables 90 to 93; §7.4.2. The first filter is <c>AHx</c>, whose end-of-data marker <c>&gt;</c> is where a
    /// reader finds <c>EI</c>: binary Flate data has no marker a reader looks for, so it would have to search for an <c>EI</c> that
    /// content follows, and on damaged content that search can end elsewhere than the original image did.
    /// </remarks>
    public static byte[]? BlankInline(PdfDocument document, PdfImage image, CosDictionary written, ReadOnlySpan<Quad> areas, PdfDeviceColor?[] fills, out string? failure)
    {
        if (!TryBlank(image, areas, Role.Base, fills, out Blanked blanked, out failure))
        {
            return null;
        }

        bool mask = image.IsImageMask;
        var dictionary = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> pair in written)
        {
            if (Array.IndexOf(InlineEncodingEntries, pair.Key) < 0 && Array.IndexOf(InlineGeometryEntries, pair.Key) < 0
                && (mask || Array.IndexOf(InlineDepthEntries, pair.Key) < 0))
            {
                dictionary[pair.Key] = pair.Value;
            }
        }

        // The samples are written at the size and depth they were decoded at, which is the data's own when it disagrees with the
        // dictionary (a DCT image whose frame header gives another height): the dictionary as written would place every row
        // elsewhere in the unit square, so the blanked samples would no longer be under the areas.
        dictionary[ImageNames.W] = new CosInteger(blanked.Width);
        dictionary[ImageNames.H] = new CosInteger(blanked.Height);
        if (!mask)
        {
            dictionary[ImageNames.Bpc] = new CosInteger(blanked.BitsPerComponent);
            if (blanked.ColorSpace is { } space)
            {
                dictionary.Remove(ImageNames.ColorSpace);
                dictionary[ImageNames.CS] = space;
            }
        }

        if (blanked.ReplaceDecode is { } decode)
        {
            dictionary.Remove(ImageNames.Decode);
            dictionary[ImageNames.D] = Numbers(decode);
        }

        // The inline image is encoded through a stream of the full names, then written with the abbreviations of Table 93.
        var encoded = new CosStream(
            new CosDictionary { [FilterNames.Filter] = new CosArray { FilterNames.AsciiHexDecode, FilterNames.FlateDecode } },
            ReadOnlyMemory<byte>.Empty);
        document.EncodeStream(encoded, blanked.Samples);
        dictionary[ImageNames.F] = new CosArray { new CosName("AHx"), new CosName("Fl") };

        var writer = new Content.ContentWriter();
        writer.Operator("BI");
        foreach (KeyValuePair<CosName, CosObject> pair in dictionary)
        {
            writer.Name(pair.Key);
            CosWriter.Write(pair.Value, writer);
            writer.Write((byte)'\n');
        }

        writer.Operator("ID");
        writer.Write(encoded.EncodedData.Span);
        writer.Write((byte)'\n');
        writer.Operator("EI");
        return writer.ToArray();
    }

    private static CosArray Numbers(ReadOnlySpan<double> values)
    {
        var array = new CosArray();
        foreach (double value in values)
        {
            array.Add(Graphics.DrawingCache.Number(value));
        }

        return array;
    }

    /// <summary>Writes a new image stream: the original dictionary less its encoding, alternates, masks and metadata, with the blanked samples.</summary>
    private static CosStream Encode(PdfDocument document, CosDictionary original, in Blanked blanked, bool imageMask)
    {
        var dictionary = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> pair in original)
        {
            if (Array.IndexOf(DroppedEntries, pair.Key) < 0)
            {
                dictionary[pair.Key] = pair.Value;
            }
        }

        dictionary[ImageNames.Width] = new CosInteger(blanked.Width);
        dictionary[ImageNames.Height] = new CosInteger(blanked.Height);
        if (!imageMask)
        {
            dictionary[ImageNames.BitsPerComponent] = new CosInteger(blanked.BitsPerComponent);
            if (blanked.ColorSpace is { } space)
            {
                dictionary[ImageNames.ColorSpace] = space;
            }
        }

        if (blanked.ReplaceDecode is { } decode)
        {
            dictionary[ImageNames.Decode] = Numbers(decode);
        }

        dictionary[FilterNames.Filter] = blanked.Dct ? FilterNames.DctDecode : FilterNames.FlateDecode;
        var stream = new CosStream(dictionary, ReadOnlyMemory<byte>.Empty);
        document.EncodeStream(stream, blanked.Samples);
        return stream;
    }

    /// <summary>Decodes <paramref name="image"/> and blanks the samples under the areas.</summary>
    private static bool TryBlank(PdfImage image, ReadOnlySpan<Quad> areas, Role role, PdfDeviceColor?[] fills, out Blanked blanked, out string? failure)
    {
        blanked = default;
        CosName? last = LastFilter(image);
        bool jpx = last is not null && last.Equals(FilterNames.JpxDecode);
        bool mask = image.IsImageMask;
        PdfColorSpace? space = mask ? null : image.ColorSpace;
        CosObject? writtenSpace = null;
        if (!mask && space is null)
        {
            failure = "its color space is not known";
            return false;
        }

        if (jpx && !mask && !image.Dictionary.ContainsKey(ImageNames.ColorSpace))
        {
            // §7.4.9: the codestream supplies the space; written as a device space when it is one.
            writtenSpace = space!.Family switch
            {
                PdfColorSpaceFamily.DeviceGray => ImageNames.DeviceGray,
                PdfColorSpaceFamily.DeviceRgb => ImageNames.DeviceRgb,
                PdfColorSpaceFamily.DeviceCmyk => ImageNames.DeviceCmyk,
                _ => null,
            };
            if (writtenSpace is null)
            {
                failure = "its JPEG 2000 color space cannot be written as a device space";
                return false;
            }
        }

        using DecodedImage? decoded = image.Decode();
        if (decoded is null)
        {
            failure = "it cannot be decoded";
            return false;
        }

        ImageGeometry geometry = decoded.Geometry;
        int bits = geometry.BitsPerComponent;
        if (decoded.Reduction != 0 || decoded.Alpha is not null || decoded.StorageBits != bits || bits is not (1 or 2 or 4 or 8 or 16))
        {
            failure = "its samples cannot be stored at their own depth";
            return false;
        }

        int components = geometry.Components;
        if (!mask && components != space!.ComponentCount)
        {
            failure = "its samples do not match its color space";
            return false;
        }

        byte[] samples = decoded.Samples.ToArray();
        if (decoded.SamplesInverted)
        {
            if (bits != 1)
            {
                failure = "its codec delivered inverted samples";
                return false;
            }

            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = (byte)~samples[index];
            }
        }

        // §7.4.9: a JPEG 2000 image's Decode array is ignored (unless an image mask); once Flate-encoded it would apply, so the
        // array in effect is written explicitly.
        double[] decode = [.. image.DecodeArray];
        double[]? replaceDecode = jpx && !mask ? (space!.GetDefaultDecode(bits)) : null;
        if (replaceDecode is not null)
        {
            decode = replaceDecode;
        }

        if (decode.Length < 2 * components)
        {
            failure = "its Decode array cannot be read";
            return false;
        }

        long[] values = new long[areas.Length * components];
        for (int area = 0; area < areas.Length; area++)
        {
            RawFill(role, mask, space, decode, bits, fills[area], values.AsSpan(area * components, components));
        }

        Paint(samples, decoded.Stride, geometry.Width, geometry.Height, components, bits, areas, values);

        bool dct = last is not null && last.Equals(FilterNames.DctDecode) && bits == 8 && components is 1 or 3 or 4
            && space is not null && space.Family != PdfColorSpaceFamily.Indexed;
        blanked = new Blanked(samples, geometry.Width, geometry.Height, bits, dct, writtenSpace, replaceDecode);
        failure = null;
        return true;
    }

    /// <summary>The raw value of each component that a covered sample takes.</summary>
    private static void RawFill(Role role, bool mask, PdfColorSpace? space, double[] decode, int bits, PdfDeviceColor? fill, Span<long> raw)
    {
        long max = (1L << bits) - 1;
        bool painted = fill is { IsTransparent: false };
        if (mask)
        {
            // §8.9.6.2: with Decode [0 1] a 0 paints and a 1 masks out; [1 0] reverses them. A stencil painted by itself is masked out;
            // an explicit mask paints the base image's fill, or masks it out when there is none (§8.9.6.3).
            bool paint = role == Role.ExplicitMask && painted;
            bool reversed = decode[0] > decode[1];
            raw[0] = paint != reversed ? 0 : 1;
            return;
        }

        Span<double> target = stackalloc double[raw.Length];
        if (role == Role.SoftMask)
        {
            target[0] = painted ? 1 : 0;
        }
        else
        {
            Target(space!, painted ? fill! : null, target);
        }

        for (int index = 0; index < raw.Length; index++)
        {
            double low = decode[2 * index], high = decode[(2 * index) + 1];
            double unit = high == low ? 0 : (target[index] - low) / (high - low);
            raw[index] = Math.Clamp((long)Math.Round(Math.Clamp(unit, 0, 1) * max), 0, max);
        }
    }

    /// <summary>The fill as components of <paramref name="space"/> (an index for Indexed); white when <paramref name="fill"/> is <see langword="null"/>.</summary>
    private static void Target(PdfColorSpace space, PdfDeviceColor? fill, Span<double> target)
    {
        double r = 1, g = 1, b = 1;
        if (fill is not null)
        {
            IReadOnlyList<double> c = fill.Components;
            switch (c.Count)
            {
                case 1:
                    r = g = b = c[0];
                    break;
                case 3:
                    (r, g, b) = (c[0], c[1], c[2]);
                    break;
                case 4:
                    r = (1 - c[0]) * (1 - c[3]);
                    g = (1 - c[1]) * (1 - c[3]);
                    b = (1 - c[2]) * (1 - c[3]);
                    break;
            }
        }

        double gray = (0.3 * r) + (0.59 * g) + (0.11 * b);
        int count = space.ComponentCount;
        switch (space.Family)
        {
            case PdfColorSpaceFamily.Indexed:
                target[0] = NearestIndex((PdfIndexedColorSpace)space, r, g, b);
                return;
            case PdfColorSpaceFamily.Lab:
                target[0] = 100 * gray;
                target[1] = 0;
                target[2] = 0;
                return;
            case PdfColorSpaceFamily.Separation or PdfColorSpaceFamily.DeviceN:
                // Tints are amounts of colorant: none for a light fill, full for a dark one.
                target[..count].Fill(1 - gray);
                return;
        }

        Components(count, r, g, b, target);
        for (int index = 0; index < count; index++)
        {
            ComponentRange range = space.GetComponentRange(index);
            target[index] = range.Minimum + (target[index] * (range.Maximum - range.Minimum));
        }
    }

    /// <summary>An RGB color as one, three or four components in 0 to 1: gray, RGB or CMYK.</summary>
    private static void Components(int count, double r, double g, double b, Span<double> target)
    {
        switch (count)
        {
            case 1:
                target[0] = (0.3 * r) + (0.59 * g) + (0.11 * b);
                break;
            case 3:
                target[0] = r;
                target[1] = g;
                target[2] = b;
                break;
            case 4:
                double k = 1 - Math.Max(r, Math.Max(g, b));
                double scale = k >= 1 ? 0 : 1 / (1 - k);
                target[0] = (1 - r - k) * scale;
                target[1] = (1 - g - k) * scale;
                target[2] = (1 - b - k) * scale;
                target[3] = k;
                break;
            default:
                target[..count].Clear();
                break;
        }
    }

    /// <summary>The index of the table entry nearest the color, comparing in the base space's components; 0 when the base is not gray, RGB or CMYK.</summary>
    private static int NearestIndex(PdfIndexedColorSpace space, double r, double g, double b)
    {
        PdfColorSpace baseSpace = space.Base;
        int count = baseSpace.ComponentCount;
        if (count is not (1 or 3 or 4) || baseSpace.Family is PdfColorSpaceFamily.Lab or PdfColorSpaceFamily.Separation or PdfColorSpaceFamily.DeviceN)
        {
            return 0;
        }

        Span<double> wanted = stackalloc double[count];
        Components(count, r, g, b, wanted);
        ReadOnlySpan<byte> lookup = space.GetLookup().Span;
        int best = 0;
        double bestDistance = double.PositiveInfinity;
        for (int index = 0; index <= space.HighValue && ((index + 1) * count) <= lookup.Length; index++)
        {
            double distance = 0;
            for (int component = 0; component < count; component++)
            {
                double delta = (lookup[(index * count) + component] / 255.0) - wanted[component];
                distance += delta * delta;
            }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return best;
    }

    /// <summary>Sets every sample whose square meets an area to that area's raw values (<paramref name="values"/>, <paramref name="components"/> per area).</summary>
    private static void Paint(byte[] samples, int stride, int width, int height, int components, int bits, ReadOnlySpan<Quad> areas, ReadOnlySpan<long> values)
    {
        // A sample an area only touches along an edge is kept: the tolerance is a millionth of a sample.
        double ex = 1e-6 / width, ey = 1e-6 / height;
        for (int row = 0; row < height; row++)
        {
            double top = 1 - ((double)row / height) - ey;
            double bottom = 1 - ((double)(row + 1) / height) + ey;
            Span<byte> line = samples.AsSpan(row * stride, stride);
            for (int index = 0; index < areas.Length; index++)
            {
                if (!StripExtent(areas[index], bottom, top, out double left, out double right))
                {
                    continue;
                }

                ReadOnlySpan<long> value = values.Slice(index * components, components);

                int first = (int)Math.Max(0, Math.Floor((left + ex) * width));
                int last = (int)Math.Min(width - 1, Math.Ceiling((right - ex) * width) - 1);
                for (int column = first; column <= last; column++)
                {
                    for (int component = 0; component < components; component++)
                    {
                        Write(line, (column * components) + component, bits, value[component]);
                    }
                }
            }
        }
    }

    /// <summary>The horizontal extent of a convex quadrilateral within the strip from <paramref name="bottom"/> to <paramref name="top"/>.</summary>
    internal static bool StripExtent(in Quad area, double bottom, double top, out double left, out double right)
    {
        Span<PathPoint> points = [area.BottomLeft, area.BottomRight, area.TopRight, area.TopLeft];
        left = double.PositiveInfinity;
        right = double.NegativeInfinity;
        for (int index = 0; index < 4; index++)
        {
            PathPoint a = points[index], b = points[(index + 1) % 4];
            if (a.Y >= bottom && a.Y <= top)
            {
                left = Math.Min(left, a.X);
                right = Math.Max(right, a.X);
            }

            Cross(a, b, bottom, ref left, ref right);
            Cross(a, b, top, ref left, ref right);
        }

        return left <= right;
    }

    private static void Cross(PathPoint a, PathPoint b, double y, ref double left, ref double right)
    {
        if ((a.Y < y && b.Y > y) || (a.Y > y && b.Y < y))
        {
            double x = a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
            left = Math.Min(left, x);
            right = Math.Max(right, x);
        }
    }

    /// <summary>Writes component <paramref name="index"/> of a row packed at <paramref name="bits"/> bits, most significant bit first (§8.9.3).</summary>
    private static void Write(Span<byte> line, int index, int bits, long value)
    {
        switch (bits)
        {
            case 8:
                line[index] = (byte)value;
                return;
            case 16:
                line[2 * index] = (byte)(value >> 8);
                line[(2 * index) + 1] = (byte)value;
                return;
        }

        int bit = index * bits;
        int shift = 8 - bits - (bit % 8);
        int mask = ((1 << bits) - 1) << shift;
        ref byte target = ref line[bit / 8];
        target = (byte)((target & ~mask) | (((int)value << shift) & mask));
    }

    private static CosName? LastFilter(PdfImage image)
    {
        CosObject? filter = image.Document.Resolve(image.Dictionary.GetValueOrDefault(FilterNames.Filter)
            ?? image.Dictionary.GetValueOrDefault(ImageNames.F));
        return filter switch
        {
            CosName name => name,
            CosArray { Count: > 0 } array => image.Document.Resolve(array[array.Count - 1]) as CosName,
            _ => null,
        };
    }

    /// <summary>Blanked samples, and how to write them.</summary>
    private readonly record struct Blanked(byte[] Samples, int Width, int Height, int BitsPerComponent, bool Dct, CosObject? ColorSpace, double[]? ReplaceDecode);
}
