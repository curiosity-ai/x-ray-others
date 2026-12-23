using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Fonts.Cff;

/// <summary>
/// Merges subsets of one CFF program (Type 2 charstrings) into one program that holds every glyph any of them shows:
/// CID-keyed, a glyph known by the CID that selects it, for a CIDFontType0 font; or name-keyed, a glyph known by its name, for a
/// simple Type 1 font with a <c>Type1C</c> program.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.9.2 (subset fonts), §9.7.4.2 (a CIDFontType0 program with CIDFont operators maps CIDs to glyphs through its charset;
/// one without them takes the CID as the glyph index) and §9.6.5.2 (a simple Type 1 font selects a glyph by the name its encoding
/// gives the code); §9.9, Table 124 (<c>FontFile3</c> <c>CIDFontType0C</c> and <c>Type1C</c>). Adobe Technical Notes #5176 (CFF:
/// §9 Top DICT, §10 Private DICT, §13 charset, §18 CID-keyed fonts, §19 FDSelect) and #5177 (Type 2 charstrings: §4.7 subroutines,
/// Appendix C <c>endchar</c> accents).
/// </para>
/// <para>
/// Each glyph's charstring is taken with its subroutines inlined (<see cref="CffSubsetter.Reach"/>): subsets of one program may
/// prune or renumber their subroutines differently, so only inlined charstrings compare, and the merged program has no subroutines. A
/// charstring that calls no subroutine is taken as it is, whatever other operators it uses; a subset with a glyph that calls
/// subroutines the walk cannot inline statically (a number computed by arithmetic, say) is refused, and so is one with a glyph that
/// uses the <c>random</c> operator (5177 §4.4), whose value the interpreter draws from the glyph id, which the merged program
/// changes. Glyphs compare by their inlined charstring and by the Font DICT that draws them (its FontMatrix and its Private DICT, which holds the hints and the width base), so two glyphs are the
/// same only when they draw the same outline at the same size. A glyph whose charstring draws nothing (a blank a subset that keeps
/// glyph ids writes for a glyph it left out, or a space) gives way to one that draws something. Every source must agree on the Top
/// DICT FontMatrix and on whether it is CID-keyed. A name-keyed output has one Private DICT, so every source must have the same.
/// It also has one glyph per name, so a name-keyed subset with two glyphs of one name (a charset may repeat a SID) that draw
/// different outlines is refused.
/// </para>
/// <para>
/// A CID-keyed output has Registry <c>Adobe</c>, Ordering <c>Identity</c> (as <see cref="CffSubsetter"/> writes it): a PDF reader
/// takes the character collection from the CIDFont's <c>CIDSystemInfo</c>. Its Font DICTs are the distinct ones the glyphs use.
/// A name-keyed output keeps the first source's Top DICT entries and String INDEX, adds the glyph names it lacks, and has no
/// encoding (the PDF font's <c>Differences</c> name every glyph shown).
/// </para>
/// </remarks>
internal sealed class CffSubsetMerger
{
    private const int OpFontMatrix = CffSubsetter.OpFontMatrix;

    private static readonly Dictionary<string, int> StandardStrings = CreateStandardStrings();

    private readonly bool _cidKeyed;
    private readonly List<(byte[] Matrix, byte[] Private)> _fontDicts = [];
    private readonly Dictionary<string, int> _fontDictIndex = new(StringComparer.Ordinal);
    private readonly SortedDictionary<int, Glyph> _cids = [];
    private readonly Dictionary<string, Glyph> _names = new(StringComparer.Ordinal);
    private readonly List<string> _nameOrder = [];
    private Template? _template;

    private CffSubsetMerger(bool cidKeyed) => _cidKeyed = cidKeyed;

    /// <summary>Gets the CIDs the programs accepted show, ascending (a CID-keyed merger).</summary>
    public IEnumerable<int> Cids => _cids.Keys;

    /// <summary>Gets the glyph names the programs accepted show, in the order first shown (a name-keyed merger).</summary>
    public IReadOnlyList<string> Names => _nameOrder;

    /// <summary>A merger whose output is CID-keyed, for CIDFontType0 fonts.</summary>
    public static CffSubsetMerger CidKeyed() => new(cidKeyed: true);

    /// <summary>A merger whose output is name-keyed, for simple Type 1 fonts.</summary>
    public static CffSubsetMerger NameKeyed() => new(cidKeyed: false);

    /// <summary>Opens a CFF program as a source, or says why it cannot be merged.</summary>
    /// <param name="program">The bare CFF program.</param>
    /// <param name="refusal">Why it cannot be merged, or <see langword="null"/>.</param>
    /// <returns>The source, or <see langword="null"/>.</returns>
    public static CffMergeSource? Open(ReadOnlyMemory<byte> program, out string? refusal)
    {
        if (CffFont.Read(program, new FontProgramContext()) is not { OutlinesUnsupported: null } font || font.GlyphCount == 0)
        {
            refusal = "its program is not a usable CFF program with Type 2 charstrings";
            return null;
        }

        ReadOnlySpan<byte> data = font.Data.Span;
        if (CffSubsetter.Overlaps(font.Strings, data) || CffSubsetter.Overlaps(font.GlobalSubrs, data) || CffSubsetter.Overlaps(font.CharStrings, data))
        {
            refusal = "its program has an INDEX whose objects overlap";
            return null;
        }

        CffIndex names = CffIndex.Read(data, data[2], out _);
        CffIndex tops = CffIndex.Read(data, names.End, out _);
        if (tops.Count == 0)
        {
            refusal = "its program has no Top DICT";
            return null;
        }

        List<CffSubsetter.Entry> top = CffSubsetter.ReadDict(tops.Get(data, 0));
        (byte[] Matrix, byte[] Private)[] fontDicts;
        if (font.IsCidKeyed)
        {
            CffIndex fdArray = CffIndex.Read(data, CffSubsetter.Value(top, CffSubsetter.OpFdArray, 0), out DiagnosticCode? problem);
            if (problem is not null || fdArray.Count == 0)
            {
                refusal = "its program has no usable FDArray";
                return null;
            }

            fontDicts = new (byte[], byte[])[fdArray.Count];
            for (int index = 0; index < fdArray.Count; index++)
            {
                ReadOnlySpan<byte> dict = fdArray.Get(data, index);
                List<CffSubsetter.Entry> entries = CffSubsetter.ReadDict(dict);
                fontDicts[index] = (CffSubsetter.Raw(dict, entries.Where(entry => entry.Operator == OpFontMatrix)), PrivateKey(data, entries, font, index));
            }
        }
        else
        {
            var matrix = new List<byte>();
            foreach (double value in (ReadOnlySpan<double>)[font.FontMatrix.A, font.FontMatrix.B, font.FontMatrix.C, font.FontMatrix.D, font.FontMatrix.E, font.FontMatrix.F])
            {
                CffSubsetter.Number(matrix, value);
            }

            matrix.AddRange((ReadOnlySpan<byte>)[12, 7]);
            fontDicts = [([.. matrix], PrivateKey(data, top, font, 0))];
        }

        byte[] topMatrix = font.IsCidKeyed ? CffSubsetter.Raw(tops.Get(data, 0), top.Where(entry => entry.Operator == OpFontMatrix)) : [];
        refusal = null;
        return new CffMergeSource(font, top, tops.Get(data, 0).ToArray(), topMatrix, fontDicts);
    }

    /// <summary>Whether a glyph's charstring draws nothing: only numbers, hints and <c>endchar</c> (a blank or a space).</summary>
    public static bool IsBlank(CffMergeSource source, int glyph) =>
        (uint)glyph >= (uint)source.Font.GlyphCount || DrawsNothing(source.Font.CharStrings.Get(source.Font.Data.Span, glyph));

    /// <summary>
    /// Adds a subset to a CID-keyed merger, unless it is not compatible with those already added or shows a CID with another glyph
    /// than they do.
    /// </summary>
    /// <param name="source">The subset.</param>
    /// <param name="glyphs">Each CID the subset shows, mapped to its glyph id in the subset; an id past the glyph count shows glyph 0.</param>
    /// <param name="refusal">Why the subset was not added, or <see langword="null"/>.</param>
    /// <returns>Whether the subset was added.</returns>
    public bool TryAdd(CffMergeSource source, IReadOnlyDictionary<int, int> glyphs, out string? refusal)
    {
        if (!_cidKeyed)
        {
            throw new InvalidOperationException("A name-keyed merger takes glyph names.");
        }

        if (Prepare(source, out refusal) is not { } state)
        {
            return false;
        }

        var added = new List<(int Cid, Glyph Glyph)>(glyphs.Count);
        foreach ((int cid, int id) in glyphs)
        {
            int glyph = (uint)id < (uint)source.Font.GlyphCount ? id : 0;
            if (Flatten(state, glyph, out refusal) is not { } flat)
            {
                return false;
            }

            if (state.Accents)
            {
                refusal = "a glyph it shows is an endchar accent, which a CID-keyed program cannot draw";
                return false;
            }

            if (_cids.TryGetValue(cid, out Glyph? existing) && !existing.Blank && !flat.Blank && !existing.SameAs(flat))
            {
                refusal = string.Create(CultureInfo.InvariantCulture, $"CID {cid} has another outline than in the subsets it would join");
                return false;
            }

            added.Add((cid, flat));
        }

        Commit(state);
        foreach ((int cid, Glyph glyph) in added)
        {
            if (!_cids.TryGetValue(cid, out Glyph? existing) || (existing.Blank && !glyph.Blank))
            {
                _cids[cid] = glyph;
            }
        }

        refusal = null;
        return true;
    }

    /// <summary>
    /// Adds a subset to a name-keyed merger, unless it is not compatible with those already added or names a glyph that draws
    /// another outline than theirs; the components of the <c>endchar</c> accents its glyphs draw are added too.
    /// </summary>
    /// <param name="source">The subset.</param>
    /// <param name="glyphs">The glyph ids the subset shows.</param>
    /// <param name="refusal">Why the subset was not added, or <see langword="null"/>.</param>
    /// <returns>Whether the subset was added.</returns>
    public bool TryAdd(CffMergeSource source, IEnumerable<int> glyphs, out string? refusal)
    {
        if (_cidKeyed)
        {
            throw new InvalidOperationException("A CID-keyed merger takes CIDs.");
        }

        if (source.Font.IsCidKeyed)
        {
            refusal = "its program is CID-keyed, which a simple font cannot use";
            return false;
        }

        if (Prepare(source, out refusal) is not { } state)
        {
            return false;
        }

        var added = new Dictionary<string, Glyph>(StringComparer.Ordinal);
        var order = new List<string>();
        var pending = new Stack<int>(glyphs);
        var seen = new HashSet<int>();
        while (pending.TryPop(out int glyph))
        {
            if ((uint)glyph >= (uint)source.Font.GlyphCount || !seen.Add(glyph))
            {
                continue;
            }

            if (Flatten(state, glyph, out refusal) is not { } flat)
            {
                return false;
            }

            foreach (int code in state.LastAccents)
            {
                pending.Push(source.Font.GetStandardCodeGlyph(code));
            }

            if (source.Font.GetGlyphName(glyph) is not { } name || (glyph != 0 && name == ".notdef"))
            {
                refusal = string.Create(CultureInfo.InvariantCulture, $"glyph {glyph} of its program has no name");
                return false;
            }

            if (_names.TryGetValue(name, out Glyph? existing) && !existing.Blank && !flat.Blank && !existing.SameAs(flat))
            {
                refusal = $"its glyph /{name} has another outline than in the subsets it would join";
                return false;
            }

            if (glyph == 0)
            {
                // .notdef is the first program's.
                continue;
            }

            // Two glyphs of one subset can carry the same name (a charset that repeats a SID); the merged program keeps one glyph per
            // name, so they must draw the same outline.
            if (added.TryGetValue(name, out Glyph? sibling))
            {
                if (!sibling.Blank && !flat.Blank && !sibling.SameAs(flat))
                {
                    refusal = $"two of its glyphs are named /{name} and draw different outlines";
                    return false;
                }

                if (sibling.Blank && !flat.Blank)
                {
                    added[name] = flat;
                }

                continue;
            }

            added[name] = flat;
            order.Add(name);
        }

        if (_fontDicts.Count > 0 && state.FontDicts.Exists(dict => !_fontDictIndex.ContainsKey(dict)))
        {
            refusal = "its program's Private DICT differs from the other subsets'";
            return false;
        }

        Commit(state);
        foreach (string name in order)
        {
            Glyph glyph = added[name];
            if (!_names.TryGetValue(name, out Glyph? existing))
            {
                _names[name] = glyph;
                _nameOrder.Add(name);
            }
            else if (existing.Blank && !glyph.Blank)
            {
                _names[name] = glyph;
            }
        }

        refusal = null;
        return true;
    }

    /// <summary>
    /// Writes the merged program. CID-keyed: glyph 0 is the first subset's <c>.notdef</c>, then one glyph per CID in ascending order,
    /// the charset giving each its CID. Name-keyed: <c>.notdef</c>, then each glyph in the order first shown.
    /// </summary>
    /// <returns>The program, or <see langword="null"/> when nothing was added or it would hold more than 65535 glyphs.</returns>
    public byte[]? Build()
    {
        if (_template is not { } template)
        {
            return null;
        }

        return _cidKeyed ? BuildCidKeyed(template) : BuildNameKeyed(template);
    }

    /// <summary>A Private DICT key: its bytes but Subrs, then its width values (<see cref="CffSubsetter.PrivateDict"/>).</summary>
    private static byte[] PrivateKey(ReadOnlySpan<byte> data, List<CffSubsetter.Entry> dict, CffFont font, int fontDict)
    {
        CffPrivate values = font.IsCidKeyed ? PrivateOf(font, fontDict) : font.GetPrivate(0);
        return CffSubsetter.PrivateDict(CffSubsetter.PrivateBytes(data, dict), values, subrs: false);
    }

    /// <summary>The Private DICT values of a CID-keyed font's Font DICT: those of the first glyph that uses it.</summary>
    private static CffPrivate PrivateOf(CffFont font, int fontDict)
    {
        for (int glyph = 0; glyph < font.GlyphCount; glyph++)
        {
            if (font.GetFontDict(glyph) == fontDict)
            {
                return font.GetPrivate(glyph);
            }
        }

        return font.GetPrivate(0);
    }

    /// <summary>Whether a charstring draws nothing: it holds only numbers, stem hints, masks and <c>endchar</c>, and no subroutine call.</summary>
    private static bool DrawsNothing(ReadOnlySpan<byte> code)
    {
        int stems = 0;
        int count = 0;
        int position = 0;
        while (position < code.Length)
        {
            byte b0 = code[position];
            if (b0 >= 32 || b0 == 28)
            {
                position += b0 switch
                {
                    28 => 3,
                    <= 246 => 1,
                    <= 254 => 2,
                    _ => 5,
                };
                count++;
                continue;
            }

            position++;
            switch (b0)
            {
                case 1 or 3 or 18 or 23:
                    stems += count / 2;
                    count = 0;
                    break;
                case 19 or 20:
                    stems += count / 2;
                    count = 0;
                    position += (stems + 7) / 8;
                    break;
                case 14:
                    // endchar with four or five operands is an accent, which draws.
                    return count is not (4 or 5);
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a charstring stands alone: it calls no subroutine (5177 §4.7) and no <c>random</c> (§4.4), so it draws the same in any
    /// program with the same Font DICT and at any glyph id; with the StandardEncoding codes of its <c>endchar</c> accent (Appendix C).
    /// <see langword="false"/> as well when the scan cannot tell: a <c>hintmask</c> or <c>endchar</c> reached while an arithmetic,
    /// storage or conditional operator left the number of operands unknown, or a truncated number.
    /// </summary>
    /// <param name="code">The charstring.</param>
    /// <param name="accents">The StandardEncoding codes of its <c>endchar</c> accent, or none.</param>
    /// <param name="random">Whether it stops at a <c>random</c> operator, whose value the interpreter draws from the glyph id.</param>
    private static bool Standalone(ReadOnlySpan<byte> code, out int[] accents, out bool random)
    {
        accents = [];
        random = false;
        int stems = 0;
        int count = 0;
        Span<double> last = stackalloc double[2];
        int position = 0;
        while (position < code.Length)
        {
            byte b0 = code[position];
            if (b0 >= 32 || b0 == 28)
            {
                int size = b0 switch
                {
                    28 => 3,
                    <= 246 => 1,
                    <= 254 => 2,
                    _ => 5,
                };
                if (position + size > code.Length)
                {
                    return false;
                }

                last[0] = last[1];
                last[1] = b0 switch
                {
                    28 => (short)((code[position + 1] << 8) | code[position + 2]),
                    <= 246 => b0 - 139,
                    <= 250 => ((b0 - 247) * 256) + code[position + 1] + 108,
                    <= 254 => (-(b0 - 251) * 256) - code[position + 1] - 108,
                    _ => 0,
                };
                count = count < 0 ? -1 : count + 1;
                position += size;
                continue;
            }

            position++;
            switch (b0)
            {
                case 10 or 29: // callsubr, callgsubr
                    return false;
                case 1 or 3 or 18 or 23: // hstem, vstem, hstemhm, vstemhm
                    if (count < 0)
                    {
                        return false;
                    }

                    stems += count / 2;
                    count = 0;
                    break;
                case 19 or 20: // hintmask, cntrmask: an implicit vstemhm, then one mask bit per stem
                    if (count < 0)
                    {
                        return false;
                    }

                    stems += count / 2;
                    count = 0;
                    position += (stems + 7) / 8;
                    break;
                case 14: // endchar, with an accent: adx ady bchar achar (and the width first)
                    if (count < 0)
                    {
                        return false;
                    }

                    if (count is 4 or 5)
                    {
                        accents = [(int)last[0], (int)last[1]];
                    }

                    return true;
                case 12:
                    int escaped = position < code.Length ? code[position++] : -1;
                    if (escaped == 23)
                    {
                        // random: the interpreter seeds it with the glyph id, so the glyph would draw differently under its merged id.
                        random = true;
                        return false;
                    }

                    // dotsection and the flex operators clear the stack; any other leaves an unknown number of operands.
                    count = escaped is 0 or 34 or 35 or 36 or 37 ? 0 : -1;
                    break;
                default: // path construction clears the stack
                    count = 0;
                    break;
            }
        }

        return true;
    }

    private static Dictionary<string, int> CreateStandardStrings()
    {
        var strings = new Dictionary<string, int>(CffStandardData.Strings.Length, StringComparer.Ordinal);
        for (int sid = 0; sid < CffStandardData.Strings.Length; sid++)
        {
            _ = strings.TryAdd(CffStandardData.Strings[sid], sid);
        }

        return strings;
    }

    /// <summary>Checks a source against the first and prepares to walk its glyphs, or says why it cannot join.</summary>
    private Prepared? Prepare(CffMergeSource source, out string? refusal)
    {
        if (_template is { } template)
        {
            if (template.Cff.Font.IsCidKeyed != source.Font.IsCidKeyed)
            {
                refusal = source.Font.IsCidKeyed ? "its program is CID-keyed and the others' are not" : "its program is not CID-keyed and the others' are";
                return null;
            }

            if (!template.Cff.TopMatrix.AsSpan().SequenceEqual(source.TopMatrix))
            {
                refusal = "its program's FontMatrix differs";
                return null;
            }
        }

        refusal = null;
        return new Prepared(source);
    }

    /// <summary>A glyph's inlined charstring and Font DICT, or <see langword="null"/> when its subroutines cannot be inlined.</summary>
    private static Glyph? Flatten(Prepared state, int glyph, out string? refusal)
    {
        CffMergeSource source = state.Source;

        // A walk of its own per glyph, so a glyph the walk cannot follow does not stop the others from being inlined.
        var reach = new CffSubsetter.Reach(source.Font);
        List<int> accents = reach.Walk(glyph);
        if (reach.All || !reach.Flattened || !reach.Flat.TryGetValue(glyph, out byte[]? flat))
        {
            // A charstring that calls no subroutine needs no inlining, whatever operators it uses (arithmetic included) but random.
            ReadOnlySpan<byte> raw = source.Font.CharStrings.Get(source.Font.Data.Span, glyph);
            if (!Standalone(raw, out int[]? plainAccents, out bool random))
            {
                refusal = random
                    ? "its charstrings use the random operator, which draws differently under another glyph id"
                    : "its charstrings call subroutines the merge cannot inline";
                return null;
            }

            flat = raw.ToArray();
            accents = [.. plainAccents];
        }

        state.LastAccents = [.. accents];
        state.Accents |= accents.Count > 0;

        (byte[] matrix, byte[] privateDict) = source.FontDicts[Math.Min(source.Font.GetFontDict(glyph), source.FontDicts.Length - 1)];
        string key = Convert.ToBase64String(matrix) + "|" + Convert.ToBase64String(privateDict);
        if (!state.FontDicts.Contains(key))
        {
            state.FontDicts.Add(key);
        }

        refusal = null;
        return new Glyph(flat, key, DrawsNothing(flat));
    }

    /// <summary>Records a source's Font DICTs and makes it the template when it is the first.</summary>
    private void Commit(Prepared state)
    {
        _template ??= new Template(state.Source);
        foreach (string key in state.FontDicts)
        {
            if (!_fontDictIndex.ContainsKey(key))
            {
                _fontDictIndex[key] = _fontDicts.Count;
                string[] parts = key.Split('|');
                _fontDicts.Add((Convert.FromBase64String(parts[0]), Convert.FromBase64String(parts[1])));
            }
        }
    }

    private byte[]? BuildCidKeyed(Template template)
    {
        CffMergeSource cff = template.Cff;
        var notdefState = new Prepared(cff);
        if (Flatten(notdefState, 0, out _) is not { } notdef)
        {
            return null;
        }

        Commit(notdefState);
        var glyphs = new List<Glyph> { notdef };
        var order = new List<int> { 0 };
        foreach ((int cid, Glyph glyph) in _cids)
        {
            if (cid == 0)
            {
                glyphs[0] = glyph;
                continue;
            }

            glyphs.Add(glyph);
            order.Add(cid);
        }

        if (glyphs.Count > ushort.MaxValue || _fontDicts.Count > 255)
        {
            return null;
        }

        // Only the Font DICTs a glyph uses, in the order first used.
        var used = new List<int>();
        var renumbered = new Dictionary<int, int>();
        int[] select = new int[glyphs.Count];
        for (int index = 0; index < glyphs.Count; index++)
        {
            int dict = _fontDictIndex[glyphs[index].FontDictKey];
            if (!renumbered.TryGetValue(dict, out int newDict))
            {
                newDict = used.Count;
                renumbered[dict] = newDict;
                used.Add(dict);
            }

            select[index] = newDict;
        }

        byte[] nameIndex = CffSubsetter.Index([Encoding.Latin1.GetBytes(cff.Font.Name ?? "Font")]);
        byte[] stringIndex = CffSubsetter.Index(["Adobe"u8.ToArray(), "Identity"u8.ToArray()]);
        byte[] globalIndex = CffSubsetter.Index([]);
        byte[] charset = CffSubsetter.Charset([.. order]);
        byte[] fdSelect = FdSelect(select);
        byte[] charStrings = CffSubsetter.Index([.. glyphs.Select(glyph => glyph.CharString)]);
        int cidCount = order[^1] + 1;

        byte[] TopDict(int charsetAt, int fdSelectAt, int charStringsAt, int fdArrayAt)
        {
            var dict = new List<byte>();
            CffSubsetter.Int32(dict, 391);
            CffSubsetter.Int32(dict, 392);
            CffSubsetter.Int32(dict, 0);
            dict.AddRange((ReadOnlySpan<byte>)[12, 30]);
            dict.AddRange(CffSubsetter.Raw(cff.TopBytes, cff.Top.Where(entry => CffSubsetter.TopKept.Contains(entry.Operator))));
            dict.AddRange(cff.TopMatrix);
            CffSubsetter.Int32(dict, cidCount);
            dict.AddRange((ReadOnlySpan<byte>)[12, 34]);
            CffSubsetter.Int32(dict, charsetAt);
            dict.Add(CffSubsetter.OpCharset);
            CffSubsetter.Int32(dict, fdSelectAt);
            dict.AddRange((ReadOnlySpan<byte>)[12, 37]);
            CffSubsetter.Int32(dict, charStringsAt);
            dict.Add(CffSubsetter.OpCharStrings);
            CffSubsetter.Int32(dict, fdArrayAt);
            dict.AddRange((ReadOnlySpan<byte>)[12, 36]);
            return [.. dict];
        }

        int topLength = CffSubsetter.Index([TopDict(0, 0, 0, 0)]).Length;
        int charsetAt = 4 + nameIndex.Length + topLength + stringIndex.Length + globalIndex.Length;
        int fdSelectAt = charsetAt + charset.Length;
        int charStringsAt = fdSelectAt + fdSelect.Length;
        int fdArrayAt = charStringsAt + charStrings.Length;
        int fdArrayLength = CffSubsetter.Index([.. used.Select(dict => FontDict(dict, 0, 0))]).Length;
        var fdArrayDicts = new List<byte[]>();
        int privateAt = fdArrayAt + fdArrayLength;
        foreach (int dict in used)
        {
            byte[] privateDict = _fontDicts[dict].Private;
            fdArrayDicts.Add(FontDict(dict, privateDict.Length, privateAt));
            privateAt += privateDict.Length;
        }

        using var output = new MemoryStream();
        output.Write([1, 0, 4, 4]);
        output.Write(nameIndex);
        output.Write(CffSubsetter.Index([TopDict(charsetAt, fdSelectAt, charStringsAt, fdArrayAt)]));
        output.Write(stringIndex);
        output.Write(globalIndex);
        output.Write(charset);
        output.Write(fdSelect);
        output.Write(charStrings);
        output.Write(CffSubsetter.Index(fdArrayDicts));
        foreach (int dict in used)
        {
            output.Write(_fontDicts[dict].Private);
        }

        return output.ToArray();

        byte[] FontDict(int dict, int privateSize, int at)
        {
            var bytes = new List<byte>(_fontDicts[dict].Matrix);
            CffSubsetter.Int32(bytes, privateSize);
            CffSubsetter.Int32(bytes, at);
            bytes.Add(CffSubsetter.OpPrivate);
            return [.. bytes];
        }
    }

    private byte[]? BuildNameKeyed(Template template)
    {
        CffMergeSource cff = template.Cff;
        var notdefState = new Prepared(cff);
        if (Flatten(notdefState, 0, out _) is not { } notdef || _fontDicts.Count != 1 || _nameOrder.Count + 1 > ushort.MaxValue)
        {
            return null;
        }

        ReadOnlySpan<byte> data = cff.Font.Data.Span;
        var strings = new List<byte[]>();
        var custom = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < cff.Font.Strings.Count; index++)
        {
            byte[] text = cff.Font.Strings.Get(data, index).ToArray();
            strings.Add(text);
            _ = custom.TryAdd(Encoding.Latin1.GetString(text), StandardStrings.Count + index);
        }

        var charset = new List<byte> { 0 };
        var glyphs = new List<byte[]> { notdef.CharString };
        foreach (string name in _nameOrder)
        {
            if (!StandardStrings.TryGetValue(name, out int sid) && !custom.TryGetValue(name, out sid))
            {
                sid = StandardStrings.Count + strings.Count;
                custom[name] = sid;
                strings.Add(Encoding.Latin1.GetBytes(name));
            }

            if (sid > ushort.MaxValue)
            {
                return null;
            }

            CffSubsetter.Card16(charset, sid);
            glyphs.Add(_names[name].CharString);
        }

        byte[] nameIndex = CffSubsetter.Index([Encoding.Latin1.GetBytes(cff.Font.Name ?? "Font")]);
        byte[] stringIndex = CffSubsetter.Index(strings);
        byte[] globalIndex = CffSubsetter.Index([]);
        byte[] charStrings = CffSubsetter.Index(glyphs);
        byte[] privateDict = _fontDicts[0].Private;

        byte[] TopDict(int charsetAt, int charStringsAt, int privateAt)
        {
            var dict = new List<byte>(CffSubsetter.Raw(cff.TopBytes, cff.Top.Where(entry => !CffSubsetter.TopDropped.Contains(entry.Operator) && entry.Operator != OpFontMatrix)));
            dict.AddRange(_fontDicts[0].Matrix);
            CffSubsetter.Int32(dict, charsetAt);
            dict.Add(CffSubsetter.OpCharset);
            CffSubsetter.Int32(dict, charStringsAt);
            dict.Add(CffSubsetter.OpCharStrings);
            CffSubsetter.Int32(dict, privateDict.Length);
            CffSubsetter.Int32(dict, privateAt);
            dict.Add(CffSubsetter.OpPrivate);
            return [.. dict];
        }

        int charsetAt = 4 + nameIndex.Length + CffSubsetter.Index([TopDict(0, 0, 0)]).Length + stringIndex.Length + globalIndex.Length;
        int charStringsAt = charsetAt + charset.Count;
        int privateAt = charStringsAt + charStrings.Length;
        using var output = new MemoryStream();
        output.Write([1, 0, 4, 4]);
        output.Write(nameIndex);
        output.Write(CffSubsetter.Index([TopDict(charsetAt, charStringsAt, privateAt)]));
        output.Write(stringIndex);
        output.Write(globalIndex);
        output.Write([.. charset]);
        output.Write(charStrings);
        output.Write(privateDict);
        return output.ToArray();
    }

    /// <summary>A format 3 FDSelect (5176 §19): ranges of glyph ids with their Font DICT, then the sentinel.</summary>
    private static byte[] FdSelect(int[] select)
    {
        var ranges = new List<(int First, int Dict)>();
        for (int index = 0; index < select.Length; index++)
        {
            if (ranges.Count == 0 || ranges[^1].Dict != select[index])
            {
                ranges.Add((index, select[index]));
            }
        }

        var bytes = new List<byte> { 3 };
        CffSubsetter.Card16(bytes, ranges.Count);
        foreach ((int first, int dict) in ranges)
        {
            CffSubsetter.Card16(bytes, first);
            bytes.Add((byte)dict);
        }

        CffSubsetter.Card16(bytes, select.Length);
        return [.. bytes];
    }

    /// <summary>A glyph: its inlined charstring, its Font DICT and whether it draws nothing.</summary>
    private sealed record Glyph(byte[] CharString, string FontDictKey, bool Blank)
    {
        public bool SameAs(Glyph other) =>
            string.Equals(FontDictKey, other.FontDictKey, StringComparison.Ordinal) && CharString.AsSpan().SequenceEqual(other.CharString);
    }

    /// <summary>The first source accepted, whose Top DICT and names the output keeps.</summary>
    private sealed record Template(CffMergeSource Cff);

    /// <summary>A source being added: the Font DICTs its glyphs use and the accents of the glyph last walked.</summary>
    private sealed class Prepared(CffMergeSource source)
    {
        public CffMergeSource Source { get; } = source;

        public List<string> FontDicts { get; } = [];

        public bool Accents { get; set; }

        public int[] LastAccents { get; set; } = [];
    }
}

/// <summary>A CFF program opened for <see cref="CffSubsetMerger"/>: the font, its Top DICT and the key of each Font DICT.</summary>
/// <param name="Font">The parsed program.</param>
/// <param name="Top">The Top DICT's entries.</param>
/// <param name="TopBytes">The Top DICT's bytes.</param>
/// <param name="TopMatrix">The Top DICT's FontMatrix entry (a CID-keyed font's), or empty.</param>
/// <param name="FontDicts">Each Font DICT's FontMatrix entry and Private DICT bytes (one for a name-keyed font).</param>
/// <remarks>Adobe Technical Note #5176 §9, §10 and §18; ISO 32000-2 §9.9.2.</remarks>
internal sealed record CffMergeSource(CffFont Font, List<CffSubsetter.Entry> Top, byte[] TopBytes, byte[] TopMatrix, (byte[] Matrix, byte[] Private)[] FontDicts);
