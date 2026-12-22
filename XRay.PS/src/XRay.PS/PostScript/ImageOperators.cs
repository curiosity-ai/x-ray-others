// Ported from ps/image_ops.py: image, colorimage and imagemask, with their data sources
// (strings, procedures reading currentfile, filter chains) and indexed color expansion.
//
// Deviations from the original in how the samples are read and interpreted (PLRM 4.10). It knew a
// data-source procedure by its shape, {currentfile ... readstring pop}, and read currentfile itself;
// here a procedure is called, and a file read, until the image has its samples. It took the colour
// space of a dictionary image from the length of Decode; here it is the current colour space, and
// samples in an Indexed, Separation, DeviceN or CIE-based space are converted to device colours.
// Masked images (ImageType 3 and 4) are drawn through their mask.

using XRay.PS.Internal;
using XRay.PS.Rendering;

namespace XRay.PS.PostScript;

/// <summary>Registers the image operators.</summary>
public static class ImageOperators
{
    private static readonly HashSet<string> ImageDictKeys =
    [
        "ImageType", "DataDict", "MaskDict", "MaskColor", "InterleaveType", "MultipleDataSources", "Width", "Height", "BitsPerComponent", "ImageMatrix", "DataSource", "Decode", "Interpolate", "Filter",
        "MultipleDataSource",
    ];

    private sealed record ImagePayload(PsImageResource Resource, Matrix Matrix);

    public static void Register(OperatorRegistry registry, RenderModelBuilder builder, PsImageStore imageStore)
    {
        // The interpreter that runs a general data-source procedure (see ExtractFromProcedure).
        var interpreter = new PsInterpreter(registry);
        registry.Register("image", ctx => { ctx.Extras[InterpreterKey] = interpreter; OpImage(ctx, builder, imageStore); }, 1);
        registry.Register("colorimage", ctx => { ctx.Extras[InterpreterKey] = interpreter; OpColorImage(ctx, builder, imageStore); }, 4);
        registry.Register("imagemask", ctx => { ctx.Extras[InterpreterKey] = interpreter; OpImageMask(ctx, builder, imageStore); }, 1);
    }

    private const string InterpreterKey = "__image_interpreter__";

    private static GraphicsState State(PsExecutionContext ctx) => ctx.GraphicsStateStack.Peek();

    private static void AddImage(PsExecutionContext ctx, RenderModelBuilder builder, PsImageStore store, ImagePayload image)
    {
        string imageId = store.Register(image.Resource);
        builder.AddImage(imageId, image.Resource.Width, image.Resource.Height, image.Matrix, image.Resource.Mask,
            image.Resource.Mask ? State(ctx).FillPaint : null);
    }

    private static void OpImage(PsExecutionContext ctx, RenderModelBuilder builder, PsImageStore store)
    {
        if (!IsDictForm(ctx))
        {
            Draw(ctx, builder, store, ImageFromOperands(ctx, false));
            return;
        }
        var parameters = PopDict(ctx);
        int type = PsOps.IsNumeric(parameters.Get("ImageType")) ? CoerceInt(parameters.Get("ImageType")) : 1;
        if (type == 3)
        {
            Draw(ctx, builder, store, StencilledImage(ctx, parameters, builder));
            return;
        }
        var space = ImageColorSpace(ctx, parameters, builder);
        var maskColor = type == 4 && parameters.Get("MaskColor") is PsArray key ? key.Items.Select(CoerceInt).ToArray() : null;
        Draw(ctx, builder, store, ImageFromDict(ctx, parameters, false, space, maskColor));
    }

    // Nothing is drawn when the source had no samples at all.
    private static void Draw(PsExecutionContext ctx, RenderModelBuilder builder, PsImageStore store, ImagePayload? image)
    {
        if (image is not null)
            AddImage(ctx, builder, store, image);
    }

    private static void OpColorImage(PsExecutionContext ctx, RenderModelBuilder builder, PsImageStore store)
    {
        ImagePayload? image;
        if (IsDictForm(ctx))
        {
            var parameters = PopDict(ctx);
            int components = CoerceInt(parameters.Items.TryGetValue("N", out var n) ? n : 3L);
            image = ImageFromDict(ctx, parameters, false, DeviceSpace(components));
        }
        else
        {
            int components = CoerceInt(ctx.OperandStack.Pop());
            bool multi = PsOps.Truthy(ctx.OperandStack.Pop());
            if (multi)
            {
                if (components <= 0)
                    throw new PsRangeError("invalid colorimage component count");
                List<object?> sources;
                if (ctx.OperandStack.Count > 0 && ctx.OperandStack.Peek() is PsArray)
                {
                    sources = ((PsArray)ctx.OperandStack.Pop()!).Items.ToList();
                }
                else
                {
                    sources = [];
                    for (int i = 0; i < components; i++)
                        sources.Add(ctx.OperandStack.Pop());
                    sources.Reverse();
                }
                if (sources.Count != components)
                    throw new PsRangeError("multi-source colorimage source count mismatch");
                image = ImageFromOperandsMulti(ctx, sources, components);
            }
            else
            {
                image = ImageFromOperands(ctx, false, components);
            }
        }
        Draw(ctx, builder, store, image);
    }

    private static void OpImageMask(PsExecutionContext ctx, RenderModelBuilder builder, PsImageStore store)
    {
        var image = IsDictForm(ctx) ? ImageFromDict(ctx, PopDict(ctx), true, DeviceSpace(1)) : ImageFromOperands(ctx, true);
        Draw(ctx, builder, store, image);
    }

    private static ImagePayload? ImageFromOperands(PsExecutionContext ctx, bool mask, int colorComponents = 1)
    {
        var dataSource = ctx.OperandStack.Pop();
        var matrix = CoerceMatrix(ctx, ctx.OperandStack.Pop());
        bool maskPolarity = true;
        int bits;
        if (mask)
        {
            maskPolarity = PsOps.Truthy(ctx.OperandStack.Pop());
            bits = 1;
        }
        else
        {
            bits = CoerceInt(ctx.OperandStack.Pop());
        }
        int height = CoerceInt(ctx.OperandStack.Pop());
        int width = CoerceInt(ctx.OperandStack.Pop());
        return BuildImage(ctx, width, height, bits, matrix, [dataSource], mask, DeviceSpace(colorComponents), maskPolarity: maskPolarity);
    }

    private static ImagePayload? ImageFromDict(PsExecutionContext ctx, PsDict parameters, bool mask, ColorSpace space, int[]? maskColor = null)
    {
        object? Get(string key, object? fallback = null) => parameters.Items.TryGetValue(key, out var v) ? v : fallback;
        int width = CoerceInt(Get("Width"));
        int height = CoerceInt(Get("Height"));
        int bits = CoerceInt(Get("BitsPerComponent", mask ? 1L : null));
        var matrix = CoerceMatrix(ctx, Get("ImageMatrix"));
        var decode = CoerceDecode(Get("Decode"));
        bool maskPolarity = true;
        if (mask && decode is not null)
            maskPolarity = decode[0] <= decode[1];
        return BuildImage(ctx, width, height, bits, matrix, Sources(parameters), mask, space, DictFilters(parameters), Get("Interpolate"), decode,
            maskPolarity, maskColor);
    }

    private static List<object?> Sources(PsDict parameters)
    {
        var source = parameters.Get("DataSource");
        return PsOps.Truthy(parameters.Get("MultipleDataSources")) && BaseOperators.ItemsOf(source) is { Count: > 0 } several ? [.. several] : [source];
    }

    private static List<FilterSpec> DictFilters(PsDict parameters)
    {
        // An image dictionary has no Filter entry (PLRM 4.10.5): a program that keeps one next to
        // the filtered file it reads from has used it, and it is not applied again.
        if (parameters.Get("DataSource") is PsFile { Source: PsFilterSource })
            return [];
        var filters = ExtractFilters(parameters.Get("Filter"));
        return filters.Count > 0 ? filters : ExtractImplicitFilters(parameters);
    }

    /// <summary>The colour space of a dictionary image: the current one (PLRM 4.10.5), or the one a
    /// ColorSpace entry names, as in PDF.</summary>
    private static ColorSpace ImageColorSpace(PsExecutionContext ctx, PsDict parameters, RenderModelBuilder builder)
    {
        if (parameters.Get("ColorSpace") is { } entry && DictColorSpace(ctx, entry, builder) is { } named)
            return named;
        var current = State(ctx).CurrentColorSpace;
        int components = parameters.Get("Decode") is PsArray { Items.Count: >= 2 } decode ? decode.Items.Count / 2 : 0;
        if (current is not null && ColorOperators.ComponentCount(current) is > 0 and var expected && (components == 0 || components == expected))
            return current;
        // Decode is for another space than the current one: go by its length, as the original did.
        return components is 1 or 3 or 4 ? DeviceSpace(components) : throw new PsRangeError("image without a usable color space");
    }

    private static ColorSpace? DictColorSpace(PsExecutionContext ctx, object entry, RenderModelBuilder builder)
    {
        try
        {
            return ColorSpaces.Parse(ColorOperators.ResolveColorSpaceObject(entry, ctx), builder);
        }
        catch (Exception exc) when (exc is PsTypeError or PsRangeError)
        {
            return null;
        }
    }

    // ImageType 3: the image of DataDict seen through the stencil of MaskDict (PLRM 4.10.6).
    private static ImagePayload? StencilledImage(PsExecutionContext ctx, PsDict parameters, RenderModelBuilder builder)
    {
        if (parameters.Get("DataDict") is not PsDict data || parameters.Get("MaskDict") is not PsDict stencil)
            throw new PsTypeError("masked image requires DataDict and MaskDict");
        int interleave = CoerceInt(parameters.Get("InterleaveType"));
        int width = CoerceInt(data.Get("Width"));
        int height = CoerceInt(data.Get("Height"));
        int bits = CoerceInt(data.Get("BitsPerComponent"));
        int maskWidth = CoerceInt(stencil.Get("Width"));
        int maskHeight = CoerceInt(stencil.Get("Height"));
        CheckSize(width, height, bits);
        CheckSize(maskWidth, maskHeight, 1);
        var space = ImageColorSpace(ctx, data, builder);
        int components = ColorOperators.ComponentCount(space);
        var matrix = CoerceMatrix(ctx, data.Get("ImageMatrix"));
        var decode = CoerceDecode(data.Get("Decode"));
        bool ones = CoerceDecode(stencil.Get("Decode")) is not { } maskDecode || maskDecode[0] <= maskDecode[1];

        byte[] samples;
        byte[] stencilBits;
        int stencilDepth = 1;
        if (interleave == 3)
        {
            stencilBits = ReadSamples(ctx, Sources(stencil), DictFilters(stencil), maskWidth, maskHeight, 1, 1, allowEncoded: false).Data;
            samples = ReadSamples(ctx, Sources(data), DictFilters(data), width, height, bits, components, allowEncoded: false).Data;
        }
        else
        {
            // Type 1 puts a mask sample before the colour samples of each pixel, type 2 the rows of
            // the mask before the image rows they cover.
            long row = RowBytes(width, bits, interleave == 1 ? components + 1 : components);
            long maskRow = interleave == 1 ? 0 : RowBytes(maskWidth, 1, 1);
            int perRow = interleave == 1 ? 0 : Math.Max(1, maskHeight / height);
            long total = (row + maskRow * perRow) * height;
            var source = Open(ctx, data.Get("DataSource"), DictFilters(data));
            var all = Read(ctx, source, total);
            if (all.Length < total)
                Array.Resize(ref all, (int)total);
            if (interleave == 1)
            {
                (maskWidth, maskHeight, stencilDepth) = (width, height, 8);
                var unpacked = Unpack(all, width, height, bits, components + 1);
                stencilBits = new byte[(long)width * height];
                samples = new byte[(long)width * height * components * 2];
                for (long i = 0; i < stencilBits.Length; i++)
                {
                    stencilBits[i] = (byte)Math.Min(255, unpacked[i * (components + 1)]);
                    for (int c = 0; c < components; c++)
                    {
                        int v = (int)(unpacked[i * (components + 1) + 1 + c] * 65535L / ((1 << bits) - 1));
                        samples[(i * components + c) * 2] = (byte)(v >> 8);
                        samples[(i * components + c) * 2 + 1] = (byte)v;
                    }
                }
                bits = 16;
            }
            else
            {
                stencilBits = new byte[maskRow * maskHeight];
                samples = new byte[row * height];
                for (int y = 0; y < height; y++)
                {
                    long at = y * (row + maskRow * perRow);
                    Array.Copy(all, at, stencilBits, y * maskRow * perRow, Math.Min(maskRow * perRow, stencilBits.Length - y * maskRow * perRow));
                    Array.Copy(all, at + maskRow * perRow, samples, y * row, row);
                }
            }
        }
        if (samples.Length == 0)
            return null;
        var (pixels, deviceName) = ToDevice(samples, width, height, bits, space, decode);
        int depth = DeviceComponents(deviceName);
        // The finer of the two grids, so that neither the picture nor the outline loses detail.
        int outWidth = Math.Max(width, maskWidth);
        int outHeight = Math.Max(height, maskHeight);
        Guard.Charge((long)outWidth * outHeight * (depth + 1), "image");
        var scaled = new byte[(long)outWidth * outHeight * depth];
        var alpha = new byte[(long)outWidth * outHeight];
        long maskStride = stencilDepth == 8 ? maskWidth : RowBytes(maskWidth, 1, 1);
        for (int y = 0; y < outHeight; y++)
        {
            Guard.Check();
            long from = (long)y * height / outHeight * width;
            long maskFrom = (long)y * maskHeight / outHeight * maskStride;
            for (int x = 0; x < outWidth; x++)
            {
                long at = (long)y * outWidth + x;
                Array.Copy(pixels, (from + (long)x * width / outWidth) * depth, scaled, at * depth, depth);
                int mx = (int)((long)x * maskWidth / outWidth);
                long maskAt = maskFrom + (stencilDepth == 8 ? mx : mx >> 3);
                bool one = maskAt < stencilBits.Length && (stencilDepth == 8 ? stencilBits[maskAt] != 0 : (stencilBits[maskAt] >> (7 - (mx & 7)) & 1) != 0);
                alpha[at] = one == ones ? (byte)0 : (byte)255;
            }
        }
        var effective = SnapImageTranslation(TextOperators.Multiply(State(ctx).Ctm, NormalizeImageMatrix(matrix, width, height)));
        return new ImagePayload(new PsImageResource("", FlipImageRows(scaled, outWidth, outHeight, 8, depth, false), outWidth, outHeight, 8, deviceName,
            State(ctx).ImageInterpolate, false, null, null) { SoftMask = FlipImageRows(alpha, outWidth, outHeight, 8, 1, false) }, effective);
    }

    private static ImagePayload? ImageFromOperandsMulti(PsExecutionContext ctx, List<object?> sources, int colorComponents)
    {
        var matrix = CoerceMatrix(ctx, ctx.OperandStack.Pop());
        int bits = CoerceInt(ctx.OperandStack.Pop());
        int height = CoerceInt(ctx.OperandStack.Pop());
        int width = CoerceInt(ctx.OperandStack.Pop());
        return BuildImage(ctx, width, height, bits, matrix, sources, false, DeviceSpace(colorComponents));
    }

    private static void CheckSize(int width, int height, int bits)
    {
        if (width <= 0 || height <= 0)
            throw new PsRangeError("invalid image dimensions");
        if (bits is not (1 or 2 or 4 or 8 or 12 or 16))
            throw new PsRangeError("invalid bits per component");
    }

    private static ImagePayload? BuildImage(PsExecutionContext ctx, int width, int height, int bits, Matrix imageMatrix, List<object?> sources,
        bool mask, ColorSpace space, List<FilterSpec>? filters = null, object? interpolateOverride = null, double[]? decode = null,
        bool maskPolarity = true, int[]? maskColor = null)
    {
        if (mask)
            bits = 1;
        CheckSize(width, height, bits);
        var normalized = NormalizeImageMatrix(imageMatrix, width, height);
        int components = mask ? 1 : ColorOperators.ComponentCount(space);
        if (components <= 0)
            throw new PsRangeError("unsupported color components");
        long rowBytes = RowBytes(width, bits, components);
        Guard.Charge(rowBytes * height, "image");
        bool device = mask || space is DeviceColorSpace;
        var read = ReadSamples(ctx, sources, filters ?? [], width, height, bits, components, allowEncoded: device && maskColor is null);
        byte[] imageData = read.Data;
        if (imageData.Length == 0)
            return null;
        string colorSpace = mask ? "DeviceGray" : (space as DeviceColorSpace)?.Name ?? "DeviceRGB";
        byte[]? alpha = null;
        if (read.RemainingFilter is null)
        {
            // Data that ends early leaves the rest of the image unpainted (PLRM 4.10.3).
            int rows = (int)Math.Min(height, (imageData.Length + rowBytes - 1) / rowBytes);
            if (rows < height)
            {
                normalized = NormalizeImageMatrix(imageMatrix, width, rows);
                height = rows;
            }
            long needed = rowBytes * height;
            if (imageData.Length != needed)
                Array.Resize(ref imageData, (int)needed);
            if (maskColor is not null)
                alpha = FlipImageRows(ColorKey(imageData, width, height, bits, components, maskColor), width, height, 8, 1, false);
            if (!device || bits is 12 or 16)
            {
                (imageData, colorSpace) = ToDevice(imageData, width, height, bits, space, decode);
                components = DeviceComponents(colorSpace);
                bits = 8;
                decode = null;
            }
            imageData = FlipImageRows(imageData, width, height, bits, components, mask);
        }
        var effective = TextOperators.Multiply(State(ctx).Ctm, normalized);
        bool interpolate = State(ctx).ImageInterpolate;
        if (interpolateOverride is not null)
            interpolate = PsOps.Truthy(interpolateOverride);
        // Deviation (see FlipImageRows): data still encoded (DCT, CCITT) cannot have its rows
        // reversed, so the placement is flipped instead, top of the unit square to the bottom.
        if (read.RemainingFilter is not null)
            effective = TextOperators.Multiply(effective, new Matrix(1.0, 0.0, 0.0, -1.0, 0.0, 1.0));
        var matrix = SnapImageTranslation(effective);
        return new ImagePayload(
            new PsImageResource("", imageData, width, height, bits, colorSpace, interpolate, mask, read.RemainingFilter,
                read.Params, mask ? null : decode, maskPolarity) { SoftMask = alpha },
            matrix);
    }

    // The samples of an image: from one source, or from one per component, called in turn.
    private static FilterResult ReadSamples(PsExecutionContext ctx, List<object?> sources, List<FilterSpec> filters, int width, int height, int bits,
        int components, bool allowEncoded)
    {
        if (sources.Count == 1)
        {
            long wanted = RowBytes(width, bits, components) * height;
            if (sources[0] is PsString { RemainingFilter: { } remaining } encoded && filters.Count == 0)
            {
                if (allowEncoded)
                    return new FilterResult(encoded.Value, remaining, encoded.FilterParams);
                var parameters = encoded.FilterParams;
                return new FilterResult(Read(ctx, new PsFilterSource(new PsBytesSource(new PsTokenizer(encoded.Value)), remaining, parameters), wanted), null, null);
            }
            var source = Open(ctx, sources[0], filters);
            if (allowEncoded && source.TakeEncoded() is { } data)
                return data;
            return new FilterResult(Read(ctx, source, wanted), null, null);
        }
        if (sources.Count != components)
            throw new PsRangeError("image needs a data source per component");
        long planeRow = RowBytes(width, bits, 1);
        Guard.Charge(planeRow * height * components * 2, "image");
        var opened = sources.Select(s => Open(ctx, s, filters)).ToArray();
        var planes = opened.Select(_ => new byte[planeRow * height]).ToArray();
        // The procedures often take turns at one file, each reading a row or less.
        long at = 0;
        long end = planeRow * height;
        var filled = new long[components];
        while (at < end)
        {
            Guard.Check();
            bool progress = false;
            for (int c = 0; c < components; c++)
            {
                if (filled[c] >= end)
                    continue;
                int got = opened[c].ReadSome(planes[c], (int)filled[c], (int)Math.Min(end - filled[c], opened[c] is PsProcedureSource ? int.MaxValue : planeRow));
                filled[c] += got;
                progress |= got > 0;
            }
            if (!progress)
                break;
            at = filled.Min();
        }
        int rows = (int)((filled.Max() + planeRow - 1) / planeRow);
        long rowBytes = RowBytes(width, bits, components);
        var interleaved = new byte[rowBytes * rows];
        for (int y = 0; y < rows; y++)
        {
            Guard.Check();
            for (int c = 0; c < components; c++)
            {
                if (bits == 8)
                {
                    for (int x = 0; x < width; x++)
                        interleaved[y * rowBytes + (long)x * components + c] = planes[c][y * planeRow + x];
                    continue;
                }
                for (int x = 0; x < width; x++)
                    PutSample(interleaved, y * rowBytes, (long)x * components + c, bits, Sample(planes[c], y * planeRow, x, bits));
            }
        }
        return new FilterResult(interleaved, null, null);
    }

    private static PsFileSource Open(PsExecutionContext ctx, object? value, List<FilterSpec> filters)
    {
        for (int depth = 0; value is PsName { Value: not "currentfile" } name; depth++)
        {
            if (depth > 16)
                throw new PsTypeError("image data source must be string or file");
            value = LookupName(ctx, name.Value) ?? throw new PsUndefinedError($"undefined name {name.Value}");
        }
        var interpreter = ctx.Extras.GetValueOrDefault(InterpreterKey) as PsInterpreter ?? new PsInterpreter(new OperatorRegistry());
        PsFileSource source;
        if (value is PsString { Length: > 0 } text)
        {
            // A string too short for the image is used over and over (PLRM 4.10.2).
            source = filters.Count > 0 ? new PsBytesSource(new PsTokenizer(text.Value)) : new PsRepeatedSource(text.Value);
        }
        else if (value is byte[] bytes)
        {
            source = new PsBytesSource(new PsTokenizer(bytes));
        }
        else if (value is PsProcedure proc && filters.Count == 0 && WholeFile(ctx, proc) is { } file)
        {
            source = file;
        }
        else
        {
            source = BaseOperators.DataSource(ctx, interpreter, value) ?? throw new PsUndefinedError("currentfile unavailable");
        }
        foreach (var (name, parameters) in filters)
        {
            string filter = Filters.NormalizeName(name);
            if (filter == "ReusableStreamDecode")
                continue;
            if (!PsFilterSource.IsKnown(filter))
                throw new PsUndefinedError($"unsupported filter {filter}");
            source = new PsFilterSource(source, filter, parameters);
        }
        return source;
    }

    // {file buffer readstring pop} over a filter whose data can stay encoded in the output.
    private static PsFileSource? WholeFile(PsExecutionContext ctx, PsProcedure proc)
    {
        if (proc.Items.Count != 4 || ExecName(proc.Items[2]) != "readstring" || ExecName(proc.Items[3]) != "pop")
            return null;
        object? file = proc.Items[0] is PsName { Literal: false } name ? LookupName(ctx, name.Value) : proc.Items[0];
        return file is PsFile { Source: PsFilterSource { Closed: false, IsImageFilter: true } source } ? source : null;
    }

    private static byte[] Read(PsExecutionContext ctx, PsFileSource source, long wanted)
    {
        Guard.Charge(wanted, "image");
        // Grown as the data comes, for the size is only what the file claims.
        var data = new byte[(int)Math.Clamp(wanted, 0, 1 << 16)];
        int count = 0;
        while (count < wanted)
        {
            Guard.Check();
            if (count == data.Length)
                Array.Resize(ref data, (int)Math.Min(wanted, (long)data.Length * 2));
            int got = source.ReadSome(data, count, data.Length - count);
            if (got == 0)
                break;
            count += got;
        }
        if (count != data.Length)
            Array.Resize(ref data, count);
        return data;
    }

    private static long RowBytes(int width, int bits, int components) => ((long)width * bits * components + 7) / 8;

    private static int Sample(byte[] data, long rowStart, long index, int bits)
    {
        long bit = index * bits;
        long at = rowStart + bit / 8;
        return bits switch
        {
            8 => data[at],
            16 => data[at] << 8 | data[at + 1],
            12 => (bit & 7) == 0 ? data[at] << 4 | data[at + 1] >> 4 : (data[at] & 15) << 8 | data[at + 1],
            _ => data[at] >> (8 - bits - (int)(bit & 7)) & ((1 << bits) - 1),
        };
    }

    private static void PutSample(byte[] data, long rowStart, long index, int bits, int value)
    {
        long bit = index * bits;
        long at = rowStart + bit / 8;
        switch (bits)
        {
            case 16:
                data[at] = (byte)(value >> 8);
                data[at + 1] = (byte)value;
                break;
            case 12 when (bit & 7) == 0:
                data[at] = (byte)(value >> 4);
                data[at + 1] |= (byte)(value << 4);
                break;
            case 12:
                data[at] |= (byte)(value >> 8);
                data[at + 1] = (byte)value;
                break;
            default:
                data[at] |= (byte)(value << (8 - bits - (int)(bit & 7)));
                break;
        }
    }

    private static int[] Unpack(byte[] data, int width, int height, int bits, int components)
    {
        long rowBytes = RowBytes(width, bits, components);
        Guard.Charge((long)width * height * components * 4, "image");
        var samples = new int[(long)width * height * components];
        long write = 0;
        for (int y = 0; y < height; y++)
        {
            Guard.Check();
            for (int i = 0; i < width * components; i++)
                samples[write++] = Sample(data, y * rowBytes, i, bits);
        }
        return samples;
    }

    // ImageType 4: a pixel whose samples all lie in the ranges of MaskColor is not painted.
    private static byte[] ColorKey(byte[] data, int width, int height, int bits, int components, int[] key)
    {
        bool ranges = key.Length == components * 2;
        if (!ranges && key.Length != components)
            throw new PsRangeError("MaskColor");
        var samples = Unpack(data, width, height, bits, components);
        var alpha = new byte[(long)width * height];
        for (long i = 0; i < alpha.Length; i++)
        {
            bool masked = true;
            for (int c = 0; c < components && masked; c++)
            {
                int v = samples[i * components + c];
                masked = ranges ? v >= key[c * 2] && v <= key[c * 2 + 1] : v == key[c];
            }
            alpha[i] = masked ? (byte)0 : (byte)255;
        }
        return alpha;
    }

    // Samples in any colour space as 8-bit device colours.
    private static (byte[] Pixels, string Space) ToDevice(byte[] data, int width, int height, int bits, ColorSpace space, double[]? decode)
    {
        int components = ColorOperators.ComponentCount(space);
        double top = (1 << bits) - 1;
        if (decode is null || decode.Length < components * 2)
            decode = ColorOperators.DefaultDecode(space, bits);
        double Value(int sample, int c) => decode[c * 2] + sample * (decode[c * 2 + 1] - decode[c * 2]) / top;
        string name = ColorOperators.ToDevice(space, Enumerable.Range(0, components).Select(c => Value(0, c)).ToArray())?.Space
            ?? throw new PsRangeError("unsupported image color space");
        int depth = DeviceComponents(name);
        long rowBytes = RowBytes(width, bits, components);
        Guard.Charge((long)width * height * depth, "image");
        var output = new byte[(long)width * height * depth];

        void Convert(ReadOnlySpan<int> samples, Span<byte> into)
        {
            var color = new double[components];
            for (int c = 0; c < components; c++)
                color[c] = Value(samples[c], c);
            var values = ColorOperators.ToDevice(space, color)!.Value.Values;
            for (int c = 0; c < depth; c++)
                into[c] = (byte)Math.Round(255 * ColorOperators.Normalize01(c < values.Length ? values[c] : 0.0));
        }

        if (components == 1 && bits <= 8)
        {
            var table = new byte[(1 << bits) * depth];
            for (int v = 0; v < 1 << bits; v++)
                Convert([v], table.AsSpan(v * depth, depth));
            for (int y = 0; y < height; y++)
            {
                Guard.Check();
                for (int x = 0; x < width; x++)
                {
                    long at = ((long)y * width + x) * depth;
                    int v = Sample(data, y * rowBytes, x, bits) * depth;
                    for (int c = 0; c < depth; c++)
                        output[at + c] = table[v + c];
                }
            }
            return (output, name);
        }
        // Colours repeat, and converting one may run a procedure's worth of arithmetic.
        var known = new Dictionary<ulong, uint>();
        var pixel = new int[components];
        Span<byte> converted = stackalloc byte[4];
        for (int y = 0; y < height; y++)
        {
            Guard.Check();
            for (int x = 0; x < width; x++)
            {
                ulong key = 17;
                for (int c = 0; c < components; c++)
                {
                    pixel[c] = Sample(data, y * rowBytes, (long)x * components + c, bits);
                    key = components <= 4 ? key << 16 ^ (uint)pixel[c] : unchecked(key * 1099511628211UL ^ (uint)pixel[c]);
                }
                long at = ((long)y * width + x) * depth;
                if (known.TryGetValue(key, out uint packed))
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(converted, packed);
                }
                else
                {
                    converted.Clear();
                    Convert(pixel, converted[..depth]);
                    if (known.Count < 1 << 18)
                        known[key] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(converted);
                }
                converted[..depth].CopyTo(output.AsSpan((int)at, depth));
            }
        }
        return (output, name);
    }

    private static DeviceColorSpace DeviceSpace(int components) => new(components switch
    {
        1 => "DeviceGray",
        3 => "DeviceRGB",
        4 => "DeviceCMYK",
        _ => throw new PsRangeError("unsupported color components"),
    });

    private static int DeviceComponents(string colorSpace) => colorSpace switch
    {
        "DeviceGray" => 1,
        "DeviceRGB" => 3,
        "DeviceCMYK" => 4,
        _ => throw new PsRangeError("unsupported color space"),
    };

    private static List<FilterSpec> ExtractFilters(object? value) => value switch
    {
        null => [],
        PsName n => [new FilterSpec(n.Value, null)],
        string s => [new FilterSpec(s, null)],
        PsArray a => a.Items.Select(item => item switch
        {
            PsName n => new FilterSpec(n.Value, null),
            string s => new FilterSpec(s, null),
            _ => null,
        }).Where(f => f is not null).Select(f => f!).ToList(),
        _ => [],
    };

    private static double[]? CoerceDecode(object? value)
    {
        if (value is not PsArray array)
            return null;
        var decoded = array.Items.Where(PsOps.IsNumeric).Select(PsOps.ToDouble).ToList();
        return decoded.Count < 2 ? null : [.. decoded];
    }

    private static List<FilterSpec> ExtractImplicitFilters(PsDict dictionary)
    {
        var filters = new List<FilterSpec>();
        foreach (var (key, value) in dictionary.Items)
        {
            if (key is string sk && ImageDictKeys.Contains(sk))
                continue;
            if ((value is PsName { Value: "filter" }) || (value is "filter"))
            {
                if (key is not string name)
                    throw Py.TypeError("'int' object has no attribute 'startswith'");
                filters.Add(new FilterSpec(name, null));
            }
        }
        return filters;
    }

    private static Matrix CoerceMatrix(PsExecutionContext ctx, object? value)
    {
        var items = BaseOperators.ItemsOf(value) ?? value as List<object?> ?? throw new PsTypeError("matrix array expected");
        if (items.Count != 6)
            throw new PsRangeError("matrix must have 6 elements");
        var coerced = new double[6];
        for (int i = 0; i < 6; i++)
        {
            var current = items[i];
            if (current is PsName n)
                current = LookupName(ctx, n.Value) ?? throw new PsUndefinedError($"undefined name {n.Value}");
            if (!PsOps.IsNumeric(current))
                throw new PsTypeError("matrix values must be numeric");
            coerced[i] = PsOps.ToDouble(current);
        }
        return Matrix.FromArray(coerced);
    }

    /// <summary>Converts a PostScript ImageMatrix (user space to sample space) into the render
    /// model's unit-square-to-user-space transform: inverse(ImageMatrix) x Scale(width, height).</summary>
    private static Matrix NormalizeImageMatrix(Matrix matrix, int width, int height)
    {
        var inv = InvertAffine(matrix);
        if (inv is null)
        {
            // Permissive fallback for malformed input.
            double sx = 1.0 / Math.Max(1, width);
            double sy = 1.0 / Math.Max(1, height);
            return new Matrix(matrix.A * sx, matrix.B * sx, matrix.C * sy, matrix.D * sy, matrix.E * sx, matrix.F * sy);
        }
        var sampleScale = new Matrix(Math.Max(1, width), 0.0, 0.0, Math.Max(1, height), 0.0, 0.0);
        return TextOperators.Multiply(inv.Value, sampleScale);
    }

    private static Matrix? InvertAffine(Matrix m)
    {
        double det = m.A * m.D - m.B * m.C;
        if (Math.Abs(det) <= 1e-12)
            return null;
        double invDet = 1.0 / det;
        double na = m.D * invDet;
        double nb = -m.B * invDet;
        double nc = -m.C * invDet;
        double nd = m.A * invDet;
        double ne = -(na * m.E + nc * m.F);
        double nf = -(nb * m.E + nd * m.F);
        return new Matrix(na, nb, nc, nd, ne, nf);
    }

    private static int CoerceInt(object? value)
    {
        if (PsOps.IsNumeric(value))
        {
            long l = value is long lv ? lv : Py.Int(PsOps.ToDouble(value));
            return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
        }
        throw new PsTypeError("integer expected");
    }

    private static bool IsDictForm(PsExecutionContext ctx) => ctx.OperandStack.Count > 0 && ctx.OperandStack.Peek() is PsDict;

    private static PsDict PopDict(PsExecutionContext ctx) =>
        ctx.OperandStack.Pop() as PsDict ?? throw new PsTypeError("image dictionary expected");

    private static object? LookupName(PsExecutionContext ctx, string name) =>
        PsInterpreter.LookupDict(name, ctx, out var value) ? value : null;

    // Deviation from the original, which reversed the rows only for a bottom-up matrix
    // ([w 0 0 h 0 0]) and for [-w 0 0 -h w h] under a quarter turn, and so drew every other
    // image upside down, the common top-down [w 0 0 -h 0 h] above all: the placement matrix
    // (the CTM times the inverse image matrix, scaled to the sample grid) takes the first
    // sample row to the bottom of the PDF unit square whatever the image matrix, so the rows
    // are always reversed to put it at the top.
    private static byte[] FlipImageRows(byte[] data, int width, int height, int bits, int colorComponents, bool mask)
    {
        int components = mask ? 1 : Math.Max(1, colorComponents);
        long rowBits = (long)width * Math.Max(1, bits) * components;
        long rowBytes = (rowBits + 7) / 8;
        long needed = rowBytes * height;
        if (rowBytes <= 0 || height <= 1 || data.Length < needed)
            return data;
        var flipped = new byte[data.Length];
        for (int row = 0; row < height; row++)
            Array.Copy(data, row * rowBytes, flipped, (height - 1 - row) * rowBytes, rowBytes);
        if (data.Length > needed)
            Array.Copy(data, needed, flipped, needed, data.Length - needed);
        return flipped;
    }

    private static string? ExecName(object? value) => value switch
    {
        PsName n => n.Value,
        PsOperator o => o.Name,
        _ => null,
    };

    private static Matrix SnapImageTranslation(Matrix m)
    {
        // Many legacy PS generators place images at near-integer translations (eg 0.75 or
        // 14.17 points); snapping the residual improves parity with the functional baselines.
        double e = m.E, f = m.F;
        double eRound = Py.Round(e);
        double fRound = Py.Round(f);
        if (Math.Abs(e - eRound) <= 0.26)
            e = eRound;
        if (Math.Abs(f - fRound) <= 0.26)
            f = fRound;
        return m with { E = e, F = f };
    }
}
