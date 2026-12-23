using System.Runtime.InteropServices;
using XRay.Pdf.Graphics.Functions;

namespace XRay.Pdf.Graphics.Colors;

/// <summary>A device, CIE-based or ICCBased space, converted by the colour-management extension point after clipping into range.</summary>
/// <remarks>ISO 32000-2 §8.6.4, §8.6.5; §8.6.5.6: out-of-range values are clipped to the nearest valid value.</remarks>
internal sealed class ManagedPipeline : ColorPipeline
{
    private readonly IColorConverter _converter;
    private readonly ComponentRange[] _clip;

    // Whether 8-bit samples convert to themselves (DeviceRGB to RGB, DeviceCMYK to CMYK, and an ICCBased space whose alternate is
    // one of those): every byte maps to b / 255, which the converter only clips, and back to the same byte, so they are copied.
    private readonly bool _copiesBytes;

    public ManagedPipeline(PdfColorSpace space, IColorConverter converter, int outputs)
        : base(Ranges(space), outputs)
    {
        if (converter.InputCount != space.ComponentCount || converter.OutputCount != outputs)
        {
            throw new InvalidOperationException(
                $"The colour management converter for {space.Family} takes {converter.InputCount} and gives {converter.OutputCount} components; {space.ComponentCount} and {outputs} are needed.");
        }

        _converter = converter;
        _clip = Ranges(space);
        _copiesBytes = IsIdentity(converter) && Array.TrueForAll(_clip, static range => range == new ComponentRange(0, 1));
    }

    /// <inheritdoc/>
    public override int MaxImageReduction => ImageReductions.Of(_converter);

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<byte> source, Span<byte> destination, int count)
    {
        if (_copiesBytes)
        {
            source[..(count * InputCount)].CopyTo(destination);
            return;
        }

        base.Convert(source, destination, count);
    }

    /// <summary>
    /// Whether a converter only clips each component to 0..1: an identity device conversion, directly or as the alternate of an
    /// ICCBased space (which clips to the intersection of the ICC and alternate ranges first, 0..1 when the space's ranges are).
    /// </summary>
    /// <param name="converter">The converter.</param>
    /// <returns><see langword="true"/> if 0..1 components convert to themselves.</returns>
    private static bool IsIdentity(IColorConverter converter) => converter switch
    {
        DeviceConverter device => device.IsIdentity,
        IccAlternateConverter alternate => alternate.ClipsToUnit && IsIdentity(alternate.Alternate),
        _ => false,
    };

    /// <summary>The component ranges of a space.</summary>
    public static ComponentRange[] Ranges(PdfColorSpace space)
    {
        var ranges = new ComponentRange[space.ComponentCount];
        for (int i = 0; i < ranges.Length; i++)
        {
            ranges[i] = space.GetComponentRange(i);
        }

        return ranges;
    }

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<float> source, Span<float> destination, int count)
    {
        int inputs = InputCount;
        Span<float> clipped = stackalloc float[Chunk * 4];
        for (int start = 0; start < count; start += Chunk)
        {
            int n = Math.Min(Chunk, count - start);
            ReadOnlySpan<float> batch = source.Slice(start * inputs, n * inputs);
            for (int c = 0; c < inputs; c++)
            {
                ComponentRange range = _clip[c];
                for (int i = c; i < batch.Length; i += inputs)
                {
                    clipped[i] = (float)range.Clamp(batch[i]);
                }
            }

            _converter.Convert(clipped[..batch.Length], destination[(start * OutputCount)..], n);
        }
    }
}

/// <summary>An Indexed space: the table of colours is converted once; indices pick from it.</summary>
/// <remarks>
/// ISO 32000-2 §8.6.6.3: table byte b of component j is minj + b × (maxj − minj) / 255 in the base space; an index is rounded and
/// clipped to 0..hival. A short table reads as zeros past its end.
/// </remarks>
internal sealed class IndexedPipeline : ColorPipeline
{
    private readonly float[] _palette;

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §8.6.6.3: samples are indices into the table, never averaged.</remarks>
    public override int MaxImageReduction => ImageReductions.None;
    private readonly byte[] _bytes;
    private readonly int _high;

    public IndexedPipeline(PdfIndexedColorSpace space, ColorPipeline basePipeline)
        : base([new ComponentRange(0, space.HighValue)], basePipeline.OutputCount)
    {
        _high = space.HighValue;
        int m = basePipeline.InputCount;
        int entries = _high + 1;
        ReadOnlySpan<byte> lookup = space.GetLookup().Span;
        PdfColorSpace baseSpace = space.Base;
        float[] components = new float[entries * m];
        for (int i = 0; i < components.Length; i++)
        {
            byte b = i < lookup.Length ? lookup[i] : (byte)0;
            ComponentRange range = baseSpace.GetComponentRange(i % m);
            components[i] = (float)(range.Minimum + (b * (range.Maximum - range.Minimum) / 255));
        }

        _palette = new float[entries * OutputCount];
        basePipeline.Convert(components, _palette, entries);
        _bytes = new byte[_palette.Length];
        ToBytes(_palette, _bytes);
    }

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<float> source, Span<float> destination, int count)
    {
        int outputs = OutputCount;
        for (int i = 0; i < count; i++)
        {
            float value = source[i];
            int index = value >= 0 ? (int)Math.Min(Math.Floor(value + 0.5), _high) : 0;
            _palette.AsSpan(index * outputs, outputs).CopyTo(destination.Slice(i * outputs, outputs));
        }
    }

    /// <inheritdoc/>
    /// <remarks>Here a byte is the index itself (Table 88: the default Decode of an Indexed image is [0 2^bpc − 1]).</remarks>
    public override void Convert(ReadOnlySpan<byte> source, Span<byte> destination, int count)
    {
        int outputs = OutputCount;
        for (int i = 0; i < count; i++)
        {
            int index = Math.Min(source[i], _high);
            _bytes.AsSpan(index * outputs, outputs).CopyTo(destination.Slice(i * outputs, outputs));
        }
    }
}

/// <summary>A Separation or DeviceN space painted through its alternate: tints go through the tint transform.</summary>
/// <remarks>
/// ISO 32000-2 §8.6.6.4 and §8.6.6.5. Without a usable tint transform the tints are treated as subtractive ink: the largest tint t
/// gives gray 1 − t, RGB (1 − t) × 3, CMYK (0, 0, 0, t), and 0 in every other alternate. Outputs the transform does not give are 0.
/// </remarks>
internal sealed class TintPipeline : ColorPipeline
{
    private static long _nextId;

    private readonly PdfFunction? _function;
    private readonly ColorPipeline _alternate;
    private readonly PdfColorSpaceFamily _alternateFamily;

    // Identifies this pipeline to the per-thread memo without a reference that would keep it, and its document, alive.
    private readonly long _id = Interlocked.Increment(ref _nextId);

    public TintPipeline(int inputs, PdfFunction? function, PdfColorSpace alternate, ColorPipeline alternatePipeline)
        : base(Unit(inputs), alternatePipeline.OutputCount)
    {
        _function = function is { IsValid: true } && function.InputCount <= PdfColor.MaxComponents ? function : null;
        _alternate = alternatePipeline;
        _alternateFamily = alternate.Family;
    }

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<float> source, Span<float> destination, int count)
    {
        int inputs = InputCount;
        int m = _alternate.InputCount;
        int chunk = Math.Clamp(ScratchLength / Math.Max(inputs, m), 1, Chunk);
        Span<float> components = stackalloc float[ScratchLength];
        Span<float> input = stackalloc float[PdfColor.MaxComponents];
        Span<float> output = stackalloc float[PdfColor.MaxComponents];
        TintMemo memo = _function is null ? null! : TintMemo.For(_id, inputs, m);

        // One staleness check for the run, as a batch evaluation makes, rather than three per tint.
        CompiledFunction? compiled = _function?.Compiled;
        int k = compiled?.Evaluator.InputCount ?? 0;
        int produced = compiled is null ? 0 : Math.Min(compiled.Evaluator.OutputCount, m);
        for (int start = 0; start < count; start += chunk)
        {
            int n = Math.Min(chunk, count - start);
            Span<float> alternate = components[..(n * m)];
            for (int i = 0; i < n; i++)
            {
                ReadOnlySpan<float> tints = source.Slice((start + i) * inputs, inputs);
                Span<float> target = alternate.Slice(i * m, m);
                if (_function is { } function)
                {
                    // The function takes its own number of inputs (it clips them to its domain) and its outputs fill the alternate.
                    // Images repeat a few tints over many samples, so a tint seen before is looked up rather than evaluated again:
                    // the same function on the same inputs gives the same outputs, so the pixels do not change.
                    if (memo.TryGet(tints, target))
                    {
                        continue;
                    }

                    input[..k].Clear();
                    tints[..Math.Min(k, inputs)].CopyTo(input);
                    function.Evaluate(compiled!, input[..k], output);
                    target.Clear();
                    output[..produced].CopyTo(target);
                    memo.Add(tints, target);
                }
                else
                {
                    Subtractive(tints, target);
                }
            }

            _alternate.Convert(alternate, destination.Slice(start * OutputCount, n * OutputCount), n);
        }
    }

    private static ComponentRange[] Unit(int count)
    {
        var ranges = new ComponentRange[count];
        Array.Fill(ranges, new ComponentRange(0, 1));
        return ranges;
    }

    private void Subtractive(ReadOnlySpan<float> tints, Span<float> target)
    {
        float tint = 0;
        foreach (float value in tints)
        {
            tint = Math.Max(tint, Math.Clamp(value, 0, 1));
        }

        target.Clear();
        switch (_alternateFamily)
        {
            case PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.CalGray:
                target[0] = 1 - tint;
                break;
            case PdfColorSpaceFamily.DeviceRgb or PdfColorSpaceFamily.CalRgb:
                target[0] = target[1] = target[2] = 1 - tint;
                break;
            case PdfColorSpaceFamily.DeviceCmyk:
                target[3] = tint;
                break;
        }
    }
}

/// <summary>
/// The tint transform outputs a thread computed last, for one <see cref="TintPipeline"/> at a time: a direct-mapped table keyed by the
/// tints' bits (compared bit for bit, so −0 and 0 stay apart, as a function can tell them apart). Per thread, because a document's
/// pipelines are shared by concurrent renders; allocated once per thread and reused for every pipeline (switching pipelines starts a
/// new generation instead of clearing it). The pipeline is known by its number, so the table keeps no document alive.
/// </summary>
internal sealed class TintMemo
{
    private const int Entries = 1024;

    [ThreadStatic]
    private static TintMemo? _current;

    private readonly float[] _keys = new float[Entries * PdfColor.MaxComponents];
    private readonly float[] _values = new float[Entries * PdfColor.MaxComponents];
    private readonly int[] _generations = new int[Entries];
    private long _owner;
    private int _generation;
    private int _inputs;
    private int _outputs;

    /// <summary>Returns this thread's table, emptied if it last served another pipeline or shape.</summary>
    public static TintMemo For(long owner, int inputs, int outputs)
    {
        TintMemo memo = _current ??= new TintMemo();
        if (memo._owner != owner || memo._inputs != inputs || memo._outputs != outputs)
        {
            memo._owner = owner;
            memo._inputs = inputs;
            memo._outputs = outputs;
            if (++memo._generation == int.MaxValue)
            {
                Array.Clear(memo._generations);
                memo._generation = 1;
            }
        }

        return memo;
    }

    /// <summary>Copies the outputs recorded for exactly these tints into <paramref name="target"/>, if there are any.</summary>
    public bool TryGet(ReadOnlySpan<float> tints, Span<float> target)
    {
        int slot = Slot(tints);
        ReadOnlySpan<float> key = _keys.AsSpan(slot * PdfColor.MaxComponents, _inputs);
        if (_generations[slot] != _generation || !MemoryMarshal.Cast<float, uint>(tints).SequenceEqual(MemoryMarshal.Cast<float, uint>(key)))
        {
            return false;
        }

        _values.AsSpan(slot * PdfColor.MaxComponents, _outputs).CopyTo(target);
        return true;
    }

    /// <summary>Records the outputs of <paramref name="tints"/>, replacing whatever shared its slot.</summary>
    public void Add(ReadOnlySpan<float> tints, ReadOnlySpan<float> outputs)
    {
        int slot = Slot(tints);
        tints.CopyTo(_keys.AsSpan(slot * PdfColor.MaxComponents, _inputs));
        outputs[.._outputs].CopyTo(_values.AsSpan(slot * PdfColor.MaxComponents, _outputs));
        _generations[slot] = _generation;
    }

    private static int Slot(ReadOnlySpan<float> tints)
    {
        uint hash = 2166136261;
        foreach (float tint in tints)
        {
            hash = (hash ^ BitConverter.SingleToUInt32Bits(tint)) * 16777619;
        }

        return (int)((hash ^ (hash >> 15)) & (Entries - 1));
    }
}

/// <summary>Separation <c>All</c>: every colourant at the tint; on an additive device, 1 − tint on every component.</summary>
/// <remarks>ISO 32000-2 §8.6.6.4.</remarks>
internal sealed class AllColorantsPipeline(DeviceColorModel target, int outputs) : ColorPipeline([new ComponentRange(0, 1)], outputs)
{
    /// <inheritdoc/>
    public override int MaxImageReduction => ImageReductions.Any;

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<float> source, Span<float> destination, int count)
    {
        int outputs = OutputCount;
        for (int i = 0; i < count; i++)
        {
            float tint = (float)ColorMath.Clamp01(source[i]);
            destination.Slice(i * outputs, outputs).Fill(target == DeviceColorModel.Cmyk ? tint : 1 - tint);
        }
    }
}

/// <summary>Separation <c>None</c>, or DeviceN whose colourants are all <c>None</c>: nothing is painted.</summary>
/// <remarks>ISO 32000-2 §8.6.6.4 and §8.6.6.5. The colour written is no ink (white, or CMYK 0 0 0 0); painters check <see cref="PaintsNothing"/>.</remarks>
internal sealed class NoColorantPipeline(int inputs, DeviceColorModel target, int outputs) : ColorPipeline(Unit(inputs), outputs)
{
    /// <inheritdoc/>
    public override int MaxImageReduction => ImageReductions.Any;

    /// <inheritdoc/>
    public override bool PaintsNothing => true;

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<float> source, Span<float> destination, int count) =>
        destination[..(count * OutputCount)].Fill(target == DeviceColorModel.Cmyk ? 0 : 1);

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<byte> source, Span<byte> destination, int count) =>
        destination[..(count * OutputCount)].Fill(target == DeviceColorModel.Cmyk ? (byte)0 : (byte)255);

    private static ComponentRange[] Unit(int count)
    {
        var ranges = new ComponentRange[count];
        Array.Fill(ranges, new ComponentRange(0, 1));
        return ranges;
    }
}

/// <summary>A Pattern space without an underlying space: its colours have no components; the pattern itself paints (§8.7).</summary>
/// <remarks>ISO 32000-2 §8.6.6.2. The colour written is black.</remarks>
internal sealed class PatternPipeline(DeviceColorModel target, int outputs) : ColorPipeline([], outputs)
{
    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<float> source, Span<float> destination, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Black(destination.Slice(i * OutputCount, OutputCount));
        }
    }

    /// <inheritdoc/>
    public override void Convert(ReadOnlySpan<byte> source, Span<byte> destination, int count)
    {
        Span<float> black = stackalloc float[OutputCount];
        Black(black);
        for (int i = 0; i < count; i++)
        {
            ToBytes(black, destination.Slice(i * OutputCount, OutputCount));
        }
    }

    private void Black(Span<float> color)
    {
        color.Clear();
        if (target == DeviceColorModel.Cmyk)
        {
            color[3] = 1;
        }
    }
}
