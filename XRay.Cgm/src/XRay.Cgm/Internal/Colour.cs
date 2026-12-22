namespace XRay.Cgm.Internal;

/// <summary>A resolved colour, one byte per channel.</summary>
internal readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static readonly Rgba Black = new(0, 0, 0);
    public static readonly Rgba White = new(255, 255, 255);
}

/// <summary>A colour as the metafile wrote it: an index into the colour table, or components in the current colour model.</summary>
internal readonly record struct ColourSpec(bool Indexed, int Index, uint C0, uint C1, uint C2, uint C3)
{
    public static ColourSpec FromIndex(int index) => new(true, index, 0, 0, 0, 0);
}

internal enum ColourModel
{
    Rgb = 1,
    CieLab = 2,
    CieLuv = 3,
    Cmyk = 4,
    RgbRelated = 5,
}

/// <summary>COLOUR MODEL and COLOUR VALUE EXTENT: how direct components become RGB.</summary>
internal sealed class ColourSpace
{
    public ColourModel Model { get; set; } = ColourModel.Rgb;

    public uint[]? Minimum { get; set; }

    public uint[]? Maximum { get; set; }

    /// <summary>Scale and offset pairs of the three components, for the CIE models.</summary>
    public double[]? ScaleOffset { get; set; }

    public int Components => Model == ColourModel.Cmyk ? 4 : 3;

    public Rgba Convert(ColourSpec c)
    {
        if (Model == ColourModel.Cmyk)
        {
            var (cy, m, y, k) = (Unit(c.C0, 0), Unit(c.C1, 1), Unit(c.C2, 2), Unit(c.C3, 3));
            return new Rgba(Byte((1 - cy) * (1 - k)), Byte((1 - m) * (1 - k)), Byte((1 - y) * (1 - k)));
        }

        if (Model is ColourModel.CieLab or ColourModel.CieLuv && ScaleOffset is { Length: >= 6 } s)
        {
            var l = (c.C0 * s[0]) + s[1];
            var a = (c.C1 * s[2]) + s[3];
            var b = (c.C2 * s[4]) + s[5];
            return Model == ColourModel.CieLab ? FromLab(l, a, b) : FromLuv(l, a, b);
        }

        return new Rgba(Byte(Unit(c.C0, 0)), Byte(Unit(c.C1, 1)), Byte(Unit(c.C2, 2)));
    }

    private double Unit(uint value, int component)
    {
        double min = Minimum is { } lo && component < lo.Length ? lo[component] : 0;
        double max = Maximum is { } hi && component < hi.Length ? hi[component] : 255;
        return max == min ? 0 : Math.Clamp((value - min) / (max - min), 0, 1);
    }

    private static byte Byte(double unit) => (byte)Math.Clamp(Math.Round(unit * 255), 0, 255);

    private static Rgba FromLab(double l, double a, double b)
    {
        var fy = (l + 16) / 116;
        return FromXyz(0.9505 * Cube(fy + (a / 500)), Cube(fy), 1.089 * Cube(fy - (b / 200)));

        static double Cube(double f) => f > 6.0 / 29 ? f * f * f : 3 * (6.0 / 29) * (6.0 / 29) * (f - (4.0 / 29));
    }

    private static Rgba FromLuv(double l, double u, double v)
    {
        if (l <= 0)
        {
            return Rgba.Black;
        }

        var up = (u / (13 * l)) + 0.19784;
        var vp = (v / (13 * l)) + 0.46834;
        if (vp == 0)
        {
            return Rgba.Black;
        }

        var y = l > 8 ? Math.Pow((l + 16) / 116, 3) : l * Math.Pow(3.0 / 29, 3);
        return FromXyz(y * 9 * up / (4 * vp), y, y * (12 - (3 * up) - (20 * vp)) / (4 * vp));
    }

    private static Rgba FromXyz(double x, double y, double z)
    {
        return new Rgba(
            Byte(Gamma((3.2406 * x) - (1.5372 * y) - (0.4986 * z))),
            Byte(Gamma((-0.9689 * x) + (1.8758 * y) + (0.0415 * z))),
            Byte(Gamma((0.0557 * x) - (0.2040 * y) + (1.0570 * z))));

        static double Gamma(double c) => c <= 0.0031308 ? Math.Max(0, 12.92 * c) : (1.055 * Math.Pow(c, 1 / 2.4)) - 0.055;
    }
}
