using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Rendering.Icc;
using XRay.Pdf.TestSupport;
using static XRay.Pdf.Rendering.Tests.Icc.IccProfiles;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The fixed limits of the rendering package in the threat model (docs/threat-model.md) that only fuzzing reached before (issue
/// #615): each test reaches one limit and checks what is drawn, or what is kept, there.
/// </summary>
public sealed class FixedLimitRenderingTests
{
    private static readonly Rgba Red = new(255, 0, 0, 255);

    // R3: SoftwareRasterizer.MaxTiles (2^22).
    [Theory]
    [InlineData(150, true)]
    [InlineData(300, false)]
    public void A_tiling_pattern_paint_that_would_visit_more_tiles_than_the_limit_paints_nothing_with_a_warning(int dpi, bool painted)
    {
        // ISO 32000-2 §8.7.3.1, Table 74: steps below a pixel are widened to one, so a cell stepped every 0.1 unit over the whole page
        // visits one tile a pixel: 1,275 x 1,650 at 150 DPI, within 2^22, and 2,550 x 3,300 at 300 DPI, past it. That paint draws
        // nothing rather than spending time per tile, and says so.
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(
            Encoding.ASCII.GetBytes("/Pattern cs /P0 scn 0 0 612 792 re f"),
            "/Pattern << /P0 5 0 R >>",
            ContentSamples.Stream("1 0 0 rg 0 0 1 1 re f", "/Type /Pattern /PatternType 1 /Resources << >> /PaintType 1 /TilingType 2 /BBox [0 0 1 1] /XStep 0.1 /YStep 0.1")));
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions { Dpi = dpi });

        Assert.Equal(painted, bitmap.At(bitmap.Width / 2, bitmap.Height / 2) == Red);
        Assert.Equal(painted ? [] : ["TilingPatternLimitExceeded"], document.Diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    // R9: IccColorManagement.CacheCapacity (64).
    [Fact]
    public void The_ICC_engine_keeps_no_more_profiles_than_its_cache_capacity()
    {
        // ICC.1:2022: every embedded profile is read once and its transforms kept; 70 distinct profiles (gamma 1.00 to 1.69) restart the
        // cache when the 65th arrives, and each still converts through its own curves.
        var icc = new IccColorManagement();
        using PdfDocument document = PdfDocument.Create(new PdfOptions().UseColorManagement(icc));
        int largest = 0;
        for (int index = 0; index < 70; index++)
        {
            double gamma = 1 + (index / 100.0);
            PdfColorSpace space = document.GetColorSpace(Space(Rgb(Gamma(gamma), Gamma(gamma), Gamma(gamma)), 3, "DeviceRGB"));

            float[] rgb = document.Rgb(space, 0.5f, 0.5f, 0.5f);

            largest = Math.Max(largest, icc.CachedProfileCount);
            Assert.Equal(index < IccColorManagement.CacheCapacity ? index + 1 : index + 1 - IccColorManagement.CacheCapacity, icc.CachedProfileCount);
            Assert.InRange(rgb[0], 0.5f, 0.75f);
        }

        Assert.Equal(IccColorManagement.CacheCapacity, largest);
        Assert.Empty(document.Diagnostics);
    }

    // G7: IccClut.MaxChannels (15).
    [Theory]
    [InlineData("mft2", 16, 3)]
    [InlineData("mft1", 3, 16)]
    [InlineData("mAB ", 16, 3)]
    [InlineData("mBA ", 3, 16)]
    public void A_lookup_table_with_more_channels_than_the_limit_is_refused(string type, int inputs, int outputs)
    {
        // ICC.1:2022 §10.10 to §10.13: lut8Type, lut16Type, lutAToBType and lutBToAType declare their channel counts in a byte each; a
        // colour lookup table of more than 15 is refused before its grid is sized.
        byte[] tag = [.. Encoding.ASCII.GetBytes(type), 0, 0, 0, 0, (byte)inputs, (byte)outputs, 2, 0, .. new byte[64]];

        Assert.False(IccLut.TryRead(tag, pcsXyzInput: false, out IccLut? lut, out string? problem));
        Assert.Null(lut);
        Assert.Equal($"it has {inputs} input and {outputs} output channels", problem);
    }

    [Fact]
    public void A_lookup_table_of_15_channels_passes_the_channel_check()
    {
        byte[] tag = [.. "mft2"u8, 0, 0, 0, 0, 15, 3, 2, 0, .. new byte[64]];

        _ = IccLut.TryRead(tag, pcsXyzInput: false, out _, out string? problem);

        Assert.DoesNotContain("output channels", problem ?? string.Empty, StringComparison.Ordinal);
    }
}
