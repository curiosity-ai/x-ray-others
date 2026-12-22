using System.Diagnostics;
using System.Text;
using static XRay.Cgm.Tests.TestFiles;

namespace XRay.Cgm.Tests;

public sealed class RobustnessTests
{
    private static readonly CgmLoadOptions Limits = new() { MaxItems = 20_000, MaxCells = 1_000_000 };

    /// <summary>Damaged input either loads or raises the package's own exception, and converts.</summary>
    private static void Try(byte[] data)
    {
        CgmDocument document;
        try
        {
            document = CgmDocument.Load(data, Limits, TestContext.Current.CancellationToken);
        }
        catch (CgmFormatException)
        {
            return;
        }

        foreach (var picture in document.Pictures)
        {
            _ = picture.GetText();
            try
            {
                picture.WriteSvg(TextWriter.Null, cancellationToken: TestContext.Current.CancellationToken);
            }
            catch (CgmFormatException)
            {
                // copies of segments beyond the item limit
            }
        }
    }

    [Theory]
    [MemberData(nameof(TestFiles.All), MemberType = typeof(TestFiles))]
    public void SurvivesTruncation(string name)
    {
        var data = Bytes(name);
        var step = Math.Max(1, data.Length / 60);
        for (var length = 0; length < data.Length; length += step)
        {
            Try(data[..length]);
        }
    }

    [Theory]
    [MemberData(nameof(TestFiles.All), MemberType = typeof(TestFiles))]
    public void SurvivesMutation(string name)
    {
        var data = Bytes(name);
        var random = new Random(name.Length * 397);
        for (var round = 0; round < 60; round++)
        {
            var copy = (byte[])data.Clone();
            for (var i = 0; i < 1 + (round % 8); i++)
            {
                copy[random.Next(copy.Length)] = round % 3 == 0 ? (byte)0xFF : (byte)random.Next(256);
            }

            Try(copy);
        }
    }

    [Fact]
    public void SurvivesMutatedClearText()
    {
        var data = Encoding.Latin1.GetBytes(ClearText(
            "INTSTYLE HATCH; RECT (0,0) (10,10); BEGAPS 'a' 'grobject' STLIST; APSATTR 'name' \"14 1 'x'\"; BEGAPSBODY; TEXT (1,1) NOTFINAL 'a'; APNDTEXT FINAL 'b'; ENDAPS; ELLIPARC (1,1) (2,1) (1,2) 1 0 0 1; CELLARRAY (0,1) (1,0) (1,1) 2 2 255 1 2 3 4;"));
        var random = new Random(1);
        for (var round = 0; round < 3000; round++)
        {
            var copy = (byte[])data.Clone();
            copy[random.Next(copy.Length)] = (byte)random.Next(256);
            copy[random.Next(copy.Length)] = (byte)"0123456789;,()'\"-.# "[random.Next(20)];
            Try(copy);
        }
    }

    [Fact]
    public void RejectsWhatIsNotACgm()
    {
        foreach (var data in new[] { Array.Empty<byte>(), "hello world"u8.ToArray(), new byte[100], [0x1F, 0x8B, 1, 2, 3], "%PDF-1.7"u8.ToArray() })
        {
            Assert.False(CgmDocument.IsCgm(data));
            Assert.Throws<CgmFormatException>(() => CgmDocument.Load(data, cancellationToken: TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void Utf16TextIsNotACgm()
    {
        Assert.False(CgmDocument.IsCgm(Encoding.BigEndianUnicode.GetBytes("2 pumps and a valve, 1 of them spare")));
        Assert.False(CgmDocument.IsCgm(Encoding.BigEndianUnicode.GetBytes("2 pumps")));
    }

    [Fact]
    public void SegmentsThatCopyEachOtherAreBounded()
    {
        var body = new StringBuilder("BEGSEG 0; LINE (0,0) (1,1); ENDSEG;");
        for (var i = 1; i < 60; i++)
        {
            body.Append(System.Globalization.CultureInfo.InvariantCulture, $"BEGSEG {i}; COPYSEG {i - 1} 1 0 0 1 1 1 NO; COPYSEG {i - 1} 1 0 0 1 2 2 NO; ENDSEG;");
        }

        body.Append("COPYSEG 59 1 0 0 1 0 0 NO;");
        var document = CgmDocument.Load(Encoding.Latin1.GetBytes(ClearText(body.ToString())), Limits, TestContext.Current.CancellationToken);
        Assert.Throws<CgmFormatException>(() => document.Pictures[0].ToSvg(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancellationIsReportedAsSuch()
    {
        var cancelled = new CancellationToken(canceled: true);
        Assert.ThrowsAny<OperationCanceledException>(() => CgmDocument.Load(Bytes("SCHEMA04"), cancellationToken: cancelled));
        Assert.ThrowsAny<OperationCanceledException>(() => Load("SCHEMA04").Pictures[0].ToSvg(cancellationToken: cancelled));

        var body = new StringBuilder();
        for (var i = 0; i < 3_000_000; i++)
        {
            body.Append("LINE (0,0) (1,1);");
        }

        var data = Encoding.Latin1.GetBytes(ClearText(body.ToString()));
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => CgmDocument.Load(data, cancellationToken: source.Token), TestContext.Current.CancellationToken));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }
}
