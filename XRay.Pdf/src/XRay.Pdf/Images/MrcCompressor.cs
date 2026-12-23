using System.Buffers;
using System.Globalization;
using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images.Editing;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf.Images;

/// <summary>
/// Mixed raster content compression of scanned pages: each full-page 8-bit Gray or RGB image becomes a form XObject that
/// paints a low-resolution JPEG background, then a low-resolution JPEG foreground through a Group 4 text mask at the scan's resolution.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.9.6.3 (explicit masking: the mask need not share its image's resolution), §8.9.6.2 (the mask's samples),
/// §8.10.1 (form XObjects), §7.4.6 (<c>CCITTFaxDecode</c>, through <see cref="CcittFaxEncoder"/>) and §7.4.8 (<c>DCTDecode</c>,
/// through <see cref="DctEncoder"/>). <see cref="MrcSegmenter"/> makes the layers.
/// </para>
/// <para>
/// The form's bounding box is the unit square and its matrix the identity, so it covers exactly what the image covered under the
/// same CTM; its content paints the background, then the masked foreground. The content streams are not edited: every
/// <c>XObject</c> resource entry naming the image (on any page, form, pattern or Type 3 font) is pointed at the form, so the
/// marked content around each <c>Do</c> (a <c>Figure</c>, an artifact) stays, and an image painted on several pages is replaced once.
/// The image's <c>OC</c> entry moves to the form. The old image stream is not changed, so views of it stay valid.
/// </para>
/// </remarks>
internal static class MrcCompressor
{
    /// <summary>The share of the crop box an image must cover to be a scanned page.</summary>
    private const double MinCoverage = 0.8;

    private static readonly CosName FormName = new("Form");
    private static readonly CosName BBox = new("BBox");
    private static readonly CosName K = new("K");
    private static readonly CosName Columns = new("Columns");
    private static readonly CosName Rows = new("Rows");
    private static readonly CosName BackgroundName = new("MrcBg");
    private static readonly CosName ForegroundName = new("MrcFg");
    private static readonly byte[] Content = Encoding.ASCII.GetBytes("/MrcBg Do /MrcFg Do\n");

    /// <summary>Replaces the full-page images of <paramref name="page"/> with their MRC layers; returns how many images were replaced.</summary>
    public static int Compress(PdfPage page, PdfMrcOptions options)
    {
        PdfDocument document = page.Document;
        PdfRectangle crop = page.CropBox;
        double cropArea = Math.Abs(crop.Width * crop.Height);
        if (!(cropArea > 0))
        {
            return 0;
        }

        var seen = new HashSet<CosStream>(ReferenceEqualityComparer.Instance);
        var replacements = new List<(CosStream Image, Layers Layers)>();
        foreach (ExtractedImage placement in page.ExtractImages())
        {
            if (placement.Image is not { IsInline: false, Stream: { } stream } image || Coverage(placement.Bounds, crop) / cropArea < MinCoverage
                || !seen.Add(stream))
            {
                continue;
            }

            if (Build(document, image, stream, placement.Ctm, page.UserUnit, options) is { } layers)
            {
                replacements.Add((stream, layers));
            }
        }

        if (replacements.Count == 0)
        {
            return 0;
        }

        return AnnotationEditing.Atomically(() =>
        {
            int replaced = 0;
            foreach ((CosStream image, Layers layers) in replacements)
            {
                CosReference form = Add(document, image, layers);
                if (ImageEditing.Retarget(document, image, form) > 0)
                {
                    replaced++;
                }
            }

            document.RequireFeature(VersionedFeatures.ImageMasks);
            return replaced;
        });
    }

    /// <summary>The area of the part of <paramref name="bounds"/> inside <paramref name="crop"/>.</summary>
    private static double Coverage(PdfRectangle bounds, PdfRectangle crop)
    {
        double width = Math.Min(bounds.Right, crop.Right) - Math.Max(bounds.Left, crop.Left);
        double height = Math.Min(bounds.Top, crop.Top) - Math.Max(bounds.Bottom, crop.Bottom);
        return width > 0 && height > 0 ? width * height : 0;
    }

    /// <summary>Segments and encodes one image, or reports why it is kept and returns <see langword="null"/>.</summary>
    private static Layers? Build(PdfDocument document, PdfImage image, CosStream stream, Matrix ctm, double userUnit, PdfMrcOptions options)
    {
        if (Refusal(image) is { } refusal)
        {
            return Skip(document, image, refusal);
        }

        int width = image.Width;
        int height = image.Height;
        double horizontal = Math.Sqrt((ctm.A * ctm.A) + (ctm.B * ctm.B)) * userUnit;
        double vertical = Math.Sqrt((ctm.C * ctm.C) + (ctm.D * ctm.D)) * userUnit;
        double resolution = Math.Min(width * 72 / horizontal, height * 72 / vertical);
        if (!double.IsFinite(resolution) || !(resolution > 0))
        {
            return Skip(document, image, "its placement has no size");
        }

        using DecodedImage? decoded = image.Decode();
        int components = image.ColorSpace!.ComponentCount;
        if (decoded is null)
        {
            return Skip(document, image, "it could not be decoded");
        }

        if (!Matches(decoded, width, height, components))
        {
            return Skip(document, image, "its decoded samples do not match its dictionary");
        }

        int maskWidth = Scaled(width, options.MaskResolution / resolution, width);
        int maskHeight = Scaled(height, options.MaskResolution / resolution, height);
        double layerScale = Math.Min(options.BackgroundResolution, options.MaskResolution) / resolution;
        int layerWidth = Scaled(width, layerScale, maskWidth);
        int layerHeight = Scaled(height, layerScale, maskHeight);
        double maskResolution = resolution * maskWidth / width;
        int tile = Math.Clamp((int)Math.Round(maskResolution / 5), 16, 128);
        int minArea = Math.Max(1, (int)Math.Round(3 * maskResolution * maskResolution / (300.0 * 300.0)));

        int layerLength = layerWidth * layerHeight * components;
        int maskLength = MrcSegmenter.MaskStride(maskWidth) * maskHeight;
        byte[]? reduced = null;
        byte[] mask = ArrayPool<byte>.Shared.Rent(maskLength);
        byte[] background = ArrayPool<byte>.Shared.Rent(layerLength);
        byte[] foreground = ArrayPool<byte>.Shared.Rent(layerLength);
        try
        {
            ReadOnlySpan<byte> samples = decoded.Samples;
            if (maskWidth < width || maskHeight < height)
            {
                int length = maskWidth * maskHeight * components;
                reduced = ArrayPool<byte>.Shared.Rent(length);
                ImageResampler.Resample(samples, width, height, components, 8, 8, maskWidth, maskHeight, 8, reduced);
                samples = reduced.AsSpan(0, length);
            }

            long text = MrcSegmenter.Segment(
                samples, maskWidth, maskHeight, components, tile, minArea, layerWidth, layerHeight, mask, background, foreground);
            if (text == 0)
            {
                return Skip(document, image, "no text was found in it");
            }

            byte[] backgroundData = Dct(background.AsSpan(0, layerLength), layerWidth, layerHeight, options.BackgroundJpegQuality);
            byte[] foregroundData = Dct(foreground.AsSpan(0, layerLength), layerWidth, layerHeight, options.BackgroundJpegQuality);
            CosDictionary parameters = new()
            {
                [K] = new CosInteger(-1),
                [Columns] = new CosInteger(maskWidth),
                [Rows] = new CosInteger(maskHeight),
            };
            using var output = new PooledBufferWriter(Math.Max(256, maskLength / 8), Array.MaxLength);
            new CcittFaxEncoder(maskWidth).Encode(
                mask.AsSpan(0, maskLength),
                output,
                new StreamEncoderContext
                {
                    Parameters = parameters,
                    StreamDictionary = new CosDictionary { [FilterNames.Filter] = FilterNames.CcittFaxDecode, [FilterNames.DecodeParms] = parameters },
                });
            byte[] maskData = output.WrittenSpan.ToArray();

            long total = (long)backgroundData.Length + foregroundData.Length + maskData.Length;
            if (total >= stream.EncodedLength)
            {
                return Skip(document, image, string.Create(CultureInfo.InvariantCulture, $"its layers ({total} bytes) would not be smaller than the image ({stream.EncodedLength} bytes)"));
            }

            return new Layers(layerWidth, layerHeight, backgroundData, foregroundData, maskWidth, maskHeight, parameters, maskData);
        }
        finally
        {
            if (reduced is not null)
            {
                ArrayPool<byte>.Shared.Return(reduced);
            }

            ArrayPool<byte>.Shared.Return(mask);
            ArrayPool<byte>.Shared.Return(background);
            ArrayPool<byte>.Shared.Return(foreground);
        }
    }

    /// <summary>Why a full-page image cannot be split, or <see langword="null"/> when it can.</summary>
    private static string? Refusal(PdfImage image)
    {
        if (image.IsImageMask)
        {
            return "it is an image mask";
        }

        if (image.BitsPerComponent != 8 || image.ColorSpace is not { } space)
        {
            return "it is not an 8-bit image";
        }

        if (space.Family is not (PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb or PdfColorSpaceFamily.CalGray
                or PdfColorSpaceFamily.CalRgb or PdfColorSpaceFamily.IccBased)
            || space.ComponentCount is not (1 or 3))
        {
            return "it is not a Gray or RGB image";
        }

        if (image.MaskKind != PdfImageMaskKind.None || image.SoftMaskInData != PdfSoftMaskInData.None)
        {
            return "it has a mask";
        }

        if (image.Dictionary.ContainsKey(ImageNames.Decode))
        {
            return "it has a Decode array";
        }

        return image.StructParent is not null ? "it is a structure element's object of its own (StructParent)" : null;
    }

    /// <summary>Whether the decode is the whole image the dictionary describes, 8 bits per component, without a codec's own color.</summary>
    private static bool Matches(DecodedImage decoded, int width, int height, int components) =>
        decoded.Geometry.Width == width && decoded.Geometry.Height == height && decoded.Geometry.Components == components
        && decoded.Geometry.BitsPerComponent == 8 && decoded.StorageBits == 8 && decoded.Stride == width * components
        && decoded.Reduction == 0 && decoded.DecodedRows == height && !decoded.SamplesInverted && decoded.Alpha is null
        && decoded.Palette.IsEmpty;

    private static int Scaled(int size, double scale, int most) => Math.Clamp((int)Math.Round(size * Math.Min(1, scale)), 1, most);

    private static byte[] Dct(ReadOnlySpan<byte> samples, int width, int height, int quality)
    {
        var scratch = new CosDictionary
        {
            [ImageNames.Width] = new CosInteger(width),
            [ImageNames.Height] = new CosInteger(height),
            [ImageNames.BitsPerComponent] = new CosInteger(8),
        };
        using var output = new PooledBufferWriter(Math.Max(256, samples.Length / 8), Array.MaxLength);
        new DctEncoder(quality).Encode(samples, output, new StreamEncoderContext { StreamDictionary = scratch });
        return output.WrittenSpan.ToArray();
    }

    /// <summary>Adds the mask, the two color layers and the form that paints them; returns the form.</summary>
    private static CosReference Add(PdfDocument document, CosStream image, Layers layers)
    {
        CosDictionary original = image.Dictionary;
        CosObject space = original.TryGetValue(ImageNames.ColorSpace, out CosObject? value) ? value : ImageNames.DeviceRgb;
        CosReference mask = document.AddObject(new CosStream(
            new CosDictionary
            {
                [ImageNames.Type] = ImageNames.XObject,
                [ImageNames.Subtype] = ImageNames.Image,
                [ImageNames.Width] = new CosInteger(layers.MaskWidth),
                [ImageNames.Height] = new CosInteger(layers.MaskHeight),
                [ImageNames.ImageMask] = CosBoolean.True,
                [ImageNames.BitsPerComponent] = new CosInteger(1),
                [FilterNames.Filter] = FilterNames.CcittFaxDecode,
                [FilterNames.DecodeParms] = layers.MaskParameters,
            },
            layers.Mask));
        CosReference background = document.AddObject(new CosStream(Layer(original, space, layers.LayerWidth, layers.LayerHeight), layers.Background));
        CosDictionary foregroundDictionary = Layer(original, space, layers.LayerWidth, layers.LayerHeight);
        foregroundDictionary[ImageNames.Mask] = mask;
        CosReference foreground = document.AddObject(new CosStream(foregroundDictionary, layers.Foreground));

        var form = new CosDictionary
        {
            [ImageNames.Type] = ImageNames.XObject,
            [ImageNames.Subtype] = FormName,
            [BBox] = new CosArray { new CosInteger(0), new CosInteger(0), new CosInteger(1), new CosInteger(1) },
            [KnownNames.Resources] = new CosDictionary
            {
                [FileAndLayerNames.XObject] = new CosDictionary { [BackgroundName] = background, [ForegroundName] = foreground },
            },
        };
        if (original.TryGetValue(ImageNames.OC, out CosObject? optional))
        {
            form[ImageNames.OC] = optional;
        }

        return document.AddObject(new CosStream(form, (byte[])Content.Clone()));
    }

    /// <summary>A DCT color layer's dictionary, in the scan's color space and with its rendering intent.</summary>
    private static CosDictionary Layer(CosDictionary original, CosObject space, int width, int height)
    {
        var dictionary = new CosDictionary
        {
            [ImageNames.Type] = ImageNames.XObject,
            [ImageNames.Subtype] = ImageNames.Image,
            [ImageNames.Width] = new CosInteger(width),
            [ImageNames.Height] = new CosInteger(height),
            [ImageNames.ColorSpace] = space,
            [ImageNames.BitsPerComponent] = new CosInteger(8),
            [FilterNames.Filter] = FilterNames.DctDecode,
        };
        if (original.TryGetValue(ImageNames.Intent, out CosObject? intent))
        {
            dictionary[ImageNames.Intent] = intent;
        }

        return dictionary;
    }

    private static Layers? Skip(PdfDocument document, PdfImage image, string reason)
    {
        document.DiagnosticSink.Report(
            ImageDiagnostics.MrcCompressionSkipped,
            DiagnosticSeverity.Information,
            $"A full-page image is kept as it is, not split into mixed raster content layers: {reason}.",
            offset: null,
            image.Reference);
        return null;
    }

    /// <summary>The encoded layers of one image.</summary>
    private sealed record Layers(
        int LayerWidth,
        int LayerHeight,
        byte[] Background,
        byte[] Foreground,
        int MaskWidth,
        int MaskHeight,
        CosDictionary MaskParameters,
        byte[] Mask);
}
