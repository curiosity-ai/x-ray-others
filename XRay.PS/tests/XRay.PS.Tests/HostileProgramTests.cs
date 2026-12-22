// Small programs that ask for far more memory than their size, each of which has to end in an error.

using System.IO.Compression;
using System.Text;
using XRay.PS.Fonts;
using XRay.PS.PostScript;

namespace XRay.PS.Tests;

public class HostileProgramTests
{
    /// <summary>Every filter carries the list of those below it, so a chain costs its length squared.</summary>
    [Fact]
    public void A_chain_of_filters_has_an_end()
    {
        long before = GC.GetTotalAllocatedBytes(true);
        Assert.Throws<PsRangeError>(() => LanguageTests.Execute("currentfile 5000 { /ASCIIHexDecode filter } repeat"));
        Assert.True(GC.GetTotalAllocatedBytes(true) - before < 50_000_000);
    }

    /// <summary>A CID font names a private dictionary per font of its FDArray. Here 2,000 of them are one and the
    /// same, with 60,000 subroutines: 1 GB from 300 KB.</summary>
    [Fact]
    public void A_private_dictionary_named_many_times_is_not_read_as_many()
    {
        byte[] font = FontSet(2_000, 60_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        CompactFont.Read(font);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 300_000_000);
        // One that is within reason is read.
        Assert.Single(CompactFont.Read(FontSet(3, 100)));
    }

    private static byte[] FontSet(int privates, int subroutines)
    {
        static byte[] Number(int value) => [29, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        static byte[] Index(int count, byte[] entry)
        {
            var bytes = new List<byte> { (byte)(count >> 8), (byte)count, 4 };
            for (int i = 0; i <= count; i++)
                bytes.AddRange(Number(1 + i * entry.Length)[1..]);
            for (int i = 0; i < count; i++)
                bytes.AddRange(entry);
            return [.. bytes];
        }
        byte[] Top(int charStrings, int fonts, int select) =>
        [
            .. Number(0), .. Number(0), .. Number(0), 12, 30, .. Number(charStrings), 17,
            .. Number(fonts), 12, 36, .. Number(select), 12, 37,
        ];
        byte[] head = [1, 0, 4, 4, .. Index(1, "F"u8.ToArray())];
        int at = head.Length + Index(1, Top(0, 0, 0)).Length + 2 + 2;
        byte[] glyphs = Index(1, [14]);
        byte[] select = [0, 0];
        byte[] privateDict = [.. Number(6), 19];
        byte[] local = Index(subroutines, []);
        int privateAt = at + glyphs.Length + select.Length;
        byte[] fonts = Index(privates, [.. Number(privateDict.Length), .. Number(privateAt), 18]);
        return
        [
            .. head, .. Index(1, Top(at, privateAt + privateDict.Length + local.Length, at + glyphs.Length)), 0, 0, 0, 0,
            .. glyphs, .. select, .. privateDict, .. local, .. fonts,
        ];
    }

    /// <summary>A damaged OpenType font with CFF outlines is left as it is, or read as far as it goes.</summary>
    [Fact]
    public void A_damaged_compact_font_file_is_no_error_of_its_own()
    {
        byte[] font = AgreementTests.CompactFontFile();
        int compact = font.AsSpan().LastIndexOf(new byte[] { 1, 0, 4, 4 });
        Assert.NotSame(font, CompactOpenType.ToTrueType(font));
        for (int length = 0; length < font.Length; length += length < 400 ? 1 : 997)
            CompactOpenType.ToTrueType(font[..length]);
        var random = new Random(7);
        for (int i = 0; i < 3_000; i++)
        {
            byte[] damaged = [.. font];
            for (int k = 0; k < 3; k++)
            {
                int at = random.Next(3) switch { 0 => random.Next(200), 1 => compact + random.Next(80), _ => compact + random.Next(font.Length - compact) };
                damaged[at] = (byte)random.Next(256);
            }
            CompactOpenType.ToTrueType(damaged);
        }
    }

    /// <summary>A stencil sample before the colour of each pixel, at 16 bits (PLRM 4.10.6).</summary>
    [Fact]
    public void An_interleaved_stencil_keeps_bright_samples_of_sixteen_bits()
    {
        var (ctx, _) = LanguageTests.Execute("""
            /DeviceGray setcolorspace 100 100 scale
            << /ImageType 3 /InterleaveType 1
               /DataDict << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 16 /ImageMatrix [2 0 0 1 0 0] /Decode [0 1] /DataSource <0000FFFF00008000> >>
               /MaskDict << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 16 /ImageMatrix [2 0 0 1 0 0] /Decode [0 1] >>
            >> image showpage
            """);
        var image = Assert.Single(ctx.ImageStore!.Items).Value;
        Assert.Equal([255, 128], image.Data);
    }

    /// <summary>Forty brushes, each drawn with the one before it, twice: a million million paths.</summary>
    [Theory]
    [InlineData("None")]
    [InlineData("Tile")]
    public void Brushes_made_of_brushes_end(string tileMode)
    {
        const string Square = "Data=\"M 0,0 L 90,0 L 90,90 L 0,90 Z\"";
        var brushes = new StringBuilder();
        for (int i = 0; i < 40; i++)
        {
            string fill = i == 0 ? "#FF0000" : $"{{StaticResource b{i - 1}}}";
            string path = $"<Path {Square} Fill=\"{fill}\" />";
            brushes.Append($"<VisualBrush x:Key=\"b{i}\" TileMode=\"{tileMode}\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,90,90\" Viewport=\"0,0,90,90\">" +
                $"<VisualBrush.Visual><Canvas>{path}{path}</Canvas></VisualBrush.Visual></VisualBrush>");
        }
        string page = "<FixedPage xmlns=\"http://schemas.microsoft.com/xps/2005/06\" xmlns:x=\"http://schemas.microsoft.com/xps/2005/06/resourcedictionary-key\" Width=\"100\" Height=\"100\">" +
            $"<FixedPage.Resources><ResourceDictionary>{brushes}</ResourceDictionary></FixedPage.Resources>" +
            $"<Path {Square} Fill=\"#0000FF\" /><Path {Square} Fill=\"{{StaticResource b39}}\" /></FixedPage>";
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        Assert.NotEmpty(XRay.PS.Xps.XpsDocument.FromBytes(XpsTests.Package(page), stop.Token).ToPdf(null, null, stop.Token));
    }
}

/// <summary>The memory limit is measured on the heap of the whole process, so nothing may run beside these.</summary>
[CollectionDefinition(nameof(MemoryLimitTests), DisableParallelization = true)]
[Collection(nameof(MemoryLimitTests))]
public sealed class MemoryLimitTests
{
    /// <summary>What several filters decode counts together, not each on its own.</summary>
    [Fact]
    public void Decoded_streams_that_are_kept_share_the_memory_limit()
    {
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(new byte[40 << 20]);
        string hex = Convert.ToHexString(packed.ToArray());
        string program = $"/s <{hex}> def /a 20 array def 0 1 19 {{ a exch s /FlateDecode filter /ReusableStreamDecode filter put }} for";
        // The limit counts from the heap as it is, garbage of the tests before this one included.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var error = Assert.Throws<PsResourceLimitError>(() =>
            LanguageTests.Execute(program, new PsInterpreterLimits { MaxMemoryBytes = 100 << 20 }));
        Assert.Contains("memory limit", error.Message, StringComparison.Ordinal);
    }
}
