using System.Text;
using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;
using static XRay.ThreeD.Formats.Cad.DgnBinary;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// DGN V7 (ISFF): a flat run of records up to <c>FF FF</c>. Ported from cadkit's <c>crates/cadkit-dgn/src/native/v7.rs</c> and
/// <c>map/v7.rs</c> (MIT); the layouts are GDAL dgnlib's (MIT/X), the group extents and the 2D shared cell offsets ezdgn's (MIT).
/// See THIRD_PARTY_NOTICES.md.
/// </summary>
internal sealed class DgnV7
{
    private const double AngleUnit = Math.PI / 180 / 360_000;
    private const double TextUnit = 6.0 / 1000;
    private const double MatrixUnit = 10_000.0 / 2147483648.0;
    private const int HeaderLength = 1536;

    /// <summary>The drawn records in file order, and for each header the end of its group as a file offset (0: not a header).</summary>
    public readonly List<DgnElement> Elements = [];
    public readonly List<long> Ends = [];
    public readonly Dictionary<ulong, DgnTagSet> TagSets = [];
    public readonly int[] Palette = DgnPalette.Default();
    public readonly List<string> Notes = [];
    public bool Is3D;
    public int Deleted;

    /// <summary>Storage units per master unit, 0 when the header has none.</summary>
    public double UorPerMaster;
    public V3 Origin;
    public string MasterLabel = "";
    public string SubLabel = "";

    private readonly Encoding _encoding;
    private readonly CancellationToken _token;

    /// <summary>The four bytes GDAL tests: a cell library, or a design file whose header says 2D (08) or 3D (C8).</summary>
    public static bool HasSignature(ReadOnlySpan<byte> b) => b is [0x08, 0x05, 0x17, 0x00, ..] or [0x08 or 0xC8, 0x09, 0xFE, 0x02, ..];

    /// <summary>
    /// The four bytes alone are a weak signature, so the start of the file has to be a run of records too: the design header with sensible working
    /// units, and records of known types behind it.
    /// </summary>
    public static bool Sniff(ReadOnlySpan<byte> b)
    {
        if (!HasSignature(b))
        {
            return false;
        }

        if (b[1] == DgnType.Header && (b.Length < HeaderLength || V7I32(b, 1112) < 0 || V7I32(b, 1116) < 0 || V7I32(b, 1112) + (long)V7I32(b, 1116) == 0))
        {
            return false;
        }

        var at = 0L;
        for (var i = 0; i < 16; i++)
        {
            if (at == b.Length || at + 2 <= b.Length && U16(b, (int)at) == 0xFFFF)
            {
                return i > 0;
            }

            // The end mark is missing in cut files: some records are enough then.
            if (at + 4 > b.Length)
            {
                return i > 2;
            }

            if ((b[(int)at + 1] & 0x7F) is not (>= 1 and <= 66 or 87 or 88))
            {
                return false;
            }

            at += 4 + 2 * U16(b, (int)at + 2);
            if (at > b.Length)
            {
                return i > 2;
            }
        }

        return true;
    }

    public DgnV7(ReadOnlyMemory<byte> data, Encoding encoding, CancellationToken token)
    {
        _encoding = encoding;
        _token = token;
        var b = data.Span;
        var records = new List<DgnElement>();
        var at = 0;
        var haveHeader = false;
        Is3D = b[0] == 0xC8;
        while (at + 4 <= b.Length && U16(b, at) != 0xFFFF)
        {
            Cancel.Every(token, records.Count);
            var length = 4 + 2 * U16(b, at + 2);
            if (length > b.Length - at)
            {
                Notes.Add("The file ends inside a record.");
                break;
            }

            var record = new DgnElement(data.Slice(at, length), at);
            if (!haveHeader && (b[at + 1] & 0x7F) == DgnType.Header)
            {
                haveHeader = true;
                ReadDesignHeader(record.Span);
            }

            records.Add(record);
            at += length;
        }

        var end = at;
        var ends = new long[records.Count];
        for (var i = 0; i < ends.Length; i++)
        {
            Cancel.Every(token, i);
            ends[i] = GroupEnd(records[i]);
        }

        var repaired = RepairEnds(records, end, ends, token);
        if (repaired > 0)
        {
            Notes.Add($"{repaired} groups are longer than their length field can say; the length was worked out from the records.");
        }

        for (var i = 0; i < records.Count; i++)
        {
            Cancel.Every(token, i);
            var record = records[i];
            var h = Header(record.Span);
            if (h.IsDeleted)
            {
                Deleted++;
                continue;
            }

            // Design data that is not drawn does not take part in the groups either.
            if (h.Type == DgnType.GroupData && h.Level == 1)
            {
                if (Fits(record.Span, 38, 768))
                {
                    // The last table counts.
                    DgnPalette.Load(record.Span.Slice(38, 768), Palette);
                }
            }
            else if (h.Type == DgnType.TagSetV7 && h.Level == 24)
            {
                ReadTagSet(record.Span, h);
            }
            else if (h.HasDisplay && h.Type is not (DgnType.GroupData or 8 or DgnType.TagSetV7))
            {
                Elements.Add(record);
                Ends.Add(ends[i]);
            }
        }
    }

    private void ReadDesignHeader(ReadOnlySpan<byte> b)
    {
        Is3D |= (U8(b, 1214) & 0x40) != 0;
        var units = (double)V7I32(b, 1112) * V7I32(b, 1116);
        UorPerMaster = units > 0 ? units : 0;
        if (Fits(b, 1120, 4))
        {
            MasterLabel = DgnText.Decode8Bit(b.Slice(1120, 2), _encoding).Trim();
            SubLabel = DgnText.Decode8Bit(b.Slice(1122, 2), _encoding).Trim();
        }

        Origin = new V3(Vax(b, 1240), Vax(b, 1248), Is3D ? Vax(b, 1256) : 0);
    }

    private void ReadTagSet(ReadOnlySpan<byte> b, in DgnHeader h)
    {
        var at = 48;
        if (!DgnText.TryTerminated(b, ref at, _encoding, out var name))
        {
            return;
        }

        var number = DgnLinkages.Association(b[h.Attributes..]) & 0xFFFF;
        var names = at + 1 < h.Attributes ? DgnTagSet.ReadNames(b[(at + 1)..h.Attributes], _encoding, U16(b, 44)) : [];
        TagSets[number] = new DgnTagSet(name, names);
    }

    public DgnHeader Header(ReadOnlySpan<byte> b)
    {
        var h = new DgnHeader
        {
            Type = b[1] & 0x7F,
            Level = (uint)(b[0] & 0x3F),
            IsComponent = (b[0] & 0x80) != 0,
            IsDeleted = (b[1] & 0x80) != 0,
            Is3D = Is3D,
            Attributes = b.Length,
        };
        h.IsHeader = h.Type is 2 or 7 or 12 or 14 or 18 or 19 or 24 or 27 or 34;
        h.HasDisplay = b.Length >= 36 && h.Type is not (0 or 1 or 9 or 10 or 32 or 44 or >= 48 and <= 51 or 56 or 57 or >= 60 and <= 63);
        if (h.HasDisplay)
        {
            h.Properties = (uint)U16(b, 32);
            var symbology = (uint)U16(b, 34);
            h.Style = symbology & 7;
            h.Weight = (symbology >> 3) & 31;
            h.Color = symbology >> 8;
            if ((h.Properties & 0x0800) != 0 && 32 + 2 * U16(b, 30) is var start && start <= b.Length)
            {
                h.Attributes = start;
            }
        }

        return h;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Groups: a header states the length of its description, the components' bits say who belongs to one.

    private static long GroupEnd(in DgnElement e)
    {
        var b = e.Span;
        return (b[1] & 0x7F) switch
        {
            2 or 7 or 12 or 14 or 18 or 19 or 34 when Fits(b, 36, 2) => e.Offset + 38L + 2 * U16(b, 36),
            24 or 27 when Fits(b, 36, 4) && V7I32(b, 36) >= 0 => e.Offset + 40L + 2L * V7I32(b, 36),
            _ => 0,
        };
    }

    private sealed class Open
    {
        public int Index;
        public long End;
        public int Count;
    }

    /// <summary>
    /// The length of a group is a 16-bit word count, which wraps past 128 KiB. An end is right when it falls on a record and, where the header counts
    /// its elements, the records up to it match the count; a wrong one is moved on by multiples of 128 KiB. Returns how many ends changed.
    /// </summary>
    private static int RepairEnds(List<DgnElement> records, long streamEnd, long[] ends, CancellationToken token)
    {
        const long Wrap = 1 << 17;
        var n = records.Count;
        if (streamEnd < Wrap)
        {
            return 0;
        }

        // Where the run of component records that starts at record i ends.
        var runEnd = new long[n + 1];
        runEnd[n] = streamEnd;
        var next = streamEnd;
        for (var i = n - 1; i >= 0; i--)
        {
            Cancel.Every(token, i);
            if ((records[i].Span[0] & 0x80) == 0)
            {
                next = records[i].Offset;
            }

            runEnd[i] = next;
        }

        int IndexOf(long offset)
        {
            if (offset == streamEnd)
            {
                return n;
            }

            int low = 0, high = n - 1;
            while (low <= high)
            {
                var mid = (low + high) >> 1;
                var o = records[mid].Offset;
                if (o == offset)
                {
                    return mid;
                }

                if (o < offset)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return -1;
        }

        bool Matches(int index, int count, long end) => IndexOf(end) is >= 0 and var j && (count < 0 || Math.Max(0, j - index - 1) % 65536 == count);

        var steps = 4L * n + 65536;
        var open = new List<Open>();
        var changed = 0;
        for (var i = 0; i < n; i++)
        {
            Cancel.Every(token, i);
            var b = records[i].Span;
            while (open.Count > 0 && open[^1].End <= records[i].Offset)
            {
                open.RemoveAt(open.Count - 1);
            }

            var end = ends[i];
            if (end == 0 || (b[1] & 0x80) != 0)
            {
                continue;
            }

            var type = b[1] & 0x7F;
            var count = type is 7 or 12 or 14 or 18 or 19 ? U16(b, 38) : -1;
            if (type is not (24 or 27))
            {
                var parent = open.Count > 0 ? open[^1].End : streamEnd;
                var run = runEnd[i + 1];
                var isComponent = (b[0] & 0x80) != 0;
                long found = -1;
                if (!isComponent && run > end && (run - end) % Wrap == 0 && Matches(i, count, run))
                {
                    found = run;
                }
                else if (Matches(i, count, end))
                {
                    found = end;
                }
                else
                {
                    // The largest end inside the enclosing group, or else one that the enclosing groups can be moved to hold.
                    for (var limit = Math.Min(parent, run); found < 0; limit = run)
                    {
                        for (var k = Math.Max(0, (limit - end) / Wrap); k > 0 && steps > 0 && found < 0; k--, steps--)
                        {
                            var e = end + k * Wrap;
                            if (Matches(i, count, e) && (e <= parent || Extend(open, e, run)))
                            {
                                found = e;
                            }
                        }

                        if (limit == run)
                        {
                            break;
                        }
                    }

                    if (found < 0)
                    {
                        found = IndexOf(end) >= 0 ? end : Math.Min(parent, run);
                    }
                }

                if (found != end)
                {
                    changed++;
                    ends[i] = end = found;
                }
            }

            if (end > records[i].Offset)
            {
                open.Add(new Open { Index = i, End = open.Count > 0 ? Math.Min(end, open[^1].End) : end, Count = count });
            }
        }

        return changed;

        bool Extend(List<Open> groups, long target, long limit)
        {
            var moved = new List<long>();
            var need = target;
            for (var g = groups.Count - 1; g >= 0 && groups[g].End < need; g--)
            {
                long fit = -1;
                for (var e = groups[g].End + Wrap; e <= limit && steps > 0; e += Wrap, steps--)
                {
                    if (e >= need && Matches(groups[g].Index, groups[g].Count, e))
                    {
                        fit = e;
                        break;
                    }
                }

                if (fit < 0)
                {
                    return false;
                }

                moved.Add(fit);
                need = fit;
            }

            for (var m = 0; m < moved.Count; m++)
            {
                var group = groups[groups.Count - 1 - m];
                group.End = moved[m];
                ends[group.Index] = moved[m];
            }

            return true;
        }
    }

    /// <summary>For every element the index behind its last descendant, so the children of i are i + 1, end[i + 1], ... up to end[i].</summary>
    public int[] BuildTree(int maxDepth, CancellationToken token)
    {
        var result = new int[Elements.Count];
        var stack = new Stack<(int Index, long End)>();
        for (var i = 0; i < result.Length; i++)
        {
            Cancel.Every(token, i);
            var e = Elements[i];
            var component = (e.Span[0] & 0x80) != 0;
            while (stack.Count > 0 && (!component || stack.Peek().End <= e.Offset))
            {
                result[stack.Pop().Index] = i;
            }

            result[i] = i + 1;
            if (Ends[i] > e.Offset && stack.Count < maxDepth)
            {
                stack.Push((i, Ends[i]));
            }
        }

        while (stack.Count > 0)
        {
            result[stack.Pop().Index] = result.Length;
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Bodies.

    public DgnBody? Decode(ReadOnlySpan<byte> b, in DgnHeader h)
    {
        switch (h.Type)
        {
            case DgnType.Cell:
                return Fits(b, 38, 4) ? new DgnGroup(NullIfEmpty((DgnText.Rad50(U16(b, 38)) + DgnText.Rad50(U16(b, 40))).Trim())) : DgnDamaged.Instance;
            case DgnType.Line:
                return Fits(b, 36, 2 * PointSize) ? new DgnPoints([IntPoint(b, 36), IntPoint(b, 36 + PointSize)]) : DgnDamaged.Instance;
            case DgnType.LineString or DgnType.Shape or DgnType.Curve:
                return Points(b, 2);
            case DgnType.Poles or DgnType.PointString:
                return Points(b, 1);
            case DgnType.TextNode or DgnType.ComplexChain or DgnType.ComplexShape or DgnType.Surface or DgnType.Solid or DgnType.BSplineSurface:
                return new DgnGroup();
            case DgnType.Ellipse:
                return Fits(b, 36, Is3D ? 56 : 36)
                    ? new DgnConic(Vax(b, 36), Vax(b, 44), Rotation(b, 52), VaxPoint(b, Is3D ? 68 : 56), 0, Math.Tau)
                    : DgnDamaged.Instance;
            case DgnType.Arc:
            {
                if (!Fits(b, 36, Is3D ? 64 : 44))
                {
                    return DgnDamaged.Instance;
                }

                // The sweep is a sign and a magnitude; no sweep is a full turn.
                var raw = V7U32(b, 40);
                var sweep = (raw & 0x7FFFFFFF) * AngleUnit;
                sweep = sweep == 0 ? Math.Tau : (raw & 0x80000000) != 0 ? -sweep : sweep;
                return new DgnConic(Vax(b, 44), Vax(b, 52), Rotation(b, 60), VaxPoint(b, Is3D ? 76 : 64), V7I32(b, 36) * AngleUnit, sweep);
            }

            case DgnType.Text:
                return Text(b);
            case DgnType.BSplineCurve:
                return Fits(b, 40, 6)
                    ? new DgnSpline((b[40] & 15) + 2, (b[40] & 0x40) != 0, (b[40] & 0x80) != 0, U16(b, 44))
                    : DgnDamaged.Instance;
            case DgnType.Knots or DgnType.Weights:
            {
                var values = new double[Math.Max(0, h.Attributes - 36) / 4];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = V7I32(b, 36 + 4 * i) / 2147483647.0;
                }

                return new DgnScalars(values);
            }

            case DgnType.SharedCellDefinition or DgnType.SharedCellInstance:
            {
                if (!Fits(b, 148, 8))
                {
                    return DgnDamaged.Instance;
                }

                var name = Fits(b, 164, 16) ? NullIfEmpty(DgnText.Decode8Bit(b.Slice(164, 16), _encoding).Trim()) : null;
                var origin = h.Type == DgnType.SharedCellDefinition ? V3.Zero : new V3((int)U32(b, 148), (int)U32(b, 152), 0);
                return new DgnSharedCell(name, new DgnMatrix(Vax(b, 76), Vax(b, 84), 0, Vax(b, 92), Vax(b, 100), 0, 0, 0, 1), origin);
            }

            case DgnType.Dimension:
                return DgnDimension.ParseV7(b[..h.Attributes], Is3D, Vax(b, 36), _encoding) is DgnDimension dimension ? Resolve(dimension) : DgnDamaged.Instance;
            case DgnType.Tag:
                return Tag(b);
            default:
                return null;
        }
    }

    private Dictionary<uint, int>? _associations;

    /// <summary>
    /// A dimension of a plane drawing may name vertices of other elements in place of coordinates: the element's association id, the vertex, and a
    /// word whose high byte is 1.
    /// </summary>
    private DgnDimension Resolve(DgnDimension d)
    {
        for (var i = 0; i < d.Points.Length; i++)
        {
            var p = d.Points[i];
            if (!p.Unresolved || (int)p.Position.Z >> 24 != 1 || p.Position.Y < 0)
            {
                continue;
            }

            _associations ??= Associations();
            if (_associations.TryGetValue(unchecked((uint)(int)p.Position.X), out var target) && Elements[target].Span is var b
                && Header(b) is { Type: DgnType.Line or DgnType.LineString or DgnType.Shape } h && Decode(b, h) is DgnPoints { Points: var points } && p.Position.Y < points.Length)
            {
                d.Points[i] = p with { Position = points[(int)p.Position.Y], Unresolved = false };
            }
        }

        return d;
    }

    private Dictionary<uint, int> Associations()
    {
        var result = new Dictionary<uint, int>();
        for (var i = 0; i < Elements.Count; i++)
        {
            Cancel.Every(_token, i);
            var b = Elements[i].Span;
            var h = Header(b);
            var links = new DgnLinkages(h.HasDisplay ? b[h.Attributes..] : default, false);
            while (links.MoveNext())
            {
                if (links.Id == DgnLinkages.AssociationLinkage && links.Bytes.Length >= 8)
                {
                    result.TryAdd(U32(links.Bytes, 4), i);
                }
            }
        }

        return result;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private int PointSize => Is3D ? 12 : 8;

    private V3 IntPoint(ReadOnlySpan<byte> b, int at) => new(V7I32(b, at), V7I32(b, at + 4), Is3D ? V7I32(b, at + 8) : 0);

    private V3 VaxPoint(ReadOnlySpan<byte> b, int at) => new(Vax(b, at), Vax(b, at + 8), Is3D ? Vax(b, at + 16) : 0);

    private DgnMatrix Rotation(ReadOnlySpan<byte> b, int at) =>
        Is3D ? DgnMatrix.Quaternion(V7I32(b, at), V7I32(b, at + 4), V7I32(b, at + 8), V7I32(b, at + 12)) : DgnMatrix.Angle(V7I32(b, at) * AngleUnit);

    private DgnBody Points(ReadOnlySpan<byte> b, int min)
    {
        // A record too short for its count keeps the points it has, as long as they still make the element.
        var declared = U16(b, 36);
        var count = Math.Min(declared, Math.Max(0, b.Length - 38) / PointSize);
        if (count < min)
        {
            return DgnDamaged.Instance;
        }

        var points = new V3[count];
        for (var i = 0; i < count; i++)
        {
            points[i] = IntPoint(b, 38 + i * PointSize);
        }

        return new DgnPoints(points, count < declared);
    }

    private DgnBody Text(ReadOnlySpan<byte> b)
    {
        var lengthAt = Is3D ? 74 : 58;
        if (!Fits(b, lengthAt, 2) || !Fits(b, lengthAt + 2, b[lengthAt]))
        {
            return DgnDamaged.Instance;
        }

        var origin = IntPoint(b, Is3D ? 62 : 50);
        // No text length is stored; for unrotated text whose range starts at the origin it is the width of the range.
        double low = V7U32(b, 4) - 2147483648.0, high = V7U32(b, 16) - 2147483648.0;
        var length = !Is3D && V7I32(b, 46) == 0 && Math.Abs(low - origin.X) <= 1 && high > low ? high - low : 0;
        return new DgnTextBody(DgnText.DecodeV7(b.Slice(lengthAt + 2, b[lengthAt]), _encoding), b[36], b[37], V7I32(b, 38) * TextUnit, V7I32(b, 42) * TextUnit, Rotation(b, 46), origin, length);
    }

    private DgnBody Tag(ReadOnlySpan<byte> b)
    {
        if (!Fits(b, 150, 4))
        {
            return DgnDamaged.Instance;
        }

        string? value = null;
        var isText = false;
        switch (U16(b, 74))
        {
            case 1:
                isText = true;
                value = DgnText.DecodeV7(b[154..], _encoding);
                break;
            case 3 when Fits(b, 154, 4):
                value = ((int)U32(b, 154)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                break;
            case 4 when Fits(b, 154, 8):
                value = Vax(b, 154).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                break;
        }

        return new DgnTag(U32(b, 68), U16(b, 72), value, isText, 0, 0, 0, 0, DgnMatrix.Identity, V3.Zero);
    }
}
