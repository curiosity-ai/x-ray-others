using System.Runtime.InteropServices;
using XRay.Pdf.Filters.Dct;
using XRay.Pdf.Filters.Jpx;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Images;
using XRay.Pdf.Rendering;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Simd;

/// <summary>
/// Every kernel that reads or writes through a <see langword="ref"/>, on buffers that end at, and then start after, a page the
/// process may not access: at every length from 0 to 130 no kernel touches an element outside its spans, reads included, which the
/// guard bytes of <see cref="SimdKernelAssert"/> cannot see (a failure ends the test process), and the vector path gives the scalar
/// path's bytes. In the <see cref="SimdKernelAssert.Category"/> category, which CI reruns with hardware intrinsics off.
/// </summary>
[Trait("Category", SimdKernelAssert.Category)]
public sealed class GuardedKernelTests
{
    private const int MaxItems = 130;

    private static readonly byte[] Bytes = SimdKernelAssert.RandomBytes(16 * (MaxItems + 1), seed: 9101);

    /// <summary>Runs one path of a kernel on <paramref name="n"/> items, on buffers it places in <paramref name="pages"/>.</summary>
    private delegate void Kernel(GuardedPages pages, int n, bool vector);

    private static Dictionary<string, Kernel> Kernels { get; } = new()
    {
        ["Lift53Low"] = static (p, n, v) => Pick<int>(v, JpxLifting.Lift53LowVector, JpxLifting.Lift53LowScalar)(p.Place(Data<int>(n)), p.Place(Data<int>(n, 1)), p.Place(Data<int>(n, 2))),
        ["Lift53High"] = static (p, n, v) => Pick<int>(v, JpxLifting.Lift53HighVector, JpxLifting.Lift53HighScalar)(p.Place(Data<int>(n)), p.Place(Data<int>(n, 1)), p.Place(Data<int>(n, 2))),
        ["Lift97"] = static (p, n, v) =>
        {
            Span<float> target = p.Place<float>(Floats(n));
            Span<float> left = p.Place<float>(Floats(n, 1));
            Span<float> right = p.Place<float>(Floats(n, 2));
            if (v)
            {
                JpxLifting.Lift97Vector(target, left, right, -0.44f);
            }
            else
            {
                JpxLifting.Lift97Scalar(target, left, right, -0.44f);
            }
        },
        ["Scale97"] = static (p, n, v) =>
        {
            Span<float> target = p.Place<float>(Floats(n));
            if (v)
            {
                JpxLifting.Scale97Vector(target, 1.23f);
            }
            else
            {
                JpxLifting.Scale97Scalar(target, 1.23f);
            }
        },
        ["Interleave, as many of both"] = static (p, n, v) => Interleave(p, n, n, v),
        ["Interleave, one more even"] = static (p, n, v) => Interleave(p, n + 1, n, v),
        ["InverseRct"] = static (p, n, v) =>
        {
            Span<int> c0 = p.Place(Data<int>(n));
            Span<int> c1 = p.Place(Data<int>(n, 1));
            Span<int> c2 = p.Place(Data<int>(n, 2));
            if (v)
            {
                JpxLifting.InverseRctVector(c0, c1, c2);
            }
            else
            {
                JpxLifting.InverseRctScalar(c0, c1, c2);
            }
        },
        ["InverseIct"] = static (p, n, v) =>
        {
            Span<float> c0 = p.Place<float>(Floats(n));
            Span<float> c1 = p.Place<float>(Floats(n, 1));
            Span<float> c2 = p.Place<float>(Floats(n, 2));
            if (v)
            {
                JpxLifting.InverseIctVector(c0, c1, c2);
            }
            else
            {
                JpxLifting.InverseIctScalar(c0, c1, c2);
            }
        },
        ["Shift"] = static (p, n, v) =>
        {
            Span<int> source = p.Place(Data<int>(n));
            Span<ushort> target = p.Place(Data<ushort>(n, 1));
            if (v)
            {
                JpxLevelShift.ShiftVector(source, target, 128, 255);
            }
            else
            {
                JpxLevelShift.ShiftScalar(source, target, 128, 255);
            }
        },
        ["RoundShift"] = static (p, n, v) =>
        {
            Span<float> source = p.Place<float>(Floats(n));
            Span<ushort> target = p.Place(Data<ushort>(n, 1));
            if (v)
            {
                JpxLevelShift.RoundShiftVector(source, target, 128, 255);
            }
            else
            {
                JpxLevelShift.RoundShiftScalar(source, target, 128, 255);
            }
        },
        ["YccToRgb"] = static (p, n, v) => Planes(v, JpegColor.YccToRgbVector, JpegColor.YccToRgbScalar)(p.Place(Data<byte>(n)), p.Place(Data<byte>(n, 1)), p.Place(Data<byte>(n, 2)), p.Place(Data<byte>(3 * n, 3))),
        ["YcckToCmyk"] = static (p, n, v) =>
        {
            Span<byte> y = p.Place(Data<byte>(n));
            Span<byte> cb = p.Place(Data<byte>(n, 1));
            Span<byte> cr = p.Place(Data<byte>(n, 2));
            Span<byte> k = p.Place(Data<byte>(n, 3));
            Span<byte> cmyk = p.Place(Data<byte>(4 * n));
            if (v)
            {
                JpegColor.YcckToCmykVector(y, cb, cr, k, cmyk);
            }
            else
            {
                JpegColor.YcckToCmykScalar(y, cb, cr, k, cmyk);
            }
        },
        ["InverseDct, stride 8 to 138"] = static (p, n, v) =>
        {
            Span<short> coefficients = p.Place(Coefficients(n));
            Span<int> quantization = p.Place<int>([.. Bytes.AsSpan(n, 64).ToArray().Select(static b => 1 + (b & 31))]);
            Span<byte> output = p.Place(new byte[(7 * (n + 8)) + 8].AsSpan());
            if (v)
            {
                InverseDct.TransformVector(coefficients, quantization, output, n + 8);
            }
            else
            {
                InverseDct.TransformScalar(coefficients, quantization, output, n + 8);
            }
        },
        ["CMYK characterization"] = static (p, n, v) =>
        {
            Span<float> cmyk = p.Place<float>([.. Data<byte>(4 * n).ToArray().Select(static b => (b / 200f) - 0.1f)]);
            Span<float> rgb = p.Place(new float[3 * n].AsSpan());
            if (v)
            {
                CmykCharacterization.ToRgbRowVector(cmyk, rgb);
            }
            else
            {
                CmykCharacterization.ToRgbRowScalar(cmyk, rgb);
            }
        },
        ["Gray expansion"] = static (p, n, v) =>
        {
            Span<byte> gray = p.Place(Data<byte>(n));
            Span<byte> rgb = p.Place(Data<byte>(3 * n, 1));
            if (v)
            {
                GrayExpansion.ToRgbVector(gray, rgb);
            }
            else
            {
                GrayExpansion.ToRgbScalar(gray, rgb);
            }
        },
        ["PackBgra"] = static (p, n, v) => Pick(v, PixelPacking.PackBgraVector, PixelPacking.PackBgraScalar, p, n, alpha: true),
        ["PackBgra, opaque"] = static (p, n, v) => Pick(v, PixelPacking.PackBgraVector, PixelPacking.PackBgraScalar, p, n, alpha: false),
        ["PackRgba"] = static (p, n, v) => Pick(v, PixelPacking.PackRgbaVector, PixelPacking.PackRgbaScalar, p, n, alpha: true),
        ["PackRgba, opaque"] = static (p, n, v) => Pick(v, PixelPacking.PackRgbaVector, PixelPacking.PackRgbaScalar, p, n, alpha: false),
        ["MaxChannelDifference"] = static (p, n, v) =>
        {
            Span<byte> first = p.Place(Data<byte>(4 * n));
            Span<byte> second = p.Place(Data<byte>(4 * n, 1));
            Span<byte> differences = p.Place(Data<byte>(n, 2));
            if (v)
            {
                PixelDifference.MaxChannelDifferenceVector(first, second, differences);
            }
            else
            {
                PixelDifference.MaxChannelDifferenceScalar(first, second, differences);
            }
        },
        ["OverRow"] = static (p, n, v) =>
        {
            foreach (int coverage in (ReadOnlySpan<int>)[0, 97, 255])
            {
                p.Clear();
                Span<uint> source = p.Place(Premultiplied(n));
                Span<uint> target = p.Place(Premultiplied(n, 1));
                if (v)
                {
                    CompositingRows.OverRowVector(source, target, coverage);
                }
                else
                {
                    CompositingRows.OverRowScalar(source, target, coverage);
                }
            }
        },
        ["FillRow"] = static (p, n, v) =>
        {
            Span<uint> target = p.Place(Premultiplied(n));
            if (v)
            {
                CompositingRows.FillRowVector(target, 0x80402010, 97);
            }
            else
            {
                CompositingRows.FillRowScalar(target, 0x80402010, 97);
            }
        },
        ["MixRow"] = static (p, n, v) =>
        {
            Span<uint> target = p.Place(Premultiplied(n));
            Span<uint> to = p.Place(Premultiplied(n, 1));
            if (v)
            {
                CompositingRows.MixRowVector(target, to, 97);
            }
            else
            {
                CompositingRows.MixRowScalar(target, to, 97);
            }
        },
        ["KnockOutRow"] = static (p, n, v) =>
        {
            Span<uint> previous = p.Place(Premultiplied(n));
            Span<uint> composited = p.Place(Premultiplied(n, 1));
            Span<uint> backdrop = p.Place(Premultiplied(n, 2));
            if (v)
            {
                CompositingRows.KnockOutRowVector(previous, composited, backdrop, 97);
            }
            else
            {
                CompositingRows.KnockOutRowScalar(previous, composited, backdrop, 97);
            }
        },
        ["RemoveBackdropRow"] = static (p, n, v) =>
        {
            Span<uint> complete = p.Place(Premultiplied(n));
            Span<uint> backdrop = p.Place(Premultiplied(n, 1));
            Span<byte> alpha = p.Place(Data<byte>(n, 2));
            Span<uint> destination = p.Place(Premultiplied(n, 3));
            if (v)
            {
                CompositingRows.RemoveBackdropRowVector(complete, backdrop, alpha, destination);
            }
            else
            {
                CompositingRows.RemoveBackdropRowScalar(complete, backdrop, alpha, destination);
            }
        },
        ["ScaleRow"] = static (p, n, v) =>
        {
            Span<byte> source = p.Place(Data<byte>(n));
            Span<byte> target = p.Place(Data<byte>(n, 1));
            if (v)
            {
                CompositingRows.ScaleRowVector(source, target, 97);
            }
            else
            {
                CompositingRows.ScaleRowScalar(source, target, 97);
            }
        },
        ["BoxFilter"] = static (p, n, v) =>
        {
            // One pixel of n columns and two rows, then a run of n pixels of two columns each; the last sample is the image's last.
            Span<uint> pixels = p.Place(Premultiplied(2 * (n + 1)));
            Span<int> rows = p.Place<int>([0, n + 1]);
            Span<double> rowWeights = p.Place<double>([0.75, 0.5]);
            Span<int> columns = p.Place<int>([.. Enumerable.Range(1, n)]);
            Span<double> weights = p.Place<double>([.. Enumerable.Range(1, n).Select(static i => i / 256.0)]);
            Span<uint> average = p.Place<uint>([0]);
            Span<int> starts = p.Place<int>([.. Enumerable.Range(0, n + 1).Select(static i => 2 * i)]);
            Span<int> pairs = p.Place<int>([.. Enumerable.Range(0, 2 * n).Select(static i => (i / 2) + (i % 2))]);
            Span<double> pairWeights = p.Place<double>([.. Enumerable.Range(0, 2 * n).Select(static i => (i % 5) + 0.5)]);
            Span<uint> averages = p.Place<uint>(new uint[n]);
            _ = v
                ? BoxFilter.AverageVector(pixels, rows, rowWeights, columns, weights, out average[0])
                : BoxFilter.AverageScalar(pixels, rows, rowWeights, columns, weights, out average[0]);
            int averaged = v
                ? BoxFilter.AverageRunVector(pixels, rows, rowWeights, starts, pairs, pairWeights, averages)
                : BoxFilter.AverageRunScalar(pixels, rows, rowWeights, starts, pairs, pairWeights, averages);
            Assert.Equal(n, averaged);
        },
    };

    public static TheoryData<string> Names() => [.. Kernels.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void No_kernel_touches_an_element_outside_its_buffers(string name)
    {
        Assert.SkipUnless(GuardedPages.IsSupported, "Needs mmap in a 64-bit process.");
        Kernel kernel = Kernels[name];
        using var pages = new GuardedPages(buffers: 10, bytes: 8 * 2 * (MaxItems + 1));
        foreach (bool atEnd in (ReadOnlySpan<bool>)[true, false])
        {
            pages.AtEnd = atEnd;
            for (int n = 0; n <= MaxItems; n++)
            {
                pages.Clear();
                kernel(pages, n, vector: false);
                byte[] expected = pages.Snapshot();
                pages.Clear();
                kernel(pages, n, vector: true);
                Assert.Equal(expected, pages.Snapshot());
            }
        }
    }

    private delegate void Lift<T>(Span<T> target, ReadOnlySpan<T> left, ReadOnlySpan<T> right);

    private delegate void Pack(ReadOnlySpan<byte> rgb, ReadOnlySpan<byte> alpha, Span<byte> target);

    private delegate void PlanesToRgb(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> rgb);

    private static Lift<T> Pick<T>(bool vector, Lift<T> vectorPath, Lift<T> scalarPath) => vector ? vectorPath : scalarPath;

    private static PlanesToRgb Planes(bool vector, PlanesToRgb vectorPath, PlanesToRgb scalarPath) => vector ? vectorPath : scalarPath;

    private static void Pick(bool vector, Pack vectorPath, Pack scalarPath, GuardedPages pages, int n, bool alpha) =>
        (vector ? vectorPath : scalarPath)(pages.Place(Data<byte>(3 * n)), alpha ? pages.Place(Data<byte>(n, 1)) : [], pages.Place(Data<byte>(4 * n, 2)));

    private static void Interleave(GuardedPages pages, int evens, int odds, bool vector)
    {
        Span<int> even = pages.Place(Data<int>(evens));
        Span<int> odd = pages.Place(Data<int>(odds, 1));
        Span<int> target = pages.Place(Data<int>(evens + odds, 2));
        if (vector)
        {
            JpxLifting.InterleaveVector(even, odd, target);
        }
        else
        {
            JpxLifting.InterleaveScalar(even, odd, target);
        }
    }

    /// <summary>Random elements; each <paramref name="variant"/> starts elsewhere in the random bytes.</summary>
    private static ReadOnlySpan<T> Data<T>(int count, int variant = 0)
        where T : unmanaged => MemoryMarshal.Cast<byte, T>(Bytes.AsSpan(8 * variant))[..count];

    private static float[] Floats(int count, int variant = 0) => [.. Data<short>(count, variant).ToArray().Select(static s => s / 64f)];

    /// <summary>Random pixels whose colors do not exceed their alpha.</summary>
    private static ReadOnlySpan<uint> Premultiplied(int count, int variant = 0)
    {
        uint[] pixels = Data<uint>(count, variant).ToArray();
        for (int i = 0; i < pixels.Length; i++)
        {
            uint alpha = pixels[i] >> 24;
            pixels[i] = (alpha << 24) | (((pixels[i] >> 16) & 0xFF) * alpha / 255 << 16) | (((pixels[i] >> 8) & 0xFF) * alpha / 255 << 8) | ((pixels[i] & 0xFF) * alpha / 255);
        }

        return pixels;
    }

    private static ReadOnlySpan<short> Coefficients(int n)
    {
        short[] block = new short[64];
        for (int i = 0; i < 64; i += 1 + (n % 5))
        {
            block[i] = (short)((sbyte)Bytes[n + i] / (1 + (i / 8)));
        }

        return block;
    }
}
