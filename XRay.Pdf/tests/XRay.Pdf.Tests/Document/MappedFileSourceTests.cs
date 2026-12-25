using XRay.Pdf.IO;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Document;

/// <summary>
/// The memory a mapped file's windows point at: readable while a window is in use, whatever disposes the source meanwhile, never
/// read once it is unmapped, and never past the mapping. Each of these ended the process with an access violation.
/// </summary>
public sealed class MappedFileSourceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "xray-pdf-mapped-" + Path.GetRandomFileName());

    public MappedFileSourceTests() => File.WriteAllBytes(_path, [.. Enumerable.Range(0, 3 * Environment.SystemPageSize).Select(static i => (byte)(i % 251))]);

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void A_held_window_outlives_any_number_of_disposals_of_its_source()
    {
        PdfSource source = PdfSource.FromFile(_path);
        ReadOnlyMemory<byte> window;
        using (source.HoldWindows())
        {
            window = source.GetWindow(250);
            source.Dispose();
            source.Dispose();
            source.Dispose();
            Assert.Equal(250, window.Span[0]);
            Assert.Equal((byte)(((3 * Environment.SystemPageSize) - 1) % 251), window.Span[^1]);
        }

        Assert.Throws<ObjectDisposedException>(() => window.Span[0]);
        Assert.Throws<ObjectDisposedException>(() => window.Pin());
        Assert.Throws<ObjectDisposedException>(() => source.HoldWindows());
        Assert.Throws<ObjectDisposedException>(() => source.GetWindow(0));
    }

    [Fact]
    public void An_update_appended_to_a_mapped_file_holds_the_file_too()
    {
        PdfSource source = AppendedSource.Append(PdfSource.FromFile(_path), "update"u8.ToArray());
        using (source.HoldWindows())
        {
            ReadOnlyMemory<byte> window = source.GetWindow(1);
            source.Dispose();
            Assert.Equal(1, window.Span[0]);
        }
    }

    [Fact]
    public void A_file_cut_between_reading_its_length_and_mapping_it_ends_at_the_mapping()
    {
        using var file = new ShrunkenFile(_path, 1 << 20);
        using PdfSource source = PdfSource.FromStream(file, long.MaxValue);
        Assert.Equal(3 * Environment.SystemPageSize, source.Length);
        Assert.Equal(source.Length, source.GetWindow(0).Length);
        Assert.Equal(0, source.Read(1 << 19, new byte[16]));
    }

    [Fact]
    public void Disposing_a_document_while_threads_parse_it_throws_in_them_and_never_faults()
    {
        File.WriteAllBytes(_path, File.ReadAllBytes(Path.Combine(CorpusLocator.CorpusDirectory, "text-lines-rotated.pdf")));
        for (int round = 0; round < 60; round++)
        {
            PdfDocument document = PdfDocument.Open(_path);
            using var start = new Barrier(3);
            Exception?[] failures = new Exception?[2];
            Thread[] threads = [.. Enumerable.Range(0, 2).Select(index => new Thread(() =>
            {
                start.SignalAndWait();
                try
                {
                    foreach (PdfPage page in document.Pages)
                    {
                        _ = page.ExtractText();
                    }
                }
#pragma warning disable CA1031 // asserted on below
                catch (Exception exception)
                {
                    failures[index] = exception;
                }
#pragma warning restore CA1031
            }))];
            Array.ForEach(threads, static thread => thread.Start());
            start.SignalAndWait(TestContext.Current.CancellationToken);
            Thread.SpinWait(round * 200);
            document.Dispose();
            Array.ForEach(threads, static thread => thread.Join());
            Assert.All(failures, static failure => Assert.True(failure is null or ObjectDisposedException, failure?.ToString()));
        }
    }

    /// <summary>A file that was longer when it was first asked for its length: one cut right after.</summary>
    private sealed class ShrunkenFile(string path, int more) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
    {
        private int _asked;

        public override long Length => base.Length + (_asked++ == 0 ? more : 0);
    }
}
