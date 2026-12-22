// The conversion of JPEG XR pixels to 8 bit sRGB. The formats are those of ITU-T T.832, Annex A.7.18, and
// of ECMA-388, 9.1.5.4: whole numbers are sRGB, fixed point and floating point numbers are scRGB, which is
// linear and has its white at 1.0.

using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

internal sealed class JpegXrDisplay
{
    // The sRGB value of a linear one, in steps of 1/65535.
    private static readonly Lazy<byte[]> s_encode = new(() =>
    {
        var table = new byte[65536];
        for (int i = 0; i < table.Length; i++)
            table[i] = (byte)Math.Round(SrgbTransfer.Encode(i / 65535.0) * 255.0);
        return table;
    });

    private readonly JpegXrHeader _header;
    private readonly bool _linear;
    private readonly bool _premultiplied;
    private readonly int _colors;

    // What each value of a channel looks like, for the depths of up to 16 bits.
    private readonly byte[]? _table;
    private readonly byte[]? _tableGreen;

    public JpegXrDisplay(JpegXrHeader header, bool premultiplied)
    {
        _header = header;
        _premultiplied = premultiplied;
        _colors = header.Primary.Channels;
        _linear = header.Depth is JpegXrDepth.S16 or JpegXrDepth.F16 or JpegXrDepth.S32 or JpegXrDepth.F32 || header.Color == JpegXrColor.Rgbe;
        int size = header.Depth switch
        {
            JpegXrDepth.U16 or JpegXrDepth.S16 or JpegXrDepth.F16 => 65536,
            JpegXrDepth.Rgb101010 => 1024,
            JpegXrDepth.Rgb555 or JpegXrDepth.Rgb565 => 32,
            _ => 0,
        };
        // The green of 565 has six bits, and so has the only channel when the colors were left out.
        if (header.Depth == JpegXrDepth.Rgb565)
            _tableGreen = MakeTable(64, 1);
        if (size > 0)
            _table = _colors == 1 && _tableGreen is not null ? _tableGreen : MakeTable(size, 0);
    }

    private byte[] MakeTable(int size, int channel)
    {
        var table = new byte[size];
        for (int i = 0; i < size; i++)
            table[i] = ToByte(Unit(_header.Depth == JpegXrDepth.S16 ? (short)i : i, channel));
        return table;
    }

    public void WriteAlpha(int[] line, byte[] alpha, JpegXrTarget target, int y)
    {
        var (at, step) = target.Line(y);
        for (int x = 0; x < _header.Width; x++, at += step)
            alpha[at] = _header.Depth == JpegXrDepth.U8 ? (byte)line[x] : (byte)(Math.Clamp(Unit(line[x], 0), 0f, 1f) * 255f + 0.5f);
    }

    /// <summary>Writes a line, whose alpha is in place already where there is one.</summary>
    public void WriteColor(int[][] line, byte[] rgb, byte[]? alpha, JpegXrTarget target, int y)
    {
        var (at, step) = target.Line(y);
        int width = _header.Width;
        bool divide = _premultiplied && alpha is not null;
        bool plain = _header.Color is JpegXrColor.Rgb or JpegXrColor.Gray && _colors is 1 or 3;
        if (plain && !divide && _header.Depth == JpegXrDepth.U8)
        {
            int[] red = line[0], green = line[_colors / 2], blue = line[_colors - 1];
            for (int x = 0; x < width; x++, at += step)
            {
                rgb[3 * at] = (byte)red[x];
                rgb[3 * at + 1] = (byte)green[x];
                rgb[3 * at + 2] = (byte)blue[x];
            }
            return;
        }
        if (plain && !divide && _table is not null)
        {
            int[] red = line[0], green = line[_colors / 2], blue = line[_colors - 1];
            var greens = _tableGreen ?? _table;
            for (int x = 0; x < width; x++, at += step)
            {
                rgb[3 * at] = _table[red[x] & 0xFFFF];
                rgb[3 * at + 1] = greens[green[x] & 0xFFFF];
                rgb[3 * at + 2] = _table[blue[x] & 0xFFFF];
            }
            return;
        }

        for (int x = 0; x < width; x++, at += step)
        {
            var (r, g, b) = Pixel(line, x);
            if (divide)
            {
                // The channel itself where it is at hand, which has more bits than its byte.
                float a = _header.Alpha is not null ? Unit(line[^1][x], 0) : alpha![at] / 255f;
                float by = a > 0f ? 1f / a : 0f;
                (r, g, b) = (r * by, g * by, b * by);
            }
            rgb[3 * at] = ToByte(r);
            rgb[3 * at + 1] = ToByte(g);
            rgb[3 * at + 2] = ToByte(b);
        }
    }

    private (float R, float G, float B) Pixel(int[][] line, int x)
    {
        if (_header.Color == JpegXrColor.Rgbe && _colors == 3)
        {
            float scale = line[3][x] == 0 ? 0f : MathF.ScaleB(1f, line[3][x] - 136);
            return (line[0][x] * scale, line[1][x] * scale, line[2][x] * scale);
        }
        float first = Unit(line[0][x], _colors == 1 ? 1 : 0);
        if (_colors < 3)
            return (first, first, first);
        float second = Unit(line[1][x], 1), third = Unit(line[2][x], 2);
        if (_colors > 3)
        {
            // Inks. What the ones past black look like, only a profile knows, and the package reads none for
            // pictures. The formula is the one for a color of the page (XpsRenderer.ParseContextColor).
            float white = 1f - Math.Clamp(Unit(line[3][x], 3), 0f, 1f);
            return ((1f - first) * white, (1f - second) * white, (1f - third) * white);
        }
        if (_header.Color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422 or JpegXrColor.Yuv444)
        {
            float cb = second - 128f / 255f, cr = third - 128f / 255f;
            return (first + 1.402f * cr, first - 0.344136f * cb - 0.714136f * cr, first + 1.772f * cb);
        }
        return (first, second, third);
    }

    /// <summary>A value with white, or opaque, at 1.0.</summary>
    private float Unit(int value, int channel) => _header.Depth switch
    {
        JpegXrDepth.BlackWhite or JpegXrDepth.WhiteBlack => value,
        JpegXrDepth.U8 => value / 255f,
        JpegXrDepth.U16 => value / 65535f,
        JpegXrDepth.S16 => value / 8192f,
        JpegXrDepth.F16 => (float)BitConverter.UInt16BitsToHalf((ushort)value),
        JpegXrDepth.U32 => (float)((uint)value / 4294967295.0),
        JpegXrDepth.S32 => value / 16777216f,
        JpegXrDepth.F32 => BitConverter.Int32BitsToSingle(value),
        JpegXrDepth.Rgb101010 => value / 1023f,
        JpegXrDepth.Rgb565 when channel == 1 => value / 63f,
        _ => value / 31f,
    };

    private byte ToByte(float value)
    {
        // Not a number is black.
        if (!(value > 0f))
            return 0;
        if (value >= 1f)
            return 255;
        return _linear ? s_encode.Value[(int)(value * 65535f + 0.5f)] : (byte)(value * 255f + 0.5f);
    }
}
