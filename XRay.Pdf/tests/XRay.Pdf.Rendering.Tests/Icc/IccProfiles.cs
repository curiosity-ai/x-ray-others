using System.Buffers.Binary;
using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Rendering.Tests.Icc;

/// <summary>Synthesizes ICC profiles (ICC.1:2022 §7.2 header, §7.3 tag table, §10 tag types) and ICCBased spaces for the engine's tests.</summary>
internal static class IccProfiles
{
    /// <summary>A profile with the given class, data colour space, connection space, version and tags (signature, data).</summary>
    public static byte[] Profile(string deviceClass, string space, (string Signature, byte[] Data)[] tags, byte major = 4, string pcs = "XYZ ")
    {
        var table = new List<byte>();
        var data = new List<byte>();
        int offset = 128 + 4 + (12 * tags.Length);
        foreach ((string signature, byte[] body) in tags)
        {
            table.AddRange(Encoding.ASCII.GetBytes(signature));
            table.AddRange(UInt32(offset + data.Count));
            table.AddRange(UInt32(body.Length));
            data.AddRange(body);
            data.AddRange(new byte[(4 - (body.Length % 4)) % 4]);
        }

        byte[] profile = new byte[128 + 4 + table.Count + data.Count];
        BinaryPrimitives.WriteUInt32BigEndian(profile, (uint)profile.Length);
        profile[8] = major;
        profile[9] = 0x40;
        Encoding.ASCII.GetBytes(deviceClass).CopyTo(profile, 12);
        Encoding.ASCII.GetBytes(space).CopyTo(profile, 16);
        Encoding.ASCII.GetBytes(pcs).CopyTo(profile, 20);
        Encoding.ASCII.GetBytes("acsp").CopyTo(profile, 36);
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(68), 0x0000F6D6);
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(72), 0x00010000);
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(76), 0x0000D32D);
        BinaryPrimitives.WriteUInt32BigEndian(profile.AsSpan(128), (uint)tags.Length);
        table.CopyTo(profile, 132);
        data.CopyTo(profile, 132 + table.Count);
        return profile;
    }

    /// <summary>A display RGB matrix/TRC profile: the D50-adapted sRGB primaries and the given curves (default gamma 1.8 each).</summary>
    public static byte[] Rgb(byte[]? red = null, byte[]? green = null, byte[]? blue = null) => Profile("mntr", "RGB ",
    [
        ("wtpt", Xyz(0.9642, 1, 0.8249)),
        ("rXYZ", Xyz(0.4361, 0.2225, 0.0139)),
        ("gXYZ", Xyz(0.3851, 0.7169, 0.0971)),
        ("bXYZ", Xyz(0.1431, 0.0606, 0.7141)),
        ("rTRC", red ?? Gamma(1.8)),
        ("gTRC", green ?? Gamma(1.8)),
        ("bTRC", blue ?? Gamma(1.8)),
    ]);

    /// <summary>An XYZType tag (§10.31).</summary>
    public static byte[] Xyz(double x, double y, double z) => [.. "XYZ "u8, 0, 0, 0, 0, .. Fixed(x), .. Fixed(y), .. Fixed(z)];

    /// <summary>A curveType tag with one u8Fixed8Number gamma (§10.6).</summary>
    public static byte[] Gamma(double gamma) => [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, .. UInt16((int)Math.Round(gamma * 256))];

    /// <summary>A curveType tag with a raw entry count and the given entries (§10.6).</summary>
    public static byte[] Curve(uint count, params ushort[] entries) =>
        [.. "curv"u8, 0, 0, 0, 0, .. UInt32((int)count), .. entries.SelectMany(static e => UInt16(e))];

    /// <summary>A parametricCurveType tag (§10.18).</summary>
    public static byte[] Parametric(ushort function, params double[] parameters) =>
        [.. "para"u8, 0, 0, 0, 0, .. UInt16(function), 0, 0, .. parameters.SelectMany(Fixed)];

    /// <summary>A multiProcessElementsType tag (§10.16, Table 55): the elements in processing order, each on a 4-byte boundary.</summary>
    public static byte[] MultiProcess(int inputs, int outputs, params byte[][] elements)
    {
        var positions = new List<byte>();
        var body = new List<byte>();
        int offset = 16 + (8 * elements.Length);
        foreach (byte[] element in elements)
        {
            positions.AddRange(UInt32(offset + body.Count));
            positions.AddRange(UInt32(element.Length));
            body.AddRange(element);
            body.AddRange(new byte[(4 - (element.Length % 4)) % 4]);
        }

        return [.. "mpet"u8, 0, 0, 0, 0, .. UInt16(inputs), .. UInt16(outputs), .. UInt32(elements.Length), .. positions, .. body];
    }

    /// <summary>A curve set element (§10.16.2.2, Table 57) of the given curves, one per channel.</summary>
    public static byte[] CurveSet(params byte[][] curves)
    {
        var positions = new List<byte>();
        var body = new List<byte>();
        int offset = 12 + (8 * curves.Length);
        foreach (byte[] curve in curves)
        {
            positions.AddRange(UInt32(offset + body.Count));
            positions.AddRange(UInt32(curve.Length));
            body.AddRange(curve);
        }

        return [.. "cvst"u8, 0, 0, 0, 0, .. UInt16(curves.Length), .. UInt16(curves.Length), .. positions, .. body];
    }

    /// <summary>A one-segment curve (Table 58) of a formula segment (Tables 59 and 60).</summary>
    public static byte[] FormulaCurve(ushort function, params float[] parameters) => SegmentedCurve([], Formula(function, parameters));

    /// <summary>A curve (Table 58) of the given segments between the given break-points.</summary>
    public static byte[] SegmentedCurve(float[] breakPoints, params byte[][] segments) =>
        [.. "curf"u8, 0, 0, 0, 0, .. UInt16(segments.Length), 0, 0, .. breakPoints.SelectMany(Float), .. segments.SelectMany(static s => s)];

    /// <summary>A formula segment (Tables 59 and 60).</summary>
    public static byte[] Formula(ushort function, params float[] parameters) =>
        [.. "parf"u8, 0, 0, 0, 0, .. UInt16(function), 0, 0, .. parameters.SelectMany(Float)];

    /// <summary>A sampled segment (Table 61).</summary>
    public static byte[] Sampled(params float[] entries) => [.. "samf"u8, 0, 0, 0, 0, .. UInt32(entries.Length), .. entries.SelectMany(Float)];

    /// <summary>A matrix element (§10.16.2.3, Table 62): q rows of p values, then q offsets.</summary>
    public static byte[] MatrixElement(int inputs, int outputs, params float[] values) =>
        [.. "matf"u8, 0, 0, 0, 0, .. UInt16(inputs), .. UInt16(outputs), .. values.SelectMany(Float)];

    /// <summary>A CLUT element (§10.16.2.4, Table 63) with the given grid points per input and float32Number values.</summary>
    public static byte[] ClutElement(byte[] grid, int outputs, params float[] values) =>
        [.. "clut"u8, 0, 0, 0, 0, .. UInt16(grid.Length), .. UInt16(outputs), .. grid, .. new byte[16 - grid.Length], .. values.SelectMany(Float)];

    /// <summary>A direct <c>[/ICCBased stream]</c> array holding <paramref name="profile"/>, with extra stream dictionary entries.</summary>
    public static CosArray Space(byte[] profile, int components, string? alternate = null)
    {
        var dictionary = new CosDictionary { [new CosName("N")] = new CosInteger(components) };
        if (alternate is not null)
        {
            dictionary[new CosName("Alternate")] = new CosName(alternate);
        }

        return [new CosName("ICCBased"), new CosStream(dictionary, profile)];
    }

    /// <summary>Converts one colour to RGB through <paramref name="document"/>'s colour management.</summary>
    public static float[] Rgb(this PdfDocument document, PdfColorSpace space, params float[] components)
    {
        float[] rgb = new float[3];
        document.GetColorConverter(space).Convert(components, rgb);
        return rgb;
    }

    private static byte[] Fixed(double value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, (int)Math.Round(value * 65536));
        return bytes;
    }

    private static byte[] Float(float value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(bytes, value);
        return bytes;
    }

    private static byte[] UInt16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] UInt32(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }
}
