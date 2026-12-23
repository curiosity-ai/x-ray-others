using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Shadings;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Recoloring;

/// <summary>
/// Converts a shading to the target device space in a copy of it: a shading with a function gets a Type 0 sampled function of the
/// converted colors, a mesh without one gets its vertex colors converted, and a <c>Background</c> is converted too.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.7.4.3 (Table 77), §8.7.4.5.2 to §8.7.4.5.8 and §7.10.2. The function is sampled 256 times per input across the
/// domain the shading evaluates it over (Types 1 to 3: the shading's <c>Domain</c>; meshes: the function's), at 16 bits, so it is
/// exact at the samples and within 8-bit rounding between them. A mesh's data is written again from its decoded vertices and patches:
/// each triangle of a Type 4 mesh as three vertices with flag 0, a lattice as it was, each Coons or tensor patch with flag 0 and its
/// boundary (and, for Type 7, inner) points; coordinates keep their width and <c>Decode</c> range, colors take 16 bits over [0 1].
/// </para>
/// </remarks>
internal static class ShadingRecoloring
{
    /// <summary>The samples per input of a resampled function.</summary>
    public const int Samples = 256;

    private static readonly CosName Background = new("Background");
    private static readonly CosName BitsPerComponent = new("BitsPerComponent");
    private static readonly CosName ColorSpace = new("ColorSpace");
    private static readonly CosName Decode = new("Decode");
    private static readonly CosName Function = new("Function");

    /// <summary>Returns the converted shading's reference, or <see langword="null"/> when it stays as it is.</summary>
    public static CosObject? Convert(ColorConversionSession session, PdfShading shading, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        PdfColorSpace space = shading.ColorSpace;
        ColorAction action = session.Classify(space, defaults);
        if (action == ColorAction.KeepSpot)
        {
            session.RecordSpot(space);
            return null;
        }

        if (action is not (ColorAction.Convert or ColorAction.ConvertIndexed) || session.IsDryRun)
        {
            return null;
        }

        ColorTarget target = session.Target;
        PdfDocument document = session.Document;
        PdfColorSpace interpolation = shading.InterpolationColorSpace;
        PdfColorConverter converter = target.GetConverter(interpolation, defaults, intent);
        PdfColorConverter backgroundConverter = target.GetConverter(space, defaults, intent);
        CosDictionary dictionary;
        CosStream? stream = null;
        if (shading is PdfMeshShading mesh)
        {
            if (shading.HasFunction)
            {
                stream = ColorConversionSession.Copy((CosStream)document.Resolve(shading.CosObject), keepEncoding: true);
                dictionary = stream.Dictionary;
                dictionary[Function] = Resample(session, shading, converter, FunctionDomain(shading));
            }
            else
            {
                stream = ColorConversionSession.Copy((CosStream)document.Resolve(shading.CosObject), keepEncoding: false);
                dictionary = stream.Dictionary;
                if (!WriteMesh(session, mesh, converter, stream))
                {
                    return null;
                }
            }
        }
        else
        {
            dictionary = ColorConversionSession.CopyDictionary(shading.Dictionary);
            double[] domain = shading switch
            {
                PdfFunctionShading function => [.. function.Domain],
                PdfAxialShading axial => [.. axial.Domain],
                PdfRadialShading radial => [.. radial.Domain],
                _ => [0, 1],
            };
            dictionary[Function] = Resample(session, shading, converter, domain);
        }

        dictionary[ColorSpace] = target.Name;
        if (shading.Background is { Count: > 0 } background)
        {
            Span<float> input = stackalloc float[PdfColor.MaxComponents];
            int count = Math.Min(background.Count, input.Length);
            for (int i = 0; i < count; i++)
            {
                input[i] = background[i];
            }

            Span<float> output = stackalloc float[4];
            target.Convert(backgroundConverter, input[..count], output);
            dictionary[Background] = ColorConversionSession.Numbers(output[..target.Components]);
        }

        return document.AddObject(stream ?? (CosObject)dictionary);
    }

    /// <summary>The domain of a mesh's function: its first function's <c>Domain</c>, else [0 1].</summary>
    private static double[] FunctionDomain(PdfShading shading) =>
        shading.Functions is [{ Domain: { Count: >= 2 } domain }, ..] ? [domain[0], domain[1]] : [0, 1];

    /// <summary>Samples the shading's colors, converted, into a Type 0 function over <paramref name="domain"/>.</summary>
    private static CosReference Resample(ColorConversionSession session, PdfShading shading, PdfColorConverter converter, double[] domain)
    {
        ColorTarget target = session.Target;
        int inputs = domain.Length / 2;
        int points = inputs == 2 ? Samples * Samples : Samples;
        int outputs = target.Components;
        var samples = new ushort[points * outputs];
        Span<float> input = stackalloc float[2];
        Span<float> color = stackalloc float[PdfColor.MaxComponents];
        Span<float> converted = stackalloc float[4];
        for (int k = 0; k < points; k++)
        {
            for (int i = 0, rest = k; i < inputs; i++, rest /= Samples)
            {
                int index = rest % Samples;
                input[i] = (float)(domain[2 * i] + ((domain[(2 * i) + 1] - domain[2 * i]) * index / (Samples - 1)));
            }

            color.Clear();
            shading.EvaluateFunction(input[..inputs], color);
            target.Convert(converter, color[..shading.ColorComponentCount], converted);
            for (int c = 0; c < outputs; c++)
            {
                samples[(k * outputs) + c] = (ushort)Math.Clamp((int)Math.Round(converted[c] * ushort.MaxValue), 0, ushort.MaxValue);
            }
        }

        return session.SampledFunction(domain, Samples, outputs, samples);
    }

    /// <summary>Writes a mesh's data again with converted colors; false when the mesh has nothing to write.</summary>
    private static bool WriteMesh(ColorConversionSession session, PdfMeshShading mesh, PdfColorConverter converter, CosStream stream)
    {
        ColorTarget target = session.Target;
        IReadOnlyList<double> decode = mesh.Decode;
        int outputs = target.Components;
        int stride = mesh.ColorStride;
        var writer = new MeshBitWriter();
        var layout = new Layout(mesh.BitsPerCoordinate, mesh.BitsPerFlag, decode[0], decode[1], decode[2], decode[3]);
        Span<float> converted = stackalloc float[4];
        int type = (int)mesh.ShadingType;
        switch (mesh)
        {
            case PdfTriangleMeshShading triangles when type == 4:
                {
                    ReadOnlySpan<PathPoint> vertices = triangles.Vertices;
                    ReadOnlySpan<float> colors = triangles.VertexColors;
                    ReadOnlySpan<int> corners = triangles.Triangles;
                    if (corners.IsEmpty)
                    {
                        return false;
                    }

                    foreach (int vertex in corners)
                    {
                        writer.Write(0, layout.FlagBits);
                        layout.WritePoint(writer, vertices[vertex]);
                        WriteColor(writer, target, converter, colors.Slice(vertex * stride, stride), converted);
                        writer.AlignToByte();
                    }

                    break;
                }

            case PdfTriangleMeshShading lattice:
                {
                    ReadOnlySpan<PathPoint> vertices = lattice.Vertices;
                    ReadOnlySpan<float> colors = lattice.VertexColors;
                    if (vertices.IsEmpty)
                    {
                        return false;
                    }

                    for (int vertex = 0; vertex < vertices.Length; vertex++)
                    {
                        layout.WritePoint(writer, vertices[vertex]);
                        WriteColor(writer, target, converter, colors.Slice(vertex * stride, stride), converted);
                        writer.AlignToByte();
                    }

                    break;
                }

            case PdfPatchMeshShading patches:
                {
                    if (patches.PatchCount == 0)
                    {
                        return false;
                    }

                    int pointCount = patches.IsCoons ? 12 : 16;
                    ReadOnlySpan<PathPoint> points = patches.ControlPoints;
                    ReadOnlySpan<float> colors = patches.CornerColors;
                    ReadOnlySpan<byte> ring = MeshDecoder.Ring;
                    for (int patch = 0; patch < patches.PatchCount; patch++)
                    {
                        writer.Write(0, layout.FlagBits);
                        for (int n = 0; n < pointCount; n++)
                        {
                            byte packed = ring[n];
                            layout.WritePoint(writer, points[(patch * 16) + ((packed >> 4) * 4) + (packed & 0xF)]);
                        }

                        for (int corner = 0; corner < 4; corner++)
                        {
                            WriteColor(writer, target, converter, colors.Slice(((patch * 4) + corner) * stride, stride), converted);
                        }

                        writer.AlignToByte();
                    }

                    break;
                }

            default:
                return false;
        }

        CosDictionary dictionary = stream.Dictionary;
        var newDecode = new CosArray([new CosReal(decode[0]), new CosReal(decode[1]), new CosReal(decode[2]), new CosReal(decode[3])]);
        for (int c = 0; c < outputs; c++)
        {
            newDecode.Add(new CosInteger(0));
            newDecode.Add(new CosInteger(1));
        }

        dictionary[Decode] = newDecode;
        dictionary[BitsPerComponent] = new CosInteger(16);
        dictionary[FilterNames.Filter] = FilterNames.FlateDecode;
        session.Document.EncodeStream(stream, writer.Written);
        return true;
    }

    private static void WriteColor(MeshBitWriter writer, ColorTarget target, PdfColorConverter converter, ReadOnlySpan<float> color, Span<float> converted)
    {
        target.Convert(converter, color, converted);
        for (int c = 0; c < target.Components; c++)
        {
            writer.Write((uint)Math.Clamp((int)Math.Round(converted[c] * ushort.MaxValue), 0, ushort.MaxValue), 16);
        }
    }

    /// <summary>The coordinate fields of the mesh being written: its own widths and <c>Decode</c> ranges, so coordinates read back as they were.</summary>
    private readonly struct Layout(int coordinateBits, int flagBits, double xMin, double xMax, double yMin, double yMax)
    {
        private readonly double _denominator = (double)((1UL << coordinateBits) - 1);

        public int FlagBits { get; } = flagBits;

        public void WritePoint(MeshBitWriter writer, PathPoint point)
        {
            writer.Write(Quantize(point.X, xMin, xMax), coordinateBits);
            writer.Write(Quantize(point.Y, yMin, yMax), coordinateBits);
        }

        private uint Quantize(double value, double minimum, double maximum)
        {
            if (maximum == minimum)
            {
                return 0;
            }

            double raw = Math.Round((value - minimum) * _denominator / (maximum - minimum));
            return (uint)Math.Clamp(raw, 0, _denominator);
        }
    }

    /// <summary>Writes unsigned fields of 1 to 32 bits, most significant bit first: the inverse of <see cref="MeshBitReader"/>.</summary>
    private sealed class MeshBitWriter
    {
        private readonly List<byte> _bytes = [];
        private ulong _pending;
        private int _bits;

        public byte[] Written
        {
            get
            {
                AlignToByte();
                return [.. _bytes];
            }
        }

        public void Write(uint value, int width)
        {
            if (width == 0)
            {
                return;
            }

            _pending = (_pending << width) | (value & (width == 32 ? uint.MaxValue : (1u << width) - 1));
            _bits += width;
            while (_bits >= 8)
            {
                _bits -= 8;
                _bytes.Add((byte)(_pending >> _bits));
            }

            _pending &= (1UL << _bits) - 1;
        }

        public void AlignToByte()
        {
            if (_bits > 0)
            {
                Write(0, 8 - _bits);
            }
        }
    }
}
