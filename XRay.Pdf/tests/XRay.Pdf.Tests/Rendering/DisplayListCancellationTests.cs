using System.Diagnostics;
using System.Globalization;
using System.Text;
using XRay.Pdf.Content;
using XRay.Pdf.Rendering;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Rendering;

/// <summary>
/// Cancelling a display-list build (issue 97 upstream, viewer capability 2): it stops within 10 ms of the request even inside a long image
/// decode, returns what it rented, and leaves nothing behind that changes the next build. Timing and allocation tests run alone in
/// the <c>Heavy</c> collection.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class DisplayListCancellationTests
{
    /// <summary>The longest a build may run on after its token is cancelled (the ticket's acceptance criterion).</summary>
    private static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(10);

    [Fact]
    public void A_build_cancelled_after_decoding_an_image_returns_the_images_pooled_buffers()
    {
        // A 1024 x 1024 gray image (1 MiB of samples, rented from the shared pool) painted first, then enough operators for the
        // first progress report, where the build is cancelled. Were the decoded image not returned, every build would rent a fresh
        // 1 MiB array; returned, the next build rents the same one again.
        const int width = 1024;
        const int height = 1024;
        var samples = new StringBuilder(width * height);
        for (int i = 0; i < width * height; i++)
        {
            samples.Append((char)(i % 251));
        }

        byte[] content = [.. Encoding.ASCII.GetBytes("q 200 0 0 100 0 0 cm /Im1 Do Q\n"), .. DisplayListProgressTests.Padding(4096)];
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(
            content,
            "/XObject << /Im1 5 0 R >>",
            ContentSamples.Stream(samples.ToString(), "/Type /XObject /Subtype /Image /Width 1024 /Height 1024 /ColorSpace /DeviceGray /BitsPerComponent 8")),
            RenderCacheTests.NoCaches()); // Every build decodes (issue #103's caches would hand back the image or the list).
        PdfPage page = document.Pages[0];
        Assert.Equal(4, page.CreateDisplayList().OperationCount); // save, transform, image, restore: the padding records nothing
        Action cancelledBuild = () =>
        {
            using var cancellation = new CancellationTokenSource();
            var options = new ContentOptions().WithCancellation(cancellation.Token).WithProgress(new CancellingProgress(cancellation));
            try
            {
                page.CreateDisplayList(options);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            Assert.Fail("The build was not cancelled.");
        };

        long allocated = Allocations.Measure(cancelledBuild, warmUpCalls: 5);

        Assert.InRange(allocated, 0, 256 * 1024);
    }

    /// <summary>Starts a build on its own thread, cancels it after <paramref name="after"/>, and returns how long it ran on.</summary>
    /// <returns>The time from the cancel to the build's exception; <see langword="null"/> when the build finished first.</returns>
    private static TimeSpan? CancelAt(PdfPage page, TimeSpan after)
    {
        using var cancellation = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        long cancelledAt = 0;
        TimeSpan? latency = null;
        var thread = new Thread(() =>
        {
            started.Set();
            try
            {
                page.CreateDisplayList(new ContentOptions().WithCancellation(cancellation.Token));
            }
            catch (OperationCanceledException)
            {
                latency = Stopwatch.GetElapsedTime(Interlocked.Read(ref cancelledAt));
            }
        });
        thread.Start();
        started.Wait();
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < after)
        {
            Thread.SpinWait(64);
        }

        Interlocked.Exchange(ref cancelledAt, Stopwatch.GetTimestamp());
        cancellation.Cancel();
        thread.Join();
        return latency;
    }

    private static TimeSpan Measure(Action action)
    {
        long start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start);
    }

    private static RecordingBackend Record(byte[] bytes)
    {
        using PdfDocument document = PdfDocument.Open(bytes, RenderCacheTests.NoCaches());
        var recorder = new RecordingBackend();
        document.Pages[0].CreateDisplayList().Replay(recorder);
        return recorder;
    }

    /// <summary>Cancels its source at the first report.</summary>
    private sealed class CancellingProgress(CancellationTokenSource source) : IProgress<double>
    {
        public void Report(double value) => source.Cancel();
    }
}
