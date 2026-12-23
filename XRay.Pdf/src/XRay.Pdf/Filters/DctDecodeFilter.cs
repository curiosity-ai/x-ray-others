using System.Buffers;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters.Dct;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Filters;

/// <summary>
/// The <c>DCTDecode</c> filter: JPEG baseline, extended sequential and progressive image data, Huffman- or arithmetic-coded, 8- or
/// 12-bit, decoded in managed code to 8-bit samples, interleaved, in the §8.9.3 layout. Decode only.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.4.8 (DCTDecode, Table 13 <c>ColorTransform</c>; progressive JPEG from PDF 1.3); ITU-T T.81 (ISO/IEC 10918-1)
/// Annex B (interchange syntax), Annex C (Huffman tables), Annex D (the QM arithmetic decoder, its own 113-state probability
/// estimation, not the MQ decoder of JBIG2 and JPEG 2000), Annex E (decoder control, restart intervals), Annex F §F.2 (sequential
/// DCT decoding: baseline and extended, 8 and 12 bits, Huffman with up to four tables of each class or arithmetic coding with DAC
/// conditioning), Annex G (progressive DCT decoding: spectral selection and successive approximation, Huffman or arithmetic),
/// Annex A (MCU geometry, IDCT), Annex K.3 (typical tables, used when a scan's table was never defined); Adobe Technical Note
/// #5116 (APP14 marker, colour transforms, replication upsampling). §8.9.5.1 Table 87: the filter always delivers 8 bits per
/// component, whatever the image dictionary says, so 12-bit samples are reduced to 8 bits (reported as <c>DctPrecisionReduced</c>,
/// Information).
/// </para>
/// <para>
/// Samples equal libjpeg-turbo's with <c>-dct int -nosmooth</c> (the islow IDCT and the integer YCbCr tables are ported from the
/// Independent JPEG Group's software; see THIRD-PARTY-NOTICES.txt): subsampled components are replicated, as Adobe's DCTDecode
/// does, never interpolated. Three components are converted from YCbCr to RGB and four from YCCK to CMYK when the Adobe APP14
/// segment's transform code says so (Table 13: a present APP14 segment decides and <c>ColorTransform</c> is ignored), else when
/// <c>ColorTransform</c> is 1, else (three components only) unless the components are identified as R, G, B. The codec never
/// inverts samples: an Adobe-inverted CMYK image carries its own <c>Decode</c> array, which the image layer applies (§8.9.5.2).
/// Frames of 1 to 32 components are decoded (T.81 §B.2.2 allows 255; a PDF colour space has at most 32); more than four, which
/// T.81 §B.2.3 codes in several scans, are delivered untransformed, interleaved in frame order.
/// </para>
/// <para>
/// Never decoded (<c>DctProcessUnsupported</c>, Error, no samples): the lossless and hierarchical processes, which PDF does not
/// use.
/// </para>
/// <para>
/// Lenient repair, each reported once per image: junk before SOI or between segments is skipped; undefined Huffman tables fall
/// back to Annex K; a frame height of 0 comes from the DNL segment or the image dictionary; restart markers out of sequence are
/// resynchronized; data that ends early leaves the missing blocks mid-grey (<see cref="DecodedImage.DecodedRows"/> on the image
/// path, except that a truncated progressive image keeps every row its first DC scan reached); invalid progressive scans are
/// skipped and out-of-order ones decoded as given; a missing quantization table or an unusable frame decodes nothing. Strict mode
/// throws at the first deviation.
/// </para>
/// <para>
/// Reduced resolutions: asked for a reduction by <see cref="ImageFilterContext.Reduction"/> (1/2, 1/4 or 1/8,
/// <see cref="ImageHeader.MaxReduction"/> 3), the image path decodes every block with a reduced IDCT ported from libjpeg-turbo's
/// <c>jidctred.c</c>, and gives each subsampled component a larger IDCT instead of upsampling it where the factors allow
/// (<c>jdmaster.c</c>), so the ⌈W / s⌉ x ⌈H / s⌉ samples equal <c>djpeg -scale 1/s -dct int -nosmooth</c>'s. At 1/8, a
/// progressive image whose every component reduces to its DC skips the AC scans. Only viewers ask for it; the plain filter path
/// and every other decode are at full resolution.
/// </para>
/// <para>
/// Stateless and thread-safe; a decode allocates nothing per block or row (the per-image buffers are pooled).
/// </para>
/// </remarks>
public sealed class DctDecodeFilter : IImageFilter, ISlicedImageFilter
{
    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §7.4.8: <c>DCTDecode</c>; abbreviated <c>DCT</c> in inline images (§8.9.7, Table 92).</remarks>
    public CosName Name => FilterNames.DctDecode;

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §7.4.8 and §8.9.3: rows of width x components bytes, top to bottom, the colour transform applied. Nothing is
    /// written when the data has no decodable frame, has more pixels than the engine's <see cref="PdfOptions.MaxImagePixels"/>, or is
    /// larger than <see cref="FilterContext.MaxDecodedLength"/>.
    /// </remarks>
    public void Decode(ReadOnlyMemory<byte> encoded, IBufferWriter<byte> output, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(context);
        JpegDecoder decoder = JpegDecoder.Rent();
        try
        {
            ReadOnlySpan<byte> data = encoded.Span;
            if (!decoder.ReadHeaders(data, context, silent: false, DictionaryHeight(context)))
            {
                return;
            }

            long pixels = (long)decoder.Width * decoder.Height;
            long size = pixels * decoder.ComponentCount;
            if (pixels > context.MaxImagePixels)
            {
                // Issue 620 upstream: the image layer checks the pixel limit before it asks for samples; a DCT stream decoded as a plain
                // filter (a content or object stream, or DecodeStream) must not claim more pixels than it allows either.
                context.Report(
                    ImageDiagnostics.ImageTooLarge,
                    DiagnosticSeverity.Error,
                    FormattableString.Invariant($"The DCT image is not decoded: its {decoder.Width} x {decoder.Height} pixels are more than the {context.MaxImagePixels} allowed (PdfOptions.MaxImagePixels)."));
                return;
            }

            if (size > context.MaxDecodedLength)
            {
                context.Report(
                    ImageDiagnostics.ImageTooLarge,
                    DiagnosticSeverity.Error,
                    FormattableString.Invariant($"The DCT image is not decoded: its {size} bytes of samples are more than the {context.MaxDecodedLength} allowed."));
                return;
            }

            decoder.SelectColorTransform(ReadColorTransform(context));
            var sink = new BufferWriterRowSink(output, decoder.Width * decoder.ComponentCount);
            decoder.Decode(data, ref sink, context.MaxDecodedLength);
        }
        finally
        {
            JpegDecoder.Return(decoder);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ITU-T T.81 §B.2.2 (frame header: X, Y, Nf, P); ISO 32000-2 §8.9.5.1 Table 87 (always 8 bits per component). The header says
    /// the image decodes at 1/2, 1/4 and 1/8 too (<see cref="ImageHeader.MaxReduction"/> 3).
    /// </remarks>
    public bool TryReadHeader(ReadOnlySpan<byte> encoded, ImageFilterContext context, out ImageHeader header)
    {
        ArgumentNullException.ThrowIfNull(context);
        JpegDecoder decoder = JpegDecoder.Rent();
        try
        {
            if (!decoder.ReadHeaders(encoded, context.Filter, silent: true, context.Geometry.Height))
            {
                header = default;
                return false;
            }

            header = new ImageHeader(new ImageGeometry(decoder.Width, decoder.Height, decoder.ComponentCount, 8)) { ColorModel = decoder.ColorModel, MaxReduction = 3 };
            return true;
        }
        finally
        {
            JpegDecoder.Return(decoder);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §7.4.8 and §8.9.3. The image reports its <see cref="DecodedImage.ColorModel"/> (Gray, RGB or CMYK by component
    /// count), the APP14 <see cref="DecodedImage.AdobeTransform"/> and whether a colour transform was applied. With
    /// <see cref="ImageFilterContext.Reduction"/> 1 to 3 (more is read as 3) it is decoded at 1/2, 1/4 or 1/8
    /// (<see cref="DecodedImage.Reduction"/>).
    /// </remarks>
    public DecodedImage? DecodeImage(ReadOnlyMemory<byte> encoded, ImageFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        JpegDecoder decoder = JpegDecoder.Rent();
        DecodedImageBuilder? image = null;
        try
        {
            ReadOnlySpan<byte> data = encoded.Span;
            if (!decoder.ReadHeaders(data, context.Filter, silent: false, context.Geometry.Height))
            {
                return null;
            }

            decoder.SelectColorTransform(ReadColorTransform(context.Filter));
            decoder.SetReduction(context.Reduction);
            if (!context.TryCreateImage(new ImageGeometry(decoder.OutputWidth, decoder.OutputHeight, decoder.ComponentCount, 8), out image))
            {
                return null;
            }

            var sink = new ImageRowSink(image);
            if (!decoder.Decode(data, ref sink, context.MaxDecodedLength))
            {
                return null;
            }

            image.DecodedRows = decoder.DecodedRows;
            image.Reduction = decoder.Reduction;
            image.ColorModel = decoder.ColorModel;
            image.AdobeTransform = decoder.AdobeTransform;
            image.ColorTransformApplied = decoder.ColorTransformApplied;
            DecodedImage decoded = image.Build();
            image = null;
            return decoded;
        }
        finally
        {
            image?.Dispose();
            JpegDecoder.Return(decoder);
        }
    }

    /// <summary>Starts a decode of the image path that runs in slices, pausing between MCU rows.</summary>
    /// <param name="encoded">The data.</param>
    /// <param name="context">The image's values and limits.</param>
    /// <returns>The job; its samples equal <see cref="DecodeImage"/>'s.</returns>
    /// <remarks>ISO 32000-2 §7.4.8; ITU-T T.81 §E.2.3.</remarks>
    ImageDecodeJob ISlicedImageFilter.BeginDecodeImage(ReadOnlyMemory<byte> encoded, ImageFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new SlicedDecode(encoded, context);
    }

    /// <summary>A DCT decode in slices: the decoder (rented for the job) and the image being written keep the state between them.</summary>
    private sealed class SlicedDecode(ReadOnlyMemory<byte> encoded, ImageFilterContext context) : ImageDecodeJob
    {
        private JpegDecoder? _decoder;
        private DecodedImageBuilder? _image;
        private bool _done;

        public override bool Continue(long deadline, CancellationToken cancellationToken)
        {
            if (_done)
            {
                return true;
            }

            bool finished = false;
            try
            {
                ReadOnlySpan<byte> data = encoded.Span;
                if (_decoder is null)
                {
                    _decoder = JpegDecoder.Rent();
                    if (!_decoder.ReadHeaders(data, context.Filter, silent: false, context.Geometry.Height))
                    {
                        finished = true;
                        return true;
                    }

                    _decoder.SelectColorTransform(ReadColorTransform(context.Filter));
                    _decoder.SetReduction(context.Reduction);
                    if (!context.TryCreateImage(new ImageGeometry(_decoder.OutputWidth, _decoder.OutputHeight, _decoder.ComponentCount, 8), out _image))
                    {
                        finished = true;
                        return true;
                    }
                }

                if (_image is null)
                {
                    finished = true;
                    return true;
                }

                _decoder.Reporter.Deadline = deadline;
                _decoder.Reporter.SliceToken = cancellationToken;
                var sink = new ImageRowSink(_image);
                JpegDecodeResult result = _decoder.Continue(data, ref sink, context.MaxDecodedLength);
                if (result == JpegDecodeResult.Paused)
                {
                    return false;
                }

                finished = true;
                if (result == JpegDecodeResult.Done)
                {
                    _image.DecodedRows = _decoder.DecodedRows;
                    _image.Reduction = _decoder.Reduction;
                    _image.ColorModel = _decoder.ColorModel;
                    _image.AdobeTransform = _decoder.AdobeTransform;
                    _image.ColorTransformApplied = _decoder.ColorTransformApplied;
                    Result = _image.Build();
                    _image = null;
                }

                return true;
            }
            catch
            {
                finished = true;
                throw;
            }
            finally
            {
                if (finished)
                {
                    Release();
                }
            }
        }

        public override void Dispose() => Release();

        private void Release()
        {
            _done = true;
            _image?.Dispose();
            _image = null;
            if (_decoder is not null)
            {
                JpegDecoder.Return(_decoder);
                _decoder = null;
            }
        }
    }

    /// <summary>Reads <c>ColorTransform</c> from the parameters: 0 or 1, or -1 when absent or invalid.</summary>
    private static int ReadColorTransform(FilterContext context) => (int)context.ReadInteger(FilterNames.ColorTransform, -1, 0, 1);

    /// <summary>The image dictionary's <c>Height</c>, for a frame whose number of lines is 0 without a DNL segment.</summary>
    private static int DictionaryHeight(FilterContext context) =>
        context.StreamDictionary.TryGetValue(ImageNames.Height, out CosObject? value) && context.Resolve(value) is CosInteger { Value: > 0 and <= int.MaxValue } height
            ? (int)height.Value
            : 0;
}
