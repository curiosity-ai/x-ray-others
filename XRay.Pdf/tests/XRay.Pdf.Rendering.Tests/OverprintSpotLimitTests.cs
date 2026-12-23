using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Issue 617 upstream, security review R3: an overprint preview keeps one page-sized plane per spot colorant, at most
/// <see cref="ColorantPlanes.MaxSpots"/> of them. A page that first paints that many other spot colorants leaves the further ones
/// without a plane: they are painted as process colors, tint times their process equivalents (ISO 32000-2 §8.6.7, §11.7.4.5
/// Table 146), and the render records
/// <see cref="ColorDiagnostics.OverprintSpotLimitExceeded"/> once. Pixels as in <see cref="OverprintRenderingTests"/>.
/// </summary>
public sealed class OverprintSpotLimitTests
{
    private const string MgTint = "<< /FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1 0 1] /Length 24 >>\nstream\n{dup 0.8 mul 3 1 roll 0}\nendstream";

    private static readonly Rgba White = new(255, 255, 255, 255);

    private static readonly (int X, int Y) Overlay = (350, 441);
    private static readonly (int X, int Y) Both = (250, 341);

    [Fact]
    public void A_spot_color_beyond_the_plane_limit_overprints_through_its_process_equivalent()
    {
        using Rendered knocked = Render(ColorantPlanes.MaxSpots, "1 0 0 0 k", "/Knock gs /Orange cs 1 scn");
        using Rendered overprinted = Render(ColorantPlanes.MaxSpots, "1 0 0 0 k", "/Op0 gs /Orange cs 1 scn");

        // BroadsideOrange's process equivalent at tint 1 is 0 0.6 1 0, as when it has a plane.
        Assert.Equal(knocked.Cmyk(0, 0.6, 1, 0), knocked.At(Both));
        Assert.Equal(overprinted.Cmyk(0, 0.6, 1, 0), overprinted.At(Overlay));
        Assert.Equal(overprinted.Cmyk(1, 0.6, 1, 0), overprinted.At(Both));
        Assert.Single(overprinted.Diagnostics, d => d.Code == nameof(ColorDiagnostics.OverprintSpotLimitExceeded));
    }

    [Fact]
    public void DeviceN_colorants_beyond_the_plane_limit_paint_their_process_equivalents()
    {
        // BroadsideA's equivalent is 0 1 0 0 and BroadsideB's 0.8 0 1 0: at 0.5 and 1 they add to 0.8 0.5 1 0. Painted as a process
        // color, the paint replaces the cyan below it, where a spot plane would have added to it (1 0.5 1 0); black stays unmarked.
        using Rendered page = Render(ColorantPlanes.MaxSpots, "0 0 0 0.4 k", "/Op0 gs /AB cs 0.5 1 scn");
        using Rendered cyan = Render(ColorantPlanes.MaxSpots, "1 0 0 0 k", "/Op0 gs /AB cs 0.5 1 scn");

        Assert.Equal(page.Cmyk(0.8, 0.5, 1, 0), page.At(Overlay));
        Assert.Equal(page.Cmyk(0.8, 0.5, 1, 0.4), page.At(Both));
        Assert.Equal(cyan.Cmyk(0.8, 0.5, 1, 0), cyan.At(Both));
        Assert.Contains(page.Diagnostics, d => d.Code == nameof(ColorDiagnostics.OverprintSpotLimitExceeded));
    }

    [Fact]
    public void Spot_colors_within_the_limit_keep_their_planes_and_record_nothing()
    {
        using Rendered page = Render(ColorantPlanes.MaxSpots - 1, "1 0 0 0 k", "/Op0 gs /Orange cs 1 scn");

        Assert.Equal(page.Cmyk(1, 0.6, 1, 0), page.At(Both));
        Assert.DoesNotContain(page.Diagnostics, d => d.Code == nameof(ColorDiagnostics.OverprintSpotLimitExceeded));
    }

    [Fact]
    public void The_limit_is_not_reached_without_overprint_preview()
    {
        using Rendered page = Render(ColorantPlanes.MaxSpots, "1 0 0 0 k", "/Op0 gs /Orange cs 1 scn", preview: false);

        Assert.DoesNotContain(page.Diagnostics, d => d.Code == nameof(ColorDiagnostics.OverprintSpotLimitExceeded));
        Assert.NotEqual(White, page.At(Both));
    }

    /// <summary>
    /// A page that first paints <paramref name="fillers"/> other spot colorants (each a small square in the bottom-left corner), then
    /// the backdrop and overlay squares.
    /// </summary>
    private static Rendered Render(int fillers, string backdrop, string overlay, bool preview = true)
    {
        var resources = new StringBuilder(
            "/ExtGState << /Knock << /OP false /op false >> /Op0 << /OP true /op true /OPM 0 >> >> /ColorSpace <<"
            + " /Orange [/Separation /BroadsideOrange /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.6 1 0] /N 1 >>]"
            + " /AB [/DeviceN [/BroadsideA /BroadsideB] /DeviceCMYK 5 0 R]");
        var content = new StringBuilder();
        for (int i = 0; i < fillers; i++)
        {
            resources.Append(CultureInfo.InvariantCulture, $" /F{i} [/Separation /BroadsideFiller{i} /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0 0 0.5] /N 1 >>]");
            content.Append(CultureInfo.InvariantCulture, $"q /F{i} cs 1 scn {i * 2} 0 2 2 re f Q ");
        }

        resources.Append(" >>");
        content.Append(CultureInfo.InvariantCulture, $"q {backdrop} 100 400 200 200 re f Q q {overlay} 200 300 200 200 re f Q");
        return new Rendered(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content.ToString()), resources.ToString(), MgTint), preview);
    }

    private sealed class Rendered : IDisposable
    {
        private readonly PdfDocument _document;
        private readonly Bitmap _bitmap;

        public Rendered(byte[] file, bool preview)
        {
            _document = PdfDocument.Open(file);
            using var rasterizer = new SoftwareRasterizer();
            _bitmap = rasterizer.Render(_document.Pages[0], new RenderOptions().WithOverprintPreview(preview));
        }

        public IReadOnlyList<Diagnostic> Diagnostics => _document.Diagnostics;

        public Rgba At((int X, int Y) point) => _bitmap.At(point.X, point.Y);

        /// <summary>The pixel a CMYK mixture shows: the document's DeviceCMYK conversion of the 8-bit colorant values.</summary>
        public Rgba Cmyk(double c, double m, double y, double k)
        {
            Span<byte> cmyk = [Byte(c), Byte(m), Byte(y), Byte(k)];
            Span<byte> rgb = stackalloc byte[3];
            _document.GetColorConverter(PdfDeviceCmykColorSpace.Instance).Convert(cmyk, rgb, 1);
            return new Rgba(rgb[0], rgb[1], rgb[2], 255);
        }

        public void Dispose()
        {
            _bitmap.Dispose();
            _document.Dispose();
        }

        private static byte Byte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }
}
