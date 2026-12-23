using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace XRay.Cab.Tests;

/// <summary>Writes cabinets for the tests. Independent of the reader: it shares no code with it.</summary>
internal static class CabWriter
{
    public const int FrameLength = 32768;

    public sealed record Source(string Name, byte[] Data, int Attributes = 0x20, int Folder = 0);

    /// <summary>A cabinet with one folder.</summary>
    public static byte[] Write(IReadOnlyList<Source> files, CabCompression compression, int windowBits = 15, IReadOnlyList<(int Type, int Length)>? blocks = null, int translationSize = 0, bool checksums = true)
    {
        byte[] folder = files.SelectMany(f => f.Data).ToArray();
        List<byte[]> stored = compression switch
        {
            CabCompression.None => folder.Chunk(FrameLength).ToList(),
            CabCompression.MSZip => MSZip(folder),
            CabCompression.Lzx => new LzxEncoder(windowBits, translationSize).Encode(folder, blocks ?? [(1, folder.Length)]),
            _ => throw new ArgumentException("No writer", nameof(compression)),
        };

        return Assemble(files, stored, folder.Length, (int)compression | (compression == CabCompression.Lzx ? windowBits << 8 : 0), checksums);
    }

    public static byte[] Assemble(IReadOnlyList<Source> files, List<byte[]> stored, int folderLength, int type, bool checksums = true)
    {
        var output = new MemoryStream();
        var writer = new BinaryWriter(output);
        int entriesLength = files.Sum(f => 16 + Encoding.UTF8.GetByteCount(f.Name) + 1);
        int dataOffset = 36 + 8 + entriesLength;

        writer.Write("MSCF"u8);
        writer.Write(0);
        writer.Write(dataOffset + stored.Sum(b => 8 + b.Length));
        writer.Write(0);
        writer.Write(36 + 8);
        writer.Write(0);
        writer.Write((byte)3);
        writer.Write((byte)1);
        writer.Write((ushort)1);
        writer.Write((ushort)files.Count);
        writer.Write((ushort)0);
        writer.Write((ushort)77);
        writer.Write((ushort)0);

        writer.Write(dataOffset);
        writer.Write((ushort)stored.Count);
        writer.Write((ushort)type);

        int offset = 0;

        foreach (Source file in files)
        {
            writer.Write(file.Data.Length);
            writer.Write(offset);
            writer.Write((ushort)file.Folder);
            writer.Write((ushort)(((2026 - 1980) << 9) | (12 << 5) | 23));
            writer.Write((ushort)((7 << 11) | (45 << 5) | 5));
            writer.Write((ushort)file.Attributes);
            writer.Write(Encoding.UTF8.GetBytes(file.Name));
            writer.Write((byte)0);
            offset += file.Data.Length;
        }

        for (int i = 0; i < stored.Count; i++)
        {
            var block = new byte[4 + stored[i].Length];
            BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)stored[i].Length);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(2), (ushort)Math.Min(FrameLength, folderLength - (i * FrameLength)));
            stored[i].CopyTo(block, 4);
            writer.Write(checksums ? Checksum(block) : 0);
            writer.Write(block);
        }

        return output.ToArray();
    }

    private static uint Checksum(byte[] block)
    {
        uint sum = 0;
        int whole = block.Length & ~3;

        for (int i = 0; i < whole; i++)
        {
            sum ^= (uint)block[i] << (8 * (i & 3));
        }

        for (int i = whole; i < block.Length; i++)
        {
            sum ^= (uint)block[i] << (8 * (block.Length - 1 - i));
        }

        return sum;
    }

    /// <summary>Blocks that do not refer back. Those that do come from gcab, in the corpus.</summary>
    private static List<byte[]> MSZip(byte[] data) => data.Chunk(FrameLength).Select(chunk =>
    {
        var output = new MemoryStream();
        output.Write("CK"u8);

        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(chunk);
        }

        return output.ToArray();
    }).ToList();
}

/// <summary>A plain LZX packer: codes of nearly equal length, the nearest earlier match. It is there to make every kind of block.</summary>
internal sealed class LzxEncoder
{
    private const int LengthSymbols = 249;

    private readonly int _window;
    private readonly int _translationSize;
    private readonly List<int> _bases = [0];
    private readonly int[] _mainLengths;
    private readonly int[] _lengthLengths = Balanced(LengthSymbols);
    private readonly int[] _previousMain;
    private readonly int[] _previousLength = new int[LengthSymbols];
    private readonly uint[] _recent = [1, 1, 1];
    private MemoryStream _frame = new();
    private uint _bits;
    private int _count;

    public LzxEncoder(int windowBits, int translationSize)
    {
        _window = 1 << windowBits;
        _translationSize = translationSize;

        while (_bases[^1] < _window)
        {
            _bases.Add(_bases[^1] + (1 << Footer(_bases.Count - 1)));
        }

        _mainLengths = Balanced(256 + (8 * (_bases.Count - 1)));
        _previousMain = new int[_mainLengths.Length];
    }

    public List<byte[]> Encode(byte[] source, IReadOnlyList<(int Type, int Length)> blocks)
    {
        byte[] data = Translate(source);
        var frames = new List<byte[]>();
        var last = new Dictionary<uint, int>();
        int[] mainCodes = Codes(_mainLengths);
        int[] lengthCodes = Codes(_lengthLengths);
        int position = 0;

        Put(_translationSize != 0 ? 1 : 0, 1);

        if (_translationSize != 0)
        {
            Put(_translationSize >> 16, 16);
            Put(_translationSize & 0xFFFF, 16);
        }

        foreach ((int type, int length) in blocks)
        {
            int end = position + length;

            Put(type, 3);
            Put(length >> 8, 16);
            Put(length & 0xFF, 8);

            if (type == 3)
            {
                Put(0, 16 - _count); // 16 bits when the stream is aligned

                foreach (uint offset in _recent)
                {
                    _frame.Write(BitConverter.GetBytes(offset));
                }

                while (position < end)
                {
                    _frame.WriteByte(data[position++]);
                    EndFrame(position, data.Length, frames, length % 2 != 0 && position == end);
                }

                if (length % 2 != 0 && _frame.Length > 0)
                {
                    _frame.WriteByte(0);
                }

                continue;
            }

            if (type == 2)
            {
                for (int i = 0; i < 8; i++)
                {
                    Put(3, 3);
                }
            }

            PutTree(_mainLengths.AsSpan(0, 256), _previousMain.AsSpan(0, 256));
            PutTree(_mainLengths.AsSpan(256), _previousMain.AsSpan(256));
            PutTree(_lengthLengths, _previousLength);

            while (position < end)
            {
                int limit = Math.Min(Math.Min(end, ((position / CabWriter.FrameLength) + 1) * CabWriter.FrameLength) - position, 257);
                int match = 0;
                int distance = 0;

                if (limit >= 4)
                {
                    uint key = BitConverter.ToUInt32(data, position);

                    if (last.TryGetValue(key, out int at) && position - at <= _window - 3)
                    {
                        distance = position - at;

                        while (match < limit && data[at + match] == data[position + match])
                        {
                            match++;
                        }
                    }

                    last[key] = position;
                }

                if (match < 4)
                {
                    PutCode(data[position], mainCodes, _mainLengths);
                    position++;
                }
                else
                {
                    PutMatch(type, match, (uint)distance, mainCodes, lengthCodes);
                    position += match;
                }

                EndFrame(position, data.Length, frames, false);
            }
        }

        return frames;
    }

    private void PutMatch(int type, int length, uint distance, int[] mainCodes, int[] lengthCodes)
    {
        int recent = Array.IndexOf(_recent, distance);
        int slot = recent;

        if (recent < 0)
        {
            slot = 3;

            while (_bases[slot + 1] <= distance + 2)
            {
                slot++;
            }

            (_recent[0], _recent[1], _recent[2]) = (distance, _recent[0], _recent[1]);
        }
        else
        {
            (_recent[0], _recent[recent]) = (_recent[recent], _recent[0]);
        }

        int header = Math.Min(length - 2, 7);
        PutCode(256 + (slot * 8) + header, mainCodes, _mainLengths);

        if (header == 7)
        {
            PutCode(length - 2 - 7, lengthCodes, _lengthLengths);
        }

        if (recent >= 0)
        {
            return;
        }

        int footer = Footer(slot);
        int rest = (int)(distance + 2 - (uint)_bases[slot]);

        if (type == 2 && footer >= 3)
        {
            Put(rest >> 3, footer - 3);
            Put(rest & 7, 3); // eight codes of three bits are the symbols themselves
        }
        else
        {
            Put(rest, footer);
        }
    }

    private void EndFrame(int position, int total, List<byte[]> frames, bool oddEnd)
    {
        if (position % CabWriter.FrameLength != 0 && position != total)
        {
            return;
        }

        if (oddEnd)
        {
            _frame.WriteByte(0);
        }

        if (_count > 0)
        {
            Put(0, 16 - _count);
        }

        frames.Add(_frame.ToArray());
        _frame = new MemoryStream();
    }

    private void PutTree(Span<int> lengths, Span<int> previous)
    {
        int[] preLengths = Balanced(20);
        int[] preCodes = Codes(preLengths);

        foreach (int length in preLengths)
        {
            Put(length, 4);
        }

        for (int i = 0; i < lengths.Length;)
        {
            int run = 1;

            while (i + run < lengths.Length && run < 5 && lengths[i + run] == lengths[i])
            {
                run++;
            }

            int difference = (previous[i] - lengths[i] + 17) % 17;

            if (run >= 4)
            {
                PutCode(19, preCodes, preLengths);
                Put(run - 4, 1);
            }
            else
            {
                run = 1;
            }

            PutCode(difference, preCodes, preLengths);
            i += run;
        }

        lengths.CopyTo(previous);
    }

    private void PutCode(int symbol, int[] codes, int[] lengths) => Put(codes[symbol], lengths[symbol]);

    private void Put(int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            _bits = (_bits << 1) | ((uint)(value >> i) & 1);

            if (++_count == 16)
            {
                _frame.WriteByte((byte)_bits);
                _frame.WriteByte((byte)(_bits >> 8));
                _bits = 0;
                _count = 0;
            }
        }
    }

    private byte[] Translate(byte[] source)
    {
        byte[] data = source.ToArray();

        for (int start = 0; _translationSize != 0 && start < data.Length; start += CabWriter.FrameLength)
        {
            int length = Math.Min(CabWriter.FrameLength, data.Length - start);

            for (int i = 0; i < length - 10; i++)
            {
                if (data[start + i] != 0xE8)
                {
                    continue;
                }

                int position = start + i;
                Span<byte> operand = data.AsSpan(position + 1, 4);
                long relative = BinaryPrimitives.ReadInt32LittleEndian(operand);

                if (relative >= -position && relative < _translationSize)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(operand, (int)(relative + position < _translationSize ? relative + position : relative - _translationSize));
                }

                i += 4;
            }
        }

        return data;
    }

    private static int Footer(int slot) => slot < 4 ? 0 : Math.Min((slot / 2) - 1, 17);

    private static int[] Balanced(int symbols)
    {
        int bits = 32 - int.LeadingZeroCount(symbols - 1);
        int shorter = (1 << bits) - symbols;
        return Enumerable.Range(0, symbols).Select(i => i < shorter ? bits - 1 : bits).ToArray();
    }

    private static int[] Codes(int[] lengths)
    {
        var codes = new int[lengths.Length];
        int code = 0;

        for (int length = 1; length <= 16; length++)
        {
            code <<= 1;

            for (int i = 0; i < lengths.Length; i++)
            {
                if (lengths[i] == length)
                {
                    codes[i] = code++;
                }
            }
        }

        return codes;
    }
}
