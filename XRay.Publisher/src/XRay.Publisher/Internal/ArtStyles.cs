using System.Text;
using XRay.Pdf.Graphics;

namespace XRay.Publisher.Internal;

/// <summary>Turns the properties of a shape into the styles it is drawn with.</summary>
internal sealed class ArtStyles(IReadOnlyList<Rgba?> palette, IReadOnlyDictionary<int, ImageData> images, ReadContext context)
{
    /// <summary>A colour as [MS-ODRAW] stores it: three bytes, and one that says what they mean.</summary>
    public Rgba? Colour(uint value)
    {
        var flags = value >> 24;
        if (flags is not (0 or 0xFF))
        {
            if ((flags & 0x08) != 0)
            {
                var index = (int)(value & 0xFF);
                return index < palette.Count ? palette[index] : null;
            }

            if ((flags & 0x10) != 0)
            {
                return SystemColour(value & 0xFFFF);
            }

            if ((flags & 0x01) != 0)
            {
                return null;
            }
        }

        return new Rgba((byte)value, (byte)(value >> 8), (byte)(value >> 16));
    }

    private static Rgba? SystemColour(uint index) => (index & 0xFF) switch
    {
        0 or 5 or 8 or 9 or 14 or 20 or 22 => Rgba.White,
        4 or 10 or 11 or 15 => new Rgba(0xC0, 0xC0, 0xC0),
        12 or 16 or 21 => new Rgba(0x80, 0x80, 0x80),
        6 or 7 or 18 => Rgba.Black,
        _ => null,
    };

    public FillStyle? Fill(ArtProperties p)
    {
        if (p.Switch(0x01BF, 4) == false || p.Get(0x0181) is not { } reference || Colour(reference) is not { } colour)
        {
            return null;
        }

        var opacity = p.Fixed(0x0182, 1);
        colour = colour.WithAlpha(opacity);
        var back = (Colour(p.Get(0x0183) ?? 0xFFFFFF) ?? Rgba.White).WithAlpha(p.Fixed(0x0184, 1));
        var type = p.Get(0x0180) ?? 0;
        switch (type)
        {
            case 0:
                return new FillStyle(FillKind.Solid, colour, back);
            case 1 or 2 or 3 when p.Get(0x0186) is { } number && images.TryGetValue((int)number, out var image):
                return new FillStyle(type switch { 1 => FillKind.Pattern, 2 => FillKind.Texture, _ => FillKind.Picture }, colour, back) { Image = image };
            case >= 4 and <= 8:
                var stops = Stops(p, colour, back, opacity);
                if (type is 5 or 6)
                {
                    // The rectangle that the gradient runs out from; its first colour is the outer one.
                    double x = (p.Fixed(0x018D, 0) + p.Fixed(0x018F, 0)) / 2, y = (p.Fixed(0x018E, 0) + p.Fixed(0x0190, 0)) / 2;
                    return new FillStyle(FillKind.Radial, colour, back) { Stops = Reverse(stops), Middle = new PathPoint(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)) };
                }

                return new FillStyle(FillKind.Linear, colour, back)
                {
                    Angle = p.Fixed(0x018B, 0),
                    Scaled = type != 4,
                    Stops = Focus(stops, Math.Clamp(p.Get(0x018C, 0), -100, 100)),
                };
            default:
                context.Warn("A fill of an unknown kind was drawn in its first colour.");
                return new FillStyle(FillKind.Solid, colour, back);
        }
    }

    private List<GradientStop> Stops(ArtProperties p, Rgba colour, Rgba back, double opacity)
    {
        var result = new List<GradientStop>();
        if (p.Entries(0x0197) is { Size: 8 } entries)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var at = 6 + (i * 8);
                result.Add(Stop(Math.Clamp(Bytes.I32(entries.Data, at + 4) / 65536.0, 0, 1), (Colour(Bytes.U32(entries.Data, at)) ?? Rgba.White).WithAlpha(opacity)));
            }

            result.Sort((a, b) => a.Position.CompareTo(b.Position));
        }

        if (result.Count < 2)
        {
            result = [Stop(0, colour), Stop(1, back)];
        }

        return result;
    }

    private static List<GradientStop> Reverse(List<GradientStop> stops) => [.. stops.AsEnumerable().Reverse().Select(s => At(s, 1 - s.Position))];

    /// <summary>Moves the place where the ramp turns back into the frame.</summary>
    private static List<GradientStop> Focus(List<GradientStop> stops, int focus)
    {
        if (focus == 0)
        {
            return stops;
        }

        var reversed = Reverse(stops);
        if (Math.Abs(focus) == 100)
        {
            return reversed;
        }

        var pivot = focus > 0 ? (100 - focus) / 100.0 : -focus / 100.0;
        var (first, second) = focus > 0 ? (stops, reversed) : (reversed, stops);
        return [.. first.Select(s => At(s, s.Position * pivot)), .. second.Skip(1).Select(s => At(s, pivot + (s.Position * (1 - pivot))))];
    }

    private static GradientStop Stop(double position, Rgba colour) => new(position, colour);

    private static GradientStop At(GradientStop stop, double position) => new(position, stop.Colour);

    public LineStyle? Line(ArtProperties p)
    {
        if (p.Switch(0x01FF, 3) == false || p.Get(0x01C0) is not { } reference || Colour(reference) is not { } colour)
        {
            return null;
        }

        var width = Math.Clamp(p.Points(0x01CB, 9525), 0, 2000);
        return new LineStyle(colour.WithAlpha(p.Fixed(0x01C1, 1)), width)
        {
            Dash = p.Get(0x01CE, 0),
            Join = p.Get(0x01D6, 2),
            Cap = p.Get(0x01D7, 2),
            Start = new ArrowStyle(p.Get(0x01D0, 0), Math.Clamp(p.Get(0x01D2, 1), 0, 2), Math.Clamp(p.Get(0x01D3, 1), 0, 2)),
            End = new ArrowStyle(p.Get(0x01D1, 0), Math.Clamp(p.Get(0x01D4, 1), 0, 2), Math.Clamp(p.Get(0x01D5, 1), 0, 2)),
        };
    }

    public ShadowStyle? Shadow(ArtProperties p)
    {
        if (p.Switch(0x023F, 1) != true)
        {
            return null;
        }

        var colour = Colour(p.Get(0x0201) ?? 0x808080) ?? new Rgba(128, 128, 128);
        return new ShadowStyle(colour.WithAlpha(p.Fixed(0x0204, 1)), Offset(p.Points(0x0205, 25400)), Offset(p.Points(0x0206, 25400)));

        static double Offset(double value) => Math.Clamp(value, -1000, 1000);
    }

    public PictureContent? Picture(ArtProperties p)
    {
        if (p.Own(0x0104) is not { } number || number == 0)
        {
            return null;
        }

        if (!images.TryGetValue((int)Math.Min(number, int.MaxValue), out var image))
        {
            return null;
        }

        double Crop(int id) => Math.Clamp(p.Fixed(id, 0), -10, 10);
        double left = Crop(0x0102), top = Crop(0x0100), right = Crop(0x0103), bottom = Crop(0x0101);
        if (left + right >= 0.999 || top + bottom >= 0.999)
        {
            (left, top, right, bottom) = (0, 0, 0, 0);
        }

        if (p.Get(0x0107) is not null || p.Get(0x0108, 0x10000) != 0x10000 || p.Get(0x0109, 0) != 0 || p.Switch(0x013F, 2) == true || p.Switch(0x013F, 1) == true)
        {
            context.Warn("The recolouring of a picture is not drawn.");
        }

        return new PictureContent(image, left, top, right, bottom, 1);
    }

    /// <summary>The text of a WordArt object.</summary>
    public static WordArtContent? WordArt(ArtProperties p)
    {
        if (p.Array(0x00C0) is not { } text || QuillReader.Clean(Bytes.Utf16(text, 0, text.Length).TrimEnd('\0').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')) is not { Length: > 0 } words)
        {
            return null;
        }

        var font = p.Array(0x00C5) is { } name ? Encoding.Unicode.GetString(name).TrimEnd('\0') : "";
        return new WordArtContent(words, string.IsNullOrWhiteSpace(font) ? "Arial Black" : font, p.Switch(0x00FF, 5) == true, p.Switch(0x00FF, 4) == true, p.Switch(0x00FF, 13) == true);
    }
}
