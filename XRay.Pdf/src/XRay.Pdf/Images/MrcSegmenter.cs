using System.Buffers;

namespace XRay.Pdf.Images;

/// <summary>
/// Splits an 8-bit Gray or RGB scan into mixed raster content layers: a bitonal text mask at the scan's resolution, and
/// a background and a foreground color layer at a lower one. The mask selects where the foreground is painted over the background.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.9.6.3 (an explicit mask need not have its image's resolution) and §8.9.5.3. The steps:
/// </para>
/// <list type="number">
/// <item><description>
/// Text is what is darker than a Sauvola threshold, <c>m × (1 + k × (s / R − 1))</c> with <c>k</c> 0.34 and <c>R</c> 128, from the
/// mean <c>m</c> and standard deviation <c>s</c> of the luma of each tile, interpolated bilinearly between tile centers so no tile
/// edge shows.
/// </description></item>
/// <item><description>
/// The text pixels are joined into 8-connected components by union-find over each row's runs. A component smaller than the
/// speckle area is noise; one whose bounding box spans more than a third of the scan both ways is a picture region, not text. Both
/// stay in the background.
/// </description></item>
/// <item><description>
/// The foreground is each component's mean color, averaged over each cell of the color layers' grid; cells without text take the
/// mean text color, which keeps the JPEG smooth where the mask hides it.
/// </description></item>
/// <item><description>
/// The background is the mean of each cell's pixels that are neither text nor next to text (so anti-aliased edges do not leave a
/// halo); a cell with none takes the mean of its filled neighbors, repeatedly, then the mean background color.
/// </description></item>
/// </list>
/// <para>
/// A codec-grade hot path: every buffer is rented once per call from <see cref="ArrayPool{T}.Shared"/> and returned, and nothing is
/// allocated per row or pixel (<c>MrcSegmentBenchmarks</c>; <c>XRay.Pdf.Tests.Images.MrcAllocationTests</c>). Stateless; safe on
/// any number of threads at once.
/// </para>
/// </remarks>
internal static class MrcSegmenter
{
    private const float SauvolaK = 0.34f;
    private const float SauvolaR = 128f;
    private const int FillPasses = 16;

    /// <summary>Returns the bytes of one mask row: one bit per pixel, MSB first, padded to a byte.</summary>
    /// <param name="width">The pixels per row.</param>
    /// <returns>⌈width / 8⌉.</returns>
    public static int MaskStride(int width) => (width + 7) >> 3;

    /// <summary>Segments a scan into its text mask and its two color layers.</summary>
    /// <param name="samples">The scan: <paramref name="height"/> rows of <paramref name="width"/> × <paramref name="components"/> bytes, top row first.</param>
    /// <param name="width">The scan's pixels per row, which the mask has too.</param>
    /// <param name="height">The scan's rows, which the mask has too.</param>
    /// <param name="components">1 (Gray) or 3 (RGB).</param>
    /// <param name="tile">The side of the threshold tiles, in pixels; about a fifth of an inch.</param>
    /// <param name="minArea">The fewest pixels a component keeps to count as text.</param>
    /// <param name="layerWidth">The color layers' pixels per row, 1 to <paramref name="width"/>.</param>
    /// <param name="layerHeight">The color layers' rows, 1 to <paramref name="height"/>.</param>
    /// <param name="mask">
    /// The mask: <see cref="MaskStride"/>(width) × height bytes, a 0 bit for text and a 1 bit elsewhere, so an image mask with the
    /// default <c>Decode</c> paints the text (§8.9.6.2), and a Group 4 coder (0 is black) sees long white runs.
    /// </param>
    /// <param name="background">The background layer: layerWidth × layerHeight × components bytes.</param>
    /// <param name="foreground">The foreground layer: layerWidth × layerHeight × components bytes.</param>
    /// <returns>The number of text pixels in the mask; 0 when the scan has no text, and then the layers are not written.</returns>
    /// <exception cref="ArgumentException">A size or a buffer does not fit the others.</exception>
    public static long Segment(
        ReadOnlySpan<byte> samples,
        int width,
        int height,
        int components,
        int tile,
        int minArea,
        int layerWidth,
        int layerHeight,
        Span<byte> mask,
        Span<byte> background,
        Span<byte> foreground)
    {
        if (width < 1 || height < 1 || components is not (1 or 3) || tile < 1 || minArea < 1
            || layerWidth < 1 || layerHeight < 1 || layerWidth > width || layerHeight > height)
        {
            throw new ArgumentException("The sizes do not describe a scan and its layers.");
        }

        int stride = width * components;
        int maskStride = MaskStride(width);
        int cells = layerWidth * layerHeight;
        if (samples.Length < (long)stride * height || mask.Length < (long)maskStride * height
            || background.Length < (long)cells * components || foreground.Length < (long)cells * components)
        {
            throw new ArgumentException("A buffer is shorter than its rows.");
        }

        int tilesX = ((width - 1) / tile) + 1;
        int tilesY = ((height - 1) / tile) + 1;
        float[] thresholds = ArrayPool<float>.Shared.Rent(tilesX * tilesY);
        float[] rowThresholds = ArrayPool<float>.Shared.Rent(tilesX);
        float[] columnWeight = ArrayPool<float>.Shared.Rent(width);
        int[] column = ArrayPool<int>.Shared.Rent(width);
        int[] cellX = ArrayPool<int>.Shared.Rent(width);
        int[] rowStart = ArrayPool<int>.Shared.Rent(height + 1);
        long[] cellSums = ArrayPool<long>.Shared.Rent(Math.Max(tilesX * tilesY * 2, cells * components));
        int[] cellCounts = ArrayPool<int>.Shared.Rent(cells);
        byte[] cellState = ArrayPool<byte>.Shared.Rent(cells);
        var runs = new Runs(Math.Max(1024, height * 4));
        try
        {
            TileThresholds(samples, width, height, components, tile, tilesX, tilesY, cellSums, thresholds);
            Interpolation(width, tile, tilesX, column, columnWeight);
            FindRuns(samples, width, height, components, tile, tilesX, tilesY, thresholds, rowThresholds, column, columnWeight, rowStart, ref runs);
            runs.Measure(samples, width, height, components, rowStart, minArea);

            long textPixels = WriteMask(mask, maskStride, height, rowStart, runs);
            if (textPixels == 0)
            {
                return 0;
            }

            for (int x = 0; x < width; x++)
            {
                cellX[x] = (int)((long)x * layerWidth / width);
            }

            Foreground(foreground, width, height, components, layerWidth, layerHeight, cellX, rowStart, runs, cellSums, cellCounts, textPixels);
            Background(samples, mask, background, width, height, components, layerWidth, layerHeight, cellX, cellSums, cellCounts, cellState);
            return textPixels;
        }
        finally
        {
            runs.Dispose();
            ArrayPool<float>.Shared.Return(thresholds);
            ArrayPool<float>.Shared.Return(rowThresholds);
            ArrayPool<float>.Shared.Return(columnWeight);
            ArrayPool<int>.Shared.Return(column);
            ArrayPool<int>.Shared.Return(cellX);
            ArrayPool<int>.Shared.Return(rowStart);
            ArrayPool<long>.Shared.Return(cellSums);
            ArrayPool<int>.Shared.Return(cellCounts);
            ArrayPool<byte>.Shared.Return(cellState);
        }
    }

    /// <summary>The luma of pixel <paramref name="x"/> of a row: the sample itself for Gray, BT.601 weights in 8.8 fixed point for RGB.</summary>
    private static int Luma(ReadOnlySpan<byte> row, int x, int components)
    {
        if (components == 1)
        {
            return row[x];
        }

        int i = x * 3;
        return ((77 * row[i]) + (150 * row[i + 1]) + (29 * row[i + 2]) + 128) >> 8;
    }

    /// <summary>Each tile's Sauvola threshold from the sum and the sum of squares of its luma.</summary>
    private static void TileThresholds(ReadOnlySpan<byte> samples, int width, int height, int components, int tile, int tilesX, int tilesY, long[] sums, float[] thresholds)
    {
        int stride = width * components;
        Array.Clear(sums, 0, tilesX * tilesY * 2);
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = samples.Slice(y * stride, stride);
            int at = y / tile * tilesX * 2;
            for (int tx = 0; tx < tilesX; tx++)
            {
                int end = Math.Min(width, (tx + 1) * tile);
                long sum = 0;
                long squares = 0;
                for (int x = tx * tile; x < end; x++)
                {
                    int luma = Luma(row, x, components);
                    sum += luma;
                    squares += luma * luma;
                }

                sums[at + (tx * 2)] += sum;
                sums[at + (tx * 2) + 1] += squares;
            }
        }

        for (int ty = 0; ty < tilesY; ty++)
        {
            int rows = Math.Min(height, (ty + 1) * tile) - (ty * tile);
            for (int tx = 0; tx < tilesX; tx++)
            {
                int count = rows * (Math.Min(width, (tx + 1) * tile) - (tx * tile));
                int at = ((ty * tilesX) + tx) * 2;
                double mean = (double)sums[at] / count;
                double deviation = Math.Sqrt(Math.Max(0, ((double)sums[at + 1] / count) - (mean * mean)));
                thresholds[(ty * tilesX) + tx] = (float)(mean * (1 + (SauvolaK * ((deviation / SauvolaR) - 1))));
            }
        }
    }

    /// <summary>For each column, the tile whose center is at or left of it and the weight of the next tile's threshold.</summary>
    private static void Interpolation(int width, int tile, int tilesX, int[] column, float[] weight)
    {
        for (int x = 0; x < width; x++)
        {
            float position = ((x + 0.5f) / tile) - 0.5f;
            if (position <= 0)
            {
                column[x] = 0;
                weight[x] = 0;
            }
            else if (position >= tilesX - 1)
            {
                column[x] = tilesX - 1;
                weight[x] = 0;
            }
            else
            {
                column[x] = (int)position;
                weight[x] = position - column[x];
            }
        }
    }

    /// <summary>Thresholds each row into runs of text pixels and joins each run to the runs of the row above it touches.</summary>
    private static void FindRuns(
        ReadOnlySpan<byte> samples,
        int width,
        int height,
        int components,
        int tile,
        int tilesX,
        int tilesY,
        float[] thresholds,
        float[] rowThresholds,
        int[] column,
        float[] columnWeight,
        int[] rowStart,
        ref Runs runs)
    {
        int stride = width * components;
        int count = 0;
        for (int y = 0; y < height; y++)
        {
            rowStart[y] = count;
            float position = ((y + 0.5f) / tile) - 0.5f;
            int ty0 = position <= 0 ? 0 : Math.Min((int)position, tilesY - 1);
            int ty1 = Math.Min(ty0 + 1, tilesY - 1);
            float wy = position <= 0 || ty0 == tilesY - 1 ? 0 : position - ty0;
            for (int tx = 0; tx < tilesX; tx++)
            {
                rowThresholds[tx] = (thresholds[(ty0 * tilesX) + tx] * (1 - wy)) + (thresholds[(ty1 * tilesX) + tx] * wy);
            }

            ReadOnlySpan<byte> row = samples.Slice(y * stride, stride);
            int above = y == 0 ? 0 : rowStart[y - 1];
            int aboveEnd = y == 0 ? 0 : rowStart[y];
            int x = 0;
            while (x < width)
            {
                if (!IsText(row, x, components, rowThresholds, column, columnWeight, tilesX))
                {
                    x++;
                    continue;
                }

                int start = x;
                do
                {
                    x++;
                }
                while (x < width && IsText(row, x, components, rowThresholds, column, columnWeight, tilesX));

                runs.Add(count, start, x - 1);

                // 8-connected: a run of the row above touches this one when it reaches from start − 1 to x (the pixel after the end).
                while (above < aboveEnd && runs.End[above] < start - 1)
                {
                    above++;
                }

                for (int other = above; other < aboveEnd && runs.Start[other] <= x; other++)
                {
                    runs.Union(count, other);
                }

                count++;
            }
        }

        rowStart[height] = count;
    }

    private static bool IsText(ReadOnlySpan<byte> row, int x, int components, float[] rowThresholds, int[] column, float[] columnWeight, int tilesX)
    {
        int left = column[x];
        int right = Math.Min(left + 1, tilesX - 1);
        float weight = columnWeight[x];
        float threshold = (rowThresholds[left] * (1 - weight)) + (rowThresholds[right] * weight);
        return Luma(row, x, components) < threshold;
    }

    /// <summary>Clears the mask bit of every pixel of every kept run; returns the number of text pixels.</summary>
    private static long WriteMask(Span<byte> mask, int maskStride, int height, int[] rowStart, Runs runs)
    {
        mask[..(maskStride * height)].Fill(0xFF);
        long pixels = 0;
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = mask.Slice(y * maskStride, maskStride);
            for (int i = rowStart[y]; i < rowStart[y + 1]; i++)
            {
                if (runs.Area[runs.Parent[i]] > 0)
                {
                    ClearBits(row, runs.Start[i], runs.End[i]);
                    pixels += runs.End[i] - runs.Start[i] + 1;
                }
            }
        }

        return pixels;
    }

    /// <summary>Clears bits <paramref name="first"/> to <paramref name="last"/> (inclusive, MSB first) of a mask row.</summary>
    private static void ClearBits(Span<byte> row, int first, int last)
    {
        int firstByte = first >> 3;
        int lastByte = last >> 3;
        byte head = (byte)(0xFF >> (first & 7));
        byte tail = (byte)(0xFF << (7 - (last & 7)));
        if (firstByte == lastByte)
        {
            row[firstByte] &= (byte)~(head & tail);
            return;
        }

        row[firstByte] &= (byte)~head;
        row[(firstByte + 1)..lastByte].Clear();
        row[lastByte] &= (byte)~tail;
    }

    private static bool IsTextBit(ReadOnlySpan<byte> row, int x) => (row[x >> 3] & (0x80 >> (x & 7))) == 0;

    /// <summary>Paints each kept component's mean color into the cells it covers, averaged per cell.</summary>
    private static void Foreground(
        Span<byte> foreground,
        int width,
        int height,
        int components,
        int layerWidth,
        int layerHeight,
        int[] cellX,
        int[] rowStart,
        Runs runs,
        long[] sums,
        int[] counts,
        long textPixels)
    {
        int cells = layerWidth * layerHeight;
        Array.Clear(sums, 0, cells * components);
        Array.Clear(counts, 0, cells);
        Span<long> total = stackalloc long[3];
        for (int y = 0; y < height; y++)
        {
            int cellRow = (int)((long)y * layerHeight / height) * layerWidth;
            for (int i = rowStart[y]; i < rowStart[y + 1]; i++)
            {
                int root = runs.Parent[i];
                if (runs.Area[root] <= 0)
                {
                    continue;
                }

                int start = runs.Start[i];
                int end = runs.End[i];
                for (int k = 0; k < components; k++)
                {
                    total[k] += runs.Color[(root * 3) + k] * (end - start + 1);
                }

                for (int x = start; x <= end; x++)
                {
                    int cell = cellRow + cellX[x];
                    counts[cell]++;
                    for (int k = 0; k < components; k++)
                    {
                        sums[(cell * components) + k] += runs.Color[(root * 3) + k];
                    }
                }
            }
        }

        Span<byte> mean = stackalloc byte[3];
        for (int k = 0; k < components; k++)
        {
            mean[k] = (byte)((total[k] + (textPixels / 2)) / textPixels);
        }

        for (int cell = 0; cell < cells; cell++)
        {
            int count = counts[cell];
            for (int k = 0; k < components; k++)
            {
                foreground[(cell * components) + k] = count == 0 ? mean[k] : (byte)((sums[(cell * components) + k] + (count / 2)) / count);
            }
        }
    }

    /// <summary>Averages each cell's pixels that are neither text nor 4-adjacent to text, then fills the cells that had none.</summary>
    private static void Background(
        ReadOnlySpan<byte> samples,
        ReadOnlySpan<byte> mask,
        Span<byte> background,
        int width,
        int height,
        int components,
        int layerWidth,
        int layerHeight,
        int[] cellX,
        long[] sums,
        int[] counts,
        byte[] state)
    {
        int cells = layerWidth * layerHeight;
        int stride = width * components;
        int maskStride = MaskStride(width);
        Array.Clear(sums, 0, cells * components);
        Array.Clear(counts, 0, cells);
        Span<long> total = stackalloc long[3];
        long totalCount = 0;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = samples.Slice(y * stride, stride);
            ReadOnlySpan<byte> here = mask.Slice(y * maskStride, maskStride);
            ReadOnlySpan<byte> up = y == 0 ? here : mask.Slice((y - 1) * maskStride, maskStride);
            ReadOnlySpan<byte> down = y == height - 1 ? here : mask.Slice((y + 1) * maskStride, maskStride);
            int cellRow = (int)((long)y * layerHeight / height) * layerWidth;
            for (int x = 0; x < width; x++)
            {
                if (IsTextBit(here, x) || IsTextBit(up, x) || IsTextBit(down, x)
                    || (x > 0 && IsTextBit(here, x - 1)) || (x < width - 1 && IsTextBit(here, x + 1)))
                {
                    continue;
                }

                int cell = cellRow + cellX[x];
                counts[cell]++;
                totalCount++;
                for (int k = 0; k < components; k++)
                {
                    byte value = row[(x * components) + k];
                    sums[(cell * components) + k] += value;
                    total[k] += value;
                }
            }
        }

        int empty = 0;
        for (int cell = 0; cell < cells; cell++)
        {
            int count = counts[cell];
            state[cell] = count == 0 ? (byte)0 : (byte)1;
            if (count == 0)
            {
                empty++;
                continue;
            }

            for (int k = 0; k < components; k++)
            {
                background[(cell * components) + k] = (byte)((sums[(cell * components) + k] + (count / 2)) / count);
            }
        }

        // Cells covered by text: the mean of the filled 8-neighbors, a ring at a time, so the fill grows inward from the edges.
        Span<int> neighbor = stackalloc int[3];
        for (int pass = 0; pass < FillPasses && empty > 0; pass++)
        {
            for (int cy = 0; cy < layerHeight; cy++)
            {
                for (int cx = 0; cx < layerWidth; cx++)
                {
                    int cell = (cy * layerWidth) + cx;
                    if (state[cell] != 0)
                    {
                        continue;
                    }

                    neighbor.Clear();
                    int found = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < 0 || ny >= layerHeight)
                        {
                            continue;
                        }

                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx;
                            int other = (ny * layerWidth) + nx;
                            if (nx < 0 || nx >= layerWidth || state[other] != 1)
                            {
                                continue;
                            }

                            found++;
                            for (int k = 0; k < components; k++)
                            {
                                neighbor[k] += background[(other * components) + k];
                            }
                        }
                    }

                    if (found > 0)
                    {
                        for (int k = 0; k < components; k++)
                        {
                            background[(cell * components) + k] = (byte)((neighbor[k] + (found / 2)) / found);
                        }

                        state[cell] = 2;
                    }
                }
            }

            for (int cell = 0; cell < cells; cell++)
            {
                if (state[cell] == 2)
                {
                    state[cell] = 1;
                    empty--;
                }
            }
        }

        if (empty == 0)
        {
            return;
        }

        for (int cell = 0; cell < cells; cell++)
        {
            if (state[cell] != 0)
            {
                continue;
            }

            for (int k = 0; k < components; k++)
            {
                background[(cell * components) + k] = totalCount == 0 ? (byte)255 : (byte)((total[k] + (totalCount / 2)) / totalCount);
            }
        }
    }

    /// <summary>The runs of text pixels, row by row, with their union-find parents and, per component root, its area and mean color.</summary>
    private struct Runs : IDisposable
    {
        public int[] Start;
        public int[] End;
        public int[] Parent;

        /// <summary>Per root: the pixels of a component kept as text, or 0 for one left in the background.</summary>
        public int[] Area;

        /// <summary>Per root: the component's bounding box, left, right, top and bottom, four entries per run.</summary>
        public int[] Box;

        /// <summary>Per root: the component's mean color, three entries per run (Gray uses the first).</summary>
        public int[] Color;

        private int _capacity;
        private int _count;

        public Runs(int capacity)
        {
            _capacity = capacity;
            Start = ArrayPool<int>.Shared.Rent(capacity);
            End = ArrayPool<int>.Shared.Rent(capacity);
            Parent = ArrayPool<int>.Shared.Rent(capacity);
            Area = [];
            Box = [];
            Color = [];
        }

        public void Add(int index, int start, int end)
        {
            if (index == _capacity)
            {
                Grow();
            }

            Start[index] = start;
            End[index] = end;
            Parent[index] = index;
            _count = index + 1;
        }

        /// <summary>Joins two runs' components; the root is always the lower index, so a run's parent never follows it.</summary>
        public readonly void Union(int a, int b)
        {
            int rootA = Find(a);
            int rootB = Find(b);
            if (rootA < rootB)
            {
                Parent[rootB] = rootA;
            }
            else if (rootB < rootA)
            {
                Parent[rootA] = rootB;
            }
        }

        /// <summary>Points every run at its root, then measures each component and decides whether it is text.</summary>
        public void Measure(ReadOnlySpan<byte> samples, int width, int height, int components, int[] rowStart, int minArea)
        {
            int count = _count;
            Area = ArrayPool<int>.Shared.Rent(Math.Max(1, count));
            Box = ArrayPool<int>.Shared.Rent(Math.Max(1, count * 4));
            Color = ArrayPool<int>.Shared.Rent(Math.Max(1, count * 3));
            Span<long> color = stackalloc long[3];
            for (int i = 0; i < count; i++)
            {
                // Parents only point down, so the parent is already flat.
                Parent[i] = Parent[Parent[i]];
            }

            // Color totals per root, in longs (a large component's would overflow an int); a second sweep over the roots divides them.
            long[] totals = ArrayPool<long>.Shared.Rent(Math.Max(1, count * 3));
            try
            {
                int stride = width * components;
                for (int y = 0; y < height; y++)
                {
                    ReadOnlySpan<byte> row = samples.Slice(y * stride, stride);
                    for (int i = rowStart[y]; i < rowStart[y + 1]; i++)
                    {
                        int root = Parent[i];
                        int start = Start[i];
                        int end = End[i];
                        if (root == i)
                        {
                            Area[root] = 0;
                            Box[root * 4] = start;
                            Box[(root * 4) + 1] = end;
                            Box[(root * 4) + 2] = y;
                            totals[root * 3] = 0;
                            totals[(root * 3) + 1] = 0;
                            totals[(root * 3) + 2] = 0;
                        }

                        Area[root] += end - start + 1;
                        Box[root * 4] = Math.Min(Box[root * 4], start);
                        Box[(root * 4) + 1] = Math.Max(Box[(root * 4) + 1], end);
                        Box[(root * 4) + 3] = y;
                        color.Clear();
                        for (int x = start; x <= end; x++)
                        {
                            for (int k = 0; k < components; k++)
                            {
                                color[k] += row[(x * components) + k];
                            }
                        }

                        for (int k = 0; k < components; k++)
                        {
                            totals[(root * 3) + k] += color[k];
                        }
                    }
                }

                for (int i = 0; i < count; i++)
                {
                    if (Parent[i] != i)
                    {
                        continue;
                    }

                    int area = Area[i];
                    int boxWidth = Box[(i * 4) + 1] - Box[i * 4] + 1;
                    int boxHeight = Box[(i * 4) + 3] - Box[(i * 4) + 2] + 1;
                    bool picture = (long)boxWidth * 3 > width && (long)boxHeight * 3 > height;
                    for (int k = 0; k < components; k++)
                    {
                        Color[(i * 3) + k] = (int)((totals[(i * 3) + k] + (area / 2)) / area);
                    }

                    Area[i] = area < minArea || picture ? 0 : area;
                }
            }
            finally
            {
                ArrayPool<long>.Shared.Return(totals);
            }
        }

        public void Dispose()
        {
            ArrayPool<int>.Shared.Return(Start);
            ArrayPool<int>.Shared.Return(End);
            ArrayPool<int>.Shared.Return(Parent);
            if (Area.Length > 0)
            {
                ArrayPool<int>.Shared.Return(Area);
                ArrayPool<int>.Shared.Return(Box);
                ArrayPool<int>.Shared.Return(Color);
            }

            Start = End = Parent = Area = Box = Color = [];
        }

        private readonly int Find(int run)
        {
            while (Parent[run] != run)
            {
                Parent[run] = Parent[Parent[run]];
                run = Parent[run];
            }

            return run;
        }

        private void Grow()
        {
            int capacity = checked(_capacity * 2);
            Start = Regrow(Start, capacity, _capacity);
            End = Regrow(End, capacity, _capacity);
            Parent = Regrow(Parent, capacity, _capacity);
            _capacity = capacity;
        }

        private static int[] Regrow(int[] old, int capacity, int used)
        {
            int[] grown = ArrayPool<int>.Shared.Rent(capacity);
            Array.Copy(old, grown, used);
            ArrayPool<int>.Shared.Return(old);
            return grown;
        }
    }
}
