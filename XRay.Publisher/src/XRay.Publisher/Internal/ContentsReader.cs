using XRay.Pdf.Graphics;
using XRay.Publisher.Mspub;

namespace XRay.Publisher.Internal;

/// <summary>Reads the stream Contents of Publisher 2002 and later, and joins it with the text and the drawing layer.</summary>
internal sealed class ContentsReader
{
    private const int DocumentKind = 0x44, PageKind = 0x43, PaletteKind = 0x5C, TableKind = 0x10, CellsKind = 0x63, FramesKind = 0x61, CatalogKind = 0x5B, StoriesKind = 0x65;

    private readonly byte[] _data;
    private readonly ReadContext _context;
    private readonly Dictionary<uint, Chunk> _chunks = [];
    private readonly Publication _publication = new();
    private readonly Dictionary<uint, PageModel> _pages = [];
    private readonly Dictionary<uint, Node> _nodes = [];

    private ContentsReader(byte[] data, ReadContext context) => (_data, _context) = (data, context);

    public static Publication Read(byte[] contents, byte[]? quill, byte[]? escher, byte[]? delay, ReadContext context) =>
        new ContentsReader(contents, context).Read(quill, escher, delay);

    private Publication Read(byte[]? quill, byte[]? escher, byte[]? delay)
    {
        ReadChunks();
        var palette = ReadPalette();
        var art = escher is null ? null : EscherReader.Read(escher, delay, _context);
        if (art is not null)
        {
            foreach (var (number, image) in art.Images)
            {
                _publication.Images[number] = image;
            }
        }

        var styles = new ArtStyles(palette, _publication.Images, _context);
        var text = quill is null ? null : QuillReader.Read(quill, styles.Colour, _context);
        var backgrounds = ReadPages(out var frames);
        _publication.DefaultTab = text?.DefaultTab ?? _publication.DefaultTab;
        if (art is null)
        {
            _context.Warn("The file has no drawing layer; its text has no place on the pages.");
        }

        var stories = text?.Stories ?? [];
        ReadHyphenation(stories);
        AddNodes(art, stories, styles, backgrounds);
        ReadWraps();
        OrderFrames(frames);
        AddUnplacedText(stories);
        return _publication;
    }

    private Block? Field(Chunk chunk, byte id) => Blocks.Find(Fields(chunk), id);

    private List<Block> Fields(Chunk chunk) => chunk.Fields ??= Blocks.Chunk(_data, chunk.Offset, chunk.End, _context);

    private Chunk? Follow(Block? reference, int kind) => reference is { } r && _chunks.TryGetValue(r.Value, out var chunk) && chunk.Kind == kind ? chunk : null;

    /// <summary>The entries of a field that holds an array.</summary>
    private List<List<Block>> Entries(Block? array)
    {
        var result = new List<List<Block>>();
        foreach (var entry in array is { } a ? Blocks.Children(_data, a, _context) : [])
        {
            if (entry.Type == 0x88)
            {
                result.Add(Blocks.Children(_data, entry, _context));
            }
        }

        return result;
    }

    private void ReadChunks()
    {
        var trailer = Bytes.U32(_data, 0x1A);
        var directory = Blocks.Chunk(_data, trailer, _data.Length, _context).Find(b => b.Type == 0x90);
        if (directory.Type != 0x90)
        {
            throw new PublisherFormatException("The list of the objects of the publication is missing or damaged.");
        }

        var id = 0u;
        foreach (var slot in Blocks.Children(_data, directory, _context))
        {
            // The place in the list is the number that everything else uses, also for places that are free.
            var number = id++;
            if (slot.Type != 0x88)
            {
                continue;
            }

            var fields = Blocks.Children(_data, slot, _context);
            if (Blocks.Find(fields, 4) is { } offset && offset.Value < _data.Length)
            {
                _chunks[number] = new Chunk(number, (int)(Blocks.Find(fields, 2)?.Value ?? 0), (int)offset.Value, Blocks.Find(fields, 5)?.Value ?? uint.MaxValue);
            }
        }

        var offsets = _chunks.Values.Select(c => c.Offset).Append((int)Math.Min(trailer, _data.Length)).Distinct().Order().ToArray();
        foreach (var chunk in _chunks.Values)
        {
            var next = Array.BinarySearch(offsets, chunk.Offset) + 1;
            chunk.End = next < offsets.Length ? offsets[next] : _data.Length;
        }
    }

    private List<Rgba?> ReadPalette()
    {
        var result = new List<Rgba?>();
        var chunk = _chunks.Values.FirstOrDefault(c => c.Kind == PaletteKind);
        var array = chunk is null ? default : Fields(chunk).Find(b => b.Type == 0xA0);
        foreach (var entry in array.Type == 0xA0 ? Blocks.Children(_data, array, _context) : [])
        {
            if (entry.Type != 0x88)
            {
                result.Add(entry.Type == 0x78 ? Rgba.Black : null);
                continue;
            }

            var value = Blocks.Find(Blocks.Children(_data, entry, _context), 1)?.Value ?? 0;
            result.Add(new Rgba((byte)value, (byte)(value >> 8), (byte)(value >> 16)));
        }

        return result;
    }

    /// <summary>Makes the pages. Returns the objects that fill the background of a page.</summary>
    private Dictionary<uint, PageModel> ReadPages(out Dictionary<uint, List<(uint Order, uint Frame)>> frames)
    {
        frames = [];
        var document = _chunks.Values.FirstOrDefault(c => c.Kind == DocumentKind) ?? throw new PublisherFormatException("The file has no publication in it.");
        var size = Field(document, 0x12) is { } s ? Blocks.Children(_data, s, _context) : [];
        double width = Blocks.Find(size, 1)?.Points ?? 612, height = Blocks.Find(size, 2)?.Points ?? 792;
        if (!(width is >= 1 and <= 20_000) || !(height is >= 1 and <= 20_000))
        {
            _context.Warn("The size of the page is missing or impossible; Letter was used.");
            (width, height) = (612, 792);
        }

        if (Field(document, 0x15) is { Type: 0x20, Points: > 1 and < 10_000 } tab)
        {
            _publication.DefaultTab = tab.Points;
        }

        var backgrounds = new Dictionary<uint, PageModel>();
        var masters = new Dictionary<PageModel, uint>();
        var references = Field(document, 2) is { } list ? Blocks.Children(_data, list, _context).FindAll(b => b.Type is 0x70 or 0x68) : [];
        long total = references.Count, special = Field(document, 0x2C)?.Value ?? 0, first = Field(document, 0x2D)?.Value ?? 0;
        if (first + special > total)
        {
            (first, special) = (0, 0);
        }

        for (var i = 0; i < references.Count; i++)
        {
            if (i > total - special || !_chunks.TryGetValue(references[i].Value, out var chunk) || chunk.Kind != PageKind || _pages.ContainsKey(chunk.Id))
            {
                continue;
            }

            var name = PageName(chunk);
            var origin = i < first ? Field(chunk, 0x10)?.Value switch { 0 => 0, 1 => width, _ => width / 2 } : width / 2;
            var page = new PageModel(chunk.Id, name, width, height) { OriginX = origin };
            (i < first ? _publication.Masters : _publication.Pages).Add(page);
            _pages.Add(chunk.Id, page);
            if (i >= first && Field(chunk, 0x0D) is { } master && Field(chunk, 7)?.Type != 8)
            {
                masters[page] = master.Value;
            }

            if (Field(chunk, 0x0A) is { Value: not 0 } background)
            {
                backgrounds.TryAdd(background.Value, page);
            }
        }

        foreach (var (page, master) in masters)
        {
            page.Master = _pages.TryGetValue(master, out var found) && _publication.Masters.Contains(found) ? found : null;
        }

        if (Follow(Field(document, 0x20), CatalogKind) is { } catalog && Follow(Field(catalog, 1), FramesKind) is { } table)
        {
            foreach (var entry in Entries(Field(table, 2)))
            {
                if (Blocks.Find(entry, 1) is { } story && Blocks.Find(entry, 3) is { } frame)
                {
                    if (!frames.TryGetValue(story.Value, out var chain))
                    {
                        frames.Add(story.Value, chain = []);
                    }

                    chain.Add((Blocks.Find(entry, 2)?.Value ?? 0, frame.Value));
                }
            }
        }

        return backgrounds;
    }

    /// <summary>Reads which stories have automatic hyphenation. It is on when an entry does not say.</summary>
    private void ReadHyphenation(Dictionary<uint, Story> stories)
    {
        var document = _chunks.Values.FirstOrDefault(static c => c.Kind == DocumentKind);
        if (document is not null && Follow(Field(document, 0x20), CatalogKind) is { } catalog && Follow(Field(catalog, 2), StoriesKind) is { } table)
        {
            foreach (var entry in Entries(Field(table, 2)))
            {
                if (Blocks.Find(entry, 1) is { } id && stories.TryGetValue(id.Value, out var story))
                {
                    story.IsHyphenated = Blocks.Find(entry, 4) is not { Type: not 0x08 };
                }
            }
        }
    }

    private string? PageName(Chunk chunk)
    {
        foreach (byte id in (ReadOnlySpan<byte>)[0x0F, 0x0E])
        {
            if (Field(chunk, id) is { Type: 0xC0 } name && Bytes.Utf16(_data, name.Start, name.End).Trim('\0', ' ') is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private void AddNodes(EscherReader? art, Dictionary<uint, Story> stories, ArtStyles styles, Dictionary<uint, PageModel> backgrounds)
    {
        var tables = (art?.TableArt ?? []).ToLookup(t => t.Table);
        foreach (var shape in art?.Shapes ?? [])
        {
            _context.Token.ThrowIfCancellationRequested();
            if (backgrounds.TryGetValue(shape.Id, out var filled))
            {
                filled.Background ??= styles.Fill(shape.Properties);
                continue;
            }

            if (!_chunks.TryGetValue(shape.Id, out var chunk) || PageOf(chunk) is not { } page || _nodes.ContainsKey(shape.Id) || shape.IsGroup || shape.IsHidden || shape.Size is not { } size)
            {
                continue;
            }

            var properties = shape.Properties;
            var node = new Node(shape.Id)
            {
                Width = size.Width,
                Height = size.Height,
                ToPage = shape.ToPage * new Matrix(1, 0, 0, 1, page.OriginX, page.Height / 2),
                Fill = styles.Fill(properties),
                Line = styles.Line(properties),
                Shadow = styles.Shadow(properties),
                Picture = styles.Picture(properties),
                WordArt = ArtStyles.WordArt(properties),
                Wrap = Wrap(chunk, properties),
            };
            _nodes.Add(shape.Id, node);
            page.Nodes.Add(node);
            var insets = (Inset(properties, 0x81), Inset(properties, 0x82), Inset(properties, 0x83), Inset(properties, 0x84));
            if (Field(chunk, 0x27) is { } reference && stories.TryGetValue(reference.Value, out var story))
            {
                if (chunk.Kind == TableKind)
                {
                    node.Table = Table(chunk, story, tables[shape.Id], art?.TableCellColour, styles);
                    (node.Fill, node.Line, node.Shadow) = (null, null, null);
                }

                if (node.Table is null)
                {
                    node.Frame = new TextFrame(story)
                    {
                        Insets = insets,
                        Columns = Math.Clamp(properties.Get(0x8C, 1), 1, 100),
                        ColumnGap = Math.Max(0, properties.Points(0x8D, 91440)),
                        VerticalAlignment = (int)Math.Min(Field(chunk, 0x35)?.Value ?? 0, 2),
                    };
                }

                if (!story.Frames.Contains(node))
                {
                    story.Frames.Add(node);
                }
            }

            SetOutline(node, shape);
        }
    }

    /// <summary>The page an object is on, through the groups it is in.</summary>
    private PageModel? PageOf(Chunk chunk)
    {
        for (var i = 0; i < ReadContext.MaxDepth; i++)
        {
            if (_pages.TryGetValue(chunk.Parent, out var page))
            {
                return page;
            }

            if (!_chunks.TryGetValue(chunk.Parent, out var parent))
            {
                return null;
            }

            chunk = parent;
        }

        return null;
    }

    private static double Inset(ArtProperties properties, int id) => Math.Clamp(properties.Points(id, 36576), 0, 5000);

    private WrapStyle Wrap(Chunk chunk, ArtProperties p)
    {
        var side = Field(chunk, 4)?.Value == 0x100 ? WrapSide.None : Field(chunk, 5)?.Value switch
        {
            0x101 => WrapSide.Left,
            0x102 => WrapSide.Right,
            0x103 => WrapSide.Larger,
            _ => WrapSide.Both,
        };
        double Distance(int id) => Math.Clamp(p.Points(id, 0), 0, 5000);
        return new WrapStyle(side, Distance(0x0384), Distance(0x0385), Distance(0x0386), Distance(0x0387));
    }

    private void ReadWraps()
    {
        foreach (var node in _nodes.Values)
        {
            if (node.Frame is null || Field(_chunks[node.Id], 0x47) is not { } list)
            {
                continue;
            }

            foreach (var item in Blocks.Children(_data, list, _context))
            {
                if (item.Type == 0x68 && item.Value != node.Id && _nodes.TryGetValue(item.Value, out var obstacle) && obstacle.Wrap.Side != WrapSide.None && node.Obstacles.Count < 1000)
                {
                    node.Obstacles.Add(obstacle);
                }
            }
        }
    }

    /// <summary>Puts the frames of each story in the order the text runs through them.</summary>
    private void OrderFrames(Dictionary<uint, List<(uint Order, uint Frame)>> catalog)
    {
        foreach (var story in _nodes.Values.Select(n => n.Frame?.Story).OfType<Story>().Distinct().ToList())
        {
            if (story.Frames.Count < 2)
            {
                continue;
            }

            var links = story.Frames.ToDictionary(f => f.Id, f => (Previous: Field(_chunks[f.Id], 0x36)?.Value ?? 0, Next: Field(_chunks[f.Id], 0x37)?.Value ?? 0));
            var order = new List<Node>();
            if (links.Values.Any(l => l.Previous != 0 || l.Next != 0))
            {
                foreach (var start in story.Frames.Where(f => !links.ContainsKey(links[f.Id].Previous)).ToList())
                {
                    for (var id = start.Id; links.ContainsKey(id) && !order.Contains(_nodes[id]); id = links[id].Next)
                    {
                        order.Add(_nodes[id]);
                    }
                }
            }
            else if (catalog.TryGetValue(story.Id, out var chain))
            {
                order.AddRange(chain.OrderBy(c => c.Order).Select(c => story.Frames.Find(f => f.Id == c.Frame)).OfType<Node>().Distinct());
            }

            order.AddRange(story.Frames.Where(f => !order.Contains(f)).OrderBy(f => Field(_chunks[f.Id], 0x28)?.Value ?? 0).ToList());
            story.Frames.Clear();
            story.Frames.AddRange(order);
        }
    }

    private void AddUnplacedText(Dictionary<uint, Story> stories)
    {
        // Text that Publisher keeps in its scratch area or for objects it no longer shows is not part of a page.
        var count = stories.Values.Count(s => s.Frames.Count == 0 && s.Paragraphs.Exists(p => p.Runs.Exists(r => r.Text.AsSpan().ContainsAnyExcept(' ', '\t'))));
        if (count > 0)
        {
            _context.Warn($"{count} texts of the file are on no page and were left out.");
        }
    }

    private TableContent? Table(Chunk chunk, Story story, IEnumerable<TableArt> art, uint? cellColour, ArtStyles styles)
    {
        long rows = Field(chunk, 0x66)?.Value ?? 0, columns = Field(chunk, 0x67)?.Value ?? 0;
        var tracks = Entries(Field(chunk, 0x6D));
        if (rows < 1 || columns < 1 || rows + columns > tracks.Count || Follow(Field(chunk, 0x6B), CellsKind) is not { } cells)
        {
            _context.Warn("The grid of a table is damaged; its text was drawn as one block.");
            return null;
        }

        var table = new TableContent(Tracks(0, (int)columns), Tracks((int)columns, (int)rows)) { Story = story };
        foreach (var entry in Entries(Field(cells, 2)))
        {
            uint Number(byte id) => Blocks.Find(entry, id)?.Value ?? 0;
            double Inset(byte id) => Math.Clamp(Blocks.Find(entry, id)?.Points ?? 0, 0, 5000);
            uint row = Number(1), lastRow = Number(2), column = Number(3), lastColumn = Number(4);
            if (row > lastRow || column > lastColumn || lastRow >= rows || lastColumn >= columns)
            {
                _context.Warn("A cell lies outside the grid of its table.");
                (row, lastRow, column, lastColumn) = (Math.Min(row, (uint)rows - 1), Math.Min(row, (uint)rows - 1), Math.Min(column, (uint)columns - 1), Math.Min(column, (uint)columns - 1));
            }

            _context.CountShape();
            table.Cells.Add(new TableCell((int)row, (int)lastRow, (int)column, (int)lastColumn) { Insets = (Inset(0x0A), Inset(0x0B), Inset(0x0C), Inset(0x0D)) });
        }

        for (var i = 0; i < table.Cells.Count; i++)
        {
            table.Cells[i].Paragraphs = story.Cells is { } texts ? i < texts.Count ? texts[i] : [] : i == 0 ? story.Paragraphs : [];
        }

        foreach (var item in art)
        {
            uint Key(int id) => item.Keys.GetValueOrDefault(id);
            var p = item.Shape.Properties;
            if (p.Switch(0x01BF, 4) == false)
            {
                continue;
            }

            var isCell = Key(0x2001) == 0;
            var reference = isCell && cellColour is { } usual ? p.Own(0x0181) ?? usual : p.Get(0x0181);
            var colour = reference == uint.MaxValue ? Rgba.White : reference is { } value ? styles.Colour(value) : null;
            if (isCell)
            {
                if (Key(0x2003) < table.Cells.Count)
                {
                    table.Cells[(int)Key(0x2003)].Fill = colour?.WithAlpha(p.Fixed(0x0182, 1));
                }
            }
            else if (colour is { } ink && Key(0x2004) <= rows && Key(0x2006) <= rows && Key(0x2005) <= columns && Key(0x2007) <= columns)
            {
                table.Lines.Add(new TableLine(Key(0x2001) == 1, (int)Key(0x2004), (int)Key(0x2005), (int)Key(0x2006), (int)Key(0x2007), ink, Math.Clamp(p.Points(0x01CB, 0), 0, 1000)));
            }
        }

        return table;

        double[] Tracks(int start, int count)
        {
            var result = new double[count];
            var ends = tracks.GetRange(start, count).ConvertAll(t => Blocks.Find(t, 1)?.Points);
            var isComplete = true;
            for (var i = 0; i < count; i++)
            {
                isComplete &= ends[i] is { } end && end > (i == 0 ? 0 : ends[i - 1] ?? 0);
            }

            for (var i = 0; i < count; i++)
            {
                // The ends are where text has stretched the rows to; the sizes are what the author asked for.
                var points = isComplete ? ends[i]!.Value - (i == 0 ? 0 : ends[i - 1]!.Value) : Blocks.Find(tracks[start + i], 2)?.Points ?? 0;
                result[i] = Math.Clamp(points, 0, 20_000);
            }

            return result;
        }
    }

    private static void SetOutline(Node node, ArtShape shape)
    {
        var p = shape.Properties;
        node.IsRectangle = shape.Type is 1 or 75 or 202 or 201 && p.Array(0x0145) is null;
        if (node.Table is not null)
        {
            return;
        }

        if (node.IsRectangle)
        {
            node.Outline = [new OutlinePart(PathData.Rectangle(0, 0, node.Width, node.Height), true, true)];
        }
        else if (shape.Type is 20 or 32)
        {
            var line = new PathData();
            line.MoveTo(0, 0);
            line.LineTo(node.Width, node.Height);
            node.Outline = [new OutlinePart(line, false, true)];
        }
        else if (Definition(shape.Type, p) is { } definition)
        {
            node.Outline = ShapeGeometry.Outline(definition, i => p.Get(0x0147 + i) is { } value ? unchecked((int)value) : null, node.Width, node.Height);
        }
        else if (node.WordArt is null)
        {
            node.Outline = [new OutlinePart(PathData.Rectangle(0, 0, node.Width, node.Height), true, true)];
        }

        if (node.WordArt is not null)
        {
            node.Outline = null;
        }
    }

    private static ShapeDefinition? Definition(int type, ArtProperties p)
    {
        if (p.Entries(0x0145) is not { } points)
        {
            return ShapeTables.Find(type);
        }

        var vertices = new int[points.Count * 2];
        for (var i = 0; i < vertices.Length; i++)
        {
            // Compact points have two bytes a number, and cannot name calculations.
            vertices[i] = points.Size >= 8 ? Bytes.I32(points.Data, 6 + (i / 2 * points.Size) + (i % 2 * 4)) : (short)Bytes.U16(points.Data, 6 + (i / 2 * points.Size) + (i % 2 * 2));
        }

        var segments = new List<ushort>();
        if (p.Entries(0x0146) is { } commands)
        {
            for (var i = 0; i < commands.Count; i++)
            {
                segments.Add(Bytes.U16(commands.Data, 6 + (i * commands.Size)));
            }
        }

        var guides = new List<int>();
        if (p.Entries(0x0156) is { Size: 8 } formulas)
        {
            for (var i = 0; i < Math.Min(formulas.Count, 128) * 4; i++)
            {
                var value = Bytes.U16(formulas.Data, 6 + (i * 2));

                // Numbers have a sign; the operation and names do not.
                guides.Add(i % 4 == 0 || (guides[i / 4 * 4] & (0x2000 << ((i % 4) - 1))) != 0 ? value : (short)value);
            }
        }

        var kind = p.Get(0x0144, 1);
        return new ShapeDefinition
        {
            Left = p.Get(0x0140, 0),
            Top = p.Get(0x0141, 0),
            Right = p.Get(0x0142, 21600),
            Bottom = p.Get(0x0143, 21600),
            Vertices = vertices,
            Segments = [.. segments],
            Simple = (kind is 0 or 2, kind is 2 or 3),
            Guides = [.. guides],
        };
    }

    private sealed class Chunk(uint id, int kind, int offset, uint parent)
    {
        public uint Id { get; } = id;

        public int Kind { get; } = kind;

        public int Offset { get; } = offset;

        public uint Parent { get; } = parent;

        public int End { get; set; }

        public List<Block>? Fields { get; set; }
    }
}
