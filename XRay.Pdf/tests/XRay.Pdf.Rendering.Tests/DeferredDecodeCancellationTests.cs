using System.Text;
using XRay.Pdf.TestSupport;
using Microsoft.Extensions.Logging;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Issue 362 upstream with viewer capability 2: an image a display list keeps encoded is decoded when it is drawn, with the render's token,
/// so a decode cancelled part-way stops within 10 ms (the DCT decoder checks the token every MCU row), keeps nothing, and the next
/// request decodes the image again. The rasterizer hands its render's token to the decode.
/// </summary>
/// <remarks>
/// <para>
/// No clock is read. The test used to cancel a decode running on another thread after a measured delay and bound how
/// long it ran on, in wall-clock time. On a loaded runner the decoding thread is descheduled for longer than any bound that still
/// says something about the decoder (12.2 ms on a macOS runner, best of five attempts, against 10 ms; 20 to 40 ms on a busy
/// machine), and so is the cancelling thread, past the end of the decode. What makes the 10 ms hold is counted instead, in the
/// decoder's own units:
/// </para>
/// <list type="bullet">
/// <item>
/// A decode cancelled between two MCU rows runs no further row. The cancellation is requested from inside the decode, on its own
/// thread, at a known row: the data has a deviation there, which the decoder reports to the document's logger the moment it reads
/// it, and the logger cancels the token. A second deviation one row later is reported only if the decoder goes on to that row.
/// One MCU row is a 394th of the decode of the 2550 x 3150 catalogue photograph, which takes tens of milliseconds. A decoder that
/// checked the token every 64 rows instead fails this test, at every reduction.
/// </item>
/// <item>
/// A decode of that photograph stopped at each eighth of its MCU rows (decoded so far in slices of one row,
/// <see cref="DisplayImage.ContinueDecode"/>) and then asked for with a cancelled token throws, keeps none of the rows it had, and
/// decodes whole on the next request.
/// </item>
/// </list>
/// </remarks>
[Collection(HeavyTestCollection.Name)]
public sealed class DeferredDecodeCancellationTests
{
    // The damaged image: 1024 x 1024 mid-grey, 128 MCU rows of 128 blocks, one restart interval per row.
    private const int Side = 1024;
    private const int McuRows = Side / 8;
    private const int ExtraneousRow = 40;
    private const string Extraneous = "DctExtraneousData";
    private const string RestartInvalid = "DctRestartInvalid";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_deferred_decode_cancelled_part_way_stops_and_keeps_nothing(int reduction)
    {
        // The 2550 x 3150 catalogue photograph: a decode takes tens of milliseconds.
        using PdfDocument document = PdfDocument.Open(CatalogueSamples.Cover(), new PdfOptions().WithImageCacheBudget(0).WithDisplayListCacheBudget(0));
        PdfPage page = document.Pages[0];
        int slices = Slices(Image(page), reduction);
        Assert.True(slices >= (3150 + 7) / 8, $"The decode took {slices} slices: it does not pause every one of its 394 MCU rows.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        for (int point = 1; point < 8; point++)
        {
            DisplayImage image = Image(page);
            int decoded = slices * point / 8;
            for (int slice = 0; slice < decoded; slice++)
            {
                Assert.False(image.ContinueDecode(reduction, TimeSpan.Zero, Token), $"The decode finished after {slice + 1} of {slices} slices.");
            }

            Assert.Throws<OperationCanceledException>(() => image.GetSamplesAt(reduction, cancellation.Token));

            // Nothing is kept: the next decode takes every slice again. A cancelled decode is not a failure either: it delivers samples.
            Assert.Equal(slices, Slices(image, reduction));
            Assert.NotNull(image.GetSamplesAt(reduction, Token));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_deferred_decode_cancelled_inside_an_MCU_row_stops_before_the_next_row(int reduction)
    {
        // Extra bytes end the interval of MCU row 39, which the decoder reports as it starts row 40; the marker that ends row 40 is
        // out of sequence, which it reports as it starts row 41.
        byte[] file = Page(RestartJpeg(extraneousBefore: ExtraneousRow, outOfSequenceBefore: ExtraneousRow + 1));

        // Left alone, the decode reports both, in that order: the second deviation is there to be found.
        int slices;
        using (var log = new DiagnosticLog())
        using (PdfDocument document = Open(file, log))
        {
            DisplayImage image = Image(document.Pages[0]);
            Assert.Empty(log.Codes);
            slices = Slices(image, reduction);
            Assert.True(slices >= McuRows, $"The decode took {slices} slices: it does not pause every MCU row.");
            Assert.NotNull(image.GetSamplesAt(reduction, Token));
            Assert.Equal([Extraneous, RestartInvalid], log.Codes);
        }

        // Cancelled when the first is reported, inside row 40, it stops at the token check before row 41 and never reads its marker.
        using (var log = new DiagnosticLog())
        using (var cancellation = new CancellationTokenSource())
        using (PdfDocument document = Open(file, log))
        {
            DisplayImage image = Image(document.Pages[0]);
            log.Reported = code =>
            {
                if (code == Extraneous)
                {
                    cancellation.Cancel();
                }
            };

            Assert.Throws<OperationCanceledException>(() => image.GetSamplesAt(reduction, cancellation.Token));
            Assert.Equal([Extraneous], log.Codes);

            // Nothing is kept, and a cancelled decode is not a failure: the next request decodes the image from its first row, in
            // as many slices as a decode nobody cancelled, and now reads the marker (the document records a deviation once, so the
            // first one is not logged again).
            log.Reported = null;
            Assert.Equal(slices, Slices(image, reduction));
            Assert.NotNull(image.GetSamplesAt(reduction, Token));
            Assert.Equal([Extraneous, RestartInvalid], log.Codes);
        }
    }

    private static PdfDocument Open(byte[] file, DiagnosticLog log) =>
        PdfDocument.Open(file, new PdfOptions().WithImageCacheBudget(0).WithDisplayListCacheBudget(0).UseLoggerFactory(log));

    private static DisplayImage Image(PdfPage page)
    {
        var recorder = new RecordingBackend();
        page.CreateDisplayList().Replay(recorder);
        return Assert.Single(recorder.Images).Image;
    }

    /// <summary>Finishes the image's decode one unit of work at a time (an MCU row), and returns how many calls that took.</summary>
    private static int Slices(DisplayImage image, int reduction)
    {
        int slices = 1;
        while (!image.ContinueDecode(reduction, TimeSpan.Zero, Token))
        {
            slices++;
        }

        return slices;
    }

    private static byte[] Page(byte[] jpeg) => ContentSamples.OnePage(
        Encoding.ASCII.GetBytes("q 512 0 0 512 50 100 cm /Im0 Do Q"),
        "/XObject << /Im0 5 0 R >>",
        ContentSamples.Stream(
            Encoding.Latin1.GetString(jpeg),
            FormattableString.Invariant($"/Type /XObject /Subtype /Image /Filter /DCTDecode /Width {Side} /Height {Side} /ColorSpace /DeviceGray /BitsPerComponent 8")));

    /// <summary>
    /// A baseline grayscale JPEG (ITU-T T.81) of <see cref="Side"/> by <see cref="Side"/> mid-grey samples with a restart interval of
    /// one MCU row. Every block is a zero DC difference and an end of block, one bit each in its Huffman tables, so an interval is
    /// 32 zero bytes. Two extra bytes end the interval before MCU row <paramref name="extraneousBefore"/>, and the restart marker
    /// before MCU row <paramref name="outOfSequenceBefore"/> is four ahead of its place in the sequence (T.81 E.1.4).
    /// </summary>
    private static byte[] RestartJpeg(int extraneousBefore, int outOfSequenceBefore)
    {
        var jpeg = new List<byte> { 0xFF, 0xD8 };

        // DQT: table 0, 8-bit, every step 1.
        jpeg.AddRange([0xFF, 0xDB, 0x00, 0x43, 0x00]);
        jpeg.AddRange(Enumerable.Repeat((byte)1, 64));

        // SOF0: 8-bit samples, one component with table 0.
        jpeg.AddRange([0xFF, 0xC0, 0x00, 0x0B, 0x08, Side >> 8, Side & 0xFF, Side >> 8, Side & 0xFF, 0x01, 0x01, 0x11, 0x00]);

        // DHT: DC table 0 and AC table 0, each a 1-bit code for 0 (a zero difference; end of block) and a 2-bit code for 1.
        foreach (byte table in (byte[])[0x00, 0x10])
        {
            jpeg.AddRange([0xFF, 0xC4, 0x00, 0x15, table, 1, 1]);
            jpeg.AddRange(new byte[14]);
            jpeg.AddRange([0x00, 0x01]);
        }

        // DRI: an interval of one MCU row; SOS: the one component, the whole spectrum.
        jpeg.AddRange([0xFF, 0xDD, 0x00, 0x04, 0x00, Side / 8]);
        jpeg.AddRange([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00]);
        for (int row = 0; row < McuRows; row++)
        {
            if (row > 0)
            {
                int marker = (row - 1 + (row == outOfSequenceBefore ? 4 : 0)) % 8;
                jpeg.AddRange([0xFF, (byte)(0xD0 + marker)]);
            }

            jpeg.AddRange(new byte[Side / 8 * 2 / 8]);
            if (row + 1 == extraneousBefore)
            {
                jpeg.AddRange([0x00, 0x00]);
            }
        }

        jpeg.AddRange([0xFF, 0xD9]);
        return [.. jpeg];
    }

    /// <summary>The document's logger: keeps the code of every diagnostic the document records, and tells <see cref="Reported"/> on the thread that recorded it.</summary>
    private sealed class DiagnosticLog : ILoggerFactory, ILogger
    {
        private readonly List<string> _codes = [];

        public Action<string>? Reported { get; set; }

        public IReadOnlyList<string> Codes
        {
            get
            {
                lock (_codes)
                {
                    return [.. _codes];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is not IEnumerable<KeyValuePair<string, object?>> values || values.FirstOrDefault(static value => value.Key == "Code").Value is not string code)
            {
                return;
            }

            lock (_codes)
            {
                _codes.Add(code);
            }

            Reported?.Invoke(code);
        }
    }
}
