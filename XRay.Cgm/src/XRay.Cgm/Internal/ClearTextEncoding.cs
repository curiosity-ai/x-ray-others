using System.Buffers.Text;
using System.Collections.Frozen;
using System.Text;

namespace XRay.Cgm.Internal;

/// <summary>The clear-text encoding, ISO/IEC 8632-4: "LINE (0,0) (10,5);".</summary>
internal sealed class ClearTextElementReader(ReadOnlyMemory<byte> data, NumberFormat format) : ElementReader
{
    /// <summary>BEGMFDEFAULTS and ENDMFDEFAULTS are elements of their own here; the binary encoding nests them in one element.</summary>
    public const int BeginDefaults = 0x1000;
    public const int EndDefaults = 0x1001;
    public const int Unknown = 0x1002;

    private const int IncrementalFlag = 0x10000;

    private static readonly FrozenDictionary<string, int> Names = BuildNames();

    private int _position;

    /// <summary>The name of the current element as written, for warnings.</summary>
    public string ElementName { get; private set; } = "";

    public override ElementReader? Nested() => null;

    public override bool Read()
    {
        var lexer = new ClearTextLexer(data.Span, _position);
        ClearTextToken name;
        do
        {
            if (!lexer.Next(out name))
            {
                _position = data.Length;
                return false;
            }
        }
        while (name.Kind != TokenKind.Word); // an empty statement, or what is left of a damaged one

        ElementName = Normalize(data.Span.Slice(name.Start, name.Length));
        var tokens = new List<ClearTextToken>();
        var terminated = false;
        while (lexer.Next(out var token))
        {
            if (token.Kind == TokenKind.Terminator)
            {
                terminated = true;
                break;
            }

            tokens.Add(token);
        }

        Truncated |= !terminated;
        _position = lexer.Position;
        if (!Names.TryGetValue(ElementName, out var code))
        {
            code = Unknown;
        }

        Code = code & 0xFFFF;
        Parameters = new ClearTextParameterReader(data, tokens, format, (code & IncrementalFlag) != 0);
        return true;
    }

    /// <summary>Upper case and without the null characters "_" and "$", which may stand anywhere in a name or a number.</summary>
    public static string Normalize(ReadOnlySpan<byte> word)
    {
        var builder = new StringBuilder(word.Length);
        foreach (var b in word)
        {
            if (b is not ((byte)'_' or (byte)'$'))
            {
                builder.Append(char.ToUpperInvariant((char)b));
            }
        }

        return builder.ToString();
    }

    private static FrozenDictionary<string, int> BuildNames()
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        Add(ElementCode.BeginMetafile, "BEGMF ENDMF BEGPIC BEGPICBODY ENDPIC BEGSEG ENDSEG BEGFIGURE ENDFIGURE");
        Add(
            ElementCode.BeginProtectionRegion,
            "BEGPROTREGION ENDPROTREGION BEGCOMPOLINE ENDCOMPOLINE BEGCOMPOTEXTPATH ENDCOMPOTEXTPATH BEGTILEARRAY ENDTILEARRAY BEGAPS BEGAPSBODY ENDAPS");
        Add(
            ElementCode.MetafileVersion,
            "MFVERSION MFDESC VDCTYPE INTEGERPREC REALPREC INDEXPREC COLRPREC COLRINDEXPREC MAXCOLRINDEX COLRVALUEEXT MFELEMLIST - FONTLIST "
            + "CHARSETLIST CHARCODING NAMEPREC MAXVDCEXT SEGPRIEXT COLRMODEL COLRCALIB FONTPROP GLYPHMAP SYMBOLLIBLIST PICDIR");
        Add(
            ElementCode.ScalingMode,
            "SCALEMODE COLRMODE LINEWIDTHMODE MARKERSIZEMODE EDGEWIDTHMODE VDCEXT BACKCOLR DEVVP DEVVPMODE DEVVPMAP LINEREP MARKERREP TEXTREP "
            + "FILLREP EDGEREP INTSTYLEMODE LINEEDGETYPEDEF HATCHSTYLEDEF GEOPATDEF APSDIR");
        Add(
            ElementCode.VdcIntegerPrecision,
            "VDCINTEGERPREC VDCREALPREC AUXCOLR TRANSPARENCY CLIPRECT CLIP LINECLIPMODE MARKERCLIPMODE EDGECLIPMODE NEWREGION SAVEPRIMCONT RESPRIMCONT");
        Add(ElementCode.ProtectionRegionIndicator, "PROTREGION GENTEXTPATHMODE MITRELIMIT TRANSPCELLCOLR");
        Add(
            ElementCode.Polyline,
            "LINE DISJTLINE MARKER TEXT RESTRTEXT APNDTEXT POLYGON POLYGONSET CELLARRAY GDP RECT CIRCLE ARC3PT ARC3PTCLOSE ARCCTR ARCCTRCLOSE "
            + "ELLIPSE ELLIPARC ELLIPARCCLOSE ARCCTRREV CONNEDGE HYPERBARC PARABARC NUB NURB POLYBEZIER SYMBOL BITONALTILE TILE");
        Add(
            ElementCode.LineBundleIndex,
            "LINEINDEX LINETYPE LINEWIDTH LINECOLR MARKERINDEX MARKERTYPE MARKERSIZE MARKERCOLR TEXTINDEX TEXTFONTINDEX TEXTPREC CHAREXPAN CHARSPACE "
            + "TEXTCOLR CHARHEIGHT CHARORI TEXTPATH TEXTALIGN CHARSETINDEX ALTCHARSETINDEX FILLINDEX INTSTYLE FILLCOLR HATCHINDEX PATINDEX EDGEINDEX "
            + "EDGETYPE EDGEWIDTH EDGECOLR EDGEVIS FILLREFPT PATTABLE PATSIZE COLRTABLE ASF PICKID LINECAP LINEJOIN LINETYPECONT LINETYPEINITOFFSET "
            + "TEXTSCORETYPE RESTRTEXTTYPE INTERPINT EDGECAP EDGEJOIN EDGETYPECONT EDGETYPEINITOFFSET SYMBOLINDEX SYMBOLCOLR SYMBOLSIZE SYMBOLORI");
        Add(ElementCode.Escape, "ESCAPE");
        Add(ElementCode.Message, "MESSAGE APPLDATA");
        Add(ElementCode.CopySegment, "COPYSEG INHFILTER CLIPINH SEGTRAN SEGHIGHL SEGDISPPRI SEGPICKPRI");
        Add(ElementCode.ApplicationStructureAttribute, "APSATTR");
        names["BEGMFDEFAULTS"] = BeginDefaults;
        names["ENDMFDEFAULTS"] = EndDefaults;
        names["INCRLINE"] = ElementCode.Polyline | IncrementalFlag;
        names["INCRDISJTLINE"] = ElementCode.DisjointPolyline | IncrementalFlag;
        names["INCRMARKER"] = ElementCode.Polymarker | IncrementalFlag;
        names["INCRPOLYGON"] = ElementCode.Polygon | IncrementalFlag;
        names["INCRPOLYGONSET"] = ElementCode.PolygonSet | IncrementalFlag;
        names["INCRSYMBOL"] = ElementCode.Polysymbol | IncrementalFlag;
        return names.ToFrozenDictionary(StringComparer.Ordinal);

        void Add(int first, string words)
        {
            foreach (var word in words.Split(' '))
            {
                names[word] = first++;
            }
        }
    }
}

internal enum TokenKind : byte
{
    Word,
    String,
    Open,
    Close,
    Terminator,
}

internal readonly record struct ClearTextToken(TokenKind Kind, int Start, int Length);

internal ref struct ClearTextLexer(ReadOnlySpan<byte> data, int position)
{
    private readonly ReadOnlySpan<byte> _data = data;

    public int Position { get; private set; } = position;

    public bool Next(out ClearTextToken token)
    {
        while (Position < _data.Length)
        {
            var c = _data[Position];
            switch (c)
            {
                case (byte)'%':
                    var end = _data[(Position + 1)..].IndexOf((byte)'%');
                    Position = end < 0 ? _data.Length : Position + end + 2;
                    continue;
                case (byte)';' or (byte)'/':
                    token = new ClearTextToken(TokenKind.Terminator, Position++, 1);
                    return true;
                case (byte)'(':
                    token = new ClearTextToken(TokenKind.Open, Position++, 1);
                    return true;
                case (byte)')':
                    token = new ClearTextToken(TokenKind.Close, Position++, 1);
                    return true;
                case (byte)'\'' or (byte)'"':
                    token = Quoted(c);
                    return true;
                case <= (byte)' ' or (byte)',' or >= 127:
                    Position++;
                    continue;
                default:
                    var start = Position;
                    while (Position < _data.Length && _data[Position] is > (byte)' ' and < 127 and not ((byte)'%' or (byte)';' or (byte)'/' or (byte)'('
                               or (byte)')' or (byte)'\'' or (byte)'"' or (byte)','))
                    {
                        Position++;
                    }

                    token = new ClearTextToken(TokenKind.Word, start, Position - start);
                    return true;
            }
        }

        token = default;
        return false;
    }

    // The delimiter is written twice to stand for itself.
    private ClearTextToken Quoted(byte delimiter)
    {
        var start = ++Position;
        while (Position < _data.Length)
        {
            if (_data[Position] == delimiter)
            {
                if (Position + 1 < _data.Length && _data[Position + 1] == delimiter)
                {
                    Position += 2;
                    continue;
                }

                return new ClearTextToken(TokenKind.String, start, Position++ - start);
            }

            Position++;
        }

        return new ClearTextToken(TokenKind.String, start, _data.Length - start);
    }
}

internal sealed class ClearTextParameterReader : ParameterReader
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly List<ClearTextToken> _tokens;
    private readonly NumberFormat _format;
    private int _next;

    public ClearTextParameterReader(ReadOnlyMemory<byte> data, List<ClearTextToken> tokens, NumberFormat format, bool incremental)
    {
        _data = data;
        _tokens = tokens;
        _format = format;
        Incremental = incremental;
    }

    public override bool HasMore
    {
        get
        {
            while (_next < _tokens.Count && _tokens[_next].Kind is TokenKind.Open or TokenKind.Close)
            {
                _next++;
            }

            return _next < _tokens.Count;
        }
    }

    public override int Integer()
    {
        var value = Number();
        return value is >= int.MinValue and <= int.MaxValue ? (int)Math.Round(value) : throw new ParameterException("An integer is out of range.");
    }

    public override int Index() => Integer();

    public override int Name() => Integer();

    public override int Enum(string[] words)
    {
        var word = ClearTextElementReader.Normalize(Word());
        var index = Array.IndexOf(words, word);
        return index >= 0 ? index : throw new ParameterException($"\"{word}\" is not one of {string.Join(", ", words)}.");
    }

    public override double Real() => Number();

    public override double FloatingReal() => Number();

    public override double Vdc() => Number();

    public override double ViewportCoordinate(bool isFraction) => Number();

    public override ColourSpec IndexedColour() => ColourSpec.FromIndex(Math.Max(0, Integer()));

    public override ColourSpec DirectColour() => new(false, 0, Component(), Component(), Component(), _format.ColourComponents == 4 ? Component() : 0);

    private uint Component() => (uint)Math.Clamp(Number(), 0, uint.MaxValue);

    public override byte[] String()
    {
        if (!HasMore || _tokens[_next].Kind != TokenKind.String)
        {
            throw new ParameterException("A string is missing.");
        }

        var token = _tokens[_next++];
        var raw = _data.Span.Slice(token.Start, token.Length);
        var delimiter = _data.Span[token.Start - 1];
        if (raw.IndexOf(delimiter) < 0)
        {
            return raw.ToArray();
        }

        var text = new List<byte>(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            text.Add(raw[i]);
            if (raw[i] == delimiter)
            {
                i++;
            }
        }

        return [.. text];
    }

    public override List<SdrMember> Record() => Members(String(), 0);

    private List<SdrMember> Members(byte[] record, int depth)
    {
        var tokens = new List<ClearTextToken>();
        var lexer = new ClearTextLexer(record, 0);
        while (lexer.Next(out var token))
        {
            tokens.Add(token);
        }

        var members = new List<SdrMember>();
        var reader = new ClearTextParameterReader(record, tokens, _format, false);
        try
        {
            while (reader.HasMore)
            {
                var member = new SdrMember(reader.Integer(), [], []);
                var count = reader.Integer();
                members.Add(member);
                for (var i = 0; i < count && reader.HasMore; i++)
                {
                    if (member.Type is 13 or 14)
                    {
                        member.Strings.Add(reader.String());
                    }
                    else if (member.Type == 1)
                    {
                        var nested = reader.String();
                        if (depth < 8)
                        {
                            foreach (var inner in Members(nested, depth + 1))
                            {
                                member.Strings.AddRange(inner.Strings);
                                member.Numbers.AddRange(inner.Numbers);
                            }
                        }
                    }
                    else
                    {
                        member.Numbers.Add(reader.Number());
                    }
                }
            }
        }
        catch (ParameterException)
        {
            // A record cut short keeps the members read so far.
        }

        return members;
    }

    public override byte[] Bitstream()
    {
        var bytes = new List<byte>();
        var high = -1;
        while (HasMore)
        {
            foreach (var c in Word())
            {
                if (c is (byte)'_' or (byte)'$')
                {
                    continue;
                }

                var digit = char.IsAsciiHexDigit((char)c) ? Convert.ToInt32(((char)c).ToString(), 16) : throw new ParameterException("A bitstream holds a character that is not a hexadecimal digit.");
                if (high < 0)
                {
                    high = digit;
                }
                else
                {
                    bytes.Add((byte)((high << 4) | digit));
                    high = -1;
                }
            }
        }

        if (high >= 0)
        {
            bytes.Add((byte)(high << 4));
        }

        return [.. bytes];
    }

    // Here the precision is the largest value, and does not change how the numbers are written. Tile data is packed bits in both encodings,
    // so there it becomes a number of bits.
    public override int LocalColourPrecision()
    {
        var maximum = Number();
        return maximum <= 0 ? 0 : maximum <= 1 ? 1 : maximum <= 3 ? 2 : maximum <= 15 ? 4 : maximum <= 255 ? 8 : maximum <= 65535 ? 16 : 32;
    }

    public override void Cells(Action<int, ColourSpec> set, int nx, int ny, int precision, bool hasRepresentationMode, CancellationToken token)
    {
        ColourSpec last = default;
        for (var y = 0; y < ny; y++)
        {
            token.ThrowIfCancellationRequested();
            while (_next < _tokens.Count && _tokens[_next].Kind == TokenKind.Close)
            {
                _next++;
            }

            // Parentheses delimit a row, which may then be shorter than nx.
            var delimited = _next < _tokens.Count && _tokens[_next].Kind == TokenKind.Open;
            if (delimited)
            {
                _next++;
            }

            var x = 0;
            while (x < nx && _next < _tokens.Count && !(delimited && _tokens[_next].Kind == TokenKind.Close))
            {
                if (!HasMore)
                {
                    break;
                }

                last = Colour(_format);
                set((y * nx) + x++, last);
            }

            while (x < nx)
            {
                set((y * nx) + x++, last);
            }
        }
    }

    // Precisions are ranges here ("INTEGERPREC -32767,32767") and nothing that follows is written differently because of them.
    public override void ReadRealPrecision(NumberFormat format, bool vdc)
    {
        _ = Number();
        _ = Number();
        _ = Number();
    }

    public override void ReadPrecision(NumberFormat format, int elementCode) => _ = Number();

    private ReadOnlySpan<byte> Word()
    {
        if (!HasMore || _tokens[_next].Kind != TokenKind.Word)
        {
            throw new ParameterException("The element ends before its parameters do.");
        }

        var token = _tokens[_next++];
        return _data.Span.Slice(token.Start, token.Length);
    }

    private double Number()
    {
        var word = Word();
        Span<byte> digits = stackalloc byte[64];
        var length = 0;
        foreach (var c in word)
        {
            if (c is (byte)'_' or (byte)'$')
            {
                continue;
            }

            if (length == digits.Length)
            {
                throw new ParameterException("A number is too long.");
            }

            digits[length++] = c;
        }

        ReadOnlySpan<byte> number = digits[..length];
        var hash = number.IndexOf((byte)'#');
        if (hash > 0)
        {
            return Based(number, hash);
        }

        if (number.Length > 1 && number[0] == '+')
        {
            number = number[1..];
        }

        if (Utf8Parser.TryParse(number, out double value, out var used) && used == number.Length && double.IsFinite(value))
        {
            return value;
        }

        throw new ParameterException($"\"{Encoding.ASCII.GetString(word)}\" is not a number.");
    }

    // "16#FF", "-2#1010".
    private static double Based(ReadOnlySpan<byte> number, int hash)
    {
        var prefix = number[..hash];
        var negative = prefix[0] == '-';
        if (prefix[0] is (byte)'-' or (byte)'+')
        {
            prefix = prefix[1..];
        }

        if (!Utf8Parser.TryParse(prefix, out int radix, out var used) || used != prefix.Length || radix is < 2 or > 16)
        {
            throw new ParameterException("A number has an invalid base.");
        }

        double value = 0;
        foreach (var c in number[(hash + 1)..])
        {
            var digit = char.IsAsciiHexDigit((char)c) ? Convert.ToInt32(((char)c).ToString(), 16) : 99;
            if (digit >= radix)
            {
                throw new ParameterException("A number has a digit its base does not have.");
            }

            value = (value * radix) + digit;
        }

        return negative ? -value : value;
    }
}
