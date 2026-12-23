using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>
/// Finds the font subsets a full save writes that are subsets of one font program, and writes each such set as one subset that holds
/// the glyphs of all of them (<see cref="PdfSaveOptions.MergeFontSubsets"/>, issue 731 upstream).
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.9.2: a subset font's name is its font's name after a six-letter tag and a plus sign, and different subsets of one
/// font carry different tags. Merged and stamped documents carry one subset per source, each holding a few glyphs of the same
/// program. Fonts merge only with fonts of the same kind, and the codes the content streams show are never changed: a set of fonts
/// merges only when every code means the same glyph, width and text in every font that shows it. When two subsets give a code
/// different glyphs (their encodings collide), they stay separate: telling them apart would mean rewriting content streams.
/// </para>
/// <para>
/// Type 0 fonts (§9.7.6) merge by CID: their descendant is a CIDFontType2 with an embedded TrueType program (<c>FontFile2</c>, §9.9)
/// or a CIDFontType0 with an embedded CFF program (<c>FontFile3</c> <c>CIDFontType0C</c> or <c>OpenType</c>), and their
/// <c>ToUnicode</c> is a CMap stream (§9.10.3). A font shows a CID when its <c>CIDToGIDMap</c> stream maps it to a glyph other than
/// 0 (§9.7.4.2), or, with an <c>Identity</c> map or a CFF program, when the glyph it selects has an outline; and in all cases when its
/// <c>W</c> array (§9.7.4.3) or its ToUnicode CMap lists the CID. Every font of a set uses the same CMap. With an Identity CMap
/// each shown CID's text is read through the font view (§9.10.2, fallbacks past the ToUnicode CMap included); with another, every
/// shown CID must have ToUnicode text. With an Identity CMap, a CID a font does not show but whose text the font view still reads
/// through a fallback (a blank glyph the program's own cmap maps) keeps that text in the merged ToUnicode CMap when no font of the set
/// shows it. A content stream that shows a CID or code its own font does not show (a damaged font) may get
/// another font's glyph after a merge: content streams are not scanned. So may an invalid code (§9.7.6.3, a code in no codespace
/// range, such as the odd last byte of a string shown in an Identity-H font), which shows CID 0: text extraction reads its value
/// in the ToUnicode CMap under another code length, so the merged CMap's entry for the CID of that value gives it text.
/// </para>
/// <para>
/// Simple TrueType and Type 1 fonts (§9.6.2, §9.6.3) merge by one-byte code (<see cref="SimpleMember"/>): each code's glyph, width
/// and text are read through the document's own font views, the merged font selects the same glyph for each code, and its ToUnicode
/// CMap gives each code the text it had.
/// </para>
/// <para>
/// Two fonts merge only when every CID or code both show has the same outline (<see cref="TrueTypeSubsetMerger"/>,
/// <see cref="CffSubsetMerger"/>), the same width and the same text in both, so the merged font draws, advances and extracts each as
/// each font did. A font that cannot merge is left alone and named in a <c>FontSubsetNotMerged</c> diagnostic: a Type 3 font
/// (§9.6.4), a multiple master font, a font without an embedded program, a Type 0 font without a ToUnicode stream or with an embedded
/// CMap, one whose objects are shared with another font, or one whose program, codes or CIDs conflict.
/// </para>
/// <para>
/// The font with the lowest object number of a set is kept: its program, ToUnicode CMap, <c>CIDToGIDMap</c> and <c>CIDSet</c> streams
/// are written with the merged data under their own numbers, its widths and encoding are the merged ones, and every reference to
/// another font of the set is written as one to it. The objects only the other fonts used are not written. The document itself does
/// not change: only what is written does.
/// </para>
/// </remarks>
internal static partial class FontSubsetMerge
{
    private static readonly CosName Type0 = FontNames.Type0;
    private static readonly CosName Filter = new("Filter");
    private static readonly CosName DecodeParms = new("DecodeParms");
    private static readonly CosName DL = new("DL");
    private static readonly CosName OpenType = new("OpenType");
    private static readonly CosName CidFontType0C = new("CIDFontType0C");
    private static readonly CosName Type1C = new("Type1C");

    /// <summary>Merges the font subsets among <paramref name="kept"/> that can be merged.</summary>
    /// <param name="kept">The objects the save writes; the merged fonts' values are replaced and the objects left out removed.</param>
    /// <param name="trailer">The trailer the save writes, whose references keep objects.</param>
    /// <param name="excluded">Whether an object must keep its own definition: a stream whose data could not be decrypted.</param>
    /// <param name="streams">Decodes a stream's data through its filters.</param>
    /// <param name="document">The document saved, whose font views give a simple font's glyph, width and text for each code.</param>
    /// <returns>What was merged and what was left alone.</returns>
    public static FontSubsetMergeResult Apply(
        List<(CosReference Reference, CosObject Value)> kept,
        CosDictionary trailer,
        Func<CosObject, bool> excluded,
        StreamDecoder streams,
        PdfDocument document)
    {
        var objects = new Dictionary<CosReference, int>(kept.Count);
        for (int index = 0; index < kept.Count; index++)
        {
            objects[kept[index].Reference] = index;
        }

        var context = new Context(kept, objects, excluded, streams, document);

        // The fonts with a subset tag, by their name without it.
        var groups = new SortedDictionary<string, List<(CosReference Reference, CosDictionary Font)>>(StringComparer.Ordinal);
        foreach ((CosReference reference, CosObject value) in kept)
        {
            if (value is CosDictionary dictionary && IsFont(dictionary) && SubsetName(dictionary) is { } name)
            {
                if (!groups.TryGetValue(name, out List<(CosReference, CosDictionary)>? group))
                {
                    groups[name] = group = [];
                }

                group.Add((reference, dictionary));
            }
        }

        var refusals = new List<FontSubsetRefusal>();
        var aliases = new Dictionary<CosReference, CosReference>();
        var replaced = new HashSet<CosReference>();
        var removed = new HashSet<CosReference>();
        int sets = 0;
        long before = 0;
        long after = 0;
        foreach ((string name, List<(CosReference Reference, CosDictionary Font)> group) in groups)
        {
            if (group.Count < 2)
            {
                continue;
            }

            var members = new List<Candidate>();
            foreach ((CosReference reference, CosDictionary font) in group)
            {
                Candidate? member = context.Analyze(reference, font, out string? reason);
                if (member is null)
                {
                    refusals.Add(new FontSubsetRefusal(reference, name, reason!));
                }
                else
                {
                    members.Add(member);
                }
            }

            ShareCheck(context, trailer, members, refusals, name);

            // Each font joins the first set that takes it, in ascending object number; one no set takes starts its own.
            var clusters = new List<MergeSet>();
            var firstRefusal = new Dictionary<Candidate, string>();
            foreach (Candidate member in members)
            {
                MergeSet? joined = null;
                foreach (MergeSet cluster in clusters)
                {
                    if (cluster.TryAdd(member, out string? reason))
                    {
                        joined = cluster;
                        break;
                    }

                    firstRefusal.TryAdd(member, reason!);
                }

                if (joined is null)
                {
                    MergeSet cluster = member.CreateSet();
                    if (cluster.TryAdd(member, out string? reason))
                    {
                        clusters.Add(cluster);
                    }
                    else
                    {
                        firstRefusal[member] = reason!;
                    }
                }
            }

            foreach (MergeSet cluster in clusters)
            {
                if (cluster.Members.Count < 2)
                {
                    foreach (Candidate member in cluster.Members)
                    {
                        if (firstRefusal.TryGetValue(member, out string? reason))
                        {
                            refusals.Add(new FontSubsetRefusal(member.Reference, name, reason));
                        }
                    }

                    continue;
                }

                if (cluster.Write(context) is not { } written)
                {
                    foreach (Candidate member in cluster.Members)
                    {
                        refusals.Add(new FontSubsetRefusal(member.Reference, name, "the merged program could not be written: it would hold more than 65535 glyphs or more than 255 Font DICTs"));
                    }

                    continue;
                }

                sets++;
                before += written.Before;
                after += written.After;
                Candidate keeper = cluster.Members[0];
                foreach ((CosReference reference, CosObject value) in written.Replacements)
                {
                    kept[objects[reference]] = (reference, value);
                    replaced.Add(reference);
                }

                // The objects only the other fonts and the keeper's old values used are left out.
                HashSet<CosReference> reachable = context.Reachable(keeper.Reference);
                foreach (Candidate member in cluster.Members)
                {
                    if (member != keeper)
                    {
                        aliases[member.Reference] = keeper.Reference;
                        removed.Add(member.Reference);
                    }

                    foreach (CosReference own in member.Own)
                    {
                        if (!own.Equals(keeper.Reference) && !reachable.Contains(own))
                        {
                            removed.Add(own);
                        }
                    }
                }
            }
        }

        if (removed.Count > 0)
        {
            kept.RemoveAll(item => removed.Contains(item.Reference));
        }

        refusals.Sort((left, right) => left.Font.ObjectNumber.CompareTo(right.Font.ObjectNumber));
        return new FontSubsetMergeResult(aliases, replaced, sets, removed.Count, before, after, refusals);
    }

    /// <summary>
    /// Whether a dictionary is a font dictionary a content stream can select (§9.6, §9.7.6, Tables 109, 110, 119): not the
    /// descendant CIDFont of a Type 0 font (§9.7.4), which is merged with its parent.
    /// </summary>
    private static bool IsFont(CosDictionary dictionary) =>
        dictionary.TryGetValue(FontNames.Subtype, out CosObject? subtype) && subtype is CosName
        && !CompositeFontNames.CidFontType0.Equals(subtype) && !CompositeFontNames.CidFontType2.Equals(subtype)
        && dictionary.TryGetValue(KnownNames.Type, out CosObject? type) && type is CosName name && name.Equals(FontNames.Font)
        && dictionary.ContainsKey(FontNames.BaseFont);

    /// <summary>The <c>BaseFont</c> name after its subset tag (§9.9.2: six capital letters and a plus sign), or <see langword="null"/>.</summary>
    private static string? SubsetName(CosDictionary font)
    {
        if (!font.TryGetValue(FontNames.BaseFont, out CosObject? value) || value is not CosName { Value: { Length: > 7 } name } || name[6] != '+')
        {
            return null;
        }

        for (int index = 0; index < 6; index++)
        {
            if (name[index] is < 'A' or > 'Z')
            {
                return null;
            }
        }

        return name[7..];
    }

    /// <summary>
    /// Leaves out the fonts whose objects something else refers to: the merged values replace the keeper's objects, and the other
    /// fonts' objects are not written, so each font's objects (but the font dictionary itself) must be referred to only from within it.
    /// </summary>
    private static void ShareCheck(Context context, CosDictionary trailer, List<Candidate> members, List<FontSubsetRefusal> refusals, string name)
    {
        if (members.Count < 2)
        {
            return;
        }

        var owners = new Dictionary<CosReference, Candidate>();
        var shared = new HashSet<Candidate>();
        foreach (Candidate member in members)
        {
            foreach (CosReference own in member.Own)
            {
                if (!owners.TryAdd(own, member))
                {
                    shared.Add(member);
                    shared.Add(owners[own]);
                }
            }
        }

        foreach ((CosReference? referrer, CosReference target) in context.References(trailer))
        {
            if (owners.TryGetValue(target, out Candidate? owner) && !target.Equals(owner.Reference)
                && (referrer is null || !owner.Own.Contains(referrer)))
            {
                shared.Add(owner);
            }
        }

        foreach (Candidate member in shared)
        {
            refusals.Add(new FontSubsetRefusal(member.Reference, name, "its objects are shared with other objects"));
        }

        members.RemoveAll(shared.Contains);
    }

    /// <summary>The merged objects of a set: the keeper's program, ToUnicode, <c>CIDToGIDMap</c> and <c>CIDSet</c> streams and its fonts.</summary>
    private static Written? WriteComposite(Context context, CompositeSet cluster)
    {
        var keeper = (CompositeMember)cluster.Members[0];
        var replacements = new List<(CosReference, CosObject)>();
        var programStream = (CosStream)context.Value(keeper.Program)!;
        CosReference? map = null;
        byte[] program;
        int[] cids;
        if (cluster.TrueType is { } trueType)
        {
            map = keeper.CidToGidMap ?? cluster.Members.Cast<CompositeMember>().Select(member => member.CidToGidMap).FirstOrDefault(reference => reference is not null);
            if (trueType.Build(identity: map is null) is not { } built)
            {
                return null;
            }

            // The program: the keeper's stream, its filters dropped (the save compresses it as a changed stream).
            program = built.Program;
            cids = [.. trueType.Cids];
            var programDictionary = Copy(programStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL);
            programDictionary[FontNames.Length1] = new CosInteger(program.Length);
            replacements.Add((keeper.Program, new CosStream(programDictionary, program)));

            // CIDToGIDMap: two bytes per CID up to the largest shown (§9.7.4.2, Table 115); Identity when no font of the set had a stream.
            if (map is not null)
            {
                var mapStream = (CosStream)context.Value(map)!;
                int last = trueType.Cids.LastOrDefault();
                byte[] data = new byte[(last + 1) * 2];
                foreach ((int cid, int glyph) in built.Glyphs)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(cid * 2), (ushort)glyph);
                }

                replacements.Add((map, new CosStream(Copy(mapStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL), data)));
            }
        }
        else
        {
            // A bare CID-keyed CFF program (§9.9, Table 124: FontFile3 CIDFontType0C), whatever the keeper's program was.
            CffSubsetMerger cff = cluster.Cff!;
            if (cff.Build() is not { } built)
            {
                return null;
            }

            program = built;
            cids = [.. cff.Cids];
            var programDictionary = Copy(programStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL, FontNames.Length1, FontNames.Length2, FontNames.Length3);
            programDictionary[FontNames.Subtype] = CidFontType0C;
            replacements.Add((keeper.Program, new CosStream(programDictionary, program)));
        }

        // ToUnicode: one bfchar entry per CID with text, a CID no font shows included when a font read text for it (a fallback).
        var texts = new SortedDictionary<int, string>(cluster.Texts);
        foreach ((int cid, string text) in cluster.UnshownTexts)
        {
            if (!cluster.IsShown(cid))
            {
                _ = texts.TryAdd(cid, text);
            }
        }

        var toUnicodeStream = (CosStream)context.Value(keeper.ToUnicode)!;
        replacements.Add((keeper.ToUnicode, new CosStream(Copy(toUnicodeStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL), ToUnicodeCMap(texts, 2))));

        // CIDSet (§9.8.3, Table 122): one bit per CID the program holds, high bit first.
        if (keeper.CidSet is { } cidSet)
        {
            var setStream = (CosStream)context.Value(cidSet)!;
            int last = cids.LastOrDefault();
            byte[] bits = new byte[(last / 8) + 1];
            bits[0] |= 0x80;
            foreach (int cid in cids)
            {
                bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
            }

            replacements.Add((cidSet, new CosStream(Copy(setStream.Dictionary, Filter, DecodeParms, KnownNames.Length, DL), bits)));
        }

        // The descendant: the merged W array, direct, and the map of a CIDFontType2.
        CosDictionary descendant = Copy(keeper.Descendant);
        descendant[CompositeFontNames.W] = WidthArray(cluster.Widths, keeper.DefaultWidth);
        if (cluster.TrueType is not null)
        {
            descendant[CompositeFontNames.CidToGidMap] = map is null ? CompositeFontNames.Identity : map;
        }
        if (keeper.DescendantReference is { } descendantReference)
        {
            replacements.Add((descendantReference, descendant));
        }
        else
        {
            // A direct descendant is written in a new DescendantFonts array of the keeper's font dictionary.
            CosDictionary font = Copy(keeper.Font);
            font[CompositeFontNames.DescendantFonts] = new CosArray([descendant]);
            replacements.Add((keeper.Reference, font));
        }

        long before = cluster.Members.Sum(member => (long)member.ProgramLength);
        return new Written(replacements, before, program.Length);
    }

    /// <summary>A copy of a dictionary's entries, but <paramref name="without"/>.</summary>
    private static CosDictionary Copy(CosDictionary dictionary, params CosName[] without)
    {
        var copy = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
        {
            if (Array.IndexOf(without, entry.Key) < 0)
            {
                copy[entry.Key] = entry.Value;
            }
        }

        return copy;
    }

    /// <summary>The <c>W</c> array (§9.7.4.3): one run per range of consecutive CIDs whose width is not the default.</summary>
    private static CosArray WidthArray(SortedDictionary<int, double> widths, double defaultWidth)
    {
        var array = new CosArray();
        CosArray? run = null;
        int previous = int.MinValue;
        foreach ((int cid, double width) in widths)
        {
            if (width == defaultWidth)
            {
                continue;
            }

            if (run is null || cid != previous + 1)
            {
                run = [];
                array.Add(new CosInteger(cid));
                array.Add(run);
            }

            run.Add(Number(width));
            previous = cid;
        }

        return array;
    }

    private static CosNumber Number(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < int.MaxValue ? new CosInteger((long)value) : new CosReal(value);

    /// <summary>A ToUnicode CMap (§9.10.3, Adobe TN 5411) mapping each code of <paramref name="bytes"/> bytes (a CID, or a simple font's code) to its text.</summary>
    private static byte[] ToUnicodeCMap(SortedDictionary<int, string> texts, int bytes)
    {
        string format = bytes == 1 ? "X2" : "X4";
        var cmap = new StringBuilder();
        cmap.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        cmap.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        cmap.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        cmap.Append(bytes == 1 ? "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" : "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        KeyValuePair<int, string>[] entries = [.. texts];
        for (int start = 0; start < entries.Length; start += 100)
        {
            int count = Math.Min(100, entries.Length - start);
            cmap.Append(CultureInfo.InvariantCulture, $"{count} beginbfchar\n");
            for (int index = start; index < start + count; index++)
            {
                cmap.Append('<').Append(entries[index].Key.ToString(format, CultureInfo.InvariantCulture)).Append("> <");
                foreach (char unit in entries[index].Value)
                {
                    cmap.Append(CultureInfo.InvariantCulture, $"{(int)unit:X4}");
                }

                cmap.Append(">\n");
            }

            cmap.Append("endbfchar\n");
        }

        cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(cmap.ToString());
    }

    /// <summary>The objects a save writes, looked up by reference, and the services the analysis needs.</summary>
    private sealed partial class Context(
        List<(CosReference Reference, CosObject Value)> kept,
        Dictionary<CosReference, int> objects,
        Func<CosObject, bool> excluded,
        StreamDecoder streams,
        PdfDocument document)
    {
        private List<(CosReference? Referrer, CosReference Target)>? _references;

        /// <summary>Gets the document saved.</summary>
        public PdfDocument Document => document;

        /// <summary>Gets the decoder of stream data.</summary>
        public StreamDecoder Streams => streams;

        /// <summary>Whether an object must keep its own definition: a stream whose data could not be decrypted.</summary>
        public bool Excluded(CosObject value) => excluded(value);

        /// <summary>The value the save writes for a reference, or <see langword="null"/> when it writes none.</summary>
        public CosObject? Value(CosReference reference) => objects.TryGetValue(reference, out int index) ? kept[index].Value : null;

        /// <summary>A value, its reference resolved through the objects the save writes.</summary>
        public CosObject? Resolve(CosObject? value) => value is CosReference reference ? Value(reference) : value;

        /// <summary>
        /// Every reference the trailer and the objects the save writes hold: the object holding it (null for the trailer) and its
        /// target. Collected once, before any value is replaced.
        /// </summary>
        public List<(CosReference? Referrer, CosReference Target)> References(CosDictionary trailer)
        {
            if (_references is { } known)
            {
                return known;
            }

            var references = new List<(CosReference?, CosReference)>();
            var found = new List<CosReference>();
            Collect(trailer, found);
            foreach (CosReference target in found)
            {
                references.Add((null, target));
            }

            foreach ((CosReference reference, CosObject value) in kept)
            {
                found.Clear();
                Collect(value, found);
                foreach (CosReference target in found)
                {
                    references.Add((reference, target));
                }
            }

            return _references = references;
        }

        /// <summary>The objects the save writes that <paramref name="start"/>'s value reaches, itself included.</summary>
        public HashSet<CosReference> Reachable(CosReference start)
        {
            var reached = new HashSet<CosReference> { start };
            var pending = new Stack<CosReference>();
            pending.Push(start);
            var found = new List<CosReference>();
            while (pending.TryPop(out CosReference? reference))
            {
                if (Value(reference) is not { } value)
                {
                    continue;
                }

                found.Clear();
                Collect(value, found);
                foreach (CosReference target in found)
                {
                    if (reached.Add(target))
                    {
                        pending.Push(target);
                    }
                }
            }

            return reached;
        }

        /// <summary>Reads a font of the save, or says why it cannot be merged.</summary>
        public Candidate? Analyze(CosReference reference, CosDictionary font, out string? reason)
        {
            CosObject? subtype = Resolve(font.GetValueOrDefault(FontNames.Subtype));
            if (FontNames.Type3.Equals(subtype))
            {
                reason = "it is a Type 3 font, whose glyphs are content streams";
                return null;
            }

            if (FontNames.TrueType.Equals(subtype) || FontNames.Type1.Equals(subtype))
            {
                return AnalyzeSimple(reference, font, out reason);
            }

            if (!Type0.Equals(subtype))
            {
                reason = string.Create(CultureInfo.InvariantCulture, $"it is a /{(subtype as CosName)?.Value} font, which is not merged");
                return null;
            }

            try
            {
                return AnalyzeComposite(reference, font, out reason);
            }
            catch (DiagnosticException exception)
            {
                reason = $"reading it raised a diagnostic in strict mode ({exception.Diagnostic.Code})";
                return null;
            }
        }

        /// <summary>Reads a Type 0 font of the save, or says why it cannot be merged.</summary>
        private CompositeMember? AnalyzeComposite(CosReference reference, CosDictionary font, out string? reason)
        {
            if (Resolve(font.GetValueOrDefault(FontNames.Encoding)) is not CosName encoding)
            {
                reason = "its encoding is an embedded CMap";
                return null;
            }

            if (!font.TryGetValue(CompositeFontNames.DescendantFonts, out CosObject? descendants)
                || Resolve(descendants) is not CosArray { Count: 1 } array
                || Resolve(array[0]) is not CosDictionary descendant)
            {
                reason = "it has no single descendant font";
                return null;
            }

            CosObject? subtype = Resolve(descendant.GetValueOrDefault(FontNames.Subtype));
            bool cff = CompositeFontNames.CidFontType0.Equals(subtype);
            if (!cff && !CompositeFontNames.CidFontType2.Equals(subtype))
            {
                reason = "its descendant is neither a CIDFontType0 nor a CIDFontType2 font";
                return null;
            }

            if (!descendant.TryGetValue(FontNames.FontDescriptor, out CosObject? descriptorValue) || Resolve(descriptorValue) is not CosDictionary descriptor
                || !descriptor.TryGetValue(cff ? FontNames.FontFile3 : FontNames.FontFile2, out CosObject? programValue) || programValue is not CosReference program
                || Value(program) is not CosStream programStream || excluded(programStream))
            {
                reason = cff ? "it has no embedded CFF program (FontFile3) the save can read" : "it has no embedded TrueType program the save can read";
                return null;
            }

            if (!font.TryGetValue(CompositeFontNames.ToUnicode, out CosObject? toUnicodeValue) || toUnicodeValue is not CosReference toUnicode
                || Value(toUnicode) is not CosStream toUnicodeStream || excluded(toUnicodeStream)
                || toUnicodeStream.Dictionary.ContainsKey(CompositeFontNames.UseCMap))
            {
                reason = "it has no ToUnicode CMap stream of its own";
                return null;
            }

            CosReference? map = null;
            CosStream? mapStream = null;
            if (!cff && descendant.TryGetValue(CompositeFontNames.CidToGidMap, out CosObject? mapValue))
            {
                if (mapValue is CosReference mapReference && Value(mapReference) is CosStream stream && !excluded(stream))
                {
                    (map, mapStream) = (mapReference, stream);
                }
                else if (!CompositeFontNames.Identity.Equals(Resolve(mapValue)))
                {
                    reason = "its CIDToGIDMap is neither Identity nor a stream the save can read";
                    return null;
                }
            }

            CosReference? cidSet = null;
            if (descriptor.TryGetValue(FontNames.CidSet, out CosObject? setValue))
            {
                if (setValue is not CosReference setReference || Value(setReference) is not CosStream setStream || excluded(setStream))
                {
                    reason = "its CIDSet is not a stream the save can read";
                    return null;
                }

                cidSet = setReference;
            }

            ReadOnlyMemory<byte> data = streams.Decode(programStream);
            TrueTypeGlyphTable? table = null;
            CffMergeSource? cffSource = null;
            if (cff)
            {
                if ((cffSource = OpenCff(programStream, data, out reason)) is null)
                {
                    return null;
                }
            }
            else if (SfntFile.Open(data, new FontProgramContext()) is not { } sfnt || (table = TrueTypeGlyphTable.Open(sfnt)) is null)
            {
                reason = "its program is not a usable TrueType program";
                return null;
            }

            // Widths come from the font view, as text extraction and rendering read them (§9.7.4.3), so a damaged W or DW entry the
            // view repairs gives each CID the width it advances by; the W array is read here only for the CIDs it lists.
            var fontView = PdfFont.Create(Document, font, reference) as PdfType0Font;
            if (fontView?.DescendantFont is not { } metrics)
            {
                reason = "its descendant font cannot be read";
                return null;
            }

            ToUnicodeMap unicode = ToUnicodeMap.Parse(streams.Decode(toUnicodeStream).Span, new CMapContext());
            double defaultWidth = metrics.DefaultWidth;
            Dictionary<int, double> widths = ReadWidths(Resolve(descendant.TryGetValue(CompositeFontNames.W, out CosObject? w) ? w : null));

            // The CIDs the font shows, and the glyph of each.
            var glyphs = new Dictionary<int, int>();
            if (cffSource is { Font: var cffFont })
            {
                // §9.7.4.2: through the charset of a CID-keyed program; a program without CIDFont operators takes the CID as the glyph index.
                for (int glyph = 1; glyph < cffFont.GlyphCount; glyph++)
                {
                    int cid = cffFont.IsCidKeyed ? (glyph < cffFont.Charset.Length ? cffFont.Charset[glyph] : 0) : glyph;
                    if (cid > 0 && !CffSubsetMerger.IsBlank(cffSource, glyph) && (!cffFont.IsCidKeyed || (cffFont.TryGetGlyphForCid(cid, out int first) && first == glyph)))
                    {
                        glyphs[cid] = glyph;
                    }
                }
            }
            else if (mapStream is not null)
            {
                ReadOnlySpan<byte> entries = streams.Decode(mapStream).Span;
                for (int cid = 1; (cid * 2) + 2 <= entries.Length; cid++)
                {
                    int glyph = BinaryPrimitives.ReadUInt16BigEndian(entries[(cid * 2)..]);
                    if (glyph != 0)
                    {
                        glyphs[cid] = glyph;
                    }
                }
            }
            else
            {
                for (int glyph = 1; glyph < table!.Value.Count; glyph++)
                {
                    if (!table.Value.Data(glyph).IsEmpty)
                    {
                        glyphs[glyph] = glyph;
                    }
                }
            }

            Span<char> buffer = stackalloc char[FontUnicode.MaxLength];
            var texts = new Dictionary<int, string>();
            foreach (uint code in unicode.ListCodes(ushort.MaxValue))
            {
                int cid = (int)code;
                if (!texts.ContainsKey(cid) && unicode.TryMap(code, 2, buffer, out int written, out _))
                {
                    texts[cid] = new string(buffer[..written]);
                }
            }

            foreach (int cid in widths.Keys.Concat(texts.Keys))
            {
                if (cid > 0 && !glyphs.ContainsKey(cid))
                {
                    glyphs[cid] = cffSource is { Font: var listed }
                        ? (listed.IsCidKeyed ? (listed.TryGetGlyphForCid(cid, out int glyph) ? glyph : 0) : (cid < listed.GlyphCount ? cid : 0))
                        : mapStream is null && cid < table!.Value.Count ? cid : 0;
                }
            }

            // Each shown CID's text as extraction reads it (§9.10.2): with an Identity CMap the code is the CID, so the font view gives
            // it, a fallback past the ToUnicode CMap included (the program's own cmap, say), which the merged ToUnicode CMap then
            // carries. With another CMap only the ToUnicode CMap is read, so a shown CID it does not map cannot be carried over.
            PdfType0Font? view = encoding.Value is "Identity-H" or "Identity-V" ? fontView : null;
            var shown = new Dictionary<int, (double Width, string? Text)>(glyphs.Count);
            foreach (int cid in glyphs.Keys)
            {
                string? text = texts.GetValueOrDefault(cid);
                if (view is not null)
                {
                    int written = view.GetUnicode(new CharacterCode((uint)cid, 2, IsValid: true), buffer, out _);
                    text = new string(buffer[..written]);
                }
                else if (text is null)
                {
                    reason = string.Create(CultureInfo.InvariantCulture, $"CID {cid} has no ToUnicode text and its CMap is not Identity");
                    return null;
                }

                shown[cid] = (metrics.GetWidth(cid), text);
            }

            // The text of each CID the font does not show whose glyph extraction still reads text for through a fallback (the
            // program's own cmap, say, for a blank glyph with no W or ToUnicode entry): with an Identity CMap the merged ToUnicode
            // CMap carries it when no font of the set shows the CID, so a merge does not change what such a code extracts.
            var unshown = new Dictionary<int, string>();
            if (view is not null)
            {
                int count = cffSource is { Font: var unshownFont } ? unshownFont.GlyphCount : mapStream is null ? table!.Value.Count : 0;
                for (int glyph = 1; glyph < count; glyph++)
                {
                    int cid = cffSource is { Font: { IsCidKeyed: true } keyed } ? (glyph < keyed.Charset.Length ? keyed.Charset[glyph] : 0) : glyph;
                    if (cid <= 0 || glyphs.ContainsKey(cid) || unshown.ContainsKey(cid))
                    {
                        continue;
                    }

                    int written = view.GetUnicode(new CharacterCode((uint)cid, 2, IsValid: true), buffer, out UnicodeSource source);
                    if (source != UnicodeSource.Unmapped && written > 0)
                    {
                        unshown[cid] = new string(buffer[..written]);
                    }
                }
            }

            CosObject vertical = new CosArray([
                Resolve(descendant.GetValueOrDefault(CompositeFontNames.W2)) ?? CosNull.Instance,
                Resolve(descendant.GetValueOrDefault(CompositeFontNames.DW2)) ?? CosNull.Instance,
                Resolve(descendant.GetValueOrDefault(CompositeFontNames.CidSystemInfo)) ?? CosNull.Instance,
                new CosReal(defaultWidth),
            ]);

            HashSet<CosReference> own = Reachable(reference);
            reason = null;
            return new CompositeMember(
                reference,
                font,
                descendant,
                array[0] as CosReference,
                encoding,
                vertical,
                program,
                programStream.EncodedLength,
                toUnicode,
                map,
                cidSet,
                defaultWidth,
                table,
                cffSource,
                glyphs,
                shown,
                unshown,
                own);
        }

        /// <summary>
        /// Opens a <c>FontFile3</c> program as a bare CFF program: a <c>CIDFontType0C</c> or <c>Type1C</c> stream as it is, an
        /// <c>OpenType</c> stream's <c>CFF </c> table (§9.9, Table 124).
        /// </summary>
        private static CffMergeSource? OpenCff(CosStream stream, ReadOnlyMemory<byte> data, out string? reason)
        {
            if (stream.Dictionary.TryGetValue(FontNames.Subtype, out CosObject? kind) && OpenType.Equals(kind))
            {
                if (SfntFile.Open(data, new FontProgramContext()) is not { } sfnt || !sfnt.TryGetTable(SfntFile.Tag("CFF "), out ReadOnlyMemory<byte> table))
                {
                    reason = "its OpenType program has no CFF table";
                    return null;
                }

                data = table;
            }

            return CffSubsetMerger.Open(data, out reason);
        }

        /// <summary>The widths a <c>W</c> array (§9.7.4.3) lists: <c>c [w1 w2 …]</c> and <c>cfirst clast w</c>.</summary>
        private Dictionary<int, double> ReadWidths(CosObject? value)
        {
            var widths = new Dictionary<int, double>();
            if (value is not CosArray array)
            {
                return widths;
            }

            for (int index = 0; index < array.Count;)
            {
                // A group starts with an integer CID, and a range ends with one; the font view ignores the rest of the array past a
                // group that does not (§9.7.4.3), so the CIDs listed here are the ones it reads.
                if (Resolve(array[index]) is not CosInteger first || index + 1 >= array.Count)
                {
                    break;
                }

                int start = (int)Math.Clamp(first.Value, int.MinValue, int.MaxValue);
                if (Resolve(array[index + 1]) is CosArray run)
                {
                    for (int offset = 0; offset < run.Count && start + offset <= ushort.MaxValue; offset++)
                    {
                        if (Resolve(run[offset]) is CosNumber width)
                        {
                            widths[start + offset] = width.ToDouble();
                        }
                    }

                    index += 2;
                }
                else if (index + 2 < array.Count && Resolve(array[index + 1]) is CosInteger last && Resolve(array[index + 2]) is CosNumber width)
                {
                    for (int cid = Math.Max(start, 0); cid <= Math.Min(last.Value, ushort.MaxValue); cid++)
                    {
                        widths[cid] = width.ToDouble();
                    }

                    index += 3;
                }
                else
                {
                    break;
                }
            }

            return widths;
        }

        /// <summary>Adds every reference <paramref name="value"/> holds, a stream's dictionary's included, to <paramref name="found"/>.</summary>
        private static void Collect(CosObject value, List<CosReference> found)
        {
            switch (value)
            {
                case CosReference reference:
                    found.Add(reference);
                    break;
                case CosArray array:
                    foreach (CosObject item in array)
                    {
                        Collect(item, found);
                    }

                    break;
                case CosDictionary dictionary:
                    foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
                    {
                        Collect(entry.Value, found);
                    }

                    break;
                case CosStream stream:
                    Collect(stream.Dictionary, found);
                    break;
            }
        }
    }

    /// <summary>A font that can be merged: its reference, the objects only it reaches and its program's length.</summary>
    private abstract class Candidate(CosReference reference, HashSet<CosReference> own, int programLength)
    {
        public CosReference Reference { get; } = reference;

        public HashSet<CosReference> Own { get; } = own;

        public int ProgramLength { get; } = programLength;

        /// <summary>A set of fonts of this kind, empty.</summary>
        public abstract MergeSet CreateSet();
    }

    /// <summary>A set of fonts that merge into one.</summary>
    private abstract class MergeSet
    {
        public List<Candidate> Members { get; } = [];

        /// <summary>Adds a font, unless it conflicts with the set's; says why not.</summary>
        public abstract bool TryAdd(Candidate member, out string? reason);

        /// <summary>The values that replace the keeper's objects, or <see langword="null"/> when the merged program cannot be written.</summary>
        public abstract Written? Write(Context context);
    }

    /// <summary>A Type 0 font that can be merged: its objects and what it shows.</summary>
    private sealed class CompositeMember(
        CosReference reference,
        CosDictionary font,
        CosDictionary descendant,
        CosReference? descendantReference,
        CosName encoding,
        CosObject compared,
        CosReference program,
        int programLength,
        CosReference toUnicode,
        CosReference? cidToGidMap,
        CosReference? cidSet,
        double defaultWidth,
        TrueTypeGlyphTable? table,
        CffMergeSource? cff,
        Dictionary<int, int> glyphs,
        Dictionary<int, (double Width, string? Text)> shown,
        Dictionary<int, string> unshown,
        HashSet<CosReference> own) : Candidate(reference, own, programLength)
    {
        public CosDictionary Font { get; } = font;

        public CosDictionary Descendant { get; } = descendant;

        public CosReference? DescendantReference { get; } = descendantReference;

        public CosName Encoding { get; } = encoding;

        public CosObject Compared { get; } = compared;

        public CosReference Program { get; } = program;

        public CosReference ToUnicode { get; } = toUnicode;

        public CosReference? CidToGidMap { get; } = cidToGidMap;

        public CosReference? CidSet { get; } = cidSet;

        public double DefaultWidth { get; } = defaultWidth;

        public TrueTypeGlyphTable? Table { get; } = table;

        public CffMergeSource? Cff { get; } = cff;

        public Dictionary<int, int> Glyphs { get; } = glyphs;

        public Dictionary<int, (double Width, string? Text)> Shown { get; } = shown;

        /// <summary>The text extraction reads for each CID the font does not show, through a fallback past its ToUnicode CMap.</summary>
        public Dictionary<int, string> Unshown { get; } = unshown;

        public override MergeSet CreateSet() => new CompositeSet(Cff is not null);
    }

    /// <summary>A set of Type 0 fonts that merge: the merged program, widths and texts so far.</summary>
    private sealed class CompositeSet(bool cff) : MergeSet
    {
        private readonly HashSet<int> _shown = [];

        public TrueTypeSubsetMerger? TrueType { get; } = cff ? null : new();

        public CffSubsetMerger? Cff { get; } = cff ? CffSubsetMerger.CidKeyed() : null;

        public SortedDictionary<int, double> Widths { get; } = [];

        public SortedDictionary<int, string> Texts { get; } = [];

        /// <summary>The text of the CIDs no font of the set shows, from the first font that reads text for each.</summary>
        public Dictionary<int, string> UnshownTexts { get; } = [];

        public override Written? Write(Context context) => WriteComposite(context, this);

        /// <summary>Whether a font of the set shows the CID.</summary>
        public bool IsShown(int cid) => _shown.Contains(cid);

        /// <summary>Adds a font, unless its kind, encoding, vertical metrics, CID system, widths, texts or outlines conflict with the set's.</summary>
        public override bool TryAdd(Candidate candidate, out string? reason)
        {
            if (candidate is not CompositeMember member)
            {
                reason = "it is a simple font and the others are Type 0 fonts";
                return false;
            }

            if ((member.Cff is not null) != cff)
            {
                reason = cff ? "its outlines are TrueType and the others' are CFF" : "its outlines are CFF and the others' are TrueType";
                return false;
            }

            if (Members.Count > 0)
            {
                var first = (CompositeMember)Members[0];
                if (!first.Encoding.Equals(member.Encoding))
                {
                    reason = $"its encoding /{member.Encoding.Value} is not /{first.Encoding.Value}";
                    return false;
                }

                if (!CosObject.DeepEquals(first.Compared, member.Compared))
                {
                    reason = "its CIDSystemInfo, DW, W2 or DW2 differs";
                    return false;
                }

                foreach ((int cid, (double width, string? text)) in member.Shown)
                {
                    if (!_shown.Contains(cid))
                    {
                        continue;
                    }

                    if (Math.Abs(Widths[cid] - width) > 1e-3)
                    {
                        reason = string.Create(CultureInfo.InvariantCulture, $"CID {cid} has the width {width}, not {Widths[cid]}");
                        return false;
                    }

                    if (!string.Equals(Texts.GetValueOrDefault(cid), text, StringComparison.Ordinal))
                    {
                        reason = string.Create(CultureInfo.InvariantCulture, $"CID {cid} maps to other text in its ToUnicode CMap");
                        return false;
                    }
                }
            }

            if (TrueType is not null ? !TrueType.TryAdd(member.Table!.Value, member.Glyphs, out reason) : !Cff!.TryAdd(member.Cff!, member.Glyphs, out reason))
            {
                return false;
            }

            foreach ((int cid, (double width, string? text)) in member.Shown)
            {
                if (_shown.Add(cid))
                {
                    Widths[cid] = width;
                    if (text is not null)
                    {
                        Texts[cid] = text;
                    }
                }
            }

            foreach ((int cid, string text) in member.Unshown)
            {
                _ = UnshownTexts.TryAdd(cid, text);
            }

            Members.Add(member);
            return true;
        }
    }

    /// <summary>The values that replace a set's keeper's objects, and the program bytes before and after.</summary>
    private sealed record Written(List<(CosReference, CosObject)> Replacements, long Before, long After);
}

/// <summary>The signature of <see cref="FontSubsetMerge.Apply"/>, which <see cref="PdfSaveOptions.MergeFontSubsets"/> hands the save.</summary>
/// <param name="kept">The objects the save writes.</param>
/// <param name="trailer">The trailer the save writes.</param>
/// <param name="excluded">Whether an object must keep its own definition.</param>
/// <param name="streams">Decodes a stream's data through its filters.</param>
/// <param name="document">The document saved.</param>
/// <returns>What was merged and what was left alone.</returns>
internal delegate FontSubsetMergeResult FontSubsetMerger(
    List<(CosReference Reference, CosObject Value)> kept,
    CosDictionary trailer,
    Func<CosObject, bool> excluded,
    StreamDecoder streams,
    PdfDocument document);

/// <summary>A font <see cref="FontSubsetMerge"/> left alone, and why.</summary>
/// <param name="Font">The font dictionary.</param>
/// <param name="Name">The font's name after its subset tag.</param>
/// <param name="Reason">Why it was not merged.</param>
internal readonly record struct FontSubsetRefusal(CosReference Font, string Name, string Reason);

/// <summary>What <see cref="FontSubsetMerge.Apply"/> merged.</summary>
/// <param name="Aliases">Each font left out, mapped to the font written in its place.</param>
/// <param name="Replaced">The objects written with merged values instead of their own.</param>
/// <param name="Sets">The number of sets of fonts merged, each into one font.</param>
/// <param name="Removed">The number of objects left out.</param>
/// <param name="ProgramBytesBefore">The encoded length of the merged fonts' programs.</param>
/// <param name="ProgramBytesAfter">The length of the merged programs, before the save compresses them.</param>
/// <param name="Refusals">The fonts that share a name with another font but were left alone.</param>
internal sealed record FontSubsetMergeResult(
    IReadOnlyDictionary<CosReference, CosReference> Aliases,
    IReadOnlySet<CosReference> Replaced,
    int Sets,
    int Removed,
    long ProgramBytesBefore,
    long ProgramBytesAfter,
    IReadOnlyList<FontSubsetRefusal> Refusals);
