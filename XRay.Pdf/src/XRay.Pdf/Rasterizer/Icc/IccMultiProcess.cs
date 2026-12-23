using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using XRay.Pdf.Numerics;

namespace XRay.Pdf.Rendering.Icc;

/// <summary>
/// A multiProcessElementsType tag of an ICC profile (a DToB or BToD tag), read into its processing elements in processing order:
/// curve sets, matrices and color lookup tables that work on float32Number values. Immutable; evaluates without allocating.
/// </summary>
/// <remarks>
/// <para>
/// ICC.1:2022 §10.16: the elements run in the order of the positions table, each taking the previous one's results, with no clipping
/// between them (§10.16.2.1). A curve set (§10.16.2.2) holds one curve per channel, made of segments between break-points: formula
/// segments (Table 60) and sampled segments, whose first point is the previous segment's value at the break-point. A matrix
/// (§10.16.2.3, Equations 20 and 21) takes p channels to q with an offset each. A CLUT (§10.16.2.4) clips its inputs to [0, 1] and
/// is interpolated as <see cref="IccClut"/> does. The <c>bACS</c> and <c>eACS</c> elements pass their channels through
/// (§10.16.2.5). The device side is 0 to 1 and the PCS side holds PCSXYZ or PCSLAB values themselves (§6.3.4.2, Tables 11 to 13).
/// </para>
/// <para>
/// A tag with an element of an undefined type is not used (§10.16.1), nor is one this reader does not support (§8.10.2 a)): more
/// than <see cref="MaxElements"/> elements, an element with more than <see cref="IccClut.MaxChannels"/> channels, or elements that
/// overlap so that reading them takes more values than the tag holds. Reading is strict about what makes the tag unusable (channel
/// counts that do not chain, data that runs past the tag, break-points that decrease or are not numbers, a sampled first or last
/// segment, a CLUT with fewer than two grid points in a dimension) and lenient about the rest: reserved fields, padding, alignment
/// and the sizes of the positions tables are not checked, each element and curve being read from its offset as far as it needs.
/// A formula segment's value where the formula is undefined (a negative base of a power other than 1, the logarithm of a value
/// that is not positive) is its constant term.
/// </para>
/// <para>ICC.1:2022 §4.</para>
/// <para>ISO 32000-2 §8.6.5.5.</para>
/// </remarks>
internal sealed class IccMultiProcess
{
    /// <summary>The most processing elements of a tag that is used; a tag with more is not supported.</summary>
    public const int MaxElements = 64;

    /// <summary>The largest PCSXYZ value of the integer encodings (ICC.1:2022 §6.3.4.2, Table 11): 1 + 32767 / 32768.</summary>
    private const float MaxXyz = 1 + (32767f / 32768f);

    private readonly Element[] _elements;

    private IccMultiProcess(int inputs, int outputs, Element[] elements)
    {
        InputCount = inputs;
        OutputCount = outputs;
        _elements = elements;
    }

    /// <summary>Gets the number of input channels.</summary>
    public int InputCount { get; }

    /// <summary>Gets the number of output channels.</summary>
    public int OutputCount { get; }

    /// <summary>Reads a multiProcessElementsType tag (ICC.1:2022 §10.16, Table 55).</summary>
    /// <param name="tag">The tag data element, from its type signature on.</param>
    /// <param name="transform">The transform.</param>
    /// <param name="problem">Why the tag cannot be used.</param>
    /// <returns>Whether the tag can be used.</returns>
    public static bool TryRead(ReadOnlySpan<byte> tag, [NotNullWhen(true)] out IccMultiProcess? transform, [NotNullWhen(false)] out string? problem)
    {
        transform = null;
        if (tag.Length < 16 || !tag.StartsWith("mpet"u8))
        {
            problem = "it is not a multiProcessElementsType";
            return false;
        }

        int inputs = BinaryPrimitives.ReadUInt16BigEndian(tag[8..]);
        int outputs = BinaryPrimitives.ReadUInt16BigEndian(tag[10..]);
        if (inputs is 0 or > IccClut.MaxChannels || outputs is 0 or > IccClut.MaxChannels)
        {
            problem = $"it has {inputs} input and {outputs} output channels";
            return false;
        }

        uint count = BinaryPrimitives.ReadUInt32BigEndian(tag[12..]);
        if (count is 0 or > MaxElements)
        {
            problem = $"it has {count} processing elements (1 to {MaxElements} supported)";
            return false;
        }

        if (16 + (8 * (int)count) > tag.Length)
        {
            problem = "its positions table runs past it";
            return false;
        }

        // Every value read counts against what the tag can hold, so elements that overlap cannot take more memory than the tag.
        int budget = tag.Length / 4;
        var read = new Dictionary<uint, Element?>();
        var elements = new List<Element>((int)count);
        int channels = inputs;
        for (int i = 0; i < (int)count; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(tag[(16 + (8 * i))..]);
            if (offset > (uint)tag.Length || tag.Length - (int)offset < 12)
            {
                problem = $"its element {i + 1} lies outside it";
                return false;
            }

            ReadOnlySpan<byte> data = tag[(int)offset..];
            int p = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
            int q = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
            if (p != channels || q is 0 or > IccClut.MaxChannels)
            {
                problem = $"its element {i + 1} takes {p} channels to {q} where {channels} arrive";
                return false;
            }

            if (!read.TryGetValue(offset, out Element? element))
            {
                if (!TryReadElement(data, p, q, ref budget, out element, out string? reason))
                {
                    problem = $"its element {i + 1} {reason}";
                    return false;
                }

                read.Add(offset, element);
            }

            if (element is not null)
            {
                elements.Add(element);
            }

            channels = q;
        }

        if (channels != outputs)
        {
            problem = $"its last element gives {channels} channels, not {outputs}";
            return false;
        }

        transform = new IccMultiProcess(inputs, outputs, [.. elements]);
        problem = null;
        return true;
    }

    /// <summary>Converts one device color to the PCS through a DToB tag.</summary>
    /// <param name="device">At least <see cref="InputCount"/> device values, clipped to [0, 1] (NaN to 0).</param>
    /// <param name="pcs">Receives <see cref="OutputCount"/> PCS values: X, Y, Z, or L*, a*, b*.</param>
    /// <param name="lab">Whether the PCS is PCSLAB.</param>
    /// <param name="scratch">At least 2 × <see cref="IccClut.MaxChannels"/> values to work in.</param>
    /// <remarks>
    /// The results are clipped to the range of the integer PCS encodings (ICC.1:2022 §6.3.4.1: component-wise clipping when going
    /// from the float32Number-based encoding to an integer-based one; §6.3.4.2, Tables 11 to 13), which is the range the rest of the
    /// conversion works in; a result that is not a number is 0.
    /// </remarks>
    public void ToConnection(ReadOnlySpan<float> device, Span<float> pcs, bool lab, Span<float> scratch)
    {
        Span<float> current = scratch[..IccClut.MaxChannels];
        for (int i = 0; i < InputCount; i++)
        {
            current[i] = Clip(device[i], 0, 1);
        }

        ReadOnlySpan<float> result = Run(scratch);
        if (lab && OutputCount == 3)
        {
            pcs[0] = Clip(result[0], 0, 100);
            pcs[1] = Clip(result[1], -128, 127);
            pcs[2] = Clip(result[2], -128, 127);
            return;
        }

        for (int i = 0; i < OutputCount; i++)
        {
            pcs[i] = Clip(result[i], 0, MaxXyz);
        }
    }

    /// <summary>Converts one PCS color to device values through a BToD tag.</summary>
    /// <param name="pcs">At least <see cref="InputCount"/> PCS values: X, Y, Z, or L*, a*, b*.</param>
    /// <param name="device">Receives <see cref="OutputCount"/> device values, clipped to [0, 1] (NaN to 0).</param>
    /// <param name="scratch">At least 2 × <see cref="IccClut.MaxChannels"/> values to work in.</param>
    /// <remarks>ICC.1:2022 §6.5: device values of a BToD tag may lie outside 0 to 1; a PDF device color cannot.</remarks>
    public void ToDevice(ReadOnlySpan<float> pcs, Span<float> device, Span<float> scratch)
    {
        pcs[..InputCount].CopyTo(scratch);
        ReadOnlySpan<float> result = Run(scratch);
        for (int i = 0; i < OutputCount; i++)
        {
            device[i] = Clip(result[i], 0, 1);
        }
    }

    /// <summary>Runs the elements over the values in the first half of <paramref name="scratch"/>; returns the half that holds the results.</summary>
    private Span<float> Run(Span<float> scratch)
    {
        Span<float> current = scratch[..IccClut.MaxChannels];
        Span<float> next = scratch.Slice(IccClut.MaxChannels, IccClut.MaxChannels);
        foreach (Element element in _elements)
        {
            element.Apply(current, next);
            Span<float> swap = current;
            current = next;
            next = swap;
        }

        return current;
    }

    /// <summary>Clips to a range; NaN becomes the value nearest 0.</summary>
    private static float Clip(float value, float low, float high) => value > low ? MathF.Min(value, high) : value < low ? low : MathF.Max(low, MathF.Min(0, high));

    /// <summary>Takes <paramref name="values"/> float32Number values from what the tag can still hold.</summary>
    private static bool Take(ref int budget, long values)
    {
        if (values > budget)
        {
            return false;
        }

        budget -= (int)values;
        return true;
    }

    private static float Float(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadSingleBigEndian(data);

    /// <summary>Reads one processing element (Table 56); <see langword="null"/> for a pass-through element (§10.16.2.5).</summary>
    private static bool TryReadElement(ReadOnlySpan<byte> data, int p, int q, ref int budget, out Element? element, [NotNullWhen(false)] out string? problem)
    {
        element = null;
        ReadOnlySpan<byte> signature = data[..4];
        if (signature.SequenceEqual("cvst"u8))
        {
            return TryReadCurveSet(data, p, q, ref budget, out element, out problem);
        }

        if (signature.SequenceEqual("matf"u8))
        {
            return TryReadMatrix(data, p, q, ref budget, out element, out problem);
        }

        if (signature.SequenceEqual("clut"u8))
        {
            return TryReadClut(data, p, q, ref budget, out element, out problem);
        }

        if (signature.SequenceEqual("bACS"u8) || signature.SequenceEqual("eACS"u8))
        {
            problem = p == q ? null : $"passes {p} channels through as {q}";
            return p == q;
        }

        problem = $"is of the undefined type {signature[0]:X2}{signature[1]:X2}{signature[2]:X2}{signature[3]:X2}h";
        return false;
    }

    /// <summary>Reads a curve set element (Table 57).</summary>
    private static bool TryReadCurveSet(ReadOnlySpan<byte> data, int p, int q, ref int budget, out Element? element, [NotNullWhen(false)] out string? problem)
    {
        element = null;
        if (p != q)
        {
            problem = $"is a curve set of {p} channels to {q}";
            return false;
        }

        if (data.Length < 12 + (8 * p))
        {
            problem = "has curve positions that run past the tag";
            return false;
        }

        var curves = new Curve[p];
        var read = new Dictionary<uint, Curve>();
        bool identity = true;
        for (int i = 0; i < p; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(data[(12 + (8 * i))..]);
            if (offset > (uint)data.Length || data.Length - (int)offset < 12)
            {
                problem = $"has curve {i + 1} outside the tag";
                return false;
            }

            if (!read.TryGetValue(offset, out Curve? curve))
            {
                if (!Curve.TryRead(data[(int)offset..], ref budget, out curve, out string? reason))
                {
                    problem = $"has an unusable curve {i + 1}: {reason}";
                    return false;
                }

                read.Add(offset, curve);
            }

            curves[i] = curve;
            identity &= curve.IsIdentity;
        }

        // A set of identity curves changes nothing, so it is not performed.
        element = identity ? null : new CurveSetElement(curves);
        problem = null;
        return true;
    }

    /// <summary>Reads a matrix element (Table 62, Equation 20).</summary>
    private static bool TryReadMatrix(ReadOnlySpan<byte> data, int p, int q, ref int budget, out Element? element, [NotNullWhen(false)] out string? problem)
    {
        element = null;
        int count = q * (p + 1);
        if (data.Length < 12 + (4 * count) || !Take(ref budget, count))
        {
            problem = $"is a matrix of {count} values that run past the tag";
            return false;
        }

        float[] values = new float[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = Float(data[(12 + (4 * i))..]);
        }

        element = new MatrixElement(values, p, q);
        problem = null;
        return true;
    }

    /// <summary>Reads a CLUT element (Table 63, Equation 22).</summary>
    private static bool TryReadClut(ReadOnlySpan<byte> data, int p, int q, ref int budget, out Element? element, [NotNullWhen(false)] out string? problem)
    {
        element = null;
        if (data.Length < 28)
        {
            problem = "is a CLUT whose header runs past the tag";
            return false;
        }

        int[] grid = new int[p];
        long count = q;
        for (int i = 0; i < p; i++)
        {
            grid[i] = data[12 + i];
            if (grid[i] < 2)
            {
                problem = $"is a CLUT with {grid[i]} grid points for input {i + 1}";
                return false;
            }

            count = Math.Min(count * grid[i], int.MaxValue);
        }

        if (count > (data.Length - 28) / 4 || !Take(ref budget, count))
        {
            problem = $"is a CLUT of {count} values that run past the tag";
            return false;
        }

        float[] values = new float[count];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = Float(data[(28 + (4 * i))..]);
        }

        element = new ClutElement(new IccClut(grid, q, values));
        problem = null;
        return true;
    }

    /// <summary>A processing element: reads its inputs from one buffer and writes its outputs to the other, without clipping them.</summary>
    private abstract class Element
    {
        public abstract void Apply(ReadOnlySpan<float> input, Span<float> output);
    }

    /// <summary>One curve per channel (§10.16.2.2).</summary>
    private sealed class CurveSetElement(Curve[] curves) : Element
    {
        public override void Apply(ReadOnlySpan<float> input, Span<float> output)
        {
            for (int i = 0; i < curves.Length; i++)
            {
                output[i] = curves[i].Evaluate(input[i]);
            }
        }
    }

    /// <summary>A q × p matrix with q offsets (§10.16.2.3, Equation 21).</summary>
    private sealed class MatrixElement(float[] e, int p, int q) : Element
    {
        public override void Apply(ReadOnlySpan<float> input, Span<float> output)
        {
            int offsets = p * q;
            for (int row = 0; row < q; row++)
            {
                float sum = e[offsets + row];
                ReadOnlySpan<float> coefficients = e.AsSpan(row * p, p);
                for (int column = 0; column < coefficients.Length; column++)
                {
                    sum += coefficients[column] * input[column];
                }

                output[row] = sum;
            }
        }
    }

    /// <summary>A CLUT of float32Number values (§10.16.2.4); the inputs are clipped to [0, 1], the outputs are not.</summary>
    private sealed class ClutElement(IccClut clut) : Element
    {
        public override void Apply(ReadOnlySpan<float> input, Span<float> output) => clut.Interpolate(input, output);
    }

    /// <summary>A one-dimensional curve of segments over the whole float32Number range (§10.16.2.2, Table 58).</summary>
    private sealed class Curve
    {
        private readonly float[] _breaks;
        private readonly Segment[] _segments;

        private Curve(float[] breaks, Segment[] segments)
        {
            _breaks = breaks;
            _segments = segments;
        }

        /// <summary>Gets whether the curve is one formula segment Y = X.</summary>
        public bool IsIdentity => _segments.Length == 1 && _segments[0].IsIdentity;

        public static bool TryRead(ReadOnlySpan<byte> data, ref int budget, [NotNullWhen(true)] out Curve? curve, [NotNullWhen(false)] out string? problem)
        {
            curve = null;
            if (!data.StartsWith("curf"u8))
            {
                problem = "it is not a segmented curve";
                return false;
            }

            int count = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);

            // A segment takes at least 16 bytes and a break-point 4.
            if (count == 0 || (20L * count) - 4 > data.Length - 12 || !Take(ref budget, count - 1))
            {
                problem = $"its {count} segments run past the tag";
                return false;
            }

            float[] breaks = new float[count - 1];
            for (int i = 0; i < breaks.Length; i++)
            {
                breaks[i] = Float(data[(12 + (4 * i))..]);
                if (float.IsNaN(breaks[i]) || (i > 0 && breaks[i] < breaks[i - 1]))
                {
                    problem = "its break-points decrease or are not numbers";
                    return false;
                }
            }

            var segments = new Segment[count];
            Span<double> values = stackalloc double[5];
            int at = 12 + (4 * breaks.Length);
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> segment = data[at..];
                if (segment.Length < 12)
                {
                    problem = $"its segment {i + 1} runs past the tag";
                    return false;
                }

                int length;
                if (segment.StartsWith("parf"u8))
                {
                    int function = BinaryPrimitives.ReadUInt16BigEndian(segment[8..]);
                    if (function > 2)
                    {
                        problem = $"its segment {i + 1} has function type {function}, which is not one of Table 60";
                        return false;
                    }

                    int parameters = function == 0 ? 4 : 5;
                    length = 12 + (4 * parameters);
                    if (segment.Length < length || !Take(ref budget, parameters))
                    {
                        problem = $"its segment {i + 1} runs past the tag";
                        return false;
                    }

                    values.Clear();
                    for (int j = 0; j < parameters; j++)
                    {
                        values[j] = Float(segment[(12 + (4 * j))..]);
                    }

                    segments[i] = new Segment(function, values);
                }
                else if (segment.StartsWith("samf"u8))
                {
                    if (i == 0 || i == count - 1 || !float.IsFinite(breaks[i - 1]) || !float.IsFinite(breaks[i]))
                    {
                        problem = $"its segment {i + 1} is sampled but has no two break-points to lie between";
                        return false;
                    }

                    uint entries = BinaryPrimitives.ReadUInt32BigEndian(segment[8..]);
                    if (entries == 0 || entries > (uint)(segment.Length - 12) / 4 || !Take(ref budget, entries + 1L))
                    {
                        problem = $"its segment {i + 1} holds {entries} entries that run past the tag";
                        return false;
                    }

                    // The point to interpolate from is the value of the segments before this one at its lower break-point.
                    float[] samples = new float[entries + 1];
                    samples[0] = Evaluate(breaks.AsSpan(0, i), segments.AsSpan(0, i), breaks[i - 1]);
                    for (int j = 1; j < samples.Length; j++)
                    {
                        samples[j] = Float(segment[(8 + (4 * j))..]);
                    }

                    segments[i] = new Segment(samples, breaks[i - 1], breaks[i]);
                    length = 12 + (4 * (int)entries);
                }
                else
                {
                    problem = $"its segment {i + 1} is neither a formula nor a sampled segment";
                    return false;
                }

                at += length;
            }

            curve = new Curve(breaks, segments);
            problem = null;
            return true;
        }

        public float Evaluate(float x) => Evaluate(_breaks, _segments, x);

        /// <summary>
        /// The value of the first segment that contains <paramref name="x"/>: segment k lies above break-point k − 1 and up to
        /// break-point k, the first from −∞ and the last to +∞; a NaN falls in the last.
        /// </summary>
        private static float Evaluate(ReadOnlySpan<float> breaks, ReadOnlySpan<Segment> segments, float x)
        {
            int low = 0;
            int high = Math.Min(breaks.Length, segments.Length - 1);
            while (low < high)
            {
                int middle = (low + high) >>> 1;
                if (x <= breaks[middle])
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }

            return segments[low].Evaluate(x);
        }
    }

    /// <summary>A formula segment (Tables 59 and 60) or a sampled segment (Table 61) of a curve.</summary>
    private sealed class Segment
    {
        private readonly int _function;
        private readonly double _p0;
        private readonly double _p1;
        private readonly double _p2;
        private readonly double _p3;
        private readonly double _p4;
        private readonly float[]? _samples;
        private readonly double _low;
        private readonly double _width;

        /// <summary>A formula segment: the function type and its parameters in the order of Table 60.</summary>
        public Segment(int function, ReadOnlySpan<double> parameters)
        {
            _function = function;
            _p0 = parameters[0];
            _p1 = parameters[1];
            _p2 = parameters[2];
            _p3 = parameters[3];
            _p4 = parameters[4];
        }

        /// <summary>A sampled segment: the point at the lower break-point, then the stored entries, evenly spaced up to the upper one.</summary>
        public Segment(float[] samples, float low, float high)
        {
            _samples = samples;
            _low = low;
            _width = (double)high - low;
        }

        /// <summary>Gets whether the segment is the formula Y = (1 X + 0)^1 + 0.</summary>
        public bool IsIdentity => _samples is null && _function == 0 && _p0 == 1 && _p1 == 1 && _p2 == 0 && _p3 == 0;

        public float Evaluate(float x)
        {
            if (_samples is { } samples)
            {
                // Entry j of n lies at low + j × width / n (§10.16.2.2); the segment is only reached for x above low, so width > 0.
                int last = samples.Length - 1;
                double position = (x - _low) / _width * last;
                int index = position > 0 ? (int)Math.Min(position, last - 1) : 0;
                double from = samples[index];
                return (float)(from + ((position - index) * (samples[index + 1] - from)));
            }

            if (_function == 0)
            {
                // Y = (a X + b)^γ + c, parameters γ, a, b, c.
                double e = (_p1 * x) + _p2;
                return (float)(_p0 == 1 ? e + _p3 : e >= 0 ? DeterministicMath.Pow(e, _p0) + _p3 : _p3);
            }

            if (_function == 1)
            {
                // Y = a log10(b X^γ + c) + d, parameters γ, a, b, c, d.
                double e = (_p2 * DeterministicMath.Pow(x, _p0)) + _p3;
                return (float)(e > 0 ? (_p1 * DeterministicMath.Log10(e)) + _p4 : _p4);
            }

            // Y = a b^(c X + d) + e, parameters a, b, c, d, e.
            return (float)((_p0 * DeterministicMath.Pow(_p1, (_p2 * x) + _p3)) + _p4);
        }
    }
}
