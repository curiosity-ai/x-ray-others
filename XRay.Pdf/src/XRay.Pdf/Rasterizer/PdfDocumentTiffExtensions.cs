using System.Diagnostics.CodeAnalysis;

namespace XRay.Pdf.Rendering;

/// <summary>Renders every page of a <see cref="PdfDocument"/> into one multipage TIFF file, one page in memory at a time.</summary>
/// <remarks>
/// <para>
/// TIFF 6.0 (Adobe, 1992), one IFD per page, written by <see cref="TiffWriter"/>; each page is rendered by the
/// <see cref="SoftwareRasterizer"/> (ISO 32000-2 §8.3.2.3 and §14.11.2 for the page mapping), added, and its bitmap disposed before
/// the next page is rendered, so memory holds one page. Pages render in document order on the calling thread.
/// </para>
/// <para>
/// The resolution: with no <see cref="RenderOptions"/>, pages render at <see cref="TiffOptions.Dpi"/>; with render options, at
/// theirs, and that resolution is recorded in the file.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class PdfDocumentTiffExtensions
{
    /// <summary>The TIFF export on the document.</summary>
    /// <param name="document">The document.</param>
    extension(PdfDocument document)
    {
        /// <summary>Renders every page and writes them as one multipage TIFF file.</summary>
        /// <param name="stream">A writable, seekable stream.</param>
        /// <param name="render">How pages are rendered, or <see langword="null"/> to render at <see cref="TiffOptions.Dpi"/> on white.</param>
        /// <param name="tiff">How pages are written, or <see langword="null"/> for the defaults (LZW, RGB, 72 DPI).</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException">The stream cannot seek or write, or the TIFF options cannot be combined.</exception>
        /// <exception cref="InvalidOperationException">The document has no pages, or the file would pass 4 GB.</exception>
        /// <exception cref="OperationCanceledException">The render options' cancellation token was canceled.</exception>
        /// <remarks>TIFF 6.0; ISO 32000-2 §8.3.2.3 and §14.11.2. As <see cref="TiffWriter"/>.</remarks>
        public void SaveTiff(Stream stream, RenderOptions? render = null, TiffOptions? tiff = null)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentNullException.ThrowIfNull(stream);
            tiff ??= new TiffOptions();
            render ??= new RenderOptions().WithDpi(tiff.Dpi);
            TiffOptions written = new TiffOptions()
                .WithCompression(tiff.Compression)
                .WithColor(tiff.Color)
                .WithBinarization(tiff.Binarization)
                .WithThreshold(tiff.Threshold)
                .WithAlpha(tiff.Alpha)
                .WithDpi(Math.Min(render.Dpi, TiffOptions.MaxDpi));
            if (document.Pages.Count == 0)
            {
                throw new InvalidOperationException("The document has no pages; a TIFF file has at least one.");
            }

            using var writer = new TiffWriter(stream, written);
            using var rasterizer = new SoftwareRasterizer();
            foreach (PdfPage page in document.Pages)
            {
                using Bitmap bitmap = rasterizer.Render(page, render);
                writer.AddPage(bitmap);
            }

            writer.Complete();
        }
    }
}
