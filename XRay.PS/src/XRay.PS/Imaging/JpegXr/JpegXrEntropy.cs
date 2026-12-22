// The adaptive entropy coding of JPEG XR: ITU-T T.832, 8.7 (tables) and 9.x (adaptation). Ported from
// jxrlib 1.2, image/sys/adapthuff.c and image/sys/image.c, whose licence is next to this file.

using System.Runtime.CompilerServices;

namespace XRay.PS.Imaging.JpegXr;

/// <summary>A variable length code that changes between a few fixed tables as the symbols it has read
/// say. A table is looked up with five bits; an entry holds the symbol above the three bits of its length,
/// or, when negative, where the rest of the code goes on bit by bit.</summary>
internal sealed class JpegXrAdaptiveCode
{
    private const int Threshold = 8;
    private const int Memory = 64;

    private static readonly short[][] s_codes4 =
    [
        [
            19, 19, 19, 19, 27, 27, 27, 27, 10, 10, 10, 10, 10, 10, 10, 10,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        ],
    ];

    private static readonly short[][] s_codes5 =
    [
        [
            28, 28, 36, 36, 19, 19, 19, 19, 10, 10, 10, 10, 10, 10, 10, 10,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        ],
        [
            11, 11, 11, 11, 19, 19, 19, 19, 27, 27, 27, 27, 35, 35, 35, 35,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        ],
    ];

    private static readonly short[][] s_codes6 =
    [
        [
            13, 29, 44, 44, 19, 19, 19, 19, 34, 34, 34, 34, 34, 34, 34, 34,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        ],
        [
            12, 12, 28, 28, 43, 43, 43, 43, 2, 2, 2, 2, 2, 2, 2, 2,
            18, 18, 18, 18, 18, 18, 18, 18, 34, 34, 34, 34, 34, 34, 34, 34,
        ],
        [
            4, 4, 12, 12, 43, 43, 43, 43, 18, 18, 18, 18, 18, 18, 18, 18,
            26, 26, 26, 26, 26, 26, 26, 26, 34, 34, 34, 34, 34, 34, 34, 34,
        ],
        [
            5, 13, 36, 36, 43, 43, 43, 43, 18, 18, 18, 18, 18, 18, 18, 18,
            25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25,
        ],
    ];

    private static readonly short[][] s_codes7 =
    [
        [
            45, 53, 36, 36, 27, 27, 27, 27, 2, 2, 2, 2, 2, 2, 2, 2,
            10, 10, 10, 10, 10, 10, 10, 10, 18, 18, 18, 18, 18, 18, 18, 18,
        ],
        [
            -32736, 37, 28, 28, 19, 19, 19, 19, 10, 10, 10, 10, 10, 10, 10, 10,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            5, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
    ];

    private static readonly short[][] s_codes8 =
    [
        [
            53, 21, 28, 28, 11, 11, 11, 11, 43, 43, 43, 43, 59, 59, 59, 59,
            2, 2, 2, 2, 2, 2, 2, 2, 34, 34, 34, 34, 34, 34, 34, 34,
        ],
    ];

    private static readonly short[][] s_codes9 =
    [
        [
            13, 29, 37, 61, 20, 20, 68, 68, 3, 3, 3, 3, 51, 51, 51, 51,
            41, 41, 41, 41, 41, 41, 41, 41, 41, 41, 41, 41, 41, 41, 41, 41,
        ],
        [
            -32736, 53, 28, 28, 11, 11, 11, 11, 19, 19, 19, 19, 43, 43, 43, 43,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            -32734, 4, 7, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
    ];

    private static readonly short[][] s_codes12 =
    [
        [
            -32736, 5, 76, 76, 37, 53, 69, 85, 43, 43, 43, 43, 91, 91, 91, 91,
            57, 57, 57, 57, 57, 57, 57, 57, 57, 57, 57, 57, 57, 57, 57, 57,
            -32734, 1, 2, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
        [
            -32736, 85, 13, 53, 4, 4, 36, 36, 43, 43, 43, 43, 67, 67, 67, 67,
            75, 75, 75, 75, 91, 91, 91, 91, 58, 58, 58, 58, 58, 58, 58, 58,
            2, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
        [
            -32736, 37, 92, 92, 11, 11, 11, 11, 43, 43, 43, 43, 59, 59, 59, 59,
            67, 67, 67, 67, 75, 75, 75, 75, 2, 2, 2, 2, 2, 2, 2, 2,
            -32734, -32732, 2, 3, 6, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
        [
            -32736, 29, 37, 69, 3, 3, 3, 3, 43, 43, 43, 43, 59, 59, 59, 59,
            75, 75, 75, 75, 91, 91, 91, 91, 10, 10, 10, 10, 10, 10, 10, 10,
            -32734, 10, 2, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
        [
            -32736, 93, 28, 28, 60, 60, 76, 76, 3, 3, 3, 3, 43, 43, 43, 43,
            9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
            -32734, -32732, -32730, 2, 4, 8, 6, 10, 0, 0, 0, 0, 0, 0, 0, 0,
        ],
    ];

    private static readonly int[] s_delta5 =
    [
        0, -1, 0, 1, 1,
    ];

    private static readonly int[] s_delta6 =
    [
        -1, 1, 1, 1, 0, 1,
        -2, 0, 0, 2, 0, 0,
        -1, -1, 0, 1, -2, 0,
    ];

    private static readonly int[] s_delta7 =
    [
        1, 0, -1, -1, -1, -1, -1,
    ];

    private static readonly int[] s_delta9 =
    [
        2, 2, 1, 1, -1, -2, -2, -2, -3,
    ];

    private static readonly int[] s_delta12 =
    [
        1, 1, 1, 1, 1, 0, 0, -1, 2, 1, 0, 0,
        2, 2, -1, -1, -1, 0, -2, -1, 0, 0, -2, -1,
        -1, 1, 0, 2, 0, 0, 0, 0, -2, 0, 1, 1,
        0, 1, 0, 1, -2, 0, -1, -1, -2, -1, -2, -2,
    ];

    private readonly int _symbols;
    private int _table;
    private int _low, _high;
    private int _discriminant, _discriminant1;
    private short[] _codes = [];
    private int[]? _delta, _delta1;
    private int _deltaStart, _delta1Start;

    public JpegXrAdaptiveCode(int symbols)
    {
        _symbols = symbols;
        Reset();
    }

    public void Reset()
    {
        _discriminant = _discriminant1 = 0;
        _table = _symbols is 6 or 12 ? 1 : 0;
        Select();
    }

    /// <summary>Moves to the next table when the symbols read since the last call ask for it.</summary>
    public void Adapt()
    {
        int high = _symbols is 6 or 12 ? _discriminant1 : _discriminant;
        if (_discriminant < _low)
        {
            _table--;
            _discriminant = _discriminant1 = 0;
        }
        else if (high > _high)
        {
            _table++;
            _discriminant = _discriminant1 = 0;
        }
        _discriminant = Math.Clamp(_discriminant, -Memory, Memory);
        _discriminant1 = Math.Clamp(_discriminant1, -Memory, Memory);
        Select();
    }

    private void Select()
    {
        var (tables, delta) = _symbols switch
        {
            4 => (s_codes4, null),
            5 => (s_codes5, s_delta5),
            6 => (s_codes6, s_delta6),
            7 => (s_codes7, s_delta7),
            8 => (s_codes8, null),
            9 => (s_codes9, s_delta9),
            _ => (s_codes12, s_delta12),
        };
        _codes = tables[_table];
        _low = _table == 0 ? int.MinValue : -Threshold;
        _high = _table == tables.Length - 1 ? int.MaxValue : Threshold;
        _delta = delta;
        _delta1 = null;
        if (_symbols is 6 or 12)
        {
            _delta1 = delta;
            _deltaStart = Math.Max(0, _table - 1) * _symbols;
            _delta1Start = Math.Min(_table, tables.Length - 2) * _symbols;
        }
    }

    /// <summary>Reads a symbol without counting it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadOnly(JpegXrBitReader reader)
    {
        int entry = _codes[reader.Peek(5)];
        if (entry < 0)
            return ReadLong(reader, entry);
        reader.Skip(entry & 7);
        return entry >> 3;
    }

    private int ReadLong(JpegXrBitReader reader, int entry)
    {
        reader.Skip(5);
        do
            entry = _codes[entry + 32768 + (reader.Bit() ? 1 : 0)];
        while (entry < 0);
        return entry;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(JpegXrBitReader reader)
    {
        int symbol = ReadOnly(reader);
        if (_delta is { } delta)
            _discriminant += delta[_deltaStart + symbol];
        if (_delta1 is { } delta1)
            _discriminant1 += delta1[_delta1Start + symbol];
        return symbol;
    }
}

/// <summary>How many low bits of a coefficient are sent as they are, for luma and for chroma (9.10).</summary>
internal sealed class JpegXrBitModel(int band)
{
    // By band: DC, low-pass, high-pass.
    private static readonly int[] s_luma = [240, 12, 1];
    private static readonly int[][] s_chroma =
    [
        [0, 240, 120, 80, 60, 48, 40, 34, 30, 27, 24, 22, 20, 18, 17, 16],
        [0, 12, 6, 4, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1],
        [0, 16, 8, 5, 4, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1],
    ];
    private static readonly int[] s_chroma420 = [120, 37, 2];
    private static readonly int[] s_chroma422 = [120, 18, 1];

    private int _lumaState, _chromaState;

    public int LumaBits, ChromaBits;

    public void Reset()
    {
        LumaBits = ChromaBits = band switch { 0 => 8, 1 => 4, _ => 0 };
        _lumaState = _chromaState = 0;
    }

    /// <summary>Takes in how many coefficients of a macroblock were not zero.</summary>
    public void Update(JpegXrColor color, int channels, int luma, int chroma)
    {
        Update(luma * s_luma[band], ref _lumaState, ref LumaBits);
        if (color == JpegXrColor.Gray)
            return;
        chroma *= color switch
        {
            JpegXrColor.Yuv420 => s_chroma420[band],
            JpegXrColor.Yuv422 => s_chroma422[band],
            _ => s_chroma[band][channels - 1],
        };
        if (band == 2 && color is not (JpegXrColor.Yuv420 or JpegXrColor.Yuv422))
            chroma >>= 4;
        Update(chroma, ref _chromaState, ref ChromaBits);
    }

    private static void Update(int mean, ref int state, ref int bits)
    {
        int delta = (mean - 70) >> 2;
        if (delta <= -8)
        {
            state += Math.Max(delta + 4, -16);
            if (state < -8)
            {
                state = bits == 0 ? -8 : 0;
                bits = Math.Max(bits - 1, 0);
            }
        }
        else if (delta >= 8)
        {
            state += Math.Min(delta - 4, 15);
            if (state > 8)
            {
                state = bits >= 15 ? 8 : 0;
                bits = Math.Min(bits + 1, 15);
            }
        }
    }
}

/// <summary>An order of the coefficients of a block that keeps the common ones in front (9.9).</summary>
internal sealed class JpegXrScan(int[] order)
{
    public readonly int[] Position = new int[16];
    private readonly int[] _total = new int[16];

    public void Reset()
    {
        order.CopyTo(Position, 0);
        ResetTotals();
    }

    public void ResetTotals()
    {
        _total[0] = 32767;
        for (int i = 1; i < 16; i++)
            _total[i] = 34 - 2 * i;
    }

    /// <summary>The place of the coefficient at <paramref name="index"/>, which then may move up.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Take(int index)
    {
        int position = Position[index];
        int total = ++_total[index];
        if (index > 0 && total > _total[index - 1])
        {
            _total[index] = _total[index - 1];
            _total[index - 1] = total;
            Position[index] = Position[index - 1];
            Position[index - 1] = position;
        }
        return position;
    }
}

/// <summary>Predicts which blocks of a macroblock have coefficients from its neighbours (9.6). Both luma
/// and chroma have one.</summary>
internal struct JpegXrPatternModel
{
    private int _few, _many, _state;

    public void Reset() => (_few, _many, _state) = (-4, 4, 0);

    /// <summary>0 predict from the neighbour, 1 as read, 2 inverted.</summary>
    public readonly int State => _state;

    public void Update(int ones)
    {
        _few = Math.Clamp(_few + ones - 3, -16, 15);
        _many = Math.Clamp(_many + 16 - ones - 3, -16, 15);
        _state = _few < 0 ? (_few < _many ? 1 : 2) : _many < 0 ? 2 : 0;
    }
}

/// <summary>The adaptive state of one plane of one tile, reset at the start of the tile.</summary>
internal sealed class JpegXrContext
{
    // The places of the coefficients of a block, in the order the transform wants them.
    public static readonly int[] BlockOrder = [0, 5, 1, 6, 10, 12, 8, 14, 2, 4, 3, 7, 9, 13, 11, 15];
    private static readonly int[] s_horizontal = [0, 1, 4, 5, 2, 8, 6, 9, 3, 12, 10, 7, 13, 11, 14, 15];
    private static readonly int[] s_vertical = [0, 4, 8, 5, 1, 12, 9, 6, 2, 13, 3, 15, 7, 10, 14, 11];
    private static readonly int[] s_symbols = [5, 4, 8, 7, 7, 12, 6, 6, 12, 6, 6, 7, 7, 12, 6, 6, 12, 6, 6, 7, 7];

    public const int Lowpass = 5;
    public const int Highpass = 13;

    /// <summary>Runs, chroma patterns, DC; then for the low-pass and for the high-pass band: first and
    /// following indices of luma and of chroma, and the two codes for levels.</summary>
    public readonly JpegXrAdaptiveCode[] Codes = [.. s_symbols.Select(symbols => new JpegXrAdaptiveCode(symbols))];
    public readonly JpegXrAdaptiveCode BlockPattern;
    public readonly JpegXrAdaptiveCode PatternCount = new(5);
    public readonly JpegXrScan LowpassScan = new(s_horizontal);
    public readonly JpegXrScan HorizontalScan = new([.. s_horizontal.Select(i => BlockOrder[i])]);
    public readonly JpegXrScan VerticalScan = new([.. s_vertical.Select(i => BlockOrder[i])]);
    public readonly JpegXrBitModel DcModel = new(0), LowpassModel = new(1), HighpassModel = new(2);
    public JpegXrPatternModel LumaPattern, ChromaPattern;
    public int FullCount, EmptyCount;

    /// <summary>The low bits the encoder left out of every high-pass coefficient.</summary>
    public int Trim;

    public JpegXrQuantizers Quantizers = new();

    public JpegXrContext(bool chromaPatterns)
    {
        BlockPattern = new JpegXrAdaptiveCode(chromaPatterns ? 9 : 5);
        Reset();
    }

    public void Reset()
    {
        foreach (var code in Codes)
            code.Reset();
        BlockPattern.Reset();
        PatternCount.Reset();
        LowpassScan.Reset();
        HorizontalScan.Reset();
        VerticalScan.Reset();
        DcModel.Reset();
        LowpassModel.Reset();
        HighpassModel.Reset();
        LumaPattern.Reset();
        ChromaPattern.Reset();
        FullCount = EmptyCount = 1;
    }

    public void Adapt(int first, int end)
    {
        for (int i = first; i < end; i++)
            Codes[i].Adapt();
    }
}
