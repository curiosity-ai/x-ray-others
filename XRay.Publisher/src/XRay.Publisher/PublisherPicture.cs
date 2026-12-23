using XRay.Publisher.Internal;

namespace XRay.Publisher;

/// <summary>A picture that the file holds, as it was put in: PNG, JPEG, GIF, TIFF, BMP, WMF or EMF.</summary>
public sealed class PublisherPicture
{
    private readonly ImageData _image;

    internal PublisherPicture(int number, ImageData image) => (Number, _image) = (number, image);

    /// <summary>Its number in the file, from 1.</summary>
    public int Number { get; }

    /// <summary>The bytes of the picture file.</summary>
    public ReadOnlyMemory<byte> Data => _image.Bytes;

    /// <summary>The usual ending of a file of this kind, with the dot.</summary>
    public string Extension => _image.Kind switch
    {
        ImageKind.Png => ".png",
        ImageKind.Jpeg => ".jpg",
        ImageKind.Gif => ".gif",
        ImageKind.Bmp => ".bmp",
        ImageKind.Tiff => ".tif",
        ImageKind.Emf => ".emf",
        ImageKind.Wmf => ".wmf",
        _ => ".bin",
    };

    /// <summary>The media type.</summary>
    public string ContentType => _image.Kind switch
    {
        ImageKind.Png => "image/png",
        ImageKind.Jpeg => "image/jpeg",
        ImageKind.Gif => "image/gif",
        ImageKind.Bmp => "image/bmp",
        ImageKind.Tiff => "image/tiff",
        ImageKind.Emf => "image/emf",
        ImageKind.Wmf => "image/wmf",
        _ => "application/octet-stream",
    };

    internal ImageData Image => _image;
}
