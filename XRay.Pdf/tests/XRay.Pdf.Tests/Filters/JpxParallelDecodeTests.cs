using System.Buffers;
using XRay.Pdf.Filters;
using XRay.Pdf.Filters.Jpx;
using XRay.Pdf.Images;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Filters;

/// <summary>
/// Issue 505 upstream: on native builds the code-blocks of a tile-component (ITU-T T.800 Annex D) are decoded on several threads. Every
/// vector, intact and with corrupted code-block data, decodes to the same samples and the same diagnostics, in the same order, on
/// one thread and on many (one thread per code-block sample forces the parallel path on these small images).
/// </summary>
public sealed class JpxParallelDecodeTests
{
    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (JpxVector vector in JpxSamples.Vectors)
        {
            data.Add(vector.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_vector_decodes_the_same_on_one_thread_and_on_many(string name)
    {
        byte[] data = JpxSamples.Vector(name).Data;
        byte[] corrupted = [.. data];
        for (int i = corrupted.Length / 2; i < corrupted.Length - 2; i += 7)
        {
            corrupted[i] ^= 0x5A;
        }

        foreach (byte[] input in (byte[][])[data, corrupted])
        {
            for (int reduction = 0; reduction <= 2; reduction++)
            {
                (int[]? serial, string[] serialDiagnostics) = Decode(input, reduction, samplesPerThread: long.MaxValue);
                for (int run = 0; run < 3; run++)
                {
                    (int[]? parallel, string[] parallelDiagnostics) = Decode(input, reduction, samplesPerThread: 1);
                    Assert.Equal(serial, parallel);
                    Assert.Equal(serialDiagnostics, parallelDiagnostics);
                }
            }
        }
    }

    [Fact]
    public void Small_images_stay_on_one_thread_and_browser_builds_never_use_threads()
    {
        Assert.InRange(JpxBlockJob.MaxThreads, 1, 8);
        Assert.Equal(!OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi() && Environment.ProcessorCount > 1, JpxBlockJob.Enabled);
        Assert.Equal(1 << 16, JpxBlockJob.SamplesPerThread);
    }

    [Fact]
    public void An_interrupt_of_the_decoding_thread_does_not_leave_helpers_decoding()
    {
        (byte[] Data, int[]? Samples)[] vectors = [.. JpxSamples.Vectors.Select(static v => (v.Data, Decode(v.Data, 0, samplesPerThread: long.MaxValue).Samples))];
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            for (int run = 0; run < 2_000 && failure is null; run++)
            {
                (byte[] data, int[]? expected) = vectors[run % vectors.Length];
                Thread.CurrentThread.Interrupt();
                failure = Record.Exception(() => Assert.Equal(expected, Decode(data, 0, samplesPerThread: 1).Samples));

                if (failure is ThreadInterruptedException && failure.StackTrace?.Contains(nameof(JpxBlockJob), StringComparison.Ordinal) == false)
                {
                    // Not the job's wait: the array pool waits for its own locks when other tests use it at the same time.
                    failure = null;
                    continue;
                }

                // Whether or not the decode waited, the interrupt is still there for the caller's next wait.
                failure ??= Record.Exception(static () => Assert.Throws<ThreadInterruptedException>(static () => Thread.Sleep(Timeout.Infinite)));
            }
        });
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void A_code_block_too_long_to_join_leaves_its_buffer_with_the_decoder()
    {
        // Two chunks that claim more bytes than an array can hold: the buffer of the last code-block must not be in the pool, for
        // someone else to rent, while the decoder still holds it.
        JpxChunk[] chunks = [new JpxChunk { Next = 1 }, new JpxChunk { Next = -1 }];
        byte[] joined = ArrayPool<byte>.Shared.Rent(16);
        byte[] held = joined;
        JpxSegment[] segments = new JpxSegment[2];
        Assert.Throws<OutOfMemoryException>(() => { JpxTileDecoder.Join(chunks, 0, int.MaxValue, [], ref joined, ref segments, out _); });
        Assert.Same(held, joined);
        Assert.NotSame(held, ArrayPool<byte>.Shared.Rent(16));
    }

    private static (int[]? Samples, string[] Diagnostics) Decode(byte[] data, int reduction, long samplesPerThread)
    {
        JpxBlockJob.SamplesPerThreadOverride = samplesPerThread;
        try
        {
            var context = new FilterContext();
            using DecodedImage? image = new JpxDecodeFilter().DecodeImage(data, new ImageFilterContext(context) { Reduction = reduction });
            return (image is null ? null : JpxTesting.Raw(image), [.. context.Diagnostics.Select(static d => $"{d.Code}: {d.Message}")]);
        }
        finally
        {
            JpxBlockJob.SamplesPerThreadOverride = 0;
        }
    }
}
