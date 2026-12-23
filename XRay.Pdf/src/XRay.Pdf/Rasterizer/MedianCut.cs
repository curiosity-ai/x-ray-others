using System.Buffers;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Heckbert's median-cut color quantizer over a histogram of 5 bits per channel (cell <c>r &lt;&lt; 10 | g &lt;&lt; 5 | b</c>).
/// </summary>
/// <remarks>
/// P. Heckbert, "Color image quantization for frame buffer display", SIGGRAPH 1982: boxes of occupied cells are split at the
/// population median of their longest side, the box with the largest population times longest side first, until the palette is
/// full or every box is a single cell. A box's color is the mean of the pixels counted in it. Pooled work arrays only.
/// </remarks>
internal static class MedianCut
{
    private const int Cells = 1 << 15;

    /// <summary>Builds a palette of at most <paramref name="maxColors"/> colors and the cell-to-index map.</summary>
    /// <param name="counts">Pixels per cell.</param>
    /// <param name="sums">Per cell, the sums of the pixels' red, green and blue.</param>
    /// <param name="maxColors">The most colors, 1 to 256.</param>
    /// <param name="map">Receives each occupied cell's palette index.</param>
    /// <param name="palette">Receives the colors, 3 bytes each (red, green, blue).</param>
    /// <returns>The number of colors.</returns>
    public static int Quantize(int[] counts, long[] sums, int maxColors, short[] map, byte[] palette)
    {
        int[] cells = ArrayPool<int>.Shared.Rent(Cells);
        int[] keys = ArrayPool<int>.Shared.Rent(Cells);
        int[] boxes = ArrayPool<int>.Shared.Rent(256 * 2);
        try
        {
            int occupied = 0;
            for (int cell = 0; cell < Cells; cell++)
            {
                if (counts[cell] > 0)
                {
                    cells[occupied++] = cell;
                }
            }

            if (occupied == 0)
            {
                return 0;
            }

            // Each box is a range [start, end) of cells.
            int count = 1;
            boxes[0] = 0;
            boxes[1] = occupied;
            while (count < maxColors)
            {
                int best = -1;
                long bestScore = 0;
                int bestAxis = 0;
                for (int box = 0; box < count; box++)
                {
                    int start = boxes[box * 2];
                    int end = boxes[(box * 2) + 1];
                    if (end - start < 2)
                    {
                        continue;
                    }

                    (int axis, int side) = LongestSide(cells, start, end);
                    long population = 0;
                    for (int i = start; i < end; i++)
                    {
                        population += counts[cells[i]];
                    }

                    long score = population * (side + 1);
                    if (score > bestScore)
                    {
                        best = box;
                        bestScore = score;
                        bestAxis = axis;
                    }
                }

                if (best < 0)
                {
                    break;
                }

                int from = boxes[best * 2];
                int to = boxes[(best * 2) + 1];
                int shift = 10 - (bestAxis * 5);
                for (int i = from; i < to; i++)
                {
                    keys[i] = (cells[i] >> shift) & 31;
                }

                Array.Sort(keys, cells, from, to - from);
                long total = 0;
                for (int i = from; i < to; i++)
                {
                    total += counts[cells[i]];
                }

                long half = 0;
                int split = from + 1;
                for (int i = from; i < to - 1; i++)
                {
                    half += counts[cells[i]];
                    split = i + 1;
                    if (half * 2 >= total)
                    {
                        break;
                    }
                }

                boxes[(best * 2) + 1] = split;
                boxes[count * 2] = split;
                boxes[(count * 2) + 1] = to;
                count++;
            }

            for (int box = 0; box < count; box++)
            {
                long pixels = 0;
                long r = 0;
                long g = 0;
                long b = 0;
                for (int i = boxes[box * 2]; i < boxes[(box * 2) + 1]; i++)
                {
                    int cell = cells[i];
                    pixels += counts[cell];
                    r += sums[cell * 3];
                    g += sums[(cell * 3) + 1];
                    b += sums[(cell * 3) + 2];
                    map[cell] = (short)box;
                }

                palette[box * 3] = (byte)((r + (pixels / 2)) / pixels);
                palette[(box * 3) + 1] = (byte)((g + (pixels / 2)) / pixels);
                palette[(box * 3) + 2] = (byte)((b + (pixels / 2)) / pixels);
            }

            return count;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(cells);
            ArrayPool<int>.Shared.Return(keys);
            ArrayPool<int>.Shared.Return(boxes);
        }
    }

    /// <summary>The axis (0 red, 1 green, 2 blue) along which the cells of a box spread most, and that spread.</summary>
    private static (int Axis, int Side) LongestSide(int[] cells, int start, int end)
    {
        int minR = 31, minG = 31, minB = 31, maxR = 0, maxG = 0, maxB = 0;
        for (int i = start; i < end; i++)
        {
            int cell = cells[i];
            int r = cell >> 10;
            int g = (cell >> 5) & 31;
            int b = cell & 31;
            minR = Math.Min(minR, r);
            maxR = Math.Max(maxR, r);
            minG = Math.Min(minG, g);
            maxG = Math.Max(maxG, g);
            minB = Math.Min(minB, b);
            maxB = Math.Max(maxB, b);
        }

        int sideR = maxR - minR;
        int sideG = maxG - minG;
        int sideB = maxB - minB;
        return sideG >= sideR && sideG >= sideB ? (1, sideG) : sideR >= sideB ? (0, sideR) : (2, sideB);
    }
}
