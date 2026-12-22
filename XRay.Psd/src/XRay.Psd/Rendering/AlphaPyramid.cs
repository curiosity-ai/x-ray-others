namespace XRay.Psd.Rendering;

/// <summary>
/// Answers "the largest alpha within r pixels of this one" without visiting the whole disc. Each
/// level holds the maximum of 2x2 cells of the level below; a search skips every cell that lies
/// outside the disc or cannot beat the best alpha found, and takes a cell inside the disc whole. Only
/// cells on the disc's rim are opened, so a query costs at most a multiple of r, not r squared.
/// </summary>
internal sealed class AlphaPyramid
{
    private readonly List<(float[] Max, int Width, int Height)> _levels = [];

    public AlphaPyramid(float[] matte, int width, int height)
    {
        _levels.Add((matte, width, height));
        while (width > 1 || height > 1)
        {
            var (below, belowWidth, belowHeight) = _levels[^1];
            width = (width + 1) / 2;
            height = (height + 1) / 2;
            var level = new float[width * height];
            var levelWidth = width;
            Parallelism.For(height, belowWidth * 2L, (first, last) =>
            {
                for (var y = first; y < last; y++)
                {
                    for (var sy = y * 2; sy < Math.Min(belowHeight, (y * 2) + 2); sy++)
                    {
                        for (var sx = 0; sx < belowWidth; sx++)
                        {
                            ref var cell = ref level[(y * levelWidth) + (sx >> 1)];
                            cell = MathF.Max(cell, below[(sy * belowWidth) + sx]);
                        }
                    }
                }
            });

            _levels.Add((level, width, height));
        }
    }

    /// <summary>The largest alpha at a distance of at most <paramref name="radius"/>. Adds the cells looked at to <paramref name="visited"/>.</summary>
    public float MaxWithin(int x, int y, int radius, ref long visited)
    {
        var best = 0f;
        Search(_levels.Count - 1, 0, 0, x, y, (long)radius * radius, ref best, ref visited);
        return best;
    }

    // Recursion depth is the number of levels, at most 32.
    private void Search(int level, int cellX, int cellY, int x, int y, long radiusSquared, ref float best, ref long visited)
    {
        var (max, width, height) = _levels[level];
        if (cellX >= width || cellY >= height)
        {
            return;
        }

        visited++;
        var value = max[(cellY * width) + cellX];
        if (value <= best)
        {
            return;
        }

        // The cell's pixels, cut to the matte.
        var left = (long)cellX << level;
        var top = (long)cellY << level;
        var right = Math.Min(left + (1L << level), _levels[0].Width) - 1;
        var bottom = Math.Min(top + (1L << level), _levels[0].Height) - 1;
        var nearX = Math.Max(0, Math.Max(left - x, x - right));
        var nearY = Math.Max(0, Math.Max(top - y, y - bottom));
        if ((nearX * nearX) + (nearY * nearY) > radiusSquared)
        {
            return;
        }

        var farX = Math.Max(Math.Abs(left - x), Math.Abs(right - x));
        var farY = Math.Max(Math.Abs(top - y), Math.Abs(bottom - y));
        if (level == 0 || (farX * farX) + (farY * farY) <= radiusSquared)
        {
            best = value;
            return;
        }

        // The child on the pixel's side first: it reaches furthest into the disc.
        var firstX = x >= (((cellX * 2L) + 1) << (level - 1)) ? 1 : 0;
        var firstY = y >= (((cellY * 2L) + 1) << (level - 1)) ? 1 : 0;
        for (var i = 0; i < 4; i++)
        {
            Search(level - 1, (cellX * 2) + (firstX ^ (i & 1)), (cellY * 2) + (firstY ^ (i >> 1)), x, y, radiusSquared, ref best, ref visited);
        }
    }
}
