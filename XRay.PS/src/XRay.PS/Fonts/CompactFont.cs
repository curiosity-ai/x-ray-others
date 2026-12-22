using XRay.PS.Internal;

namespace XRay.PS.Fonts;

/// <summary>A font of a Compact Font Format font set (Adobe Technical Note 5176), as a PostScript
/// program loads one with the FontSetInit procedure set.</summary>
internal sealed class CompactFont
{
    private const int MaxGlyphs = 65535;

    // Any number of fonts and private dictionaries can point at one large index, and each would read it
    // again. A CID font of every glyph with a full set of subroutines has a few hundred thousand entries.
    private sealed class Budget
    {
        private int _left = 4_000_000;

        public void Take(int entries)
        {
            Guard.Check();
            if ((_left -= entries) < 0)
                throw new ArgumentException("too many index entries");
        }
    }

    private readonly byte[] _data;
    private readonly List<(int Start, int End)> _glyphs;
    private readonly List<(int Start, int End)> _globalSubroutines;
    private readonly List<PrivateDict> _privates = [];
    private readonly byte[]? _fontOfGlyph;

    private sealed record PrivateDict(List<(int Start, int End)> Subroutines, double DefaultWidth, double NominalWidth);

    public string Name { get; }

    /// <summary>The glyph names by glyph index; null for a CID-keyed font.</summary>
    public string[]? GlyphNames { get; }

    /// <summary>The character identifiers by glyph index, for a CID-keyed font.</summary>
    public int[]? Cids { get; }

    /// <summary>The encoding: glyph names by code.</summary>
    public IReadOnlyDictionary<int, string> Encoding { get; } = Encodings.Standard;

    public double[] FontMatrix { get; } = [0.001, 0, 0, 0.001, 0, 0];

    public double[] FontBBox { get; } = [0, 0, 0, 0];

    public int GlyphCount => _glyphs.Count;

    private CompactFont(byte[] data, string name, Dictionary<int, double[]> top, List<string> strings, List<(int, int)> globals, Budget budget)
    {
        _data = data;
        Name = name;
        _globalSubroutines = globals;
        _glyphs = ReadIndex(data, (int)One(top, 17, 0), out _, budget);
        if (top.TryGetValue(OpEscape + 7, out var matrix) && matrix.Length == 6)
            FontMatrix = matrix;
        if (top.TryGetValue(5, out var bbox) && bbox.Length == 4)
            FontBBox = bbox;
        int[] charset = ReadCharset((int)One(top, 15, 0), _glyphs.Count);
        if (top.ContainsKey(OpEscape + 30))
        {
            Cids = charset;
            foreach (var (start, end) in ReadIndex(data, (int)One(top, OpEscape + 36, 0), out _, budget))
                _privates.Add(ReadPrivate(ReadDict(data, start, end), budget));
            _fontOfGlyph = ReadFontSelect((int)One(top, OpEscape + 37, 0), _glyphs.Count);
        }
        else
        {
            GlyphNames = [.. charset.Select((sid, gid) => gid == 0 ? ".notdef" : StringOf(sid, strings))];
            _privates.Add(ReadPrivate(top, budget));
            Encoding = ReadEncoding((int)One(top, 16, 0), GlyphNames);
        }
    }

    /// <summary>Reads the fonts of a font set; empty when it is not one.</summary>
    public static List<CompactFont> Read(byte[] data)
    {
        var fonts = new List<CompactFont>();
        var budget = new Budget();
        if (data.Length < 4 || data[0] != 1)
            return fonts;
        try
        {
            var names = ReadIndex(data, data[2], out int at, budget);
            var tops = ReadIndex(data, at, out at, budget);
            var strings = ReadIndex(data, at, out at, budget).ConvertAll(s => Py.Latin1String(data.AsSpan(s.Start, s.End - s.Start)));
            var globals = ReadIndex(data, at, out _, budget);
            for (int i = 0; i < Math.Min(names.Count, tops.Count); i++)
            {
                var (start, end) = names[i];
                fonts.Add(new CompactFont(data, Py.Latin1String(data.AsSpan(start, end - start)), ReadDict(data, tops[i].Start, tops[i].End), strings, globals, budget));
            }
        }
        catch (Exception exc) when (exc is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // A damaged set keeps the fonts read before the damage.
        }
        return fonts;
    }

    /// <summary>Draws the glyph at <paramref name="index"/>.</summary>
    public GlyphShape Draw(int index)
    {
        if (index < 0 || index >= _glyphs.Count)
            return GlyphShape.Empty;
        int select = _fontOfGlyph is not null && index < _fontOfGlyph.Length ? _fontOfGlyph[index] : 0;
        var owner = select < _privates.Count ? _privates[select] : new PrivateDict([], 0, 0);
        double units = FontMatrix[3] != 0 ? 1.0 / Math.Abs(FontMatrix[3]) : 1000.0;
        var context = new CharStringContext(i => Entry(owner.Subroutines, i + Bias(owner.Subroutines.Count)),
            i => Entry(_globalSubroutines, i + Bias(_globalSubroutines.Count)),
            code => GlyphNames is not null && Encodings.Standard.TryGetValue(code, out string? name) && Array.IndexOf(GlyphNames, name) is >= 0 and int gid
                ? Entry(_glyphs, gid) : null,
            owner.DefaultWidth, owner.NominalWidth);
        var (start, end) = _glyphs[index];
        return CharStrings.Draw(_data.AsSpan(start, end - start), true, context, units);
    }

    private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

    private ReadOnlyMemory<byte>? Entry(List<(int Start, int End)> index, int at) =>
        at >= 0 && at < index.Count ? _data.AsMemory(index[at].Start, index[at].End - index[at].Start) : null;

    private const int OpEscape = 1000;

    private static double One(Dictionary<int, double[]> dict, int op, double fallback) =>
        dict.TryGetValue(op, out var values) && values.Length > 0 ? values[^1] : fallback;

    private static List<(int Start, int End)> ReadIndex(byte[] data, int at, out int next, Budget budget)
    {
        var entries = new List<(int, int)>();
        int count = data[at] << 8 | data[at + 1];
        next = at + 2;
        if (count == 0)
            return entries;
        budget.Take(count);
        int size = data[at + 2];
        if (size is < 1 or > 4)
            throw new ArgumentException("invalid offset size");
        int origin = at + 3 + (count + 1) * size - 1;
        int Offset(int i)
        {
            uint value = 0;
            for (int k = 0; k < size; k++)
                value = value << 8 | data[at + 3 + i * size + k];
            return checked(origin + (int)value);
        }
        int start = Offset(0);
        for (int i = 1; i <= count; i++)
        {
            int end = Offset(i);
            if (start < 0 || end < start || end > data.Length)
                throw new ArgumentException("invalid index entry");
            entries.Add((start, end));
            start = end;
        }
        next = start;
        return entries;
    }

    private static Dictionary<int, double[]> ReadDict(byte[] data, int at, int end)
    {
        var dict = new Dictionary<int, double[]>();
        var operands = new List<double>();
        while (at < end)
        {
            int b = data[at++];
            if (b <= 21)
            {
                int op = b == 12 ? OpEscape + data[at++] : b;
                dict[op] = [.. operands];
                operands.Clear();
            }
            else if (b == 28)
            {
                operands.Add((short)(data[at] << 8 | data[at + 1]));
                at += 2;
            }
            else if (b == 29)
            {
                operands.Add(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);
                at += 4;
            }
            else if (b == 30)
            {
                var text = new System.Text.StringBuilder();
                for (bool more = true; more;)
                {
                    int pair = data[at++];
                    foreach (int nibble in (int[])[pair >> 4, pair & 15])
                    {
                        if (nibble == 15)
                        {
                            more = false;
                            break;
                        }
                        text.Append(nibble switch { < 10 => (char)('0' + nibble), 10 => '.', 11 => 'E', 12 => "E-", 14 => '-', _ => "" });
                    }
                }
                operands.Add(double.TryParse(text.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double real) ? real : 0);
            }
            else if (b is >= 32 and <= 246)
                operands.Add(b - 139);
            else if (b is >= 247 and <= 250)
                operands.Add((b - 247) * 256 + data[at++] + 108);
            else if (b is >= 251 and <= 254)
                operands.Add(-(b - 251) * 256 - data[at++] - 108);
            if (operands.Count > 513)
                throw new ArgumentException("too many operands");
        }
        return dict;
    }

    private PrivateDict ReadPrivate(Dictionary<int, double[]> owner, Budget budget)
    {
        if (!owner.TryGetValue(18, out var place) || place.Length < 2)
            return new PrivateDict([], 0, 0);
        int size = (int)place[0], start = (int)place[1];
        if (size < 0 || start < 0 || (long)start + size > _data.Length)
            throw new ArgumentException("invalid private dictionary");
        var dict = ReadDict(_data, start, start + size);
        var subroutines = dict.ContainsKey(19) ? ReadIndex(_data, checked(start + (int)One(dict, 19, 0)), out _, budget) : [];
        return new PrivateDict(subroutines, One(dict, 20, 0), One(dict, 21, 0));
    }

    private int[] ReadCharset(int at, int count)
    {
        var ids = new int[count];
        if (at <= 2)
        {
            // 0 is ISOAdobe, whose string identifiers are the glyph numbers. The two expert sets
            // are not carried.
            for (int i = 0; i < count; i++)
                ids[i] = i;
            return ids;
        }
        int format = _data[at++];
        for (int gid = 1; gid < count;)
        {
            int first = _data[at] << 8 | _data[at + 1];
            at += 2;
            int left = 0;
            if (format == 1)
                left = _data[at++];
            else if (format == 2)
            {
                left = _data[at] << 8 | _data[at + 1];
                at += 2;
            }
            for (int k = 0; k <= left && gid < count; k++)
                ids[gid++] = first + k;
        }
        return ids;
    }

    private IReadOnlyDictionary<int, string> ReadEncoding(int at, string[] names)
    {
        if (at <= 1)
            return Encodings.Standard;
        var encoding = new Dictionary<int, string>();
        int format = _data[at++] & 0x7F;
        int count = _data[at++];
        int gid = 1;
        for (int i = 0; i < count; i++)
        {
            int code = _data[at++];
            int left = format == 1 ? _data[at++] : 0;
            for (int k = 0; k <= left && gid < names.Length; k++)
                encoding[code + k] = names[gid++];
        }
        return encoding;
    }

    private byte[] ReadFontSelect(int at, int count)
    {
        var select = new byte[Math.Min(count, MaxGlyphs)];
        if (_data[at] == 0)
        {
            Array.Copy(_data, at + 1, select, 0, select.Length);
            return select;
        }
        int ranges = _data[at + 1] << 8 | _data[at + 2];
        at += 3;
        for (int i = 0, covered = 0; i < ranges; i++, at += 3)
        {
            // The ranges are in order, so no glyph is in two.
            int first = Math.Max(covered, _data[at] << 8 | _data[at + 1]), next = _data[at + 3] << 8 | _data[at + 4];
            covered = Math.Max(covered, next);
            for (int gid = first; gid < Math.Min(next, select.Length); gid++)
                select[gid] = _data[at + 2];
        }
        return select;
    }

    private static string StringOf(int sid, List<string> strings) =>
        sid < StandardStrings.Length ? StandardStrings[sid] : sid - StandardStrings.Length < strings.Count ? strings[sid - StandardStrings.Length] : ".notdef";

    // Technical Note 5176, appendix A.
    private static readonly string[] StandardStrings = (
        ".notdef space exclam quotedbl numbersign dollar percent ampersand quoteright parenleft parenright asterisk " +
        "plus comma hyphen period slash zero one two three four five six seven eight nine colon semicolon less equal " +
        "greater question at A B C D E F G H I J K L M N O P Q R S T U V W X Y Z bracketleft backslash bracketright " +
        "asciicircum underscore quoteleft a b c d e f g h i j k l m n o p q r s t u v w x y z braceleft bar braceright " +
        "asciitilde exclamdown cent sterling fraction yen florin section currency quotesingle quotedblleft " +
        "guillemotleft guilsinglleft guilsinglright fi fl endash dagger daggerdbl periodcentered paragraph bullet " +
        "quotesinglbase quotedblbase quotedblright guillemotright ellipsis perthousand questiondown grave acute " +
        "circumflex tilde macron breve dotaccent dieresis ring cedilla hungarumlaut ogonek caron emdash AE ordfeminine " +
        "Lslash Oslash OE ordmasculine ae dotlessi lslash oslash oe germandbls onesuperior logicalnot mu trademark Eth " +
        "onehalf plusminus Thorn onequarter divide brokenbar degree thorn threequarters twosuperior registered minus " +
        "eth multiply threesuperior copyright Aacute Acircumflex Adieresis Agrave Aring Atilde Ccedilla Eacute " +
        "Ecircumflex Edieresis Egrave Iacute Icircumflex Idieresis Igrave Ntilde Oacute Ocircumflex Odieresis Ograve " +
        "Otilde Scaron Uacute Ucircumflex Udieresis Ugrave Yacute Ydieresis Zcaron aacute acircumflex adieresis agrave " +
        "aring atilde ccedilla eacute ecircumflex edieresis egrave iacute icircumflex idieresis igrave ntilde oacute " +
        "ocircumflex odieresis ograve otilde scaron uacute ucircumflex udieresis ugrave yacute ydieresis zcaron " +
        "exclamsmall Hungarumlautsmall dollaroldstyle dollarsuperior ampersandsmall Acutesmall parenleftsuperior " +
        "parenrightsuperior twodotenleader onedotenleader zerooldstyle oneoldstyle twooldstyle threeoldstyle " +
        "fouroldstyle fiveoldstyle sixoldstyle sevenoldstyle eightoldstyle nineoldstyle commasuperior " +
        "threequartersemdash periodsuperior questionsmall asuperior bsuperior centsuperior dsuperior esuperior " +
        "isuperior lsuperior msuperior nsuperior osuperior rsuperior ssuperior tsuperior ff ffi ffl parenleftinferior " +
        "parenrightinferior Circumflexsmall hyphensuperior Gravesmall Asmall Bsmall Csmall Dsmall Esmall Fsmall Gsmall " +
        "Hsmall Ismall Jsmall Ksmall Lsmall Msmall Nsmall Osmall Psmall Qsmall Rsmall Ssmall Tsmall Usmall Vsmall " +
        "Wsmall Xsmall Ysmall Zsmall colonmonetary onefitted rupiah Tildesmall exclamdownsmall centoldstyle Lslashsmall " +
        "Scaronsmall Zcaronsmall Dieresissmall Brevesmall Caronsmall Dotaccentsmall Macronsmall figuredash " +
        "hypheninferior Ogoneksmall Ringsmall Cedillasmall questiondownsmall oneeighth threeeighths fiveeighths " +
        "seveneighths onethird twothirds zerosuperior foursuperior fivesuperior sixsuperior sevensuperior eightsuperior " +
        "ninesuperior zeroinferior oneinferior twoinferior threeinferior fourinferior fiveinferior sixinferior " +
        "seveninferior eightinferior nineinferior centinferior dollarinferior periodinferior commainferior Agravesmall " +
        "Aacutesmall Acircumflexsmall Atildesmall Adieresissmall Aringsmall AEsmall Ccedillasmall Egravesmall " +
        "Eacutesmall Ecircumflexsmall Edieresissmall Igravesmall Iacutesmall Icircumflexsmall Idieresissmall Ethsmall " +
        "Ntildesmall Ogravesmall Oacutesmall Ocircumflexsmall Otildesmall Odieresissmall OEsmall Oslashsmall " +
        "Ugravesmall Uacutesmall Ucircumflexsmall Udieresissmall Yacutesmall Thornsmall Ydieresissmall 001.000 001.001 " +
        "001.002 001.003 Black Bold Book Light Medium Regular Roman Semibold").Split(' ');
}
