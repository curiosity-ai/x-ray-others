using System.Buffers.Binary;

namespace XRay.Cgm.Internal;

/// <summary>The binary encoding, ISO/IEC 8632-3.</summary>
internal sealed class BinaryElementReader(ReadOnlyMemory<byte> data, NumberFormat format) : ElementReader
{
    private int _position;
    private ReadOnlyMemory<byte> _parameters;

    public override bool Read()
    {
        var span = data.Span;
        if (_position + 2 > span.Length)
        {
            return false;
        }

        var header = BinaryPrimitives.ReadUInt16BigEndian(span[_position..]);
        _position += 2;
        Code = ((header >> 12) << 8) | ((header >> 5) & 0x7F);
        var length = header & 0x1F;
        if (length < 31)
        {
            _parameters = Take(length);
        }
        else
        {
            ReadPartitions();
        }

        Parameters = new BinaryParameterReader(_parameters, format);
        return true;
    }

    public override ElementReader? Nested() => Code == ElementCode.MetafileDefaultsReplacement ? new BinaryElementReader(_parameters, format) : null;

    private void ReadPartitions()
    {
        List<ReadOnlyMemory<byte>>? parts = null;
        ReadOnlyMemory<byte> first = default;
        var total = 0;
        while (_position + 2 <= data.Length)
        {
            var word = BinaryPrimitives.ReadUInt16BigEndian(data.Span[_position..]);
            _position += 2;
            var part = Take(word & 0x7FFF);
            total += part.Length;
            var more = (word & 0x8000) != 0;
            if (parts is null && !more)
            {
                _parameters = part;
                return;
            }

            if (parts is null)
            {
                first = part;
                parts = [first];
            }
            else
            {
                parts.Add(part);
            }

            if (!more)
            {
                break;
            }

            if (_position + 2 > data.Length)
            {
                Truncated = true;
            }
        }

        if (parts is null)
        {
            _parameters = default;
            Truncated = true;
            return;
        }

        var joined = new byte[total];
        var at = 0;
        foreach (var part in parts)
        {
            part.Span.CopyTo(joined.AsSpan(at));
            at += part.Length;
        }

        _parameters = joined;
    }

    // Parameters are padded to a word boundary; the padding is not part of the length.
    private ReadOnlyMemory<byte> Take(int length)
    {
        var available = Math.Min(length, data.Length - _position);
        if (available < length)
        {
            Truncated = true;
        }

        var part = data.Slice(_position, available);
        _position = Math.Min(data.Length, _position + length + (length & 1));
        return part;
    }
}

internal sealed class BinaryParameterReader(ReadOnlyMemory<byte> data, NumberFormat format) : ParameterReader
{
    private int _position;

    public override bool HasMore => _position < data.Length;

    public override int Integer() => Signed(format.IntegerBits);

    public override int Index() => Signed(format.IndexBits);

    public override int Name() => Signed(format.NameBits);

    public override int Enum(string[] words) => Signed(16);

    public override double Real() => Real(format.Real);

    public override double FloatingReal() => Real(format.Real == RealFormat.Float64 ? RealFormat.Float64 : RealFormat.Float32);

    public override double Vdc() => format.RealIsVdc ? Real(format.VdcReal) : Signed(format.VdcIntegerBits);

    public override double ViewportCoordinate(bool isFraction) => isFraction ? Real() : Integer();

    public override ColourSpec IndexedColour() => ColourSpec.FromIndex((int)Math.Min(int.MaxValue, Unsigned(format.ColourIndexBits)));

    public override ColourSpec DirectColour() => new(
        false,
        0,
        Unsigned(format.ColourBits),
        Unsigned(format.ColourBits),
        Unsigned(format.ColourBits),
        format.ColourComponents == 4 ? Unsigned(format.ColourBits) : 0);

    public override byte[] String()
    {
        var first = Need(1)[0];
        if (first < 255)
        {
            // A string that claims more than the element holds keeps what is there.
            return Need(Math.Min(first, data.Length - _position)).ToArray();
        }

        using var joined = new MemoryStream();
        while (_position + 2 <= data.Length)
        {
            var word = BinaryPrimitives.ReadUInt16BigEndian(Need(2));
            joined.Write(Need(Math.Min(word & 0x7FFF, data.Length - _position)));
            if ((word & 0x8000) == 0)
            {
                break;
            }
        }

        return joined.ToArray();
    }

    public override List<SdrMember> Record()
    {
        return Members(String(), 0);
    }

    private List<SdrMember> Members(byte[] record, int depth)
    {
        var members = new List<SdrMember>();
        var reader = new BinaryParameterReader(record, format);
        try
        {
            while (reader.HasMore)
            {
                var member = new SdrMember(reader.Index(), [], []);
                var count = reader.Integer();
                members.Add(member);
                for (var i = 0; i < count && reader.HasMore; i++)
                {
                    reader.Value(member, depth);
                }
            }
        }
        catch (ParameterException)
        {
            // A record cut short keeps the members read so far.
        }

        return members;
    }

    private void Value(SdrMember member, int depth)
    {
        switch (member.Type)
        {
            case 1:
                var nested = String();
                if (depth < 8)
                {
                    foreach (var inner in Members(nested, depth + 1))
                    {
                        member.Strings.AddRange(inner.Strings);
                        member.Numbers.AddRange(inner.Numbers);
                    }
                }

                break;
            case 2: member.Numbers.Add(Unsigned(format.ColourIndexBits)); break;
            case 3:
                for (var i = 0; i < format.ColourComponents; i++)
                {
                    member.Numbers.Add(Unsigned(format.ColourBits));
                }

                break;
            case 4: member.Numbers.Add(Name()); break;
            case 5: member.Numbers.Add(Signed(16)); break;
            case 6: member.Numbers.Add(Integer()); break;
            case 8: member.Numbers.Add(Signed(8)); break;
            case 9: member.Numbers.Add(Signed(16)); break;
            case 10: member.Numbers.Add(Signed(32)); break;
            case 11: member.Numbers.Add(Index()); break;
            case 12: member.Numbers.Add(Real()); break;
            case 13 or 14: member.Strings.Add(String()); break;
            case 15 or 16: member.Numbers.Add(Vdc()); break;
            case 17: member.Numbers.Add(Unsigned(format.ColourBits)); break;
            case 18: member.Numbers.Add(Unsigned(8)); break;
            case 19: member.Numbers.Add(Unsigned(32)); break;
            case 20: member.Strings.Add(Bitstream()); break; // a bitstream has no length of its own: it is the rest of the record
            case 22: member.Numbers.Add(Unsigned(16)); break;
            default: throw new ParameterException($"Unknown structured data record type {member.Type}.");
        }
    }

    public override byte[] Bitstream() => Need(data.Length - _position).ToArray();

    public override int LocalColourPrecision() => Integer();

    public override void Cells(Action<int, ColourSpec> set, int nx, int ny, int precision, bool hasRepresentationMode, CancellationToken token)
    {
        // CELL ARRAY says how its colours are written; PATTERN TABLE is always packed.
        var runLength = hasRepresentationMode && Enum(EnumWords.OffOn) == 0;
        var direct = format.DirectColour;
        var bits = precision > 0 ? precision : direct ? format.ColourBits : format.ColourIndexBits;
        if (bits is not (1 or 2 or 4 or 8 or 16 or 24 or 32))
        {
            throw new ParameterException($"Unsupported local colour precision {bits}.");
        }

        var components = direct ? format.ColourComponents : 1;
        var reader = new BitCursor(data.Span[_position..]);
        ColourSpec last = default;
        for (var y = 0; y < ny; y++)
        {
            token.ThrowIfCancellationRequested();
            reader.AlignToWord();
            var x = 0;
            while (x < nx && !reader.AtEnd)
            {
                var run = 1;
                if (runLength)
                {
                    run = (int)Math.Min(int.MaxValue, reader.Read(format.IntegerBits));
                }

                if (!reader.Has(bits * components))
                {
                    break;
                }

                last = Next(ref reader, bits, components, direct);
                for (var i = 0; i < run && x < nx; i++)
                {
                    set((y * nx) + x++, last);
                }
            }

            while (x < nx)
            {
                set((y * nx) + x++, last);
            }
        }

        _position = data.Length;
    }

    private static ColourSpec Next(ref BitCursor reader, int bits, int components, bool direct)
    {
        if (!direct)
        {
            return ColourSpec.FromIndex((int)Math.Min(int.MaxValue, reader.Read(bits)));
        }

        return new ColourSpec(false, 0, reader.Read(bits), reader.Read(bits), reader.Read(bits), components == 4 ? reader.Read(bits) : 0);
    }

    public override void ReadRealPrecision(NumberFormat target, bool vdc)
    {
        var isFixed = Enum(EnumWords.OffOn) == 1;
        var whole = Integer();
        var fraction = Integer();
        var value = (isFixed, whole, fraction) switch
        {
            (false, 9, 23) => RealFormat.Float32,
            (false, 12, 52) => RealFormat.Float64,
            (true, 16, 16) => RealFormat.Fixed32,
            (true, 32, 32) => RealFormat.Fixed64,
            _ => throw new ParameterException($"Unsupported real precision ({(isFixed ? "fixed" : "floating")}, {whole}, {fraction})."),
        };

        if (vdc)
        {
            target.VdcReal = value;
        }
        else
        {
            target.Real = value;
        }
    }

    public override void ReadPrecision(NumberFormat target, int elementCode)
    {
        var bits = Integer();
        if (bits is not (8 or 16 or 24 or 32))
        {
            throw new ParameterException($"Unsupported precision {bits}.");
        }

        switch (elementCode)
        {
            case ElementCode.IntegerPrecision: target.IntegerBits = bits; break;
            case ElementCode.IndexPrecision: target.IndexBits = bits; break;
            case ElementCode.NamePrecision: target.NameBits = bits; break;
            case ElementCode.ColourPrecision: target.ColourBits = bits; break;
            case ElementCode.ColourIndexPrecision: target.ColourIndexBits = bits; break;
            case ElementCode.VdcIntegerPrecision: target.VdcIntegerBits = bits; break;
        }
    }

    private double Real(RealFormat real)
    {
        switch (real)
        {
            case RealFormat.Float32: return Finite(BinaryPrimitives.ReadSingleBigEndian(Need(4)));
            case RealFormat.Float64: return Finite(BinaryPrimitives.ReadDoubleBigEndian(Need(8)));
            case RealFormat.Fixed64:
                var wide = Need(8);
                return BinaryPrimitives.ReadInt32BigEndian(wide) + (BinaryPrimitives.ReadUInt32BigEndian(wide[4..]) / 4294967296.0);
            default:
                var narrow = Need(4);
                return BinaryPrimitives.ReadInt16BigEndian(narrow) + (BinaryPrimitives.ReadUInt16BigEndian(narrow[2..]) / 65536.0);
        }
    }

    private static double Finite(double value) => double.IsFinite(value) ? value : throw new ParameterException("A real number is not finite.");

    private int Signed(int bits)
    {
        switch (bits)
        {
            case 8: return (sbyte)Need(1)[0];
            case 24:
                var three = Need(3);
                return ((sbyte)three[0] << 16) | (three[1] << 8) | three[2];
            case 32: return BinaryPrimitives.ReadInt32BigEndian(Need(4));
            default: return BinaryPrimitives.ReadInt16BigEndian(Need(2));
        }
    }

    private uint Unsigned(int bits)
    {
        switch (bits)
        {
            case 8: return Need(1)[0];
            case 24:
                var three = Need(3);
                return (uint)((three[0] << 16) | (three[1] << 8) | three[2]);
            case 32: return BinaryPrimitives.ReadUInt32BigEndian(Need(4));
            default: return BinaryPrimitives.ReadUInt16BigEndian(Need(2));
        }
    }

    private ReadOnlySpan<byte> Need(int count)
    {
        if (_position + count > data.Length)
        {
            _position = data.Length;
            throw new ParameterException("The element ends before its parameters do.");
        }

        var span = data.Span.Slice(_position, count);
        _position += count;
        return span;
    }
}

/// <summary>Reads values of 1 to 32 bits, most significant bit first.</summary>
internal ref struct BitCursor(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private long _bit;

    public readonly bool AtEnd => _bit >= (long)_data.Length * 8;

    public readonly bool Has(int bits) => _bit + bits <= (long)_data.Length * 8;

    public void AlignToWord() => _bit = (_bit + 15) & ~15L;

    public void AlignTo(int bits)
    {
        if (bits > 1)
        {
            _bit = (_bit + bits - 1) / bits * bits;
        }
    }

    /// <summary>The next value; bits past the end read as zero.</summary>
    public uint Read(int bits)
    {
        uint value = 0;
        while (bits > 0)
        {
            var index = (int)(_bit >> 3);
            var offset = (int)(_bit & 7);
            var take = Math.Min(bits, 8 - offset);
            var current = index < _data.Length ? _data[index] : 0;
            value = (value << take) | (uint)((current >> (8 - offset - take)) & ((1 << take) - 1));
            _bit += take;
            bits -= take;
        }

        return value;
    }
}
