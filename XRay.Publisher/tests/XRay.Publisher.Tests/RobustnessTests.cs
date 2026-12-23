using System.Buffers.Binary;
using System.Diagnostics;
using static XRay.Publisher.Tests.Fixtures;

namespace XRay.Publisher.Tests;

public sealed class RobustnessTests
{
    private static readonly PublisherLoadOptions Limits = new() { MaxShapes = 20_000, MaxRecords = 1_000_000, MaxCharacters = 1_000_000, MaxDrawItems = 20_000, MaxDecompressedSize = 64 << 20, MaxPartSize = 32 << 20, MaxImagePixels = 4_000_000 };

    /// <summary>The generations and the kinds of content, once each: the whole corpus would take minutes.</summary>
    public static TheoryData<string> Files =>
    [
        "Sample.pub", "Sample2000.pub", "Sample98.pub", "fdo59355-1.pub", "SampleBrochure.pub", "SampleNewsletter.pub",
        "pub/native/native-authored.pub", "pub/native/TableBorderTopology.pub", "pub/native/ImagePagesCropped.pub", "pub/native/WrapObjectOrder.pub",
    ];

    /// <summary>Damaged input either loads or raises the package's own exception, and then draws.</summary>
    private static PublisherDocument? Try(byte[] data, CancellationToken token, bool pdf = false)
    {
        PublisherDocument document;
        try
        {
            document = PublisherDocument.Load(data, Limits, token);
        }
        catch (PublisherFormatException)
        {
            return null;
        }

        _ = document.GetText(token);
        foreach (var page in document.Pages.Take(3))
        {
            page.WriteSvg(TextWriter.Null, cancellationToken: token);
        }

        if (pdf)
        {
            document.WritePdf(Stream.Null, new PublisherPdfOptions { MaxPages = 3 }, token);
        }

        return document;
    }

    /// <summary>Runs with a stack of 256 KB, less than any thread of a server has.</summary>
    private static void OnSmallStack(Action<CancellationToken> action)
    {
        var token = Token;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action(token);
            }
            catch (Exception e)
            {
                error = e;
            }
        }, 256 << 10);
        thread.Start();
        thread.Join();
        Assert.True(error is null, error?.ToString());
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesTruncation(string file)
    {
        var data = Bytes(file);
        OnSmallStack(token =>
        {
            var step = Math.Max(1, data.Length / 40);
            for (var length = 0; length < data.Length; length += step)
            {
                Try(data[..length], token);
            }
        });
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesMutation(string file)
    {
        var data = Bytes(file);
        var random = new Random(file.Length * 397);
        OnSmallStack(token =>
        {
            for (var round = 0; round < 60; round++)
            {
                var copy = (byte[])data.Clone();

                // The header and the directory of the container stay whole in most rounds, so that the damage reaches the readers behind them.
                var from = round % 10 == 0 ? 0 : 512;
                for (var i = 0; i < 1 << (round % 9); i++)
                {
                    copy[random.Next(from, copy.Length)] = round % 3 == 0 ? (byte)0xFF : (byte)random.Next(256);
                }

                Try(copy, token, round % 5 == 0);
            }
        });
    }

    /// <summary>Lengths, counts, offsets and numbers of objects that point elsewhere: to each other, to the start, behind the end.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesNumbersThatAreExchanged(string file)
    {
        var data = Bytes(file);
        var random = new Random(file.Length * 31);
        uint[] values = [0, 1, 2, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF, 0xFFFFFFFE, 0x10000, 0x1A, 0x200];
        OnSmallStack(token =>
        {
            for (var round = 0; round < 60; round++)
            {
                var copy = (byte[])data.Clone();
                for (var i = 0; i < 1 + (round % 30); i++)
                {
                    var at = random.Next(128, copy.Length / 4) * 4;
                    var value = round % 2 == 0 ? values[random.Next(values.Length)] : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(random.Next(128, copy.Length / 4) * 4));
                    BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(at), value);
                }

                Try(copy, token, round % 5 == 0);
            }
        });
    }

    [Fact]
    public void RejectsWhatIsNotAPublication()
    {
        foreach (var data in new byte[][] { [], [0], "PK"u8.ToArray(), "%PDF-1.7"u8.ToArray(), new byte[600], Compound(), Compound(("WordDocument", [0xEC, 0xA5])), Compound(("Contents", new byte[64])) })
        {
            Assert.False(PublisherDocument.IsPublisher(data));
            Assert.Throws<PublisherFormatException>(() => PublisherDocument.Load(data, cancellationToken: Token));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0xE8, 0xAC, 0x2C, 0 })]
    [InlineData(new byte[] { 0xE8, 0xAC, 0x22, 0 })]
    public void SurvivesStreamsWithoutContent(byte[] start)
    {
        // The stream starts as one of Publisher does, and then has nothing, or the same number all over.
        foreach (var fill in new byte[] { 0, 1, 4, 0x1A, 0x20, 0x88, 0xFF })
        {
            var contents = new byte[8192];
            contents.AsSpan().Fill(fill);
            start.CopyTo(contents, 0);
            OnSmallStack(token =>
            {
                Try(Compound(("Contents", contents)), token, true);
                Try(Compound(("Contents", contents), ("Quill/QuillSub/CONTENTS", contents)), token, true);
            });
        }
    }

    [Fact]
    public void KeepsToItsLimits()
    {
        var newsletter = Bytes("SampleNewsletter.pub");
        foreach (var options in new PublisherLoadOptions[]
        {
            new() { MaxShapes = 5 }, new() { MaxRecords = 100 }, new() { MaxCharacters = 100 }, new() { MaxPartSize = 1000 }, new() { MaxDecompressedSize = 1000 },
        })
        {
            Assert.Throws<PublisherFormatException>(() => PublisherDocument.Load(newsletter, options, Token));
        }

        var cut = PublisherDocument.Load(newsletter, new PublisherLoadOptions { MaxDrawItems = 10 }, Token);
        Assert.True(cut.Pages[0].ToSvg(cancellationToken: Token).Length < PublisherDocument.Load(newsletter, cancellationToken: Token).Pages[0].ToSvg(cancellationToken: Token).Length / 2);
        Assert.Contains(cut.Warnings, w => w.Contains("MaxDrawItems", StringComparison.Ordinal));
    }

    [Fact]
    public void CanBeCancelled()
    {
        var bytes = Bytes("Sample.pub");
        var document = PublisherDocument.Load(bytes, cancellationToken: Token);
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => PublisherDocument.Load(bytes, cancellationToken: source.Token));
        Assert.Throws<OperationCanceledException>(() => document.GetText(source.Token));
        Assert.Throws<OperationCanceledException>(() => document.Pages[0].ToSvg(cancellationToken: source.Token));
        Assert.Throws<OperationCanceledException>(() => document.ToPdf(cancellationToken: source.Token));
        var old = Bytes("Sample2000.pub");
        Assert.Throws<OperationCanceledException>(() => PublisherDocument.Load(old, cancellationToken: source.Token));
    }

    [Fact]
    public void StopsWhileItWorks()
    {
        var document = Load("SampleNewsletter.pub");
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var watch = Stopwatch.StartNew();
        Action write = () => Enumerable.Range(0, 100_000).ToList().ForEach(_ => document.WritePdf(Stream.Null, cancellationToken: source.Token));
        Assert.ThrowsAny<OperationCanceledException>(write);
        Assert.True(watch.Elapsed.TotalSeconds < 10, watch.Elapsed.ToString());
    }

    [Fact]
    public async Task ReadsStreams()
    {
        var bytes = Bytes("Simple.pub");
        using var stream = new MemoryStream(bytes);
        var expected = PublisherDocument.Load(bytes, cancellationToken: Token).GetText(Token);
        Assert.NotEmpty(expected);
        Assert.True(PublisherDocument.IsPublisher(bytes));
        Assert.Equal(expected, PublisherDocument.Load(stream, cancellationToken: Token).GetText(Token));
        stream.Position = 0;
        Assert.Equal(expected, (await PublisherDocument.LoadAsync(stream, cancellationToken: Token)).GetText(Token));
    }

    [Fact]
    public void ADocumentCanBeDrawnFromSeveralThreads()
    {
        var document = Load("SampleBrochure.pub");
        var expected = document.Pages[0].ToSvg(cancellationToken: Token);
        Parallel.For(0, 8, new ParallelOptions { CancellationToken = Token }, _ => Assert.Equal(expected, document.Pages[0].ToSvg(cancellationToken: Token)));
    }
}
