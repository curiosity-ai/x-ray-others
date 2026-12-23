using System.Diagnostics.CodeAnalysis;
using System.Text;
using XRay.Pdf.Content;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Saves a page as an SVG document through <see cref="SvgBackend"/>.</summary>
/// <remarks>
/// ISO 32000-2 §8.3.2.3, §7.7.3.3 Table 31 and §14.11.2: the SVG shows the crop box, turned by <c>Rotate</c> and scaled by
/// <c>UserUnit</c>, one SVG unit per point; §12.5 and §12.7 for the layers drawn (<see cref="SvgOptions.Layers"/>).
/// </remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class PdfPageSvgExtensions
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Saving a page as SVG.</summary>
    /// <param name="page">The page.</param>
    extension(PdfPage page)
    {
        /// <summary>Writes the page as an SVG document (UTF-8) to <paramref name="stream"/>, which is left open, with the default options.</summary>
        /// <param name="stream">The output.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
        /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 and §14.11.2; see <see cref="SvgBackend"/>.</remarks>
        public void SaveSvg(Stream stream) => page.SaveSvg(stream, null);

        /// <summary>Writes the page as an SVG document to the file at <paramref name="path"/>, replacing it, with the default options.</summary>
        /// <param name="path">The file path.</param>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
        /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 and §14.11.2; see <see cref="SvgBackend"/>.</remarks>
        public void SaveSvg(string path) => page.SaveSvg(path, null);

        /// <summary>Writes the page as an SVG document (UTF-8) to <paramref name="stream"/>, which is left open.</summary>
        /// <param name="stream">The output.</param>
        /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
        /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 and §14.11.2; see <see cref="SvgBackend"/>.</remarks>
        public void SaveSvg(Stream stream, SvgOptions? options)
        {
            ArgumentNullException.ThrowIfNull(page);
            ArgumentNullException.ThrowIfNull(stream);
            using var writer = new StreamWriter(stream, Utf8, bufferSize: 64 * 1024, leaveOpen: true);
            WriteSvg(page, writer, options ?? new SvgOptions());
        }

        /// <summary>
        /// Writes the page as an SVG document to the file at <paramref name="path"/>, replacing it. With
        /// <see cref="SvgOptions.EmbedImages"/> off and no <see cref="SvgOptions.ImageSink"/>, images are written beside it as
        /// <c>&lt;name&gt;-image-&lt;n&gt;.png</c> (or <c>.jpg</c>).
        /// </summary>
        /// <param name="path">The file path.</param>
        /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
        /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 and §14.11.2; see <see cref="SvgBackend"/>.</remarks>
        public void SaveSvg(string path, SvgOptions? options)
        {
            ArgumentNullException.ThrowIfNull(page);
            ArgumentNullException.ThrowIfNull(path);
            options ??= new SvgOptions();
            if (!options.EmbedImages && options.ImageSink is null)
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
                string stem = Path.GetFileNameWithoutExtension(path);
                options = options.WithImageSink(
                    (number, extension) => File.Create(Path.Combine(directory, $"{stem}-image-{number}.{extension}")),
                    (number, extension) => $"{stem}-image-{number}.{extension}");
            }

            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream, Utf8, bufferSize: 64 * 1024);
            WriteSvg(page, writer, options);
        }
    }

    private static void WriteSvg(PdfPage page, TextWriter writer, SvgOptions options)
    {
        DisplayList list = page.CreateDisplayList(options.Layers, options.Intent, new ContentOptions().WithMaxNestedContentLength(options.MaxNestedContentLength));
        Matrix device = new RenderOptions().GetDeviceTransform(page);
        PdfRectangle crop = page.CropBox;
        double k = page.UserUnit;
        (double width, double height) = (crop.Width * k, crop.Height * k);
        if (page.Rotation % 180 != 0)
        {
            (width, height) = (height, width);
        }

        using var backend = new SvgBackend(writer, list.Document, device, width, height, options);
        list.Replay(backend);
        if (options.Text == SvgTextMode.PathsWithSelectableText)
        {
            backend.WriteSelectableText(list.CreateHitTestIndex());
        }

        backend.Complete();
    }
}
