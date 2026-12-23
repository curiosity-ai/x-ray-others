using System.Buffers;
using System.Runtime.ExceptionServices;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Rendering;

/// <summary>Renders pages with the <see cref="SoftwareRasterizer"/> and writes them as the pages' thumbnail images (<c>Thumb</c>).</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.3.4 and §7.7.3.3 (Table 31, <c>Thumb</c>, PDF 1.0; DCTDecode is PDF 1.0 too, so nothing raises the version). A
/// page is rendered through its display list like any other render, its crop box turned by its rotation and scaled so its
/// longest side is <see cref="ThumbnailWritingOptions.MaxSize"/> pixels, on white; the pixels are packed into 8-bit RGB or gray
/// without allocating per row, compressed, created as an image of the document and set through
/// <see cref="PdfPage.SetThumbnail(PdfImage)"/>, which replaces any thumbnail the page had. Identical thumbnails (blank pages, say)
/// share one image.
/// </para>
/// <para>
/// DCT thumbnails are encoded by a <see cref="DctEncoder"/> at <see cref="ThumbnailWritingOptions.Quality"/> and added as a JPEG
/// file is (<see cref="PdfDocument.CreateImageFromJpeg(ReadOnlySpan{byte})"/>), so the quality holds whatever DCT encoder the
/// document has; Flate thumbnails go through <see cref="PdfDocument.CreateImage(ReadOnlySpan{byte}, PdfImageLayout, PdfImageCompression)"/>.
/// </para>
/// <para>
/// Neither method changes the document's <c>PageMode</c>; set <see cref="PdfPageMode.UseThumbs"/> to open the document showing
/// them.
/// </para>
/// </remarks>
public static class PdfThumbnailExtensions
{
    /// <summary>How many pages <see cref="CreateThumbnails"/> renders before writing them, which bounds the memory it holds.</summary>
    private const int BatchSize = 64;

    private static readonly CosName WidthName = new("Width");
    private static readonly CosName HeightName = new("Height");

    /// <summary>Renders the pages of <paramref name="pages"/> and writes each as its page's thumbnail image.</summary>
    /// <param name="document">The document.</param>
    /// <param name="options">The size, colour and compression, or <see langword="null"/> for the defaults.</param>
    /// <param name="pages">The page indices, or <see langword="null"/> for every page.</param>
    /// <param name="cancellationToken">Stops rendering: pages not yet rendered are skipped.</param>
    /// <returns>The number of thumbnails written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pages"/> reaches outside the document's pages.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation a render found.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.3.4. Pages render in parallel, each as a read of the document through
    /// <see cref="PdfDocument.ReadAsync{T}(Func{PdfDocument, T}, CancellationToken)"/>, in batches of 64; the thumbnails of a batch
    /// are then written one after another on the calling thread, because writing is a mutation. Nobody else may change the document
    /// while this runs.
    /// </para>
    /// <para>
    /// A page that fails to render (cancellation, a crop box without area, a size a bitmap cannot hold) is skipped, keeps the
    /// thumbnail it had, and is not counted; its render's diagnostics are recorded on the document as usual. A mutation.
    /// </para>
    /// </remarks>
    public static int CreateThumbnails(this PdfDocument document, ThumbnailWritingOptions? options = null, Range? pages = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ThumbnailWritingOptions settings = (options ?? new ThumbnailWritingOptions()).Copy();
        (int start, int length) = (pages ?? Range.All).GetOffsetAndLength(document.Pages.Count);
        DctEncoder? encoder = settings.Compression == PdfImageCompression.Dct ? new DctEncoder(settings.Quality) : null;
        int written = 0;
        var batch = new PdfPage[Math.Min(BatchSize, length)];
        var rendered = new RenderedThumbnail?[batch.Length];
        for (int first = start; first < start + length; first += BatchSize)
        {
            int count = Math.Min(BatchSize, start + length - first);
            for (int i = 0; i < count; i++)
            {
                batch[i] = document.Pages[first + i];
                rendered[i] = null;
            }

            ExceptionDispatchInfo? failure = null;
            Parallel.For(
                0,
                count,
                () => new SoftwareRasterizer(),
                (i, _, rasterizer) =>
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return rasterizer;
                    }

                    PdfPage page = batch[i];
                    try
                    {
                        rendered[i] = document.ReadAsync(_ => Render(rasterizer, page, settings, encoder, cancellationToken), cancellationToken).GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (ArgumentException)
                    {
                    }
                    catch (DiagnosticException exception)
                    {
                        Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(exception), null);
                    }

                    return rasterizer;
                },
                rasterizer => rasterizer.Dispose());
            try
            {
                failure?.Throw();
                for (int i = 0; i < count; i++)
                {
                    if (rendered[i] is { } thumbnail)
                    {
                        Write(batch[i], thumbnail);
                        written++;
                    }
                }
            }
            finally
            {
                for (int i = 0; i < count; i++)
                {
                    rendered[i]?.Dispose();
                    rendered[i] = null;
                }
            }
        }

        return written;
    }

    /// <summary>Renders <paramref name="page"/> and writes it as the page's thumbnail image.</summary>
    /// <param name="page">The page.</param>
    /// <param name="options">The size, colour and compression, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The page's crop box has no area.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation the render found.</exception>
    /// <remarks>ISO 32000-2 §12.3.4. As <see cref="CreateThumbnails"/>, for one page, on the calling thread. A mutation.</remarks>
    public static void CreateThumbnail(this PdfPage page, ThumbnailWritingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ThumbnailWritingOptions settings = (options ?? new ThumbnailWritingOptions()).Copy();
        DctEncoder? encoder = settings.Compression == PdfImageCompression.Dct ? new DctEncoder(settings.Quality) : null;
        using var rasterizer = new SoftwareRasterizer();
        using RenderedThumbnail thumbnail = Render(rasterizer, page, settings, encoder, CancellationToken.None);
        Write(page, thumbnail);
    }

    /// <summary>The scale that makes the longest side of the page's rotated crop box <paramref name="maxSize"/> pixels.</summary>
    internal static double Scale(PdfPage page, int maxSize)
    {
        PdfRectangle crop = page.CropBox;
        double longest = Math.Max(Math.Abs(crop.Width), Math.Abs(crop.Height)) * page.UserUnit;
        if (!double.IsFinite(longest) || longest <= 0)
        {
            throw new ArgumentException("The page's crop box has no area, so it has no thumbnail (ISO 32000-2 §14.11.2).", nameof(page));
        }

        // A thousandth of a pixel below the size, so the rounding up of the pixel size (RenderOptions.GetPixelSize) never adds a pixel.
        return (maxSize - 0.001) / longest;
    }

    private static RenderedThumbnail Render(SoftwareRasterizer rasterizer, PdfPage page, ThumbnailWritingOptions options, DctEncoder? encoder, CancellationToken cancellationToken)
    {
        RenderOptions render = new RenderOptions().WithScale(Scale(page, options.MaxSize)).WithCancellation(cancellationToken);
        using Bitmap bitmap = rasterizer.Render(page, render);
        int components = options.Grayscale ? 1 : 3;
        int stride = bitmap.Width * components;
        int length = stride * bitmap.Height;
        byte[] samples = ArrayPool<byte>.Shared.Rent(length);
        bool kept = false;
        try
        {
            for (int y = 0; y < bitmap.Height; y++)
            {
                Span<byte> row = samples.AsSpan(y * stride, stride);
                if (options.Grayscale)
                {
                    RasterRows.ToGray(bitmap.GetRow(y), row, alpha: false);
                }
                else
                {
                    RasterRows.ToRgb(bitmap.GetRow(y), row, alpha: false);
                }
            }

            if (encoder is null)
            {
                kept = true;
                return new RenderedThumbnail(samples, length, bitmap.Width, bitmap.Height, options.Grayscale, jpeg: null);
            }

            var context = new StreamEncoderContext
            {
                StreamDictionary = new CosDictionary
                {
                    [WidthName] = new CosInteger(bitmap.Width),
                    [HeightName] = new CosInteger(bitmap.Height),
                },
            };
            var output = new ArrayBufferWriter<byte>(Math.Max(1024, length / 8));
            encoder.Encode(samples.AsSpan(0, length), output, context);
            return new RenderedThumbnail(null, 0, bitmap.Width, bitmap.Height, options.Grayscale, output.WrittenSpan.ToArray());
        }
        finally
        {
            if (!kept)
            {
                ArrayPool<byte>.Shared.Return(samples);
            }
        }
    }

    private static void Write(PdfPage page, RenderedThumbnail thumbnail)
    {
        PdfDocument document = page.Document;
        PdfImage image = thumbnail.Jpeg is { } jpeg
            ? document.CreateImageFromJpeg(jpeg)
            : document.CreateImage(
                thumbnail.Samples.AsSpan(0, thumbnail.Length),
                new PdfImageLayout(thumbnail.Width, thumbnail.Height, thumbnail.Gray ? PdfDeviceGrayColorSpace.Instance : PdfDeviceRgbColorSpace.Instance),
                PdfImageCompression.Flate);
        page.SetThumbnail(image);
    }

    /// <summary>A rendered page: pooled samples for Flate, or the encoded JPEG file for DCT.</summary>
    private sealed class RenderedThumbnail(byte[]? samples, int length, int width, int height, bool gray, byte[]? jpeg) : IDisposable
    {
        public byte[]? Samples { get; private set; } = samples;

        public int Length => length;

        public int Width => width;

        public int Height => height;

        public bool Gray => gray;

        public byte[]? Jpeg => jpeg;

        public void Dispose()
        {
            if (Samples is not null)
            {
                ArrayPool<byte>.Shared.Return(Samples);
                Samples = null;
            }
        }
    }
}
