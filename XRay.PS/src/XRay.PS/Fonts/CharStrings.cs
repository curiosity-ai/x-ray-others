using XRay.PS.Internal;

namespace XRay.PS.Fonts;

/// <summary>A glyph as a font program draws it: its contours in glyph units (quadratic, as in a
/// TrueType font), its left side bearing point and its advance.</summary>
internal sealed record GlyphShape(List<List<GlyphPoint>> Contours, double AdvanceX, double AdvanceY = 0.0, double BearingX = 0.0)
{
    public static readonly GlyphShape Empty = new([], 0.0);
}

/// <summary>What a charstring needs beside its own bytes.</summary>
/// <param name="Subroutine">A numbered subroutine, decrypted; null when the font has none.</param>
/// <param name="GlobalSubroutine">A numbered global subroutine of a CFF font.</param>
/// <param name="StandardGlyph">The decrypted charstring of a character of StandardEncoding, for
/// accented characters composed of two others.</param>
/// <param name="DefaultWidth">The advance of a Type 2 charstring that states none.</param>
/// <param name="NominalWidth">What a Type 2 charstring's stated width is relative to.</param>
internal sealed record CharStringContext(
    Func<int, ReadOnlyMemory<byte>?> Subroutine,
    Func<int, ReadOnlyMemory<byte>?>? GlobalSubroutine = null,
    Func<int, ReadOnlyMemory<byte>?>? StandardGlyph = null,
    double DefaultWidth = 0.0,
    double NominalWidth = 0.0);

/// <summary>Runs Type 1 charstrings (Adobe Type 1 Font Format, chapter 6 and 8) and Type 2
/// charstrings (Adobe Technical Note 5177).</summary>
/// <remarks>A charstring is untrusted: operators, points and subroutine depth are bounded, and a
/// malformed one yields what it drew up to the fault.</remarks>
internal sealed class CharStrings
{
    private const int MaxDepth = 24;
    private const int MaxOperators = 200_000;
    private const int MaxPoints = 60_000;
    private const int StackSize = 513;

    private readonly CharStringContext _context;
    private readonly double _tolerance;
    private readonly List<List<GlyphPoint>> _contours = [];
    private List<GlyphPoint>? _contour;
    private readonly double[] _stack = new double[StackSize];
    private int _count;
    private readonly Stack<double> _postscript = new();
    private double _x, _y, _wx, _wy, _sbx;
    private bool _done;
    private int _operators, _points;
    // Type 1 flex: rmovetos collect points instead of starting a contour.
    private List<(double X, double Y)>? _flex;
    private (double X, double Y) _flexOrigin;
    // Type 2: the width is the odd operand of the first operator that clears the stack.
    private bool _widthSeen;
    private int _stems;

    private CharStrings(CharStringContext context, double unitsPerEm)
    {
        _context = context;
        _tolerance = unitsPerEm * 0.0004;
    }

    /// <summary>Draws a decrypted charstring.</summary>
    public static GlyphShape Draw(ReadOnlySpan<byte> code, bool type2, CharStringContext context, double unitsPerEm)
    {
        var run = new CharStrings(context, unitsPerEm) { _wx = type2 ? context.DefaultWidth : 0.0 };
        try
        {
            if (type2)
                run.RunType2(code, 0);
            else
                run.RunType1(code, 0);
        }
        catch (MalformedCharString)
        {
            // What was drawn stands.
        }
        run.Close();
        return new GlyphShape(run._contours, run._wx, run._wy, run._sbx);
    }

    private sealed class MalformedCharString : Exception;

    private void Push(double value)
    {
        if (_count >= StackSize)
            throw new MalformedCharString();
        _stack[_count++] = value;
    }

    private double Pop() => _count > 0 ? _stack[--_count] : throw new MalformedCharString();

    private double Arg(int index) => index < _count ? _stack[index] : throw new MalformedCharString();

    private void Tick()
    {
        Guard.Every(ref _operators, 0x3FF);
        if (_operators > MaxOperators)
            throw new MalformedCharString();
    }

    // --- drawing ---

    private void Close()
    {
        if (_contour is { Count: > 1 })
        {
            // A last point on the first one would be a zero-length segment.
            if (_contour[^1].OnCurve && _contour[^1].X == _contour[0].X && _contour[^1].Y == _contour[0].Y)
                _contour.RemoveAt(_contour.Count - 1);
            if (_contour.Count > 1)
                _contours.Add(_contour);
        }
        _contour = null;
    }

    private void MoveBy(double dx, double dy)
    {
        _x += dx;
        _y += dy;
        if (_flex is not null)
        {
            _flex.Add((_x, _y));
            if (_flex.Count > 64)
                throw new MalformedCharString();
            return;
        }
        Close();
    }

    private void Add(double x, double y, bool onCurve)
    {
        if (++_points > MaxPoints)
            throw new MalformedCharString();
        _contour ??= [new GlyphPoint(_x, _y, true)];
        _contour.Add(new GlyphPoint(x, y, onCurve));
    }

    private void LineBy(double dx, double dy)
    {
        double x = _x + dx, y = _y + dy;
        Add(x, y, true);
        _x = x;
        _y = y;
    }

    private void CurveBy(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
    {
        double x1 = _x + dx1, y1 = _y + dy1, x2 = x1 + dx2, y2 = y1 + dy2;
        CurveTo(x1, y1, x2, y2, x2 + dx3, y2 + dy3);
    }

    // A cubic as the fewest quadratics within the tolerance: the distance between a cubic and its
    // midpoint quadratic is sqrt(3)/36 of its third difference, and falls with the cube of the
    // number of equal parts.
    private void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        double x0 = _x, y0 = _y;
        double ddx = x3 - 3 * x2 + 3 * x1 - x0, ddy = y3 - 3 * y2 + 3 * y1 - y0;
        double error = Math.Sqrt(ddx * ddx + ddy * ddy) * Math.Sqrt(3) / 36.0;
        int parts = error <= _tolerance ? 1 : (int)Math.Clamp(Math.Ceiling(Math.Cbrt(error / _tolerance)), 1, 12);
        (double X, double Y) At(double t)
        {
            double u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            return (a * x0 + b * x1 + c * x2 + d * x3, a * y0 + b * y1 + c * y2 + d * y3);
        }
        (double X, double Y) Slope(double t)
        {
            double u = 1 - t, a = 3 * u * u, b = 6 * u * t, c = 3 * t * t;
            return (a * (x1 - x0) + b * (x2 - x1) + c * (x3 - x2), a * (y1 - y0) + b * (y2 - y1) + c * (y3 - y2));
        }
        double h = 1.0 / parts;
        var from = (X: x0, Y: y0);
        for (int i = 0; i < parts; i++)
        {
            double t0 = i * h, t1 = i == parts - 1 ? 1.0 : (i + 1) * h;
            var to = i == parts - 1 ? (X: x3, Y: y3) : At(t1);
            var s0 = Slope(t0);
            var s1 = Slope(t1);
            // (3(p1+p2) - p0 - p3) / 4 of this part's own cubic.
            double qx = (3 * (from.X + s0.X * h / 3 + to.X - s1.X * h / 3) - from.X - to.X) / 4;
            double qy = (3 * (from.Y + s0.Y * h / 3 + to.Y - s1.Y * h / 3) - from.Y - to.Y) / 4;
            Add(qx, qy, false);
            Add(to.X, to.Y, true);
            from = to;
        }
        _x = x3;
        _y = y3;
    }

    // --- Type 1 ---

    private void RunType1(ReadOnlySpan<byte> code, int depth)
    {
        if (depth > MaxDepth)
            throw new MalformedCharString();
        int i = 0;
        while (i < code.Length && !_done)
        {
            Tick();
            int b = code[i++];
            if (b >= 32)
            {
                Push(ReadNumber(code, b, ref i, type2: false));
                continue;
            }
            switch (b)
            {
                case 4: MoveBy(0, Arg(0)); _count = 0; break;
                case 5: LineBy(Arg(0), Arg(1)); _count = 0; break;
                case 6: LineBy(Arg(0), 0); _count = 0; break;
                case 7: LineBy(0, Arg(0)); _count = 0; break;
                case 8: CurveBy(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5)); _count = 0; break;
                case 9: Close(); _count = 0; break;
                case 10:
                    if (_context.Subroutine(Index(Pop())) is { } subroutine)
                        RunType1(subroutine.Span, depth + 1);
                    break;
                case 11: return;
                case 13:
                    _sbx = Arg(0);
                    _wx = Arg(1);
                    _x = _sbx;
                    _y = 0;
                    _count = 0;
                    break;
                case 14: _done = true; break;
                case 21: MoveBy(Arg(0), Arg(1)); _count = 0; break;
                case 22: MoveBy(Arg(0), 0); _count = 0; break;
                case 30: CurveBy(0, Arg(0), Arg(1), Arg(2), Arg(3), 0); _count = 0; break;
                case 31: CurveBy(Arg(0), 0, Arg(1), Arg(2), 0, Arg(3)); _count = 0; break;
                case 12:
                    if (i >= code.Length)
                        return;
                    EscapeType1(code[i++], depth);
                    break;
                default: _count = 0; break; // hints
            }
        }
    }

    private void EscapeType1(int op, int depth)
    {
        switch (op)
        {
            case 6:
                double asb = Arg(0), adx = Arg(1), ady = Arg(2);
                int bchar = Index(Arg(3)), achar = Index(Arg(4));
                _count = 0;
                // The accent's origin is put at (adx, ady) from the composite's left side bearing
                // point, less the accent's own bearing asb.
                Accent(bchar, achar, _sbx + adx - asb, ady, depth, type2: false);
                break;
            case 7:
                _sbx = Arg(0);
                _x = _sbx;
                _y = Arg(1);
                _wx = Arg(2);
                _wy = Arg(3);
                _count = 0;
                break;
            case 12:
                double divisor = Pop();
                Push(divisor == 0 ? 0 : Pop() / divisor);
                break;
            case 16:
                int number = Index(Pop());
                int arguments = Math.Clamp(Index(Pop()), 0, _count);
                OtherSubroutine(number, arguments);
                break;
            case 17: Push(_postscript.Count > 0 ? _postscript.Pop() : 0.0); break;
            case 33:
                _x = Arg(0);
                _y = Arg(1);
                _count = 0;
                break;
            default: _count = 0; break; // dotsection, vstem3, hstem3
        }
    }

    // Adobe Type 1 Font Format 8.3 and 8.1: 1, 2 and 0 are flex, 3 is hint replacement.
    private void OtherSubroutine(int number, int arguments)
    {
        switch (number)
        {
            case 1:
                _flex = [];
                _flexOrigin = (_x, _y);
                _count -= arguments;
                return;
            case 2 when _flex is not null:
                _count -= arguments;
                return;
            case 0 when _flex is not null && arguments >= 3:
                double endY = Pop(), endX = Pop();
                _count = Math.Max(0, _count - (arguments - 2));
                var points = _flex;
                _flex = null;
                if (points.Count >= 7)
                {
                    (_x, _y) = _flexOrigin;
                    CurveTo(points[1].X, points[1].Y, points[2].X, points[2].Y, points[3].X, points[3].Y);
                    CurveTo(points[4].X, points[4].Y, points[5].X, points[5].Y, points[6].X, points[6].Y);
                }
                _postscript.Clear();
                _postscript.Push(endY);
                _postscript.Push(endX);
                return;
        }
        if (_postscript.Count > StackSize)
            throw new MalformedCharString();
        for (int i = 0; i < arguments; i++)
            _postscript.Push(Pop());
    }

    // seac, and the endchar of a Type 2 charstring with four more operands.
    private void Accent(int baseCode, int accentCode, double dx, double dy, int depth, bool type2)
    {
        _done = true;
        if (_context.StandardGlyph is null || depth > 2)
            return;
        var (wx, wy, sbx) = (_wx, _wy, _sbx);
        foreach (var (glyphCode, offsetX, offsetY) in ((int, double, double)[])[(baseCode, 0, 0), (accentCode, dx, dy)])
        {
            if (_context.StandardGlyph(glyphCode) is not { } part)
                continue;
            Close();
            int first = _contours.Count;
            (_x, _y, _count, _done, _stems, _widthSeen) = (0, 0, 0, false, 0, false);
            if (type2)
                RunType2(part.Span, depth + 3);
            else
                RunType1(part.Span, depth + 3);
            Close();
            double shiftX = offsetX, shiftY = offsetY;
            if (shiftX != 0 || shiftY != 0)
            {
                for (int c = first; c < _contours.Count; c++)
                    _contours[c] = _contours[c].ConvertAll(p => new GlyphPoint(p.X + shiftX, p.Y + shiftY, p.OnCurve));
            }
        }
        (_wx, _wy, _sbx, _done) = (wx, wy, sbx, true);
    }

    // --- Type 2 ---

    private void RunType2(ReadOnlySpan<byte> code, int depth)
    {
        if (depth > MaxDepth)
            throw new MalformedCharString();
        int i = 0;
        while (i < code.Length && !_done)
        {
            Tick();
            int b = code[i++];
            if (b >= 32 || b == 28)
            {
                Push(ReadNumber(code, b, ref i, type2: true));
                continue;
            }
            switch (b)
            {
                case 1 or 3 or 18 or 23:
                    TakeWidth(_count % 2 == 1);
                    _stems += _count / 2;
                    _count = 0;
                    break;
                case 19 or 20:
                    TakeWidth(_count % 2 == 1);
                    _stems += _count / 2;
                    _count = 0;
                    i += (_stems + 7) / 8;
                    break;
                case 4: TakeWidth(_count > 1); MoveBy(0, Arg(0)); _count = 0; break;
                case 21: TakeWidth(_count > 2); MoveBy(Arg(0), Arg(1)); _count = 0; break;
                case 22: TakeWidth(_count > 1); MoveBy(Arg(0), 0); _count = 0; break;
                case 5:
                    for (int k = 0; k + 1 < _count; k += 2)
                        LineBy(_stack[k], _stack[k + 1]);
                    _count = 0;
                    break;
                case 6 or 7:
                    bool horizontal = b == 6;
                    for (int k = 0; k < _count; k++, horizontal = !horizontal)
                        LineBy(horizontal ? _stack[k] : 0, horizontal ? 0 : _stack[k]);
                    _count = 0;
                    break;
                case 8: Curves(0, _count); _count = 0; break;
                case 24:
                    int curves = (_count - 2) / 6 * 6;
                    Curves(0, curves);
                    LineBy(Arg(curves), Arg(curves + 1));
                    _count = 0;
                    break;
                case 25:
                    int lines = Math.Max(0, (_count - 6) / 2 * 2);
                    for (int k = 0; k < lines; k += 2)
                        LineBy(_stack[k], _stack[k + 1]);
                    Curves(lines, _count);
                    _count = 0;
                    break;
                case 26:
                {
                    int k = _count % 4 != 0 ? 1 : 0;
                    double dx = k == 1 ? _stack[0] : 0;
                    for (; k + 3 < _count; k += 4, dx = 0)
                        CurveBy(dx, _stack[k], _stack[k + 1], _stack[k + 2], 0, _stack[k + 3]);
                    _count = 0;
                    break;
                }
                case 27:
                {
                    int k = _count % 4 != 0 ? 1 : 0;
                    double dy = k == 1 ? _stack[0] : 0;
                    for (; k + 3 < _count; k += 4, dy = 0)
                        CurveBy(_stack[k], dy, _stack[k + 1], _stack[k + 2], _stack[k + 3], 0);
                    _count = 0;
                    break;
                }
                case 30 or 31:
                {
                    bool startsHorizontal = b == 31;
                    for (int k = 0; k + 3 < _count; k += 4, startsHorizontal = !startsHorizontal)
                    {
                        double last = _count - k == 5 ? _stack[k + 4] : 0;
                        if (startsHorizontal)
                            CurveBy(_stack[k], 0, _stack[k + 1], _stack[k + 2], last, _stack[k + 3]);
                        else
                            CurveBy(0, _stack[k], _stack[k + 1], _stack[k + 2], _stack[k + 3], last);
                    }
                    _count = 0;
                    break;
                }
                case 10:
                    if (_context.Subroutine(Index(Pop())) is { } local)
                        RunType2(local.Span, depth + 1);
                    break;
                case 29:
                    if (_context.GlobalSubroutine?.Invoke(Index(Pop())) is { } global)
                        RunType2(global.Span, depth + 1);
                    break;
                case 11: return;
                case 14:
                    TakeWidth(_count is 1 or 5);
                    if (_count >= 4)
                    {
                        int at = _count - 4;
                        Accent(Index(_stack[at + 2]), Index(_stack[at + 3]), _stack[at], _stack[at + 1], depth, type2: true);
                    }
                    _done = true;
                    break;
                case 12:
                    if (i >= code.Length)
                        return;
                    EscapeType2(code[i++]);
                    break;
                default: _count = 0; break;
            }
        }
    }

    private void Curves(int from, int to)
    {
        for (int k = from; k + 5 < to; k += 6)
            CurveBy(_stack[k], _stack[k + 1], _stack[k + 2], _stack[k + 3], _stack[k + 4], _stack[k + 5]);
    }

    private void TakeWidth(bool present)
    {
        if (!_widthSeen && present && _count > 0)
        {
            _wx = _context.NominalWidth + _stack[0];
            Array.Copy(_stack, 1, _stack, 0, _count - 1);
            _count--;
        }
        _widthSeen = true;
    }

    private void EscapeType2(int op)
    {
        switch (op)
        {
            case 9: Push(Math.Abs(Pop())); return;
            case 10: Push(Pop() + Pop()); return;
            case 11: { double b = Pop(); Push(Pop() - b); return; }
            case 12: { double b = Pop(); double a = Pop(); Push(b == 0 ? 0 : a / b); return; }
            case 14: Push(-Pop()); return;
            case 18: Pop(); return;
            case 24: Push(Pop() * Pop()); return;
            case 26: Push(Math.Sqrt(Math.Max(0, Pop()))); return;
            case 27: { double a = Pop(); Push(a); Push(a); return; }
            case 28: { double b = Pop(); double a = Pop(); Push(b); Push(a); return; }
            case 34: // hflex
                CurveBy(Arg(0), 0, Arg(1), Arg(2), Arg(3), 0);
                CurveBy(Arg(4), 0, Arg(5), -Arg(2), Arg(6), 0);
                break;
            case 35: // flex
                CurveBy(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                CurveBy(Arg(6), Arg(7), Arg(8), Arg(9), Arg(10), Arg(11));
                break;
            case 36: // hflex1
                CurveBy(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), 0);
                CurveBy(Arg(5), 0, Arg(6), Arg(7), Arg(8), -(Arg(1) + Arg(3) + Arg(7)));
                break;
            case 37: // flex1
                double dx = Arg(0) + Arg(2) + Arg(4) + Arg(6) + Arg(8), dy = Arg(1) + Arg(3) + Arg(5) + Arg(7) + Arg(9);
                bool wide = Math.Abs(dx) > Math.Abs(dy);
                CurveBy(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                CurveBy(Arg(6), Arg(7), Arg(8), Arg(9), wide ? Arg(10) : -dx, wide ? -dy : Arg(10));
                break;
        }
        _count = 0;
    }

    // --- shared ---

    private static int Index(double value) => value is >= -100_000 and <= 100_000 ? (int)value : -1;

    private static double ReadNumber(ReadOnlySpan<byte> code, int b, ref int i, bool type2)
    {
        int Next(ReadOnlySpan<byte> c, ref int at) => at < c.Length ? c[at++] : throw new MalformedCharString();
        if (b == 28)
            return (short)(Next(code, ref i) << 8 | Next(code, ref i));
        if (b <= 246)
            return b - 139;
        if (b <= 250)
            return (b - 247) * 256 + Next(code, ref i) + 108;
        if (b <= 254)
            return -(b - 251) * 256 - Next(code, ref i) - 108;
        int value = Next(code, ref i) << 24 | Next(code, ref i) << 16 | Next(code, ref i) << 8 | Next(code, ref i);
        return type2 ? value / 65536.0 : value;
    }
}
