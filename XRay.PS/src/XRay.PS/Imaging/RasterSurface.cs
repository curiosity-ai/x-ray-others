// Ported from the RasterSurface type of image/raster_renderer.py.

namespace XRay.PS.Imaging;

/// <summary>An in-memory RGBA pixel surface, top row first.</summary>
public sealed class RasterSurface
{
    /// <summary>Creates a surface over existing RGBA pixels.</summary>
    public RasterSurface(int width, int height, byte[] pixels)
    {
        if (width < 0 || height < 0 || pixels.Length != (long)width * height * 4)
            throw new ArgumentException("pixel buffer does not match the surface size");
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>RGBA bytes, four per pixel, rows top to bottom.</summary>
    public byte[] Pixels { get; }

    /// <summary>A per-pixel clip (non-zero paints), or null for no clip.</summary>
    internal byte[]? ClipMask { get; set; }

    /// <summary>Creates a surface filled with <paramref name="background"/>.</summary>
    public static RasterSurface Create(int width, int height, (byte R, byte G, byte B, byte A) background)
    {
        Internal.Guard.Charge((long)width * height * 4, "page raster");
        var pixels = new byte[checked((long)width * height * 4)];
        if (background != (0, 0, 0, 0))
        {
            uint value = (uint)(background.R | (background.G << 8) | (background.B << 16) | (background.A << 24));
            var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            span.Fill(BitConverter.IsLittleEndian ? value : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value));
        }
        return new RasterSurface(width, height, pixels);
    }

    // While something is drawn with an opacity: which pixels it has touched, and what they were.
    private double _opacity = 1.0;
    private int _group;
    private int[]? _touched;
    private uint[]? _under;

    /// <summary>Draws what <paramref name="draw"/> does as one object of this opacity, so what it
    /// paints twice counts once.</summary>
    internal void WithOpacity(double opacity, Action draw)
    {
        if (!(opacity < 1.0) || _opacity < 1.0)
        {
            draw();
            return;
        }
        if (opacity <= 0.0)
            return;
        if (_touched is null)
        {
            Internal.Guard.Charge(Pixels.LongLength * 2, "page raster");
            _touched = new int[Pixels.Length / 4];
            _under = new uint[Pixels.Length / 4];
        }
        _group++;
        _opacity = opacity;
        try
        {
            draw();
        }
        finally
        {
            _opacity = 1.0;
        }
    }

    /// <summary>Whether what is drawn now is mixed with what it covers.</summary>
    internal bool Blends => _opacity < 1.0;

    private Rgba Blend(int index, Rgba color)
    {
        int idx = index * 4;
        if (_touched![index] != _group)
        {
            _touched[index] = _group;
            _under![index] = (uint)(Pixels[idx] | Pixels[idx + 1] << 8 | Pixels[idx + 2] << 16 | Pixels[idx + 3] << 24);
        }
        uint under = _under![index];
        double over = _opacity * color.A / 255.0, below = (under >> 24) / 255.0 * (1.0 - over), alpha = over + below;
        if (alpha <= 0.0)
            return default;
        byte Mix(byte o, uint u) => (byte)Math.Round((o * over + (u & 0xFF) * below) / alpha);
        return new Rgba(Mix(color.R, under), Mix(color.G, under >> 8), Mix(color.B, under >> 16), (byte)Math.Round(alpha * 255.0));
    }

    internal void SetPixel(int x, int y, Rgba color)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height)
            return;
        int index = y * Width + x;
        if (ClipMask is not null && ClipMask[index] == 0)
            return;
        if (_opacity < 1.0)
            color = Blend(index, color);
        int idx = index * 4;
        Pixels[idx] = color.R;
        Pixels[idx + 1] = color.G;
        Pixels[idx + 2] = color.B;
        Pixels[idx + 3] = color.A;
    }

    internal Rgba GetPixel(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height)
            return default;
        int idx = (y * Width + x) * 4;
        return new Rgba(Pixels[idx], Pixels[idx + 1], Pixels[idx + 2], Pixels[idx + 3]);
    }
}

/// <summary>An 8-bit RGBA color.</summary>
internal readonly record struct Rgba(byte R, byte G, byte B, byte A)
{
    public static readonly Rgba Black = new(0, 0, 0, 255);

    public static Rgba FromInts(int r, int g, int b, int a) => new((byte)r, (byte)g, (byte)b, (byte)a);
}
