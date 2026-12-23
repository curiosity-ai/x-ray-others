using System.Buffers.Binary;
using System.Text;
using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>
/// Draws the records of an enhanced metafile ([MS-EMF]) or a Windows metafile ([MS-WMF]): lines, shapes, paths, text and bitmaps. Raster
/// operations, regions other than rectangles and EMF+ records are left out; most metafiles with EMF+ hold plain records too.
/// </summary>
internal sealed class Metafile
{
    private const int MaxRecords = 2_000_000;
    private const int MaxHandles = 65_536;

    private readonly FontSet _fonts;
    private readonly ReadContext _context;
    private readonly List<DrawItem> _output;
    private readonly Dictionary<int, object> _objects = [];
    private readonly Stack<State> _saved = new();
    private Matrix _toPage;
    private State _state = new();
    private PathData? _path;
    private bool _drawn;

    private Metafile(FontSet fonts, ReadContext context, List<DrawItem> output)
    {
        _fonts = fonts;
        _context = context;
        _output = output;
    }

    /// <summary>Adds what the metafile draws; the matrix maps the unit square with its corner at the top left to the page.</summary>
    /// <returns>False when nothing could be drawn.</returns>
    public static bool Play(byte[] data, ImageKind kind, Matrix place, FontSet fonts, ReadContext context, List<DrawItem> output)
    {
        var items = new List<DrawItem>();
        var player = new Metafile(fonts, context, items);
        try
        {
            if (kind == ImageKind.Emf)
            {
                player.PlayEmf(data, place);
            }
            else
            {
                player.PlayWmf(data, place);
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException or ArgumentException)
        {
            context.Warn("A metafile picture is damaged; it was drawn up to the damage.");
        }

        if (!player._drawn)
        {
            context.Warn("A metafile picture holds nothing this library can draw.");
            return false;
        }

        // Records may draw outside the frame of the picture.
        output.Add(new GroupItem { Items = items, Clip = PathData.Rectangle(0, 0, 1, 1).Transform(place) });
        return true;
    }

    private static int I32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);

    private static short I16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data[at..]);

    private static float F32(ReadOnlySpan<byte> data, int at)
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(data[at..]);
        return float.IsFinite(value) ? value : 0;
    }

    private static Rgba Colour(ReadOnlySpan<byte> data, int at) => new(data[at], data[at + 1], data[at + 2]);

    private void PlayEmf(ReadOnlySpan<byte> data, Matrix place)
    {
        // Bounds in device units, frame in hundredths of a millimetre, then the size of the reference device.
        double left = I32(data, 8), top = I32(data, 12), right = I32(data, 16), bottom = I32(data, 20);
        double frameLeft = I32(data, 24), frameTop = I32(data, 28), frameRight = I32(data, 32), frameBottom = I32(data, 36);
        double pixelsX = I32(data, 72), pixelsY = I32(data, 76), millimetresX = I32(data, 80), millimetresY = I32(data, 84);
        if (frameRight > frameLeft && frameBottom > frameTop && pixelsX > 0 && pixelsY > 0 && millimetresX > 0 && millimetresY > 0)
        {
            double sx = pixelsX / (millimetresX * 100), sy = pixelsY / (millimetresY * 100);
            (left, right, top, bottom) = (frameLeft * sx, frameRight * sx, frameTop * sy, frameBottom * sy);
        }

        if (right <= left || bottom <= top)
        {
            return;
        }

        _toPage = new Matrix(1 / (right - left), 0, 0, 1 / (bottom - top), -left / (right - left), -top / (bottom - top)) * place;
        var at = 0;
        for (var i = 0; i < MaxRecords && at + 8 <= data.Length; i++)
        {
            if ((i & 0xFF) == 0)
            {
                _context.Token.ThrowIfCancellationRequested();
            }

            int type = I32(data, at), size = I32(data, at + 4);
            if (size < 8 || size > data.Length - at || type == 14 || _output.Count > _context.Options.MaxDrawItems)
            {
                break;
            }

            EmfRecord(type, data.Slice(at, size));
            at += size;
        }
    }

    private void EmfRecord(int type, ReadOnlySpan<byte> r)
    {
        switch (type)
        {
            case 2:
                Poly(Points32(r, 28, I32(r, 24)), Shape.Bezier);
                break;
            case 3:
                Poly(Points32(r, 28, I32(r, 24)), Shape.Polygon);
                break;
            case 4:
                Poly(Points32(r, 28, I32(r, 24)), Shape.Polyline);
                break;
            case 5:
                Poly(Points32(r, 28, I32(r, 24)), Shape.BezierTo);
                break;
            case 6:
                Poly(Points32(r, 28, I32(r, 24)), Shape.PolylineTo);
                break;
            case 7 or 8:
                PolyPoly(r, false, type == 8);
                break;
            case 9:
                (_state.WindowX, _state.WindowY) = (I32(r, 8), I32(r, 12));
                break;
            case 10:
                (_state.WindowLeft, _state.WindowTop) = (I32(r, 8), I32(r, 12));
                break;
            case 11:
                (_state.ViewX, _state.ViewY) = (I32(r, 8), I32(r, 12));
                break;
            case 12:
                (_state.ViewLeft, _state.ViewTop) = (I32(r, 8), I32(r, 12));
                break;
            case 17:
                MapMode(I32(r, 8));
                break;
            case 18:
                _state.Opaque = I32(r, 8) == 2;
                break;
            case 19:
                _state.EvenOdd = I32(r, 8) != 2;
                break;
            case 22:
                _state.Align = I32(r, 8);
                break;
            case 24:
                _state.TextColour = Colour(r, 8);
                break;
            case 25:
                _state.Background = Colour(r, 8);
                break;
            case 27:
                MoveTo(I32(r, 8), I32(r, 12));
                break;
            case 30:
                ClipTo(I32(r, 8), I32(r, 12), I32(r, 16), I32(r, 20));
                break;
            case 33:
                Save();
                break;
            case 34:
                Restore(I32(r, 8));
                break;
            case 35:
                _state.World = World(r, 8);
                break;
            case 36:
                _state.World = I32(r, 32) switch
                {
                    1 => Matrix.Identity,
                    2 => World(r, 8) * _state.World,
                    3 => _state.World * World(r, 8),
                    _ => World(r, 8),
                };
                break;
            case 37:
                Select(I32(r, 8));
                break;
            case 38:
                Store(I32(r, 8), new Pen(I32(r, 12) & 0xF, I32(r, 16), Colour(r, 24), false));
                break;
            case 95:
                Store(I32(r, 8), new Pen(I32(r, 28) & 0xF, I32(r, 32), Colour(r, 40), (I32(r, 28) & 0x10000) == 0));
                break;
            case 39:
                Store(I32(r, 8), new Brush(I32(r, 12), Colour(r, 16), I32(r, 20)));
                break;
            case 93 or 94:
                Store(I32(r, 8), new Brush(0, new Rgba(192, 192, 192), 0));
                break;
            case 40:
                _objects.Remove(I32(r, 8));
                break;
            case 82:
                var name = r.Length >= 104 ? Encoding.Unicode.GetString(r.Slice(40, 64)) : "";
                Store(I32(r, 8), new Font(Terminated(name), I32(r, 12), I32(r, 20), I32(r, 28) >= 600, r[32] != 0, r[33] != 0, r[34] != 0, r[35]));
                break;
            case 41:
                break;
            case 42:
                Ellipse(I32(r, 8), I32(r, 12), I32(r, 16), I32(r, 20));
                break;
            case 43:
                Rectangle(I32(r, 8), I32(r, 12), I32(r, 16), I32(r, 20), 0, 0);
                break;
            case 44:
                Rectangle(I32(r, 8), I32(r, 12), I32(r, 16), I32(r, 20), I32(r, 24), I32(r, 28));
                break;
            case 45 or 46 or 47 or 55:
                Arc(I32(r, 8), I32(r, 12), I32(r, 16), I32(r, 20), I32(r, 24), I32(r, 28), I32(r, 32), I32(r, 36), type switch { 46 => 1, 47 => 2, 55 => 3, _ => 0 });
                break;
            case 54:
                LineTo(I32(r, 8), I32(r, 12));
                break;
            case 57:
                _state.Clockwise = I32(r, 8) == 2;
                break;
            case 59:
                _path = new PathData();
                break;
            case 60:
                break;
            case 61:
                _path?.Close();
                break;
            case 62 or 63 or 64:
                if (_path is { } path)
                {
                    _path = null;
                    Paint(path, type != 64, type != 62, true);
                }

                break;
            case 67:
                if (_path is { } clip)
                {
                    _path = null;
                    _state.Clip = I32(r, 8) is 5 or 1 ? clip : _state.Clip;
                }

                break;
            case 68:
                _path = null;
                break;
            case 75:
                Region(r);
                break;
            case 76 or 77 when r.Length >= 100:
                // Without a source this fills the rectangle; pattern copies and black or white fills are common.
                Blit(r, I32(r, 24), I32(r, 28), I32(r, 32), I32(r, 36), I32(r, 40), I32(r, 84), I32(r, 88), I32(r, 92), I32(r, 96));
                break;
            case 80 when r.Length >= 76:
                Dib(r, I32(r, 24), I32(r, 28), I32(r, 40), I32(r, 44), I32(r, 48), I32(r, 52), I32(r, 56), I32(r, 60));
                break;
            case 81 when r.Length >= 80:
                Dib(r, I32(r, 24), I32(r, 28), I32(r, 72), I32(r, 76), I32(r, 48), I32(r, 52), I32(r, 56), I32(r, 60));
                break;
            case 83 or 84:
                EmfText(r, type == 84);
                break;
            case 85:
                Poly(Points16(r, 28, I32(r, 24)), Shape.Bezier);
                break;
            case 86:
                Poly(Points16(r, 28, I32(r, 24)), Shape.Polygon);
                break;
            case 87:
                Poly(Points16(r, 28, I32(r, 24)), Shape.Polyline);
                break;
            case 88:
                Poly(Points16(r, 28, I32(r, 24)), Shape.BezierTo);
                break;
            case 89:
                Poly(Points16(r, 28, I32(r, 24)), Shape.PolylineTo);
                break;
            case 90 or 91:
                PolyPoly(r, true, type == 91);
                break;
        }
    }

    private void PlayWmf(ReadOnlySpan<byte> data, Matrix place)
    {
        var at = 0;
        double left = 0, top = 0, right = 0, bottom = 0;
        if (I32(data, 0) == unchecked((int)0x9AC6CDD7))
        {
            (left, top, right, bottom) = (I16(data, 6), I16(data, 8), I16(data, 10), I16(data, 12));
            at = 22;
        }

        at += 18;
        _toPage = place;

        // The window of the first records decides how units map to the picture; a placeable header does when they have none.
        var window = (X: 0.0, Y: 0.0, W: right - left, H: bottom - top, Set: false);
        (window.X, window.Y) = (left, top);
        for (int i = 0, scan = at; i < 64 && scan + 6 <= data.Length; i++)
        {
            int size = I32(data, scan), function = BinaryPrimitives.ReadUInt16LittleEndian(data[(scan + 4)..]);
            if (size < 3 || size > (data.Length - scan) / 2)
            {
                break;
            }

            if (function == 0x020B && size >= 5)
            {
                (window.Y, window.X) = (I16(data, scan + 6), I16(data, scan + 8));
            }
            else if (function == 0x020C && size >= 5)
            {
                (window.H, window.W, window.Set) = (I16(data, scan + 6), I16(data, scan + 8), true);
            }

            scan += size * 2;
        }

        if (window.W == 0 || window.H == 0)
        {
            return;
        }

        // Later changes of the window are relative to the first one.
        (_state.WindowLeft, _state.WindowTop, _state.WindowX, _state.WindowY) = (window.X, window.Y, window.W, window.H);
        (_state.ViewX, _state.ViewY, _state.Mapped) = (1, 1, true);
        for (var i = 0; i < MaxRecords && at + 6 <= data.Length; i++)
        {
            if ((i & 0xFF) == 0)
            {
                _context.Token.ThrowIfCancellationRequested();
            }

            int size = I32(data, at), function = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 4)..]);
            if (size < 3 || size > (data.Length - at) / 2 || function == 0 || _output.Count > _context.Options.MaxDrawItems)
            {
                break;
            }

            WmfRecord(function, data.Slice(at + 6, (size * 2) - 6));
            at += size * 2;
        }
    }

    private void WmfRecord(int function, ReadOnlySpan<byte> r)
    {
        switch (function)
        {
            case 0x020B:
                (_state.WindowTop, _state.WindowLeft) = (I16(r, 0), I16(r, 2));
                break;
            case 0x020C:
                (_state.WindowY, _state.WindowX) = (I16(r, 0), I16(r, 2));
                break;
            case 0x001E:
                Save();
                break;
            case 0x0127:
                Restore(I16(r, 0));
                break;
            case 0x0102:
                _state.Opaque = I16(r, 0) == 2;
                break;
            case 0x0106:
                _state.EvenOdd = I16(r, 0) != 2;
                break;
            case 0x012E:
                _state.Align = I16(r, 0);
                break;
            case 0x0209:
                _state.TextColour = Colour(r, 0);
                break;
            case 0x0201:
                _state.Background = Colour(r, 0);
                break;
            case 0x02FA:
                Add(new Pen(I16(r, 0) & 0xF, I16(r, 2), Colour(r, 6), false));
                break;
            case 0x02FC:
                Add(new Brush(I16(r, 0), Colour(r, 2), I16(r, 6)));
                break;
            case 0x02FB:
                var name = r.Length > 18 ? Encoding.Latin1.GetString(r[18..Math.Min(r.Length, 50)]) : "";
                Add(new Font(Terminated(name), I16(r, 0), I16(r, 4), I16(r, 8) >= 600, r[10] != 0, r[11] != 0, r[12] != 0, r[13]));
                break;
            case 0x00F7 or 0x06FF or 0x0142 or 0x01F9:
                Add(function is 0x0142 or 0x01F9 ? new Brush(0, new Rgba(192, 192, 192), 0) : new object());
                break;
            case 0x012D:
                Select(I16(r, 0));
                break;
            case 0x01F0:
                _objects.Remove(I16(r, 0));
                break;
            case 0x0214:
                MoveTo(I16(r, 2), I16(r, 0));
                break;
            case 0x0213:
                LineTo(I16(r, 2), I16(r, 0));
                break;
            case 0x0324:
                Poly(Points16(r, 2, I16(r, 0)), Shape.Polygon);
                break;
            case 0x0325:
                Poly(Points16(r, 2, I16(r, 0)), Shape.Polyline);
                break;
            case 0x0538:
                int polygons = I16(r, 0), point = 2 + (polygons * 2);
                var path = new PathData();
                for (var i = 0; i < polygons; i++)
                {
                    int count = I16(r, 2 + (i * 2));
                    Append(path, Points16(r, point, count), Shape.Polygon);
                    point += count * 4;
                }

                Paint(path, true, true, false);
                break;
            case 0x041B:
                Rectangle(I16(r, 6), I16(r, 4), I16(r, 2), I16(r, 0), 0, 0);
                break;
            case 0x061C:
                Rectangle(I16(r, 10), I16(r, 8), I16(r, 6), I16(r, 4), I16(r, 2), I16(r, 0));
                break;
            case 0x0418:
                Ellipse(I16(r, 6), I16(r, 4), I16(r, 2), I16(r, 0));
                break;
            case 0x0817 or 0x0830 or 0x081A:
                Arc(I16(r, 14), I16(r, 12), I16(r, 10), I16(r, 8), I16(r, 6), I16(r, 4), I16(r, 2), I16(r, 0), function switch { 0x0830 => 1, 0x081A => 2, _ => 0 });
                break;
            case 0x0416:
                ClipTo(I16(r, 6), I16(r, 4), I16(r, 2), I16(r, 0));
                break;
            case 0x0521:
                int length = I16(r, 0), padded = (length + 1) & ~1;
                Text(BytesOf(r.Slice(2, length)), I16(r, 4 + padded), I16(r, 2 + padded), null);
                break;
            case 0x0A32:
                int characters = I16(r, 4), options = I16(r, 6), text = 8 + ((options & 6) != 0 ? 8 : 0);
                if ((options & 2) != 0)
                {
                    Fill(I16(r, 8), I16(r, 10), I16(r, 12), I16(r, 14));
                }

                Text(BytesOf(r.Slice(text, characters)), I16(r, 2), I16(r, 0), Advances(r, text + ((characters + 1) & ~1), characters, false));
                break;
            case 0x0F43 when r.Length > 22:
                WmfDib(r[22..], I16(r, 20), I16(r, 18), I16(r, 16), I16(r, 14));
                break;
            case 0x0B41 when r.Length > 20:
                WmfDib(r[20..], I16(r, 18), I16(r, 16), I16(r, 14), I16(r, 12));
                break;
            case 0x0940 when r.Length > 16:
                WmfDib(r[16..], I16(r, 14), I16(r, 12), I16(r, 10), I16(r, 8));
                break;
        }
    }

    private void WmfDib(ReadOnlySpan<byte> dib, int x, int y, int width, int height)
    {
        if (ImageData.FromDib(dib, default) is { } image)
        {
            Image(image, x, y, width, height);
        }
    }

    private static string Terminated(string name)
    {
        var end = name.IndexOf('\0', StringComparison.Ordinal);
        return end < 0 ? name : name[..end];
    }

    private static Matrix World(ReadOnlySpan<byte> r, int at) => new(F32(r, at), F32(r, at + 4), F32(r, at + 8), F32(r, at + 12), F32(r, at + 16), F32(r, at + 20));

    private Matrix Transform()
    {
        var s = _state;
        var matrix = s.World;
        if (s.Mapped && s.WindowX != 0 && s.WindowY != 0)
        {
            double sx = s.ViewX / s.WindowX, sy = s.ViewY / s.WindowY;
            matrix *= new Matrix(sx, 0, 0, sy, s.ViewLeft - (s.WindowLeft * sx), s.ViewTop - (s.WindowTop * sy));
        }

        return matrix * _toPage;
    }

    private void MapMode(int mode)
    {
        _state.Mapped = mode is 7 or 8;
        if (mode == 7)
        {
            _state.Isotropic = true;
        }
    }

    private void Save()
    {
        if (_saved.Count < 1024)
        {
            _saved.Push(_state.Clone());
        }
    }

    private void Restore(int index)
    {
        var count = index < 0 ? -index : _saved.Count - index + 1;
        for (; count > 0 && _saved.Count > 0; count--)
        {
            _state = _saved.Pop();
        }
    }

    private void Store(int index, object value)
    {
        if (index is >= 0 and < MaxHandles)
        {
            _objects[index] = value;
        }
    }

    /// <summary>A Windows metafile numbers objects by the first free slot.</summary>
    private void Add(object value)
    {
        for (var i = 0; i < 4096; i++)
        {
            if (_objects.TryAdd(i, value))
            {
                return;
            }
        }
    }

    private void Select(int handle)
    {
        object? found = (uint)handle switch
        {
            0x80000000 => new Brush(0, Rgba.White, 0),
            0x80000001 => new Brush(0, new Rgba(192, 192, 192), 0),
            0x80000002 => new Brush(0, new Rgba(128, 128, 128), 0),
            0x80000003 => new Brush(0, new Rgba(64, 64, 64), 0),
            0x80000004 => new Brush(0, Rgba.Black, 0),
            0x80000005 => new Brush(1, Rgba.White, 0),
            0x80000006 => new Pen(0, 0, Rgba.White, false),
            0x80000007 => new Pen(0, 0, Rgba.Black, false),
            0x80000008 => new Pen(5, 0, Rgba.Black, false),
            >= 0x8000000A and <= 0x80000011 => new Font("Arial", -12, 0, false, false, false, false),
            _ => _objects.GetValueOrDefault(handle),
        };
        switch (found)
        {
            case Pen pen:
                _state.Pen = pen;
                break;
            case Brush brush:
                _state.Brush = brush;
                break;
            case Font font:
                _state.Font = font;
                break;
        }
    }

    private static List<PathPoint> Points32(ReadOnlySpan<byte> r, int at, int count)
    {
        var result = new List<PathPoint>();
        for (var i = 0; i < count && at + 8 <= r.Length; i++, at += 8)
        {
            result.Add(new PathPoint(I32(r, at), I32(r, at + 4)));
        }

        return result;
    }

    private static List<PathPoint> Points16(ReadOnlySpan<byte> r, int at, int count)
    {
        var result = new List<PathPoint>();
        for (var i = 0; i < count && at + 4 <= r.Length; i++, at += 4)
        {
            result.Add(new PathPoint(I16(r, at), I16(r, at + 2)));
        }

        return result;
    }

    private void PolyPoly(ReadOnlySpan<byte> r, bool small, bool closed)
    {
        int count = I32(r, 24), at = 32 + (count * 4);
        var path = new PathData();
        for (var i = 0; i < count && at < r.Length; i++)
        {
            var points = I32(r, 32 + (i * 4));
            Append(path, small ? Points16(r, at, points) : Points32(r, at, points), closed ? Shape.Polygon : Shape.Polyline);
            at = checked(at + (points * (small ? 4 : 8)));
        }

        Paint(path, closed, true, false);
    }

    private void Poly(List<PathPoint> points, Shape shape)
    {
        var path = new PathData();
        Append(path, points, shape);
        if (points.Count > 0 && shape is Shape.BezierTo or Shape.PolylineTo)
        {
            _state.At = points[^1];
        }

        Paint(path, shape == Shape.Polygon, true, false);
    }

    private void Append(PathData path, List<PathPoint> points, Shape shape)
    {
        var i = 0;
        if (shape is Shape.BezierTo or Shape.PolylineTo)
        {
            if (_path is null || _path.Ops.Count == 0 || _path.Ops[^1] == PathOp.Close)
            {
                path.MoveTo(_state.At.X, _state.At.Y);
            }
        }
        else if (points.Count > 1)
        {
            path.MoveTo(points[0].X, points[0].Y);
            i = 1;
        }

        if (shape is Shape.Bezier or Shape.BezierTo)
        {
            for (; i + 2 < points.Count; i += 3)
            {
                path.CurveTo(points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y, points[i + 2].X, points[i + 2].Y);
            }
        }
        else
        {
            for (; i < points.Count; i++)
            {
                path.LineTo(points[i].X, points[i].Y);
            }
        }

        if (shape == Shape.Polygon)
        {
            path.Close();
        }
    }

    private void MoveTo(double x, double y)
    {
        _state.At = new PathPoint(x, y);
        if (_path is not null)
        {
            _path.Append(PointPath(x, y), Transform());
        }
    }

    private static PathData PointPath(double x, double y)
    {
        var path = new PathData();
        path.MoveTo(x, y);
        return path;
    }

    private void LineTo(double x, double y)
    {
        var path = new PathData();
        if (_path is null || _path.Ops.Count == 0)
        {
            path.MoveTo(_state.At.X, _state.At.Y);
        }

        path.LineTo(x, y);
        _state.At = new PathPoint(x, y);

        // Separate lines that follow each other are one line, so that their joins look right.
        if (_path is null && _output.Count > 0 && _output[^1] is PathItem { Fill: null, Stroke: { } stroke } last && ReferenceEquals(_state.LastPen, _state.Pen) && last.Path.Points.Count > 0
            && last.Path.Ops[^1] == PathOp.Line && Math.Abs(last.Path.Points[^1].X - Transform().Transform(path.Points[0]).X) < 1e-6 && Math.Abs(last.Path.Points[^1].Y - Transform().Transform(path.Points[0]).Y) < 1e-6 && stroke.Width >= 0)
        {
            var to = Transform().Transform(path.Points[1]);
            last.Path.LineTo(to.X, to.Y);
            return;
        }

        Paint(path, false, true, false);
        _state.LastPen = _state.Pen;
    }

    private void Rectangle(double x0, double y0, double x1, double y1, double cornerX, double cornerY)
    {
        var path = PathData.Rectangle(x0, y0, x1 - x0, y1 - y0);
        if (cornerX > 0 && cornerY > 0)
        {
            var rounded = Geometry.Round(path.Transform(Matrix.CreateScale(1, cornerX / cornerY)), cornerX / 2);
            path = rounded.Transform(Matrix.CreateScale(1, cornerY / cornerX));
        }

        Paint(path, true, true, false);
    }

    private void Ellipse(double x0, double y0, double x1, double y1) =>
        Paint(PathData.Ellipse(new Matrix((x1 - x0) / 2, 0, 0, (y1 - y0) / 2, (x0 + x1) / 2, (y0 + y1) / 2)), true, true, false);

    /// <param name="x0">The left of the box of the ellipse.</param>
    /// <param name="y0">Its top.</param>
    /// <param name="x1">Its right.</param>
    /// <param name="y1">Its bottom.</param>
    /// <param name="sx">A point on the radius where the arc starts.</param>
    /// <param name="sy">Its y.</param>
    /// <param name="ex">A point on the radius where it ends.</param>
    /// <param name="ey">Its y.</param>
    /// <param name="kind">0 for an arc, 1 for a chord, 2 for a pie, 3 for an arc joined to the current point.</param>
    private void Arc(double x0, double y0, double x1, double y1, double sx, double sy, double ex, double ey, int kind)
    {
        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, rx = (x1 - x0) / 2, ry = (y1 - y0) / 2;
        if (rx == 0 || ry == 0)
        {
            return;
        }

        double from = Math.Atan2((sy - cy) / ry, (sx - cx) / rx), to = Math.Atan2((ey - cy) / ry, (ex - cx) / rx);

        // y runs down, so counterclockwise means that the angle falls.
        if (_state.Clockwise)
        {
            to += to <= from ? 2 * Math.PI : 0;
        }
        else
        {
            to -= to >= from ? 2 * Math.PI : 0;
        }

        var path = new PathData();
        var start = new PathPoint(cx + (rx * Math.Cos(from)), cy + (ry * Math.Sin(from)));
        if (kind == 2)
        {
            path.MoveTo(cx, cy);
            path.LineTo(start.X, start.Y);
        }
        else if (kind == 3)
        {
            if (_path is null || _path.Ops.Count == 0)
            {
                path.MoveTo(_state.At.X, _state.At.Y);
            }

            path.LineTo(start.X, start.Y);
        }
        else
        {
            path.MoveTo(start.X, start.Y);
        }

        const int Steps = 4;
        var step = (to - from) / Steps;
        var k = 4 / 3.0 * Math.Tan(step / 4);
        for (var i = 0; i < Steps; i++)
        {
            double a = from + (step * i), b = a + step;
            path.CurveTo(
                cx + (rx * (Math.Cos(a) - (k * Math.Sin(a)))),
                cy + (ry * (Math.Sin(a) + (k * Math.Cos(a)))),
                cx + (rx * (Math.Cos(b) + (k * Math.Sin(b)))),
                cy + (ry * (Math.Sin(b) - (k * Math.Cos(b)))),
                cx + (rx * Math.Cos(b)),
                cy + (ry * Math.Sin(b)));
        }

        if (kind is 1 or 2)
        {
            path.Close();
        }

        Paint(path, kind is 1 or 2, true, false);
    }

    /// <summary>Paints a path, or adds it to the open one. A finished path is in page coordinates already.</summary>
    private void Paint(PathData path, bool fill, bool stroke, bool finished)
    {
        if (path.Points.Count == 0)
        {
            return;
        }

        if (!finished)
        {
            path = path.Transform(Transform());
            if (_path is not null)
            {
                _path.Append(path, Matrix.Identity);
                return;
            }
        }

        var pen = stroke && _state.Pen is { Style: not 5 } own ? own : null;
        Paint? paint = null;
        if (fill && _state.Brush.Style != 1)
        {
            var brush = _state.Brush;
            var hatch = brush.Style == 2 ? brush.Hatch switch { 0 => 6, 1 => 7, 2 => 5, 3 => 2, 4 => 3, 5 => 4, _ => 0 } : 0;
            paint = hatch > 0 ? Patterns.Tile(hatch, brush.Colour, _state.Opaque ? _state.Background : _state.Background.WithAlpha(0)) : new SolidPaint(brush.Colour);
        }

        Stroke? line = null;
        if (pen is not null)
        {
            var matrix = Transform();
            var width = Math.Clamp(Math.Abs(pen.Width) * (pen.Cosmetic && pen.Width <= 1 ? 0 : Math.Sqrt(Math.Abs(matrix.Determinant))), 0.25, 1000);
            var pattern = pen.Style switch { 1 => 9, 2 => 10, 3 => 11, 4 => 12, _ => 1 };
            line = new Stroke(pen.Colour, width, pattern == 1 ? Cap.Round : Cap.Butt, Patterns.Dashes(pattern, width));
        }

        if (paint is not null || line is not null)
        {
            Output(new PathItem(path, paint, line, _state.EvenOdd));
        }
    }

    private void Fill(double x0, double y0, double x1, double y1) =>
        Output(new PathItem(PathData.Rectangle(x0, y0, x1 - x0, y1 - y0).Transform(Transform()), new SolidPaint(_state.Background), null));

    private void Output(DrawItem item)
    {
        _drawn = true;
        _output.Add(_state.Clip is { } clip ? new GroupItem { Items = [item], Clip = clip } : item);
    }

    private void ClipTo(double x0, double y0, double x1, double y1) => _state.Clip = PathData.Rectangle(x0, y0, x1 - x0, y1 - y0).Transform(Transform());

    private void Region(ReadOnlySpan<byte> r)
    {
        int size = I32(r, 8), mode = I32(r, 12);
        if (size == 0 || r.Length < 48)
        {
            _state.Clip = null;
            return;
        }

        if (mode is not (1 or 5))
        {
            return;
        }

        // Regions are in device units.
        var path = new PathData();
        var count = I32(r, 24);
        for (int i = 0, at = 48; i < count && at + 16 <= r.Length; i++, at += 16)
        {
            path.Append(PathData.Rectangle(I32(r, at), I32(r, at + 4), I32(r, at + 8) - I32(r, at), I32(r, at + 12) - I32(r, at + 4)), _toPage);
        }

        _state.Clip = path;
    }

    private void Blit(ReadOnlySpan<byte> r, int x, int y, int width, int height, int operation, int headerAt, int headerSize, int bitsAt, int bitsSize)
    {
        if (headerSize > 0 && bitsSize > 0)
        {
            Dib(r, x, y, width, height, headerAt, headerSize, bitsAt, bitsSize);
            return;
        }

        Rgba? colour = (uint)operation switch
        {
            0x00F00021 => _state.Brush.Style == 1 ? null : _state.Brush.Colour,
            0x00000042 => Rgba.Black,
            0x00FF0062 => Rgba.White,
            _ => null,
        };
        if (colour is { } solid)
        {
            Output(new PathItem(PathData.Rectangle(x, y, width, height).Transform(Transform()), new SolidPaint(solid), null));
        }
    }

    private void Dib(ReadOnlySpan<byte> r, int x, int y, int width, int height, int headerAt, int headerSize, int bitsAt, int bitsSize)
    {
        if (headerSize <= 0 || bitsSize <= 0)
        {
            return;
        }

        if (ImageData.FromDib(r.Slice(headerAt, headerSize), r.Slice(bitsAt, bitsSize)) is { } image)
        {
            Image(image, x, y, width, height);
        }
    }

    private void Image(ImageData image, double x, double y, double width, double height)
    {
        if (width != 0 && height != 0)
        {
            _context.CountBytes(image.Bytes.Length);
            Output(new ImageItem(image, new Matrix(width, 0, 0, height, x, y) * Transform(), 1));
        }
    }

    private static double[]? Advances(ReadOnlySpan<byte> r, int at, int count, bool wide)
    {
        var size = wide ? 4 : 2;
        if (at < 0 || count <= 0 || at + ((long)count * size) > r.Length)
        {
            return null;
        }

        var result = new double[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = wide ? I32(r, at + (i * 4)) : I16(r, at + (i * 2));
        }

        return result;
    }

    private void EmfText(ReadOnlySpan<byte> r, bool wide)
    {
        int x = I32(r, 36), y = I32(r, 40), count = I32(r, 44), at = I32(r, 48), options = I32(r, 52);
        if ((options & 2) != 0)
        {
            Fill(I32(r, 56), I32(r, 60), I32(r, 64), I32(r, 68));
        }

        // Glyph numbers instead of characters mean nothing without the very font.
        if (count is <= 0 or > 1_000_000 || (options & 0x10) != 0)
        {
            return;
        }

        var text = wide ? Encoding.Unicode.GetString(r.Slice(at, checked(count * 2))) : BytesOf(r.Slice(at, count));
        Text(text, x, y, Advances(r, I32(r, 72), count, true));
    }

    /// <summary>Text in bytes is in the code page that the character set of the font stands for.</summary>
    private string BytesOf(ReadOnlySpan<byte> text)
    {
        var codePage = _state.Font.Charset switch
        {
            128 => 932,
            129 => 949,
            134 => 936,
            136 => 950,
            161 => 1253,
            162 => 1254,
            163 => 1258,
            177 => 1255,
            178 => 1256,
            186 => 1257,
            204 => 1251,
            222 => 874,
            238 => 1250,
            _ => 1252,
        };
        return (CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1).GetString(text);
    }

    private void Text(string text, double x, double y, double[]? advances)
    {
        text = string.Concat(text.EnumerateRunes().Where(static rune => rune.Value is >= ' ' and not (>= 0xFFF9 and <= 0xFFFF)));
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var matrix = Transform();
        var font = _state.Font;
        var scale = Math.Sqrt(Math.Abs(matrix.Determinant));
        if ((_state.Align & 1) != 0)
        {
            (x, y) = (_state.At.X, _state.At.Y);
        }

        // A positive height is that of the line, a negative one that of the letters.
        var size = (font.Height == 0 ? 12 : font.Height < 0 ? -font.Height : font.Height * 0.87) * scale;
        if (size is not (> 0.01 and < 5000) || scale is not (> 1e-9 and < 1e9))
        {
            return;
        }

        var parts = _fonts.Split(text, font.Name.Length == 0 ? "Arial" : font.Name.TrimStart('@'), null, null, font.Bold, font.Italic).ToList();
        double natural = 0, ascent = 0;
        foreach (var (part, face) in parts)
        {
            natural += FontSet.Measure(face, part, size);
            ascent = Math.Max(ascent, face.Ascent * size);
        }

        var wanted = advances is null ? natural : Math.Abs(advances.Sum()) * scale;
        var stretch = natural > 0 && wanted > 0 ? Math.Clamp(wanted / natural, 0.2, 5) : 1;
        natural *= stretch;
        var start = (_state.Align & 6) switch { 6 => -natural / 2, 2 => -natural, _ => 0 };
        var drop = (_state.Align & 24) switch { 24 => 0, 8 => -size * 0.22, _ => ascent };
        var turn = -font.Escapement / 10.0 * Math.PI / 180;

        // Letters stay upright when the units run up.
        var place = new Matrix(1 / scale, 0, 0, (matrix.D < 0 && matrix.A > 0 ? -1 : 1) / scale, 0, 0);
        var local = new Matrix(Math.Cos(turn), Math.Sin(turn), -Math.Sin(turn), Math.Cos(turn), 0, 0) * place * Matrix.CreateTranslation(x, y) * matrix;
        foreach (var (part, face) in parts)
        {
            var width = FontSet.Measure(face, part, size);
            Output(new TextItem
            {
                Text = part,
                Face = face,
                Size = size,
                Colour = _state.TextColour,
                Matrix = Matrix.CreateTranslation(start, drop) * local,
                Width = width,
                Stretch = stretch,
            });
            start += width * stretch;
        }

        if (font.Underline)
        {
            Output(new PathItem(PathData.Rectangle(start - natural, drop + (size * 0.1), natural, size * 0.06).Transform(local), new SolidPaint(_state.TextColour), null));
        }
    }

    private enum Shape
    {
        Polyline,
        Polygon,
        Bezier,
        PolylineTo,
        BezierTo,
    }

    private sealed record Pen(int Style, double Width, Rgba Colour, bool Cosmetic);

    private sealed record Brush(int Style, Rgba Colour, int Hatch);

    private sealed record Font(string Name, double Height, double Escapement, bool Bold, bool Italic, bool Underline, bool Strike, byte Charset = 0);

    private sealed class State
    {
        public Matrix World { get; set; } = Matrix.Identity;

        public bool Mapped { get; set; }

        public bool Isotropic { get; set; }

        public double WindowLeft { get; set; }

        public double WindowTop { get; set; }

        public double WindowX { get; set; } = 1;

        public double WindowY { get; set; } = 1;

        public double ViewLeft { get; set; }

        public double ViewTop { get; set; }

        public double ViewX { get; set; } = 1;

        public double ViewY { get; set; } = 1;

        public Pen Pen { get; set; } = new(0, 0, Rgba.Black, false);

        public Pen? LastPen { get; set; }

        public Brush Brush { get; set; } = new(0, Rgba.White, 0);

        public Font Font { get; set; } = new("Arial", -12, 0, false, false, false, false);

        public Rgba TextColour { get; set; } = Rgba.Black;

        public Rgba Background { get; set; } = Rgba.White;

        public bool Opaque { get; set; } = true;

        public bool EvenOdd { get; set; } = true;

        public bool Clockwise { get; set; }

        public int Align { get; set; }

        public PathPoint At { get; set; }

        /// <summary>In page coordinates.</summary>
        public PathData? Clip { get; set; }

        public State Clone() => (State)MemberwiseClone();
    }
}
