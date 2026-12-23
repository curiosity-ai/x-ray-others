using System.Text;
using XRay.ThreeD.Formats.Step;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// The element numbers and decoded bodies that V7 and V8 files share. Coordinates stay in the file's storage units (UOR). Ported from cadkit's
/// <c>crates/cadkit-dgn/src/native/element.rs</c> (MIT, see THIRD_PARTY_NOTICES.md).
/// </summary>
internal static class DgnType
{
    public const int Cell = 2;
    public const int Line = 3;
    public const int LineString = 4;
    public const int GroupData = 5;
    public const int Shape = 6;
    public const int TextNode = 7;
    public const int Header = 9;
    public const int Curve = 11;
    public const int ComplexChain = 12;
    public const int ComplexShape = 14;
    public const int Ellipse = 15;
    public const int Arc = 16;
    public const int Text = 17;
    public const int Surface = 18;
    public const int Solid = 19;
    public const int Poles = 21;
    public const int PointString = 22;
    public const int Cone = 23;
    public const int BSplineSurface = 24;
    public const int SurfaceBoundary = 25;
    public const int Knots = 26;
    public const int BSplineCurve = 27;
    public const int Weights = 28;
    public const int Dimension = 33;
    public const int SharedCellDefinition = 34;
    public const int SharedCellInstance = 35;
    public const int Tag = 37;
    public const int ApplicationData = 38;
    public const int TagSetV8 = 39;
    public const int TagSetV7 = 66;
    public const int RasterReference = 90;
    public const int RasterFrame = 94;
    public const int TableEntry = 95;
    public const int MatrixHeader = 101;
    public const int MatrixIntegers = 102;
    public const int MatrixDoubles = 103;
    public const int Mesh = 105;
    public const int Extended = 106;

    public static string Name(int type) => type switch
    {
        Cell => "cell",
        Line => "line",
        LineString => "line string",
        Shape => "shape",
        TextNode => "text node",
        Curve => "curve",
        ComplexChain => "complex chain",
        ComplexShape => "complex shape",
        Ellipse => "ellipse",
        Arc => "arc",
        Text => "text",
        Surface => "surface",
        Solid => "solid",
        13 or Cone => "cone",
        Poles => "B-spline poles",
        PointString => "point string",
        BSplineSurface => "B-spline surface",
        SurfaceBoundary => "B-spline surface boundary",
        Knots => "B-spline knots",
        BSplineCurve => "B-spline curve",
        Weights => "B-spline weights",
        Dimension => "dimension",
        SharedCellDefinition => "shared cell definition",
        SharedCellInstance => "shared cell",
        36 => "multiline",
        Tag => "tag",
        87 or 88 => "raster",
        RasterFrame => "raster frame",
        100 => "reference attachment",
        Mesh => "mesh",
        Extended => "extended element",
        _ => "type " + type.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>What every element states before its body.</summary>
internal struct DgnHeader
{
    public int Type;
    public uint Level;
    public ulong Id;

    /// <summary>The element opens a group (cell, chain, text node ...) or belongs to one.</summary>
    public bool IsHeader;
    public bool IsComponent;
    public bool IsDeleted;
    public bool Is3D;

    /// <summary>The element has a range, a level and symbology, so it is something to draw.</summary>
    public bool HasDisplay;
    public uint Properties;
    public uint Style;
    public uint Weight;
    public uint Color;

    /// <summary>Where the attribute linkages start (the length of the element when it has none).</summary>
    public int Attributes;
}

/// <summary>One element as stored, with its position in the file (V7), which the group extents refer to.</summary>
internal readonly record struct DgnElement(ReadOnlyMemory<byte> Bytes, int Offset)
{
    public ReadOnlySpan<byte> Span => Bytes.Span;
}

/// <summary>A row-major 3x3 matrix taking local to world directions (<c>world = M * local</c>).</summary>
internal readonly record struct DgnMatrix(double M0, double M1, double M2, double M3, double M4, double M5, double M6, double M7, double M8)
{
    public static readonly DgnMatrix Identity = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    public V3 AxisX => new(M0, M3, M6);

    public V3 AxisY => new(M1, M4, M7);

    public V3 Apply(V3 p) => new(M0 * p.X + M1 * p.Y + M2 * p.Z, M3 * p.X + M4 * p.Y + M5 * p.Z, M6 * p.X + M7 * p.Y + M8 * p.Z);

    /// <summary>A counter-clockwise rotation about +Z in radians.</summary>
    public static DgnMatrix Angle(double a)
    {
        var (s, c) = Math.SinCos(a);
        return new DgnMatrix(c, -s, 0, s, c, 0, 0, 0, 1);
    }

    /// <summary>A stored quaternion in the convention of GDAL's dgnlib: <c>(w, 0, 0, sin(-a/2))</c> turns counter-clockwise by a.</summary>
    public static DgnMatrix Quaternion(double w, double x, double y, double z)
    {
        var n = Math.Sqrt(w * w + x * x + y * y + z * z);
        if (!double.IsFinite(n) || n < 1e-12)
        {
            return Identity;
        }

        w /= n;
        x /= n;
        y /= n;
        z /= n;
        return new DgnMatrix(
            x * x - y * y - z * z + w * w, 2 * (z * w + x * y), 2 * (x * z - y * w),
            2 * (x * y - z * w), -x * x + y * y - z * z + w * w, 2 * (x * w + y * z),
            2 * (x * z + y * w), 2 * (y * z - x * w), -x * x - y * y + z * z + w * w);
    }
}

/// <summary>A decoded body; null stands for a type that is not modelled, <see cref="DgnDamaged"/> for one whose bytes do not hold it.</summary>
internal abstract record DgnBody;

internal sealed record DgnDamaged : DgnBody
{
    public static readonly DgnDamaged Instance = new();
}

/// <summary>An element that is understood and draws nothing.</summary>
internal sealed record DgnNothing : DgnBody
{
    public static readonly DgnNothing Instance = new();
}

/// <summary>Lines, line strings, shapes, curves, point strings and B-spline poles.</summary>
internal sealed record DgnPoints(V3[] Points, bool Truncated = false) : DgnBody;

/// <summary>An ellipse or arc: semi-axes along the columns of <see cref="Rotation"/>, angles in radians, a negative sweep clockwise.</summary>
internal sealed record DgnConic(double Primary, double Secondary, DgnMatrix Rotation, V3 Center, double Start, double Sweep) : DgnBody;

/// <summary>A text: <see cref="Origin"/> is its lower left corner whatever the justification is; <see cref="Length"/> is 0 when the file does not say.</summary>
internal sealed record DgnTextBody(string Text, uint Font, int Justification, double Width, double Height, DgnMatrix Rotation, V3 Origin, double Length) : DgnBody;

/// <summary>A group: cell, text node, chain, complex shape, surface, solid.</summary>
internal sealed record DgnGroup(string? Name = null) : DgnBody;

/// <summary>A shared cell definition (matrix unused) or an instance of one.</summary>
internal sealed record DgnSharedCell(string? Name, DgnMatrix Matrix, V3 Origin) : DgnBody;

internal sealed record DgnSpline(int Order, bool Rational, bool Closed, int Knots) : DgnBody;

internal sealed record DgnScalars(double[] Values) : DgnBody;

/// <summary>A tag: a value with a name given by definition <see cref="Index"/> of a tag set. Width 0 means the file gives no size to draw it at.</summary>
internal sealed record DgnTag(ulong Set, int Index, string? Value, bool IsText, uint Font, int Justification, double Width, double Height, DgnMatrix Rotation, V3 Origin) : DgnBody;

internal sealed record DgnTagSet(string? Name, Dictionary<int, string> Names)
{
    private const int MaxDefinitions = 4096;

    /// <summary>
    /// The definitions V7 (type 66) and V8 (type 39) store alike: name, number, prompt, value type, five bytes, default value (GDAL dgnlib,
    /// <c>DGNParseTagSet</c>).
    /// </summary>
    public static Dictionary<int, string> ReadNames(ReadOnlySpan<byte> b, Encoding encoding, int limit = MaxDefinitions)
    {
        var names = new Dictionary<int, string>();
        var at = 0;
        for (var i = 0; i < Math.Min(limit, MaxDefinitions) && at < b.Length; i++)
        {
            if (!DgnText.TryTerminated(b, ref at, encoding, out var name) || !DgnBinary.Fits(b, at, 2))
            {
                break;
            }

            var id = DgnBinary.U16(b, at);
            at += 2;
            if (!DgnText.TryTerminated(b, ref at, encoding, out _) || !DgnBinary.Fits(b, at, 7))
            {
                break;
            }

            var type = DgnBinary.U16(b, at);
            at += 7;
            if (type == 1)
            {
                if (!DgnText.TryTerminated(b, ref at, encoding, out _))
                {
                    break;
                }
            }
            else
            {
                at += type == 4 ? 8 : 4;
                if (at > b.Length)
                {
                    break;
                }
            }

            if (name.Length == 0 && id == 0)
            {
                break;
            }

            names.TryAdd(id, name);
        }

        return names;
    }
}
