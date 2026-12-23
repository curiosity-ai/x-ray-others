using System.Globalization;
using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// The Type 3 fonts that carry one color program's color glyphs in a document: each glyph shown gets a one-byte code in one of
/// them and a glyph procedure written once; a font full at <see cref="CodesPerFont"/> glyphs is followed by another.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.6.4 (Type 3 fonts, Table 110), §9.6.5.3 (their encodings: a <c>Differences</c> array naming each glyph's
/// <c>CharProcs</c> entry), §9.6.2.1 (<c>FirstChar</c>, <c>LastChar</c>, <c>Widths</c>), §9.8 (the font descriptor) and §9.10.3
/// (<c>ToUnicode</c>, which maps each code to the text the glyph was first shown for, a whole ZWJ sequence for a ligature). The
/// font matrix is <c>[0.001 0 0 0.001 0 0]</c>, so <c>Widths</c> are the same thousandths the outline font's <c>W</c> array
/// holds and a run's advances do not change when it switches font. Code 32 is never used, so word spacing (§9.3.3) never
/// applies to a color glyph. Each font has its own <c>Resources</c> naming the XObjects its procedures draw (ISO 19005-2
/// §6.2.2 forbids inherited resources).
/// </para>
/// <para>Used only by mutations (showing text), which are single-threaded.</para>
/// </remarks>
internal sealed class ColorType3Fonts
{
    /// <summary>The codes one font has: 1 to 255 without 32.</summary>
    public const int CodesPerFont = 254;

    private const int MaxMappedText = 64;

    private static readonly CosName CharProcsKey = new("CharProcs");
    private static readonly CosName FontMatrixKey = new("FontMatrix");
    private static readonly CosName DifferencesKey = new("Differences");
    private static readonly CosName FirstCharKey = new("FirstChar");
    private static readonly CosName LastCharKey = new("LastChar");
    private static readonly CosName WidthsKey = new("Widths");
    private static readonly CosName Type3 = new("Type3");

    private readonly string _name;
    private readonly List<Font> _fonts = [];
    private readonly Dictionary<(int Glyph, int Strike), (int Font, byte Code)> _codes = [];

    /// <summary>Initializes the set for a program whose PostScript name is <paramref name="name"/>; no font is added yet.</summary>
    public ColorType3Fonts(string name) => _name = name;

    /// <summary>Gets the number of Type 3 fonts added so far.</summary>
    public int Count => _fonts.Count;

    /// <summary>The reference of font <paramref name="index"/>, adding the first font when there is none yet.</summary>
    public CosReference FontAt(PdfDocument document, int index)
    {
        if (_fonts.Count == 0)
        {
            _fonts.Add(new Font(document, _name, 0));
        }

        return _fonts[index].Reference;
    }

    /// <summary>The font and code a glyph drawn from <paramref name="strike"/> was given, if it was shown before.</summary>
    public bool TryGet(int glyph, int strike, out CosReference font, out byte code)
    {
        if (_codes.TryGetValue((glyph, strike), out (int Font, byte Code) found))
        {
            (font, code) = (_fonts[found.Font].Reference, found.Code);
            return true;
        }

        (font, code) = (default!, 0);
        return false;
    }

    /// <summary>
    /// Adds a glyph the first time it is shown (its procedure from <paramref name="write"/>, its width, its text in
    /// <c>ToUnicode</c>), or maps it to <paramref name="text"/> when it was added without text.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="glyph">The glyph id.</param>
    /// <param name="strike">The bitmap strike it is drawn from (0 for a <c>COLR</c> glyph).</param>
    /// <param name="width">Its advance in thousandths of text space.</param>
    /// <param name="text">The text it is shown for; empty for a glyph that shows no text of its own.</param>
    /// <param name="write">Writes its procedure into the font's resources; <see langword="null"/> when its color data is malformed.</param>
    /// <param name="mapped">Whether <c>ToUnicode</c> maps the glyph to exactly <paramref name="text"/>.</param>
    /// <returns><see langword="false"/> when <paramref name="write"/> failed: the glyph is not added.</returns>
    public bool Include(PdfDocument document, int glyph, int strike, double width, ReadOnlySpan<char> text, Func<CanvasResources, (byte[] Procedure, PdfRectangle Bounds)?> write, out bool mapped)
    {
        if (_codes.TryGetValue((glyph, strike), out (int Font, byte Code) known))
        {
            mapped = _fonts[known.Font].Map(document, known.Code, text);
            return true;
        }

        _ = FontAt(document, 0);
        if (_fonts[^1].IsFull)
        {
            _fonts.Add(new Font(document, _name, _fonts.Count));
        }

        Font font = _fonts[^1];
        if (write(font.Resources(document)) is not { } procedure)
        {
            mapped = false;
            return false;
        }

        string name = strike == 0 ? string.Create(CultureInfo.InvariantCulture, $"g{glyph}") : string.Create(CultureInfo.InvariantCulture, $"g{glyph}.s{strike}");
        byte code = font.Add(document, name, width, procedure.Procedure, procedure.Bounds);
        _codes[(glyph, strike)] = (_fonts.Count - 1, code);
        mapped = font.Map(document, code, text);
        return true;
    }

    /// <summary>One Type 3 font: its objects and the glyphs it has.</summary>
    private sealed class Font
    {
        private readonly CosReference _charProcs;
        private readonly CosReference _toUnicode;
        private readonly CosReference _descriptor;
        private readonly SortedDictionary<byte, (string Name, double Width)> _glyphs = [];
        private readonly Dictionary<byte, string> _texts = [];
        private PdfRectangle _bounds;
        private int _next = 1;

        public Font(PdfDocument document, string name, int index)
        {
            string fontName = index == 0 ? name + "-Color" : string.Create(CultureInfo.InvariantCulture, $"{name}-Color{index + 1}");
            _charProcs = document.AddObject(new CosDictionary());
            _toUnicode = document.AddObject(new CosStream(new CosDictionary(), ToUnicodeCMap()));
            _descriptor = document.AddObject(new CosDictionary
            {
                [KnownNames.Type] = new CosName("FontDescriptor"),
                [FontNames.FontName] = new CosName(fontName),
                [FontNames.Flags] = new CosInteger(4),
                [FontNames.FontBBox] = Box(default),
                [FontNames.ItalicAngle] = new CosInteger(0),
            });
            Reference = document.AddObject(new CosDictionary
            {
                [KnownNames.Type] = FontNames.Font,
                [FontNames.Subtype] = Type3,
                [FontNames.FontBBox] = Box(default),
                [FontMatrixKey] = new CosArray([new CosReal(0.001), new CosInteger(0), new CosInteger(0), new CosReal(0.001), new CosInteger(0), new CosInteger(0)]),
                [CharProcsKey] = _charProcs,
                [FontNames.Encoding] = new CosDictionary { [KnownNames.Type] = new CosName("Encoding"), [DifferencesKey] = new CosArray() },
                [FirstCharKey] = new CosInteger(1),
                [LastCharKey] = new CosInteger(1),
                [WidthsKey] = new CosArray([new CosInteger(0)]),
                [KnownNames.Resources] = new CosDictionary(),
                [FontNames.FontDescriptor] = _descriptor,
                [CompositeFontNames.ToUnicode] = _toUnicode,
            });
            document.RequireFeature(Writing.VersionedFeatures.Type3Font);
        }

        public CosReference Reference { get; }

        public bool IsFull => _glyphs.Count >= CodesPerFont;

        /// <summary>The font's resource dictionary, through which its procedures name XObjects.</summary>
        public CanvasResources Resources(PdfDocument document)
        {
            var font = (CosDictionary)document.Resolve(Reference);
            if (!font.TryGetValue(KnownNames.Resources, out CosObject? value) || document.Resolve(value) is not CosDictionary resources)
            {
                resources = [];
                font[KnownNames.Resources] = resources;
            }

            return new CanvasResources(document, resources);
        }

        /// <summary>Adds a glyph procedure under the next free code and rewrites the encoding, widths and bounding box.</summary>
        public byte Add(PdfDocument document, string name, double width, byte[] procedure, PdfRectangle bounds)
        {
            byte code = (byte)_next;
            _next += _next == 31 ? 2 : 1;
            _glyphs[code] = (name, width);
            var glyphName = new CosName(name);
            ((CosDictionary)document.Resolve(_charProcs))[glyphName] = document.AddObject(new CosStream(new CosDictionary(), procedure));
            if (bounds.Right > bounds.Left && bounds.Top > bounds.Bottom)
            {
                _bounds = _bounds.Right > _bounds.Left
                    ? new PdfRectangle(Math.Min(_bounds.Left, bounds.Left), Math.Min(_bounds.Bottom, bounds.Bottom), Math.Max(_bounds.Right, bounds.Right), Math.Max(_bounds.Top, bounds.Top))
                    : bounds;
            }

            var font = (CosDictionary)document.Resolve(Reference);
            var differences = new CosArray();
            int previous = -2;
            foreach ((byte glyphCode, (string glyphNameText, double _)) in _glyphs)
            {
                if (glyphCode != previous + 1)
                {
                    differences.Add(new CosInteger(glyphCode));
                }

                differences.Add(new CosName(glyphNameText));
                previous = glyphCode;
            }

            font[FontNames.Encoding] = new CosDictionary { [KnownNames.Type] = new CosName("Encoding"), [DifferencesKey] = differences };
            byte first = _glyphs.Keys.First(), last = _glyphs.Keys.Last();
            var widths = new CosArray();
            for (int index = first; index <= last; index++)
            {
                widths.Add(_glyphs.TryGetValue((byte)index, out (string Name, double Width) glyph) ? Number(glyph.Width) : new CosInteger(0));
            }

            font[FirstCharKey] = new CosInteger(first);
            font[LastCharKey] = new CosInteger(last);
            font[WidthsKey] = widths;
            font[FontNames.FontBBox] = Box(_bounds);
            if (document.Resolve(_descriptor) is CosDictionary descriptor)
            {
                descriptor[FontNames.FontBBox] = Box(_bounds);
            }

            return code;
        }

        /// <summary>Maps <paramref name="code"/> to <paramref name="text"/> in <c>ToUnicode</c> when it has no text yet; whether it maps to exactly that text.</summary>
        public bool Map(PdfDocument document, byte code, ReadOnlySpan<char> text)
        {
            if (_texts.TryGetValue(code, out string? existing))
            {
                return text.SequenceEqual(existing);
            }

            if (text.IsEmpty || text.Length > MaxMappedText)
            {
                return false;
            }

            _texts[code] = text.ToString();
            if (document.Resolve(_toUnicode) is CosStream stream)
            {
                stream.EncodedData = ToUnicodeCMap();
            }

            return true;
        }

        private static CosArray Box(PdfRectangle box) =>
            new([Number(Math.Floor(box.Left)), Number(Math.Floor(box.Bottom)), Number(Math.Ceiling(box.Right)), Number(Math.Ceiling(box.Top))]);

        private static CosNumber Number(double value) =>
            value == Math.Floor(value) && Math.Abs(value) < int.MaxValue ? new CosInteger((long)value) : new CosReal(Math.Round(value, 3));

        /// <summary>A ToUnicode CMap mapping each one-byte code to its text (§9.10.3, Adobe TN 5411).</summary>
        private byte[] ToUnicodeCMap()
        {
            var cmap = new StringBuilder();
            cmap.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
            cmap.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
            cmap.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
            cmap.Append("1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
            KeyValuePair<byte, string>[] entries = [.. _texts.OrderBy(static entry => entry.Key)];
            for (int start = 0; start < entries.Length; start += 100)
            {
                int count = Math.Min(100, entries.Length - start);
                cmap.Append(CultureInfo.InvariantCulture, $"{count} beginbfchar\n");
                for (int index = start; index < start + count; index++)
                {
                    cmap.Append(CultureInfo.InvariantCulture, $"<{entries[index].Key:X2}> <");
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
    }
}
