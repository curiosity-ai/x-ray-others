// Not in the original, which read the components of every CIE-based space as RGB.

using XRay.PS.Internal;

namespace XRay.PS.PostScript;

/// <summary>Converts colors of the CIE-based spaces to sRGB (PLRM 4.8.3).</summary>
/// <remarks>CIEBasedDEF and CIEBasedDEFG are CIEBasedABC behind a table: their components are decoded,
/// and looked up in a grid of A, B and C between whose points the value is interpolated.</remarks>
internal static class CieColor
{
    private const int Samples = 256;

    // The spaces of a program are few and set again for every object.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PsDict, Func<IReadOnlyList<double>, (double, double, double)>> Known = new();

    public static Func<IReadOnlyList<double>, (double R, double G, double B)>? Converter(string? family, PsDict dict, Func<PsProcedure, double, double> run)
    {
        if (family is not ("CIEBasedABC" or "CIEBasedA" or "CIEBasedDEF" or "CIEBasedDEFG"))
            return null;
        if (Known.TryGetValue(dict, out var known))
            return known;
        if (Numbers(dict, "WhitePoint", 3, null) is not { } white || white[0] <= 0 || white[1] <= 0 || white[2] <= 0)
            return null;
        bool gray = family == "CIEBasedA";
        double[] range = gray ? Numbers(dict, "RangeA", 2, [0, 1])! : Numbers(dict, "RangeABC", 6, [0, 1, 0, 1, 0, 1])!;
        double[] first = gray ? Numbers(dict, "MatrixA", 3, [1, 1, 1])! : Numbers(dict, "MatrixABC", 9, [1, 0, 0, 0, 1, 0, 0, 0, 1])!;
        double[] rangeLmn = Numbers(dict, "RangeLMN", 6, [0, 1, 0, 1, 0, 1])!;
        double[] second = Numbers(dict, "MatrixLMN", 9, [1, 0, 0, 0, 1, 0, 0, 0, 1])!;
        var decode = Curves(gray ? new PsArray([dict.Get("DecodeA")]) : dict.Get("DecodeABC"), range, run);
        var decodeLmn = Curves(dict.Get("DecodeLMN"), rangeLmn, run);
        double[] toDisplay = Adapt(white);
        Table? table = null;
        if (family is "CIEBasedDEF" or "CIEBasedDEFG")
        {
            table = Table.Read(dict, family == "CIEBasedDEF" ? 3 : 4, range, run);
            // Without its table the space says nothing: the components are read as the device's.
            if (table is null)
                return null;
        }
        (double, double, double) Convert(IReadOnlyList<double> color)
        {
            Span<double> a = stackalloc double[3];
            Span<double> l = stackalloc double[3];
            if (table is not null)
                table.Lookup(color, a);
            for (int i = 0; i < (gray ? 1 : 3); i++)
                a[i] = decode(i, table is not null ? a[i] : i < color.Count ? color[i] : 0.0);
            // Matrices are written column by column: the first three numbers go with the first component.
            for (int i = 0; i < 3; i++)
                l[i] = gray ? first[i] * a[0] : first[i] * a[0] + first[3 + i] * a[1] + first[6 + i] * a[2];
            for (int i = 0; i < 3; i++)
                l[i] = decodeLmn(i, l[i]);
            Span<double> xyz = stackalloc double[3];
            for (int i = 0; i < 3; i++)
                xyz[i] = second[i] * l[0] + second[3 + i] * l[1] + second[6 + i] * l[2];
            double Channel(int row, double x, double y, double z)
            {
                double v = Math.Clamp(toDisplay[row * 3] * x + toDisplay[row * 3 + 1] * y + toDisplay[row * 3 + 2] * z, 0.0, 1.0);
                return double.IsNaN(v) ? 0.0 : v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            }
            return (Channel(0, xyz[0], xyz[1], xyz[2]), Channel(1, xyz[0], xyz[1], xyz[2]), Channel(2, xyz[0], xyz[1], xyz[2]));
        }
        Known.AddOrUpdate(dict, Convert);
        return Convert;
    }

    private static double[]? Numbers(PsDict dict, string key, int count, double[]? missing) =>
        dict.Get(key) is PsArray array && array.Items.Count >= count && array.Items.Take(count).All(PsOps.IsNumeric)
            ? [.. array.Items.Take(count).Select(PsOps.ToDouble)]
            : missing;

    // The decoding procedures, sampled over their range; what lies outside is clamped to it.
    private static Func<int, double, double> Curves(object? procedures, double[] range, Func<PsProcedure, double, double> run)
    {
        var items = procedures switch { PsArray a => a.Items, PsProcedure p => p.Items, _ => [] };
        var tables = new double[range.Length / 2][];
        for (int c = 0; c < tables.Length; c++)
        {
            if (c >= items.Count || items[c] is not PsProcedure { Items.Count: > 0 } procedure)
                continue;
            tables[c] = new double[Samples + 1];
            for (int i = 0; i <= Samples; i++)
            {
                Guard.Check();
                tables[c][i] = run(procedure, range[2 * c] + (range[2 * c + 1] - range[2 * c]) * i / Samples);
            }
        }
        return (c, value) =>
        {
            double low = range[2 * c], high = range[2 * c + 1];
            value = Math.Max(low, Math.Min(high, value));
            if (tables[c] is not { } table || !(high > low))
                return value;
            double at = (value - low) / (high - low) * Samples;
            int i = Math.Clamp((int)at, 0, Samples - 1);
            return table[i] + (table[i + 1] - table[i]) * (at - i);
        };
    }

    /// <summary>The table of a CIEBasedDEF or CIEBasedDEFG space.</summary>
    private sealed class Table(int[] size, byte[][] planes, double[] rangeIn, double[] rangeAbc, Func<int, double, double> decode)
    {
        // The last two dimensions are in the strings, those before select the string.
        private readonly int _columns = size[^1];

        public static Table? Read(PsDict dict, int inputs, double[] rangeAbc, Func<PsProcedure, double, double> run)
        {
            var (letters, indexes) = inputs == 3 ? ("DEF", "HIJ") : ("DEFG", "HIJK");
            double[] unit = [.. Enumerable.Range(0, 2 * inputs).Select(i => (double)(i & 1))];
            if (dict.Get("Table") is not PsArray { Items: var items } || items.Count <= inputs)
                return null;
            var size = new int[inputs];
            for (int i = 0; i < inputs; i++)
            {
                if (items[i] is not long n || n is < 1 or > ushort.MaxValue)
                    return null;
                size[i] = (int)n;
            }
            long need = 3L * size[^2] * size[^1];
            var planes = new List<byte[]>();
            if (!Collect(items[inputs], inputs - 3))
                return null;
            return new Table(size, [.. planes], Numbers(dict, "Range" + indexes, 2 * inputs, unit)!, rangeAbc,
                Curves(dict.Get("Decode" + letters), Numbers(dict, "Range" + letters, 2 * inputs, unit)!, run));

            // The strings of a table with one more dimension are in one more level of arrays.
            bool Collect(object? value, int levels)
            {
                int count = size[inputs - 3 - levels];
                if (value is not PsArray array || array.Items.Count < count)
                    return false;
                for (int i = 0; i < count; i++)
                {
                    Guard.Check();
                    if (levels > 0)
                    {
                        if (!Collect(array.Items[i], levels - 1))
                            return false;
                    }
                    else if (array.Items[i] is PsString text && text.Value.Length >= need)
                    {
                        planes.Add(text.Value);
                    }
                    else
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        public void Lookup(IReadOnlyList<double> color, Span<double> abc)
        {
            Span<int> cell = stackalloc int[4];
            Span<double> part = stackalloc double[4];
            int inputs = size.Length;
            for (int i = 0; i < inputs; i++)
            {
                double low = rangeIn[2 * i], high = rangeIn[2 * i + 1];
                double value = Math.Clamp(high > low ? (decode(i, i < color.Count ? color[i] : 0.0) - low) / (high - low) : 0.0, 0.0, 1.0);
                double at = double.IsNaN(value) ? 0.0 : value * (size[i] - 1);
                cell[i] = Math.Clamp((int)at, 0, Math.Max(0, size[i] - 2));
                part[i] = at - cell[i];
            }
            abc.Clear();
            for (int corner = 0; corner < 1 << inputs; corner++)
            {
                double weight = 1.0;
                int plane = 0, row = 0, column = 0;
                for (int i = 0; i < inputs; i++)
                {
                    int up = corner >> i & 1;
                    weight *= up == 1 ? part[i] : 1.0 - part[i];
                    int index = cell[i] + up;
                    if (i == inputs - 1)
                        column = index;
                    else if (i == inputs - 2)
                        row = index;
                    else
                        plane = plane * size[i] + index;
                }
                // A corner outside the grid has no weight.
                if (weight <= 0.0)
                    continue;
                int offset = 3 * (row * _columns + column);
                for (int i = 0; i < 3; i++)
                    abc[i] += weight * planes[plane][offset + i];
            }
            for (int i = 0; i < 3; i++)
                abc[i] = rangeAbc[2 * i] + abc[i] / 255.0 * (rangeAbc[2 * i + 1] - rangeAbc[2 * i]);
        }
    }

    private static readonly double[] Bradford = [0.8951, 0.2664, -0.1614, -0.7502, 1.7135, 0.0367, 0.0389, -0.0685, 1.0296];
    private static readonly double[] BradfordInverse = [0.9869929, -0.1470543, 0.1599627, 0.4323053, 0.5183603, 0.0492912, -0.0085287, 0.0400428, 0.9684867];
    private static readonly double[] XyzToRgb = [3.2404542, -1.5371385, -0.4985314, -0.9692660, 1.8760108, 0.0415560, 0.0556434, -0.2040259, 1.0572252];

    // XYZ relative to a white point to linear sRGB, whose white is D65.
    private static double[] Adapt(double[] white)
    {
        double[] from = Times(Bradford, white, 1);
        double[] to = Times(Bradford, [0.95047, 1.0, 1.08883], 1);
        double[] scale = [to[0] / from[0], 0, 0, 0, to[1] / from[1], 0, 0, 0, to[2] / from[2]];
        return Times(XyzToRgb, Times(BradfordInverse, Times(scale, Bradford, 3), 3), 3);
    }

    private static double[] Times(double[] l, double[] r, int columns)
    {
        var result = new double[3 * columns];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < columns; j++)
                result[i * columns + j] = l[i * 3] * r[j] + l[i * 3 + 1] * r[columns + j] + l[i * 3 + 2] * r[2 * columns + j];
        }
        return result;
    }
}
