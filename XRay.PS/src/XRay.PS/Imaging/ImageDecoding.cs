// Ported from _materialize_image_resource and its decoders in image/raster_renderer.py: turns
// DCT and CCITT encoded image resources into raw samples for the rasterizer.

using XRay.PS.Rendering;

namespace XRay.PS.Imaging;

internal static class ImageDecoding
{
    /// <summary>Returns raw samples for an image resource: decoded for DCTDecode (always RGB) and
    /// CCITTFaxDecode (1-bit gray), the stored data otherwise or when decoding fails.</summary>
    public static (byte[] Data, int Width, int Height, string ColorSpace, int BitsPerComponent) Materialize(RenderImageResource resource)
    {
        var fallback = (resource.Data, resource.Width, resource.Height, resource.ColorSpace, resource.BitsPerComponent);
        if (resource.Filter == "CCITTFaxDecode")
            return DecodeCcitt(resource) ?? fallback;
        if (resource.Filter != "DCTDecode")
            return fallback;
        if (JpegDecoder.DecodeImage(resource.Data) is not { } decoded)
            return fallback;
        if (decoded.Mode == "CMYK")
        {
            // Deviation from the original, which took every CMYK JPEG for one with inverted
            // samples: what the filter gives is what the file has, and the image says with its
            // Decode array when that is inverted (PLRM 3.13.3, DCTDecode).
            var samples = new byte[decoded.Pixels.Length];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (byte)(255 - decoded.Pixels[i]);
            return (samples, decoded.Width, decoded.Height, "DeviceCMYK", 8);
        }
        return (decoded.ToRgb(), decoded.Width, decoded.Height, "DeviceRGB", 8);
    }

    /// <summary>How many samples of an image stand for one pixel of the output, in each
    /// direction; at least one.</summary>
    public static (int X, int Y) ReductionFor(int width, int height, double outputWidth, double outputHeight)
    {
        static int Factor(int samples, double pixels) => pixels > 0 && samples / pixels >= 2 ? (int)Math.Min(samples, samples / pixels) : 1;
        return (Factor(width, outputWidth), Factor(height, outputHeight));
    }

    /// <summary>The colors of raw samples, as RGBA with the alpha not multiplied in, each pixel the
    /// mean of <paramref name="fx"/> by <paramref name="fy"/> samples. Null for a color space or a
    /// depth it does not know, or too little data.</summary>
    public static (byte[] Rgba, int Width, int Height)? ToRgba(byte[] data, int width, int height, string colorSpace, int bits,
        double[]? decode, byte[]? softMask, int fx = 1, int fy = 1)
    {
        int components = colorSpace switch { "DeviceGray" => 1, "DeviceRGB" => 3, "DeviceCMYK" => 4, _ => 0 };
        if (components == 0 || width <= 0 || height <= 0 || bits is not (1 or 2 or 4 or 8 or 16))
            return null;
        long row = ((long)width * components * bits + 7) / 8;
        if (data.Length < row * height)
            return null;
        if (softMask is not null && softMask.Length < (long)width * height)
            softMask = null;
        // Sixteen-bit samples are read by their high byte.
        int depth = Math.Min(bits, 8), step = bits == 16 ? 2 : 1;
        int most = (1 << depth) - 1;
        var levels = new byte[components][];
        for (int c = 0; c < components; c++)
        {
            double low = decode?.Length >= components * 2 ? decode[2 * c] : 0.0, high = decode?.Length >= components * 2 ? decode[2 * c + 1] : 1.0;
            levels[c] = new byte[most + 1];
            for (int i = 0; i <= most; i++)
                levels[c][i] = (byte)Math.Round(Math.Clamp(low + (high - low) * i / most, 0.0, 1.0) * 255.0, MidpointRounding.AwayFromZero);
        }
        int outWidth = (width + fx - 1) / fx, outHeight = (height + fy - 1) / fy;
        var rgba = new byte[checked((int)Math.Min(4L * outWidth * outHeight, int.MaxValue + 1L))];
        var sums = new long[outWidth * 4];
        Span<int> v = stackalloc int[4];
        for (int oy = 0; oy < outHeight; oy++)
        {
            Internal.Guard.Check();
            Array.Clear(sums);
            int y1 = Math.Min(height, (oy + 1) * fy);
            for (int y = oy * fy; y < y1; y++)
            {
                long at = y * row;
                long sample = 0;
                for (int x = 0; x < width; x++)
                {
                    for (int c = 0; c < components; c++, sample++)
                    {
                        int value = depth == 8 ? data[at + sample * step] : (data[at + sample * depth / 8] >> (8 - depth - (int)(sample * depth % 8))) & most;
                        v[c] = levels[c][value];
                    }
                    int r = v[0], g = v[1], b = v[2];
                    if (components == 1)
                        g = b = r;
                    else if (components == 4)
                        (r, g, b) = (255 - Math.Min(255, r + v[3]), 255 - Math.Min(255, g + v[3]), 255 - Math.Min(255, b + v[3]));
                    int alpha = softMask is null ? 255 : softMask[(long)y * width + x];
                    int o = x / fx * 4;
                    sums[o] += r * alpha;
                    sums[o + 1] += g * alpha;
                    sums[o + 2] += b * alpha;
                    sums[o + 3] += alpha;
                }
            }
            for (int ox = 0; ox < outWidth; ox++)
            {
                long weight = sums[ox * 4 + 3];
                if (weight == 0)
                    continue;
                long count = (long)(Math.Min(width, (ox + 1) * fx) - ox * fx) * (y1 - oy * fy);
                int o = (oy * outWidth + ox) * 4;
                for (int c = 0; c < 3; c++)
                    rgba[o + c] = (byte)((sums[ox * 4 + c] + weight / 2) / weight);
                rgba[o + 3] = (byte)((weight + count / 2) / count);
            }
        }
        return (rgba, outWidth, outHeight);
    }

    /// <summary>How much of each pixel of a stencil mask is painted, 0 to 255, each pixel the mean
    /// of <paramref name="fx"/> by <paramref name="fy"/> samples.</summary>
    public static (byte[] Coverage, int Width, int Height)? ToCoverage(byte[] data, int width, int height, int bits, bool paintsOnes,
        double[]? decode, int fx = 1, int fy = 1)
    {
        if (!paintsOnes)
            decode = decode is { Length: >= 2 } ? [1.0 - decode[0], 1.0 - decode[1]] : [1.0, 0.0];
        if (ToRgba(data, width, height, "DeviceGray", bits, decode, null, fx, fy) is not var (rgba, w, h))
            return null;
        var coverage = new byte[w * h];
        for (int i = 0; i < coverage.Length; i++)
            coverage[i] = rgba[i * 4];
        return (coverage, w, h);
    }

    private static (byte[], int, int, string, int)? DecodeCcitt(RenderImageResource resource)
    {
        var parameters = resource.FilterParams;
        int width = resource.Width;
        int height = resource.Height;
        int columns = IntParam(parameters, "Columns", width != 0 ? width : 1728);
        if (columns == 0)
            columns = width != 0 ? width : 1728;
        int rows = IntParam(parameters, "Rows", height);
        if (rows == 0)
            rows = height;
        int k = IntParam(parameters, "K", 0);
        bool blackIs1 = parameters is not null && parameters.TryGetValue("BlackIs1", out var b) && Truthy(b);
        var mode = k < 0 ? CcittDecoder.Mode.Group4 : k == 0 ? CcittDecoder.Mode.Group3OneD : CcittDecoder.Mode.ModifiedHuffman;
        int imageWidth = Math.Max(1, columns);
        int imageHeight = Math.Max(1, rows > 0 ? rows : height);
        var bits = CcittDecoder.Decode(resource.Data, imageWidth, imageHeight, mode, blackIs1);
        if (bits is null)
            return null;
        return (bits, imageWidth, imageHeight, "DeviceGray", 1);
    }

    private static int IntParam(IReadOnlyDictionary<string, object?>? parameters, string key, int fallback)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return fallback;
        return value switch
        {
            long l => (int)l,
            int i => i,
            double d => (int)Internal.Py.Int(d),
            bool flag => flag ? 1 : 0,
            _ => fallback,
        };
    }

    private static bool Truthy(object? value) => value switch
    {
        null => false,
        bool flag => flag,
        long l => l != 0,
        int i => i != 0,
        double d => d != 0,
        string s => s.Length > 0,
        _ => true,
    };
}
