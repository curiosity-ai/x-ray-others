using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Recoloring;

namespace XRay.Pdf;

/// <content>Converting a document's colors to gray, RGB or CMYK.</content>
public sealed partial class PdfDocument
{
    /// <summary>Converts the colors of every page to <paramref name="target"/> with the default options.</summary>
    /// <param name="target">The device color model: gray, RGB or CMYK.</param>
    /// <returns>What was converted, and the diagnostics of what was kept.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first <see cref="ColorDiagnostics"/> code; the document is then unchanged.</exception>
    /// <remarks>ISO 32000-2 §8.6.8, §8.9.5 and §8.7.4; as <see cref="ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/>.</remarks>
    public PdfColorConversionResult ConvertColors(DeviceColorModel target) => ConvertColors(target, new PdfColorConversionOptions());

    /// <summary>
    /// Converts the colors of the content of the chosen pages to <paramref name="target"/>: color operators, color spaces, images,
    /// shadings, patterns, soft masks and transparency groups, each through the conversion rendering uses, so the pages look the same.
    /// </summary>
    /// <param name="target">The device color model: gray, RGB or CMYK.</param>
    /// <param name="options">The pages, intent, black point compensation, spot colors, annotations and output intent.</param>
    /// <returns>What was converted, and the diagnostics of what was kept.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="PdfColorConversionOptions.Pages"/> is not within the document's pages, or <paramref name="target"/> is not defined.</exception>
    /// <exception cref="ArgumentException"><see cref="PdfColorConversionOptions.OutputIntentProfile"/> is not a profile of the target's components.</exception>
    /// <exception cref="InvalidOperationException">An output intent is asked for a gray or CMYK target without a profile, or the document is encrypted and was opened with the user password.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first <see cref="ColorDiagnostics"/> code (or read repair); the document is then unchanged.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §8.6.8 (Table 73): <c>g rg k</c>, <c>cs sc scn</c> and their stroking forms become the target's <c>g</c>,
    /// <c>rg</c> or <c>k</c> with converted components; a color already in the target device space stays. Default color spaces
    /// (§8.6.5.6) are honored, and the target's own default space is removed once its colors are written in the device space. An
    /// Indexed space (§8.6.6.3) keeps its codes over a new table in the target space; an uncolored tiling pattern (§8.7.3.3) gets its
    /// underlying space converted, and colored tiling pattern cells, form XObjects, Type 3 glyphs (not <c>d1</c> ones, which set no
    /// color) and, with <see cref="PdfColorConversionOptions.IncludeAnnotations"/>, annotation appearances are rewritten too.
    /// </para>
    /// <para>
    /// Shadings (§8.7.4.3, §8.7.4.5) take the target space: a function is resampled into a Type 0 function (§7.10.2, PDF 1.2) of 256
    /// samples per input, a mesh without one gets its vertex colors converted. Images (§8.9.5): an Indexed image converts its table;
    /// any other is decoded, converted and written again, DCT-encoded when it was, Flate-encoded otherwise; image masks, soft masks
    /// and explicit masks stay, and an image that cannot be decoded, or has a color key mask or a soft mask in its data, is kept and
    /// recorded as <c>ColorConversionImageKept</c>. Transparency groups (§11.6.6) take the target as their <c>CS</c>, and a
    /// luminosity soft mask's <c>BC</c> (§11.6.5.2) is converted with it. Separation and DeviceN colors are kept, and recorded as
    /// <c>ColorConversionSpotKept</c>, unless <see cref="PdfColorConversionOptions.ConvertSpotColors"/> converts them through their
    /// alternate. Overprint settings are left as they are.
    /// </para>
    /// <para>
    /// Every conversion goes through <see cref="GetColorConverter(PdfColorSpace, ColorConversion, PdfDefaultColorSpaces?)"/> with the
    /// options' intent and black point compensation, so the document's <see cref="IColorManagement"/> (the managed default, or the
    /// ICC engine of <c>UseIccColorManagement</c> with the page's output intent) converts as it does for rendering. A gray target
    /// converts to RGB and takes the luma, 0.30 R + 0.59 G + 0.11 B, which is what the grayscale color filter of
    /// <c>XRay.Pdf.Rendering</c> shows. Objects shared between pages are converted once; with
    /// <see cref="PdfColorConversionOptions.Pages"/>, what a page outside the range shares is copied first. A mutation: no read may run
    /// concurrently with it.
    /// </para>
    /// </remarks>
    public PdfColorConversionResult ConvertColors(DeviceColorModel target, PdfColorConversionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(target))
        {
            throw new ArgumentOutOfRangeException(nameof(target), target, "Not a defined DeviceColorModel.");
        }

        if (Security is { Access: PdfAccessLevel.User })
        {
            throw new InvalidOperationException("Converting colors changes the document, which needs owner access: open it with the owner password (ISO 32000-2 §7.6.4).");
        }

        return ColorConversionSession.Run(this, target, options);
    }
}
