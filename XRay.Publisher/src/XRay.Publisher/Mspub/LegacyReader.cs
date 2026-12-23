/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 *
 * Derived from libmspub (https://git.libreoffice.org/libmspub), src/lib/MSPUBParser2k.cpp and MSPUBParser97.cpp.
 */

using System.Buffers.Binary;
using System.Text;
using XRay.Pdf.Graphics;
using XRay.Publisher.Internal;

namespace XRay.Publisher.Mspub;

/// <summary>Reads the stream Contents of Publisher 97, 98 and 2000, which has shapes as records of fixed layout.</summary>
internal sealed class LegacyReader
{
    private const int PageRecord = 0x14, DocumentRecord = 0x15, PictureRecord = 0x02, PictureData = 0x21, PaletteRecord = 0x47, GroupRecord = 0x0F;

    /// <summary>The usual number of the master page.</summary>
    private const int MasterId = 0x109;

    private readonly byte[] _data;
    private readonly ReadContext _context;
    private readonly bool _is2000;
    private readonly Publication _publication = new();
    private readonly List<Record> _records = [];
    private readonly List<Rgba> _palette = [];
    private readonly List<(string Name, Encoding Encoding)> _fonts = [];
    private readonly Dictionary<int, ImageData> _pictures = [];
    private readonly List<(uint Text, Node Node)> _frames = [];
    private readonly List<(Record Record, Node Node)> _tables = [];
    private Dictionary<int, List<Record>>? _members;
    private bool _isBanner;

    private LegacyReader(byte[] data, bool is2000, ReadContext context) => (_data, _is2000, _context) = (data, is2000, context);

    /// <summary>Reads a publication.</summary>
    /// <param name="contents">The stream Contents.</param>
    /// <param name="quill">The stream with the text, which files of Publisher 2000 have.</param>
    /// <param name="context">The limits and the token.</param>
    public static Publication Read(byte[] contents, byte[]? quill, ReadContext context) => new LegacyReader(contents, quill is not null, context).Read(quill);

    private Publication Read(byte[]? quill)
    {
        long at = Bytes.U32(_data, 0x16);
        var count = Bytes.U16(_data, at);
        at += 2;
        for (var i = 0; i < count && at + 10 <= _data.Length; i++, at += 10)
        {
            _context.CountRecord();
            var offset = Bytes.U32(_data, at + 6);
            if (offset + 2 < _data.Length)
            {
                _records.Add(new Record(Bytes.U16(_data, at + 2), Bytes.U16(_data, at + 4), (int)offset, Bytes.U16(_data, offset)));
            }
        }

        if (_records.Find(r => r.Type == DocumentRecord) is not { } document)
        {
            throw new PublisherFormatException("The file has no publication in it, or its list of objects is damaged.");
        }

        _isBanner = !_is2000 && Bytes.U16(_data, document.Offset + 0x12) == 7;
        double width = Bytes.U32(_data, document.Offset + 0x14) / 12700.0, height = Bytes.U32(_data, document.Offset + 0x18) / 12700.0;
        if (!(width is >= 1 and <= 20_000) || !(height is >= 1 and <= 20_000))
        {
            _context.Warn("The size of the page is missing or impossible; Letter was used.");
            (width, height) = (612, 792);
        }

        if (_records.Find(r => r.Type == PaletteRecord) is { } palette)
        {
            for (var i = 0; i < 8; i++)
            {
                var value = Bytes.U32(_data, palette.Offset + 0xA0 + (4L * i));
                _palette.Add(new Rgba((byte)value, (byte)(value >> 8), (byte)(value >> 16)));
            }
        }

        ReadPictures();
        foreach (var (record, isMaster) in PageRecords(document))
        {
            var page = new PageModel((uint)record.Id, null, width, height) { OriginX = width / 2 };
            (isMaster ? _publication.Masters : _publication.Pages).Add(page);
            foreach (var member in Members(record))
            {
                AddShape(member, page, 0);
            }
        }

        foreach (var page in _publication.Pages)
        {
            page.Master = _publication.Masters.FirstOrDefault();
        }

        var stories = quill is not null ? ReadQuill(quill) : ReadText();
        foreach (var (text, node) in _frames)
        {
            if (stories.TryGetValue(text, out var story))
            {
                node.Frame = new TextFrame(story);
                story.Frames.Add(node);
            }
        }

        foreach (var (record, node) in _tables)
        {
            ReadTable(record, node, stories);
        }

        // Text of Publisher's own pages is not part of the publication.
        var unplaced = stories.Values.Count(static s => s.Frames.Count == 0 && s.Paragraphs.Exists(static p => !string.IsNullOrWhiteSpace(p.Text)));
        if (unplaced > 0)
        {
            _context.Warn($"{unplaced} texts of the file are on no page and were left out.");
        }

        return _publication;
    }

    private Dictionary<uint, Story> ReadQuill(byte[] quill)
    {
        var reader = QuillReader.Read(quill, value => Colour(value), _context);
        _publication.DefaultTab = reader.DefaultTab ?? _publication.DefaultTab;
        return reader.Stories;
    }

    /// <summary>
    /// The master and the pages. The document lists two masters, of which the second is that of single pages, then the pages, then pages that
    /// Publisher keeps for itself: one in a file of 97, three later.
    /// </summary>
    private List<(Record Record, bool IsMaster)> PageRecords(Record document)
    {
        var pages = Members(document).FindAll(static r => r.Type == PageRecord);
        var listed = List(document).Count;
        var result = new List<(Record, bool)>();
        if (listed < 3 || pages.Count < listed)
        {
            // Without the list, a page is one that has something on it.
            _context.Warn("The list of the pages is damaged; pages without content were left out.");
            return [.. pages.Where(p => Members(p).Count > 0).Select(p => (p, p.Id == MasterId))];
        }

        var own = _is2000 ? 3 : 1;
        for (var i = 1; i < listed; i++)
        {
            if (i < listed - own || Members(pages[i]).Count > 0)
            {
                result.Add((pages[i], i == 1));
            }
        }

        return result;
    }

    /// <summary>The records that belong to another: those it lists, in that order, which is also the order of drawing, then others that name it.</summary>
    private List<Record> Members(Record owner)
    {
        if (_members is null)
        {
            _members = [];
            foreach (var record in _records)
            {
                if (!_members.TryGetValue(record.Parent, out var list))
                {
                    _members.Add(record.Parent, list = []);
                }

                list.Add(record);
            }
        }

        if (owner.Members is { } known)
        {
            return known;
        }

        var all = _members.TryGetValue(owner.Id, out var children) ? children.FindAll(static r => r.Type is not (PictureData or 0x2C or 0x33)) : [];
        var places = new Dictionary<int, int>();
        foreach (var id in List(owner))
        {
            places.TryAdd(id, places.Count);
        }

        return owner.Members = [.. all.OrderBy(r => places.GetValueOrDefault(r.Id, int.MaxValue))];
    }

    /// <summary>The list at the end of a record, whose place its fourth byte gives.</summary>
    private List<int> List(Record owner)
    {
        var at = owner.Offset + Bytes.U8(_data, owner.Offset + 3);
        int count = Bytes.U16(_data, at), room = Bytes.U16(_data, at + 2);
        var result = new List<int>();
        if (count > room || Bytes.U16(_data, at + 4) != 2)
        {
            return result;
        }

        for (var i = 0; i < count && at + 12 + (2 * i) <= _data.Length; i++)
        {
            _context.CountRecord();
            result.Add(Bytes.U16(_data, at + 10 + (2 * i)));
        }

        return result;
    }

    private void ReadPictures()
    {
        foreach (var record in _records)
        {
            if (record.Type != PictureData || _pictures.ContainsKey(record.Parent))
            {
                continue;
            }

            long start = record.Offset + 8, length = Bytes.U32(_data, record.Offset + 4);
            var end = Math.Min(start + length, _data.Length);
            if (end - start < 18 || length > _context.Options.MaxPartSize)
            {
                continue;
            }

            var bytes = _data[(int)start..(int)end];
            var kind = ImageData.Sniff(bytes);
            if (kind == ImageKind.Unknown)
            {
                _context.Warn("A picture is of an unknown kind and was left out.");
                continue;
            }

            _context.CountBytes(bytes.Length);
            var image = new ImageData(bytes, kind);
            _pictures.Add(record.Parent, image);
            _publication.Images.Add(_publication.Images.Count + 1, image);
        }
    }

    /// <summary>
    /// A table of Publisher 2000. This is not in libmspub; the layout was found by comparing a file with the same one saved by a later version.
    /// </summary>
    private void ReadTable(Record record, Node node, Dictionary<uint, Story> stories)
    {
        var at = record.Offset;
        int columns = Bytes.U16(_data, at + 0x50), rows = Bytes.U16(_data, at + 0x56), cells = Bytes.U16(_data, at + 0x6C);
        int list = at + Bytes.U8(_data, at + 3), tracks = Bytes.U16(_data, list), size = Bytes.U16(_data, list + 4);
        stories.TryGetValue(Bytes.U16(_data, at + 0x66), out var story);
        story?.Frames.Add(node);
        if (rows < 1 || columns < 1 || rows + columns > tracks || size < 8 || _records.Find(r => r.Id == cells && r.Type == 0x4F) is not { } grid)
        {
            _context.Warn("The grid of a table is damaged; its text was drawn as one block.");
            node.Frame = story is null ? null : new TextFrame(story);
            return;
        }

        var table = new TableContent(Tracks(0, columns), Tracks(columns, rows)) { Story = story };
        var cell = grid.Offset + Bytes.U8(_data, grid.Offset + 3);
        int count = Bytes.U16(_data, cell), length = Bytes.U16(_data, cell + 4);
        cell += 10;
        for (var i = 0; i < count && length >= 6 && cell + length <= _data.Length; i++, cell += length)
        {
            _context.CountShape();
            int row = _data[cell + 2], lastRow = _data[cell + 3], column = _data[cell + 4], lastColumn = _data[cell + 5];
            if (row <= lastRow && column <= lastColumn && lastRow < rows && lastColumn < columns)
            {
                table.Cells.Add(new TableCell(row, lastRow, column, lastColumn)
                {
                    Insets = (2.88, 2.88, 2.88, 2.88),
                    Paragraphs = story?.Cells is { } texts ? i < texts.Count ? texts[i] : [] : i == 0 && story is not null ? story.Paragraphs : [],
                });
            }
        }

        node.Table = table;
        node.Edges = null;

        double[] Tracks(int first, int number)
        {
            var result = new double[number];
            for (var i = 0; i < number; i++)
            {
                result[i] = Math.Clamp(Bytes.I32(_data, list + 14L + ((first + i) * (long)size)) / 12700.0, 0, 20_000);
            }

            return result;
        }
    }

    private void AddShape(Record record, PageModel page, int depth)
    {
        _context.CountShape();
        if (depth > ReadContext.MaxDepth || record.IsRead)
        {
            return;
        }

        record.IsRead = true;
        if (record.Type == GroupRecord)
        {
            // Members have their own place on the page and their own turn.
            foreach (var member in Members(record))
            {
                AddShape(member, page, depth + 1);
            }

            return;
        }

        var isText = record.Type == (_is2000 ? 8 : 0);
        var isTable = _is2000 && record.Type == 0x0A;
        if (!isText && !isTable && record.Type is not (0x02 or 0x04 or 0x05 or 0x06 or 0x07))
        {
            return;
        }

        var at = record.Offset;
        double x1 = Place(at + 6), y1 = Place(at + 10), x2 = Place(at + 14), y2 = Place(at + 18);
        double width = Math.Abs(x2 - x1), height = Math.Abs(y2 - y1);
        var isLine = record.Type == 4;
        var angle = isLine ? 0 : -Bytes.U16(_data, at + 4) / 10.0;
        var flags = isLine ? Bytes.U8(_data, at + 0x41) : record.Type == 6 ? Bytes.U8(_data, at + 0x33) : (byte)0;
        var (sin, cos) = Math.SinCos(angle % 360 * Math.PI / 180);
        var node = new Node((uint)record.Id)
        {
            Width = width,
            Height = height,
            ToPage = new Matrix(1, 0, 0, 1, -width / 2, -height / 2)
                * new Matrix((flags & 0x12) != 0 ? -1 : 1, 0, 0, (flags & 1) != 0 ? -1 : 1, 0, 0)
                * new Matrix(cos, sin, -sin, cos, 0, 0)
                * new Matrix(1, 0, 0, 1, ((x1 + x2) / 2) + (page.Width / 2), ((y1 + y2) / 2) + (page.Height / 2)),
            Picture = record.Type == PictureRecord && _pictures.TryGetValue(record.Id, out var image) ? new PictureContent(image, 0, 0, 0, 0, 1) : null,
        };
        page.Nodes.Add(node);
        if (record.Type != PictureRecord && Bytes.U8(_data, at + (_is2000 ? 0x2A : 0x20)) is not 0 and var fill)
        {
            if (fill == 2)
            {
                var colour = Colour(Bytes.U32(_data, at + (_is2000 ? 0x22 : 0x18)));
                node.Fill = new FillStyle(FillKind.Solid, colour, colour);
            }
            else
            {
                // Its colour alone could hide the text: a pattern may have more of the second colour, which is not known.
                _context.Warn("Patterns and gradients of Publisher 97 to 2000 are not drawn.");
            }
        }

        var left = Line(at + (_is2000 ? 0x2C : 0x22));
        if (isLine)
        {
            var path = new PathData();
            path.MoveTo(0, 0);
            path.LineTo(width, height);
            node.Outline = [new OutlinePart(path, false, true)];
            node.Line = left;
            return;
        }

        var type = record.Type switch { 6 => ShapeType(Bytes.U8(_data, at + 0x31)), 7 => 3, _ => 1 };
        if (type != 1 && ShapeTables.Find(type) is { } shape)
        {
            node.Outline = ShapeGeometry.Outline(shape, static _ => null, width, height);
            node.Line = left;
            return;
        }

        node.IsRectangle = true;
        node.Outline = [new OutlinePart(PathData.Rectangle(0, 0, width, height), true, true)];
        if (record.Type == 6)
        {
            node.Line = left;
            return;
        }

        var edges = at + (_is2000 ? 0x35 : 0x2D);
        node.Edges = [Line(edges), Line(edges + 6), Line(edges + 12), left];
        if (isTable)
        {
            _tables.Add((record, node));
        }
        else if (isText)
        {
            _frames.Add((Bytes.U16(_data, at + (_is2000 ? 0x58 : 0x46)), node));
        }
    }

    /// <summary>A place in points from the middle of the page.</summary>
    private double Place(int at) => (Bytes.I32(_data, at) / 12700.0) - (_is2000 ? 0 : (_isBanner ? 120 : 25) * 72);

    private LineStyle? Line(int at)
    {
        // Quarters of a point; from 0x81 on they are counted in another way.
        int code = Bytes.U8(_data, at), over = code - 0x81;
        double width = code > 0x81 ? (over / 3 * 4) + (over % 3) + 1 : code == 0x81 ? 0 : code * 4;
        return code == 0 ? null : new LineStyle(Colour(Bytes.U32(_data, at + 1)), width / 4);
    }

    private Rgba Colour(uint value)
    {
        var index = (int)(value & 0xFF);
        return (value >> 24) switch
        {
            0xC0 or 0xE0 => index < _palette.Count ? _palette[index] : Rgba.Black,
            0x80 or 0x00 => index < Colours.Length ? Rgba.FromRgb(Colours[index]) : Rgba.Black,
            0x90 or 0x20 => new Rgba((byte)value, (byte)(value >> 8), (byte)(value >> 16)),
            _ => Rgba.Black,
        };
    }

    private static ReadOnlySpan<uint> Colours =>
    [
        0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF,
        0x808080, 0xC0C0C0, 0x800000, 0x008000, 0x000080, 0x808000, 0x008080, 0x800080,
        0xFF9933, 0x330033, 0x000099, 0x009900, 0x999900, 0xCC6600, 0x990000, 0xCC99CC,
        0x6666FF, 0x66FF66, 0xFFFF99, 0xFFCC99, 0xFF6666, 0xFF9900, 0x0066FF, 0xFFCC00,
        0x990033, 0x663300, 0x424242, 0xFF9966, 0x993300, 0xFF6600, 0x333300, 0x99CC00,
        0xFFFF99, 0x003300, 0x339966, 0xCCFFCC, 0x003366, 0x33CCCC, 0xCCFFFF, 0x3366FF,
        0x00CCFF, 0x99CCFF, 0x333399, 0x666699, 0x993366, 0xCC99FF, 0x333333, 0x969696,
    ];

    /// <summary>The OfficeArt number of a shape of the older versions.</summary>
    private static int ShapeType(byte code) => code switch
    {
        0x01 => 6,
        0x02 => 68,
        0x03 => 68,
        0x04 => 12,
        0x05 => 74,
        0x06 => 5,
        0x07 => 7,
        0x08 => 70,
        0x09 => 70,
        0x0A => 59,
        0x0B => 64,
        0x0C => 4,
        0x0D => 8,
        0x0E => 55,
        0x0F => 91,
        0x10 => 92,
        0x11 => 56,
        0x12 => 56,
        0x13 => 15,
        0x14 => 101,
        0x15 => 101,
        0x16 => 71,
        0x17 => 9,
        0x18 => 9,
        0x19 => 72,
        0x1A => 72,
        0x1B => 72,
        0x1C => 72,
        0x1D => 95,
        0x1E => 10,
        0x1F => 11,
        0x20 => 16,
        0x21 => 73,
        0x22 => 73,
        _ => 1,
    };

    /// <summary>The text of Publisher 97: characters of a code page, then pages of 512 bytes with their formats.</summary>
    private Dictionary<uint, Story> ReadText()
    {
        long head = Bytes.U32(_data, 0x12) + 14L;
        long start = Bytes.U32(_data, head), end = Math.Min(Bytes.U32(_data, head + 4), _data.Length);
        var result = new Dictionary<uint, Story>();
        if (end <= start)
        {
            return result;
        }

        if (end - start > _context.Options.MaxCharacters)
        {
            throw new PublisherFormatException("The file has more text than PublisherLoadOptions.MaxCharacters allows.");
        }

        ReadFonts();
        var formats = ReadFormats(Bytes.U16(_data, head + 8), Bytes.U16(_data, head + 10));
        var story = new Story(0);
        var paragraph = new Paragraph();
        var run = 0;
        var from = start;
        for (var at = start; at < end; at++)
        {
            _context.CountRecord();
            while (run < formats.Count - 1 && formats[run].End <= at - start)
            {
                Flush(at, run);
                run++;
            }

            if (_data[at] == '\n')
            {
                Flush(at, run);
                EndParagraph(run);
            }
            else if (_data[at] == '\f')
            {
                Flush(at, run);
                if (paragraph.Runs.Count > 0)
                {
                    EndParagraph(run);
                }

                result.Add(story.Id, story);
                story = new Story(story.Id + 1);
            }
            else
            {
                continue;
            }

            from = at + 1;
        }

        Flush(end, run);
        if (paragraph.Runs.Count > 0)
        {
            EndParagraph(run);
            result.Add(story.Id, story);
        }

        return result;

        void Flush(long at, int format)
        {
            var text = at > from ? QuillReader.Clean((format < formats.Count ? formats[format].Encoding : Encoding.Latin1).GetString(_data, (int)from, (int)(at - from)).Replace("\r", "", StringComparison.Ordinal)) : "";
            if (text.Length > 0)
            {
                paragraph.Runs.Add((text, format < formats.Count ? formats[format].Format : new CharFormat()));
            }

            from = at;
        }

        void EndParagraph(int format)
        {
            if (paragraph.Runs.Count == 0)
            {
                paragraph.Runs.Add(("", format < formats.Count ? formats[format].Format : new CharFormat()));
            }

            story.Paragraphs.Add(paragraph);
            paragraph = new Paragraph();
        }
    }

    /// <summary>The names of the fonts. What follows the name of some gives the script, and with it the code page of the text.</summary>
    private void ReadFonts()
    {
        if (_records.Find(static r => r.Type == 0x1E) is not { } record)
        {
            return;
        }

        var table = record.Offset + 14;
        for (var i = 0; i < Bytes.U16(_data, record.Offset + 4); i++)
        {
            _context.CountRecord();
            int start = table + Bytes.U16(_data, table + (2 * i)) + 2, end = table + Bytes.U16(_data, table + (2 * i) + 2);
            if (start > end || end > _data.Length)
            {
                break;
            }

            var name = Encoding.Latin1.GetString(_data, start, end - start).TrimEnd('\0');
            var last = name[(name.LastIndexOf(' ') + 1)..];
            var page = last switch { "CE" => 1250, "Cyr" => 1251, "Greek" => 1253, "Tur" => 1254, "(Hebrew)" => 1255, "(Arabic)" => 1256, "Baltic" => 1257, "(Vietnamese)" => 1258, _ => 0 };
            _fonts.Add((page == 0 ? name : name[..Math.Max(0, name.Length - last.Length - 1)], CodePagesEncodingProvider.Instance.GetEncoding(page == 0 ? 1252 : page) ?? Encoding.Latin1));
        }
    }

    private List<(uint End, CharFormat Format, Encoding Encoding)> ReadFormats(int first, int last)
    {
        var result = new List<(uint, CharFormat, Encoding)>();
        uint origin = 0;
        for (var i = first; i < last; i++)
        {
            long page = i * 0x200L;
            if (page + 0x200 > _data.Length)
            {
                break;
            }

            origin = i == first ? Bytes.U32(_data, page) : origin;
            int count = _data[page + 0x1FF];
            for (var j = 0; j < count && 4 + (5 * (j + 1)) < 0x200; j++)
            {
                _context.CountRecord();
                var end = unchecked(Bytes.U32(_data, page + 4 + (4L * j)) - origin);
                var style = page + (2 * _data[page + 4 + (4L * count) + j]);
                var (format, encoding) = ReadFormat(style, page + 0x1FF);
                result.Add((end, format, encoding));
            }
        }

        return result;
    }

    private (CharFormat Format, Encoding Encoding) ReadFormat(long at, long end)
    {
        // An offset of 0 names no format: the page starts with something else.
        var length = (at & 0x1FF) == 0 ? 0 : Math.Min(Bytes.U8(_data, at), end - at - 1);
        at++;
        int flags = length >= 1 ? _data[at] : 0;
        var size = length >= 6 ? (short)Bytes.U16(_data, at + 4) : length >= 5 ? (sbyte)_data[at + 4] : 0;
        int index = length >= 3 ? _data[at + 2] : 0;
        var (font, encoding) = index < _fonts.Count ? _fonts[index] : ("Times New Roman", Encoding.Latin1);
        return (new CharFormat
        {
            Font = font,
            Bold = (flags & 1) != 0,
            Italic = (flags & 2) != 0,
            Underline = length >= 9 && (_data[at + 8] & 1) != 0 ? UnderlineKind.Single : UnderlineKind.None,
            Size = Math.Clamp(10 + (size / 2.0), 1, 1000),
            Colour = length >= 16 ? Colour(Bytes.U32(_data, at + 12)) : Rgba.Black,
        }, encoding);
    }

    /// <summary>Whether a stream Contents is of one of these versions.</summary>
    public static bool IsLegacy(ReadOnlySpan<byte> contents) => contents.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(contents) == 0x0022ACE8;

    private sealed class Record(int id, int parent, int offset, int type)
    {
        public int Id { get; } = id;

        public int Parent { get; } = parent;

        public int Offset { get; } = offset;

        public int Type { get; } = type;

        public bool IsRead { get; set; }

        public List<Record>? Members { get; set; }
    }
}
