using System.Globalization;

namespace XRay.Publisher.Internal;

/// <summary>A colour. Alpha is 1 when it is opaque.</summary>
internal readonly record struct Rgba(byte R, byte G, byte B, double A = 1)
{
    public static readonly Rgba Black = new(0, 0, 0);

    public static readonly Rgba White = new(255, 255, 255);

    public string Hex => string.Create(CultureInfo.InvariantCulture, $"#{R:x2}{G:x2}{B:x2}");

    public Rgba WithAlpha(double alpha) => this with { A = double.IsNaN(alpha) ? 1 : Math.Clamp(alpha, 0, 1) };

    public Rgba WithTransparency(double transparency) => WithAlpha(1 - transparency);

    public static Rgba FromRgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Reads "#rrggbb" or "rrggbb".</summary>
    public static Rgba? ParseHex(ReadOnlySpan<char> text)
    {
        text = text.Trim().TrimStart('#');
        return text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? FromRgb(rgb) : null;
    }

    public static Rgba Mix(Rgba a, Rgba b, double t) => new(
        (byte)Math.Round(a.R + ((b.R - a.R) * t)),
        (byte)Math.Round(a.G + ((b.G - a.G) * t)),
        (byte)Math.Round(a.B + ((b.B - a.B) * t)),
        a.A + ((b.A - a.A) * t));
}
