using System.Text;

namespace XRay.Publisher.Internal;

/// <summary>Reads the text of a publication and its formats: the stream Quill/QuillSub/CONTENTS.</summary>
internal sealed class QuillReader
{
    private readonly byte[] _data;
    private readonly ReadContext _context;
    private readonly List<Part> _parts = [];
    private readonly List<string> _fonts = [];
    private readonly List<Rgba?> _colours = [];
    private readonly List<(CharFields Character, ParagraphFields Paragraph)> _styles = [];
    private readonly List<(int End, CharFields Fields)> _characters = [];
    private readonly List<(int End, ParagraphFields Fields)> _paragraphs = [];

    private QuillReader(byte[] data, ReadContext context) => (_data, _context) = (data, context);

    /// <summary>The distance of tab stops that the stream sets.</summary>
    public double? DefaultTab { get; private set; }

    public Dictionary<uint, Story> Stories { get; } = [];

    /// <summary>Reads the stream.</summary>
    /// <param name="data">Its bytes.</param>
    /// <param name="colour">Turns a colour of the file into one to draw with.</param>
    /// <param name="context">The limits and the token.</param>
    public static QuillReader Read(byte[] data, Func<uint, Rgba?> colour, ReadContext context)
    {
        var reader = new QuillReader(data, context);
        reader.Read(colour);
        return reader;
    }

    private void Read(Func<uint, Rgba?> colour)
    {
        ReadDirectory();
        if (Find("TEXT") is not { } text)
        {
            return;
        }

        if (text.Length / 2 > _context.Options.MaxCharacters)
        {
            throw new PublisherFormatException("The file has more text than PublisherLoadOptions.MaxCharacters allows.");
        }

        if (Find("FONT") is { } font)
        {
            ReadFonts(font);
        }

        if (Find("PL  ") is { } colours)
        {
            ReadColours(colours, colour);
        }

        if (_parts.Find(p => p is { Tag: "STSH", Id: 1 }) is { } styles)
        {
            ReadStyles(styles);
        }

        foreach (var part in _parts)
        {
            if (part.Tag is "FDPC" or "FDPP")
            {
                ReadRanges(part, text);
            }
            else if (part.Tag == "SGP " && Blocks.Find(Blocks.Chunk(_data, part.Offset, part.End, _context), 0) is { Type: 0x22, Points: > 1 and < 10_000 } tab)
            {
                DefaultTab = tab.Points;
            }
        }

        _characters.Sort((a, b) => a.End.CompareTo(b.End));
        _paragraphs.Sort((a, b) => a.End.CompareTo(b.End));
        ReadStories(text);
    }

    private Part? Find(string tag) => _parts.Find(p => p.Tag == tag);

    private void ReadDirectory()
    {
        var seen = new HashSet<uint>();
        for (uint at = 0x18; at != uint.MaxValue && at < _data.Length && seen.Add(at);)
        {
            var count = Bytes.U16(_data, at + 2);
            for (var i = 0; i < count; i++)
            {
                _context.CountRecord();
                var entry = at + 8 + (24L * i);
                if (entry + 24 > _data.Length)
                {
                    break;
                }

                long offset = Bytes.U32(_data, entry + 16), length = Bytes.U32(_data, entry + 20);
                if (offset < _data.Length)
                {
                    _parts.Add(new Part(Encoding.Latin1.GetString(_data, (int)entry + 2, 4), Bytes.U16(_data, entry + 6), (int)offset, (int)Math.Min(offset + length, _data.Length)));
                }
            }

            at = Bytes.U32(_data, at + 4);
        }
    }

    private void ReadFonts(Part part)
    {
        var count = Bytes.U32(_data, part.Offset + 4);
        var at = part.Offset + 20 + (4L * count);
        for (var i = 0; i < count && at + 2 <= part.End; i++)
        {
            _context.CountRecord();
            var bytes = Bytes.U16(_data, at) * 2;
            var name = Bytes.Utf16(_data, at + 2, Math.Min(at + 2 + bytes, part.End)).TrimEnd('\0');
            _fonts.Add(string.IsNullOrWhiteSpace(name) ? "Times New Roman" : name);
            at += bytes + 6;
        }
    }

    private void ReadColours(Part part, Func<uint, Rgba?> colour)
    {
        var count = Bytes.U32(_data, part.Offset);
        long at = part.Offset + 12;
        for (var i = 0; i < count && at + 4 <= part.End; i++)
        {
            _colours.Add(Blocks.Find(Blocks.Chunk(_data, at, part.End, _context), 1) is { } value ? colour(value.Value) : null);
            var length = Bytes.U32(_data, at);
            if (length < 4)
            {
                break;
            }

            at += length;
        }
    }

    private void ReadStyles(Part part)
    {
        var count = Bytes.U32(_data, part.Offset + 4);
        long table = part.Offset + 20;
        for (var i = 0L; i + 1 < count && table + (4 * i) + 8 <= part.End; i += 2)
        {
            long character = table + Bytes.U32(_data, table + (4 * i)) + 2, paragraph = table + Bytes.U32(_data, table + (4 * i) + 4) + 2;
            _styles.Add((ReadCharacter(character, part.End) with { IsStyle = true }, ReadParagraph(paragraph, part.End)));
        }
    }

    private void ReadRanges(Part part, Part text)
    {
        var count = Bytes.U16(_data, part.Offset);
        long ends = part.Offset + 8, offsets = ends + (4L * count);
        for (var i = 0; i < count && offsets + (2 * i) + 2 <= part.End; i++)
        {
            var end = (int)Math.Clamp((Bytes.U32(_data, ends + (4L * i)) - (long)text.Offset) / 2, 0, text.Length / 2);
            var at = part.Offset + Bytes.U16(_data, offsets + (2L * i));
            if (part.Tag == "FDPC")
            {
                _characters.Add((end, ReadCharacter(at, part.End)));
            }
            else
            {
                _paragraphs.Add((end, ReadParagraph(at, part.End)));
            }
        }
    }

    private CharFields ReadCharacter(long at, int end)
    {
        var result = new CharFields();
        foreach (var field in Blocks.Chunk(_data, at, end, _context))
        {
            switch (field.Id)
            {
                case 0x00 when field.Type == 0x12:
                    result = result with { Token = field.Value & 0xFF };
                    break;
                case 0x02:
                    result = result with { Bold = field.Type != 0x02 };
                    break;
                case 0x03:
                    result = result with { Italic = field.Type != 0x02 };
                    break;
                case 0x10:
                    result = result with { Strike = field.Type != 0x02 };
                    break;
                case 0x0C when field.Points is > 0.1 and < 5000:
                    result = result with { Size = field.Points };
                    break;
                case 0x12:
                    result = result with { Language = field.Value };
                    break;
                case 0x1E:
                    result = result with
                    {
                        Underline = field.Value switch
                        {
                            0 => UnderlineKind.None,
                            2 => UnderlineKind.Words,
                            3 => UnderlineKind.Double,
                            4 or 17 => UnderlineKind.Dotted,
                            7 or 9 or 10 or (>= 18 and <= 22) => UnderlineKind.Dashed,
                            11 or 16 or 23 => UnderlineKind.Wavy,
                            _ => UnderlineKind.Single,
                        },
                    };
                    break;
                case 0x2E:
                    result = result with { Colour = field.Value };
                    break;
                case 0x44:
                    result = result with { Colour = Blocks.Find(Blocks.Children(_data, field, _context), 0)?.Value };
                    break;
                case 0x24:
                    foreach (var font in Blocks.Children(_data, field, _context))
                    {
                        if (font.Type == 0x88 && Blocks.Children(_data, font, _context) is { Count: > 0 } values)
                        {
                            result = result with { Font = values[0].Value };
                            break;
                        }
                    }

                    break;
                case 0x0F:
                    result = result with { Script = field.Value switch { 1 => 1, 2 => -1, _ => 0 } };
                    break;
            }
        }

        return result;
    }

    private ParagraphFields ReadParagraph(long at, int end)
    {
        var result = new ParagraphFields();
        foreach (var field in Blocks.Chunk(_data, at, end, _context))
        {
            var points = Math.Clamp(field.Points, -10_000, 10_000);
            switch (field.Id)
            {
                case 0x19:
                    result = result with { Style = field.Value };
                    break;
                case 0x04:
                    result = result with { Align = (field.Value & 0xFF) switch { 1 => TextAlign.Right, 2 => TextAlign.Centre, 6 => TextAlign.Justify, _ => TextAlign.Left } };
                    break;
                case 0x34 when (field.Value & 1) != 0 && field.Value > 1:
                    result = result with { LineHeight = Math.Min((field.Value - 1) / (8 * 12700.0), 5000), LineFactor = null };
                    break;
                case 0x34 when (field.Value & 2) != 0 && field.Value > 2:
                    result = result with { LineFactor = Math.Min((field.Value - 2) / (96 * 12700.0), 100), LineHeight = null };
                    break;
                case 0x12:
                    result = result with { Before = Math.Max(0, points) };
                    break;
                case 0x13:
                    result = result with { After = Math.Max(0, points) };
                    break;
                case 0x0D:
                    result = result with { Left = points };
                    break;
                case 0x0E:
                    result = result with { Right = points };
                    break;
                case 0x0C:
                    result = result with { FirstLine = points };
                    break;
                case 0x02:
                    result = result with { BulletSize = Math.Max(0, points) };
                    break;
                case 0x03:
                    result = result with { BulletFont = field.Value };
                    break;
                case 0x06:
                    result = result with { TextAfterBullet = points };
                    break;
                case 0x1C:
                    result = result with { KeepsWords = field.Type == 0x0A };
                    break;
                case 0x32:
                    var stops = new List<double>();
                    if (Blocks.Find(Blocks.Children(_data, field, _context), 0x28) is { } array)
                    {
                        foreach (var entry in Blocks.Children(_data, array, _context))
                        {
                            if (stops.Count < 256 && Blocks.Find(Blocks.Children(_data, entry, _context), 0) is { Points: >= 0 } position)
                            {
                                stops.Add(position.Points);
                            }
                        }
                    }

                    stops.Sort();
                    result = result with { Tabs = stops };
                    break;
                case 0x57:
                    var list = Blocks.Children(_data, field, _context);
                    result = result with { List = (Blocks.Find(list, 0)?.Value ?? 0xFF, Blocks.Find(list, 1)?.Value ?? 0) };
                    break;
                case 0x08 or 0x2C or 0x2D when field.Value != 0:
                    _context.Warn("A drop cap is drawn as ordinary text.");
                    break;
            }
        }

        return result;
    }

    private void ReadStories(Part text)
    {
        if (Find("SYID") is not { } ids || Find("STRS") is not { } lengths)
        {
            _context.Warn("The stories of the text are not marked; the text was not read.");
            return;
        }

        var count = Math.Min(Bytes.U32(_data, ids.Offset + 4), Bytes.U32(_data, lengths.Offset));
        var table = lengths.Offset + 4 + (long)Bytes.U32(_data, lengths.Offset + 4);
        var order = new List<(Story Story, int Start, int Length)>();
        long position = 0;
        for (var i = 0L; i < count && ids.Offset + 12 + (4 * i) <= ids.End && table + 4 + (4 * i) <= lengths.End; i++)
        {
            _context.CountRecord();
            var length = Math.Min(Bytes.U32(_data, table + (4 * i)), (text.Length / 2) - position);
            var story = new Story(Bytes.U32(_data, ids.Offset + 8 + (4 * i)));
            order.Add((story, (int)position, (int)length));
            Stories.TryAdd(story.Id, story);
            story.Paragraphs = ReadParagraphs(text, (int)position, (int)(position + length));
            position += length;
        }

        foreach (var part in _parts)
        {
            if (part.Tag != "TCD " || part.Id >= order.Count)
            {
                continue;
            }

            var (story, start, length) = order[part.Id];
            var cells = Bytes.U32(_data, part.Offset) + 1L;
            var ends = new List<List<Paragraph>>();
            var at = 0L;
            for (var i = 0L; i < cells && part.Offset + 16 + (4 * i) <= part.End; i++)
            {
                _context.CountRecord();
                var end = Math.Clamp(Bytes.U32(_data, part.Offset + 12 + (4 * i)) + (i < cells - 1 ? 1L : 0), at, length);
                ends.Add(ReadParagraphs(text, (int)(start + at), (int)(start + end)));
                at = end;
            }

            story.Cells = ends;
        }
    }

    private List<Paragraph> ReadParagraphs(Part text, int start, int end)
    {
        var result = new List<Paragraph>();
        while (start < end)
        {
            _context.CountRecord();
            var stop = start;
            while (stop < end && Bytes.U16(_data, text.Offset + (2L * stop)) != '\r')
            {
                stop++;
            }

            var index = IndexOf(_paragraphs, start);
            var fields = index < _paragraphs.Count ? _paragraphs[index].Fields : new ParagraphFields();
            var (styleCharacter, styleParagraph) = fields.Style is { } style && style < _styles.Count ? _styles[(int)style] : _styles.Count > 0 ? _styles[0] : (new CharFields(), new ParagraphFields());
            var paragraph = new Paragraph { Format = Format(fields.Over(styleParagraph).Over(_styles.Count > 0 ? _styles[0].Paragraph : new ParagraphFields())) };
            var at = start;
            var range = IndexOf(_characters, start);
            do
            {
                var next = range < _characters.Count ? Math.Min(stop, _characters[range].End) : stop;
                var own = range < _characters.Count ? _characters[range].Fields : new CharFields();
                var format = Format(own.Over(styleCharacter));
                var part = Clean(Bytes.Utf16(_data, text.Offset + (2L * at), text.Offset + (2L * next)));
                part = part == "#" && own.Token is 5 or 6 ? own.Token == 5 ? Paragraph.PageNumber.ToString() : "" : part;
                if (part.Length > 0 || (paragraph.Runs.Count == 0 && next >= stop))
                {
                    if (paragraph.Runs.Count > 0 && paragraph.Runs[^1].Format == format)
                    {
                        paragraph.Runs[^1] = (paragraph.Runs[^1].Text + part, format);
                    }
                    else
                    {
                        paragraph.Runs.Add((part, format));
                    }
                }

                at = Math.Max(at, next);
                range++;
            }
            while (at < stop);

            result.Add(paragraph);
            start = stop + 1;
        }

        return result;
    }

    /// <summary>Drops characters that mark fields and anchors, and turns the line break within a paragraph into its Unicode character.</summary>
    internal static string Clean(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\0', '\u001F'))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\v' or '\n')
            {
                result.Append('\u2028');
            }
            else if (c is >= ' ' or '\t')
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    /// <summary>The first range that ends after a position.</summary>
    private static int IndexOf<T>(List<(int End, T Fields)> ranges, int position)
    {
        int low = 0, high = ranges.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ranges[middle].End <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private CharFormat Format(CharFields fields) => new()
    {
        Font = fields.Font is { } font && font < _fonts.Count ? _fonts[(int)font] : "Times New Roman",
        Size = fields.Size ?? 10,
        Bold = fields.Bold ?? false,
        Italic = fields.Italic ?? false,
        Strike = fields.Strike ?? false,
        Underline = fields.Underline ?? UnderlineKind.None,
        Script = fields.Script ?? 0,
        IsEnglish = (fields.Language & 0x3FF) == 9,
        Colour = fields.Colour is { } index && index < _colours.Count ? _colours[(int)index] ?? Rgba.Black : Rgba.Black,
    };

    private ParagraphFormat Format(ParagraphFields fields)
    {
        if (fields.List is { Kind: not 0xFF, Bullet: 0 })
        {
            _context.Warn("The numbers of a numbered list are not shown.");
        }

        return new ParagraphFormat
        {
            Align = fields.Align ?? TextAlign.Left,
            Left = fields.Left ?? 0,
            Right = fields.Right ?? 0,
            FirstLine = fields.FirstLine ?? 0,
            Before = fields.Before ?? 0,
            After = fields.After ?? 0,
            LineHeight = fields.LineHeight,
            LineFactor = fields.LineFactor ?? 1,
            Bullet = fields.List is { Bullet: >= ' ' and var bullet } && Rune.IsValid(bullet) ? new Rune(bullet).ToString() : null,
            BulletFont = fields.BulletFont is { } font && font < _fonts.Count ? _fonts[(int)font] : null,
            BulletSize = fields.BulletSize ?? 0,
            TextAfterBullet = fields.TextAfterBullet,
            Tabs = fields.Tabs ?? [],
            KeepsWords = fields.KeepsWords ?? false,
        };
    }

    private sealed record Part(string Tag, int Id, int Offset, int End)
    {
        public int Length => Math.Max(0, End - Offset);
    }

    private sealed record CharFields
    {
        public bool IsStyle { get; init; }

        /// <summary>What the character "#" of the range stands for: 5 is the number of the page, 6 the anchor of a hyperlink.</summary>
        public uint? Token { get; init; }

        public uint? Font { get; init; }

        public double? Size { get; init; }

        public uint? Colour { get; init; }

        public bool? Bold { get; init; }

        public bool? Italic { get; init; }

        public bool? Strike { get; init; }

        public UnderlineKind? Underline { get; init; }

        public int? Script { get; init; }

        public uint? Language { get; init; }

        /// <summary>These fields, and those of a style where there are none. A style without a size is 12 points.</summary>
        public CharFields Over(CharFields style) => new()
        {
            Font = Font ?? style.Font ?? 0,
            Language = Language ?? style.Language,
            Size = Size ?? style.Size ?? (style.IsStyle ? 12 : null),
            Colour = Colour ?? style.Colour,
            Bold = Bold ?? style.Bold,
            Italic = Italic ?? style.Italic,
            Strike = Strike ?? style.Strike,
            Underline = Underline ?? style.Underline,
            Script = Script ?? style.Script,
        };
    }

    private sealed record ParagraphFields
    {
        public uint? Style { get; init; }

        public TextAlign? Align { get; init; }

        public bool? KeepsWords { get; init; }

        public double? Left { get; init; }

        public double? Right { get; init; }

        public double? FirstLine { get; init; }

        public double? Before { get; init; }

        public double? After { get; init; }

        public double? LineHeight { get; init; }

        public double? LineFactor { get; init; }

        public (uint Kind, uint Bullet)? List { get; init; }

        public uint? BulletFont { get; init; }

        public double? BulletSize { get; init; }

        public double? TextAfterBullet { get; init; }

        public List<double>? Tabs { get; init; }

        public ParagraphFields Over(ParagraphFields style) => new()
        {
            Style = Style,
            Align = Align ?? style.Align,
            KeepsWords = KeepsWords ?? style.KeepsWords,
            Left = Left ?? style.Left,
            Right = Right ?? style.Right,
            FirstLine = FirstLine ?? style.FirstLine,
            Before = Before ?? style.Before,
            After = After ?? style.After,
            LineHeight = LineHeight ?? (LineFactor is null ? style.LineHeight : null),
            LineFactor = LineFactor ?? (LineHeight is null ? style.LineFactor : null),
            List = List ?? style.List,
            BulletFont = BulletFont ?? style.BulletFont,
            BulletSize = BulletSize ?? style.BulletSize,
            TextAfterBullet = TextAfterBullet ?? style.TextAfterBullet,
            Tabs = Tabs ?? style.Tabs,
        };
    }
}
