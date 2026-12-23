using System.Text;
using XRay.Pdf.Graphics;

namespace XRay.Publisher.Internal;

/// <summary>A shape of the drawing layer: where it is and what it looks like.</summary>
internal sealed class ArtShape
{
    /// <summary>The number of the object in the Contents stream; 0 for one without.</summary>
    public uint Id { get; init; }

    public int Type { get; init; }

    public required ArtProperties Properties { get; init; }

    public bool IsGroup { get; init; }

    public bool IsHidden { get; init; }

    /// <summary>Its size in points; null when the file gives no place for it.</summary>
    public (double Width, double Height)? Size { get; init; }

    /// <summary>Puts it on the page, whose origin is the point the file counts from.</summary>
    public Matrix ToPage { get; init; }

    public (double X, double Y, double Width, double Height)? GroupSpace { get; init; }
}

/// <summary>A cell fill or a border of a table, by the keys of its anchor.</summary>
internal sealed record TableArt(uint Table, Dictionary<int, uint> Keys, ArtShape Shape);

/// <summary>Reads the stream Escher/EscherStm, which has the drawing objects as [MS-ODRAW] defines them, with anchors of Publisher's own.</summary>
internal sealed class EscherReader
{
    private readonly byte[] _data;
    private readonly ReadContext _context;
    private readonly ArtProperties _defaults = new(null);

    private EscherReader(byte[] data, ReadContext context) => (_data, _context) = (data, context);

    /// <summary>The shapes from the back to the front.</summary>
    public List<ArtShape> Shapes { get; } = [];

    public List<TableArt> TableArt { get; } = [];

    /// <summary>The fill of table cells that name none.</summary>
    public uint? TableCellColour { get; private set; }

    public SortedDictionary<int, ImageData> Images { get; } = [];

    public static EscherReader Read(byte[] data, byte[]? delay, ReadContext context)
    {
        var reader = new EscherReader(data, context);
        var records = reader.Records(0, data.Length);
        foreach (var record in records)
        {
            if (record.Type != 0xF000)
            {
                continue;
            }

            foreach (var child in reader.Records(record.Start, record.End))
            {
                if (child.Type is 0xF00B or 0xF122)
                {
                    reader._defaults.Read(data, child.Start, child.End, child.Instance, context);
                }
                else if (child.Type == 0xF001)
                {
                    reader.ReadImages(child, delay);
                }
            }
        }

        foreach (var record in records)
        {
            if (record.Type == 0xF002)
            {
                reader.Visit(record, Space.Page, 0, record.Start >= 12 ? Bytes.U32(data, record.Start - 12) : 0);
            }
        }

        return reader;
    }

    private void ReadImages(Record store, byte[]? delay)
    {
        var number = 0;
        var unread = 0;
        foreach (var entry in Records(store.Start, store.End))
        {
            number++;
            if (Images.ContainsKey(number))
            {
                continue;
            }

            if (entry.Type == 0xF007 && Blips.ReadEntry(_data, entry.Start, entry.End, delay, _context) is { } image)
            {
                Images[number] = image;
            }
            else if (Bytes.U32(_data, entry.Start + 24) != 0)
            {
                unread++;
            }
        }

        if (unread > 0)
        {
            _context.Warn($"{unread} pictures are missing, damaged or of an unknown kind.");
        }
    }

    private void Visit(Record container, Space space, int depth, uint drawing)
    {
        if (depth > ReadContext.MaxDepth)
        {
            _context.Warn("Groups are nested too deeply; the innermost were left out.");
            return;
        }

        var isGroup = container.Type == 0xF003;
        foreach (var child in Records(container.Start, container.End))
        {
            if (child.Type == 0xF004)
            {
                // The first shape of a group is the group itself.
                if (ReadShape(child, space, drawing) is { IsGroup: true } shape && isGroup)
                {
                    space = new Space(shape, space);
                }
            }
            else if (child.IsContainer && child.Type != 0xF001)
            {
                Visit(child, space, depth + 1, drawing);
            }
        }
    }

    private ArtShape? ReadShape(Record record, Space space, uint drawing)
    {
        _context.CountShape();
        var properties = new ArtProperties(_defaults);
        Record? head = null, anchor = null, childAnchor = null, group = null;
        Dictionary<int, uint>? client = null;
        foreach (var child in Records(record.Start, record.End))
        {
            switch (child.Type)
            {
                case 0xF00A:
                    head = child;
                    break;
                case 0xF00B or 0xF122:
                    properties.Read(_data, child.Start, child.End, child.Instance, _context);
                    break;
                case 0xF010:
                    anchor = child;
                    break;
                case 0xF00F:
                    childAnchor = child;
                    break;
                case 0xF009:
                    group = child;
                    break;
                case 0xF011:
                    client = Keys(child);
                    break;
            }
        }

        if (head is not { } fsp)
        {
            return null;
        }

        var flags = Bytes.U32(_data, fsp.Start + 4);
        var keys = anchor is { } a ? Keys(a) : [];
        Box? box = null;
        if (keys.Keys.Any(k => k is >= 0x2001 and <= 0x2004))
        {
            double Side(int key) => unchecked((int)keys.GetValueOrDefault(key)) / 12700.0;
            box = new Box(Side(0x2001), Side(0x2002), Side(0x2003), Side(0x2004));
        }
        else if (childAnchor is { } c && c.Length >= 16)
        {
            box = space.Place(new Box(Bytes.I32(_data, c.Start), Bytes.I32(_data, c.Start + 4), Bytes.I32(_data, c.Start + 8), Bytes.I32(_data, c.Start + 12)));
        }

        var isNested = !space.IsPage;
        var angle = isNested && properties.Own(0x03C4) is { } relative ? unchecked((int)relative) / 65536.0 : properties.Fixed(0x0004, 0);
        bool flipX = properties.Switch(0x033F, 7) ?? (flags & 0x40) != 0, flipY = properties.Switch(0x033F, 6) ?? (flags & 0x80) != 0;
        if (isNested)
        {
            flipX = properties.Switch(0x03FF, 0) ?? flipX;
            flipY = properties.Switch(0x03FF, 1) ?? flipY;
        }

        (double, double)? size = null;
        var place = space.Turn;
        if (box is { } rectangle)
        {
            // Anchors may name their corners in any order. A quarter turn exchanges the sides of the anchor.
            var (left, right) = (Math.Min(rectangle.Left, rectangle.Right), Math.Max(rectangle.Left, rectangle.Right));
            var (top, bottom) = (Math.Min(rectangle.Top, rectangle.Bottom), Math.Max(rectangle.Top, rectangle.Bottom));
            double width = right - left, height = bottom - top, x = (left + right) / 2, y = (top + bottom) / 2;
            var turn = ((angle % 360) + 360) % 360;
            if (turn is (>= 45 and < 135) or (>= 225 and < 315))
            {
                (width, height) = (height, width);
            }

            size = (width, height);
            var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
            place = new Matrix(1, 0, 0, 1, -width / 2, -height / 2)
                * new Matrix(flipX ? -1 : 1, 0, 0, flipY ? -1 : 1, 0, 0)
                * new Matrix(cos, sin, -sin, cos, 0, 0)
                * new Matrix(1, 0, 0, 1, x, y)
                * space.Turn;
        }

        var shape = new ArtShape
        {
            Id = client?.GetValueOrDefault(0x6801) ?? 0,
            Type = fsp.Instance,
            Properties = properties,
            IsGroup = (flags & 1) != 0,
            IsHidden = space.IsHidden || properties.Switch(0x03BF, 1) == true,
            Size = size,
            ToPage = place,
            GroupSpace = group is { Length: >= 16 } g
                ? (Bytes.I32(_data, g.Start), Bytes.I32(_data, g.Start + 4), (double)Bytes.I32(_data, g.Start + 8) - Bytes.I32(_data, g.Start), (double)Bytes.I32(_data, g.Start + 12) - Bytes.I32(_data, g.Start + 4))
                : null,
        };
        if (shape.Id != 0)
        {
            Shapes.Add(shape);
        }
        else if (anchor is not null)
        {
            if (keys.TryGetValue(0x6802, out var table))
            {
                TableArt.Add(new TableArt(table, keys, shape));
            }
            else if (drawing == 2 && keys.Count == 0 && shape is { Type: 1, IsGroup: false })
            {
                TableCellColour ??= properties.Own(0x0181);
            }
        }

        return shape;
    }

    /// <summary>The keys and values of an anchor or of the data that ties a shape to its object.</summary>
    private Dictionary<int, uint> Keys(Record record)
    {
        var result = new Dictionary<int, uint>();
        for (var at = record.Start + 4; at + 6 <= record.End; at += 6)
        {
            _context.CountRecord();
            result.TryAdd(Bytes.U16(_data, at), Bytes.U32(_data, at + 2));
        }

        return result;
    }

    private List<Record> Records(int start, int end)
    {
        var result = new List<Record>();
        while (start + 8 <= end)
        {
            _context.CountRecord();
            int initial = Bytes.U16(_data, start), type = Bytes.U16(_data, start + 2);
            var length = Bytes.U32(_data, start + 4);
            if (type < 0xF000 || start + 8 + (long)length > end)
            {
                _context.Warn("The drawing layer is damaged; what follows the damage was left out.");
                if (type < 0xF000)
                {
                    break;
                }

                length = (uint)(end - start - 8);
            }

            var record = new Record(initial, type, start + 8, (int)(start + 8 + length));
            result.Add(record);

            // The number of the drawing stands between two containers of the outermost level.
            start = record.End + (type is 0xF000 or 0xF002 ? 4 : 0);
        }

        return result;
    }

    private readonly record struct Record(int Initial, int Type, int Start, int End)
    {
        public int Instance => Initial >> 4;

        public bool IsContainer => (Initial & 15) == 15;

        public int Length => End - Start;
    }

    /// <summary>The space that the children of a group are placed in.</summary>
    private sealed class Space
    {
        public static readonly Space Page = new();

        private readonly double _scaleX = 1 / 12700.0;
        private readonly double _scaleY = 1 / 12700.0;
        private readonly double _x;
        private readonly double _y;

        private Space()
        {
            (Turn, IsPage) = (Matrix.Identity, true);
        }

        public Space(ArtShape group, Space parent)
        {
            Turn = parent.Turn;
            IsHidden = group.IsHidden;

            // The group of the whole page has no place of its own.
            IsPage = parent.IsPage && group.Size is null;
            if (group.Size is not { } size)
            {
                return;
            }

            // Children stay where they are in the group's own box, and turn and flip with it.
            var (width, height) = size;
            if (group.GroupSpace is { Width: not 0, Height: not 0 } space)
            {
                _scaleX = width / space.Width;
                _scaleY = height / space.Height;
                _x = -space.X * _scaleX;
                _y = -space.Y * _scaleY;
            }

            Turn = group.ToPage;
            _isLocal = true;
        }

        private readonly bool _isLocal;

        /// <summary>Puts what <see cref="Place"/> gives on the page.</summary>
        public Matrix Turn { get; }

        public bool IsPage { get; }

        public bool IsHidden { get; }

        public Box Place(Box box) => _isLocal || IsPage
            ? new Box((box.Left * _scaleX) + _x, (box.Top * _scaleY) + _y, (box.Right * _scaleX) + _x, (box.Bottom * _scaleY) + _y)
            : box;
    }
}
