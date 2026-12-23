using System.Buffers.Binary;

namespace XRay.Cab.Internal;

/// <summary>Unpacks LZX as cabinets use it: one stream for the folder, cut into frames of 32 KB, one frame per block.</summary>
/// <remarks>Written from Microsoft's published description of the format, [MS-PATCH] section 2 and the LZX part of the Cabinet SDK.</remarks>
internal sealed class LzxDecoder
{
    private const int MinMatch = 2;
    private const int NumberOfLiterals = 256;
    private const int PrimaryLengths = 7;
    private const int LengthSymbols = 249;
    private const int AlignedSymbols = 8;
    private const int PreTreeSymbols = 20;
    private const int MaxTranslatedFrames = 32768;
    private const int MaxFooterBits = 17;

    private const int VerbatimBlock = 1;
    private const int AlignedBlock = 2;
    private const int UncompressedBlock = 3;

    private const int MaxPositionSlots = 50;

    private static readonly int[] BasePositions = CreateBasePositions();

    private readonly byte[] _window;
    private readonly int _positionSlots;
    private readonly byte[] _mainLengths;
    private readonly byte[] _lengthLengths = new byte[LengthSymbols];
    private readonly HuffmanTable _main;
    private readonly HuffmanTable _length = new(LengthSymbols, 12);
    private readonly HuffmanTable _aligned = new(AlignedSymbols, 7);
    private readonly HuffmanTable _preTree = new(PreTreeSymbols, 6);

    private int _windowPosition;
    private long _written;
    private uint _r0 = 1;
    private uint _r1 = 1;
    private uint _r2 = 1;
    private bool _started;
    private int _translationSize;
    private int _frame;
    private int _blockType;
    private int _blockRemaining;
    private bool _padAfterBlock;
    private int _matchRemaining;
    private uint _matchOffset;

    public LzxDecoder(int windowBits)
    {
        if (windowBits is < 15 or > 21)
        {
            throw new CabFormatException("The cabinet states an LZX window that the format does not have.");
        }

        _window = new byte[1 << windowBits];

        int slots = 0;

        while (BasePositions[slots] < _window.Length)
        {
            slots++;
        }

        _positionSlots = slots;
        _mainLengths = new byte[NumberOfLiterals + (_positionSlots * 8)];
        _main = new HuffmanTable(_mainLengths.Length, 12);
    }

    /// <summary>Unpacks the next frame.</summary>
    public void Decode(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var bits = new BitReader(input);

        if (!_started)
        {
            _started = true;

            if (bits.Read(1) != 0)
            {
                _translationSize = (int)((bits.Read(16) << 16) | bits.Read(16));
            }
        }

        int produced = 0;

        while (produced < output.Length)
        {
            if (_matchRemaining > 0)
            {
                produced += CopyMatch(output[produced..]);
                continue;
            }

            if (_blockRemaining == 0)
            {
                StartBlock(ref bits);
                continue;
            }

            produced += _blockType == UncompressedBlock
                ? CopyUncompressed(ref bits, output[produced..])
                : Decompress(ref bits, output[produced..]);
        }

        if (_blockRemaining == 0 && _padAfterBlock)
        {
            _padAfterBlock = false; // the odd byte ends with the frame
        }

        Translate(output);
        _frame++;
    }

    private static int FooterBits(int slot) => slot < 4 ? 0 : Math.Min((slot >> 1) - 1, MaxFooterBits);

    private static int[] CreateBasePositions()
    {
        var positions = new int[MaxPositionSlots + 1];

        for (int slot = 1; slot < positions.Length; slot++)
        {
            positions[slot] = positions[slot - 1] + (1 << FooterBits(slot - 1));
        }

        return positions;
    }

    private void StartBlock(ref BitReader bits)
    {
        if (_padAfterBlock)
        {
            bits.SkipByte();
            _padAfterBlock = false;
        }

        _blockType = (int)bits.Read(3);
        _blockRemaining = (int)((bits.Read(16) << 8) | bits.Read(8));

        switch (_blockType)
        {
            case VerbatimBlock:
            case AlignedBlock:
                if (_blockType == AlignedBlock)
                {
                    Span<byte> lengths = stackalloc byte[AlignedSymbols];

                    for (int i = 0; i < lengths.Length; i++)
                    {
                        lengths[i] = (byte)bits.Read(3);
                    }

                    _aligned.Build(lengths);
                }

                ReadLengths(ref bits, _mainLengths.AsSpan(0, NumberOfLiterals));
                ReadLengths(ref bits, _mainLengths.AsSpan(NumberOfLiterals));
                _main.Build(_mainLengths);
                ReadLengths(ref bits, _lengthLengths);
                _length.Build(_lengthLengths);
                break;

            case UncompressedBlock:
                bits.AlignBeforeBytes();
                _r0 = bits.ReadUInt32();
                _r1 = bits.ReadUInt32();
                _r2 = bits.ReadUInt32();
                _padAfterBlock = (_blockRemaining & 1) != 0;
                break;

            default:
                throw Damaged();
        }

        if (_blockRemaining == 0 && _blockType != UncompressedBlock && bits.IsAtEnd)
        {
            throw Damaged();
        }
    }

    /// <summary>Reads the lengths of a tree's codes. They are stored as differences from the previous tree.</summary>
    private void ReadLengths(ref BitReader bits, Span<byte> lengths)
    {
        Span<byte> preTree = stackalloc byte[PreTreeSymbols];

        for (int i = 0; i < preTree.Length; i++)
        {
            preTree[i] = (byte)bits.Read(4);
        }

        _preTree.Build(preTree);

        for (int i = 0; i < lengths.Length;)
        {
            int symbol = _preTree.Read(ref bits);
            int count;
            byte value = 0;

            switch (symbol)
            {
                case 17:
                    count = (int)bits.Read(4) + 4;
                    break;
                case 18:
                    count = (int)bits.Read(5) + 20;
                    break;
                case 19:
                    count = (int)bits.Read(1) + 4;
                    value = Difference(lengths[i], _preTree.Read(ref bits));
                    break;
                default:
                    count = 1;
                    value = Difference(lengths[i], symbol);
                    break;
            }

            if (count > lengths.Length - i)
            {
                throw Damaged();
            }

            lengths.Slice(i, count).Fill(value);
            i += count;
        }
    }

    private static byte Difference(int previous, int symbol) => symbol > 16 ? throw Damaged() : (byte)((previous - symbol + 17) % 17);

    private int CopyUncompressed(ref BitReader bits, Span<byte> output)
    {
        int count = Math.Min(Math.Min(output.Length, _blockRemaining), _window.Length - _windowPosition);
        Span<byte> target = _window.AsSpan(_windowPosition, count);

        bits.ReadBytes(target);
        target.CopyTo(output);
        _blockRemaining -= count;
        Advance(count);
        return count;
    }

    /// <summary>Unpacks literals and matches until the block or the output ends, or a match has to be copied by <see cref="CopyMatch"/>.</summary>
    private int Decompress(ref BitReader bits, Span<byte> output)
    {
        int produced = 0;

        while (produced < output.Length && _blockRemaining > 0)
        {
            int symbol = _main.Read(ref bits);

            if (symbol < NumberOfLiterals)
            {
                _window[_windowPosition] = (byte)symbol;
                output[produced++] = (byte)symbol;
                _blockRemaining--;
                Advance(1);
                continue;
            }

            symbol -= NumberOfLiterals;
            int length = symbol & PrimaryLengths;
            int slot = symbol >> 3;

            if (length == PrimaryLengths)
            {
                length += _length.Read(ref bits);
            }

            length += MinMatch;
            ReadOffset(ref bits, slot);

            if (length > _blockRemaining || _r0 == 0 || _r0 > _window.Length || _r0 > _written)
            {
                throw Damaged();
            }

            _blockRemaining -= length;
            _matchRemaining = length;
            _matchOffset = _r0;
            produced += CopyMatch(output[produced..]);
        }

        return produced;
    }

    private void ReadOffset(ref BitReader bits, int slot)
    {
        switch (slot)
        {
            case 0:
                return;
            case 1:
                (_r0, _r1) = (_r1, _r0);
                return;
            case 2:
                (_r0, _r2) = (_r2, _r0);
                return;
        }

        int footer = FooterBits(slot);
        uint offset = (uint)BasePositions[slot] - 2;

        if (_blockType == AlignedBlock && footer >= 3)
        {
            offset += bits.Read(footer - 3) << 3;
            offset += (uint)_aligned.Read(ref bits);
        }
        else
        {
            offset += bits.Read(footer);
        }

        (_r0, _r1, _r2) = (offset, _r0, _r1);
    }

    /// <summary>Copies what fits of the match. The rest of one that crosses the end of a frame waits for the next frame.</summary>
    private int CopyMatch(Span<byte> output)
    {
        int count = Math.Min(_matchRemaining, output.Length);
        int mask = _window.Length - 1;
        int source = (int)(_windowPosition - _matchOffset) & mask;

        for (int i = 0; i < count; i++)
        {
            byte value = _window[(source + i) & mask];
            _window[(_windowPosition + i) & mask] = value;
            output[i] = value;
        }

        _matchRemaining -= count;
        Advance(count);
        return count;
    }

    private void Advance(int count)
    {
        _windowPosition = (_windowPosition + count) & (_window.Length - 1);
        _written += count;
    }

    /// <summary>
    /// Undoes what the packer did to x86 CALL instructions: it turned their relative targets into absolute ones, which repeat more.
    /// </summary>
    private void Translate(Span<byte> frame)
    {
        if (_translationSize == 0 || _frame >= MaxTranslatedFrames)
        {
            return;
        }

        int frameStart = _frame * FolderReader.MaxBlockLength;

        for (int i = 0; i < frame.Length - 10; i++)
        {
            if (frame[i] != 0xE8)
            {
                continue;
            }

            Span<byte> operand = frame.Slice(i + 1, 4);
            int position = frameStart + i;
            int target = BinaryPrimitives.ReadInt32LittleEndian(operand);

            if (target >= -position && target < _translationSize)
            {
                BinaryPrimitives.WriteInt32LittleEndian(operand, target >= 0 ? target - position : target + _translationSize);
            }

            i += 4;
        }
    }

    private static CabFormatException Damaged() => new("A block of the cabinet is damaged.");

    /// <summary>Bits from 16-bit little-endian words, the highest bit first.</summary>
    internal ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private const int MaxMissing = 4; // decoding looks ahead of the last code

        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;
        private uint _bits;
        private int _count;

        public readonly bool IsAtEnd => _position >= _data.Length && _count < 16;

        public uint Read(int count)
        {
            if (count == 0)
            {
                return 0;
            }

            uint value = Peek(count);
            Skip(count);
            return value;
        }

        /// <summary>The next bits, at most 17, without taking them.</summary>
        public uint Peek(int count)
        {
            while (_count < count)
            {
                uint word = 0;

                if (_position + 1 < _data.Length)
                {
                    word = BinaryPrimitives.ReadUInt16LittleEndian(_data[_position..]);
                }
                else if (_position < _data.Length)
                {
                    word = _data[_position];
                }
                else if (_position >= _data.Length + MaxMissing)
                {
                    throw Damaged();
                }

                _position += 2;
                _bits |= word << (16 - _count);
                _count += 16;
            }

            return _bits >> (32 - count);
        }

        public void Skip(int count)
        {
            _bits <<= count;
            _count -= count;
        }

        /// <summary>Goes on to the next word, 1 to 16 bits: a reader that is at one already skips it.</summary>
        public void AlignBeforeBytes()
        {
            if (_count == 0)
            {
                _position += 2;
            }

            while (_count > 16)
            {
                _position -= 2;
                _count -= 16;
            }

            _bits = 0;
            _count = 0;
        }

        public uint ReadUInt32()
        {
            Span<byte> value = stackalloc byte[4];
            ReadBytes(value);
            return BinaryPrimitives.ReadUInt32LittleEndian(value);
        }

        public void ReadBytes(scoped Span<byte> target)
        {
            if (_position > _data.Length || _data.Length - _position < target.Length)
            {
                throw Damaged();
            }

            _data.Slice(_position, target.Length).CopyTo(target);
            _position += target.Length;
        }

        public void SkipByte()
        {
            if (_position < _data.Length)
            {
                _position++;
            }
        }
    }

    /// <summary>Canonical Huffman codes of up to 16 bits: a table for the short ones, a search by length for the others.</summary>
    internal sealed class HuffmanTable(int symbols, int tableBits)
    {
        private const int MaxLength = 16;

        private readonly ushort[] _table = new ushort[1 << tableBits]; // symbol * 32 + length, 0 for a longer code
        private readonly ushort[] _sorted = new ushort[symbols];
        private readonly int[] _firstCode = new int[MaxLength + 2];
        private readonly int[] _firstIndex = new int[MaxLength + 2];
        private bool _isEmpty = true;

        public void Build(ReadOnlySpan<byte> lengths)
        {
            Span<int> counts = stackalloc int[MaxLength + 1];
            counts.Clear();

            foreach (byte length in lengths)
            {
                counts[length]++;
            }

            _isEmpty = counts[0] == lengths.Length;
            counts[0] = 0;
            Array.Clear(_table);

            int code = 0;
            int index = 0;

            for (int length = 1; length <= MaxLength; length++)
            {
                code <<= 1;
                _firstCode[length] = code;
                _firstIndex[length] = index;
                code += counts[length];
                index += counts[length];

                if (code > 1 << length)
                {
                    throw Damaged();
                }
            }

            _firstIndex[MaxLength + 1] = index;

            // Every code must be used, or the stream was not made by a packer. An empty tree is allowed until it is read.
            if (!_isEmpty && code != 1 << MaxLength)
            {
                throw Damaged();
            }

            Span<int> next = stackalloc int[MaxLength + 1];
            _firstIndex.AsSpan(0, MaxLength + 1).CopyTo(next);

            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                int length = lengths[symbol];

                if (length == 0)
                {
                    continue;
                }

                int position = next[length]++;
                _sorted[position] = (ushort)symbol;

                if (length <= tableBits)
                {
                    int first = (_firstCode[length] + position - _firstIndex[length]) << (tableBits - length);
                    _table.AsSpan(first, 1 << (tableBits - length)).Fill((ushort)((symbol << 5) | length));
                }
            }
        }

        public int Read(ref BitReader bits)
        {
            if (_isEmpty)
            {
                throw Damaged();
            }

            int entry = _table[bits.Peek(tableBits)];

            if (entry != 0)
            {
                bits.Skip(entry & 31);
                return entry >> 5;
            }

            for (int length = tableBits + 1; length <= MaxLength; length++)
            {
                int offset = (int)bits.Peek(length) - _firstCode[length];
                int count = _firstIndex[length + 1] - _firstIndex[length];

                if (offset >= 0 && offset < count)
                {
                    bits.Skip(length);
                    return _sorted[_firstIndex[length] + offset];
                }
            }

            throw Damaged();
        }
    }
}
