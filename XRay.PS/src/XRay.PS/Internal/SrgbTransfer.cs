namespace XRay.PS.Internal;

/// <summary>The transfer function of sRGB (IEC 61966-2-1).</summary>
internal static class SrgbTransfer
{
    /// <summary>The sRGB value of a linear one, both from 0 to 1; what is outside is cut off.</summary>
    public static double Encode(double linear) => linear switch
    {
        not > 0.0 => 0.0,
        >= 1.0 => 1.0,
        <= 0.0031308 => 12.92 * linear,
        _ => 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055,
    };
}
