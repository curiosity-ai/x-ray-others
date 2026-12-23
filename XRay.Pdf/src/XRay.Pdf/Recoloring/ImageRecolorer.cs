using System.Buffers;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;

namespace XRay.Pdf.Recoloring;

/// <summary>
/// Converts the decoded samples of an image to 8-bit samples of the target device space, row by row. The row buffers are kept
/// between images, so a warm recolorer allocates nothing per pixel, row or image.
/// </summary>
/// <remarks>
/// ISO 32000-2 §8.9.3 (sample layout), §8.9.5.2 (the Decode mapping) and §8.6.6.3 (an Indexed sample is an index). Rows of 8-bit
/// samples with the default Decode convert through the converter's 8-bit path, as rendering converts them; other depths and Decode
/// arrays are mapped to component values first and converted as numbers. A pixel of at most <see cref="MaxLookupBits"/> bits has
/// few values, so those are converted once per image into a table that every pixel reads, with the same results: a 1-bit scan of
/// 5100 × 6600 pixels converts two colors, not 33 million.
/// </remarks>
internal sealed class ImageRecolorer : IDisposable
{
    private ushort[] _raw = [];
    private float[] _values = [];
    private float[] _converted = [];
    private byte[] _rgb = [];
    private byte[] _lookup = [];
    private byte[] _bytes = [];

    /// <summary>The most bits a pixel (all its components) may have for its colors to be converted through a table: 256 colors.</summary>
    internal const int MaxLookupBits = 8;

    /// <summary>Converts every row of <paramref name="decoded"/> into <paramref name="output"/>.</summary>
    /// <param name="decoded">The samples.</param>
    /// <param name="map">The image's Decode mapping for them (<see cref="PdfImage.CreateDecodeMap"/>).</param>
    /// <param name="defaultDecode">Whether the mapping is the space's default one, so 8-bit samples go through the 8-bit path.</param>
    /// <param name="converter">The converter of the samples' space, whose <see cref="PdfColorConverter.InputCount"/> is the samples' component count.</param>
    /// <param name="target">The target.</param>
    /// <param name="output">Width × height × <see cref="ColorTarget.Components"/> bytes.</param>
    public void Recolor(DecodedImage decoded, ImageDecodeMap map, bool defaultDecode, PdfColorConverter converter, ColorTarget target, Span<byte> output)
    {
        ImageGeometry geometry = decoded.Geometry;
        int width = geometry.Width;
        int components = geometry.Components;
        int count = width * components;
        int outputs = target.Components;
        int rowOutput = width * outputs;
        bool bytes = defaultDecode && decoded.StorageBits == 8 && !decoded.SamplesInverted;
        if (bytes)
        {
            Ensure(ref _rgb, width * 3);
        }
        else
        {
            int pixelBits = components * decoded.StorageBits;
            if (pixelBits <= MaxLookupBits && (long)width * geometry.Height >= 1 << pixelBits)
            {
                RecolorThroughLookup(decoded, map, converter, target, output, pixelBits);
                return;
            }

            Ensure(ref _raw, count);
            Ensure(ref _values, count);
            Ensure(ref _converted, width * Math.Max(target.ConverterComponents, converter.OutputCount));
        }

        for (int y = 0; y < geometry.Height; y++)
        {
            ReadOnlySpan<byte> row = decoded.GetRow(y);
            Span<byte> destination = output.Slice(y * rowOutput, rowOutput);
            if (bytes)
            {
                target.Convert(converter, row[..count], destination, width, _rgb);
                continue;
            }

            Span<ushort> raw = _raw.AsSpan(0, count);
            ImageRows.Unpack(row, decoded.StorageBits, count, raw);
            Span<float> values = _values.AsSpan(0, count);
            map.Map(raw, values);
            Span<float> converted = _converted;
            target.Convert(converter, values, converted, width);
            for (int i = 0; i < rowOutput; i++)
            {
                destination[i] = (byte)Math.Clamp((int)MathF.Round(converted[i] * 255f), 0, 255);
            }
        }
    }

    /// <summary>Gives back the row buffers.</summary>
    public void Dispose()
    {
        Return(ref _raw);
        Return(ref _values);
        Return(ref _converted);
        Return(ref _rgb);
        Return(ref _lookup);
        Return(ref _bytes);
    }

    /// <summary>
    /// Converts each of the 2^<paramref name="pixelBits"/> pixel values once, as the rows would (Decode mapping, conversion,
    /// rounding), then fills every row from that table.
    /// </summary>
    private void RecolorThroughLookup(DecodedImage decoded, ImageDecodeMap map, PdfColorConverter converter, ColorTarget target, Span<byte> output, int pixelBits)
    {
        ImageGeometry geometry = decoded.Geometry;
        int width = geometry.Width;
        int components = geometry.Components;
        int storageBits = decoded.StorageBits;
        int count = width * components;
        int outputs = target.Components;
        int entries = 1 << pixelBits;
        int mask = (1 << storageBits) - 1;
        Ensure(ref _raw, Math.Max(count, entries * components));
        Ensure(ref _values, entries * components);
        Ensure(ref _converted, entries * Math.Max(target.ConverterComponents, converter.OutputCount));
        Ensure(ref _lookup, entries * outputs);

        // The value of a pixel is its components' raw values, the first in the highest bits, as they are stored (§8.9.3).
        Span<ushort> raw = _raw.AsSpan(0, entries * components);
        for (int value = 0; value < entries; value++)
        {
            for (int c = 0; c < components; c++)
            {
                raw[(value * components) + c] = (ushort)((value >> (storageBits * (components - 1 - c))) & mask);
            }
        }

        Span<float> values = _values.AsSpan(0, entries * components);
        map.Map(raw, values);
        Span<float> converted = _converted;
        target.Convert(converter, values, converted, entries);
        Span<byte> lookup = _lookup.AsSpan(0, entries * outputs);
        for (int i = 0; i < lookup.Length; i++)
        {
            lookup[i] = (byte)Math.Clamp((int)MathF.Round(converted[i] * 255f), 0, 255);
        }

        int rowOutput = width * outputs;
        if (8 % pixelBits == 0)
        {
            FillFromBytes(decoded, lookup, pixelBits, outputs, output);
            return;
        }

        for (int y = 0; y < geometry.Height; y++)
        {
            Span<ushort> row = _raw.AsSpan(0, count);
            ImageRows.Unpack(decoded.GetRow(y), storageBits, count, row);
            Span<byte> destination = output.Slice(y * rowOutput, rowOutput);
            for (int i = 0, d = 0; i < count;)
            {
                int value = 0;
                for (int c = 0; c < components; c++, i++)
                {
                    value = (value << storageBits) | row[i];
                }

                for (int o = value * outputs, end = o + outputs; o < end; o++, d++)
                {
                    destination[d] = lookup[o];
                }
            }
        }
    }

    /// <summary>
    /// Fills the rows when whole pixels fill a byte (1, 2, 4 or 8 bits): each of the 256 byte values is expanded once into the
    /// colors of its pixels, the first in the highest bits (§8.9.3), and each byte of a row copies its expansion.
    /// </summary>
    private void FillFromBytes(DecodedImage decoded, ReadOnlySpan<byte> lookup, int pixelBits, int outputs, Span<byte> output)
    {
        int width = decoded.Geometry.Width;
        int perByte = 8 / pixelBits;
        int chunk = perByte * outputs;
        int pixelMask = (1 << pixelBits) - 1;
        Ensure(ref _bytes, 256 * chunk);
        Span<byte> expansion = _bytes.AsSpan(0, 256 * chunk);
        for (int value = 0; value < 256; value++)
        {
            for (int j = 0; j < perByte; j++)
            {
                int pixel = (value >> (8 - (pixelBits * (j + 1)))) & pixelMask;
                lookup.Slice(pixel * outputs, outputs).CopyTo(expansion.Slice((value * chunk) + (j * outputs), outputs));
            }
        }

        int whole = width / perByte;
        int rest = (width % perByte) * outputs;
        int rowOutput = width * outputs;
        for (int y = 0; y < decoded.Geometry.Height; y++)
        {
            ReadOnlySpan<byte> row = decoded.GetRow(y);
            Span<byte> destination = output.Slice(y * rowOutput, rowOutput);
            for (int b = 0; b < whole; b++)
            {
                expansion.Slice(row[b] * chunk, chunk).CopyTo(destination.Slice(b * chunk, chunk));
            }

            if (rest > 0)
            {
                expansion.Slice(row[whole] * chunk, rest).CopyTo(destination[(whole * chunk)..]);
            }
        }
    }

    private static void Ensure<T>(ref T[] buffer, int length)
    {
        if (buffer.Length >= length)
        {
            return;
        }

        if (buffer.Length > 0)
        {
            ArrayPool<T>.Shared.Return(buffer);
        }

        buffer = ArrayPool<T>.Shared.Rent(Math.Max(length, 1));
    }

    private static void Return<T>(ref T[] buffer)
    {
        if (buffer.Length > 0)
        {
            ArrayPool<T>.Shared.Return(buffer);
        }

        buffer = [];
    }
}
