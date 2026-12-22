using XRay.PS.Fonts;
using XRay.PS.Internal;
using XRay.PS.Rendering;

namespace XRay.PS.PostScript;

/// <summary>A glyph of a font the interpreter supplies, as the program finds it in the font's
/// CharStrings dictionary: a program may copy the dictionary, or put it into a font of its own.</summary>
internal sealed record BuiltInGlyph(FontResource Font, string Name);

/// <summary>What the text operators read from a font dictionary (PLRM 5.2). The dictionary stays the
/// font: a program re-encodes, copies and extends it, and what it changes takes effect.</summary>
internal sealed class LoadedFont
{
    public required PsDict Dict { get; init; }

    /// <summary>The FontType; for a CID font 9, 10 or 11 as its CIDFontType is 0, 1 or 2,
    /// and 10 as well for CIDFontType 4, whose glyphs are bitmaps drawn by a procedure.</summary>
    public required int Type { get; init; }

    /// <summary>From the coordinates glyphs are measured in to user space, for an em of 1.</summary>
    public required Matrix EmMatrix { get; init; }

    public required object? MatrixSource { get; init; }

    public PsDict? CharStrings { get; init; }

    public FontProgramSource? Program { get; init; }

    public bool IsCid => Type is >= 9 and <= 11;

    /// <summary>The name <c>Encoding</c> gives a character code.</summary>
    public string NameOf(int code)
    {
        IReadOnlyList<object?>? names = Dict.Get("Encoding") switch
        {
            PsArray array => array.Items,
            PsProcedure procedure => procedure.Items,
            _ => null,
        };
        return names is null || code < 0 || code >= names.Count
            ? ".notdef"
            : names[code] switch { PsName name => name.Value, string text => text, _ => ".notdef" };
    }

    /// <summary>A text-space vector for one in glyph space of an em of 1.</summary>
    public (double X, double Y) Vector(double x, double y) =>
        (EmMatrix.A * x + EmMatrix.C * y, EmMatrix.B * x + EmMatrix.D * y);
}

/// <summary>The glyphs a font dictionary describes itself: Type 1 and Type 2 charstrings, or the
/// TrueType tables of a Type 42 font.</summary>
internal sealed class FontProgramSource
{
    private readonly PsDict _dict;
    private readonly int _type;
    private readonly CompactFont? _compact;
    private readonly CharStringContext? _context;
    private readonly int _seed;
    private SfntFont? _sfnt;

    public ProgramFont Glyphs { get; }

    public CompactFont? Compact => _compact;

    public FontProgramSource(PsDict dict, int type, Func<string, int, ProgramFont> register)
    {
        _dict = dict;
        _type = type;
        double units = 1000.0;
        // The font may first be shown scaled; the matrix that says the units is that of the font as
        // it was defined, which the copies made by scalefont and makefont still refer to.
        var defined = (dict.Get("FID") as PsFontId)?.Id as PsDict ?? dict;
        if (PsFonts.MatrixOf(defined.Get("FontMatrix")) is { } matrix && Math.Abs(matrix.D) is > 1.0 / 4500 and < 1.0 / 250)
            units = 1.0 / Math.Abs(matrix.D);
        if (dict.Get(PsFonts.CompactFontKey) is CompactFont compact)
        {
            _compact = compact;
        }
        else if (type is 1 or 2 or 9)
        {
            var owner = dict.Get("Private") as PsDict;
            _seed = owner?.Get("lenIV") is { } seed && PsOps.IsNumeric(seed) ? (int)Math.Clamp(PsOps.ToDouble(seed), -1, 1000) : 4;
            _context = Context(owner, _seed, dict.Get("CharStrings") as PsDict);
        }
        else
        {
            _sfnt = SfntFont.Read(dict);
            units = _sfnt?.UnitsPerEm ?? 1000;
        }
        string name = PsFonts.TextOf(dict.Get("FontName") ?? dict.Get("CIDFontName")) ?? "Font";
        Glyphs = register(name, (int)Math.Round(units));
    }

    private static CharStringContext Context(PsDict? owner, int seed, PsDict? charStrings)
    {
        ReadOnlyMemory<byte>? Subroutine(int index) =>
            (owner?.Get("Subrs") as PsArray)?.Items is { } items && index >= 0 && index < items.Count && items[index] is PsString code ? Decrypt(code, seed) : null;
        ReadOnlyMemory<byte>? Standard(int code) =>
            Encodings.Standard.TryGetValue(code, out string? name) && charStrings?.Get(name) is PsString glyph ? Decrypt(glyph, seed) : null;
        return new CharStringContext(Subroutine, null, Standard);
    }

    private static ReadOnlyMemory<byte> Decrypt(PsString code, int seed)
    {
        if (seed < 0)
            return code.Value;
        byte[] plain = Type1Parser.DecryptCharstring(code.Span);
        return plain.Length > seed ? plain.AsMemory(seed) : ReadOnlyMemory<byte>.Empty;
    }

    /// <summary>The glyph a CharStrings entry, or a character identifier, stands for.</summary>
    public ProgramFont.Glyph? Find(object name, object? description, Func<string?> text)
    {
        switch (description)
        {
            case PsString code when _compact is null && _context is not null:
                return Glyphs.Get((name, (object)code), text(), () => CharStrings.Draw(Decrypt(code, _seed).Span, _type == 2, _context, Glyphs.UnitsPerEm));
            case long index when _compact is not null:
                return Glyphs.Get((name, (object)index), text(), () => _compact.Draw((int)Math.Clamp(index, -1, int.MaxValue)));
            case long or int or double when _sfnt is not null:
                int gid = (int)Math.Clamp(PsOps.ToDouble(description), 0, 65535);
                return Glyphs.Get((name, (object)gid), text(), () => DrawSfnt(gid));
            default:
                return null;
        }
    }

    // A program may go on adding glyphs to a font it has already defined, by writing into the
    // strings of sfnts, so a glyph that is not there is looked for again.
    private GlyphShape DrawSfnt(int gid)
    {
        var shape = _sfnt!.Draw(gid);
        if (shape.Contours.Count == 0 && _sfnt.IsStale(_dict))
        {
            _sfnt = SfntFont.Read(_dict) ?? _sfnt;
            shape = _sfnt.Draw(gid);
        }
        return shape;
    }

    /// <summary>The glyph index the font's own character map gives a character.</summary>
    public int? IndexOf(int character) => _sfnt?.IndexOf(character);

    // --- CIDFontType 0 (Technical Note 5014) ---

    /// <summary>The charstring of a character identifier in a CIDFontType 0 font, with the font
    /// dictionary (a member of FDArray) it belongs to.</summary>
    public static (PsDict Owner, PsString Code)? CidGlyph(PsDict dict, long cid)
    {
        int Number(string key, int fallback) => dict.Get(key) is { } value && PsOps.IsNumeric(value) ? (int)Math.Clamp(PsOps.ToDouble(value), 0, int.MaxValue) : fallback;
        if (dict.Get("FDArray") is not PsArray owners || cid < 0)
            return null;
        int selectBytes = Number("FDBytes", 0), offsetBytes = Number("GDBytes", 0);
        PsString? code = null;
        int select = 0;
        if (SfntFont.DirectoryEntry(dict, (int)Math.Min(cid, int.MaxValue)) is { } entry)
        {
            for (int i = 0; i < Math.Min(selectBytes, entry.Length); i++)
                select = select << 8 | entry.Span[i];
            code = entry.Length > selectBytes ? entry.Slice(selectBytes, entry.Length - selectBytes) : null;
        }
        else if (GlyphData(dict) is { } data && selectBytes <= 4 && offsetBytes is > 0 and <= 4 && cid < Number("CIDCount", 0))
        {
            long at = Number("CIDMapOffset", 0) + cid * (selectBytes + offsetBytes);
            if (at + 2L * (selectBytes + offsetBytes) > data.Length)
                return null;
            uint Read(long from, int count)
            {
                uint value = 0;
                for (int i = 0; i < count; i++)
                    value = value << 8 | data.Span[(int)from + i];
                return value;
            }
            select = (int)Read(at, selectBytes);
            uint start = Read(at + selectBytes, offsetBytes), end = Read(at + 2 * selectBytes + offsetBytes, offsetBytes);
            if (end > start && end <= data.Length)
                code = data.Slice((int)start, (int)(end - start));
        }
        return code is not null && select >= 0 && select < owners.Items.Count && owners.Items[select] is PsDict owner ? (owner, code) : null;
    }

    private static PsString? GlyphData(PsDict dict) => dict.Get("GlyphData") switch
    {
        PsString single => single,
        PsArray { Items: [PsString only] } => only,
        _ => null,
    };

    /// <summary>Subroutines of a CIDFontType 0 font lie in its glyph data, by offset.</summary>
    public static CharStringContext CidContext(PsDict dict, PsDict owner, out int seed)
    {
        var own = owner.Get("Private") as PsDict;
        int Number(string key) => own?.Get(key) is { } value && PsOps.IsNumeric(value) ? (int)Math.Clamp(PsOps.ToDouble(value), -1, int.MaxValue) : 0;
        int length = own?.Get("lenIV") is null ? 4 : Number("lenIV");
        seed = length;
        if (own?.Get("Subrs") is PsArray)
            return Context(own, length, null);
        var data = GlyphData(dict);
        int map = Number("SubrMapOffset"), width = Number("SDBytes"), count = Number("SubrCount");
        return new CharStringContext(index =>
        {
            long at = map + (long)index * width;
            if (data is null || map < 0 || index < 0 || index >= count || width is < 1 or > 4 || at + 2 * width > data.Length)
                return null;
            uint start = 0, end = 0;
            for (int i = 0; i < width; i++)
            {
                start = start << 8 | data.Span[(int)at + i];
                end = end << 8 | data.Span[(int)at + width + i];
            }
            return end > start && end <= data.Length ? Decrypt(data.Slice((int)start, (int)(end - start)), length) : null;
        });
    }

    public ProgramFont.Glyph? FindCid(long cid, Func<string?> text)
    {
        if (_compact is not null)
        {
            int gid = _compact.Cids is { } cids ? Array.IndexOf(cids, (int)Math.Min(cid, int.MaxValue)) : (int)Math.Min(cid, int.MaxValue);
            return Glyphs.Get((cid, (object)gid), text(), () => _compact.Draw(gid));
        }
        if (_type == 11)
        {
            int? gid = SfntFont.GlyphOfCid(_dict, cid);
            return gid is null || _sfnt is null ? null : Glyphs.Get((cid, (object)gid.Value), text(), () => DrawSfnt(gid.Value));
        }
        if (CidGlyph(_dict, cid) is not { } found)
            return null;
        return Glyphs.Get((cid, (object)found.Owner), text(), () =>
        {
            var context = CidContext(_dict, found.Owner, out int seed);
            var shape = CharStrings.Draw(Decrypt(found.Code, seed).Span, false, context, Glyphs.UnitsPerEm);
            // The members of FDArray have a FontMatrix of their own, under the CID font's.
            if (PsFonts.MatrixOf(found.Owner.Get("FontMatrix")) is not { } own || _dict.Get("FontMatrix") is null)
                return shape;
            double units = PsFonts.MatrixOf(_dict.Get("FontMatrix")) is { D: > 0.5 } ? 1000.0 : 1.0;
            var m = new Matrix(own.A * units, own.B * units, own.C * units, own.D * units, own.E * units, own.F * units);
            return shape with
            {
                Contours = shape.Contours.ConvertAll(c => c.ConvertAll(p => new GlyphPoint(m.A * p.X + m.C * p.Y + m.E, m.B * p.X + m.D * p.Y + m.F, p.OnCurve))),
                AdvanceX = shape.AdvanceX * m.A,
            };
        });
    }
}

/// <summary>The TrueType tables of a Type 42 font or CIDFontType 2 font (Technical Note 5012): the
/// strings of its sfnts array, and its GlyphDirectory when it is downloaded glyph by glyph.</summary>
internal sealed class SfntFont
{
    private readonly byte[] _data;
    private readonly TrueTypeFont _font;
    private readonly PsDict _dict;
    private readonly int _metricsBytes;

    private SfntFont(byte[] data, TrueTypeFont font, PsDict dict, int metricsBytes)
    {
        _data = data;
        _font = font;
        _dict = dict;
        _metricsBytes = metricsBytes;
    }

    public int UnitsPerEm => _font.UnitsPerEm > 0 ? _font.UnitsPerEm : 1000;

    public static SfntFont? Read(PsDict dict)
    {
        if (Join(dict) is not { } data)
            return null;
        int metrics = dict.Get("MetricsCount") is { } count && PsOps.IsNumeric(count) ? (int)Math.Clamp(PsOps.ToDouble(count), 0, 4) * 2 : 0;
        try
        {
            Func<int, byte[]?>? source = dict.Get("GlyphDirectory") is PsDict or PsArray
                ? gid => DirectoryEntry(dict, gid) is { } entry ? entry.Value.AsSpan(Math.Min(metrics, entry.Length)).ToArray() : []
                : null;
            return new SfntFont(data, new TrueTypeFont(data, source), dict, metrics);
        }
        catch (Exception exc) when (exc is not (OperationCanceledException or PsResourceLimitError))
        {
            return null;
        }
    }

    public bool IsStale(PsDict dict) => Join(dict) is { } now && !now.AsSpan().SequenceEqual(_data);

    // Technical Note 5012, 4.2: a string of odd length ends in a byte that is not part of the font.
    private static byte[]? Join(PsDict dict)
    {
        IReadOnlyList<object?>? strings = dict.Get("sfnts") switch
        {
            PsArray array => array.Items,
            PsProcedure procedure => procedure.Items,
            _ => null,
        };
        if (strings is null)
            return null;
        var data = new MemoryStream();
        foreach (var item in strings)
        {
            if (item is PsString text)
                data.Write(text.Span[..(text.Length & ~1)]);
            else if (item is byte[] bytes)
                data.Write(bytes);
        }
        return data.ToArray();
    }

    internal static PsString? DirectoryEntry(PsDict dict, int gid) => dict.Get("GlyphDirectory") switch
    {
        PsDict entries => entries.Get((long)gid) as PsString,
        PsArray entries when gid >= 0 && gid < entries.Items.Count => entries.Items[gid] as PsString,
        _ => null,
    };

    /// <summary>CIDMap (PLRM 5.11.2): the glyph index of a character identifier.</summary>
    public static int? GlyphOfCid(PsDict dict, long cid)
    {
        int width = dict.Get("GDBytes") is { } bytes && PsOps.IsNumeric(bytes) ? (int)Math.Clamp(PsOps.ToDouble(bytes), 1, 4) : 2;
        switch (dict.Get("CIDMap"))
        {
            case PsDict map:
                return map.Get(cid) is { } mapped && PsOps.IsNumeric(mapped) ? (int)PsOps.ToDouble(mapped) : null;
            case PsString map:
                return FromString(map, cid * width, width);
            case PsArray map:
                long at = cid * width;
                foreach (var item in map.Items)
                {
                    if (item is not PsString part)
                        continue;
                    int length = part.Length / width * width;
                    if (at < length)
                        return FromString(part, at, width);
                    at -= length;
                }
                return null;
            case { } offset when PsOps.IsNumeric(offset):
                return (int)Math.Clamp(cid + PsOps.ToDouble(offset), 0, 65535);
            default:
                return (int)Math.Clamp(cid, 0, 65535);
        }
    }

    private static int? FromString(PsString map, long at, int width)
    {
        if (at < 0 || at + width > map.Length)
            return null;
        int gid = 0;
        for (int i = 0; i < width; i++)
            gid = gid << 8 | map.Span[(int)at + i];
        return gid;
    }

    public int? IndexOf(int character) => _font.Cmap.TryGetValue(character, out int gid) || _font.Cmap.TryGetValue(0xF000 + character, out gid) ? gid : null;

    public GlyphShape Draw(int gid)
    {
        try
        {
            double advance = _metricsBytes >= 2 && DirectoryEntry(_dict, gid) is { Length: >= 2 } entry
                ? entry.Span[0] << 8 | entry.Span[1]
                : _font.HasMetrics ? _font.GlyphAdvance(gid) : UnitsPerEm;
            return new GlyphShape(_font.GlyphOutline(gid), advance);
        }
        catch (Exception exc) when (exc is not (OperationCanceledException or PsResourceLimitError))
        {
            return GlyphShape.Empty;
        }
    }
}

/// <summary>A CMap (PLRM 5.11.4) as its operators build it.</summary>
internal sealed class CMapData
{
    private readonly record struct Range(int Bytes, uint Low, uint High, object? Value, int Font, bool NotDefined);

    private readonly List<(int Bytes, uint Low, uint High)> _codespace = [];
    private readonly List<Range> _ranges = [];
    private readonly Dictionary<(int, uint), Range> _single = [];

    public int CurrentFont { get; set; }

    /// <summary>The two-byte identity mapping, of Identity-H and of a CMap the interpreter does
    /// not have.</summary>
    public static CMapData Identity { get; } = CreateIdentity();

    private static CMapData CreateIdentity()
    {
        var map = new CMapData();
        map._codespace.Add((2, 0, 0xFFFF));
        map._ranges.Add(new Range(2, 0, 0xFFFF, 0L, 0, false));
        return map;
    }

    public void Use(CMapData other)
    {
        _codespace.AddRange(other._codespace);
        _ranges.AddRange(other._ranges);
        foreach (var (key, value) in other._single)
            _single.TryAdd(key, value);
    }

    private static uint Number(PsString code)
    {
        uint value = 0;
        foreach (byte b in code.Span)
            value = value << 8 | b;
        return value;
    }

    public void AddCodespace(PsString low, PsString high) => _codespace.Add((Math.Clamp(low.Length, 1, 4), Number(low), Number(high)));

    public void Add(PsString low, PsString high, object? value, bool notDefined)
    {
        var range = new Range(Math.Clamp(low.Length, 1, 4), Number(low), Number(high), value, CurrentFont, notDefined);
        if (range.Low == range.High && !notDefined)
            _single[(range.Bytes, range.Low)] = range;
        else
            _ranges.Add(range);
    }

    /// <summary>Reads one code at <paramref name="at"/>: how many bytes it takes, the font it
    /// selects and what it maps to (a character identifier, a glyph name or a string).</summary>
    public (uint Code, int Font, object? Value) Read(ReadOnlySpan<byte> text, ref int at)
    {
        uint code = 0;
        int bytes = 0;
        for (int length = 1; length <= 4 && at + length <= text.Length && bytes == 0; length++)
        {
            code = code << 8 | text[at + length - 1];
            // Some producers state two-byte codes and map one-byte ones; Ghostscript goes by the
            // mapping too.
            if (_single.ContainsKey((length, code)) || _ranges.Exists(r => !r.NotDefined && r.Bytes == length && code >= r.Low && code <= r.High))
            {
                bytes = length;
                break;
            }
            foreach (var (size, low, high) in _codespace)
            {
                if (size == length && Inside(code, low, high, size))
                {
                    bytes = length;
                    break;
                }
            }
        }
        if (bytes == 0)
        {
            // Not in the codespace: as many bytes as its shortest code, mapped to nothing.
            bytes = Math.Min(_codespace.Count > 0 ? _codespace.Min(c => c.Bytes) : 1, text.Length - at);
            code = 0;
            for (int i = 0; i < bytes; i++)
                code = code << 8 | text[at + i];
            if (_codespace.Count > 0)
            {
                at += bytes;
                return (code, 0, null);
            }
        }
        at += bytes;
        if (_single.TryGetValue((bytes, code), out var single))
            return (code, single.Font, Mapped(single, 0));
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = _ranges.Count - 1; i >= 0; i--)
            {
                var range = _ranges[i];
                if (range.NotDefined != (pass == 1) || range.Bytes != bytes || code < range.Low || code > range.High)
                    continue;
                long offset = range.NotDefined ? 0 : code - range.Low;
                return (code, range.Font, Mapped(range, offset));
            }
        }
        return (code, 0, null);
    }

    private static object? Mapped(Range range, long offset) => range.Value switch
    {
        long first => first + offset,
        PsArray list => offset < list.Items.Count ? list.Items[(int)offset] : null,
        PsString text when text.Length > 0 => (long)Number(text) + offset,
        _ => range.Value,
    };

    // Every byte of a code lies between the same byte of the range's ends.
    private static bool Inside(uint code, uint low, uint high, int bytes)
    {
        for (int i = 0; i < bytes; i++, code >>= 8, low >>= 8, high >>= 8)
        {
            if ((code & 0xFF) < (low & 0xFF) || (code & 0xFF) > (high & 0xFF))
                return false;
        }
        return true;
    }
}

/// <summary>Font dictionaries: those of the fonts the interpreter supplies, and what the text
/// operators need of any.</summary>
internal static class PsFonts
{
    internal const string CompactFontKey = "__compact_font__";

    private const string StoreKey = "_ps_fonts";

    // What was read from the fonts of a job, by the identity of the dictionaries they are made of.
    private sealed class Store
    {
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<PsDict, LoadedFont> Loaded = new();
        public readonly Dictionary<object, FontProgramSource> Programs = new(ReferenceEqualityComparer.Instance);
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<FontResource, PsDict> Dictionaries = new();
    }

    private static Store StoreOf(PsExecutionContext ctx)
    {
        if (ctx.Extras.TryGetValue(StoreKey, out var value) && value is Store store)
            return store;
        store = new Store();
        ctx.Extras[StoreKey] = store;
        return store;
    }

    /// <summary>Lets a context that draws for another (a pattern cell) use the fonts read already.</summary>
    internal static void Share(PsExecutionContext from, PsExecutionContext to) => to.Extras[StoreKey] = StoreOf(from);

    internal static string? TextOf(object? value) => value switch
    {
        PsName name => name.Value,
        string text => text,
        PsString text => text.Text,
        _ => null,
    };

    internal static Matrix? MatrixOf(object? value)
    {
        IReadOnlyList<object?>? items = value switch { PsArray a => a.Items, PsProcedure p => p.Items, _ => null };
        return items is { Count: 6 } && items.All(PsOps.IsNumeric) ? Matrix.FromArray([.. items.Select(PsOps.ToDouble)]) : null;
    }

    internal static PsArray ToArray(Matrix m) => new([m.A, m.B, m.C, m.D, m.E, m.F]);

    /// <summary>The font dictionary of the state's font.</summary>
    internal static PsDict Current(PsExecutionContext ctx)
    {
        var state = ctx.GraphicsStateStack.Peek();
        if (state.FontDict is { } dict)
            return dict;
        if (state.Font is not { } resource)
            throw new PsError("invalidfont", "no current font");
        double size = state.FontSize != 0 ? state.FontSize : 1.0;
        return Transform(Dictionary(ctx, resource), new Matrix(size, 0, 0, size, 0, 0));
    }

    /// <summary><c>makefont</c>: a copy of the font whose FontMatrix is followed by
    /// <paramref name="matrix"/>. The copy shares every other entry.</summary>
    internal static PsDict Transform(PsDict font, Matrix matrix)
    {
        var copy = new PsDict { Capacity = font.Capacity };
        foreach (var (key, value) in font.Items)
            copy.Items[key] = value;
        copy.Items["FontMatrix"] = ToArray(TextOperators.Multiply(matrix, MatrixOf(font.Get("FontMatrix")) ?? new Matrix(0.001, 0, 0, 0.001, 0, 0)));
        return copy;
    }

    internal static LoadedFont Load(PsExecutionContext ctx, PsDict dict)
    {
        var store = StoreOf(ctx);
        var charStrings = dict.Get("CharStrings") as PsDict;
        object? matrix = dict.Get("FontMatrix");
        if (store.Loaded.TryGetValue(dict, out var known) && ReferenceEquals(known.CharStrings, charStrings) && ReferenceEquals(known.MatrixSource, matrix))
            return known;
        int Number(string key, int fallback) => dict.Get(key) is { } value && PsOps.IsNumeric(value) ? (int)Math.Clamp(PsOps.ToDouble(value), -1, 255) : fallback;
        // CIDFontType says what a CID font is; the FontType beside it is the interpreter's to set
        // (PLRM 5.11.1), and some programs write 42 there.
        int type = Number("CIDFontType", -1) is >= 0 and var cidType
            ? cidType == 4 ? 10 : 9 + Math.Clamp(cidType, 0, 2)
            : Number("FontType", 1);
        FontProgramSource? program = null;
        if (dict.Get("CharStrings") is PsDict { } own && own.Items.Values.Any(v => v is not BuiltInGlyph)
            || type is 9 or 11 || dict.Get("sfnts") is not null || dict.Get(CompactFontKey) is not null)
        {
            // Scaled and re-encoded copies share the descriptions of the glyphs, and so their font.
            object identity = dict.Get("GlyphDirectory") ?? dict.Get("sfnts") ?? dict.Get("GlyphData") ?? (object?)charStrings ?? dict;
            if (type is not (0 or 3 or 10) && !store.Programs.TryGetValue(identity, out program))
                store.Programs[identity] = program = new FontProgramSource(dict, type, (name, units) => Register(ctx, name, units));
        }
        var m = MatrixOf(matrix) ?? (type == 42 || type == 11 || type == 0 ? Matrix.Identity : new Matrix(0.001, 0, 0, 0.001, 0, 0));
        // Type 42 glyphs are measured in ems already and drawn ones in the space of their matrix, the
        // others in the units of their program.
        double em = type is 0 or 3 or 10 or 11 or 42 ? 1.0 : program?.Glyphs.UnitsPerEm ?? 1000.0;
        if (type == 9 && m.D > 0.5)
            em = 1.0;
        var loaded = new LoadedFont
        {
            Dict = dict,
            Type = type,
            EmMatrix = new Matrix(m.A * em, m.B * em, m.C * em, m.D * em, m.E, m.F),
            MatrixSource = matrix,
            CharStrings = charStrings,
            Program = program,
        };
        store.Loaded.AddOrUpdate(dict, loaded);
        return loaded;
    }

    // The writers find a font by name, so two different fonts of one name need two; and a font a
    // program brought is not the standard font it may be called after.
    private static ProgramFont Register(PsExecutionContext ctx, string name, int unitsPerEm)
    {
        var resolver = ctx.FontResolver ?? throw new PsUndefinedError("no font resolver");
        string unique = name;
        for (int i = 1; resolver.DefinedFonts.ContainsKey(unique) || FontResolver.IsStandardFont(unique); i++)
            unique = name + "~" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var glyphs = new ProgramFont(unique, unitsPerEm);
        resolver.RegisterDefinedFont(unique, new FontResource(unique, "Type42", glyphs.ProgramUnitsPerEm, Encodings.Standard, FontResource.EmptyWidths, false)
        {
            Glyphs = glyphs,
        });
        return glyphs;
    }

    // --- fonts the interpreter supplies ---

    /// <summary>The dictionary <c>findfont</c> hands out for a font of the interpreter.</summary>
    internal static PsDict Dictionary(PsExecutionContext ctx, FontResource font)
    {
        var store = StoreOf(ctx);
        if (store.Dictionaries.TryGetValue(font, out var known))
            return known;
        var dict = new PsDict { Global = true };
        dict.Items["FontType"] = font.FontType switch { "Type0" => 0L, "Type3" => 3L, _ => 1L };
        dict.Items["FontName"] = new PsName(font.Name, true);
        if (font.FontType == "Type3")
        {
            dict.Items["FontMatrix"] = (font.FontDict?.Get("FontMatrix") as PsArray) ?? ToArray(new Matrix(0.001, 0, 0, 0.001, 0, 0));
            dict.Items["Encoding"] = EncodingArray(font.Encoding);
            dict.Items["FontBBox"] = new PsArray([0L, 0L, 0L, 0L]);
            var procedures = new PsDict();
            foreach (var (name, procedure) in font.CharProcs ?? new Dictionary<object, PsProcedure>())
                procedures.Items[name] = procedure;
            dict.Items["CharProcs"] = procedures;
        }
        else if (font.FontType == "Type0")
        {
            var descendants = font.FdepVector ?? (font.Descendant is { } only ? [only] : []);
            dict.Items["FontMatrix"] = ToArray(Matrix.Identity);
            dict.Items["FMapType"] = (long)(font.FmapType ?? (font.EscChar is null ? 2 : 3));
            dict.Items["Encoding"] = new PsArray([.. (font.FmapEncoding ?? [.. Enumerable.Range(0, descendants.Count)]).Select(v => (object?)(long)v)]);
            dict.Items["FDepVector"] = new PsArray([.. descendants.Select(d => (object?)Dictionary(ctx, d))]);
            if (font.EscChar is { } escape)
                dict.Items["EscChar"] = (long)escape;
        }
        else
        {
            bool italic = font.Name.Contains("Italic", StringComparison.Ordinal) || font.Name.Contains("Oblique", StringComparison.Ordinal);
            var info = new PsDict();
            info.Items["FamilyName"] = PsString.FromText(font.Name.Split('-')[0]);
            info.Items["FullName"] = PsString.FromText(font.Name.Replace('-', ' '));
            info.Items["Weight"] = PsString.FromText(font.Name.Contains("Bold", StringComparison.Ordinal) ? "Bold" : "Medium");
            info.Items["ItalicAngle"] = italic ? -12.0 : 0.0;
            info.Items["isFixedPitch"] = font.Name.StartsWith("Courier", StringComparison.Ordinal);
            info.Items["UnderlinePosition"] = -100.0;
            info.Items["UnderlineThickness"] = 50.0;
            var charStrings = new PsDict { Global = true };
            foreach (string name in NamesOf(ctx, font))
                charStrings.Items[name] = new BuiltInGlyph(font, name);
            var hidden = new PsDict { Global = true };
            hidden.Items["BlueValues"] = new PsArray([]);
            hidden.Items["password"] = 5839L;
            dict.Items["PaintType"] = 0L;
            dict.Items["StrokeWidth"] = 0L;
            dict.Items["FontMatrix"] = ToArray(new Matrix(0.001, 0, 0, 0.001, 0, 0));
            dict.Items["Encoding"] = EncodingArray(font.Encoding);
            dict.Items["FontBBox"] = new PsArray(BoundingBox(font.Name));
            dict.Items["FontInfo"] = info;
            dict.Items["CharStrings"] = charStrings;
            dict.Items["Private"] = hidden;
        }
        dict.Items["FID"] = new PsFontId(dict);
        store.Dictionaries.Add(font, dict);
        return dict;
    }

    private static PsArray EncodingArray(IReadOnlyDictionary<int, string> mapping)
    {
        var names = new List<object?>(256);
        for (int code = 0; code < 256; code++)
            names.Add(new PsName(mapping.TryGetValue(code, out string? name) && name.Length > 0 ? name : ".notdef", true));
        return new PsArray(names);
    }

    // The boxes the metrics files of the standard fonts state.
    private static List<object?> BoundingBox(string name) => name switch
    {
        "Helvetica" => [-166L, -225L, 1000L, 931L],
        "Helvetica-Bold" => [-170L, -228L, 1003L, 962L],
        "Helvetica-Oblique" => [-170L, -225L, 1116L, 931L],
        "Helvetica-BoldOblique" => [-174L, -228L, 1114L, 962L],
        "Times-Bold" => [-168L, -218L, 1000L, 935L],
        "Times-Italic" => [-169L, -217L, 1010L, 883L],
        "Times-BoldItalic" => [-200L, -218L, 996L, 921L],
        "Courier" => [-23L, -250L, 715L, 805L],
        "Courier-Bold" => [-113L, -250L, 749L, 801L],
        "Courier-Oblique" => [-27L, -250L, 849L, 805L],
        "Courier-BoldOblique" => [-57L, -250L, 869L, 801L],
        "Symbol" => [-180L, -293L, 1090L, 1010L],
        "ZapfDingbats" => [-1L, -143L, 981L, 820L],
        _ => [-168L, -218L, 1000L, 898L],
    };

    private static IEnumerable<string> NamesOf(PsExecutionContext ctx, FontResource font)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { ".notdef" };
        names.UnionWith(font.Encoding.Values);
        names.UnionWith(font.GlyphWidths.Keys);
        if (!IsSymbolic(font.Name))
        {
            names.UnionWith(Encodings.Standard.Values);
            names.UnionWith(Encodings.IsoLatin1.Values);
            var outlines = TextOperators.ResolveTtfFont(ctx, font.Name);
            foreach (var (name, text) in GlyphNames.All)
            {
                if (text.Length == 1 && outlines?.HasCode(text[0]) == true)
                    names.Add(name);
            }
        }
        return names;
    }

    /// <summary>True for a font whose characters are not letters: text in it is kept as the
    /// codes of its own encoding.</summary>
    internal static bool IsSymbolic(string name) => name is "Symbol" or "ZapfDingbats" or "Wingdings" or "Webdings";

    internal static IReadOnlyDictionary<int, string> OwnEncoding(string name) => name switch
    {
        "Symbol" => Encodings.Symbol,
        "ZapfDingbats" or "Wingdings" or "Webdings" => Encodings.ZapfDingbats,
        _ => Encodings.Standard,
    };

    private static readonly Dictionary<string, int> SymbolCodes = CodesOf(Encodings.Symbol);
    private static readonly Dictionary<string, int> DingbatCodes = CodesOf(Encodings.ZapfDingbats);

    private static Dictionary<string, int> CodesOf(IReadOnlyDictionary<int, string> encoding)
    {
        var codes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (code, name) in encoding.OrderBy(e => e.Key))
            codes.TryAdd(name, code);
        return codes;
    }

    /// <summary>The character that shows a glyph of an interpreter font, and its advance in
    /// thousandths of an em; the character is null for a glyph the font does not have.</summary>
    internal static (string? Character, double Advance) Describe(FontResource font, string name)
    {
        if (IsSymbolic(font.Name))
        {
            var codes = font.Name == "Symbol" ? SymbolCodes : DingbatCodes;
            if (!codes.TryGetValue(name, out int code) || name == ".notdef")
                return (null, 250.0);
            var table = font.Name == "Symbol" ? StandardMetrics.Symbol : StandardMetrics.Dingbats;
            return (Py.Chr(code), table[code - 32]);
        }
        string? character = name == ".notdef" ? null : TextOperators.GlyphNameToUnicode(name);
        if (character is { Length: 0 })
            character = null;
        double units = Math.Max(1, font.UnitsPerEm);
        double width = 0;
        if (character is not null && (font.GlyphWidths.TryGetValue(name, out width)
            || Py.Len(character) == 1 && font.CodeWidths is not null && font.CodeWidths.TryGetValue(Py.Ord(character), out width)) && width > 0)
            return (character, width * 1000.0 / units);
        if (font.GlyphWidths.TryGetValue("space", out width) && width > 0)
            return (character, width * 1000.0 / units);
        return (character, font.Name.StartsWith("Courier", StringComparison.Ordinal) ? 600.0 : 500.0);
    }
}
