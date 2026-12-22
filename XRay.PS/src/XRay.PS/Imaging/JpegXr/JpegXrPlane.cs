// The coefficients of a JPEG XR image plane: ITU-T T.832, 8.7 (parsing) and 9.4 to 9.8 (prediction and
// dequantisation). Ported from jxrlib 1.2, image/decode/segdec.c, image/decode/strPredQuantDec.c and
// image/sys/strPredQuant.c, whose licence is next to this file.

using System.Numerics;
using System.Runtime.CompilerServices;

namespace XRay.PS.Imaging.JpegXr;

/// <summary>Decodes the macroblocks of a plane into rows of coefficients, three of which are kept because
/// the overlap filters reach over the edges. A macroblock is 16 blocks of 4x4 (or 8, or 4, for subsampled
/// chroma), column by column; <see cref="JpegXrTransform"/> has the order inside of a block.</summary>
internal sealed class JpegXrPlane
{
    // What a macroblock leaves for the ones to its right and below it.
    private struct Neighbour
    {
        public int Dc, QuantizerIndex, Pattern;
        public int A0, A1, A2, A3, A4, A5;
    }

    // Where the low-pass coefficients of a macroblock go.
    private static readonly int[] s_lowpassOrder = [0, 128, 64, 208, 32, 240, 48, 224, 16, 192, 80, 144, 112, 176, 96, 160];
    private static readonly int[] s_lowpassOrder420 = [0, 32, 16, 48];
    private static readonly int[] s_lowpassOrder422 = [0, 64, 16, 80, 32, 96, 48, 112];

    // The blocks of a macroblock in the order they are sent.
    private static readonly int[] s_blocks = [0, 64, 16, 80, 128, 192, 144, 208, 32, 96, 48, 112, 160, 224, 176, 240];
    private static readonly int[] s_blocks420 = [0, 32, 16, 48];
    private static readonly int[] s_blocks422 = [0, 64, 16, 80, 32, 96, 48, 112];

    private static readonly int[] s_runClass = [-1, -1, -1, -1, 2, 2, 2, 1, 1, 1, 1, 0, 0, 0, 0];
    private static readonly int[] s_runBase = [1, 2, 3, 5, 7, 1, 2, 3, 5, 7, 1, 2, 3, 4, 5];
    private static readonly int[] s_runBits = [0, 0, 1, 1, 3, 0, 0, 1, 1, 2, 0, 0, 0, 0, 1];
    private static readonly int[] s_levelBase = [2, 3, 4, 6, 10, 14];
    private static readonly int[] s_levelBits = [0, 0, 1, 2, 2, 2];
    private static readonly int[] s_patternPairs = [6, 9, 10, 12];
    private static readonly int[] s_patternBits = [0, 2, 1, 2, 2, 0];
    private static readonly int[] s_patternStart = [0, 4, 2, 8, 12, 1];
    private static readonly int[] s_patterns = [0, 15, 3, 12, 1, 2, 4, 8, 5, 6, 9, 10, 7, 11, 13, 14];
    private static readonly int[] s_pattern422Shift = [0, 1, 4, 5];

    public readonly JpegXrPlaneHeader Header;
    public readonly int Columns;
    private readonly JpegXrColor _color;
    private readonly int _channels;

    // The channels that are decoded as luma is; the chroma of a subsampled plane is not.
    private readonly int _fullChannels;
    private readonly JpegXrContext[] _contexts;
    private readonly int[][][] _rows;
    private readonly int[][] _highpassSteps;
    private readonly int[][] _dc;
    private readonly int[] _patterns;
    private readonly int[] _runs = new int[32];
    private readonly int[] _chroma = new int[16];
    private Neighbour[][] _above, _current;

    public JpegXrPlane(JpegXrPlaneHeader header, int columns, int tileColumns)
    {
        Header = header;
        Columns = columns;
        _color = header.Color;
        _channels = header.Channels;
        _fullChannels = header.Subsampled ? 1 : _channels;
        _contexts = new JpegXrContext[tileColumns];
        for (int i = 0; i < tileColumns; i++)
            _contexts[i] = new JpegXrContext(_color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422 or JpegXrColor.Yuv444);
        _rows = [.. Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, _channels).Select(c => new int[columns * Stride(c)]).ToArray())];
        _highpassSteps = [.. Enumerable.Range(0, 3).Select(_ => new int[columns * _channels])];
        _dc = [.. Enumerable.Range(0, _channels).Select(_ => new int[16])];
        _patterns = new int[Math.Max(3, _channels)];
        _above = [.. Enumerable.Range(0, _channels).Select(_ => new Neighbour[columns])];
        _current = [.. Enumerable.Range(0, _channels).Select(_ => new Neighbour[columns])];
    }

    /// <summary>The bytes the rows of a plane take, for the check before they are made.</summary>
    public static long RowBytes(JpegXrPlaneHeader header, int columns) => 3L * columns * 256 * header.Channels * sizeof(int);

    /// <summary>The coefficients of a macroblock in a row of the given channel.</summary>
    public int Stride(int channel) =>
        channel == 0 ? 256 : _color switch { JpegXrColor.Yuv420 => 64, JpegXrColor.Yuv422 => 128, _ => 256 };

    /// <summary>The coefficients, later the samples, of a macroblock row and channel.</summary>
    public int[] Row(int row, int channel) => _rows[row % 3][channel];

    /// <summary>The high-pass steps of each macroblock of a row, by channel; the filters of the first codec
    /// version look at them.</summary>
    public int[] HighpassSteps(int row) => _highpassSteps[row % 3];

    public JpegXrContext Context(int tileColumn) => _contexts[tileColumn];

    public void StartRow(int row)
    {
        foreach (var channel in _rows[row % 3])
            Array.Clear(channel);
        (_above, _current) = (_current, _above);
    }

    /// <summary>Reads what a tile says about its quantisers, band by band (8.6.1).</summary>
    public void ReadTileQuantizers(JpegXrContext context, JpegXrBitReader reader, int band)
    {
        var quantizers = context.Quantizers;
        if (band == 0)
        {
            quantizers = context.Quantizers = Header.Quantizers.Copy();
            quantizers.Dc ??= Header.ReadQuantizers(reader, false);
        }
        else if (band == 1 && quantizers.Lowpass is null)
        {
            if (reader.Bit())
            {
                quantizers.Lowpass = [quantizers.Dc!];
            }
            else
            {
                quantizers.Lowpass = ReadSets(reader, false);
                quantizers.LowpassBits = JpegXrPlaneHeader.IndexBits(quantizers.Lowpass.Length);
            }
        }
        else if (band == 2 && quantizers.Highpass is null)
        {
            if (reader.Bit())
            {
                quantizers.Highpass = quantizers.Lowpass;
            }
            else
            {
                quantizers.Highpass = ReadSets(reader, true);
                quantizers.HighpassBits = JpegXrPlaneHeader.IndexBits(quantizers.Highpass.Length);
            }
        }
    }

    private int[][] ReadSets(JpegXrBitReader reader, bool highpass)
    {
        var sets = new int[reader.Read(4) + 1][];
        for (int i = 0; i < sets.Length; i++)
            sets[i] = Header.ReadQuantizers(reader, highpass);
        return sets;
    }

    /// <summary>Decodes one macroblock from the streams of its bands, or from the only one of a file in
    /// spatial order. The flags say whether it lies in the first column, the first row and the last column
    /// of its tile; the offset is its column in the tile.</summary>
    public void DecodeMacroblock(int row, int column, JpegXrContext context, ReadOnlySpan<JpegXrBitReader> streams, int tileOffset, bool left, bool top, bool right)
    {
        bool resetTotals = (tileOffset & 15) == 0;
        bool adapt = resetTotals || right;
        bool spatial = streams.Length == 1;
        var quantizers = context.Quantizers;
        int bands = Header.Bands;
        int lowpassIndex = 0, highpassIndex = 0;
        var stream = streams[0];
        if (spatial)
        {
            if (bands > 0)
                lowpassIndex = ReadQuantizerIndex(stream, quantizers.LowpassBits);
            if (bands > 1)
                highpassIndex = ReadQuantizerIndex(stream, quantizers.HighpassBits);
        }
        foreach (var channel in _dc)
            Array.Clear(channel);
        DecodeDc(context, stream);
        if (bands == 0 && adapt)
            context.Adapt(2, 5);
        if (bands > 0)
        {
            stream = spatial ? stream : streams[1];
            if (!spatial)
                lowpassIndex = ReadQuantizerIndex(stream, quantizers.LowpassBits);
            if (lowpassIndex >= quantizers.Lowpass!.Length)
                throw JpegXrBitReader.Damaged("no such quantiser");
            if (resetTotals)
                context.LowpassScan.ResetTotals();
            DecodeLowpass(context, stream);
            if (adapt)
                context.Adapt(0, JpegXrContext.Highpass);
        }

        PredictLowpass(column, left, top, lowpassIndex);
        int orientation = PatternDirection();
        Dequantize(row, column, quantizers, lowpassIndex);

        if (bands > 1)
        {
            stream = spatial ? stream : streams[2];
            if (!spatial)
                highpassIndex = ReadQuantizerIndex(stream, quantizers.HighpassBits);
            if (quantizers.HighpassBits == 0 && quantizers.Highpass!.Length > 1)
                highpassIndex = lowpassIndex;
            if (highpassIndex >= quantizers.Highpass!.Length)
                throw JpegXrBitReader.Damaged("no such quantiser");
            if (resetTotals)
            {
                context.HorizontalScan.ResetTotals();
                context.VerticalScan.ResetTotals();
            }
            var steps = quantizers.Highpass[highpassIndex];
            var known = _highpassSteps[row % 3];
            steps.CopyTo(known, column * _channels);
            DecodePatterns(context, stream);
            PredictPatterns(context, column, left, top);
            DecodeHighpass(context, stream, bands > 2 ? spatial ? stream : streams[3] : null, row, column, steps, orientation);
            if (adapt)
            {
                context.BlockPattern.Adapt();
                context.PatternCount.Adapt();
                context.Adapt(JpegXrContext.Highpass, context.Codes.Length);
            }
            PredictHighpass(row, column, orientation);
        }
        Remember(column, lowpassIndex);
    }

    private static int ReadQuantizerIndex(JpegXrBitReader reader, int bits) =>
        bits == 0 || !reader.Bit() ? 0 : reader.Read(bits) + 1;

    // ---- DC ----------------------------------------------------------------------------------

    private void DecodeDc(JpegXrContext context, JpegXrBitReader reader)
    {
        var model = context.DcModel;
        int luma = 0, chroma = 0;
        if (_color is JpegXrColor.Gray or JpegXrColor.Cmyk or JpegXrColor.Channels)
        {
            for (int channel = 0; channel < _channels; channel++)
                _dc[channel][0] = DecodeDcLevel(context.Codes[3], reader, reader.Bit(), channel == 0 ? model.LumaBits : model.ChromaBits, ref channel == 0 ? ref luma : ref chroma);
        }
        else
        {
            int present = context.Codes[2].ReadOnly(reader);
            _dc[0][0] = DecodeDcLevel(context.Codes[3], reader, (present & 4) != 0, model.LumaBits, ref luma);
            _dc[1][0] = DecodeDcLevel(context.Codes[4], reader, (present & 2) != 0, model.ChromaBits, ref chroma);
            _dc[2][0] = DecodeDcLevel(context.Codes[4], reader, (present & 1) != 0, model.ChromaBits, ref chroma);
        }
        model.Update(_color, _channels, luma, chroma);
    }

    private static int DecodeDcLevel(JpegXrAdaptiveCode code, JpegXrBitReader reader, bool present, int bits, ref int count)
    {
        int level = 0;
        if (present)
        {
            level = DecodeLevel(code, reader) - 1;
            count++;
        }
        level = (level << bits) | reader.Read(bits);
        return level != 0 && reader.Bit() ? -level : level;
    }

    /// <summary>A magnitude of at least two (8.7.18.4).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeLevel(JpegXrAdaptiveCode code, JpegXrBitReader reader)
    {
        int index = code.Read(reader);
        if (index < 2)
            return index + 2;
        if (index < 6)
            return s_levelBase[index] + reader.Read(s_levelBits[index]);
        return DecodeLongLevel(reader);
    }

    private static int DecodeLongLevel(JpegXrBitReader reader)
    {
        int bits = reader.Read(4) + 4;
        if (bits == 19)
        {
            bits += reader.Read(2);
            if (bits == 22)
                bits += reader.Read(3);
        }
        return 2 + (1 << bits) + reader.Read(bits);
    }

    // ---- low-pass ----------------------------------------------------------------------------

    private void DecodeLowpass(JpegXrContext context, JpegXrBitReader reader)
    {
        int planes = Header.Subsampled ? 2 : _channels;
        int pattern = 0;
        if (_color is JpegXrColor.Gray or JpegXrColor.Cmyk or JpegXrColor.Channels)
        {
            for (int channel = 0; channel < _channels; channel++)
                pattern |= (reader.Bit() ? 1 : 0) << channel;
        }
        else
        {
            int full = context.FullCount, empty = context.EmptyCount;
            int most = planes * 4 - 5;
            if (empty <= 0 || full < 0)
            {
                if (reader.Bit())
                {
                    pattern = 1;
                    int more = reader.Read(planes - 1);
                    if (more != 0)
                        pattern = more * 2 + reader.Read(1);
                }
                if (full < empty)
                    pattern = most - pattern;
            }
            else
            {
                pattern = reader.Read(planes);
            }
            context.FullCount = Math.Clamp(full + (pattern == most ? -3 : 1), -8, 7);
            context.EmptyCount = Math.Clamp(empty + (pattern == 0 ? -3 : 1), -8, 7);
        }

        var model = context.LowpassModel;
        int luma = 0, chroma = 0;
        for (int channel = 0; channel < planes; channel++, pattern >>= 1)
        {
            int bits = channel == 0 ? model.LumaBits : model.ChromaBits;
            bool paired = Header.Subsampled && channel > 0;
            if ((pattern & 1) != 0)
            {
                int start = !paired ? 1 : _color == JpegXrColor.Yuv420 ? 10 : 2;
                int count = DecodeRuns(context, reader, channel > 0, start);
                (channel == 0 ? ref luma : ref chroma) += count;
                if (paired)
                    PlacePairs(count);
                else
                    Place(context.LowpassScan, _dc[channel], count);
            }
            if (bits == 0)
                continue;
            if (paired)
            {
                int end = _color == JpegXrColor.Yuv420 ? 4 : 8;
                for (int k = 1; k < end; k++)
                {
                    Refine(ref _dc[1][k], reader, bits);
                    Refine(ref _dc[2][k], reader, bits);
                }
            }
            else
            {
                var coefficients = _dc[channel];
                for (int k = 1; k < 16; k++)
                    Refine(ref coefficients[k], reader, bits);
            }
        }
        model.Update(_color, _channels, luma, chroma);
    }

    private void Place(JpegXrScan scan, int[] coefficients, int count)
    {
        int index = 1;
        for (int k = 0; k < count; k++)
        {
            index += _runs[2 * k];
            coefficients[scan.Take(index)] = _runs[2 * k + 1];
            index++;
        }
    }

    // The two chroma channels of a subsampled plane are sent together.
    private void PlacePairs(int count)
    {
        Array.Clear(_chroma);
        int index = 0;
        for (int k = 0; k < count; k++)
        {
            index += _runs[2 * k];
            _chroma[index & 15] = _runs[2 * k + 1];
            index++;
        }
        if (_color == JpegXrColor.Yuv420)
        {
            for (int k = 0; k < 6; k++)
                _dc[(k & 1) + 1][(k >> 1) + 1] = _chroma[k];
            return;
        }
        ReadOnlySpan<int> order = [4, 1, 2, 3, 5, 6, 7];
        for (int k = 0; k < 14; k++)
            _dc[(k & 1) + 1][order[k >> 1]] = _chroma[k];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Refine(ref int value, JpegXrBitReader reader, int bits)
    {
        if (value > 0)
            value = (value << bits) + reader.Read(bits);
        else if (value < 0)
            value = (value << bits) - reader.Read(bits);
        else
            value = reader.ReadSigned(bits);
    }

    /// <summary>Reads pairs of a run of zeros and a value (8.7.18); returns how many there are.</summary>
    private int DecodeRuns(JpegXrContext context, JpegXrBitReader reader, bool chroma, int location)
    {
        var codes = context.Codes;
        int first = JpegXrContext.Lowpass + (chroma ? 3 : 0);
        int index = codes[first].Read(reader);
        int next = index >> 2;
        int state = index & 1 & next;
        int sign = reader.Sign();
        int level = (index & 2) != 0 ? DecodeLevel(codes[JpegXrContext.Lowpass + 6 + state], reader) : 1;
        int run = (index & 1) != 0 ? 0 : DecodeRun(codes[0], reader, 15 - location);
        _runs[0] = run;
        _runs[1] = (level ^ sign) - sign;
        location += run + 1;
        int count = 1;
        while (next != 0)
        {
            run = (next & 1) != 0 ? 0 : DecodeRun(codes[0], reader, 15 - location);
            location += run + 1;
            if (location > 16)
                throw JpegXrBitReader.Damaged("a run leaves its block");
            index = DecodeIndex(codes[first + state + 1], reader, location);
            next = index >> 1;
            state &= next;
            sign = reader.Sign();
            level = (index & 1) != 0 ? DecodeLevel(codes[JpegXrContext.Lowpass + 6 + state], reader) : 1;
            _runs[2 * count] = run;
            _runs[2 * count + 1] = (level ^ sign) - sign;
            count++;
        }
        return location > 16 ? throw JpegXrBitReader.Damaged("a run leaves its block") : count;
    }

    private static int DecodeRun(JpegXrAdaptiveCode code, JpegXrBitReader reader, int most)
    {
        if (most < 5)
        {
            if (most == 1 || reader.Bit())
                return 1;
            if (most == 2 || reader.Bit())
                return 2;
            return most == 3 || reader.Bit() ? 3 : 4;
        }
        int index = code.ReadOnly(reader) + s_runClass[most] * 5;
        return s_runBase[index] + reader.Read(s_runBits[index]);
    }

    /// <summary>What follows a value: whether it is large, and whether more come after a run of zeros or at
    /// once. The last places of a block leave less to say.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeIndex(JpegXrAdaptiveCode code, JpegXrBitReader reader, int location)
    {
        if (location < 15)
            return code.Read(reader);
        if (location > 15)
            return reader.Read(1);
        if (!reader.Bit())
            return 0;
        return !reader.Bit() ? 2 : 1 + 2 * reader.Read(1);
    }

    // ---- high-pass ---------------------------------------------------------------------------

    /// <summary>Which blocks have coefficients, before prediction (8.7.17).</summary>
    private void DecodePatterns(JpegXrContext context, JpegXrBitReader reader)
    {
        int channels = _color is JpegXrColor.Cmyk or JpegXrColor.Channels ? _channels : 1;
        Array.Clear(_patterns);
        for (int channel = 0; channel < channels; channel++)
        {
            int groups = context.PatternCount.Read(reader) switch
            {
                0 => 0,
                1 => 1 << reader.Read(2),
                2 => DecodePair(reader),
                3 => 15 ^ (1 << reader.Read(2)),
                _ => 15,
            };
            for (int group = 0; group < 4; group++)
            {
                if ((groups & (1 << group)) == 0)
                    continue;
                int value = context.BlockPattern.Read(reader) + 1;
                int chroma = 0;
                if (value >= 6)
                {
                    chroma = reader.Bit() ? 1 : reader.Bit() ? 2 : 3;
                    if (value == 9)
                        value = reader.Bit() ? 9 : reader.Bit() ? 10 : 11;
                    value -= 6;
                }
                int blocks = s_patterns[s_patternStart[value] + reader.Read(s_patternBits[value])];
                _patterns[channel] |= blocks << (group * 4);
                for (int k = 0; k < 2; k++)
                {
                    if ((chroma & (1 << k)) == 0)
                        continue;
                    _patterns[k + 1] |= _color switch
                    {
                        JpegXrColor.Yuv444 => DecodeChromaPattern(context.Codes[1], reader) << (group * 4),
                        JpegXrColor.Yuv422 => (reader.Bit() ? 1 : reader.Bit() ? 4 : 5) << s_pattern422Shift[group],
                        _ => 1 << group,
                    };
                }
            }
        }
    }

    private static int DecodePair(JpegXrBitReader reader)
    {
        int first = reader.Read(2);
        return first switch { 0 => 3, 1 => 5, _ => s_patternPairs[first * 2 + reader.Read(1) - 4] };
    }

    private static int DecodeChromaPattern(JpegXrAdaptiveCode code, JpegXrBitReader reader) => code.ReadOnly(reader) switch
    {
        0 => 1 << reader.Read(2),
        1 => DecodePair(reader),
        2 => 15 ^ (1 << reader.Read(2)),
        _ => 15,
    };

    private void PredictPatterns(JpegXrContext context, int column, bool left, bool top)
    {
        for (int channel = 0; channel < _channels; channel++)
        {
            int pattern = _patterns[channel];
            bool chroma = channel > 0;
            ref var model = ref chroma ? ref context.ChromaPattern : ref context.LumaPattern;
            var kind = channel < _fullChannels ? JpegXrColor.Yuv444 : _color;
            if (model.State == 0)
            {
                // The first block takes after the one next to it, and every other one after the first.
                int near = left ? top ? 1 : _above[channel][column].Pattern >> (kind switch { JpegXrColor.Yuv420 => 2, JpegXrColor.Yuv422 => 6, _ => 10 })
                    : _current[channel][column - 1].Pattern >> (kind is JpegXrColor.Yuv444 ? 5 : 1);
                pattern ^= near & 1;
                pattern ^= 0x02 & (pattern << 1);
                if (kind == JpegXrColor.Yuv420)
                {
                    pattern ^= (pattern & 0x3) << 2;
                }
                else if (kind == JpegXrColor.Yuv422)
                {
                    pattern ^= (pattern & 0x3) << 2;
                    pattern ^= (pattern & 0xc) << 2;
                    pattern ^= (pattern & 0x30) << 2;
                }
                else
                {
                    pattern ^= 0x10 & (pattern << 3);
                    pattern ^= 0x20 & (pattern << 1);
                    pattern ^= (pattern & 0x33) << 2;
                    pattern ^= (pattern & 0xcc) << 6;
                    pattern ^= (pattern & 0x3300) << 2;
                }
            }
            else if (model.State == 2)
            {
                pattern ^= kind switch { JpegXrColor.Yuv420 => 0xF, JpegXrColor.Yuv422 => 0xFF, _ => 0xFFFF };
            }
            int ones = BitOperations.PopCount((uint)pattern & 0xFFFF);
            model.Update(kind switch { JpegXrColor.Yuv420 => ones * 4, JpegXrColor.Yuv422 => ones * 2, _ => ones });
            _patterns[channel] = _current[channel][column].Pattern = pattern;
        }
    }

    private void DecodeHighpass(JpegXrContext context, JpegXrBitReader reader, JpegXrBitReader? flexbits, int row, int column, int[] steps, int orientation)
    {
        var model = context.HighpassModel;
        var scan = orientation == 1 ? context.VerticalScan : context.HorizontalScan;
        int luma = 0, chroma = 0;
        var rows = _rows[row % 3];
        for (int channel = 0; channel < _channels; channel++)
        {
            var order = channel < _fullChannels ? s_blocks : _color == JpegXrColor.Yuv420 ? s_blocks420 : s_blocks422;
            int start = column * Stride(channel);
            int pattern = _patterns[channel];
            int bits = channel == 0 ? model.LumaBits : model.ChromaBits;
            int count = 0;
            foreach (int block in order)
            {
                var target = rows[channel].AsSpan(start + block, 16);
                if ((pattern & 1) != 0)
                    count += DecodeBlock(context, reader, channel > 0, steps[channel] << bits, target, scan);
                pattern >>= 1;
                if (flexbits is not null && bits > context.Trim)
                    DecodeFlexbits(flexbits, bits - context.Trim, steps[channel] << context.Trim, target);
            }
            (channel == 0 ? ref luma : ref chroma) += count;
        }
        model.Update(_color, _channels, luma, chroma);
    }

    private static int DecodeBlock(JpegXrContext context, JpegXrBitReader reader, bool chroma, int step, Span<int> target, JpegXrScan scan)
    {
        var codes = context.Codes;
        int first = JpegXrContext.Highpass + (chroma ? 3 : 0);
        int index = codes[first].Read(reader);
        int next = index >> 2;
        int state = index & 1 & next;
        int sign = reader.Sign();
        int level = (step ^ sign) - sign;
        if ((index & 2) != 0)
            level *= DecodeLevel(codes[JpegXrContext.Highpass + 6 + state], reader);
        int location = 1;
        if ((index & 1) == 0)
            location += DecodeRun(codes[0], reader, 14);
        target[scan.Take(location & 15) & 15] = level;
        location = (location + 1) & 15;
        int count = 1;
        while (next != 0)
        {
            if ((next & 1) == 0 && location > 0)
                location += DecodeRun(codes[0], reader, 15 - location);
            if (location is 0 or > 15)
                throw JpegXrBitReader.Damaged("a run leaves its block");
            index = DecodeIndex(codes[first + state + 1], reader, location + 1);
            next = index >> 1;
            state &= next;
            sign = reader.Sign();
            level = (step ^ sign) - sign;
            if ((index & 1) != 0)
                level *= DecodeLevel(codes[JpegXrContext.Highpass + 6 + state], reader);
            target[scan.Take(location) & 15] = level;
            location = (location + 1) & 15;
            count++;
        }
        return count;
    }

    /// <summary>The low bits of the coefficients of a block (8.7.19).</summary>
    private static void DecodeFlexbits(JpegXrBitReader reader, int bits, int step, Span<int> target)
    {
        foreach (int k in JpegXrContext.BlockOrder.AsSpan(1))
        {
            ref int value = ref target[k];
            if (value < 0)
                value -= step * reader.Read(bits);
            else if (value > 0)
                value += step * reader.Read(bits);
            else
                value = step * reader.ReadSigned(bits);
        }
    }

    // ---- prediction --------------------------------------------------------------------------

    /// <summary>Predicts DC and the first low-pass coefficients from the macroblock above or to the left,
    /// whichever the values around say (9.5).</summary>
    private void PredictLowpass(int column, bool left, bool top, int quantizerIndex)
    {
        // 0 from the left, 1 from above, 2 the mean, 3 none.
        int mode;
        if (left)
            mode = top ? 3 : 1;
        else if (top)
            mode = 0;
        else
            mode = GradientMode(column);
        int coefficients = 2;
        if (mode == 1 && quantizerIndex == _above[0][column].QuantizerIndex)
            coefficients = 1;
        else if (mode == 0 && quantizerIndex == _current[0][column - 1].QuantizerIndex)
            coefficients = 0;

        for (int channel = 0; channel < _channels; channel++)
        {
            var dc = _dc[channel];
            bool full = channel < _fullChannels;
            if (mode != 3)
            {
                int fromLeft = left ? 0 : _current[channel][column - 1].Dc, fromTop = top ? 0 : _above[channel][column].Dc;
                dc[0] += mode switch { 0 => fromLeft, 1 => fromTop, _ => (fromLeft + fromTop + (full ? 0 : 1)) >> 1 };
            }
            if (coefficients == 1)
            {
                ref var above = ref _above[channel][column];
                if (full)
                {
                    dc[4] += above.A3;
                    dc[8] += above.A4;
                    dc[12] += above.A5;
                }
                else if (_color == JpegXrColor.Yuv420)
                {
                    dc[2] += above.A1;
                }
                else
                {
                    dc[4] += above.A4;
                    dc[2] += above.A3;
                    dc[6] += dc[2];
                }
            }
            else if (coefficients == 0)
            {
                ref var before = ref _current[channel][column - 1];
                dc[1] += before.A0;
                if (full)
                {
                    dc[2] += before.A1;
                    dc[3] += before.A2;
                }
                else if (_color == JpegXrColor.Yuv422)
                {
                    dc[4] += before.A4;
                    dc[5] += before.A2;
                }
            }
            else if (mode == 1 && !full && _color == JpegXrColor.Yuv422)
            {
                dc[6] += dc[2];
            }
        }
    }

    private int GradientMode(int column)
    {
        int horizontal = 0, vertical = 0;
        // CMYK is measured by its first three channels.
        int channels = _color is JpegXrColor.Gray or JpegXrColor.Channels ? 1 : 3;
        int scale = channels == 1 ? 1 : _color switch { JpegXrColor.Yuv420 => 8, JpegXrColor.Yuv422 => 4, _ => 2 };
        for (int channel = 0; channel < channels; channel++)
        {
            int corner = _above[channel][column - 1].Dc;
            horizontal += Magnitude(corner - _current[channel][column - 1].Dc) * scale;
            vertical += Magnitude(corner - _above[channel][column].Dc) * scale;
            scale = 1;
        }
        return horizontal * 4 < vertical ? 1 : vertical * 4 < horizontal ? 0 : 2;
    }

    // Damaged data can bring the one value that has no positive counterpart.
    private static int Magnitude(int value) => value < 0 ? -value : value;

    /// <summary>1 when the low-pass coefficients run horizontally, 2 vertically, 0 neither.</summary>
    private int PatternDirection()
    {
        var y = _dc[0];
        int horizontal = Magnitude(y[1]) + Magnitude(y[2]) + Magnitude(y[3]);
        int vertical = Magnitude(y[4]) + Magnitude(y[8]) + Magnitude(y[12]);
        if (_color is not (JpegXrColor.Gray or JpegXrColor.Channels))
        {
            int down = _color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422 ? 2 : 4;
            for (int channel = 1; channel < 3; channel++)
            {
                var c = _dc[channel];
                horizontal += Magnitude(c[1]);
                vertical += Magnitude(c[down]);
                if (_color == JpegXrColor.Yuv422)
                {
                    horizontal += Magnitude(c[5]);
                    vertical += Magnitude(c[6]);
                }
            }
        }
        return horizontal * 4 < vertical ? 1 : vertical * 4 < horizontal ? 2 : 0;
    }

    private void Dequantize(int row, int column, JpegXrQuantizers quantizers, int index)
    {
        for (int channel = 0; channel < _channels; channel++)
        {
            var dc = _dc[channel];
            var target = _rows[row % 3][channel].AsSpan(column * Stride(channel));
            target[0] = dc[0] * quantizers.Dc![channel];
            if (Header.Bands == 0)
                continue;
            int step = quantizers.Lowpass![index][channel];
            var order = channel < _fullChannels ? s_lowpassOrder : _color == JpegXrColor.Yuv420 ? s_lowpassOrder420 : s_lowpassOrder422;
            for (int i = 1; i < order.Length; i++)
                target[order[i]] = dc[i] * step;
        }
    }

    /// <summary>Predicts the coefficients of a block along one of its edges from the block next to it (9.7).</summary>
    private void PredictHighpass(int row, int column, int orientation)
    {
        if (orientation == 0)
            return;
        // Along the first row of coefficients from the left, along the first column from above.
        for (int channel = 0; channel < _channels; channel++)
        {
            int stride = Stride(channel);
            var blocks = _rows[row % 3][channel].AsSpan(column * stride, stride);
            int down = stride == 64 ? 32 : 64;
            if (orientation == 1)
            {
                for (int block = 16; block < stride; block += 16)
                {
                    if (block % down == 0)
                        continue;
                    blocks[block + 2] += blocks[block - 16 + 2];
                    blocks[block + 10] += blocks[block - 16 + 10];
                    blocks[block + 9] += blocks[block - 16 + 9];
                }
            }
            else
            {
                for (int block = down; block < stride; block += 16)
                {
                    blocks[block + 1] += blocks[block - down + 1];
                    blocks[block + 5] += blocks[block - down + 5];
                    blocks[block + 6] += blocks[block - down + 6];
                }
            }
        }
    }

    private void Remember(int column, int quantizerIndex)
    {
        for (int channel = 0; channel < _channels; channel++)
        {
            var dc = _dc[channel];
            ref var entry = ref _current[channel][column];
            entry.Dc = dc[0];
            entry.QuantizerIndex = quantizerIndex;
            if (channel < _fullChannels)
                (entry.A0, entry.A1, entry.A2, entry.A3, entry.A4, entry.A5) = (dc[1], dc[2], dc[3], dc[4], dc[8], dc[12]);
            else
                (entry.A0, entry.A1, entry.A2, entry.A3, entry.A4) = (dc[1], dc[2], dc[5], dc[6], dc[4]);
        }
    }
}
