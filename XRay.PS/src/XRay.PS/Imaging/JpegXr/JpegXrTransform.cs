// The inverse transforms of JPEG XR and the filters across the edges of blocks: ITU-T T.832, 9.9. Ported
// from jxrlib 1.2, image/decode/strInvTransform.c and image/sys/strTransform.c, whose licence is next to
// this file.

using System.Runtime.CompilerServices;
using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

/// <summary>Turns the coefficients of a plane into samples, in place. Every row of macroblocks passes
/// twice through a transform and a filter: first over the DC of its blocks, then over all samples. The
/// filters reach into the row above, so that row is finished one row later.</summary>
/// <remarks>The samples of a block are kept in the order the transform leaves them, not by row:
/// <code>
///  0  1  5  4
///  2  3  7  6
/// 10 11 15 14
///  8  9 13 12
/// </code></remarks>
internal sealed class JpegXrTransform(JpegXrPlane plane, JpegXrHeader header)
{
    private readonly bool _scaled = plane.Header.Scaled;
    private readonly bool _oldFilters = header.OldFilters;
    private readonly bool[] _hardColumns = Edges(header.TileColumns, header.HardTiles);
    private readonly bool[] _hardRows = Edges(header.TileRows, header.HardTiles);
    private readonly int _columns = header.MacroblockColumns;
    private readonly int _rows = header.MacroblockRows;

    // Whether nothing passes over the edge in front of each macroblock: at the edges of the picture and,
    // in a file with hard tiles, of every tile.
    private static bool[] Edges(int[] tiles, bool hard)
    {
        var edges = new bool[tiles[^1] + 1];
        edges[0] = edges[^1] = true;
        if (hard)
        {
            foreach (int start in tiles)
                edges[start] = true;
        }
        return edges;
    }

    /// <summary>The first pass over a row whose coefficients have just been read, and the second over the
    /// row before it, which is then finished but for its last two lines.</summary>
    public void Advance(int row)
    {
        bool last = row == _rows - 1;
        for (int channel = 0; channel < plane.Header.Channels; channel++)
        {
            var current = plane.Row(row, channel);
            TransformDc(current, channel);
            if (header.Overlap == 2)
            {
                FilterDc(row, channel);
                if (last)
                    FilterDc(row + 1, channel);
            }
            if (row > 0)
                Finish(row - 1, channel);
            if (last)
                Finish(row, channel);
        }
    }

    // ---- the first pass ----------------------------------------------------------------------

    private void TransformDc(int[] samples, int channel)
    {
        int stride = plane.Stride(channel);
        for (int column = 0; column < _columns; column++)
        {
            var p = samples.AsSpan(column * stride, stride);
            if (stride == 256)
            {
                TransformDcBlock(p);
                if (_scaled && channel > 0)
                {
                    for (int i = 0; i < 256; i += 16)
                        p[i] *= 2;
                }
            }
            else if (stride == 64)
            {
                Hadamard(ref p[0], ref p[32], ref p[16], ref p[48], 0);
                DoubleChroma(p);
            }
            else
            {
                p[0] -= (p[32] + 1) >> 1;
                p[32] += p[0];
                Hadamard(ref p[0], ref p[64], ref p[16], ref p[80], 0);
                Hadamard(ref p[32], ref p[96], ref p[48], ref p[112], 0);
                DoubleChroma(p);
            }
        }
    }

    private void DoubleChroma(Span<int> p)
    {
        if (!_scaled)
            return;
        for (int i = 0; i < p.Length; i += 16)
            p[i] *= 2;
    }

    private static void TransformDcBlock(Span<int> p)
    {
        Odd(ref p[32], ref p[48], ref p[96], ref p[112]);
        Odd(ref p[128], ref p[192], ref p[144], ref p[208]);
        OddOdd(ref p[160], ref p[224], ref p[176], ref p[240]);
        Hadamard(ref p[0], ref p[64], ref p[16], ref p[80], 1);
        Hadamard(ref p[0], ref p[192], ref p[48], ref p[240], 0);
        Hadamard(ref p[64], ref p[128], ref p[112], ref p[176], 0);
        Hadamard(ref p[16], ref p[208], ref p[32], ref p[224], 0);
        Hadamard(ref p[80], ref p[144], ref p[96], ref p[160], 0);
    }

    /// <summary>Filters the DC of the blocks around the upper edge of a macroblock row.</summary>
    private void FilterDc(int row, int channel)
    {
        int stride = plane.Stride(channel);
        int[]? above = row > 0 ? plane.Row(row - 1, channel) : null;
        int[]? below = row < _rows ? plane.Row(row, channel) : null;
        bool hard = _hardRows[row];
        if (stride != 256)
        {
            FilterChromaDc(above, below, stride, hard);
            return;
        }
        if (hard)
        {
            if (above is not null)
                FilterDcEdge(above, 32);
            if (below is not null)
                FilterDcEdge(below, 0);
            return;
        }
        for (int column = 0; column <= _columns; column++)
        {
            int at = column * 256;
            if (_hardColumns[column])
            {
                for (int block = at; block < at + 128 && column < _columns; block += 64)
                    Edge(ref above![block + 32], ref above[block + 48], ref below![block], ref below[block + 16]);
                for (int block = at - 128; block < at && column > 0; block += 64)
                    Edge(ref above![block + 32], ref above[block + 48], ref below![block], ref below[block + 16]);
            }
            else
            {
                FilterDcCorner(above!, below!, at);
            }
        }
    }

    // Two lines of DC along an edge that nothing passes, from the given offset on.
    private void FilterDcEdge(int[] p, int line)
    {
        for (int column = 0; column <= _columns; column++)
        {
            int at = column * 256 + line;
            if (!_hardColumns[column])
            {
                Edge(ref p[at - 128], ref p[at - 64], ref p[at], ref p[at + 64]);
                Edge(ref p[at - 112], ref p[at - 48], ref p[at + 16], ref p[at + 80]);
            }
            else if (!_oldFilters)
            {
                if (column < _columns)
                    EdgeNew(ref p[at], ref p[at + 64], ref p[at + 16], ref p[at + 80]);
                if (column > 0)
                    EdgeNew(ref p[at - 128], ref p[at - 64], ref p[at - 112], ref p[at - 48]);
            }
        }
    }

    private void FilterDcCorner(int[] above, int[] below, int at)
    {
        var a = above.AsSpan(at - 128, 256);
        var b = below.AsSpan(at - 128, 256);
        // By line and column: a00 is the upper left one of the sixteen.
        ref int p00 = ref a[32], p01 = ref a[96], p02 = ref a[160], p03 = ref a[224];
        ref int p10 = ref a[48], p11 = ref a[112], p12 = ref a[176], p13 = ref a[240];
        ref int p20 = ref b[0], p21 = ref b[64], p22 = ref b[128], p23 = ref b[192];
        ref int p30 = ref b[16], p31 = ref b[80], p32 = ref b[144], p33 = ref b[208];
        Hadamard(ref p00, ref p03, ref p30, ref p33, 0);
        Hadamard(ref p01, ref p02, ref p31, ref p32, 0);
        Hadamard(ref p10, ref p13, ref p20, ref p23, 0);
        Hadamard(ref p11, ref p12, ref p21, ref p22, 0);
        OddOddPost(ref p22, ref p23, ref p32, ref p33);
        Rotate(ref p12, ref p02);
        Rotate(ref p13, ref p03);
        Rotate(ref p21, ref p20);
        Rotate(ref p31, ref p30);
        Scale(ref p00, ref p33, _oldFilters);
        Scale(ref p01, ref p32, _oldFilters);
        Scale(ref p10, ref p23, _oldFilters);
        Scale(ref p11, ref p22, _oldFilters);
        Combine(ref p00, ref p30, ref p03, ref p33);
        Combine(ref p01, ref p31, ref p02, ref p32);
        Combine(ref p10, ref p20, ref p13, ref p23);
        Combine(ref p11, ref p21, ref p12, ref p22);
    }

    // The chroma of a subsampled plane has two DC across a macroblock, and two or four down.
    private void FilterChromaDc(int[]? above, int[]? below, int stride, bool hard)
    {
        int next = stride / 2;
        int bottom = next - 16;
        if (hard)
        {
            if (above is not null)
                FilterChromaDcEdge(above, stride, bottom);
            if (below is not null)
                FilterChromaDcEdge(below, stride, 0);
        }
        for (int column = 0; column <= _columns; column++)
        {
            int at = column * stride;
            if (_hardColumns[column])
            {
                // The first DC of the macroblock behind the edge, and the last of the one in front of it.
                for (int block = Math.Max(0, at - next); block <= at && block < _columns * stride; block += next)
                {
                    if (!hard)
                        Edge2(ref above![block + bottom], ref below![block]);
                    if (stride == 128 && below is not null)
                        Edge2(ref below[block + 16], ref below[block + 32]);
                }
            }
            else
            {
                if (!hard)
                    Corner2(ref above![at - 16], ref above[at + bottom], ref below![at - next], ref below[at]);
                if (stride == 128 && below is not null)
                    Corner2(ref below[at - next + 16], ref below[at + 16], ref below[at - next + 32], ref below[at + 32]);
            }
        }
    }

    // One line of chroma DC along an edge that nothing passes. The newer filters take the corners of a
    // tile relative to their neighbour; that takes two macroblocks, which T.832 asks for here.
    private void FilterChromaDcEdge(int[] p, int stride, int line)
    {
        int next = stride / 2;
        int start = 0;
        for (int end = 1; end <= _columns; end++)
        {
            if (!_hardColumns[end])
                continue;
            int left = start * stride + line, right = (end - 1) * stride + next + line;
            bool relative = !_oldFilters && end - start > 1;
            if (relative)
            {
                p[left] -= p[left + next];
                p[right] -= p[right - next];
            }
            for (int column = start + 1; column < end; column++)
                Edge2(ref p[column * stride - next + line], ref p[column * stride + line]);
            if (relative)
            {
                p[left] += p[left + next];
                p[right] += p[right - next];
            }
            start = end;
        }
    }

    // ---- the second pass ---------------------------------------------------------------------

    private void Finish(int row, int channel)
    {
        var samples = plane.Row(row, channel);
        int stride = plane.Stride(channel);
        int length = _columns * stride;
        for (int block = 0; block < length; block += 16)
            TransformBlock(samples.AsSpan(block, 16));
        if (header.Overlap == 0)
            return;
        int lines = stride == 64 ? 2 : 4;
        for (int line = 0; line < lines; line++)
        {
            if (line > 0)
                FilterBlocks(samples, (line - 1) * 16, samples, line * 16, row * lines + line, channel);
            else if (_hardRows[row])
                FilterBlockEdge(samples, 0, channel, 0);
            else
                FilterBlocks(plane.Row(row - 1, channel), (lines - 1) * 16, samples, 0, row * lines, channel);
        }
        if (_hardRows[row + 1])
            FilterBlockEdge(samples, (lines - 1) * 16, channel, 10);
    }

    /// <summary>The filter around the corners where four blocks meet, between two lines of blocks, the
    /// lower of which is the given one of the picture.</summary>
    private void FilterBlocks(int[] above, int up, int[] below, int down, int line, int channel)
    {
        int stride = plane.Stride(channel);
        int next = stride == 256 ? 64 : stride / 2;
        int across = stride / next;
        int count = _columns * across;
        int[]? steps = null;
        bool atEnd = false;
        bool noHighpass = plane.Header.Bands < 2;
        if (_oldFilters && !noHighpass)
        {
            // The step of the macroblock that finished last among those around.
            int lines = stride == 64 ? 2 : 4;
            int from = (line - 1 + (stride == 256 ? 3 : 2)) / lines;
            atEnd = from >= _rows;
            steps = plane.HighpassSteps(Math.Min(from, _rows - 1));
        }
        for (int block = 0; block <= count; block++)
        {
            int at = block * next;
            if (block % across == 0 && _hardColumns[block / across])
            {
                if (block < count)
                {
                    int a = at + up, b = at + down;
                    Edge(ref above[a + 10], ref above[a + 8], ref below[b], ref below[b + 2]);
                    Edge(ref above[a + 11], ref above[a + 9], ref below[b + 1], ref below[b + 3]);
                }
                if (block > 0)
                {
                    int a = at - next + up, b = at - next + down;
                    Edge(ref above[a + 14], ref above[a + 12], ref below[b + 4], ref below[b + 6]);
                    Edge(ref above[a + 15], ref above[a + 13], ref below[b + 5], ref below[b + 7]);
                }
                continue;
            }
            var upperLeft = above.AsSpan(at - next + up + 12, 4);
            var upperRight = above.AsSpan(at + up + 8, 4);
            var lowerLeft = below.AsSpan(at - next + down + 4, 4);
            var lowerRight = below.AsSpan(at + down, 4);
            FilterCorner(upperLeft, upperRight, lowerLeft, lowerRight, _oldFilters);
            if (_oldFilters)
            {
                int step = 255;
                if (steps is not null)
                {
                    int column = atEnd ? _columns - 1 : Math.Min((block - 1 + (across == 4 ? 3 : 2)) / across, _columns - 1);
                    int channels = plane.Header.Channels;
                    step = steps[column * channels + (stride == 256 ? channel : channel - 1)];
                }
                RestoreDc(upperLeft, upperRight, lowerLeft, lowerRight, step, noHighpass);
            }
        }
    }

    /// <summary>The filter along an edge that nothing passes, over the two lines of samples next to it: the
    /// upper ones of a block, where the first sample is 0, or the lower ones, where it is 10.</summary>
    private void FilterBlockEdge(int[] p, int offset, int channel, int first)
    {
        int stride = plane.Stride(channel);
        int next = stride == 256 ? 64 : stride / 2;
        int across = stride / next;
        int count = _columns * across;
        // The samples of the two lines, from left to right.
        var (u0, u1, u2, u3, l0, l1, l2, l3) = first == 0 ? (0, 1, 5, 4, 2, 3, 7, 6) : (10, 11, 15, 14, 8, 9, 13, 12);
        for (int block = 0; block <= count; block++)
        {
            int right = block * next + offset, left = right - next;
            if (block % across != 0 || !_hardColumns[block / across])
            {
                Edge(ref p[left + u2], ref p[left + u3], ref p[right + u0], ref p[right + u1]);
                Edge(ref p[left + l2], ref p[left + l3], ref p[right + l0], ref p[right + l1]);
            }
            else if (!_oldFilters)
            {
                if (block < count)
                    EdgeNew(ref p[right + u0], ref p[right + u1], ref p[right + l0], ref p[right + l1]);
                if (block > 0)
                    EdgeNew(ref p[left + u2], ref p[left + u3], ref p[left + l2], ref p[left + l3]);
            }
        }
    }

    // ---- the operators -----------------------------------------------------------------------

    private static void TransformBlock(Span<int> p)
    {
        Hadamard(ref p[0], ref p[1], ref p[2], ref p[3], 1);
        Odd(ref p[5], ref p[4], ref p[7], ref p[6]);
        Odd(ref p[10], ref p[8], ref p[11], ref p[9]);
        OddOdd(ref p[15], ref p[14], ref p[13], ref p[12]);
        for (int i = 0; i < 4; i++)
            Hadamard(ref p[i], ref p[i + 4], ref p[i + 8], ref p[i + 12], 0);
    }

    private static void FilterCorner(Span<int> upperLeft, Span<int> upperRight, Span<int> lowerLeft, Span<int> lowerRight, bool old)
    {
        for (int i = 0; i < 4; i++)
            Hadamard(ref upperLeft[i], ref upperRight[i], ref lowerLeft[i], ref lowerRight[i], 0);
        OddOddPost(ref lowerRight[0], ref lowerRight[1], ref lowerRight[2], ref lowerRight[3]);
        Rotate(ref lowerLeft[2], ref lowerLeft[3]);
        Rotate(ref lowerLeft[0], ref lowerLeft[1]);
        Rotate(ref upperRight[1], ref upperRight[3]);
        Rotate(ref upperRight[0], ref upperRight[2]);
        for (int i = 0; i < 4; i++)
        {
            Scale(ref upperLeft[i], ref lowerRight[i], old);
            Combine(ref upperLeft[i], ref upperRight[i], ref lowerLeft[i], ref lowerRight[i]);
        }
    }

    // What the first codec version did about the DC that leaks through its filter.
    private static void RestoreDc(Span<int> upperLeft, Span<int> upperRight, Span<int> lowerLeft, Span<int> lowerRight, int step, bool noHighpass)
    {
        for (int i = 0; i < 4; i++)
        {
            ref int a = ref upperLeft[i], b = ref upperRight[i], c = ref lowerLeft[i], d = ref lowerRight[i];
            int leak = ((a + c + b + d) >> 1) * 595 + 65536 >> 17;
            if (!noHighpass && (step <= 20 || leak >= step || leak <= -step))
                continue;
            int other = (a - c - b + d) >> 1;
            leak = leak > 0 ? Math.Clamp(other, 0, leak) : Math.Clamp(other, leak, 0);
            leak >>= 1;
            a -= leak;
            d -= leak;
            b += leak;
            c += leak;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Hadamard(ref int pa, ref int pb, ref int pc, ref int pd, int round)
    {
        int a = pa + pd, b = pb - pc, half = (a - b + round) >> 1;
        int c = half - pd, d = half - pc;
        pa = a - d;
        pb = b + c;
        pc = c;
        pd = d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Odd(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        b += d;
        a -= c;
        d -= b >> 1;
        c += (a + 1) >> 1;
        a -= (b * 3 + 4) >> 3;
        b += (a * 3 + 4) >> 3;
        c -= (d * 3 + 4) >> 3;
        d += (c * 3 + 4) >> 3;
        c -= (b + 1) >> 1;
        d = ((a + 1) >> 1) - d;
        pa = a - d;
        pb = b + c;
        pc = c;
        pd = d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OddOdd(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        d += a;
        c -= b;
        int t1 = d >> 1, t2 = c >> 1;
        a -= t1;
        b += t2;
        a -= (b * 3 + 3) >> 3;
        b += (a * 3 + 3) >> 2;
        a -= (b * 3 + 4) >> 3;
        b -= t2;
        a += t1;
        pc = -(c + b);
        pd = d - a;
        pa = a;
        pb = -b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OddOddPost(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        d += a;
        c -= b;
        int t1 = d >> 1, t2 = c >> 1;
        a -= t1;
        b += t2;
        a -= (b * 3 + 6) >> 3;
        b += (a * 3 + 2) >> 2;
        a -= (b * 3 + 4) >> 3;
        b -= t2;
        a += t1;
        pc = c + b;
        pd = d - a;
        pa = a;
        pb = b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Rotate(ref int a, ref int b)
    {
        a -= (b + 1) >> 1;
        b += (a + 1) >> 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Scale(ref int pa, ref int pd, bool old)
    {
        int a = pa + pd;
        int d = (a >> 1) - pd;
        a += d * 3 >> 3;
        d += a * 3 >> 4;
        pd = old ? d : d + (a >> 7) - (a >> 10);
        pa = a;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Combine(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        b -= c;
        a += (d * 3 + 4) >> 3;
        d -= b >> 1;
        c = ((a - b) >> 1) - c;
        pc = d;
        pd = c;
        pa = a - c;
        pb = b + d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Edge(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        if (_oldFilters)
            EdgeOld(ref pa, ref pb, ref pc, ref pd);
        else
            EdgeNew(ref pa, ref pb, ref pc, ref pd);
    }

    private static void EdgeOld(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        Rotate(ref c, ref d);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d - ((d * 3 + 16) >> 5);
        b -= c - ((c * 3 + 16) >> 5);
        d += (a * 3 + 8) >> 4;
        c += (b * 3 + 8) >> 4;
        a += (d * 3 + 16) >> 5;
        b += (c * 3 + 16) >> 5;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    private static void EdgeNew(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        ScaleEdge(ref a, ref d);
        ScaleEdge(ref b, ref c);
        Rotate(ref c, ref d);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        (pa, pb, pc, pd) = (a - d, b - c, c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ScaleEdge(ref int pa, ref int pd)
    {
        int a = pa + pd;
        int d = (a >> 1) - pd;
        a += d * 3 >> 3;
        d += a * 3 >> 4;
        d += a >> 7;
        d -= a >> 10;
        a += (d * 3 + 4) >> 3;
        d -= a >> 1;
        pa = a + d;
        pd = -d;
    }

    private void Edge2(ref int a, ref int b)
    {
        if (_oldFilters)
        {
            b += (a + 4) >> 3;
            a += (b + 2) >> 2;
            b += (a + 4) >> 3;
            return;
        }
        Turn(ref a, ref b);
    }

    private void Corner2(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        int a = pa, b = pb, c = pc, d = pd;
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        if (_oldFilters)
        {
            b += (a + 2) >> 2;
            a += (b + 1) >> 1;
            b += (a + 2) >> 2;
        }
        else
        {
            Turn(ref a, ref b);
        }
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        (pa, pb, pc, pd) = (a - d, b - c, c, d);
    }

    private static void Turn(ref int a, ref int b)
    {
        b += (a + 2) >> 2;
        a += (b + 1) >> 1;
        a += b >> 5;
        a += b >> 9;
        a += b >> 13;
        b += (a + 2) >> 2;
    }
}
