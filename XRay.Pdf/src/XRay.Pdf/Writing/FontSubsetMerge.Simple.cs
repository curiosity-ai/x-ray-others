using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Fonts.Type1;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>The simple fonts of <see cref="FontSubsetMerge"/>: TrueType and Type 1 subsets merged by one-byte code.</summary>
internal static partial class FontSubsetMerge
{
    private static readonly CosName EncodingType = new("Encoding");

    /// <summary>
    /// The merged objects of a set of simple fonts: the keeper's program, font descriptor, ToUnicode CMap and font dictionary.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §9.6.5.4: a TrueType font is written symbolic (Flags bit 3 set, bit 6 clear, §9.8.2) with no <c>Encoding</c>, so
    /// a code selects its glyph through the program's (3, 0) subtable (0xF000 plus the code) or (1, 0) subtable, which the merged
    /// program carries. §9.6.5.2: a Type 1 font gets an <c>Encoding</c> dictionary whose <c>Differences</c> name the glyph of every
    /// code shown, and a <c>Type1C</c> program (§9.9, Table 124) that has every glyph by that name. In both, <c>Widths</c> give each
    /// code shown its width and the ToUnicode CMap (§9.10.3) its text, so the codes draw, advance and extract as before.
    /// </remarks>
    private static Written? WriteSimple(Context context, SimpleSet cluster)
    {
        var keeper = (SimpleMember)cluster.Members[0];
        byte[]? program = cluster.TrueType is { } trueType ? trueType.Build(identity: false, codes: true)?.Program : cluster.Cff!.Build();
        if (program is null)
        {
            return null;
        }

        var replacements = new List<(CosReference, CosObject)>();

        // The program, its filters dropped (the save compresses it as a changed stream).
        var programStream = (CosStream)context.Value(keeper.Program)!;
        CosDictionary programDictionary;
        if (cluster.TrueType is not null)
        {
            programDictionary = Copy(programStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL);
            programDictionary[FontNames.Length1] = new CosInteger(program.Length);
        }
        else
        {
            programDictionary = Copy(programStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL, FontNames.Length1, FontNames.Length2, FontNames.Length3);
            programDictionary[FontNames.Subtype] = Type1C;
        }

        replacements.Add((keeper.Program, new CosStream(programDictionary, program)));

        // The font descriptor: a TrueType font becomes symbolic; a Type 1 font's program is a FontFile3 and its CharSet the merged names.
        CosDictionary descriptor = Copy(keeper.Descriptor);
        if (cluster.TrueType is not null)
        {
            long flags = context.Resolve(descriptor.GetValueOrDefault(FontNames.Flags)) is CosInteger integer ? integer.Value : 0;
            descriptor[FontNames.Flags] = new CosInteger((flags | (long)PdfFontFlags.Symbolic) & ~(long)PdfFontFlags.Nonsymbolic);
        }
        else
        {
            _ = descriptor.Remove(FontNames.FontFile);
            descriptor[FontNames.FontFile3] = keeper.Program;
            if (descriptor.ContainsKey(FontNames.CharSet))
            {
                descriptor[FontNames.CharSet] = new CosString(Encoding.Latin1.GetBytes(string.Concat(cluster.Cff!.Names.Select(name => "/" + name))));
            }
        }

        if (keeper.DescriptorReference is { } descriptorReference)
        {
            replacements.Add((descriptorReference, descriptor));
        }

        // ToUnicode: the keeper's stream, or a number only another font of the set used (its program's, which is left out).
        CosReference toUnicode = keeper.ToUnicode ?? ((SimpleMember)cluster.Members[1]).Program;
        CosDictionary toUnicodeDictionary = keeper.ToUnicode is { } own
            ? Copy(((CosStream)context.Value(own)!).Dictionary, Filter, DecodeParms, KnownNames.Length, DL)
            : [];
        // Every code's text: the shown codes', and the others' as the fonts agreed on them.
        var texts = new SortedDictionary<int, string>();
        for (int code = 0; code < 256; code++)
        {
            texts[code] = cluster.Codes.TryGetValue(code, out SimpleCode? entry) ? entry.Text : cluster.Unshown[code].Text;
        }

        replacements.Add((toUnicode, new CosStream(toUnicodeDictionary, ToUnicodeCMap(texts, 1))));

        // The font dictionary: Widths from the first code whose width is not the MissingWidth (§9.8.1, Table 120) to the last, the
        // encoding, ToUnicode and descriptor.
        CosDictionary font = Copy(keeper.Font);
        double missing = context.Resolve(descriptor.GetValueOrDefault(FontNames.MissingWidth)) is CosNumber missingWidth ? missingWidth.ToDouble() : 0;
        double[] all = new double[256];
        int first = -1;
        int last = -1;
        for (int code = 0; code < 256; code++)
        {
            all[code] = cluster.Codes.TryGetValue(code, out SimpleCode? entry) ? entry.Width : cluster.Unshown[code].Width;
            if (cluster.Codes.ContainsKey(code) || Math.Abs(all[code] - missing) > 1e-3)
            {
                first = first < 0 ? code : first;
                last = code;
            }
        }

        first = Math.Max(first, 0);
        last = Math.Max(last, first);
        var widths = new CosArray();
        for (int code = first; code <= last; code++)
        {
            widths.Add(Number(all[code]));
        }

        font[FontNames.FirstChar] = new CosInteger(first);
        font[FontNames.LastChar] = new CosInteger(last);
        font[FontNames.Widths] = widths;
        font[CompositeFontNames.ToUnicode] = toUnicode;
        if (cluster.TrueType is not null)
        {
            _ = font.Remove(FontNames.Encoding);
        }
        else
        {
            // Every code shown names its glyph; a code no font shows whose base encoding name (the program's, StandardEncoding) the
            // merged program has is named .notdef, so it draws as it did.
            var names = new HashSet<string>(cluster.Cff!.Names, StringComparer.Ordinal);
            var differences = new CosArray();
            int previous = int.MinValue;
            for (int code = 0; code < 256; code++)
            {
                string? name = cluster.Codes.TryGetValue(code, out SimpleCode? entry) ? entry.Name
                    : names.Contains(StandardName(code)) ? ".notdef" : null;
                if (name is null)
                {
                    continue;
                }

                if (code != previous + 1)
                {
                    differences.Add(new CosInteger(code));
                }

                differences.Add(new CosName(name));
                previous = code;
            }

            font[FontNames.Encoding] = new CosDictionary { [KnownNames.Type] = EncodingType, [FontNames.Differences] = differences };
        }

        if (keeper.DescriptorReference is null)
        {
            font[FontNames.FontDescriptor] = descriptor;
        }

        replacements.Add((keeper.Reference, font));
        long before = cluster.Members.Sum(member => (long)member.ProgramLength);
        return new Written(replacements, before, program.Length);
    }

    /// <summary>The StandardEncoding glyph name of a code (Adobe TN 5176, Appendix B), or <c>.notdef</c>.</summary>
    private static string StandardName(int code) => CffStandardData.Strings[CffStandardData.StandardEncoding[code]];

    private sealed partial class Context
    {
        /// <summary>Reads a simple TrueType or Type 1 font of the save, or says why it cannot be merged.</summary>
        /// <remarks>
        /// Each code's glyph (§9.6.5), width (§9.6.2.1) and text (§9.10.2) are read through the document's font view, as rendering and
        /// text extraction read them. A code is shown when it selects a glyph other than <c>.notdef</c>, or when the font's ToUnicode
        /// CMap lists it; a glyph that draws nothing and that the ToUnicode CMap does not list is a blank, which gives way to a glyph
        /// that draws something.
        /// </remarks>
        private SimpleMember? AnalyzeSimple(CosReference reference, CosDictionary dictionary, out string? reason)
        {
            try
            {
                return ReadSimple(reference, dictionary, out reason);
            }
            catch (DiagnosticException exception)
            {
                reason = $"reading it raised a diagnostic in strict mode ({exception.Diagnostic.Code})";
                return null;
            }
        }

        private SimpleMember? ReadSimple(CosReference reference, CosDictionary dictionary, out string? reason)
        {
            if (PdfFont.Create(Document, dictionary, reference) is not PdfSimpleFont view || view is PdfType1Font { IsMultipleMaster: true })
            {
                reason = "it is a multiple master font, which is not merged";
                return null;
            }

            bool trueType = view is PdfTrueTypeFont;
            CosObject? descriptorValue = dictionary.GetValueOrDefault(FontNames.FontDescriptor);
            if (Resolve(descriptorValue) is not CosDictionary descriptor)
            {
                reason = "it has no font descriptor";
                return null;
            }

            CosName key = trueType ? FontNames.FontFile2 : descriptor.ContainsKey(FontNames.FontFile3) ? FontNames.FontFile3 : FontNames.FontFile;
            if (!descriptor.TryGetValue(key, out CosObject? programValue) || programValue is not CosReference program
                || Value(program) is not CosStream programStream || Excluded(programStream))
            {
                reason = trueType ? "it has no embedded TrueType program the save can read" : "it has no embedded Type 1 or CFF program the save can read";
                return null;
            }

            ReadOnlyMemory<byte> data = Streams.Decode(programStream);
            TrueTypeGlyphTable? table = null;
            CffMergeSource? cff = null;
            if (trueType)
            {
                if (SfntFile.Open(data, new FontProgramContext()) is not { } sfnt || (table = TrueTypeGlyphTable.Open(sfnt)) is null)
                {
                    reason = "its program is not a usable TrueType program";
                    return null;
                }
            }
            else if (key.Equals(FontNames.FontFile3))
            {
                if (!Type1C.Equals(Resolve(programStream.Dictionary.GetValueOrDefault(FontNames.Subtype))))
                {
                    reason = "its FontFile3 program is not a Type1C program";
                    return null;
                }

                if ((cff = CffSubsetMerger.Open(data, out reason)) is null)
                {
                    return null;
                }
            }
            else
            {
                // A Type 1 program merges as the CFF program it converts to (glyph ids and names unchanged), written as Type1C.
                if (view.Program is not Type1FontProgram type1)
                {
                    reason = "its program is not a usable Type 1 program";
                    return null;
                }

                if (Type1CffConverter.Convert(type1, out string? problem) is not { } converted)
                {
                    reason = $"its Type 1 program cannot be converted to CFF: {problem}";
                    return null;
                }

                if ((cff = CffSubsetMerger.Open(converted, out reason)) is null)
                {
                    return null;
                }
            }

            ToUnicodeMap? listed = view.ToUnicodeMap;
            CosReference? toUnicode = dictionary.GetValueOrDefault(CompositeFontNames.ToUnicode) is CosReference toUnicodeReference
                && Value(toUnicodeReference) is CosStream toUnicodeStream && !Excluded(toUnicodeStream)
                ? toUnicodeReference
                : null;
            var codes = new Dictionary<int, SimpleCode>();
            double[] widths = new double[256];
            string[] texts = new string[256];
            Span<char> buffer = stackalloc char[FontUnicode.MaxLength];
            for (int code = 0; code < 256; code++)
            {
                widths[code] = view.GetWidth((byte)code);
                int length = view.GetUnicode(new CharacterCode((uint)code, 1, IsValid: true), buffer, out _);
                texts[code] = new string(buffer[..length]);
                bool inToUnicode = listed is not null && listed.TryMap((uint)code, 1, buffer, out _, out _);
                int glyph;
                string? name = null;
                bool blank;
                if (view is PdfTrueTypeFont trueTypeView)
                {
                    glyph = trueTypeView.GetGlyphId((byte)code);
                    if (glyph <= 0 || glyph >= table!.Value.Count)
                    {
                        if (!inToUnicode)
                        {
                            continue;
                        }

                        glyph = 0;
                    }

                    blank = table!.Value.Data(glyph).IsEmpty && !inToUnicode;
                }
                else
                {
                    glyph = ((PdfType1Font)view).GetGlyphId((byte)code);
                    if (glyph <= 0 && !inToUnicode)
                    {
                        continue;
                    }

                    glyph = Math.Max(glyph, 0);
                    name = glyph == 0 ? ".notdef" : view.GetGlyphName((byte)code);
                    blank = CffSubsetMerger.IsBlank(cff!, glyph) && !inToUnicode;
                }

                codes[code] = new SimpleCode(glyph, name, widths[code], texts[code], blank);
            }

            HashSet<CosReference> own = Reachable(reference);
            reason = null;
            return new SimpleMember(
                reference,
                dictionary,
                trueType,
                descriptorValue as CosReference,
                descriptor,
                program,
                programStream.EncodedLength,
                toUnicode,
                table,
                cff,
                codes,
                widths,
                texts,
                own);
        }
    }

    /// <summary>A code a simple font shows: its glyph (and glyph name, for a Type 1 font), width and text, and whether it is a blank.</summary>
    private sealed record SimpleCode(int Glyph, string? Name, double Width, string Text, bool Blank);

    /// <summary>A simple TrueType or Type 1 font that can be merged: its objects and the codes it shows.</summary>
    private sealed class SimpleMember(
        CosReference reference,
        CosDictionary font,
        bool trueType,
        CosReference? descriptorReference,
        CosDictionary descriptor,
        CosReference program,
        int programLength,
        CosReference? toUnicode,
        TrueTypeGlyphTable? table,
        CffMergeSource? cff,
        Dictionary<int, SimpleCode> codes,
        double[] widths,
        string[] texts,
        HashSet<CosReference> own) : Candidate(reference, own, programLength)
    {
        public CosDictionary Font { get; } = font;

        public bool IsTrueType { get; } = trueType;

        public CosReference? DescriptorReference { get; } = descriptorReference;

        public CosDictionary Descriptor { get; } = descriptor;

        public CosReference Program { get; } = program;

        public CosReference? ToUnicode { get; } = toUnicode;

        public TrueTypeGlyphTable? Table { get; } = table;

        public CffMergeSource? Cff { get; } = cff;

        public Dictionary<int, SimpleCode> Codes { get; } = codes;

        /// <summary>Gets the width of each of the 256 codes, shown or not.</summary>
        public double[] Widths { get; } = widths;

        /// <summary>Gets the text of each of the 256 codes, shown or not.</summary>
        public string[] Texts { get; } = texts;

        public override MergeSet CreateSet() => new SimpleSet(IsTrueType);
    }

    /// <summary>A set of simple fonts that merge: the merged program and each code's glyph, width and text so far.</summary>
    private sealed class SimpleSet(bool trueType) : MergeSet
    {
        public TrueTypeSubsetMerger? TrueType { get; } = trueType ? new() : null;

        public CffSubsetMerger? Cff { get; } = trueType ? null : CffSubsetMerger.NameKeyed();

        public SortedDictionary<int, SimpleCode> Codes { get; } = [];

        /// <summary>
        /// Gets the width and text of each code a font of the set does not show: a content stream may still show it (a damaged program,
        /// or a code its subset left out), so the merged font keeps them, and the fonts must agree on them.
        /// </summary>
        public Dictionary<int, (double Width, string Text)> Unshown { get; } = [];

        public override Written? Write(Context context) => WriteSimple(context, this);

        /// <summary>Adds a font, unless its kind, or a code's glyph, width or text, conflicts with the set's.</summary>
        public override bool TryAdd(Candidate candidate, out string? reason)
        {
            if (candidate is not SimpleMember member)
            {
                reason = "it is a Type 0 font and the others are simple fonts";
                return false;
            }

            if (member.IsTrueType != trueType)
            {
                reason = trueType ? "it is a Type 1 font and the others are TrueType fonts" : "it is a TrueType font and the others are Type 1 fonts";
                return false;
            }

            foreach ((int code, SimpleCode entry) in member.Codes)
            {
                if (!Codes.TryGetValue(code, out SimpleCode? existing))
                {
                    continue;
                }

                if (!string.Equals(existing.Text, entry.Text, StringComparison.Ordinal))
                {
                    reason = string.Create(CultureInfo.InvariantCulture, $"code {code} maps to other text");
                    return false;
                }

                if (!trueType && !string.Equals(existing.Name, entry.Name, StringComparison.Ordinal))
                {
                    reason = string.Create(CultureInfo.InvariantCulture, $"code {code} selects the glyph /{entry.Name}, not /{existing.Name}");
                    return false;
                }

                // A blank gives way to a glyph that draws something, and takes its width, only when it has none of its own (width 0, as a
                // subset writes for a code it left out): a blank with a width of its own advances the text that shows it (fuzz finding
                // of the 1.1.0-rc.1 run).
                double blankWidth = existing.Blank ? existing.Width : entry.Width;
                if (Math.Abs(existing.Width - entry.Width) > 1e-3 && (existing.Blank == entry.Blank || Math.Abs(blankWidth) > 1e-3))
                {
                    reason = string.Create(CultureInfo.InvariantCulture, $"code {code} has the width {entry.Width}, not {existing.Width}");
                    return false;
                }
            }

            for (int code = 0; code < 256; code++)
            {
                bool shows = member.Codes.TryGetValue(code, out SimpleCode? mine);
                bool shown = Codes.TryGetValue(code, out SimpleCode? theirs);
                if (!shows && !shown && Unshown.TryGetValue(code, out (double Width, string Text) other)
                    && (Math.Abs(other.Width - member.Widths[code]) > 1e-3 || !string.Equals(other.Text, member.Texts[code], StringComparison.Ordinal)))
                {
                    reason = string.Create(CultureInfo.InvariantCulture, $"code {code}, which no font of the set shows, has another width or text");
                    return false;
                }

                // A code one font shows and another does not: the other's encoding must not give it other text (an encoding mismatch).
                string? unshownText = shows && !shown && Unshown.TryGetValue(code, out (double Width, string Text) unshown) ? unshown.Text
                    : !shows && shown ? member.Texts[code]
                    : null;
                string? shownText = shows ? mine!.Text : theirs?.Text;
                if (unshownText is not null && unshownText != "�" && !string.Equals(unshownText, shownText, StringComparison.Ordinal))
                {
                    reason = string.Create(CultureInfo.InvariantCulture, $"code {code} maps to other text");
                    return false;
                }
            }

            if (TrueType is not null)
            {
                // A blank is keyed apart (the code plus 256), so it never conflicts and gives way to a glyph that draws something.
                var keys = new Dictionary<int, int>(member.Codes.Count);
                foreach ((int code, SimpleCode entry) in member.Codes)
                {
                    keys[entry.Blank ? code + 256 : code] = entry.Glyph;
                }

                if (!TrueType.TryAdd(member.Table!.Value, keys, out reason))
                {
                    reason = reason?.Replace("CID ", "code ", StringComparison.Ordinal);
                    return false;
                }
            }
            else if (!Cff!.TryAdd(member.Cff!, member.Codes.Values.Select(entry => entry.Glyph).Where(glyph => glyph > 0), out reason))
            {
                return false;
            }

            foreach ((int code, SimpleCode entry) in member.Codes)
            {
                if (!Codes.TryGetValue(code, out SimpleCode? existing) || (existing.Blank && !entry.Blank))
                {
                    Codes[code] = entry;
                }
            }

            for (int code = 0; code < 256; code++)
            {
                if (!member.Codes.ContainsKey(code))
                {
                    _ = Unshown.TryAdd(code, (member.Widths[code], member.Texts[code]));
                }
            }

            Members.Add(member);
            reason = null;
            return true;
        }
    }
}
