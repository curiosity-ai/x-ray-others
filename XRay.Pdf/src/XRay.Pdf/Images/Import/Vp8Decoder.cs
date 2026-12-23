using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace XRay.Pdf.Images.Import;

/// <summary>
/// Decodes a VP8 key frame (RFC 6386), the lossy bitstream of a WebP <c>VP8 </c> chunk, into RGBA: the boolean entropy decoder
/// (§7), the frame header (§9, §19.2), intra modes (§11), DCT and WHT tokens (§13), dequantization (§14.1), the inverse transforms
/// (§14.3, §14.4), intra prediction (§12), the normal and simple loop filters (§15) and the conversion of Y'CbCr 4:2:0 to RGB
/// (Recommendation 601 with bilinear chroma upsampling, as libwebp decodes it).
/// </summary>
/// <remarks>
/// Only key frames are decoded (a WebP file holds one key frame per image); interframes are refused. Macroblocks are reconstructed
/// into pooled planes and the loop filter runs over the whole frame afterwards, so intra prediction sees unfiltered pixels as §15
/// requires. Nothing is allocated per macroblock. Malformed headers throw <see cref="InvalidDataException"/>; a token partition
/// that ends early decodes the rest as zeros, the way the RFC's boolean decoder reads past the end, and is reported in
/// the repair <see cref="Decode"/> returns.
/// <para>ISO 32000-2 §8.9.5 (the image XObject the pixels become).</para>
/// </remarks>
internal sealed class Vp8Decoder : IDisposable
{
    // The work buffer of one macroblock (libwebp's layout): a stride of 32, the Y block at (8, 1) with its top row above and left
    // column beside it, the four top-right pixels at x 24 to 27, then the U and V blocks side by side below.
    private const int Bps = 32;
    private const int YOff = Bps + 8;
    private const int UOff = YOff + (16 * Bps) + Bps;
    private const int VOff = UOff + 16;
    private const int WorkSize = Bps * 26;

    private static readonly sbyte[] SubblockModeTree = [0, 2, -1, 4, -2, 6, 8, 12, -3, 10, -5, -6, -4, 14, -7, 16, -8, -9];

    private static ReadOnlySpan<byte> Bands => [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];

    private static ReadOnlySpan<byte> Zigzag => [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    private static ReadOnlySpan<byte> Cat3 => [173, 148, 140, 0];

    private static ReadOnlySpan<byte> Cat4 => [176, 155, 140, 135, 0];

    private static ReadOnlySpan<byte> Cat5 => [180, 157, 141, 134, 130, 0];

    private static ReadOnlySpan<byte> Cat6 => [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129, 0];

    private readonly byte[] _coefficientProbabilities = new byte[4 * 8 * 3 * 11];
    private readonly int[] _quant = new int[4 * 6];
    private readonly int[] _segmentQuantizer = new int[4];
    private readonly int[] _segmentFilter = new int[4];
    private readonly byte[] _segmentProbabilities = new byte[3];
    private readonly int[] _referenceDeltas = new int[4];
    private readonly int[] _modeDeltas = new int[4];
    private readonly byte[] _filterStrengths = new byte[4 * 2 * 3];
    private readonly Vp8BoolDecoder[] _partitions = new Vp8BoolDecoder[8];
    private readonly int[] _coefficients = new int[25 * 16];
    private readonly byte[] _subblockModes = new byte[16];
    private readonly byte[] _leftModes = new byte[4];
    private readonly byte[] _leftNonZero = new byte[9];
    private byte[] _data = [];
    private byte[] _work = [];
    private byte[] _y = [];
    private byte[] _u = [];
    private byte[] _v = [];
    private byte[] _topModes = [];
    private byte[] _topNonZero = [];
    private byte[] _filterInfo = [];
    private int _length;
    private int _mbWidth;
    private int _mbHeight;
    private int _partitionCount;
    private bool _segmentationEnabled;
    private bool _updateSegmentMap;
    private bool _absoluteSegmentValues;
    private bool _simpleFilter;
    private int _filterLevel;
    private int _sharpness;
    private bool _useFilterDeltas;
    private bool _useSkipProbability;
    private int _skipProbability;
    private string? _repair;

    private Vp8Decoder()
    {
    }

    private int Width { get; set; }

    private int Height { get; set; }

    /// <summary>Reads the frame size from the frame tag and key frame header (RFC 6386 §9.1, §19.1).</summary>
    /// <exception cref="InvalidDataException">The data is not a displayable VP8 key frame.</exception>
    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> vp8)
    {
        if (vp8.Length < 10)
        {
            throw new InvalidDataException("The VP8 data is shorter than a key frame header (RFC 6386 §9.1).");
        }

        int tag = vp8[0] | (vp8[1] << 8) | (vp8[2] << 16);
        if ((tag & 1) != 0)
        {
            throw new InvalidDataException("The VP8 frame is an interframe; a WebP image holds a key frame (RFC 9649 §2.5, RFC 6386 §9.1).");
        }

        if (((tag >> 1) & 7) > 3 || ((tag >> 4) & 1) == 0)
        {
            throw new InvalidDataException("The VP8 frame has an unknown version or is not shown (RFC 6386 §9.1).");
        }

        if (vp8[3] != 0x9D || vp8[4] != 0x01 || vp8[5] != 0x2A)
        {
            throw new InvalidDataException("The VP8 key frame lacks the start code 9D 01 2A (RFC 6386 §9.1).");
        }

        int width = (vp8[6] | (vp8[7] << 8)) & 0x3FFF;
        int height = (vp8[8] | (vp8[9] << 8)) & 0x3FFF;
        if (width < 1 || height < 1)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The VP8 frame is {width} x {height} pixels; both shall be at least 1."));
        }

        return (width, height);
    }

    /// <summary>Decodes a key frame into <paramref name="rgba"/>, four bytes per pixel, at the size <see cref="ReadSize"/> returns.</summary>
    /// <returns>The repair made, a sentence for an <c>ImageImportRepaired</c> diagnostic, or <see langword="null"/>.</returns>
    /// <exception cref="InvalidDataException">The frame is malformed.</exception>
    public static string? Decode(ReadOnlySpan<byte> vp8, Span<byte> rgba)
    {
        var decoder = new Vp8Decoder();
        try
        {
            decoder.Run(vp8, rgba);
            return decoder._repair;
        }
        finally
        {
            decoder.Dispose();
        }
    }

    /// <summary>Returns the pooled buffers.</summary>
    public void Dispose()
    {
        Return(ref _data);
        Return(ref _work);
        Return(ref _y);
        Return(ref _u);
        Return(ref _v);
        Return(ref _topModes);
        Return(ref _topNonZero);
        Return(ref _filterInfo);
    }

    private static void Return(ref byte[] buffer)
    {
        if (buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = [];
        }
    }

    private static byte[] Rent(int length)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(length, 1));
        buffer.AsSpan(0, length).Clear();
        return buffer;
    }

    private void Run(ReadOnlySpan<byte> vp8, Span<byte> rgba)
    {
        (Width, Height) = ReadSize(vp8);
        int tag = vp8[0] | (vp8[1] << 8) | (vp8[2] << 16);
        int first = tag >> 5;
        _length = vp8.Length;
        _data = ArrayPool<byte>.Shared.Rent(vp8.Length);
        vp8.CopyTo(_data);
        if (first > vp8.Length - 10)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The first partition is {first} bytes, past the end of the {vp8.Length}-byte frame (RFC 6386 §9.1)."));
        }

        _mbWidth = (Width + 15) >> 4;
        _mbHeight = (Height + 15) >> 4;
        var header = new Vp8BoolDecoder(_data, 10, 10 + first);
        ReadHeader(ref header, 10 + first);
        _work = Rent(WorkSize);
        _y = Rent(_mbWidth * 16 * _mbHeight * 16);
        _u = Rent(_mbWidth * 8 * _mbHeight * 8);
        _v = Rent(_mbWidth * 8 * _mbHeight * 8);
        _topModes = Rent(_mbWidth * 4);
        _topNonZero = Rent(_mbWidth * 9);
        _filterInfo = Rent(_mbWidth * _mbHeight * 4);
        for (int mbY = 0; mbY < _mbHeight; mbY++)
        {
            _leftModes.AsSpan().Clear();
            _leftNonZero.AsSpan().Clear();
            ref Vp8BoolDecoder tokens = ref _partitions[mbY % _partitionCount];
            for (int mbX = 0; mbX < _mbWidth; mbX++)
            {
                DecodeMacroblock(ref header, ref tokens, mbX, mbY);
            }
        }

        bool overrun = header.Overrun;
        for (int i = 0; i < _partitionCount; i++)
        {
            overrun |= _partitions[i].Overrun;
        }

        if (overrun)
        {
            _repair = "The VP8 data ends before the last macroblock; the rest decodes as zeros (RFC 6386 §7.3).";
        }

        if (_filterLevel > 0)
        {
            Filter();
        }

        ToRgba(rgba);
    }

    private void ReadHeader(ref Vp8BoolDecoder br, int partitionsStart)
    {
        br.ReadLiteral(2); // color_space and clamping_type: RFC 6386 §9.2; the decoder always clamps.
        _segmentationEnabled = br.ReadBit();
        if (_segmentationEnabled)
        {
            _updateSegmentMap = br.ReadBit();
            if (br.ReadBit())
            {
                _absoluteSegmentValues = br.ReadBit();
                for (int s = 0; s < 4; s++)
                {
                    _segmentQuantizer[s] = br.ReadBit() ? br.ReadSigned(7) : 0;
                }

                for (int s = 0; s < 4; s++)
                {
                    _segmentFilter[s] = br.ReadBit() ? br.ReadSigned(6) : 0;
                }
            }

            if (_updateSegmentMap)
            {
                for (int i = 0; i < 3; i++)
                {
                    _segmentProbabilities[i] = (byte)(br.ReadBit() ? br.ReadLiteral(8) : 255);
                }
            }
        }

        _simpleFilter = br.ReadBit();
        _filterLevel = br.ReadLiteral(6);
        _sharpness = br.ReadLiteral(3);
        _useFilterDeltas = br.ReadBit();
        if (_useFilterDeltas && br.ReadBit())
        {
            for (int i = 0; i < 4; i++)
            {
                if (br.ReadBit())
                {
                    _referenceDeltas[i] = br.ReadSigned(6);
                }
            }

            for (int i = 0; i < 4; i++)
            {
                if (br.ReadBit())
                {
                    _modeDeltas[i] = br.ReadSigned(6);
                }
            }
        }

        ReadPartitions(ref br, partitionsStart);
        ReadQuantizers(ref br);
        br.ReadBit(); // refresh_entropy_probs: a single key frame keeps nothing for later frames.
        Vp8Tables.DefaultCoefficientProbabilities.CopyTo(_coefficientProbabilities);
        ReadOnlySpan<byte> update = Vp8Tables.CoefficientUpdateProbabilities;
        for (int i = 0; i < _coefficientProbabilities.Length; i++)
        {
            if (br.ReadBool(update[i]))
            {
                _coefficientProbabilities[i] = (byte)br.ReadLiteral(8);
            }
        }

        _useSkipProbability = br.ReadBit();
        if (_useSkipProbability)
        {
            _skipProbability = br.ReadLiteral(8);
        }

        PrepareFilterStrengths();
    }

    private void ReadPartitions(ref Vp8BoolDecoder br, int start)
    {
        _partitionCount = 1 << br.ReadLiteral(2);
        int sizes = start;
        int data = start + (3 * (_partitionCount - 1));
        if (data > _length)
        {
            throw new InvalidDataException("The token partition sizes run past the end of the frame (RFC 6386 §9.5).");
        }

        for (int i = 0; i < _partitionCount; i++)
        {
            int end = _length;
            if (i < _partitionCount - 1)
            {
                int size = _data[sizes] | (_data[sizes + 1] << 8) | (_data[sizes + 2] << 16);
                sizes += 3;
                end = (int)Math.Min(_length, (long)data + size);
            }

            _partitions[i] = new Vp8BoolDecoder(_data, data, end);
            data = end;
        }
    }

    private void ReadQuantizers(ref Vp8BoolDecoder br)
    {
        int baseIndex = br.ReadLiteral(7);
        int y1Dc = br.ReadBit() ? br.ReadSigned(4) : 0;
        int y2Dc = br.ReadBit() ? br.ReadSigned(4) : 0;
        int y2Ac = br.ReadBit() ? br.ReadSigned(4) : 0;
        int uvDc = br.ReadBit() ? br.ReadSigned(4) : 0;
        int uvAc = br.ReadBit() ? br.ReadSigned(4) : 0;
        ReadOnlySpan<short> dc = Vp8Tables.DcQuantizer;
        ReadOnlySpan<short> ac = Vp8Tables.AcQuantizer;
        for (int s = 0; s < 4; s++)
        {
            int q = baseIndex;
            if (_segmentationEnabled)
            {
                q = _absoluteSegmentValues ? _segmentQuantizer[s] : q + _segmentQuantizer[s];
            }

            Span<int> m = _quant.AsSpan(s * 6, 6);
            m[0] = dc[Math.Clamp(q + y1Dc, 0, 127)];
            m[1] = ac[Math.Clamp(q, 0, 127)];
            m[2] = dc[Math.Clamp(q + y2Dc, 0, 127)] * 2;
            m[3] = Math.Max(ac[Math.Clamp(q + y2Ac, 0, 127)] * 155 / 100, 8);
            m[4] = dc[Math.Clamp(q + uvDc, 0, 117)];
            m[5] = ac[Math.Clamp(q + uvAc, 0, 127)];
        }
    }

    /// <summary>The filter limit, interior limit and high edge variance threshold per segment and per kind of macroblock (RFC 6386 §15.4, §9.6).</summary>
    private void PrepareFilterStrengths()
    {
        for (int s = 0; s < 4; s++)
        {
            int level = _filterLevel;
            if (_segmentationEnabled)
            {
                level = _absoluteSegmentValues ? _segmentFilter[s] : level + _segmentFilter[s];
            }

            for (int subblocks = 0; subblocks <= 1; subblocks++)
            {
                int adjusted = level;
                if (_useFilterDeltas)
                {
                    adjusted += _referenceDeltas[0];
                    if (subblocks == 1)
                    {
                        adjusted += _modeDeltas[0];
                    }
                }

                adjusted = Math.Clamp(adjusted, 0, 63);
                int at = ((s * 2) + subblocks) * 3;
                if (adjusted == 0)
                {
                    _filterStrengths[at] = 0;
                    continue;
                }

                int interior = adjusted;
                if (_sharpness > 0)
                {
                    interior >>= _sharpness > 4 ? 2 : 1;
                    interior = Math.Min(interior, 9 - _sharpness);
                }

                interior = Math.Max(interior, 1);
                _filterStrengths[at] = (byte)((2 * adjusted) + interior);
                _filterStrengths[at + 1] = (byte)interior;
                _filterStrengths[at + 2] = (byte)(adjusted >= 40 ? 2 : adjusted >= 15 ? 1 : 0);
            }
        }
    }

    private void DecodeMacroblock(ref Vp8BoolDecoder br, ref Vp8BoolDecoder tokens, int mbX, int mbY)
    {
        int segment = 0;
        if (_updateSegmentMap)
        {
            segment = !br.ReadBool(_segmentProbabilities[0]) ? (br.ReadBool(_segmentProbabilities[1]) ? 1 : 0) : 2 + (br.ReadBool(_segmentProbabilities[2]) ? 1 : 0);
        }

        bool skip = _useSkipProbability && br.ReadBool(_skipProbability);
        bool subblocks = !br.ReadBool(145);
        int lumaMode = 0;
        Span<byte> top = _topModes.AsSpan(mbX * 4, 4);
        if (!subblocks)
        {
            // DC_PRED 0, V_PRED 1, H_PRED 2, TM_PRED 3; the subblock mode each implies for the contexts (RFC 6386 §11.3).
            lumaMode = br.ReadBool(156) ? (br.ReadBool(128) ? 3 : 2) : (br.ReadBool(163) ? 1 : 0);
            byte implied = lumaMode switch
            {
                1 => 2,
                2 => 3,
                3 => 1,
                _ => 0,
            };
            top.Fill(implied);
            _leftModes.AsSpan().Fill(implied);
        }
        else
        {
            ReadOnlySpan<byte> probabilities = Vp8Tables.KeyFrameSubblockModeProbabilities;
            for (int y = 0; y < 4; y++)
            {
                int left = _leftModes[y];
                for (int x = 0; x < 4; x++)
                {
                    ReadOnlySpan<byte> p = probabilities.Slice(((top[x] * 10) + left) * 9, 9);
                    int i = 0;
                    while ((i = SubblockModeTree[i + (br.ReadBool(p[i >> 1]) ? 1 : 0)]) > 0)
                    {
                    }

                    left = -i;
                    top[x] = (byte)left;
                    _subblockModes[(y * 4) + x] = (byte)left;
                }

                _leftModes[y] = (byte)left;
            }
        }

        int chromaMode = !br.ReadBool(142) ? 0 : !br.ReadBool(114) ? 1 : br.ReadBool(183) ? 3 : 2;
        bool nonZero;
        Span<byte> topNonZero = _topNonZero.AsSpan(mbX * 9, 9);
        _coefficients.AsSpan().Clear();
        if (!skip)
        {
            nonZero = ReadResiduals(ref tokens, segment, subblocks, topNonZero);
        }
        else
        {
            topNonZero[..8].Clear();
            _leftNonZero.AsSpan(0, 8).Clear();
            if (!subblocks)
            {
                topNonZero[8] = 0;
                _leftNonZero[8] = 0;
            }

            nonZero = false;
        }

        int info = ((mbY * _mbWidth) + mbX) * 4;
        int strength = ((segment * 2) + (subblocks ? 1 : 0)) * 3;
        _filterInfo[info] = _filterStrengths[strength];
        _filterInfo[info + 1] = _filterStrengths[strength + 1];
        _filterInfo[info + 2] = _filterStrengths[strength + 2];
        _filterInfo[info + 3] = (byte)(subblocks || nonZero ? 1 : 0);
        Reconstruct(mbX, mbY, subblocks, lumaMode, chromaMode);
    }

    /// <summary>Reads the macroblock's tokens and dequantizes them (RFC 6386 §13, §14.1); returns whether any coefficient is non-zero.</summary>
    private bool ReadResiduals(ref Vp8BoolDecoder br, int segment, bool subblocks, Span<byte> top)
    {
        ReadOnlySpan<int> q = _quant.AsSpan(segment * 6, 6);
        Span<int> coefficients = _coefficients;
        int first;
        int lumaType;
        bool any = false;
        if (!subblocks)
        {
            Span<int> y2 = coefficients.Slice(24 * 16, 16);
            int count = ReadCoefficients(ref br, 1, top[8] + _leftNonZero[8], q[2], q[3], 0, y2);
            top[8] = _leftNonZero[8] = (byte)(count > 0 ? 1 : 0);
            InverseWalshHadamard(y2, coefficients);
            first = 1;
            lumaType = 0;
        }
        else
        {
            first = 0;
            lumaType = 3;
        }

        for (int y = 0; y < 4; y++)
        {
            int left = _leftNonZero[y];
            for (int x = 0; x < 4; x++)
            {
                Span<int> block = coefficients.Slice(((y * 4) + x) * 16, 16);
                int count = ReadCoefficients(ref br, lumaType, left + top[x], q[0], q[1], first, block);
                left = count > first ? 1 : 0;
                top[x] = (byte)left;
                any |= count > 1 || block[0] != 0;
            }

            _leftNonZero[y] = (byte)left;
        }

        for (int plane = 0; plane < 2; plane++)
        {
            for (int y = 0; y < 2; y++)
            {
                int left = _leftNonZero[4 + (plane * 2) + y];
                for (int x = 0; x < 2; x++)
                {
                    Span<int> block = coefficients.Slice((16 + (plane * 4) + (y * 2) + x) * 16, 16);
                    int count = ReadCoefficients(ref br, 2, left + top[4 + (plane * 2) + x], q[4], q[5], 0, block);
                    left = count > 0 ? 1 : 0;
                    top[4 + (plane * 2) + x] = (byte)left;
                    any |= count > 1 || block[0] != 0;
                }

                _leftNonZero[4 + (plane * 2) + y] = (byte)left;
            }
        }

        return any;
    }

    /// <summary>
    /// Reads one block's tokens from position <paramref name="n"/> (RFC 6386 §13.2, §13.3), writing the dequantized coefficients in
    /// raster order; returns the position after the last token read (16 when the block runs to its end).
    /// </summary>
    private int ReadCoefficients(ref Vp8BoolDecoder br, int type, int context, int dcQuant, int acQuant, int n, Span<int> block)
    {
        ReadOnlySpan<byte> probabilities = _coefficientProbabilities;
        ReadOnlySpan<byte> bands = Bands;
        int p = Offset(type, bands[n], context);
        for (; n < 16; n++)
        {
            if (!br.ReadBool(probabilities[p]))
            {
                return n;
            }

            while (!br.ReadBool(probabilities[p + 1]))
            {
                if (++n == 16)
                {
                    return 16;
                }

                p = Offset(type, bands[n], 0);
            }

            int value;
            if (!br.ReadBool(probabilities[p + 2]))
            {
                value = 1;
                p = Offset(type, bands[n + 1], 1);
            }
            else
            {
                value = LargeValue(ref br, probabilities.Slice(p, 11));
                p = Offset(type, bands[n + 1], 2);
            }

            if (br.ReadBool(128))
            {
                value = -value;
            }

            block[Zigzag[n]] = value * (n > 0 ? acQuant : dcQuant);
        }

        return 16;
    }

    private static int Offset(int type, int band, int context) => ((((type * 8) + band) * 3) + context) * 11;

    /// <summary>A token of 2 or more: DCT_2 to DCT_4 and the categories with their extra bits (RFC 6386 §13.2).</summary>
    private static int LargeValue(ref Vp8BoolDecoder br, ReadOnlySpan<byte> p)
    {
        if (!br.ReadBool(p[3]))
        {
            return !br.ReadBool(p[4]) ? 2 : 3 + (br.ReadBool(p[5]) ? 1 : 0);
        }

        if (!br.ReadBool(p[6]))
        {
            if (!br.ReadBool(p[7]))
            {
                return 5 + (br.ReadBool(159) ? 1 : 0);
            }

            int v = 7 + (br.ReadBool(165) ? 2 : 0);
            return v + (br.ReadBool(145) ? 1 : 0);
        }

        int high = br.ReadBool(p[8]) ? 1 : 0;
        int low = br.ReadBool(p[9 + high]) ? 1 : 0;
        int category = (2 * high) + low;
        ReadOnlySpan<byte> table = category switch
        {
            0 => Cat3,
            1 => Cat4,
            2 => Cat5,
            _ => Cat6,
        };
        int extra = 0;
        for (int i = 0; table[i] != 0; i++)
        {
            extra += extra + (br.ReadBool(table[i]) ? 1 : 0);
        }

        return extra + 3 + (8 << category);
    }

    /// <summary>The inverse Walsh-Hadamard transform of the Y2 block into the DC of the 16 luma blocks (RFC 6386 §14.3).</summary>
    private static void InverseWalshHadamard(Span<int> input, Span<int> output)
    {
        Span<int> t = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a0 = input[i] + input[12 + i];
            int a1 = input[4 + i] + input[8 + i];
            int a2 = input[4 + i] - input[8 + i];
            int a3 = input[i] - input[12 + i];
            t[i] = a0 + a1;
            t[8 + i] = a0 - a1;
            t[4 + i] = a3 + a2;
            t[12 + i] = a3 - a2;
        }

        for (int i = 0; i < 4; i++)
        {
            int dc = t[i * 4] + 3;
            int a0 = dc + t[(i * 4) + 3];
            int a1 = t[(i * 4) + 1] + t[(i * 4) + 2];
            int a2 = t[(i * 4) + 1] - t[(i * 4) + 2];
            int a3 = dc - t[(i * 4) + 3];
            output[((i * 4) + 0) * 16] = (a0 + a1) >> 3;
            output[((i * 4) + 1) * 16] = (a3 + a2) >> 3;
            output[((i * 4) + 2) * 16] = (a0 - a1) >> 3;
            output[((i * 4) + 3) * 16] = (a3 - a2) >> 3;
        }
    }

    /// <summary>Adds the inverse DCT of <paramref name="input"/> to the 4 x 4 pixels at <paramref name="at"/> in the work buffer (RFC 6386 §14.4, §14.5).</summary>
    private void InverseDctAdd(ReadOnlySpan<int> input, int at)
    {
        bool zero = true;
        foreach (int c in input)
        {
            if (c != 0)
            {
                zero = false;
                break;
            }
        }

        if (zero)
        {
            return;
        }

        Span<int> t = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a = input[i] + input[8 + i];
            int b = input[i] - input[8 + i];
            int c = Mul2(input[4 + i]) - Mul1(input[12 + i]);
            int d = Mul1(input[4 + i]) + Mul2(input[12 + i]);
            t[(i * 4) + 0] = a + d;
            t[(i * 4) + 1] = b + c;
            t[(i * 4) + 2] = b - c;
            t[(i * 4) + 3] = a - d;
        }

        Span<byte> work = _work;
        for (int i = 0; i < 4; i++)
        {
            int dc = t[i] + 4;
            int a = dc + t[8 + i];
            int b = dc - t[8 + i];
            int c = Mul2(t[4 + i]) - Mul1(t[12 + i]);
            int d = Mul1(t[4 + i]) + Mul2(t[12 + i]);
            int row = at + (i * Bps);
            work[row] = Clip(work[row] + ((a + d) >> 3));
            work[row + 1] = Clip(work[row + 1] + ((b + c) >> 3));
            work[row + 2] = Clip(work[row + 2] + ((b - c) >> 3));
            work[row + 3] = Clip(work[row + 3] + ((a - d) >> 3));
        }
    }

    private static int Mul1(int a) => ((a * 20091) >> 16) + a;

    private static int Mul2(int a) => (a * 35468) >> 16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <summary>Predicts the macroblock (RFC 6386 §12), adds the residue and stores it in the planes.</summary>
    private void Reconstruct(int mbX, int mbY, bool subblocks, int lumaMode, int chromaMode)
    {
        Span<byte> work = _work;
        int yStride = _mbWidth * 16;
        int cStride = _mbWidth * 8;
        int yAt = (mbY * 16 * yStride) + (mbX * 16);
        int cAt = (mbY * 8 * cStride) + (mbX * 8);

        // The edges: the row above and the column to the left, 127 above the frame and 129 left of it (RFC 6386 §12.2).
        for (int j = 0; j < 16; j++)
        {
            work[YOff - 1 + (j * Bps)] = mbX > 0 ? _y[yAt + (j * yStride) - 1] : (byte)129;
        }

        for (int j = 0; j < 8; j++)
        {
            work[UOff - 1 + (j * Bps)] = mbX > 0 ? _u[cAt + (j * cStride) - 1] : (byte)129;
            work[VOff - 1 + (j * Bps)] = mbX > 0 ? _v[cAt + (j * cStride) - 1] : (byte)129;
        }

        if (mbY > 0)
        {
            _y.AsSpan(yAt - yStride, 16).CopyTo(work[(YOff - Bps)..]);
            _u.AsSpan(cAt - cStride, 8).CopyTo(work[(UOff - Bps)..]);
            _v.AsSpan(cAt - cStride, 8).CopyTo(work[(VOff - Bps)..]);
            byte corner = 129;
            if (mbX > 0)
            {
                work[YOff - Bps - 1] = _y[yAt - yStride - 1];
                work[UOff - Bps - 1] = _u[cAt - cStride - 1];
                work[VOff - Bps - 1] = _v[cAt - cStride - 1];
            }
            else
            {
                work[YOff - Bps - 1] = work[UOff - Bps - 1] = work[VOff - Bps - 1] = corner;
            }

            if (mbX < _mbWidth - 1)
            {
                _y.AsSpan(yAt - yStride + 16, 4).CopyTo(work[(YOff - Bps + 16)..]);
            }
            else
            {
                work.Slice(YOff - Bps + 16, 4).Fill(_y[yAt - yStride + 15]);
            }
        }
        else
        {
            work.Slice(YOff - Bps - 1, 21).Fill(127);
            work.Slice(UOff - Bps - 1, 9).Fill(127);
            work.Slice(VOff - Bps - 1, 9).Fill(127);
        }

        // Subblocks on the right edge below the first row take the macroblock's top-right pixels (libwebp, RFC 6386 §12.3).
        for (int k = 1; k < 4; k++)
        {
            work.Slice(YOff - Bps + 16, 4).CopyTo(work[(YOff + (((4 * k) - 1) * Bps) + 16)..]);
        }

        ReadOnlySpan<int> coefficients = _coefficients;
        if (subblocks)
        {
            for (int n = 0; n < 16; n++)
            {
                int at = YOff + ((n >> 2) * 4 * Bps) + ((n & 3) * 4);
                PredictSubblock(work, at, _subblockModes[n]);
                InverseDctAdd(coefficients.Slice(n * 16, 16), at);
            }
        }
        else
        {
            PredictBlock(work, YOff, 16, lumaMode, mbX, mbY);
            for (int n = 0; n < 16; n++)
            {
                InverseDctAdd(coefficients.Slice(n * 16, 16), YOff + ((n >> 2) * 4 * Bps) + ((n & 3) * 4));
            }
        }

        PredictBlock(work, UOff, 8, chromaMode, mbX, mbY);
        PredictBlock(work, VOff, 8, chromaMode, mbX, mbY);
        for (int n = 0; n < 4; n++)
        {
            int offset = ((n >> 1) * 4 * Bps) + ((n & 1) * 4);
            InverseDctAdd(coefficients.Slice((16 + n) * 16, 16), UOff + offset);
            InverseDctAdd(coefficients.Slice((20 + n) * 16, 16), VOff + offset);
        }

        for (int j = 0; j < 16; j++)
        {
            work.Slice(YOff + (j * Bps), 16).CopyTo(_y.AsSpan(yAt + (j * yStride)));
        }

        for (int j = 0; j < 8; j++)
        {
            work.Slice(UOff + (j * Bps), 8).CopyTo(_u.AsSpan(cAt + (j * cStride)));
            work.Slice(VOff + (j * Bps), 8).CopyTo(_v.AsSpan(cAt + (j * cStride)));
        }
    }

    /// <summary>A 16 x 16 luma or 8 x 8 chroma prediction: DC, V, H or TM (RFC 6386 §12.2).</summary>
    private static void PredictBlock(Span<byte> work, int at, int size, int mode, int mbX, int mbY)
    {
        switch (mode)
        {
            case 1:
                for (int j = 0; j < size; j++)
                {
                    work.Slice(at - Bps, size).CopyTo(work[(at + (j * Bps))..]);
                }

                break;
            case 2:
                for (int j = 0; j < size; j++)
                {
                    work.Slice(at + (j * Bps), size).Fill(work[at + (j * Bps) - 1]);
                }

                break;
            case 3:
                TrueMotion(work, at, size);
                break;
            default:
                int shift = size == 16 ? 4 : 3;
                int sum = 0;
                if (mbY > 0)
                {
                    for (int i = 0; i < size; i++)
                    {
                        sum += work[at - Bps + i];
                    }
                }

                if (mbX > 0)
                {
                    for (int j = 0; j < size; j++)
                    {
                        sum += work[at + (j * Bps) - 1];
                    }
                }

                int dc = (mbX, mbY) switch
                {
                    ( > 0, > 0) => (sum + size) >> (shift + 1),
                    (0, 0) => 128,
                    _ => (sum + (size >> 1)) >> shift,
                };
                for (int j = 0; j < size; j++)
                {
                    work.Slice(at + (j * Bps), size).Fill((byte)dc);
                }

                break;
        }
    }

    private static void TrueMotion(Span<byte> work, int at, int size)
    {
        int corner = work[at - Bps - 1];
        for (int j = 0; j < size; j++)
        {
            int left = work[at + (j * Bps) - 1] - corner;
            int row = at + (j * Bps);
            for (int i = 0; i < size; i++)
            {
                work[row + i] = Clip(work[at - Bps + i] + left);
            }
        }
    }

    /// <summary>A 4 x 4 subblock prediction (RFC 6386 §12.3): A is the row above (8 pixels), L the column to the left, P the corner.</summary>
    private static void PredictSubblock(Span<byte> work, int at, int mode)
    {
        int above = at - Bps;
        int p = work[above - 1];
        int a0 = work[above], a1 = work[above + 1], a2 = work[above + 2], a3 = work[above + 3];
        int a4 = work[above + 4], a5 = work[above + 5], a6 = work[above + 6], a7 = work[above + 7];
        int l0 = work[at - 1], l1 = work[at + Bps - 1], l2 = work[at + (2 * Bps) - 1], l3 = work[at + (3 * Bps) - 1];
        switch (mode)
        {
            case 0: // B_DC_PRED
                Fill(work, at, (byte)((a0 + a1 + a2 + a3 + l0 + l1 + l2 + l3 + 4) >> 3));
                break;
            case 1: // B_TM_PRED
                TrueMotion(work, at, 4);
                break;
            case 2: // B_VE_PRED
                byte v0 = Avg3(p, a0, a1), v1 = Avg3(a0, a1, a2), v2 = Avg3(a1, a2, a3), v3 = Avg3(a2, a3, a4);
                for (int r = 0; r < 4; r++)
                {
                    int row = at + (r * Bps);
                    work[row] = v0;
                    work[row + 1] = v1;
                    work[row + 2] = v2;
                    work[row + 3] = v3;
                }

                break;
            case 3: // B_HE_PRED
                work.Slice(at, 4).Fill(Avg3(p, l0, l1));
                work.Slice(at + Bps, 4).Fill(Avg3(l0, l1, l2));
                work.Slice(at + (2 * Bps), 4).Fill(Avg3(l1, l2, l3));
                work.Slice(at + (3 * Bps), 4).Fill(Avg3(l2, l3, l3));
                break;
            case 4: // B_LD_PRED
                Set(work, at, 0, 0, Avg3(a0, a1, a2));
                Set(work, at, 0, 1, Avg3(a1, a2, a3), 1, 0);
                Set(work, at, 0, 2, Avg3(a2, a3, a4), 1, 1, 2, 0);
                Set(work, at, 0, 3, Avg3(a3, a4, a5), 1, 2, 2, 1, 3, 0);
                Set(work, at, 1, 3, Avg3(a4, a5, a6), 2, 2, 3, 1);
                Set(work, at, 2, 3, Avg3(a5, a6, a7), 3, 2);
                Set(work, at, 3, 3, Avg3(a6, a7, a7));
                break;
            case 5: // B_RD_PRED, edge E = L3 L2 L1 L0 P A0 A1 A2 A3
                Set(work, at, 3, 0, Avg3(l3, l2, l1));
                Set(work, at, 3, 1, Avg3(l2, l1, l0), 2, 0);
                Set(work, at, 3, 2, Avg3(l1, l0, p), 2, 1, 1, 0);
                Set(work, at, 3, 3, Avg3(l0, p, a0), 2, 2, 1, 1, 0, 0);
                Set(work, at, 2, 3, Avg3(p, a0, a1), 1, 2, 0, 1);
                Set(work, at, 1, 3, Avg3(a0, a1, a2), 0, 2);
                Set(work, at, 0, 3, Avg3(a1, a2, a3));
                break;
            case 6: // B_VR_PRED
                Set(work, at, 3, 0, Avg3(l2, l1, l0));
                Set(work, at, 2, 0, Avg3(l1, l0, p));
                Set(work, at, 3, 1, Avg3(l0, p, a0), 1, 0);
                Set(work, at, 2, 1, Avg2(p, a0), 0, 0);
                Set(work, at, 3, 2, Avg3(p, a0, a1), 1, 1);
                Set(work, at, 2, 2, Avg2(a0, a1), 0, 1);
                Set(work, at, 3, 3, Avg3(a0, a1, a2), 1, 2);
                Set(work, at, 2, 3, Avg2(a1, a2), 0, 2);
                Set(work, at, 1, 3, Avg3(a1, a2, a3));
                Set(work, at, 0, 3, Avg2(a2, a3));
                break;
            case 7: // B_VL_PRED
                Set(work, at, 0, 0, Avg2(a0, a1));
                Set(work, at, 1, 0, Avg3(a0, a1, a2));
                Set(work, at, 2, 0, Avg2(a1, a2), 0, 1);
                Set(work, at, 1, 1, Avg3(a1, a2, a3), 3, 0);
                Set(work, at, 2, 1, Avg2(a2, a3), 0, 2);
                Set(work, at, 3, 1, Avg3(a2, a3, a4), 1, 2);
                Set(work, at, 2, 2, Avg2(a3, a4), 0, 3);
                Set(work, at, 3, 2, Avg3(a3, a4, a5), 1, 3);
                Set(work, at, 2, 3, Avg3(a4, a5, a6));
                Set(work, at, 3, 3, Avg3(a5, a6, a7));
                break;
            case 8: // B_HD_PRED
                Set(work, at, 3, 0, Avg2(l3, l2));
                Set(work, at, 3, 1, Avg3(l3, l2, l1));
                Set(work, at, 2, 0, Avg2(l2, l1), 3, 2);
                Set(work, at, 2, 1, Avg3(l2, l1, l0), 3, 3);
                Set(work, at, 2, 2, Avg2(l1, l0), 1, 0);
                Set(work, at, 2, 3, Avg3(l1, l0, p), 1, 1);
                Set(work, at, 1, 2, Avg2(l0, p), 0, 0);
                Set(work, at, 1, 3, Avg3(l0, p, a0), 0, 1);
                Set(work, at, 0, 2, Avg3(p, a0, a1));
                Set(work, at, 0, 3, Avg3(a0, a1, a2));
                break;
            default: // B_HU_PRED
                Set(work, at, 0, 0, Avg2(l0, l1));
                Set(work, at, 0, 1, Avg3(l0, l1, l2));
                Set(work, at, 0, 2, Avg2(l1, l2), 1, 0);
                Set(work, at, 0, 3, Avg3(l1, l2, l3), 1, 1);
                Set(work, at, 1, 2, Avg2(l2, l3), 2, 0);
                Set(work, at, 1, 3, Avg3(l2, l3, l3), 2, 1);
                Set(work, at, 2, 2, (byte)l3, 2, 3, 3, 0, 3, 1);
                Set(work, at, 3, 2, (byte)l3, 3, 3);
                break;
        }
    }

    private static void Fill(Span<byte> work, int at, byte value)
    {
        for (int r = 0; r < 4; r++)
        {
            work.Slice(at + (r * Bps), 4).Fill(value);
        }
    }

    /// <summary>Sets B[r][c] (row, column) and up to three more positions given as (row, column) pairs to <paramref name="value"/>.</summary>
    private static void Set(Span<byte> work, int at, int r, int c, byte value, int r1 = -1, int c1 = 0, int r2 = -1, int c2 = 0, int r3 = -1, int c3 = 0)
    {
        work[at + (r * Bps) + c] = value;
        if (r1 >= 0)
        {
            work[at + (r1 * Bps) + c1] = value;
        }

        if (r2 >= 0)
        {
            work[at + (r2 * Bps) + c2] = value;
        }

        if (r3 >= 0)
        {
            work[at + (r3 * Bps) + c3] = value;
        }
    }

    private static byte Avg3(int a, int b, int c) => (byte)((a + (2 * b) + c + 2) >> 2);

    private static byte Avg2(int a, int b) => (byte)((a + b + 1) >> 1);

    /// <summary>The loop filter over the whole frame, macroblock by macroblock in raster order (RFC 6386 §15).</summary>
    private void Filter()
    {
        int yStride = _mbWidth * 16;
        int cStride = _mbWidth * 8;
        for (int mbY = 0; mbY < _mbHeight; mbY++)
        {
            for (int mbX = 0; mbX < _mbWidth; mbX++)
            {
                int info = ((mbY * _mbWidth) + mbX) * 4;
                int limit = _filterInfo[info];
                if (limit == 0)
                {
                    continue;
                }

                int interior = _filterInfo[info + 1];
                int hev = _filterInfo[info + 2];
                bool inner = _filterInfo[info + 3] != 0;
                int y = (mbY * 16 * yStride) + (mbX * 16);
                int c = (mbY * 8 * cStride) + (mbX * 8);
                if (_simpleFilter)
                {
                    if (mbX > 0)
                    {
                        SimpleEdge(_y, y, 1, yStride, limit + 4);
                    }

                    if (inner)
                    {
                        for (int k = 4; k < 16; k += 4)
                        {
                            SimpleEdge(_y, y + k, 1, yStride, limit);
                        }
                    }

                    if (mbY > 0)
                    {
                        SimpleEdge(_y, y, yStride, 1, limit + 4);
                    }

                    if (inner)
                    {
                        for (int k = 4; k < 16; k += 4)
                        {
                            SimpleEdge(_y, y + (k * yStride), yStride, 1, limit);
                        }
                    }

                    continue;
                }

                if (mbX > 0)
                {
                    Edge(_y, y, 1, yStride, 16, limit + 4, interior, hev, macroblock: true);
                    Edge(_u, c, 1, cStride, 8, limit + 4, interior, hev, macroblock: true);
                    Edge(_v, c, 1, cStride, 8, limit + 4, interior, hev, macroblock: true);
                }

                if (inner)
                {
                    for (int k = 4; k < 16; k += 4)
                    {
                        Edge(_y, y + k, 1, yStride, 16, limit, interior, hev, macroblock: false);
                    }

                    Edge(_u, c + 4, 1, cStride, 8, limit, interior, hev, macroblock: false);
                    Edge(_v, c + 4, 1, cStride, 8, limit, interior, hev, macroblock: false);
                }

                if (mbY > 0)
                {
                    Edge(_y, y, yStride, 1, 16, limit + 4, interior, hev, macroblock: true);
                    Edge(_u, c, cStride, 1, 8, limit + 4, interior, hev, macroblock: true);
                    Edge(_v, c, cStride, 1, 8, limit + 4, interior, hev, macroblock: true);
                }

                if (inner)
                {
                    for (int k = 4; k < 16; k += 4)
                    {
                        Edge(_y, y + (k * yStride), yStride, 1, 16, limit, interior, hev, macroblock: false);
                    }

                    Edge(_u, c + (4 * cStride), cStride, 1, 8, limit, interior, hev, macroblock: false);
                    Edge(_v, c + (4 * cStride), cStride, 1, 8, limit, interior, hev, macroblock: false);
                }
            }
        }
    }

    /// <summary>
    /// The simple filter across one 16-pixel edge (RFC 6386 §15.2): <paramref name="step"/> crosses the edge, <paramref name="along"/>
    /// moves along it.
    /// </summary>
    private static void SimpleEdge(byte[] plane, int at, int step, int along, int limit)
    {
        int threshold = (2 * limit) + 1;
        for (int i = 0; i < 16; i++, at += along)
        {
            int p1 = plane[at - (2 * step)], p0 = plane[at - step], q0 = plane[at], q1 = plane[at + step];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) <= threshold)
            {
                FilterCommon(plane, at, step, p1, p0, q0, q1);
            }
        }
    }

    /// <summary>The normal filter across one edge (RFC 6386 §15.3): the macroblock-edge filter or the subblock-edge filter.</summary>
    private static void Edge(byte[] plane, int at, int step, int along, int size, int limit, int interior, int hevThreshold, bool macroblock)
    {
        int threshold = (2 * limit) + 1;
        for (int i = 0; i < size; i++, at += along)
        {
            int p3 = plane[at - (4 * step)], p2 = plane[at - (3 * step)], p1 = plane[at - (2 * step)], p0 = plane[at - step];
            int q0 = plane[at], q1 = plane[at + step], q2 = plane[at + (2 * step)], q3 = plane[at + (3 * step)];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) > threshold
                || Math.Abs(p3 - p2) > interior || Math.Abs(p2 - p1) > interior || Math.Abs(p1 - p0) > interior
                || Math.Abs(q3 - q2) > interior || Math.Abs(q2 - q1) > interior || Math.Abs(q1 - q0) > interior)
            {
                continue;
            }

            if (Math.Abs(p1 - p0) > hevThreshold || Math.Abs(q1 - q0) > hevThreshold)
            {
                FilterCommon(plane, at, step, p1, p0, q0, q1);
            }
            else if (macroblock)
            {
                int w = SignedClamp((3 * (q0 - p0)) + SignedClamp(p1 - q1));
                int a1 = ((27 * w) + 63) >> 7;
                int a2 = ((18 * w) + 63) >> 7;
                int a3 = ((9 * w) + 63) >> 7;
                plane[at - (3 * step)] = Clip(p2 + a3);
                plane[at - (2 * step)] = Clip(p1 + a2);
                plane[at - step] = Clip(p0 + a1);
                plane[at] = Clip(q0 - a1);
                plane[at + step] = Clip(q1 - a2);
                plane[at + (2 * step)] = Clip(q2 - a3);
            }
            else
            {
                int a = 3 * (q0 - p0);
                int f1 = Math.Clamp((a + 4) >> 3, -16, 15);
                int f2 = Math.Clamp((a + 3) >> 3, -16, 15);
                int f3 = (f1 + 1) >> 1;
                plane[at - (2 * step)] = Clip(p1 + f3);
                plane[at - step] = Clip(p0 + f2);
                plane[at] = Clip(q0 - f1);
                plane[at + step] = Clip(q1 - f3);
            }
        }
    }

    /// <summary>The filter on the two pixels nearest the edge, with the outer taps (RFC 6386 §15.2, <c>common_adjust</c>).</summary>
    private static void FilterCommon(byte[] plane, int at, int step, int p1, int p0, int q0, int q1)
    {
        int a = (3 * (q0 - p0)) + SignedClamp(p1 - q1);
        int f1 = Math.Clamp((a + 4) >> 3, -16, 15);
        int f2 = Math.Clamp((a + 3) >> 3, -16, 15);
        plane[at - step] = Clip(p0 + f2);
        plane[at] = Clip(q0 - f1);
    }

    private static int SignedClamp(int v) => v < -128 ? -128 : v > 127 ? 127 : v;

    /// <summary>
    /// Converts the planes to RGBA with bilinear (9-3-3-1) chroma upsampling and the Recommendation 601 conversion in libwebp's
    /// fixed point, so the output matches <c>dwebp</c>'s (RFC 9649 §2.5).
    /// </summary>
    private void ToRgba(Span<byte> rgba)
    {
        int yStride = _mbWidth * 16;
        int cStride = _mbWidth * 8;
        int w = Width;
        int h = Height;
        Upsample(rgba, 0, -1, 0, 0, w, yStride, cStride);
        for (int y = 1; y + 1 < h; y += 2)
        {
            int chroma = (y + 1) >> 1;
            Upsample(rgba, y, y + 1, chroma - 1, chroma, w, yStride, cStride);
        }

        if ((h & 1) == 0)
        {
            int chroma = (h >> 1) - 1;
            Upsample(rgba, h - 1, -1, chroma, chroma, w, yStride, cStride);
        }
    }

    /// <summary>Converts luma row <paramref name="top"/> (nearer chroma row <paramref name="topChroma"/>) and, if not -1, row <paramref name="bottom"/>.</summary>
    private void Upsample(Span<byte> rgba, int top, int bottom, int topChroma, int bottomChroma, int width, int yStride, int cStride)
    {
        ReadOnlySpan<byte> tu = _u.AsSpan(topChroma * cStride, cStride);
        ReadOnlySpan<byte> tv = _v.AsSpan(topChroma * cStride, cStride);
        ReadOnlySpan<byte> bu = _u.AsSpan(bottomChroma * cStride, cStride);
        ReadOnlySpan<byte> bv = _v.AsSpan(bottomChroma * cStride, cStride);
        ReadOnlySpan<byte> topY = _y.AsSpan(top * yStride, width);
        ReadOnlySpan<byte> bottomY = bottom >= 0 ? _y.AsSpan(bottom * yStride, width) : default;
        Span<byte> topOut = rgba.Slice(top * width * 4, width * 4);
        Span<byte> bottomOut = bottom >= 0 ? rgba.Slice(bottom * width * 4, width * 4) : default;
        int tlU = tu[0], tlV = tv[0], lU = bu[0], lV = bv[0];
        Pixel(topOut, 0, topY[0], ((3 * tlU) + lU + 2) >> 2, ((3 * tlV) + lV + 2) >> 2);
        if (bottom >= 0)
        {
            Pixel(bottomOut, 0, bottomY[0], ((3 * lU) + tlU + 2) >> 2, ((3 * lV) + tlV + 2) >> 2);
        }

        int pairs = (width - 1) >> 1;
        for (int x = 1; x <= pairs; x++)
        {
            int tU = tu[x], tV = tv[x], u = bu[x], v = bv[x];
            int avgU = tlU + tU + lU + u + 8;
            int avgV = tlV + tV + lV + v + 8;
            int d12U = (avgU + (2 * (tU + lU))) >> 3, d03U = (avgU + (2 * (tlU + u))) >> 3;
            int d12V = (avgV + (2 * (tV + lV))) >> 3, d03V = (avgV + (2 * (tlV + v))) >> 3;
            Pixel(topOut, (2 * x) - 1, topY[(2 * x) - 1], (d12U + tlU) >> 1, (d12V + tlV) >> 1);
            Pixel(topOut, 2 * x, topY[2 * x], (d03U + tU) >> 1, (d03V + tV) >> 1);
            if (bottom >= 0)
            {
                Pixel(bottomOut, (2 * x) - 1, bottomY[(2 * x) - 1], (d03U + lU) >> 1, (d03V + lV) >> 1);
                Pixel(bottomOut, 2 * x, bottomY[2 * x], (d12U + u) >> 1, (d12V + v) >> 1);
            }

            tlU = tU;
            tlV = tV;
            lU = u;
            lV = v;
        }

        if ((width & 1) == 0)
        {
            Pixel(topOut, width - 1, topY[width - 1], ((3 * tlU) + lU + 2) >> 2, ((3 * tlV) + lV + 2) >> 2);
            if (bottom >= 0)
            {
                Pixel(bottomOut, width - 1, bottomY[width - 1], ((3 * lU) + tlU + 2) >> 2, ((3 * lV) + tlV + 2) >> 2);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Pixel(Span<byte> row, int x, int y, int u, int v)
    {
        int luma = (y * 19077) >> 8;
        int at = x * 4;
        row[at] = Clip8(luma + ((v * 26149) >> 8) - 14234);
        row[at + 1] = Clip8(luma - ((u * 6419) >> 8) - ((v * 13320) >> 8) + 8708);
        row[at + 2] = Clip8(luma + ((u * 33050) >> 8) - 17685);
        row[at + 3] = 255;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip8(int v) => (v & ~16383) == 0 ? (byte)(v >> 6) : v < 0 ? (byte)0 : (byte)255;
}

/// <summary>The boolean entropy decoder of RFC 6386 §7.3 over one partition of a byte array.</summary>
internal struct Vp8BoolDecoder
{
    private readonly byte[] _data;
    private readonly int _end;
    private int _position;
    private uint _value;
    private uint _range;
    private int _bitCount;

    /// <summary>Initializes a new instance of the <see cref="Vp8BoolDecoder"/> struct over <paramref name="data"/> from <paramref name="start"/> to <paramref name="end"/>.</summary>
    public Vp8BoolDecoder(byte[] data, int start, int end)
    {
        _data = data;
        _end = end;
        _position = start;
        _range = 255;
        _value = (uint)(NextByte() << 8);
        _value |= (uint)NextByte();
    }

    /// <summary>Gets a value indicating whether the decoder read past the end of its partition (the missing bytes read as zeros).</summary>
    public bool Overrun { get; private set; }

    /// <summary>Reads one bool whose probability of being 0 is <paramref name="probability"/> / 256.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ReadBool(int probability)
    {
        uint split = 1 + (((_range - 1) * (uint)probability) >> 8);
        uint bigSplit = split << 8;
        bool bit;
        if (_value >= bigSplit)
        {
            _range -= split;
            _value -= bigSplit;
            bit = true;
        }
        else
        {
            _range = split;
            bit = false;
        }

        if (_range < 128)
        {
            int shift = System.Numerics.BitOperations.LeadingZeroCount(_range) - 24;
            _value <<= shift;
            _range <<= shift;
            _bitCount += shift;
            if (_bitCount >= 8)
            {
                _bitCount -= 8;
                _value |= (uint)NextByte() << _bitCount;
            }
        }

        return bit;
    }

    /// <summary>Reads a bool of probability 1/2.</summary>
    public bool ReadBit() => ReadBool(128);

    /// <summary>Reads an unsigned <paramref name="bits"/>-bit literal, most significant bit first.</summary>
    public int ReadLiteral(int bits)
    {
        int value = 0;
        while (bits-- > 0)
        {
            value = (value << 1) | (ReadBit() ? 1 : 0);
        }

        return value;
    }

    /// <summary>Reads a <paramref name="bits"/>-bit magnitude followed by a sign bit.</summary>
    public int ReadSigned(int bits)
    {
        int value = ReadLiteral(bits);
        return ReadBit() ? -value : value;
    }

    private int NextByte()
    {
        if (_position < _end)
        {
            return _data[_position++];
        }

        // The two bytes read ahead at the start are not data the stream needed.
        if (++_position > _end + 2)
        {
            Overrun = true;
        }

        return 0;
    }
}
