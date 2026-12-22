// From the samples of the planes to the picture: ITU-T T.832, 9.10. The color conversions are ported from
// jxrlib 1.2, image/decode/strdec.c, whose licence is next to this file; what follows them, the conversion
// to 8 bit sRGB, is this package's own.

using System.Runtime.CompilerServices;
using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

/// <summary>Receives the lines of a decoded picture as the pixel format of the file has them: a value
/// for each channel and pixel, of the channel's own type (the bits of it, for a float).</summary>
internal delegate void JpegXrLine(int y, int[][] channels);

/// <summary>Makes lines of pixels of the lines of the planes.</summary>
internal sealed class JpegXrOutput
{
    // The places of the four samples of a line in a block.
    private static readonly int[][] s_lines = [[0, 1, 5, 4], [2, 3, 7, 6], [10, 11, 15, 14], [8, 9, 13, 12]];

    private readonly JpegXrHeader _header;
    private readonly JpegXrPlane _primary;
    private readonly JpegXrPlane? _alpha;
    private readonly int[][] _channels;
    private readonly int[] _next;
    private readonly int[][] _pixels;

    /// <summary>The channels of a line, the alpha channel last.</summary>
    public int Channels { get; }

    public JpegXrOutput(JpegXrHeader header, JpegXrPlane primary, JpegXrPlane? alpha)
    {
        _header = header;
        _primary = primary;
        _alpha = alpha;
        int width = header.MacroblockColumns * 16;
        int planes = primary.Header.Channels;
        bool rgbe = header.Color == JpegXrColor.Rgbe && planes == 3;
        Channels = planes + (rgbe ? 1 : 0) + (alpha is null ? 0 : 1);
        // One more than there are planes holds the exponents of RGBE.
        _channels = [.. Enumerable.Range(0, Channels).Select(_ => new int[width])];
        _next = primary.Header.Color == JpegXrColor.Yuv420 ? new int[width] : [];
        _pixels = header.Left == 0 ? _channels : [.. Enumerable.Range(0, Channels).Select(_ => new int[header.Width])];
    }

    /// <summary>The line at <paramref name="y"/> of the picture.</summary>
    public int[][] Line(int y)
    {
        y += _header.Top;
        var plane = _primary;
        var color = plane.Header.Color;
        for (int channel = 0; channel < plane.Header.Channels; channel++)
        {
            if (channel == 0 || !plane.Header.Subsampled)
            {
                Copy(plane, channel, y, _channels[channel]);
            }
            else if (color == JpegXrColor.Yuv422)
            {
                Copy(plane, channel, y, _channels[channel]);
                Widen(_channels[channel]);
            }
            else
            {
                Copy(plane, channel, y >> 1, _channels[channel]);
                if ((y & 1) != 0 && y + 1 < _header.MacroblockRows * 16)
                {
                    Copy(plane, channel, (y >> 1) + 1, _next);
                    Average(_channels[channel], _next, _next.Length / 2);
                }
                Widen(_channels[channel]);
            }
        }
        int alphaChannel = Channels - 1;
        if (_alpha is not null)
            Copy(_alpha, 0, y, _channels[alphaChannel]);

        Convert();
        if (_alpha is not null)
            ConvertAlone(_channels[alphaChannel], _alpha.Header, true);
        if (_header.Left != 0)
        {
            for (int channel = 0; channel < Channels; channel++)
                _channels[channel].AsSpan(_header.Left, _header.Width).CopyTo(_pixels[channel]);
        }
        return _pixels;
    }

    private static void Copy(JpegXrPlane plane, int channel, int y, int[] target)
    {
        int stride = plane.Stride(channel);
        int lines = stride == 64 ? 8 : 16;
        var source = plane.Row(y / lines, channel);
        int inside = y % lines;
        int next = stride == 256 ? 64 : stride / 2;
        var order = s_lines[inside & 3];
        int o0 = order[0], o1 = order[1], o2 = order[2], o3 = order[3];
        int x = 0;
        for (int block = (inside >> 2) * 16; block < source.Length; block += next, x += 4)
        {
            var from = source.AsSpan(block, 16);
            var to = target.AsSpan(x, 4);
            to[0] = from[o0];
            to[1] = from[o1];
            to[2] = from[o2];
            to[3] = from[o3];
        }
    }

    private static void Average(int[] line, int[] other, int length)
    {
        for (int i = 0; i < length; i++)
            line[i] = (line[i] + other[i] + 1) >> 1;
    }

    /// <summary>Doubles a line of half the width; the samples in between are the mean of their neighbours.</summary>
    private static void Widen(int[] line)
    {
        int last = line.Length / 2 - 1;
        line[^1] = line[^2] = line[last];
        for (int i = last - 1; i >= 0; i--)
        {
            int value = line[i];
            line[2 * i + 1] = (value + line[2 * i + 2] + 1) >> 1;
            line[2 * i] = value;
        }
    }

    // ---- to the values of the pixel format ---------------------------------------------------

    private void Convert()
    {
        var header = _primary.Header;
        int shift = header.Scaled ? 3 : 0;
        int half = header.Scaled ? 3 : 0;
        int left = header.Shift;
        var c = _channels;
        if (header.Color == JpegXrColor.Cmyk)
        {
            // The inks are relative to black, and black alone is not inverted.
            int middle = _header.Depth switch { JpegXrDepth.U8 => 128 << shift, JpegXrDepth.U16 => 32768 >> left << shift, _ => 0 };
            int blackHalf = _header.Depth == JpegXrDepth.U16 ? header.Scaled ? 4 : 0 : half;
            for (int x = 0; x < c[0].Length; x++)
            {
                int m = middle - c[0][x], ink = c[1][x], y = -c[2][x], k = c[3][x] + blackHalf;
                k -= (m + 1) >> 1;
                m -= (ink >> 1) - k;
                ink -= ((y + 1) >> 1) - m;
                y += ink;
                (c[0][x], c[1][x], c[2][x], c[3][x]) = (ink >> shift, m >> shift, y >> shift, k >> shift);
            }
            for (int channel = 0; channel < 4; channel++)
                Finish(c[channel], left, 0);
            return;
        }
        if (header.Color is JpegXrColor.Gray or JpegXrColor.Channels || _header.Color is not (JpegXrColor.Rgb or JpegXrColor.Rgbe))
        {
            for (int channel = 0; channel < header.Channels; channel++)
                ConvertAlone(c[channel], header, false);
            return;
        }

        int bias = Bias(header, false);
        int[] red = c[0], green = c[1], blue = c[2];
        if (_header.Depth == JpegXrDepth.U8 && _header.Color == JpegXrColor.Rgb)
        {
            for (int x = 0; x < red.Length && x < green.Length && x < blue.Length; x++)
            {
                int g = red[x] + bias, r = -green[x], b = blue[x];
                g -= r >> 1;
                r -= ((b + 1) >> 1) - g;
                b += r;
                r >>= shift;
                g >>= shift;
                b >>= shift;
                if (((r | g | b) & ~0xFF) != 0)
                    (r, g, b) = (Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
                red[x] = r;
                green[x] = g;
                blue[x] = b;
            }
            return;
        }
        for (int x = 0; x < red.Length; x++)
        {
            int g = red[x] + bias, r = -green[x], b = blue[x];
            g -= r >> 1;
            r -= ((b + 1) >> 1) - g;
            b += r;
            red[x] = r >> shift;
            green[x] = g >> shift;
            blue[x] = b >> shift;
        }
        if (_header.Color == JpegXrColor.Rgbe)
        {
            for (int x = 0; x < red.Length; x++)
                (red[x], green[x], blue[x], c[3][x]) = SharedExponent(red[x], green[x], blue[x]);
            return;
        }
        // Green has a bit more than the others in a 565 pixel.
        int fewer = _header.Depth == JpegXrDepth.Rgb565 ? 1 : 0;
        Finish(red, left, header.ExponentBias, fewer);
        Finish(green, left, header.ExponentBias);
        Finish(blue, left, header.ExponentBias, fewer);
        if (_header.RedIsLow && _header.Depth is JpegXrDepth.Rgb555 or JpegXrDepth.Rgb565 or JpegXrDepth.Rgb101010)
            (c[0], c[2]) = (blue, red);
    }

    /// <summary>A channel that is stored as it is: gray, one of many, or alpha.</summary>
    private void ConvertAlone(int[] line, JpegXrPlaneHeader header, bool alpha)
    {
        int shift = header.Scaled ? 3 : 0;
        if (_header.Depth is JpegXrDepth.BlackWhite or JpegXrDepth.WhiteBlack)
        {
            int threshold = header.Scaled ? 4 : 1;
            int invert = _header.Depth == JpegXrDepth.WhiteBlack ? 1 : 0;
            for (int x = 0; x < line.Length; x++)
                line[x] = (line[x] >= threshold ? 1 : 0) ^ invert;
            return;
        }
        int bias = Bias(header, alpha);
        for (int x = 0; x < line.Length; x++)
            line[x] = (line[x] + bias) >> shift;
        Finish(line, header.Shift, header.ExponentBias);
    }

    /// <summary>What makes the samples unsigned, and rounds them.</summary>
    private int Bias(JpegXrPlaneHeader header, bool alpha)
    {
        int shift = header.Scaled ? 3 : 0;
        int half = !header.Scaled ? 0 : alpha ? 4 : 3;
        return _header.Depth switch
        {
            JpegXrDepth.U8 when _header.Color == JpegXrColor.Rgbe && !alpha => half,
            JpegXrDepth.U8 => (128 << shift) + half,
            JpegXrDepth.U16 => (32768 >> header.Shift << shift) + (header.Scaled ? 4 : 0),
            JpegXrDepth.U32 => (int.MinValue >> header.Shift << shift) + (header.Scaled ? 4 : 0),
            JpegXrDepth.Rgb555 => (16 << shift) + half,
            JpegXrDepth.Rgb565 => (32 << shift) + half,
            JpegXrDepth.Rgb101010 => (512 << shift) + half,
            _ => half,
        };
    }

    /// <summary>Brings a line into the range of its type.</summary>
    private void Finish(int[] line, int left, int exponentBias, int fewer = 0)
    {
        switch (_header.Depth)
        {
            case JpegXrDepth.U8:
                Clip(line, 0, 0, 255);
                break;
            case JpegXrDepth.U16:
                Clip(line, left, 0, 65535);
                break;
            case JpegXrDepth.S16:
                Clip(line, left, short.MinValue, short.MaxValue);
                break;
            case JpegXrDepth.F16:
                for (int x = 0; x < line.Length; x++)
                {
                    int sign = line[x] >> 31;
                    line[x] = (((line[x] & 0x7FFF) ^ sign) - sign) & 0xFFFF;
                }
                break;
            case JpegXrDepth.U32:
            case JpegXrDepth.S32:
                for (int x = 0; x < line.Length; x++)
                    line[x] <<= left;
                break;
            case JpegXrDepth.F32:
                for (int x = 0; x < line.Length; x++)
                    line[x] = ToFloat(line[x], exponentBias, left);
                break;
            case JpegXrDepth.Rgb555:
                Clip(line, 0, 0, 31);
                break;
            case JpegXrDepth.Rgb565:
                for (int x = 0; x < line.Length; x++)
                    line[x] = Math.Clamp(line[x] >> fewer, 0, 63 >> fewer);
                break;
            case JpegXrDepth.Rgb101010:
                Clip(line, 0, 0, 1023);
                break;
        }
    }

    private static void Clip(int[] line, int left, int low, int high)
    {
        for (int x = 0; x < line.Length; x++)
            line[x] = Math.Clamp(line[x] << left, low, high);
    }

    /// <summary>The bits of a float from the integer that stands for it (9.10.x, float formats).</summary>
    private static int ToFloat(int value, int exponentBias, int mantissaBits)
    {
        int sign = value >> 31;
        value = (value ^ sign) - sign;
        int one = 1 << mantissaBits;
        int exponent = (int)((uint)value >> mantissaBits);
        int mantissa = (value & (one - 1)) | one;
        if (exponent == 0)
        {
            mantissa ^= one;
            exponent = 1;
        }
        exponent += 127 - exponentBias;
        while (mantissa < one && exponent > 1 && mantissa > 0)
        {
            exponent--;
            mantissa <<= 1;
        }
        if (mantissa < one)
            exponent = 0;
        else
            mantissa ^= one;
        return (sign & int.MinValue) | (exponent << 23) | (mantissa << (23 - mantissaBits));
    }

    /// <summary>Three values of their own exponents, brought to the largest of them.</summary>
    private static (int R, int G, int B, int E) SharedExponent(int r, int g, int b)
    {
        int er = Split(ref r), eg = Split(ref g), eb = Split(ref b);
        int e = Math.Max(er, Math.Max(eg, eb));
        return (Align(r, e - er), Align(g, e - eg), Align(b, e - eb), e);

        static int Split(ref int value)
        {
            if (value <= 0)
            {
                value = 0;
                return 0;
            }
            int exponent = value >> 7;
            if (exponent > 1)
            {
                value = (value & 0x7F) | 0x80;
                return exponent & 0xFF;
            }
            value &= 0xFF;
            return 1;
        }

        static int Align(int value, int by) => by == 0 ? value : (value * 2 + 1) >> Math.Min(by + 1, 31);
    }
}
