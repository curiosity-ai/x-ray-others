using System.Buffers.Binary;
using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>A cone or cylinder between two circles in the plane of <see cref="Rotation"/>'s X and Y axes.</summary>
internal sealed record DgnCone(DgnMatrix Rotation, V3 First, double FirstRadius, V3 Second, double SecondRadius) : DgnBody
{
    public const int Segments = 48;

    /// <summary>
    /// The V8 body (type 23): a flag word at 0x68, then the quaternion, centre and radius of one end and of the other, the order GDAL's dgnlib gives
    /// for V7. The circles fill the stored range of 6,729 of 6,731 cones in 20 files.
    /// </summary>
    public static DgnBody ParseV8(ReadOnlySpan<byte> b)
    {
        Span<double> v = stackalloc double[12];
        for (var i = 0; i < v.Length; i++)
        {
            if (!DgnBinary.F64(b, 0x70 + 8 * i, out v[i]))
            {
                return DgnDamaged.Instance;
            }
        }

        return new DgnCone(DgnMatrix.Quaternion(v[0], v[1], v[2], v[3]), new V3(v[4], v[5], v[6]), v[7], new V3(v[8], v[9], v[10]), v[11]);
    }

    /// <summary>Both circles, point by point on the same directions; an apex comes out as one repeated point.</summary>
    public (List<V3> First, List<V3> Second) Circles()
    {
        var first = new List<V3>(Segments + 1);
        var second = new List<V3>(Segments + 1);
        for (var i = 0; i <= Segments; i++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * (i % Segments) / Segments);
            var direction = Rotation.AxisX * cos + Rotation.AxisY * sin;
            first.Add(First + direction * FirstRadius);
            second.Add(Second + direction * SecondRadius);
        }

        return (first, second);
    }
}

/// <summary>
/// A V8 mesh (type 105): matrices of numbers in the elements below it. A header (101) says what the matrix is for and how long its rows are, one of
/// whole numbers (102) or doubles (103) holds the values. The loops of vertex numbers have the tag 1 and the vertices the tag 2; the tags 3 to 8 are
/// normals, texture coordinates and colours, which are not read. Not in cadkit: worked out from the files of three sources, whose meshes have their
/// vertices inside the stored range.
/// </summary>
internal sealed class DgnMesh(ReadOnlySpan<byte> header)
{
    private const int LoopTag = 1;
    private const int PointTag = 2;
    private const int ValuesAt = 0x78;

    public List<V3> Points { get; } = [];

    /// <summary>The faces: vertex numbers from 0, with whether the edge that starts there is to be seen.</summary>
    public List<(int Point, bool Visible)[]> Faces { get; } = [];

    private readonly List<int> _loops = [];

    /// <summary>1: faces with loops of vertex numbers; 3 and 4: triangles and four-cornered faces, corner after corner.</summary>
    private readonly uint _style = DgnBinary.Fits(header, 0x6C, 4) ? DgnBinary.U32(header, 0x6C) : 0;
    private int _tag;
    private int _row;

    /// <summary>Takes the next element below the mesh header.</summary>
    public void Add(int type, ReadOnlySpan<byte> b, CancellationToken token)
    {
        if (type == DgnType.MatrixHeader)
        {
            _tag = DgnBinary.Fits(b, 0x74, 4) ? (int)DgnBinary.U32(b, 0x74) : 0;
            if (_tag == LoopTag)
            {
                _row = (int)Math.Min(DgnBinary.U32(b, 0x70), 1 << 16);
            }

            return;
        }

        var size = type == DgnType.MatrixDoubles ? 8 : 4;
        if (!DgnBinary.Fits(b, 0x6C, 4) || b.Length < ValuesAt)
        {
            return;
        }

        var count = (int)Math.Min(DgnBinary.U32(b, 0x6C), (b.Length - ValuesAt) / size);
        if (_tag == LoopTag && type == DgnType.MatrixIntegers)
        {
            for (var i = 0; i < count; i++)
            {
                Cancel.Every(token, i, 0xFFFF);
                _loops.Add(BinaryPrimitives.ReadInt32LittleEndian(b[(ValuesAt + 4 * i)..]));
            }
        }
        else if (_tag == PointTag && type == DgnType.MatrixDoubles)
        {
            for (var i = 0; i + 2 < count; i += 3)
            {
                Cancel.Every(token, i / 3, 0xFFFF);
                var ok = DgnBinary.F64(b, ValuesAt + 8 * i, out var x) & DgnBinary.F64(b, ValuesAt + 8 * i + 8, out var y) & DgnBinary.F64(b, ValuesAt + 8 * i + 16, out var z);
                Points.Add(ok ? new V3(x, y, z) : V3.Zero);
            }
        }
    }

    /// <summary>Makes the faces out of the loops. A loop ends at a 0 or, when the matrix has rows of more than one number, at the end of its row.</summary>
    public bool Finish(CancellationToken token)
    {
        var face = new List<(int, bool)>();
        void Close()
        {
            if (face.Count > 2)
            {
                Faces.Add([.. face]);
            }

            face.Clear();
        }

        for (var i = 0; i < _loops.Count; i++)
        {
            Cancel.Every(token, i, 0xFFFF);
            if (_row > 1 && i % _row == 0)
            {
                Close();
            }

            // Vertices count from 1; a negative number hides the edge that starts at the vertex.
            var value = _loops[i];
            if (value == 0)
            {
                Close();
            }
            else if (value != int.MinValue && Math.Abs(value) <= Points.Count)
            {
                face.Add((Math.Abs(value) - 1, value > 0));
            }
        }

        Close();
        if (_loops.Count == 0 && _style is 3 or 4 && Points.Count > 0)
        {
            var corners = (int)_style;
            for (var i = 0; i + corners <= Points.Count; i += corners)
            {
                Cancel.Every(token, i / corners, 0xFFFF);
                var one = new (int, bool)[corners];
                for (var k = 0; k < corners; k++)
                {
                    one[k] = (i + k, true);
                }

                Faces.Add(one);
            }
        }

        return Faces.Count > 0;
    }
}
