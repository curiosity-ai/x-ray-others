using StbImageSharp;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>Reads and writes PNG files. Reading goes through StbImageSharp, which shares no code with the rasterizer.</summary>
internal static class PngSnapshots
{
    /// <summary>Decodes a PNG to straight (not premultiplied) RGBA, 8 bits per channel.</summary>
    public static ImageResult Decode(Stream png) => ImageResult.FromStream(png, ColorComponents.RedGreenBlueAlpha);

    /// <summary>Encodes a bitmap as PNG in memory.</summary>
    public static MemoryStream Encode(Bitmap bitmap)
    {
        var stream = new MemoryStream();
        bitmap.SavePng(stream);
        stream.Position = 0;
        return stream;
    }
}
