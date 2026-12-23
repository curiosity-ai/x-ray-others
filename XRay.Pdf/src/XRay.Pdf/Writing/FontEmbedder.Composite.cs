using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <content>
/// Embedding a Type 0 font whose CIDFont is not embedded, from the program its substitute resolves to
/// (<see cref="PdfCidFont.Substitute"/>).
/// </content>
/// <remarks>
/// <para>
/// The font keeps its CMap (<c>Encoding</c>, §9.7.5), so the content's codes and the CIDs they select do not change, and its
/// CIDFont keeps its <c>CIDSystemInfo</c>, <c>DW</c>, <c>W</c>, <c>DW2</c> and <c>W2</c> (§9.7.4.3), so the text keeps its positions.
/// The replacement CIDFont is keyed by those CIDs (§9.7.4.2): a TrueType program becomes a CIDFontType2 whose <c>CIDToGIDMap</c>
/// stream maps each shown CID to its glyph in the subset; a CFF program (bare, or an OpenType program's <c>CFF </c> table) becomes a
/// CIDFontType0 whose CID-keyed <c>FontFile3</c> (<c>CIDFontType0C</c>) charset gives each glyph its CID, with the CIDFont's
/// registry, ordering and supplement as its ROS. The subset holds the glyphs the content shows, and its fonts carry a subset tag
/// (§9.9.2). A font without a ToUnicode CMap gets one (§9.10.3) mapping each shown code to the text it extracts to, so its text no
/// longer depends on the reader's CID-to-Unicode tables. The CIDFont's descriptor is copied with the program added and the subset
/// name as its <c>FontName</c> (§9.8). The Type 0 font and its CIDFont are new objects; the originals stay in the file.
/// </para>
/// <para>
/// Refused, with the reason: no program found, a Type 1 program, a shown code whose CID the program has no glyph for, two codes whose
/// one CID selects different glyphs, a restricted <c>fsType</c>, a CFF program whose <c>fsType</c> forbids subsetting (its glyphs
/// cannot keep their original ids under the font's CIDs), and a font no content in scope shows.
/// </para>
/// <para>ISO 32000-2 §9.7.4, §9.7.6, §9.8, §9.9, §9.9.2 and §9.10.3.</para>
/// </remarks>
internal sealed partial class FontEmbedder
{
    /// <summary>Gets the embedding of Type 0 fonts over a non-embedded CIDFont that <see cref="Embed"/> takes from <see cref="PdfDocument.EmbedFonts()"/>.</summary>
    public static CompositeFontEmbedding CompositeFonts { get; } = static (embedder, font, reference, outcomes) => embedder.EmbedCompositeFont(font, reference, outcomes);

    private CosReference? EmbedCompositeFont(CosDictionary dictionary, CosReference? reference, List<FontEmbeddingOutcome> outcomes)
    {
        if (_document.GetFont((CosObject?)reference ?? dictionary) is not PdfType0Font font)
        {
            return null;
        }

        try
        {
            if (font.DescendantFont is not { IsEmbedded: false } cidFont)
            {
                return null;
            }

            return EmbedCompositeFont(dictionary, font, cidFont, outcomes);
        }
        catch (DiagnosticException exception)
        {
            // Strict mode: a deviation in the font, its CMap or its CIDFont.
            outcomes.Add(new FontEmbeddingOutcome(font.BaseFont ?? "(unnamed)", null, FontEmbeddingProblem.NotEmbeddable) { Detail = exception.Message });
            return null;
        }
    }

    private CosReference? EmbedCompositeFont(CosDictionary dictionary, PdfType0Font font, PdfCidFont cidFont, List<FontEmbeddingOutcome> outcomes)
    {
        string name = font.BaseFont ?? "(unnamed)";
        if (cidFont.Substitute is not { Resolution: { } resolution } substitute)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, null, FontEmbeddingProblem.NoProgram));
            return null;
        }

        // The CID and glyph of every code the content shows, and the text each code extracts to.
        var glyphs = new SortedDictionary<int, int>();
        var codes = new SortedDictionary<(int Length, uint Value), string>();
        Span<char> buffer = stackalloc char[FontUnicode.MaxLength];
        foreach (string shown in _shownStrings.GetValueOrDefault(dictionary) ?? [])
        {
            byte[] text = Encoding.Latin1.GetBytes(shown);
            for (int offset = 0; offset < text.Length;)
            {
                bool found = font.TryReadSubstituteGlyph(text.AsSpan(offset), out CharacterCode code, out int cid, out int glyph);
                offset += Math.Max(1, code.Length);
                if (!code.IsValid || cid == 0)
                {
                    // CID 0 is .notdef, which every program has (§9.7.6.3).
                    continue;
                }

                if (!found || glyph <= 0)
                {
                    outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.MissingGlyph) { Code = (int)code.Value, CodeLength = code.Length });
                    return null;
                }

                if (glyphs.TryGetValue(cid, out int other) && other != glyph)
                {
                    outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.CidConflict) { Code = (int)code.Value, CodeLength = code.Length });
                    return null;
                }

                glyphs[cid] = glyph;
                int written = font.GetUnicode(code, buffer, out UnicodeSource source);
                if (source != UnicodeSource.Unmapped && written > 0 && buffer[..written].IndexOfAny('\0', '﻿', '￾') < 0)
                {
                    codes.TryAdd((code.Length, code.Value), buffer[..written].ToString());
                }
            }
        }

        if (glyphs.Count == 0)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.NotShown));
            return null;
        }

        if (substitute.Program is Fonts.Type1.Type1FontProgram || (resolution.FaceIndex == 0 && Fonts.Type1.Type1FontProgramParser.IsType1(resolution.Data.Span)))
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.Type1Program));
            return null;
        }

        if (EmbedCidProgram(resolution, cidFont, glyphs, out EmbeddedOutlines outlines, out string? problem) is not { } program)
        {
            outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.NotEmbeddable) { Detail = problem });
            return null;
        }

        string? tag = program.Subset ? SharedFontSubset.SubsetTag([.. glyphs.SelectMany(pair => new[] { pair.Key, pair.Value })]) : null;
        string cidFontName = Tagged(tag, cidFont.BaseFont ?? substitute.Name);

        // The descriptor: the CIDFont's own (§9.8), its program the embedded subset.
        var descriptor = _document.Resolve(cidFont.Dictionary.GetValueOrDefault(FontNames.FontDescriptor)) is CosDictionary original
            ? Copy(original)
            : NewDescriptor(substitute);
        foreach (CosName key in (ReadOnlySpan<CosName>)[FontNames.FontFile, FontNames.FontFile2, FontNames.FontFile3, FontNames.CidSet])
        {
            _ = descriptor.Remove(key);
        }

        descriptor[FontNames.FontName] = new CosName(cidFontName);
        descriptor[outlines == EmbeddedOutlines.TrueType ? FontNames.FontFile2 : FontNames.FontFile3] = program.FontFile;

        // The CIDFont: its collection and metrics kept, its type the program's.
        CosDictionary descendant = Copy(cidFont.Dictionary);
        descendant[FontNames.Subtype] = outlines == EmbeddedOutlines.TrueType ? CompositeFontNames.CidFontType2 : CompositeFontNames.CidFontType0;
        descendant[FontNames.BaseFont] = new CosName(cidFontName);
        descendant[FontNames.FontDescriptor] = _document.AddObject(descriptor);
        if (program.CidToGidMap is { } map)
        {
            descendant[CompositeFontNames.CidToGidMap] = map;
        }
        else
        {
            _ = descendant.Remove(CompositeFontNames.CidToGidMap);
        }

        // The Type 0 font: its CMap kept, a ToUnicode CMap added when it has none.
        CosDictionary type0 = Copy(dictionary);
        type0[FontNames.BaseFont] = new CosName(Tagged(tag, font.BaseFont ?? cidFontName));
        type0[CompositeFontNames.DescendantFonts] = new CosArray([_document.AddObject(descendant)]);
        if (!type0.ContainsKey(ToUnicodeKey) && codes.Count > 0)
        {
            type0[ToUnicodeKey] = _document.AddObject(new CosStream(new CosDictionary(), CompositeToUnicode(font.Encoding, codes)));
        }

        CosReference replacement = _document.AddObject(type0);
        outcomes.Add(new FontEmbeddingOutcome(name, substitute.Name, FontEmbeddingProblem.None)
        {
            Glyphs = glyphs.Values.Distinct().Count(),
            Outlines = outlines,
            Font = replacement,
        });
        return replacement;
    }

    /// <summary>
    /// Subsets the substitute's program to the glyphs of <paramref name="glyphs"/> (CID to glyph id) and adds its font file stream,
    /// and, for a TrueType program, its <c>CIDToGIDMap</c> stream; <see langword="null"/> with the reason when it cannot be embedded.
    /// </summary>
    private EmbeddedCidProgram? EmbedCidProgram(FontResolution resolution, PdfCidFont cidFont, SortedDictionary<int, int> glyphs, out EmbeddedOutlines outlines, out string? problem)
    {
        outlines = EmbeddedOutlines.Cff;
        ReadOnlyMemory<byte> cff;
        SfntFile? sfnt = null;
        if (resolution.FaceIndex == 0 && CffFont.IsHeader(resolution.Data.Span))
        {
            cff = resolution.Data;
        }
        else if ((sfnt = SfntFile.Open(resolution.Data, new FontProgramContext { FaceIndex = resolution.FaceIndex })) is null)
        {
            problem = "it is not a TrueType, OpenType or CFF program (or the face index is out of range)";
            return null;
        }
        else if (sfnt.Has(SfntFile.Tag("glyf")))
        {
            outlines = EmbeddedOutlines.TrueType;
            cff = default;
        }
        else if (sfnt.TryGetTable(SfntFile.Tag("CFF "), out cff))
        {
            outlines = EmbeddedOutlines.OpenTypeCff;
        }
        else
        {
            problem = "it has neither a glyf nor a CFF table (CFF2 and bitmap-only programs are not embedded)";
            return null;
        }

        if ((problem = SharedFontSubset.EmbeddingRestriction(sfnt, out bool subsettable)) is not null)
        {
            return null;
        }

        if (outlines == EmbeddedOutlines.TrueType)
        {
            int glyphCount = sfnt!.TryGetTable(SfntFile.Tag("maxp"), out ReadOnlyMemory<byte> maxp) && maxp.Length >= 6 ? BinaryPrimitives.ReadUInt16BigEndian(maxp.Span[4..]) : 0;
            if (TrueTypeSubsetter.Subset(sfnt, subsettable ? glyphs.Values : Enumerable.Range(0, glyphCount)) is not { } subset)
            {
                problem = "its head, hhea, maxp, loca or glyf table is missing or damaged";
                return null;
            }

            // §9.7.4.2, Table 115: two bytes per CID up to the largest shown, the glyph's id in the subset.
            byte[] map = new byte[(glyphs.Keys.Max() + 1) * 2];
            foreach ((int cid, int glyph) in glyphs)
            {
                BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(cid * 2), (ushort)subset.NewId(glyph));
            }

            CosReference fontFile = _document.AddObject(new CosStream(new CosDictionary { [FontNames.Length1] = new CosInteger(subset.Program.Length) }, subset.Program));
            return new EmbeddedCidProgram(fontFile, _document.AddObject(new CosStream(new CosDictionary(), map)), subsettable);
        }

        if (!subsettable)
        {
            problem = "its OS/2 fsType forbids subsetting, and a CFF program keyed by the font's CIDs is a subset";
            return null;
        }

        CidSystemInfo system = cidFont.SystemInfo ?? new CidSystemInfo("Adobe", "Identity", 0);
        var keys = new CffCidKeys([.. glyphs.Keys], [.. glyphs.Values], system.Registry, system.Ordering, system.Supplement);
        if (CffSubsetter.Subset(cff, [], keys) is not { } cffSubset)
        {
            problem = "its CFF program is damaged, does not use Type 2 charstrings, or draws accents from other glyphs (endchar)";
            return null;
        }

        return new EmbeddedCidProgram(
            _document.AddObject(new CosStream(new CosDictionary { [FontNames.Subtype] = new CosName("CIDFontType0C") }, cffSubset.Program)),
            null,
            Subset: true);
    }

    /// <summary>A minimal descriptor (§9.8.1) for a CIDFont that has none, from its substitute's program.</summary>
    private static CosDictionary NewDescriptor(FontSubstitute substitute)
    {
        double scale = substitute.Program.FontMatrix.A * 1000;
        PdfRectangle box = substitute.Program.FontBBox;
        return new CosDictionary
        {
            [KnownNames.Type] = new CosName("FontDescriptor"),
            [FontNames.Flags] = new CosInteger(4),
            [FontNames.FontBBox] = new CosArray([Number(box.Left * scale), Number(box.Bottom * scale), Number(box.Right * scale), Number(box.Top * scale)]),
            [FontNames.ItalicAngle] = new CosInteger(0),
            [FontNames.Ascent] = Number(box.Top * scale),
            [FontNames.Descent] = Number(Math.Min(box.Bottom * scale, 0)),
            [FontNames.CapHeight] = Number(box.Top * scale),
            [FontNames.StemV] = new CosInteger(80),
        };

        static CosInteger Number(double value) => new((long)Math.Round(value));
    }

    private static string Tagged(string? tag, string name)
    {
        // A name that already carries a subset tag (six capitals and a plus sign) gets the new one in its place.
        string bare = name.Length > 7 && name[6] == '+' && name.AsSpan(0, 6).IndexOfAnyExceptInRange('A', 'Z') < 0 ? name[7..] : name;
        return tag is null ? bare : $"{tag}+{bare}";
    }

    /// <summary>A copy of a dictionary whose direct arrays and dictionaries are copied too; references and streams are shared.</summary>
    private static CosDictionary Copy(CosDictionary dictionary)
    {
        var copy = new CosDictionary();
        foreach ((CosName key, CosObject value) in dictionary)
        {
            copy[key] = CopyValue(value);
        }

        return copy;
    }

    private static CosObject CopyValue(CosObject value) => value switch
    {
        CosDictionary dictionary => Copy(dictionary),
        CosArray array => new CosArray([.. array.Select(CopyValue)]),
        _ => value,
    };

    /// <summary>
    /// A ToUnicode CMap (§9.10.3, Adobe TN 5411) for the codes of a Type 0 font: the codespace of its CMap (or, when none can be
    /// read, every code of each shown length) and each shown code's text.
    /// </summary>
    private static byte[] CompositeToUnicode(CMap encoding, SortedDictionary<(int Length, uint Value), string> codes)
    {
        List<CodespaceRange> codespace = [];
        for (CMap? cmap = encoding; cmap is not null && codespace.Count == 0; cmap = cmap.Parent)
        {
            codespace.AddRange(cmap.Codespace);
        }

        if (codespace.Count == 0 || codes.Keys.Any(code => !codespace.Any(range => range.Length == code.Length && range.Contains(code.Value))))
        {
            codespace = [.. codes.Keys.Select(code => code.Length).Distinct().Select(length => new CodespaceRange(length, 0, length == 4 ? uint.MaxValue : (1u << (8 * length)) - 1))];
        }

        var text = new StringBuilder();
        text.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n")
            .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        foreach (CodespaceRange[] chunk in codespace.Chunk(100))
        {
            text.Append(CultureInfo.InvariantCulture, $"{chunk.Length} begincodespacerange\n");
            foreach (CodespaceRange range in chunk)
            {
                text.Append(CultureInfo.InvariantCulture, $"<{Hex(range.Low, range.Length)}> <{Hex(range.High, range.Length)}>\n");
            }

            text.Append("endcodespacerange\n");
        }

        foreach (KeyValuePair<(int Length, uint Value), string>[] chunk in codes.Chunk(100))
        {
            text.Append(CultureInfo.InvariantCulture, $"{chunk.Length} beginbfchar\n");
            foreach (((int length, uint value), string mapped) in chunk)
            {
                text.Append(CultureInfo.InvariantCulture, $"<{Hex(value, length)}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(mapped))}>\n");
            }

            text.Append("endbfchar\n");
        }

        text.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(text.ToString());

        static string Hex(uint value, int length) => value.ToString("X" + (2 * length).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>An embedded subset keyed by a CIDFont's CIDs: its font file, its <c>CIDToGIDMap</c> (TrueType) and whether it is a subset.</summary>
    private sealed record EmbeddedCidProgram(CosReference FontFile, CosReference? CidToGidMap, bool Subset);
}
