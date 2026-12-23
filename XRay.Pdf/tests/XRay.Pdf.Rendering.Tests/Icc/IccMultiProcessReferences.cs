using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering.Tests.Icc;

/// <summary>
/// Little CMS 2.20 results for the profiles with DToB and BToD tags of <c>tests/XRay.Pdf.Fuzz/Seeds/icc-profile/</c> (double
/// precision, no optimisation, no black point compensation), printed by <c>tools/IccReference/mpe_reference.py</c>, which also
/// writes the profiles; see that script for how each set is computed.
/// </summary>
internal static class IccMultiProcessReferences
{
    /// <summary>Profile, device color, media-relative colorimetric sRGB 0 to 255 (through <c>DToB1</c>).</summary>
    public static TheoryData<string, float[], float[]> Srgb => new()
    {
        { "mpe-rgb.icc", [0f, 0f, 0f], [7.571f, 6.342f, 5.912f] },
        { "mpe-rgb.icc", [1f, 1f, 1f], [255.000f, 255.000f, 255.000f] },
        { "mpe-rgb.icc", [1f, 0f, 0f], [255.000f, 6.398f, 6.073f] },
        { "mpe-rgb.icc", [0f, 1f, 0f], [0.000f, 255.000f, 0.000f] },
        { "mpe-rgb.icc", [0f, 0f, 1f], [7.710f, 6.225f, 255.000f] },
        { "mpe-rgb.icc", [0.5f, 0.5f, 0.5f], [128.128f, 128.029f, 128.001f] },
        { "mpe-rgb.icc", [0.25f, 0.6f, 0.9f], [0.000f, 153.415f, 232.310f] },
        { "mpe-rgb.icc", [0.9f, 0.35f, 0.05f], [255.000f, 90.419f, 6.234f] },
        { "mpe-rgb.icc", [0.02f, 0.03f, 0.01f], [11.585f, 13.612f, 8.244f] },
        { "mpe-cmyk.icc", [0f, 0f, 0f, 0f], [244.187f, 244.154f, 244.195f] },
        { "mpe-cmyk.icc", [1f, 0f, 0f, 0f], [76.804f, 215.062f, 233.131f] },
        { "mpe-cmyk.icc", [0f, 1f, 0f, 0f], [230.865f, 85.332f, 208.615f] },
        { "mpe-cmyk.icc", [0f, 0f, 1f, 0f], [240.958f, 235.362f, 85.354f] },
        { "mpe-cmyk.icc", [0f, 0f, 0f, 1f], [103.396f, 103.381f, 103.400f] },
        { "mpe-cmyk.icc", [0.2f, 0.4f, 0.6f, 0.1f], [213.397f, 190.086f, 161.314f] },
        { "mpe-cmyk.icc", [0.5f, 0.5f, 0.5f, 0.5f], [146.579f, 141.790f, 139.534f] },
        { "mpe-cmyk.icc", [0.85f, 0.15f, 0.6f, 0.3f], [109.299f, 182.141f, 148.527f] },
        { "mpe-gray.icc", [0f], [0.000f, 0.000f, 0.000f] },
        { "mpe-gray.icc", [0.1f], [43.935f, 43.935f, 43.935f] },
        { "mpe-gray.icc", [0.25f], [92.738f, 92.738f, 92.738f] },
        { "mpe-gray.icc", [0.5f], [155.450f, 155.450f, 155.450f] },
        { "mpe-gray.icc", [0.75f], [208.050f, 208.050f, 208.050f] },
        { "mpe-gray.icc", [1f], [255.000f, 255.000f, 255.000f] },
    };

    /// <summary>
    /// Profile, intent, device color, PCS values: media-relative colorimetric by whole transforms (through <c>DToB1</c>); the
    /// perceptual, saturation and ICC-absolute rows are <c>mpe-rgb.icc</c>'s <c>DToB0</c>, <c>DToB2</c> and <c>DToB3</c> evaluated
    /// as pipelines.
    /// </summary>
    public static TheoryData<string, RenderingIntent, float[], float[]> ConnectionSpace => new()
    {
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0f, 0f, 0f], [0.0020f, 0.0020f, 0.0015f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [1f, 1f, 1f], [0.9662f, 1.0020f, 0.8265f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [1f, 0f, 0f], [0.6117f, 0.3131f, 0.0210f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0f, 1f, 0f], [0.2073f, 0.6277f, 0.0624f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0f, 0f, 1f], [0.1512f, 0.0652f, 0.7461f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.5f, 0.5f, 0.5f], [0.2084f, 0.2160f, 0.1781f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.25f, 0.6f, 0.9f], [0.2163f, 0.2671f, 0.6082f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.9f, 0.35f, 0.05f], [0.5035f, 0.3106f, 0.0262f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.02f, 0.03f, 0.01f], [0.0035f, 0.0040f, 0.0022f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0f, 0f, 0f, 0f], [96.2468f, 0.0167f, -0.0156f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [1f, 0f, 0f, 0f], [79.2344f, -34.2679f, -20.4840f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0f, 1f, 0f, 0f], [60.0410f, 66.8735f, -35.0867f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0f, 0f, 1f, 0f], [91.6329f, -10.8275f, 70.1476f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0f, 0f, 0f, 1f], [43.7572f, 0.0089f, -0.0083f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0.2f, 0.4f, 0.6f, 0.1f], [78.4545f, 5.2782f, 17.7731f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0.5f, 0.5f, 0.5f, 0.5f], [59.3045f, 1.5173f, 1.8685f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [0.85f, 0.15f, 0.6f, 0.3f], [68.6241f, -29.6708f, 9.6728f] },
        { "mpe-gray.icc", RenderingIntent.RelativeColorimetric, [0f], [0.0000f, 0.0000f, 0.0000f] },
        { "mpe-gray.icc", RenderingIntent.RelativeColorimetric, [0.1f], [0.0242f, 0.0251f, 0.0207f] },
        { "mpe-gray.icc", RenderingIntent.RelativeColorimetric, [0.25f], [0.1049f, 0.1088f, 0.0898f] },
        { "mpe-gray.icc", RenderingIntent.RelativeColorimetric, [0.5f], [0.3181f, 0.3299f, 0.2721f] },
        { "mpe-gray.icc", RenderingIntent.RelativeColorimetric, [0.75f], [0.6085f, 0.6311f, 0.5206f] },
        { "mpe-gray.icc", RenderingIntent.RelativeColorimetric, [1f], [0.9642f, 1.0000f, 0.8249f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0f, 0f, 0f], [0.0386f, 0.0400f, 0.0330f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [1f, 1f, 1f], [0.9643f, 1.0000f, 0.8251f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [1f, 0f, 0f], [0.4572f, 0.2536f, 0.0463f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0f, 1f, 0f], [0.4083f, 0.7282f, 0.1262f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0f, 0f, 1f], [0.1759f, 0.0982f, 0.7185f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.5f, 0.5f, 0.5f], [0.2400f, 0.2489f, 0.2054f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.25f, 0.6f, 0.9f], [0.2875f, 0.3200f, 0.6076f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.9f, 0.35f, 0.05f], [0.4075f, 0.2778f, 0.0538f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.02f, 0.03f, 0.01f], [0.0388f, 0.0403f, 0.0331f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0f, 0f, 0f], [0.0000f, 0.0000f, 0.0000f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [1f, 1f, 1f], [0.9643f, 1.0000f, 0.8251f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [1f, 0f, 0f], [0.4361f, 0.2225f, 0.0139f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0f, 1f, 0f], [0.3851f, 0.7169f, 0.0971f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0f, 0f, 1f], [0.1431f, 0.0606f, 0.7141f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0.5f, 0.5f, 0.5f], [0.5163f, 0.6444f, 0.3301f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0.25f, 0.6f, 0.9f], [0.5152f, 0.6718f, 0.6906f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0.9f, 0.35f, 0.05f], [0.6173f, 0.6365f, 0.0800f] },
        { "mpe-rgb.icc", RenderingIntent.Saturation, [0.02f, 0.03f, 0.01f], [0.0462f, 0.0776f, 0.0110f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0f, 0f, 0f], [0.0000f, 0.0000f, 0.0000f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [1f, 1f, 1f], [0.9000f, 0.9300f, 0.7401f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [1f, 0f, 0f], [0.5691f, 0.2893f, 0.0175f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0f, 1f, 0f], [0.1916f, 0.5819f, 0.0546f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0f, 0f, 1f], [0.1393f, 0.0588f, 0.6680f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.5f, 0.5f, 0.5f], [0.1959f, 0.2024f, 0.1611f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.25f, 0.6f, 0.9f], [0.1997f, 0.2495f, 0.5484f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.9f, 0.35f, 0.05f], [0.4706f, 0.2873f, 0.0202f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.02f, 0.03f, 0.01f], [0.0002f, 0.0003f, 0.0001f] },
    };

    /// <summary>
    /// Profile, intent, PCS values, device color: media-relative colorimetric by whole transforms (through <c>BToD1</c>); the
    /// perceptual and ICC-absolute rows are <c>mpe-rgb.icc</c>'s <c>BToD0</c> and <c>BToD3</c> evaluated as pipelines.
    /// </summary>
    public static TheoryData<string, RenderingIntent, float[], float[]> FromConnectionSpace => new()
    {
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.2f, 0.2f, 0.15f], [0.5032f, 0.4738f, 0.4592f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.5f, 0.45f, 0.3f], [0.7989f, 0.6507f, 0.6294f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.77f, 0.8f, 0.66f], [0.9039f, 0.9060f, 0.9054f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.1f, 0.05f, 0.4f], [0.1791f, 0.0959f, 0.7571f] },
        { "mpe-rgb.icc", RenderingIntent.RelativeColorimetric, [0.004f, 0.004f, 0.003f], [0.0283f, 0.0249f, 0.0233f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [50f, 0f, 0f], [0.3183f, 0.2990f, 0.2993f, 0.1575f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [75f, 20f, -30f], [0.2489f, 0.2694f, 0.1721f, 0.0394f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [30f, -40f, 25f], [0.4510f, 0.3213f, 0.4231f, 0.3150f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [90f, 5f, 60f], [0.0752f, 0.0961f, 0.4011f, 0.0158f] },
        { "mpe-cmyk.icc", RenderingIntent.RelativeColorimetric, [20f, 10f, 10f], [0.3257f, 0.3367f, 0.3406f, 0.4095f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.2f, 0.2f, 0.15f], [0.2077f, 0.1885f, 0.1703f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.5f, 0.45f, 0.3f], [0.5985f, 0.3731f, 0.3546f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.77f, 0.8f, 0.66f], [0.7956f, 0.7984f, 0.7983f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.1f, 0.05f, 0.4f], [0.0938f, 0.0514f, 0.5325f] },
        { "mpe-rgb.icc", RenderingIntent.Perceptual, [0.004f, 0.004f, 0.003f], [0.0027f, 0.0024f, 0.0022f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.2f, 0.2f, 0.15f], [0.5148f, 0.4898f, 0.4828f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.5f, 0.45f, 0.3f], [0.8173f, 0.6698f, 0.6582f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.77f, 0.8f, 0.66f], [0.9251f, 0.9364f, 0.9509f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.1f, 0.05f, 0.4f], [0.1876f, 0.1393f, 0.7911f] },
        { "mpe-rgb.icc", RenderingIntent.AbsoluteColorimetric, [0.004f, 0.004f, 0.003f], [0.0870f, 0.0827f, 0.0816f] },
    };
}
