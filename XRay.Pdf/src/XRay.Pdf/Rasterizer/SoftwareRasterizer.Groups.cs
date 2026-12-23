using System.Runtime.InteropServices;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Transparency groups (ISO 32000-2 §11.4, §11.6.6, §11.7.4.4) in the software rasterizer: a group's content paints into a layer the
/// size of its bounds (<see cref="GroupLayer"/>), whose result then composites onto the backdrop through the clip in force.
/// </summary>
public sealed partial class SoftwareRasterizer
{
    /// <summary>The backend's group half.</summary>
    private sealed partial class Backend
    {
        /// <summary>Pixels added around a group's mapped bounding box, for anti-aliasing, hairlines and stroke adjustment.</summary>
        private const int GroupMargin = 2;

        private readonly GroupProbe _probe = new();
        private GroupLayer[] _layers = [];
        private int _layerDepth;

        // The pixel model the target holds, and where the target's pixel (0, 0) is in the render's pixels.
        private PixelModel _pixelModel;
        private int _originX;
        private int _originY;

        // Working rows for converting a group's result to its parent's colour space.
        private float[] _groupComponents = [];
        private float[] _groupConverted = [];
        private int[] _groupRuns = [];
        private int[] _groupRunEnds = [];
        private ulong[] _groupMissKeys = [];

        // The converted results of group pixels (see ConvertResult): key = generation << 40 | black byte << 32 | pixel.
        private const int ResultCacheBits = 12;
        private const int ResultCacheSize = 1 << ResultCacheBits;

        // The pixels of a run of equal group pixels compared one by one before the rest is compared a vector at a time.
        private const int ShortRun = 8;
        private ulong[] _resultCacheKeys = [];
        private uint[] _resultCacheValues = [];
        private int _resultCacheGeneration;
        private PdfColorConverter? _resultCacheConverter;
        private bool _resultCacheOntoWhite;
        private bool _resultCacheCmyk;
        private PixelModel _resultCacheModel;
        private uint[] _groupRow = [];

        // The backdrop a non-isolated tiling cell is rendered over, and the bitmap over it.
        private byte[] _groundPixels = [];
        private Bitmap? _groundBitmap;

        private GroupLayer? CurrentLayer => _layerDepth > 0 ? _layers[_layerDepth - 1] : null;

        /// <summary>
        /// Paints a transparency group (ISO 32000-2 §11.4): directly into the backdrop when that gives the same result (a non-isolated,
        /// non-knockout group in the Normal blend mode at opacity 1 outside a knockout group, §11.4.4 NOTE 5, or an isolated one whose
        /// content does not blend), otherwise into a layer composited onto the backdrop afterwards.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The layer covers the group's bounding box (its BBox mapped to the device, widened by <see cref="GroupMargin"/>) within the
        /// clip. Its initial backdrop is transparent for an isolated group and a copy of the backdrop otherwise (in a knockout parent,
        /// the parent's initial backdrop, §11.6.6). A non-isolated group whose content uses only the Normal blend mode gives the same
        /// colour, shape and alpha as an isolated one (blending with the backdrop is what tells them apart, §11.4.5), so it is
        /// painted as one when its own compositing needs its colour without the backdrop.
        /// </para>
        /// <para>
        /// A group with a colour space of another model (gray, RGB or CMYK; §11.6.6, §11.3.4) paints in that model: gray as the level
        /// in all three channels, CMYK as two planes of complemented colorants painted in two replays of the content
        /// (<see cref="PixelModel"/>). The result is converted to the parent's model with the group's conversion; the page group is
        /// composited onto the page's white in its own space first (§11.4.7).
        /// </para>
        /// </remarks>
        public void DrawGroup(in DisplayGroup group)
        {
            _nested++;
            try
            {
                DrawGroupCore(group);
            }
            finally
            {
                _nested--;
            }
        }

        private void DrawGroupCore(in DisplayGroup group)
        {
            if (_clip.IsEmpty || !TryGroupBounds(group, out int left, out int top, out int right, out int bottom))
            {
                return;
            }

            GroupLayer? parent = CurrentLayer;
            bool parentKnockout = parent?.Knockout == true;
            bool sameModel = group.ColorSpace is not { } space || ModelOf(space) == _pixelModel.Model;
            var compositor = new Compositor(group.Opacity, group.BlendMode).WithKnockout(parentKnockout);
            if (compositor.PaintsNothing)
            {
                return;
            }

            bool normal = compositor.IsNormal && compositor.Alpha == 255;
            bool masked = !group.SoftMask.IsNone;
            GroupContent content = default;
            bool probed = false;
            if (!parentKnockout && !group.IsKnockout && normal && !masked)
            {
                bool direct = !group.IsIsolated && sameModel;
                if (!direct)
                {
                    content = _probe.Inspect(group);
                    probed = true;
                    direct = !content.Blends && (sameModel || !content.Transparency);
                }

                if (direct)
                {
                    group.Replay(this);
                    return;
                }
            }

            if (_previewing)
            {
                PreviewGroup(group, left, top, right, bottom);
                return;
            }

            // §11.6.4.3: the soft mask at Do applies to the group's result as a whole; kept rendered while the content paints.
            SoftMaskPlane? mask = masked ? GetPlane(group.SoftMask) : null;
            if (mask is not null)
            {
                mask.Pins++;
            }

            bool isolated = group.IsIsolated;
            bool tracksAlpha = false;
            if (!isolated && (!compositor.IsNormal || parent?.TracksAlpha == true))
            {
                if (!probed)
                {
                    content = _probe.Inspect(group);
                }

                isolated = !content.Blends;
                tracksAlpha = content.Blends;
            }

            PixelModel model = sameModel ? _pixelModel : new PixelModel(ModelOf(group.ColorSpace!), 0);
            int firstPass = 0;
            int lastPass = 0;
            if (model.Model == DeviceColorModel.Cmyk)
            {
                (firstPass, lastPass) = _pixelModel.Model == DeviceColorModel.Cmyk ? (_pixelModel.Pass, _pixelModel.Pass) : (0, 1);
            }

            GroupLayer layer = OpenLayer(
                left,
                top,
                right - left,
                bottom - top,
                isolated,
                group.IsKnockout,
                tracksAlpha,
                model,
                compositor,
                group.Kind == DisplayGroupKind.Page,
                sameModel ? null : group.ColorSpace,
                group.DefaultColorSpaces,
                group.Conversion);
            layer.OpacityIsShape = group.AlphaIsShape;
            // Both passes of a CMYK group: the first draws its patch meshes' black layers too, for the second to use.
            bool twoPasses = lastPass > firstPass;
            MeshTwins? outerTwins = twoPasses ? BeginTwins() : null;
            for (int pass = firstPass; pass <= lastPass; pass++)
            {
                if (twoPasses && pass > firstPass)
                {
                    _twins!.Rewind();
                }

                BeginPass(layer, pass, pass == firstPass);
                group.Replay(this);
                EndPass(layer);
            }

            if (twoPasses)
            {
                EndTwins(outerTwins);
            }

            CloseLayer(layer, mask, masked && group.SoftMask.IsShape);
            if (mask is not null)
            {
                mask.Pins--;
            }
        }

        /// <summary>
        /// Renders a tiling pattern's cell over <paramref name="area"/> as the non-isolated group §11.6.7 makes of it, every tile into
        /// one group (NOTE 2): the cell list replays once per tile into a layer that starts as the backdrop under the area, so its blend
        /// modes see the page, and the group's own colour and alpha (the backdrop removed, §11.4.4) land in <paramref name="result"/>,
        /// premultiplied, for the paint to composite through its shape.
        /// </summary>
        private void PaintNonIsolatedTiles(DisplayList cell, in TilingLayout layout, PixelBox area, Span<uint> result)
        {
            int width = area.Width;
            int height = area.Height;
            int length = width * height * 4;
            Pooled.Ensure(ref _groundPixels, length);
            Memory<byte> pixels = _groundPixels.AsMemory(0, length);
            Bitmap target = _target!;
            for (int row = 0; row < height; row++)
            {
                target.Pixels.Slice(((area.Top + row) * target.Stride) + (area.Left * 4), width * 4).CopyTo(pixels.Span.Slice(row * width * 4, width * 4));
            }

            if (_groundBitmap is null)
            {
                _groundBitmap = new Bitmap(pixels, width, height, width * 4);
            }
            else
            {
                _groundBitmap.Attach(pixels, width, height, width * 4);
            }

            Backend child = _cellBackend ??= new Backend();
            child.UseGlyphsOf(this);
            child.Begin(_document!, _groundBitmap, Matrix.Identity, width, height, preview: false, _antiAliasing);
            child.UseWork(_work);
            child._pixelModel = _pixelModel;
            try
            {
                int pass = _pixelModel.Model == DeviceColorModel.Cmyk ? _pixelModel.Pass : 0;
                GroupLayer layer = child.OpenLayer(
                    0,
                    0,
                    width,
                    height,
                    isolated: false,
                    knockout: false,
                    tracksAlpha: true,
                    _pixelModel,
                    default,
                    ontoWhite: false,
                    colorSpace: null,
                    defaults: null,
                    conversion: default);
                child.BeginPass(layer, pass, first: true);
                for (long j = layout.JFirst; j <= layout.JLast; j++)
                {
                    for (long i = layout.IFirst; i <= layout.ILast; i++)
                    {
                        layout.GetOffset(i, j, out long offsetX, out long offsetY);
                        child._device = layout.CellMatrix * Matrix.CreateTranslation(offsetX - area.Left, offsetY - area.Top);
                        child.SaveState();
                        child.SetTransform(in child._ctm);
                        cell.Replay(child);
                        child.RestoreState();
                    }
                }

                child.EndPass(layer);
                for (int row = 0; row < height; row++)
                {
                    Span<uint> plane = layer.PlaneRow(pass, row, 0, width);
                    Span<uint> backdrop = layer.BackdropRow(pass, row, 0, width);
                    Span<byte> alpha = layer.AlphaRow(row, 0, width);
                    Span<uint> destination = result.Slice(row * width, width);
                    CompositingRows.RemoveBackdropRow(plane, backdrop, alpha, destination);
                }

                layer.Forget();
                child._layerDepth--;
            }
            finally
            {
                child.End();
            }
        }

        /// <summary>Forgets open groups at the start of a render.</summary>
        private void BeginGroups()
        {
            _layerDepth = 0;
            _pixelModel = PixelModel.Rgb;
            _originX = 0;
            _originY = 0;
            _scan.Hook = null;
        }

        /// <summary>Lets go of what the render's groups referenced; their buffers stay for the next render.</summary>
        private void EndGroups()
        {
            foreach (GroupLayer? layer in _layers)
            {
                layer?.Forget();
            }

            _layerDepth = 0;
            _scan.Hook = null;
            _resultCacheConverter = null;
        }

        private void DisposeGroups()
        {
            foreach (GroupLayer? layer in _layers)
            {
                layer?.Dispose();
            }

            _layers = [];
            Pooled.Return(ref _groupComponents);
            Pooled.Return(ref _groupConverted);
            Pooled.Return(ref _groupRuns);
            Pooled.Return(ref _groupRunEnds);
            Pooled.Return(ref _groupMissKeys);
            Pooled.Return(ref _groupRow);
            _groundBitmap?.Dispose();
            _groundBitmap = null;
            Pooled.Return(ref _groundPixels);
        }

        /// <summary>
        /// Opens a layer over a rectangle of the target's pixels: the next free <see cref="GroupLayer"/>, keeping its shape when the
        /// parent needs it (a knockout parent replaces by shape; a parent that keeps its shape unites its children's).
        /// </summary>
        private GroupLayer OpenLayer(
            int left,
            int top,
            int width,
            int height,
            bool isolated,
            bool knockout,
            bool tracksAlpha,
            PixelModel model,
            Compositor compositor,
            bool ontoWhite,
            PdfColorSpace? colorSpace,
            PdfDefaultColorSpaces? defaults,
            ColorConversion conversion)
        {
            GroupLayer? parent = CurrentLayer;
            bool tracksShape = parent is not null && (parent.Knockout || parent.TracksShape);
            if (_layerDepth == _layers.Length)
            {
                Array.Resize(ref _layers, Math.Max(4, _layers.Length * 2));
            }

            GroupLayer layer = _layers[_layerDepth] ??= new GroupLayer();
            _layerDepth++;
            layer.Open(
                left + _originX,
                top + _originY,
                width,
                height,
                isolated,
                knockout,
                tracksAlpha,
                tracksShape,
                model,
                compositor,
                ontoWhite,
                colorSpace,
                defaults,
                conversion);
            return layer;
        }

        /// <summary>
        /// Starts one pass of a layer: fills its plane with its initial backdrop (transparent when isolated; otherwise the parent's
        /// pixels, or a knockout parent's initial backdrop, §11.6.6), keeps a copy of that backdrop when needed, and points the
        /// paints at the plane in the layer's own pixel coordinates.
        /// </summary>
        private void BeginPass(GroupLayer layer, int pass, bool first)
        {
            if (first)
            {
                layer.Saved = new GroupLayer.SavedState(_target, _device, _width, _height, _originX, _originY, _pixelModel, _scan.Hook);
            }

            GroupLayer.SavedState saved = layer.Saved;
            GroupLayer? parent = _layerDepth > 1 ? _layers[_layerDepth - 2] : null;
            int dx = layer.Left - saved.OriginX;
            int dy = layer.Top - saved.OriginY;
            for (int row = 0; row < layer.Height; row++)
            {
                Span<uint> plane = layer.PlaneRow(pass, row, 0, layer.Width);
                if (layer.Isolated)
                {
                    plane.Clear();
                }
                else if (parent is { Knockout: true })
                {
                    parent.BackdropRow(pass, row + dy, dx, layer.Width).CopyTo(plane);
                }
                else
                {
                    MemoryMarshal.Cast<byte, uint>(saved.Target!.Pixels.Slice(((row + dy) * saved.Target.Stride) + (dx * 4), layer.Width * 4)).CopyTo(plane);
                }

                if (layer.KeepsBackdrop)
                {
                    plane.CopyTo(layer.BackdropRow(pass, row, 0, layer.Width));
                }
            }

            layer.Pass = pass;
            layer.Records = first;
            _target = layer.Plane(pass);
            _device = saved.Device * Matrix.CreateTranslation(-dx, -dy);
            _width = layer.Width;
            _height = layer.Height;
            _originX = layer.Left;
            _originY = layer.Top;
            _clip.SetOrigin(_originX, _originY);
            _pixelModel = new PixelModel(layer.Model.Model, pass);
            _scan.Hook = layer.Knockout || layer.TracksAlpha || layer.TracksShape ? layer : null;
            _fillCompositor = _fillCompositor.WithKnockout(layer.Knockout);
            _strokeCompositor = _strokeCompositor.WithKnockout(layer.Knockout);
            UseShape(stroke: false);
            SetTransform(in _ctm);
        }

        /// <summary>Ends a pass: the paints go back to the parent's target.</summary>
        private void EndPass(GroupLayer layer)
        {
            GroupLayer.SavedState saved = layer.Saved;
            _target = saved.Target;
            _device = saved.Device;
            _width = saved.Width;
            _height = saved.Height;
            _originX = saved.OriginX;
            _originY = saved.OriginY;
            _clip.SetOrigin(_originX, _originY);
            _pixelModel = saved.Model;
            _scan.Hook = saved.Hook;
            bool knockout = _layerDepth > 1 && _layers[_layerDepth - 2].Knockout;
            _fillCompositor = _fillCompositor.WithKnockout(knockout);
            _strokeCompositor = _strokeCompositor.WithKnockout(knockout);
            UseShape(stroke: false);
            SetTransform(in _ctm);
        }

        /// <summary>
        /// Composites a layer's result onto the parent through the clip in force (§8.5.4), as one element of the parent (§11.4.4,
        /// §11.4.8), then closes it. The group's own soft mask (§11.6.4.3), when it has one, scales its opacity (or shape) per pixel;
        /// the mask the paints outside the group go through does not apply to it.
        /// </summary>
        private void CloseLayer(GroupLayer layer, SoftMaskPlane? mask = null, bool maskIsShape = false)
        {
            _clip.SetSoftMask(null, false);
            GroupLayer? parent = _layerDepth > 1 ? _layers[_layerDepth - 2] : null;
            // Gray pixels are already RGB; RGB becomes gray by luminosity; anything to or from CMYK goes through the converter.
            bool converts = layer.Model.Model != _pixelModel.Model
                && (layer.Model.Model == DeviceColorModel.Cmyk || _pixelModel.Model == DeviceColorModel.Cmyk);
            PdfColorConverter? converter = converts ? ResultConverter(layer) : null;
            Pooled.Ensure(ref _groupRow, layer.Width);
            int dx = layer.Left - _originX;
            int dy = layer.Top - _originY;
            for (int row = 0; row < layer.Height; row++)
            {
                Span<uint> source = _groupRow.AsSpan(0, layer.Width);
                if (converter is not null)
                {
                    ConvertResult(layer, row, converter, source);
                }
                else if (layer.Model.Model != _pixelModel.Model && _pixelModel.Model == DeviceColorModel.Gray)
                {
                    GrayResult(layer, row, source);
                }
                else
                {
                    int pass = layer.Model.Model == DeviceColorModel.Cmyk ? _pixelModel.Pass : 0;
                    layer.PlaneRow(pass, row, 0, layer.Width).CopyTo(source);
                }

                var sink = new GroupSink(layer, parent, _target!, _pixelModel.Pass, source, row, dx, dy, converts, mask, maskIsShape, _originX, _originY);
                _clip.Apply(row + dy, dx, layer.Width, 255, ref sink);
            }

            _clip.SetSoftMask(_softMask, _softMaskShape);
            layer.Forget();
            _layerDepth--;
        }

        /// <summary>The converter from a layer's colour space (as its pixels hold it) to the parent's model.</summary>
        private PdfColorConverter ResultConverter(GroupLayer layer)
        {
            PdfColorSpace source = layer.Model.Model switch
            {
                DeviceColorModel.Cmyk => layer.ColorSpace is { Family: PdfColorSpaceFamily.DeviceCmyk or PdfColorSpaceFamily.IccBased } cmyk ? cmyk : PdfDeviceCmykColorSpace.Instance,
                _ => PdfDeviceRgbColorSpace.Instance,
            };
            PdfDefaultColorSpaces? defaults = source is PdfDeviceCmykColorSpace ? layer.DefaultColorSpaces : null;
            return _document!.GetColorConverter(source, _pixelModel.Convert(layer.Conversion), defaults);
        }

        /// <summary>
        /// Converts one row of a layer's result to the parent's model, premultiplied; the page group is composited onto white in its own
        /// space first (§11.4.7), so its pixels come out opaque.
        /// </summary>
        private void ConvertResult(GroupLayer layer, int row, PdfColorConverter converter, Span<uint> destination)
        {
            int width = layer.Width;
            bool cmyk = layer.Model.Model == DeviceColorModel.Cmyk;
            int inputs = cmyk ? 4 : 3;
            int outputs = _pixelModel.Components;
            Pooled.Ensure(ref _groupComponents, width * inputs);
            Pooled.Ensure(ref _groupConverted, width * outputs);
            Pooled.Ensure(ref _groupRuns, width);
            Span<float> components = _groupComponents.AsSpan(0, width * inputs);
            Span<uint> first = layer.PlaneRow(0, row, 0, width);
            Span<uint> black = cmyk ? layer.PlaneRow(1, row, 0, width) : default;
            Pooled.Ensure(ref _groupRunEnds, width);

            // A pixel equal to the one before it (in every plane) converts to the same colour, so a run of equal pixels (a flat area,
            // the backdrop) is converted once; and a pixel's result depends on its bits alone (with the converter and the layer's
            // mode), so results are kept in a small direct-mapped table (a gradient repeats its colours from row to row). The pixels
            // left are converted in one run, in order: miss i is at starts[i], and the pixels to ends[i] repeat it.
            UseResultCache(converter, layer.OntoWhite, cmyk);
            Pooled.Ensure(ref _groupMissKeys, width);
            Span<ulong> missKeys = _groupMissKeys.AsSpan(0, width);
            Span<int> starts = _groupRuns.AsSpan(0, width);
            Span<int> ends = _groupRunEnds.AsSpan(0, width);
            ulong[] cacheKeys = _resultCacheKeys;
            uint[] cacheValues = _resultCacheValues;
            ulong generation = (ulong)_resultCacheGeneration << 40;
            int count = 0;
            bool pending = false;
            for (int x = 0; x < width; x++)
            {
                uint pixel = first[x];
                if (x > 0 && pixel == first[x - 1] && (!cmyk || black[x] == black[x - 1]))
                {
                    // The whole run of pixels equal to x − 1 (known already, or waiting with x − 1): a short run pixel by pixel, a long
                    // one (a flat area, the backdrop) a vector at a time past its first pixels.
                    int length = 1;
                    while (length < ShortRun && x + length < width && first[x + length] == pixel && (!cmyk || black[x + length] == black[x]))
                    {
                        length++;
                    }

                    if (length == ShortRun && x + length < width)
                    {
                        int rest = first[(x + length)..].CommonPrefixLength(first[(x + length - 1)..^1]);
                        if (cmyk)
                        {
                            rest = Math.Min(rest, black[(x + length)..].CommonPrefixLength(black[(x + length - 1)..^1]));
                        }

                        length += rest;
                    }

                    if (pending)
                    {
                        ends[count - 1] = x + length;
                    }
                    else
                    {
                        destination.Slice(x, length).Fill(destination[x - 1]);
                    }

                    x += length - 1;
                    continue;
                }

                ulong key = generation | ((ulong)(cmyk ? black[x] & 0xFF : 0) << 32) | pixel;
                int slot = ResultSlot(key);
                if (cacheKeys[slot] == key)
                {
                    destination[x] = cacheValues[slot];
                    pending = false;
                    continue;
                }

                pending = true;
                missKeys[count] = key;
                starts[count] = x;
                ends[count] = x + 1;
                float alpha = (pixel >> 24) / 255f;
                Span<float> c = components.Slice(count++ * inputs, inputs);
                if (alpha <= 0 && !layer.OntoWhite)
                {
                    c.Clear();
                    continue;
                }

                // The plane holds α × value; onto white, value' = α × value + (1 − α) × white, white being 1 (no ink, complemented).
                float scale = layer.OntoWhite ? 1 : 1 / alpha;
                float white = layer.OntoWhite ? 1 - alpha : 0;
                float r = ((((pixel >> 16) & 0xFF) / 255f) + white) * scale;
                float g = ((((pixel >> 8) & 0xFF) / 255f) + white) * scale;
                float b = (((pixel & 0xFF) / 255f) + white) * scale;
                if (cmyk)
                {
                    float k = (((black[x] & 0xFF) / 255f) + white) * scale;
                    (c[0], c[1], c[2], c[3]) = (1 - Math.Clamp(r, 0, 1), 1 - Math.Clamp(g, 0, 1), 1 - Math.Clamp(b, 0, 1), 1 - Math.Clamp(k, 0, 1));
                }
                else
                {
                    (c[0], c[1], c[2]) = (Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
                }
            }

            if (count == 0)
            {
                return;
            }

            Span<float> converted = _groupConverted.AsSpan(0, count * outputs);
            converter.Convert(components[..(count * inputs)], converted, count);
            for (int i = 0; i < count; i++)
            {
                int x = starts[i];
                int alpha = layer.OntoWhite ? 255 : (int)(first[x] >> 24);
                uint value = alpha == 0 ? 0 : Premultiply(_pixelModel.Pack(converted.Slice(i * outputs, outputs)), alpha);
                destination[x..ends[i]].Fill(value);
                int slot = ResultSlot(missKeys[i]);
                cacheKeys[slot] = missKeys[i];
                cacheValues[slot] = value;
            }
        }

        /// <summary>Starts a new generation of the result table unless the converter, the layer's mode and the pixel model are those it holds results for.</summary>
        private void UseResultCache(PdfColorConverter converter, bool ontoWhite, bool cmyk)
        {
            if (ReferenceEquals(converter, _resultCacheConverter) && ontoWhite == _resultCacheOntoWhite && cmyk == _resultCacheCmyk && _pixelModel == _resultCacheModel)
            {
                return;
            }

            _resultCacheConverter = converter;
            _resultCacheOntoWhite = ontoWhite;
            _resultCacheCmyk = cmyk;
            _resultCacheModel = _pixelModel;
            if (_resultCacheKeys.Length == 0 || ++_resultCacheGeneration >= (1 << 23))
            {
                // Generation 0 is never used, so a zeroed key matches nothing.
                _resultCacheKeys = new ulong[ResultCacheSize];
                _resultCacheValues = new uint[ResultCacheSize];
                _resultCacheGeneration = 1;
            }
        }

        /// <summary>The table slot of a result key: Fibonacci hashing of the whole key.</summary>
        private static int ResultSlot(ulong key) => (int)((key * 0x9E3779B97F4A7C15UL) >> (64 - ResultCacheBits));

        /// <summary>One row of an RGB layer's result as gray, for a gray parent: the luminosity of each (premultiplied) pixel.</summary>
        private void GrayResult(GroupLayer layer, int row, Span<uint> destination)
        {
            Span<uint> plane = layer.PlaneRow(0, row, 0, layer.Width);
            Span<byte> rgb = stackalloc byte[3];
            for (int x = 0; x < plane.Length; x++)
            {
                uint pixel = plane[x];
                (rgb[0], rgb[1], rgb[2]) = ((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);
                destination[x] = (_pixelModel.Pack(rgb) & 0x00FFFFFFu) | (pixel & 0xFF000000u);
            }
        }

        /// <summary>Scales an opaque pixel by <paramref name="alpha"/> (0 to 255).</summary>
        private static uint Premultiply(uint opaque, int alpha)
        {
            if (alpha >= 255)
            {
                return opaque;
            }

            uint result = (uint)alpha << 24;
            for (int shift = 0; shift < 24; shift += 8)
            {
                result |= (uint)Compositor.Divide255((int)((opaque >> shift) & 0xFF) * alpha) << shift;
            }

            return result;
        }

        /// <summary>
        /// The pixels a group can paint, in target pixels: its bounding box (when it has one) mapped to the device and widened by
        /// <see cref="GroupMargin"/>, within the clip's bounds and the target.
        /// </summary>
        private bool TryGroupBounds(in DisplayGroup group, out int left, out int top, out int right, out int bottom)
        {
            _clip.GetBounds(out left, out top, out right, out bottom);
            left = Math.Max(left, 0);
            top = Math.Max(top, 0);
            right = Math.Min(right, _width);
            bottom = Math.Min(bottom, _height);
            if (group.HasBoundingBox)
            {
                PdfRectangle box = group.BoundingBox;
                Matrix toDevice = group.Matrix * _device;
                PathPoint a = toDevice.Transform(box.Left, box.Bottom);
                PathPoint b = toDevice.Transform(box.Right, box.Bottom);
                PathPoint c = toDevice.Transform(box.Right, box.Top);
                PathPoint d = toDevice.Transform(box.Left, box.Top);
                double minX = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) - GroupMargin;
                double maxX = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) + GroupMargin;
                double minY = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) - GroupMargin;
                double maxY = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) + GroupMargin;
                if (double.IsFinite(minX + maxX + minY + maxY))
                {
                    left = Math.Max(left, (int)Math.Clamp(Math.Floor(minX), int.MinValue, int.MaxValue));
                    top = Math.Max(top, (int)Math.Clamp(Math.Floor(minY), int.MinValue, int.MaxValue));
                    right = Math.Min(right, (int)Math.Clamp(Math.Ceiling(maxX), int.MinValue, int.MaxValue));
                    bottom = Math.Min(bottom, (int)Math.Clamp(Math.Ceiling(maxY), int.MinValue, int.MaxValue));
                }
            }

            return left < right && top < bottom;
        }

        /// <summary>The pixel model of a group colour space: gray, RGB or CMYK by its number of components (§11.3.4).</summary>
        private static DeviceColorModel ModelOf(PdfColorSpace space) => space.ComponentCount switch
        {
            1 => DeviceColorModel.Gray,
            4 => DeviceColorModel.Cmyk,
            _ => DeviceColorModel.Rgb,
        };

        /// <summary>
        /// Composites a closed layer's result onto its parent, run by run of the clip: as one element of the parent group (§11.4.8),
        /// knocked out when the parent is a knockout group, with the parent's alpha and shape kept when it keeps them.
        /// </summary>
        private readonly ref struct GroupSink : ICoverageSink
        {
            private readonly GroupLayer _layer;
            private readonly GroupLayer? _parent;
            private readonly Bitmap _target;
            private readonly int _parentPass;
            private readonly Span<uint> _source;
            private readonly int _row;
            private readonly int _dx;
            private readonly int _dy;
            private readonly bool _isolatedSource;
            private readonly SoftMaskPlane? _mask;
            private readonly bool _maskIsShape;
            private readonly int _originX;
            private readonly int _originY;

            public GroupSink(
                GroupLayer layer,
                GroupLayer? parent,
                Bitmap target,
                int parentPass,
                Span<uint> source,
                int row,
                int dx,
                int dy,
                bool converted,
                SoftMaskPlane? mask,
                bool maskIsShape,
                int originX,
                int originY)
            {
                _mask = mask;
                _maskIsShape = maskIsShape;
                _originX = originX;
                _originY = originY;
                _layer = layer;
                _parent = parent;
                _target = target;
                _parentPass = parentPass;
                _source = source;
                _row = row;
                _dx = dx;
                _dy = dy;
                _isolatedSource = converted || layer.Isolated || layer.TracksAlpha;
            }

            public void Span(int row, int x, int count, int coverage)
            {
                if (_mask is null)
                {
                    Composite(row, x, count, coverage, Shape(coverage));
                    return;
                }

                // Runs of equal mask values, in render pixels: an opacity mask scales what composites, a shape mask the shape too.
                int end = x + count;
                while (x < end)
                {
                    int next = _mask.Run(row + _originY, x + _originX, end + _originX, out byte value) - _originX;
                    int masked = value == 255 ? coverage : Compositor.Divide255(coverage * value);
                    Composite(row, x, next - x, masked, Shape(_maskIsShape ? masked : coverage));
                    x = next;
                }
            }

            /// <summary>The group's shape over a run: scaled by its alpha constant when that is shape (§11.6.4.4, AIS at <c>Do</c>).</summary>
            private int Shape(int coverage) => _layer.OpacityIsShape ? _layer.Compositor.Scale(coverage) : coverage;

            /// <summary>Composites a run whose opacity is <paramref name="coverage"/> and shape <paramref name="shapeCoverage"/>.</summary>
            private void Composite(int row, int x, int count, int coverage, int shapeCoverage)
            {
                GroupLayer layer = _layer;
                Compositor compositor = layer.Compositor;
                int start = x - _dx;
                Span<uint> target = MemoryMarshal.Cast<byte, uint>(_target.Pixels.Slice((row * _target.Stride) + (x * 4), count * 4));
                Span<uint> backdrop = _parent is { Knockout: true } knockout ? knockout.BackdropRow(_parentPass, row, x, count) : default;
                bool tracksAlpha = _parent is { TracksAlpha: true, Records: true };
                bool tracksShape = _parent is { TracksShape: true, Records: true };
                Span<byte> parentAlpha = tracksAlpha ? _parent!.AlphaRow(row, x, count) : default;
                Span<byte> parentShape = tracksShape ? _parent!.ShapeRow(row, x, count) : default;
                Span<byte> shape = layer.TracksShape ? layer.ShapeRow(_row, start, count) : default;
                Span<byte> alpha = layer.TracksAlpha ? layer.AlphaRow(_row, start, count) : default;
                bool removesBackdrop = !layer.Isolated && layer.TracksAlpha;
                if (backdrop.IsEmpty && !tracksAlpha && !tracksShape && _isolatedSource && !removesBackdrop && compositor.IsNormal)
                {
                    // The common case, an isolated group (or one already converted) in Normal: source-over of the row at one coverage.
                    CompositingRows.OverRow(_source.Slice(start, count), target, compositor.Scale(coverage));
                    return;
                }

                if (backdrop.IsEmpty && !tracksAlpha && !tracksShape && _isolatedSource && !removesBackdrop)
                {
                    // An isolated group (or one already converted) in another blend mode: the row through the blend function.
                    compositor.CompositeRow(_source.Slice(start, count), target, coverage);
                    return;
                }

                if (backdrop.IsEmpty && !tracksAlpha && !tracksShape && !_isolatedSource)
                {
                    // A non-isolated group in any blend mode and no knockout or alpha tracking: the mix with what it started from.
                    CompositingRows.MixRow(target, _source.Slice(start, count), compositor.Scale(coverage));
                    return;
                }

                Span<uint> initial = removesBackdrop ? layer.BackdropRow(layer.Pass, _row, start, count) : default;
                for (int i = 0; i < count; i++)
                {
                    uint complete = _source[start + i];
                    uint source = complete;
                    if (removesBackdrop)
                    {
                        // §11.4.4: the group's own colour and alpha, without the backdrop it was composited over.
                        source = Compositor.RemoveBackdrop(complete, initial[i], alpha[i]);
                    }

                    int fs = layer.TracksShape ? Compositor.Divide255(shape[i] * shapeCoverage) : shapeCoverage;
                    if (backdrop.IsEmpty)
                    {
                        target[i] = _isolatedSource
                            ? compositor.Composite(source, target[i], coverage)
                            : Compositor.Mix(target[i], complete, compositor.Scale(coverage));
                    }
                    else
                    {
                        uint composited = _isolatedSource
                            ? compositor.Composite(source, backdrop[i], coverage)
                            : Compositor.Mix(backdrop[i], complete, compositor.Scale(coverage));
                        target[i] = Compositor.KnockOut(target[i], composited, backdrop[i], fs);
                    }

                    if (tracksAlpha)
                    {
                        int alphaS = Compositor.Divide255(compositor.Scale(coverage) * (int)(source >> 24));
                        parentAlpha[i] = (byte)(_parent!.Knockout
                            ? Math.Min(255, Compositor.Divide255(parentAlpha[i] * (255 - fs)) + alphaS)
                            : Compositor.Union(parentAlpha[i], alphaS));
                    }

                    if (tracksShape)
                    {
                        parentShape[i] = (byte)Compositor.Union(parentShape[i], fs);
                    }
                }
            }
        }
    }
}
