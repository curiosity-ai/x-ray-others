using System.Buffers;

namespace XRay.Pdf.Rendering;

/// <summary>
/// A Lempel-Ziv-Welch encoder in the two flavors the raster formats use: TIFF's (MSB-first codes, 8-bit symbols, the code width
/// growing one code early, as libtiff writes it) and GIF's (LSB-first codes, a minimum code size, the width growing when the next
/// code needs it, as giflib writes it). Every block starts with a clear code and ends with end-of-information.
/// </summary>
/// <remarks>
/// <para>
/// TIFF 6.0 §13 (LZW compression; identical to PDF's <c>LZWDecode</c> with <c>EarlyChange</c> 1, ISO 32000-2 §7.4.4.2);
/// GIF89a §22 and Appendix F (variable-length-code LZW). A full table (4094 codes for TIFF, 4095 for GIF) writes a clear code and
/// starts again.
/// </para>
/// <para>Strings are found through an open-addressing hash of (prefix, symbol) in pooled arrays; nothing is allocated per symbol or row.</para>
/// </remarks>
internal sealed class LzwEncoder : IDisposable
{
    private const int TableBits = 13;
    private const int TableSize = 1 << TableBits;
    private const int MaxBits = 12;

    private readonly bool _gif;
    private readonly int _minimumCodeSize;
    private readonly int _clear;
    private readonly int _end;
    private int[] _keys;
    private short[] _codes;
    private RasterBuffer? _output;
    private int _prefix;
    private int _next;
    private int _width;
    private ulong _accumulator;
    private int _bits;

    /// <summary>Initializes a new instance of the <see cref="LzwEncoder"/> class.</summary>
    /// <param name="gif">GIF's flavor; otherwise TIFF's.</param>
    /// <param name="minimumCodeSize">GIF's LZW minimum code size, 2 to 8; TIFF's is always 8.</param>
    public LzwEncoder(bool gif, int minimumCodeSize = 8)
    {
        _gif = gif;
        _minimumCodeSize = minimumCodeSize;
        _clear = 1 << minimumCodeSize;
        _end = _clear + 1;
        _keys = ArrayPool<int>.Shared.Rent(TableSize);
        _codes = ArrayPool<short>.Shared.Rent(TableSize);
    }

    /// <summary>Starts a block (a TIFF strip, a GIF image) written to <paramref name="output"/>: resets the table and writes a clear code.</summary>
    public void Begin(RasterBuffer output)
    {
        _output = output;
        _accumulator = 0;
        _bits = 0;
        Reset();
        _prefix = -1;
        Put(_clear);
    }

    /// <summary>Encodes <paramref name="symbols"/>, continuing the current string.</summary>
    public void Write(ReadOnlySpan<byte> symbols)
    {
        int prefix = _prefix;
        int i = 0;
        if (prefix < 0 && !symbols.IsEmpty)
        {
            prefix = symbols[0];
            i = 1;
        }

        for (; i < symbols.Length; i++)
        {
            int symbol = symbols[i];
            int key = (prefix << 8) | symbol;
            int slot = Slot(key);
            int stored;
            while ((stored = _keys[slot]) != 0)
            {
                if (stored == key + 1)
                {
                    break;
                }

                slot = (slot + 1) & (TableSize - 1);
            }

            if (stored != 0)
            {
                prefix = _codes[slot];
                continue;
            }

            Emit(prefix, key, slot);
            prefix = symbol;
        }

        _prefix = prefix;
    }

    /// <summary>Writes the pending string and end-of-information, and pads the last byte with zero bits.</summary>
    public void End()
    {
        if (_prefix >= 0)
        {
            Put(_prefix);
            if (!_gif)
            {
                // libtiff counts the entry the decoder will add for this code, so end-of-information may be a bit wider.
                _next++;
                if (_next == 4094)
                {
                    Put(_clear);
                    _width = 9;
                }
                else if (_next > (1 << _width) - 1 && _width < MaxBits)
                {
                    _width++;
                }
            }

            _prefix = -1;
        }

        Put(_end);
        if (_bits > 0)
        {
            if (_gif)
            {
                _output!.WriteByte((byte)_accumulator);
            }
            else
            {
                _output!.WriteByte((byte)(_accumulator << (8 - _bits)));
            }
        }

        _accumulator = 0;
        _bits = 0;
        _output = null;
    }

    public void Dispose()
    {
        if (_keys.Length > 0)
        {
            ArrayPool<int>.Shared.Return(_keys);
            ArrayPool<short>.Shared.Return(_codes);
            _keys = [];
            _codes = [];
        }
    }

    private static int Slot(int key) => (int)(((uint)key * 2654435761u) >> (32 - TableBits));

    /// <summary>Writes the code of the string <paramref name="prefix"/> and adds the string extended by the symbol in <paramref name="key"/>.</summary>
    private void Emit(int prefix, int key, int slot)
    {
        if (_gif)
        {
            // giflib: a full table clears instead of adding; the width grows after a code once the next code needs it.
            Put(prefix);
            if (_next >= 4095)
            {
                Put(_clear);
                Reset();
                return;
            }

            Add(key, slot);
            return;
        }

        // libtiff: add, then clear at 4094 codes or widen one code early.
        Put(prefix);
        Add(key, slot);
        if (_next == 4094)
        {
            Put(_clear);
            Reset();
        }
        else if (_next > (1 << _width) - 1)
        {
            _width++;
        }
    }

    private void Add(int key, int slot)
    {
        _keys[slot] = key + 1;
        _codes[slot] = (short)_next++;
    }

    private void Reset()
    {
        Array.Clear(_keys, 0, TableSize);
        _next = _end + 1;
        _width = _minimumCodeSize + 1;
    }

    private void Put(int code)
    {
        RasterBuffer output = _output!;
        if (_gif)
        {
            _accumulator |= (ulong)code << _bits;
            _bits += _width;
            while (_bits >= 8)
            {
                output.WriteByte((byte)_accumulator);
                _accumulator >>= 8;
                _bits -= 8;
            }

            if (_next >= 1 << _width && _width < MaxBits)
            {
                _width++;
            }

            return;
        }

        _accumulator = (_accumulator << _width) | (uint)code;
        _bits += _width;
        while (_bits >= 8)
        {
            _bits -= 8;
            output.WriteByte((byte)(_accumulator >> _bits));
        }
    }
}
