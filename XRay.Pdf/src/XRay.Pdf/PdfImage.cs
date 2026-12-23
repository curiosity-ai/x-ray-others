namespace XRay.Pdf;

/// <summary>An image of a document, to be drawn on any number of its pages.</summary>
public sealed class PdfImage
{
    internal PdfImage(PdfDocumentWriter document, int number, int width, int height, int orientation)
    {
        Document     = document;
        ObjectNumber = number;
        PixelWidth   = width;
        PixelHeight  = height;
        Orientation  = orientation;
    }

    internal PdfDocumentWriter Document { get; }
    internal int ObjectNumber { get; }

    /// <summary>The width in pixels as stored, before <see cref="Orientation"/> is applied.</summary>
    public int PixelWidth { get; }

    /// <summary>The height in pixels as stored, before <see cref="Orientation"/> is applied.</summary>
    public int PixelHeight { get; }

    /// <summary>
    /// The Exif orientation of a JPEG image, 1 to 8: 1 is upright, and 5 to 8 are turned on their side.
    /// <see cref="PdfPageWriter.DrawImage"/> applies it only when asked to.
    /// </summary>
    public int Orientation { get; }
}
