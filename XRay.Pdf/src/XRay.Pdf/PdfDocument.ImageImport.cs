using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Images;
using XRay.Pdf.Images.Import;
using XRay.Pdf.Images.Png;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <summary>Importing images: TIFF, GIF, BMP and WebP files, and any of the supported formats by their signature.</summary>
public sealed partial class PdfDocument
{
    private static readonly CosName CcittK = new("K");
    private static readonly CosName CcittColumns = new("Columns");
    private static readonly CosName CcittRows = new("Rows");
    private static readonly CosName CcittBlackIs1 = new("BlackIs1");
    private static readonly CosName CcittEncodedByteAlign = new("EncodedByteAlign");
    private static readonly CosName CcittEndOfLine = new("EndOfLine");

    /// <summary>Creates one image XObject per page of a TIFF file, or returns the ones this document already has for the same file.</summary>
    /// <param name="tiff">The TIFF file: baseline TIFF 6.0 with the common extensions (see the remarks).</param>
    /// <returns>The images, one per page (image file directory) in file order; reduced-resolution images (thumbnails) are skipped.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="tiff"/> is not a TIFF file, has no page, is malformed (a directory, strip or tile outside the file, a missing
    /// required field), or has a page with more pixels than <see cref="PdfOptions.MaxImagePixels"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// A page uses what the importer does not read: old-style JPEG (compression 6), BigTIFF, floating-point or signed samples,
    /// samples other than 1, 2, 4, 8 or 16 bits, or a photometric interpretation other than those in the remarks.
    /// </exception>
    /// <remarks>
    /// <para>
    /// TIFF 6.0 (Adobe, 1992) and TIFF Technical Note 2: both byte orders, strips and tiles, chunky and planar samples
    /// (<c>PlanarConfiguration</c> 1 and 2) of 1, 2, 4, 8 and 16 bits; WhiteIsZero and BlackIsZero become <c>DeviceGray</c>, RGB
    /// <c>DeviceRGB</c>, palette an <c>Indexed</c> space (ISO 32000-2 §8.6.6.3), CMYK (<c>PhotometricInterpretation</c> 5)
    /// <c>DeviceCMYK</c>, and YCbCr JPEG data <c>DeviceRGB</c>; an embedded ICC profile of the right number of components becomes an
    /// <c>ICCBased</c> space.
    /// </para>
    /// <para>
    /// CCITT data (compression 2, 3 and 4) passes through as <c>CCITTFaxDecode</c> data (§7.4.6, Table 11) with <c>K</c>,
    /// <c>Columns</c>, <c>Rows</c>, <c>BlackIs1</c>, <c>EndOfLine</c> and <c>EncodedByteAlign</c> set from the compression,
    /// <c>T4Options</c> and the photometric interpretation, bit-reversed when <c>FillOrder</c> is 2, when the page is one strip; Modified
    /// Huffman data (compression 2) in several strips is joined, since its rows are independent and byte-aligned. Group 3 and Group 4
    /// data in several strips cannot be joined (each strip starts from a white reference line and ends with RTC or EOFB) and is
    /// decoded. JPEG data (compression 7) in one strip or tile of the page's size passes through as <c>DCTDecode</c> data (§7.4.8)
    /// with the <c>JPEGTables</c> merged in. Everything else is decoded (none, LZW with or without the horizontal predictor, Deflate,
    /// PackBits, and CCITT or JPEG data that cannot pass through) and written as <c>FlateDecode</c> data with the PNG predictors
    /// (§7.4.4.4). CCITT and LZW are PDF 1.0, Flate 1.2, 16-bit samples 1.5; each feature's version is recorded.
    /// </para>
    /// <para>
    /// The first extra sample, when <c>ExtraSamples</c> says it is associated or unassociated alpha, becomes a soft mask (<c>SMask</c>,
    /// PDF 1.4, §11.6.5.2) unless every pixel is opaque; associated (premultiplied) alpha gets a <c>Matte</c> of 0 (§11.6.5.3). A
    /// strip or tile whose byte count is wrong is read up to the next one, and other benign repairs are made, each recorded as an
    /// <see cref="ImageDiagnostics.ImageImportRepaired"/> diagnostic, which throws in strict mode. A mutation.
    /// </para>
    /// </remarks>
    public IReadOnlyList<PdfImage> CreateImagesFromTiff(ReadOnlySpan<byte> tiff)
    {
        List<long> pages = ListTiffPages(tiff, out bool little);
        string hash = Hash(tiff);
        var images = new PdfImage[pages.Count];
        for (int i = 0; i < images.Length; i++)
        {
            images[i] = TiffPage(tiff, hash, pages[i], little, i);
        }

        return images;
    }

    /// <summary>Creates an image XObject from one page of a TIFF file, or returns the one this document already has for it.</summary>
    /// <param name="tiff">The TIFF file, as for <see cref="CreateImagesFromTiff"/>.</param>
    /// <param name="pageIndex">The page, from 0, counted as <see cref="CreateImagesFromTiff"/> counts them.</param>
    /// <returns>The image, the same object <see cref="CreateImagesFromTiff"/> returns for that page.</returns>
    /// <exception cref="ArgumentException">As for <see cref="CreateImagesFromTiff"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is negative or not less than the number of pages.</exception>
    /// <exception cref="NotSupportedException">As for <see cref="CreateImagesFromTiff"/>.</exception>
    /// <remarks>ISO 32000-2 §8.9.5. As <see cref="CreateImagesFromTiff"/>, reading only the page asked for. A mutation.</remarks>
    public PdfImage CreateImageFromTiff(ReadOnlySpan<byte> tiff, int pageIndex)
    {
        List<long> pages = ListTiffPages(tiff, out bool little);
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, pages.Count);
        return TiffPage(tiff, Hash(tiff), pages[pageIndex], little, pageIndex);
    }

    /// <summary>Creates an image XObject from the first image of a GIF file, or returns the one this document already has for the same file.</summary>
    /// <param name="gif">The GIF file (GIF87a or GIF89a).</param>
    /// <returns>The image: palette indices in an <c>Indexed</c> space over <c>DeviceRGB</c>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="gif"/> is not a GIF file, has no image or color table, is malformed, or has more pixels than
    /// <see cref="PdfOptions.MaxImagePixels"/>.
    /// </exception>
    /// <remarks>
    /// ISO 32000-2 §8.9.5, §8.6.6.3 (Indexed) and §8.9.6.4 (color key masks); GIF89a (CompuServe, 1990). The first image descriptor,
    /// at its own size: LZW-decoded (Appendix F), interlaced rows put back in order (Appendix E), the local color table or else the
    /// global one as the <c>Indexed</c> lookup, the indices at 1, 2, 4 or 8 bits as the table needs, written as <c>FlateDecode</c>
    /// data with the PNG predictors. The Graphic Control Extension's transparent index becomes a color key mask
    /// (<c>Mask [i i]</c>, PDF 1.3). Later frames of an animation are ignored (<see cref="CreateImagesFromGif"/> composites them). Image data that ends early keeps the pixels decoded
    /// (the rest are index 0), recorded as an <see cref="ImageDiagnostics.ImageImportRepaired"/> diagnostic. A mutation.
    /// </remarks>
    public PdfImage CreateImageFromGif(ReadOnlySpan<byte> gif)
    {
        string key = "Image|GIF|" + Hash(gif);
        if (Drawing.TryGet(key, out CosReference known))
        {
            return GetImage(known)!;
        }

        ImportedImage image;
        try
        {
            image = GifReader.Read(gif, Streams.MaxImagePixels);
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(gif), e);
        }

        using (image)
        {
            return WriteImported(image, key);
        }
    }

    /// <summary>Creates one image XObject per frame of a GIF file, each composited as the animation shows it, or returns the ones this document already has.</summary>
    /// <param name="gif">The GIF file (GIF87a or GIF89a).</param>
    /// <returns>
    /// The frames in file order. A file of one image that covers its logical screen gives the image <see cref="CreateImageFromGif"/>
    /// makes; otherwise every frame is the logical screen's size, 8-bit <c>DeviceRGB</c> with a soft mask where it is transparent.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="gif"/> is not a GIF file, has no image, its first image is malformed, or its logical screen or an image has more
    /// pixels than <see cref="PdfOptions.MaxImagePixels"/>.
    /// </exception>
    /// <remarks>
    /// ISO 32000-2 §8.9.5 and §11.6.5.2 (soft masks, PDF 1.4); GIF89a §20 to §23 (CompuServe, 1990). Each image is drawn on a canvas of
    /// the logical screen's size, transparent at the start, at its position and without its transparent index; before the next
    /// image, its Graphic Control Extension's disposal method is applied: 0 and 1 keep it, 2 restores its rectangle to the background
    /// (transparent, as browsers show it), 3 restores the canvas as it was before the image. Each frame is written as
    /// <c>FlateDecode</c> data with the PNG predictors. Data that ends early in a frame keeps what decoded; a damaged frame after the
    /// first ends the animation there, as does a frame after the first that would take the frames' samples (four bytes a pixel of
    /// the logical screen each) past <see cref="PdfOptions.MaxDecodedLength"/>; each is recorded as an
    /// <see cref="ImageDiagnostics.ImageImportRepaired"/> diagnostic. Delays and the loop count are not kept. A mutation.
    /// </remarks>
    public IReadOnlyList<PdfImage> CreateImagesFromGif(ReadOnlySpan<byte> gif)
    {
        int count;
        bool covers;
        try
        {
            (count, covers) = GifReader.Scan(gif);
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(gif), e);
        }

        if (count == 1 && covers)
        {
            return [CreateImageFromGif(gif)];
        }

        string hash = Hash(gif);
        if (Cached("GIF", hash, count) is { } cached)
        {
            return cached;
        }

        var images = new List<PdfImage>(count);
        var repairs = new List<string>();
        try
        {
            GifReader.ReadFrames(gif, Streams.MaxImagePixels, Streams.MaxDecodedLength, repairs, image =>
            {
                using (image)
                {
                    images.Add(WriteImported(image, FrameKey("GIF", hash, images.Count)));
                }
            });
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(gif), e);
        }

        foreach (string repair in repairs)
        {
            _diagnostics.Report(ImageDiagnostics.ImageImportRepaired, DiagnosticSeverity.Warning, repair);
        }

        return images;
    }

    /// <summary>Creates an image XObject from a WebP file (its image, or the first frame of an animation), or returns the one this document already has for it.</summary>
    /// <param name="webp">The WebP file: lossy (VP8), lossless (VP8L) or extended, still or animated.</param>
    /// <returns>The image: 8-bit <c>DeviceRGB</c>, or <c>ICCBased</c> from an embedded profile, with a soft mask for its alpha.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="webp"/> is not a WebP file, is malformed (a chunk past the end, a bitstream that is not a key frame or not
    /// VP8L version 0, a damaged prefix code, an image smaller than its canvas), or has more pixels than
    /// <see cref="PdfOptions.MaxImagePixels"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §8.9.5, §8.6.5.5 (ICCBased) and §11.6.5.2 (soft masks, PDF 1.4); RFC 9649 (WebP) and RFC 6386 (VP8). The decoder is
    /// managed: lossy images are VP8 key frames (boolean entropy decoding, intra prediction, the inverse DCT and WHT, the normal or
    /// simple loop filter), converted from Y'CbCr 4:2:0 to RGB with bilinear chroma upsampling as libwebp's <c>dwebp</c> does;
    /// lossless images decode the VP8L transforms, prefix codes, backward references and color cache exactly. Alpha (the
    /// <c>ALPH</c> chunk, raw or lossless, with its filtering undone, or the VP8L alpha) becomes a soft mask unless every pixel is
    /// opaque. The pixels are written as <c>FlateDecode</c> data with the PNG predictors.
    /// </para>
    /// <para>
    /// The first frame of an animation is composited on the canvas as <see cref="CreateImagesFromWebP"/> composites it. A frame that
    /// ends early decodes the rest as zeros and is recorded as an <see cref="ImageDiagnostics.ImageImportRepaired"/> diagnostic.
    /// Metadata (EXIF, XMP) is not kept. A mutation.
    /// </para>
    /// </remarks>
    public PdfImage CreateImageFromWebP(ReadOnlySpan<byte> webp)
    {
        string hash = Hash(webp);
        string key = FrameKey("WEBP", hash, 0);
        if (Drawing.TryGet(key, out CosReference known))
        {
            return GetImage(known)!;
        }

        PdfImage? first = null;
        try
        {
            WebPReader.ReadFrames(webp, Streams.MaxImagePixels, Streams.MaxDecodedLength, 1, [], image =>
            {
                using (image)
                {
                    first = WriteImported(image, key);
                }
            });
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(webp), e);
        }

        return first!;
    }

    /// <summary>Creates one image XObject per frame of a WebP file, each composited as the animation shows it, or returns the ones this document already has.</summary>
    /// <param name="webp">The WebP file, as for <see cref="CreateImageFromWebP"/>.</param>
    /// <returns>The frames in file order: one for a still image; for an animation, each the canvas's size.</returns>
    /// <exception cref="ArgumentException">As for <see cref="CreateImageFromWebP"/>, or a frame leaves the canvas.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.9.5 and §11.6.5.2; RFC 9649 §2.7.1.1 and §2.7.2. Each frame (<c>ANMF</c>) is drawn on the canvas, transparent at
    /// the start, at its offset: alpha-blended over the canvas (non-premultiplied, in libwebp's arithmetic) or replacing it, as its
    /// blending method says; a frame whose disposal method is 1 has its rectangle cleared to transparent before the next frame.
    /// Every frame is decoded as for <see cref="CreateImageFromWebP"/>. The animation ends, with an
    /// <see cref="ImageDiagnostics.ImageImportRepaired"/> diagnostic, before a frame after the first that would take the frames'
    /// samples (four bytes a pixel of the canvas each) past <see cref="PdfOptions.MaxDecodedLength"/>. Durations and the loop count are
    /// not kept. A mutation.
    /// </remarks>
    public IReadOnlyList<PdfImage> CreateImagesFromWebP(ReadOnlySpan<byte> webp)
    {
        int count;
        try
        {
            count = WebPReader.CountFrames(webp);
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(webp), e);
        }

        string hash = Hash(webp);
        if (Cached("WEBP", hash, count) is { } cached)
        {
            return cached;
        }

        var images = new List<PdfImage>(count);
        var repairs = new List<string>();
        try
        {
            WebPReader.ReadFrames(webp, Streams.MaxImagePixels, Streams.MaxDecodedLength, count, repairs, image =>
            {
                using (image)
                {
                    images.Add(WriteImported(image, FrameKey("WEBP", hash, images.Count)));
                }
            });
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(webp), e);
        }

        foreach (string repair in repairs)
        {
            _diagnostics.Report(ImageDiagnostics.ImageImportRepaired, DiagnosticSeverity.Warning, repair);
        }

        return images;
    }

    /// <summary>Creates an image XObject from a Windows bitmap (BMP) file, or returns the one this document already has for the same file.</summary>
    /// <param name="bmp">The bitmap file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="bmp"/> is not a BMP file, is malformed (an unknown compression, a bit depth it does not allow, a missing color
    /// table or pixel data), or has more pixels than <see cref="PdfOptions.MaxImagePixels"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">The bitmap holds JPEG or PNG data (BI_JPEG, BI_PNG) or is an OS/2 Huffman or RLE24 bitmap.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.9.5, §8.6.6.3 and §11.6.5.2. Every header from BITMAPCOREHEADER to BITMAPV5HEADER: 1, 4 and 8 bits (and
    /// BI_RLE4, BI_RLE8) become indices into an <c>Indexed</c> space; 16, 24 and 32 bits (and BI_BITFIELDS) become 8-bit
    /// <c>DeviceRGB</c>, 16-bit pixels without bit fields being 5-5-5. An alpha mask (BI_BITFIELDS with a V3 or later header, or
    /// BI_ALPHABITFIELDS) becomes a soft mask unless every pixel is opaque. Bottom-up and top-down rows are both read. An embedded
    /// ICC profile (V5) becomes an <c>ICCBased</c> space. The samples are written as <c>FlateDecode</c> data with the PNG predictors.
    /// A mutation.
    /// </remarks>
    public PdfImage CreateImageFromBmp(ReadOnlySpan<byte> bmp)
    {
        string key = "Image|BMP|" + Hash(bmp);
        if (Drawing.TryGet(key, out CosReference known))
        {
            return GetImage(known)!;
        }

        ImportedImage image;
        try
        {
            image = BmpReader.Read(bmp, Streams.MaxImagePixels);
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(bmp), e);
        }

        using (image)
        {
            return WriteImported(image, key);
        }
    }

    /// <summary>Creates the image XObjects of an encoded image file of any supported format, chosen by its signature.</summary>
    /// <param name="encoded">A JPEG, PNG, TIFF, GIF, BMP or WebP file.</param>
    /// <returns>The images: one per page of a TIFF file, one per frame of a GIF or WebP animation, one for any other file.</returns>
    /// <exception cref="ArgumentException"><paramref name="encoded"/> has none of the six signatures, or the format's reader refuses it.</exception>
    /// <exception cref="NotSupportedException">The TIFF or BMP reader does not support a feature the file uses.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.9.5. The same as <see cref="CreateImageFromJpeg"/>, <see cref="CreateImageFromPng"/>,
    /// <see cref="CreateImagesFromTiff"/>, <see cref="CreateImagesFromGif"/>, <see cref="CreateImageFromBmp"/> or
    /// <see cref="CreateImagesFromWebP"/>. A mutation.
    /// </remarks>
    public IReadOnlyList<PdfImage> CreateImages(ReadOnlySpan<byte> encoded) => SniffImage(encoded) switch
    {
        ImageFormat.Jpeg => [CreateImageFromJpeg(encoded)],
        ImageFormat.Png => [CreateImageFromPng(encoded)],
        ImageFormat.Tiff => CreateImagesFromTiff(encoded),
        ImageFormat.Gif => CreateImagesFromGif(encoded),
        ImageFormat.Bmp => [CreateImageFromBmp(encoded)],
        ImageFormat.WebP => CreateImagesFromWebP(encoded),
        _ => throw new ArgumentException("The data is not a JPEG, PNG, TIFF, GIF, BMP or WebP file: it starts with none of their signatures.", nameof(encoded)),
    };

    /// <summary>Returns the format of an encoded image by its signature.</summary>
    internal static ImageFormat SniffImage(ReadOnlySpan<byte> encoded)
    {
        if (encoded is [0xFF, 0xD8, 0xFF, ..])
        {
            return ImageFormat.Jpeg;
        }

        if (PngReader.IsPng(encoded))
        {
            return ImageFormat.Png;
        }

        if (TiffReader.IsTiff(encoded))
        {
            return ImageFormat.Tiff;
        }

        if (GifReader.IsGif(encoded))
        {
            return ImageFormat.Gif;
        }

        if (WebPReader.IsWebP(encoded))
        {
            return ImageFormat.WebP;
        }

        return BmpReader.IsBmp(encoded) ? ImageFormat.Bmp : ImageFormat.Unknown;
    }

    /// <summary>The images of an encoded file with what the file says about their resolution and orientation (for <see cref="PdfImagePageExtensions"/>).</summary>
    internal List<(PdfImage Image, ImportedPlacement Placement)> CreatePlacedImages(ReadOnlySpan<byte> encoded)
    {
        // The placement is read again from the file's headers rather than kept per image, so the document carries no state for it.
        IReadOnlyList<PdfImage> images = CreateImages(encoded);
        var placed = new List<(PdfImage, ImportedPlacement)>(images.Count);
        ImageFormat format = SniffImage(encoded);
        List<long>? pages = format == ImageFormat.Tiff ? ListTiffPages(encoded, out _) : null;
        bool little = encoded is [(byte)'I', ..];
        for (int i = 0; i < images.Count; i++)
        {
            ImportedPlacement placement = format switch
            {
                ImageFormat.Tiff => TiffReader.ReadPlacement(encoded, pages![i], little),
                ImageFormat.Bmp => BmpReader.ReadPlacement(encoded),
                ImageFormat.Jpeg => ImageDensity.Jpeg(encoded),
                ImageFormat.Png => ImageDensity.Png(encoded),
                _ => default,
            };
            placed.Add((images[i], placement));
        }

        return placed;
    }

    private static string FrameKey(string format, string hash, int frame) =>
        string.Create(CultureInfo.InvariantCulture, $"Image|{format}|{hash}|frame{frame}");

    /// <summary>
    /// The frames this document already made from the same file, or <see langword="null"/>: every frame key from 0 up to the first
    /// missing one. The frames counted by a scan of the file are only the most there can be, since decoding ends the animation at
    /// the first damaged frame after the first; looking for that count would miss the cache and make the frames again.
    /// </summary>
    private List<PdfImage>? Cached(string format, string hash, int count)
    {
        var images = new List<PdfImage>(count);
        while (Drawing.TryGet(FrameKey(format, hash, images.Count), out CosReference known))
        {
            images.Add(GetImage(known)!);
        }

        return images.Count > 0 ? images : null;
    }

    private static List<long> ListTiffPages(ReadOnlySpan<byte> tiff, out bool little)
    {
        try
        {
            return TiffReader.ListPages(tiff, out little);
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(e.Message, nameof(tiff), e);
        }
    }

    private PdfImage TiffPage(ReadOnlySpan<byte> tiff, string hash, long offset, bool little, int index)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"Image|TIFF|{hash}|{index}");
        if (Drawing.TryGet(key, out CosReference known))
        {
            return GetImage(known)!;
        }

        ImportedImage image;
        try
        {
            image = TiffReader.ReadPage(tiff, offset, little, Streams.MaxImagePixels);
        }
        catch (InvalidDataException e)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"TIFF page {index}: {e.Message}"), nameof(tiff), e);
        }

        using (image)
        {
            return WriteImported(image, key);
        }
    }

    /// <summary>Writes an imported image as an image XObject (§8.9.5, Table 87) under <paramref name="key"/>, recording its repairs.</summary>
    private PdfImage WriteImported(ImportedImage image, string key)
    {
        foreach (string repair in image.Repairs)
        {
            _diagnostics.Report(ImageDiagnostics.ImageImportRepaired, DiagnosticSeverity.Warning, repair);
        }

        bool palette = image.ColorModel == ImportedColor.Palette;
        int components = palette ? 3 : image.Components;
        PdfColorSpace space = components switch
        {
            3 => PdfDeviceRgbColorSpace.Instance,
            4 => PdfDeviceCmykColorSpace.Instance,
            _ => PdfDeviceGrayColorSpace.Instance,
        };
        if (image.IccProfile is { } profile && IccProfileHeader.Parse(profile) is { IsSupportedForPdf: true } header && header.ComponentCount == components)
        {
            space = CreateIccBasedColorSpace(profile);
        }

        if (palette)
        {
            space = CreateIndexedColorSpace(space, image.Palette);
        }

        CosStream stream;
        switch (image.PassThrough)
        {
            case ImportedPassThrough.Ccitt:
                ImportedCcitt ccitt = image.Ccitt;
                var parameters = new CosDictionary
                {
                    [CcittK] = new CosInteger(ccitt.K),
                    [CcittColumns] = new CosInteger(image.Width),
                    [CcittRows] = new CosInteger(image.Height),
                };
                if (ccitt.EndOfLine)
                {
                    parameters[CcittEndOfLine] = CosBoolean.True;
                }

                if (ccitt.EncodedByteAlign)
                {
                    parameters[CcittEncodedByteAlign] = CosBoolean.True;
                }

                if (ccitt.BlackIs1)
                {
                    parameters[CcittBlackIs1] = CosBoolean.True;
                }

                stream = ImageStream(image.Width, image.Height, space, 1, FilterNames.CcittFaxDecode, parameters);
                stream.EncodedData = image.Encoded!;
                break;
            case ImportedPassThrough.Dct:
                CosDictionary? transform = image.ColorTransform >= 0 ? new CosDictionary { [FilterNames.ColorTransform] = new CosInteger(image.ColorTransform) } : null;
                stream = ImageStream(image.Width, image.Height, space, 8, FilterNames.DctDecode, transform);
                stream.EncodedData = image.Encoded!;
                break;
            default:
                stream = ImageStream(image.Width, image.Height, space, image.BitsPerComponent, FilterNames.FlateDecode, Predicted(image.Components, image.BitsPerComponent, image.Width));
                EncodeStream(stream, image.Color);
                break;
        }

        if (VersionedFeatures.ColorSpace(space) is { } feature)
        {
            RequireFeature(feature);
        }

        if (image.TransparentIndex >= 0)
        {
            stream.Dictionary[ImageNames.Mask] = new CosArray { new CosInteger(image.TransparentIndex), new CosInteger(image.TransparentIndex) };
            RequireFeature(VersionedFeatures.ImageMasks);
        }

        if (image.HasAlpha)
        {
            CosReference mask = SoftMask(image.Alpha, image.Width, image.Height, image.BitsPerComponent);
            stream.Dictionary[ImageNames.SMask] = mask;
            if (image.Premultiplied && !palette && Resolve(mask) is CosStream maskStream)
            {
                var matte = new CosArray();
                for (int i = 0; i < space.ComponentCount; i++)
                {
                    matte.Add(new CosInteger(0));
                }

                maskStream.Dictionary[ImageNames.Matte] = matte;
            }
        }

        RequireImageFeatures(image.BitsPerComponent);
        CosReference reference = Drawing.Add(key, stream);
        return GetImage(reference)!;
    }
}

/// <summary>The formats <see cref="PdfDocument.CreateImages"/> recognizes.</summary>
internal enum ImageFormat
{
    /// <summary>None of them.</summary>
    Unknown,

    /// <summary>JPEG (JFIF, Exif, Adobe).</summary>
    Jpeg,

    /// <summary>PNG.</summary>
    Png,

    /// <summary>TIFF.</summary>
    Tiff,

    /// <summary>GIF.</summary>
    Gif,

    /// <summary>BMP.</summary>
    Bmp,

    /// <summary>WebP.</summary>
    WebP,
}

/// <summary>What an image file says about an image's placement: resolution in pixels per inch (0 when unknown) and orientation (1 to 8).</summary>
internal readonly record struct ImportedPlacement(double DpiX, double DpiY, int Orientation);
