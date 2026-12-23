using System.Buffers;
using System.Diagnostics;
using System.Numerics;

namespace XRay.Pdf.Filters.Ccitt;

/// <summary>
/// The Group 4 (Modified Modified READ) coder: every line is coded two-dimensionally against the line above it, the first against an
/// imaginary white line, and the data ends with EOFB.
/// </summary>
/// <remarks>
/// <para>
/// ITU-T T.6 §2.2 (coding procedure, Figure 3: pass, vertical and horizontal modes), §2.2.3 Tables 1 to 3 (mode and run codes),
/// §2.4 (EOFB, two EOL code words); ITU-T T.4 §4.1.2 (terminating, make-up and extended make-up codes, which T.6 reuses). The
/// changing elements of each line are found byte-wise (whole runs of white or black bytes are skipped with a vectorized search),
/// then coded with the a0, a1, a2, b1, b2 rules of T.6 §2.2.2.
/// </para>
/// <para>Allocates nothing per line: two pooled arrays of changing elements per call.</para>
/// </remarks>
internal static class G4Encoder
{
    /// <summary>Run codes by run: indexes 0 to 63 are terminating codes, 64 + n − 1 the make-up code of n × 64; <c>code &lt;&lt; 8 | length</c>.</summary>
    private static readonly int[] WhiteRuns = BuildRunCodes(CcittCodes.WhiteCodes);

    /// <summary>As <see cref="WhiteRuns"/>, for black runs.</summary>
    private static readonly int[] BlackRuns = BuildRunCodes(CcittCodes.BlackCodes);

    /// <summary>The vertical mode codes for a1 − b1 = −3 to 3: <c>code &lt;&lt; 8 | length</c>. T.6 Table 1.</summary>
    private static readonly int[] Vertical =
    [
        (0b0000010 << 8) | 7, (0b000010 << 8) | 6, (0b010 << 8) | 3, (0b1 << 8) | 1, (0b011 << 8) | 3, (0b000011 << 8) | 6, (0b0000011 << 8) | 7,
    ];

    /// <summary>Encodes <paramref name="rows"/> packed rows of <paramref name="columns"/> pixels as Group 4 data.</summary>
    /// <param name="data">The rows, <c>ceil(columns / 8)</c> bytes each, MSB first; pad bits are ignored.</param>
    /// <param name="columns">The pixels per row, at least 1.</param>
    /// <param name="rows">The number of rows.</param>
    /// <param name="blackIs1">Whether a 1 bit is black (otherwise 0 is black, the PDF default).</param>
    /// <param name="byteAlign">Whether each line's code starts on a byte boundary (<c>EncodedByteAlign</c>).</param>
    /// <param name="endOfBlock">Whether EOFB ends the data.</param>
    /// <param name="output">Where the code goes.</param>
    public static void Encode(ReadOnlySpan<byte> data, int columns, int rows, bool blackIs1, bool byteAlign, bool endOfBlock, IBufferWriter<byte> output)
    {
        int rowBytes = (int)(((long)columns + 7) >> 3);
        Debug.Assert((long)rowBytes * rows <= data.Length, "The caller checked the data length.");
        int[] first = ArrayPool<int>.Shared.Rent(columns + 3);
        int[] second = ArrayPool<int>.Shared.Rent(columns + 3);
        try
        {
            Span<int> reference = first.AsSpan(0, columns + 3);
            Span<int> coding = second.AsSpan(0, columns + 3);
            reference[..3].Fill(columns);
            byte invert = blackIs1 ? (byte)0 : (byte)0xFF;
            var bits = new BitSink(output);
            for (int y = 0; y < rows; y++)
            {
                if (byteAlign)
                {
                    bits.Align();
                }

                FindChanges(data.Slice(y * rowBytes, rowBytes), columns, invert, coding);
                EncodeLine(ref bits, coding, reference, columns);
                Span<int> swap = reference;
                reference = coding;
                coding = swap;
            }

            if (endOfBlock)
            {
                bits.Put(1, CcittCodes.EolLength);
                bits.Put(1, CcittCodes.EolLength);
            }

            bits.Flush();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(first);
            ArrayPool<int>.Shared.Return(second);
        }
    }

    /// <summary>
    /// Writes the changing elements of one line into <paramref name="changes"/>: the position of each pixel whose colour differs from
    /// the pixel before it (the first change is to black), then three copies of <paramref name="columns"/>.
    /// </summary>
    /// <param name="row">The packed row.</param>
    /// <param name="columns">The pixels in the row.</param>
    /// <param name="invert">0 when a 1 bit is black, 0xFF when a 0 bit is black.</param>
    /// <param name="changes">At least <c>columns + 3</c> elements.</param>
    /// <remarks>ITU-T T.6 §2.2.1 (changing picture element).</remarks>
    internal static void FindChanges(ReadOnlySpan<byte> row, int columns, byte invert, Span<int> changes)
    {
        int count = 0;
        int x = 0;
        bool black = false;
        while (true)
        {
            x = NextChange(row, x, columns, black, invert);
            if (x >= columns)
            {
                break;
            }

            changes[count++] = x;
            black = !black;
        }

        changes.Slice(count, 3).Fill(columns);
    }

    /// <summary>The first pixel at or after <paramref name="x"/> whose colour is not <paramref name="black"/>, or <paramref name="columns"/>.</summary>
    private static int NextChange(ReadOnlySpan<byte> row, int x, int columns, bool black, byte invert)
    {
        int index = x >> 3;
        int differing = (row[index] ^ invert ^ (black ? 0xFF : 0)) & (0xFF >> (x & 7));
        if (differing == 0)
        {
            // Every pixel of a byte of the run's colour has this raw value; skip them all at once.
            byte same = (byte)(invert ^ (black ? 0xFF : 0));
            int skip = row[(index + 1)..].IndexOfAnyExcept(same);
            if (skip < 0)
            {
                return columns;
            }

            index += 1 + skip;
            differing = row[index] ^ same;
        }

        int position = (index << 3) + BitOperations.LeadingZeroCount((uint)differing) - 24;
        return Math.Min(position, columns);
    }

    /// <summary>Codes one line against its reference line. ITU-T T.6 §2.2.2 and Figure 3.</summary>
    private static void EncodeLine(ref BitSink bits, ReadOnlySpan<int> coding, ReadOnlySpan<int> reference, int columns)
    {
        int a0 = -1;
        bool black = false;
        int ai = 0;
        int bi = 0;
        while (a0 < columns)
        {
            while (coding[ai] <= a0)
            {
                ai++;
            }

            int a1 = coding[ai];
            while (reference[bi] <= a0)
            {
                bi++;
            }

            // b1 changes to the colour opposite a0's: changes to black sit at even indexes.
            int b1Index = (bi & 1) == (black ? 1 : 0) ? bi : bi + 1;
            int b1 = reference[b1Index];
            int b2 = reference[b1Index + 1];
            if (b2 < a1)
            {
                bits.Put(0b0001, 4);
                a0 = b2;
                continue;
            }

            int distance = a1 - b1;
            if (distance is >= -3 and <= 3)
            {
                int code = Vertical[distance + 3];
                bits.Put(code >> 8, code & 0xFF);
                a0 = a1;
                black = !black;
                continue;
            }

            int a2 = coding[ai + 1];
            bits.Put(0b001, 3);
            PutRun(ref bits, a1 - Math.Max(a0, 0), black);
            PutRun(ref bits, a2 - a1, !black);
            a0 = a2;
        }
    }

    /// <summary>Writes a run as make-up codes of at most 2560 and a terminating code. ITU-T T.4 §4.1.2.</summary>
    private static void PutRun(ref BitSink bits, int run, bool black)
    {
        int[] codes = black ? BlackRuns : WhiteRuns;
        while (run > CcittCodes.MaxMakeUp)
        {
            int code = codes[63 + (CcittCodes.MaxMakeUp / 64)];
            bits.Put(code >> 8, code & 0xFF);
            run -= CcittCodes.MaxMakeUp;
        }

        if (run >= 64)
        {
            int code = codes[63 + (run / 64)];
            bits.Put(code >> 8, code & 0xFF);
            run &= 63;
        }

        int terminating = codes[run];
        bits.Put(terminating >> 8, terminating & 0xFF);
    }

    private static int[] BuildRunCodes((int Code, int Length, int Run)[] table)
    {
        int[] codes = new int[64 + (CcittCodes.MaxMakeUp / 64)];
        foreach ((int code, int length, int run) in table)
        {
            int index = run < 64 ? run : 63 + (run / 64);
            codes[index] = (code << 8) | length;
        }

        Debug.Assert(Array.TrueForAll(codes, static c => c != 0), "Every run from 0 to 2560 has a code.");
        return codes;
    }

    /// <summary>Packs code words MSB first into chunks of an <see cref="IBufferWriter{T}"/>.</summary>
    private ref struct BitSink
    {
        private const int ChunkSize = 4096;
        private readonly IBufferWriter<byte> _output;
        private Span<byte> _chunk;
        private int _position;
        private ulong _accumulator;
        private int _bits;

        public BitSink(IBufferWriter<byte> output)
        {
            _output = output;
            _chunk = output.GetSpan(ChunkSize);
        }

        public void Put(int code, int length)
        {
            _accumulator = (_accumulator << length) | (uint)code;
            _bits += length;
            while (_bits >= 8)
            {
                _bits -= 8;
                WriteByte((byte)(_accumulator >> _bits));
            }
        }

        /// <summary>Pads the last byte with zero bits.</summary>
        public void Align()
        {
            if (_bits > 0)
            {
                Put(0, 8 - _bits);
            }
        }

        public void Flush()
        {
            Align();
            _output.Advance(_position);
            _position = 0;
            _chunk = default;
        }

        private void WriteByte(byte value)
        {
            if (_position == _chunk.Length)
            {
                _output.Advance(_position);
                _chunk = _output.GetSpan(ChunkSize);
                _position = 0;
            }

            _chunk[_position++] = value;
        }
    }
}
