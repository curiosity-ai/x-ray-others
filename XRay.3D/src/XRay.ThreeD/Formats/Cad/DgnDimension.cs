using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;
using static XRay.ThreeD.Formats.Cad.DgnBinary;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>A point of a dimension. <see cref="Offset"/> is where the line is (first point) or where the text is; <see cref="AutoText"/>: the text goes to its usual place.</summary>
internal readonly record struct DgnDimensionPoint(V3 Position, double Offset, double TextOffset, string? Text, bool AutoText, bool NoWitness, bool Unresolved);

/// <summary>
/// A dimension element (type 33). cadkit and dgnlib do not decode it, so this layout was worked out for this package from the dimensions of some
/// fifty files and checked against the range every element states. V7 and V8 store the same fields, V7 as 32-bit integers.
/// </summary>
internal sealed record DgnDimension(int Kind, DgnDimensionPoint[] Points, DgnMatrix Axes) : DgnBody
{
    public const int SizeArrow = 1, SizeStroke = 2, LocateSingle = 3, LocateStacked = 4, CustomLinear = 15, Center = 19, Note = 53;

    /// <summary>What the measured length is multiplied with before it is written.</summary>
    public double Scale = 1;
    public double TextWidth, TextHeight;
    public double WitnessOffset, WitnessExtension, TextLift, TextMargin, MinLeader, TerminatorWidth, TerminatorHeight, CenterSize;
    public bool TextHorizontal, TextInline, TerminatorsInside, LeftWitness, RightWitness;

    /// <summary>What marks the ends: 0 nothing, 1 an arrow, 2 an oblique stroke, 3 a circle. First counts for the first point only.</summary>
    public int First, Left, Right;

    /// <summary>The unit the values are written in, in metres; 0 when the dimension names none.</summary>
    public double UnitMeters;

    /// <summary>The range the element states, in storage units; the pitch of stacked dimensions follows from it.</summary>
    public (V3 Low, V3 High)? Range;

    public static DgnBody ParseV8(ReadOnlySpan<byte> b, bool is3D, Encoding encoding)
    {
        const int PointsAt = 0x130, Stride = 0x30;
        var count = U8(b, 0x87);
        if (count == 0 || !Fits(b, PointsAt, count * Stride))
        {
            return DgnDamaged.Instance;
        }

        Span<double> v = stackalloc double[16];
        for (var i = 0; i < 9; i++)
        {
            F64(b, 0xC0 + 8 * i, out v[i]);
        }

        for (var i = 0; i < 4; i++)
        {
            F64(b, 0x110 + 8 * i, out v[9 + i]);
        }

        F64(b, 0x78, out v[13]);
        F64(b, 0x98, out v[14]);
        F64(b, 0xA0, out v[15]);
        var strings = Blocks(b, PointsAt + count * Stride, out var unit);
        var points = new DgnDimensionPoint[count];
        for (var i = 0; i < count; i++)
        {
            var at = PointsAt + i * Stride;
            if (!(Point(b, at, true, out var p) & F64(b, at + 0x18, out var offset) & F64(b, at + 0x20, out var textOffset)))
            {
                return DgnDamaged.Instance;
            }

            points[i] = MakePoint(is3D ? p : p with { Z = 0 }, offset, textOffset, StringAt(b, strings, U16(b, at + 0x28), encoding), U16(b, at + 0x2A), false);
        }

        var result = Create(U8(b, 0x85), points, is3D, v, U32(b, 0x108), U32(b, 0x10C));
        result.UnitMeters = unit;
        V3 low = new(I64(b, 0x38), I64(b, 0x40), I64(b, 0x48)), size = new(I64(b, 0x50), I64(b, 0x58), I64(b, 0x60));
        result.Range = (low, low + size);
        return result;

        static double I64(ReadOnlySpan<byte> b, int at) => unchecked((long)U64(b, at));
    }

    /// <summary>Reads an element without its linkages; the scale is the VAX number at byte 36.</summary>
    public static DgnBody ParseV7(ReadOnlySpan<byte> b, bool is3D, double scale, Encoding encoding)
    {
        const int PointsAt = 136, Stride = 20;
        var count = U8(b, 49);
        if (count == 0 || !Fits(b, PointsAt, count * Stride))
        {
            return DgnDamaged.Instance;
        }

        Span<double> v = stackalloc double[16];
        for (var i = 0; i < 9; i++)
        {
            v[i] = I32(b, 72 + 4 * i);
        }

        for (var i = 0; i < 4; i++)
        {
            v[9 + i] = I32(b, 120 + 4 * i) / (double)int.MaxValue;
        }

        v[13] = scale;
        v[14] = I32(b, 56);
        v[15] = I32(b, 60);
        var strings = Blocks(b, PointsAt + count * Stride, out var unit);
        var points = new DgnDimensionPoint[count];
        for (var i = 0; i < count; i++)
        {
            var at = PointsAt + i * Stride;
            int x = I32(b, at), y = I32(b, at + 4), z = I32(b, at + 8);

            // In a plane drawing the third number says that the point is a vertex of another element: its number and the vertex come instead of x and y.
            var tied = !is3D && z != 0;
            points[i] = MakePoint(new V3(x, y, z), I32(b, at + 12), 0, StringAt(b, strings, U16(b, at + 16), encoding), U16(b, at + 18), tied);
        }

        var result = Create(U8(b, 47), points, is3D, v, U32(b, 108), U32(b, 112));
        result.UnitMeters = unit;
        result.Range = (Corner(b, 4, is3D), Corner(b, 16, is3D));
        return result;

        static V3 Corner(ReadOnlySpan<byte> b, int at, bool is3D) => new(V7U32(b, at) - 2147483648.0, V7U32(b, at + 4) - 2147483648.0, is3D ? V7U32(b, at + 8) - 2147483648.0 : 0);

        static int I32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b[at..]);
    }

    private static DgnDimensionPoint MakePoint(V3 p, double offset, double textOffset, string? text, int flags, bool tied) =>
        new(p, offset, textOffset, text, (flags & 0x80) != 0, (flags & 0x10) != 0, tied);

    private static DgnDimension Create(int kind, DgnDimensionPoint[] points, bool is3D, ReadOnlySpan<double> v, uint flags, uint ends)
    {
        // What is kept is local to world: a plane drawing stores that matrix (it may mirror), one in space the quaternion of its transpose.
        DgnMatrix axes;
        if (is3D)
        {
            double w = v[9], x = v[10], y = v[11], z = v[12], n = w * w + x * x + y * y + z * z;
            axes = n is > 1e-12 and < 1e12 ? DgnMatrix.Quaternion(w, x, y, z) : DgnMatrix.Identity;
        }
        else
        {
            // The entries are looked at too: a huge one beside a tiny one can still make a determinant of 1.
            var most = Math.Max(Math.Max(Math.Abs(v[9]), Math.Abs(v[10])), Math.Max(Math.Abs(v[11]), Math.Abs(v[12])));
            axes = most < 2 && Math.Abs(v[9] * v[12] - v[10] * v[11]) is > 0.5 and < 2 ? new DgnMatrix(v[9], v[10], 0, v[11], v[12], 0, 0, 0, 1) : DgnMatrix.Identity;
        }

        static double Size(double value) => double.IsFinite(value) && Math.Abs(value) < 1e15 ? value : 0;
        return new DgnDimension(kind, points, axes)
        {
            WitnessOffset = Size(v[0]),
            WitnessExtension = Size(v[1]),
            TextLift = Size(v[2]),
            TextMargin = Size(v[3]),
            MinLeader = Math.Max(0, Size(v[4])),
            TerminatorWidth = Math.Max(0, Size(v[5])),
            TerminatorHeight = Math.Max(0, Size(v[6])),
            CenterSize = Size(v[8]),
            Scale = Size(v[13]) is not 0 and var s ? s : 1,
            TextWidth = Math.Max(0, Size(v[14])),
            TextHeight = Math.Max(0, Size(v[15])),
            TextHorizontal = (flags & 0x400) != 0,
            TextInline = (flags & 0x200) != 0,
            TerminatorsInside = (flags & 0x400000) != 0,
            First = (int)(ends & 7),
            Left = (int)(ends >> 3 & 7),
            Right = (int)(ends >> 6 & 7),
            LeftWitness = (ends & 0x400000) != 0,
            RightWitness = (ends & 0x800000) != 0,
        };
    }

    /// <summary>Steps over the optional blocks behind the points (their size in words, their type) to the strings; block 9 names the unit.</summary>
    private static int Blocks(ReadOnlySpan<byte> b, int at, out double unitMeters)
    {
        unitMeters = 0;
        while (Fits(b, at, 2) && b[at] is > 1 and < 0xFF && b[at + 1] is > 0 and < 0x20 && Fits(b, at, 2 * b[at]))
        {
            if (b[at + 1] == 9 && b[at] >= 20 && F64(b, at + 24, out var numerator) & F64(b, at + 32, out var denominator) && numerator > 0 && denominator > 0
                && denominator / numerator is > 1e-12 and < 1e12 and var meters)
            {
                unitMeters = meters;
            }

            at += 2 * b[at];
        }

        return at;
    }

    private static string? StringAt(ReadOnlySpan<byte> b, int strings, int offset, Encoding encoding)
    {
        if (offset == 0xFFFF || strings + offset >= b.Length)
        {
            return null;
        }

        var text = b[(strings + offset)..];
        if (text.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 1, 0]))
        {
            text = text[4..];
        }

        var end = text.IndexOf((byte)0);
        return end <= 0 ? null : DgnText.Decode(text[..end], encoding);
    }
}
