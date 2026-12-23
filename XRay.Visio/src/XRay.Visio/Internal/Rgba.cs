using System.Globalization;

namespace XRay.Visio.Internal;

/// <summary>A colour. Alpha is 1 when it is opaque.</summary>
internal readonly record struct Rgba(byte R, byte G, byte B, double A = 1)
{
    public static readonly Rgba Black = new(0, 0, 0);

    public static readonly Rgba White = new(255, 255, 255);

    /// <summary>The first 24 entries of the colour table ([MS-VSDX] 2.2.7.6).</summary>
    private static readonly uint[] Table =
    [
        0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0xFF00FF, 0x00FFFF, 0x800000, 0x008000, 0x000080, 0x808000,
        0x800080, 0x008080, 0xC0C0C0, 0xE6E6E6, 0xCDCDCD, 0xB3B3B3, 0x9A9A9A, 0x808080, 0x666666, 0x4D4D4D, 0x333333, 0x1A1A1A,
    ];

    public string Hex => string.Create(CultureInfo.InvariantCulture, $"#{R:x2}{G:x2}{B:x2}");

    /// <summary>The lightness of the HSL model, 0 to 1.</summary>
    public double Luminance => (Math.Max(R, Math.Max(G, B)) + Math.Min(R, Math.Min(G, B))) / 510.0;

    public Rgba WithAlpha(double alpha) => this with { A = double.IsNaN(alpha) ? 1 : Math.Clamp(alpha, 0, 1) };

    public Rgba WithTransparency(double transparency) => WithAlpha(1 - transparency);

    public static Rgba FromRgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Reads "#rrggbb" or "rrggbb".</summary>
    public static Rgba? ParseHex(ReadOnlySpan<char> text)
    {
        text = text.Trim().TrimStart('#');
        return text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? FromRgb(rgb) : null;
    }

    /// <summary>The colour of an index; black, the first entry, when the table does not have it.</summary>
    public static Rgba FromIndex(int index, IReadOnlyDictionary<int, Rgba> custom) =>
        custom.TryGetValue(index, out var colour) ? colour : (uint)index < (uint)Table.Length ? FromRgb(Table[index]) : Black;

    public static Rgba Mix(Rgba a, Rgba b, double t) => new(
        (byte)Math.Round(a.R + ((b.R - a.R) * t)),
        (byte)Math.Round(a.G + ((b.G - a.G) * t)),
        (byte)Math.Round(a.B + ((b.B - a.B) * t)),
        a.A + ((b.A - a.A) * t));
}
