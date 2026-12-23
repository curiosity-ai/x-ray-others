using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// A window of converted rows over a large image: the painter of an upright image reads its rows in order, so a scan needs a few hundred
/// rows of 4-byte pixels at a time, not all of them.
/// </summary>
internal sealed class ImageBand(ImageSource source)
{
    /// <summary>The pixels a band has room for, unless one device row needs more.</summary>
    private const int BandPixels = 1 << 18;

    private DisplayImage? _image;
    private DisplayImageSamples _samples;
    private DisplayImageSamples? _soft;
    private PdfColorConverter? _converter;
    private PdfColorConverter? _baseConverter;
    private PixelModel _model;
    private uint[] _pixels = [];
    private int _end;
    private long _converted;

    /// <summary>Gets the image row the buffer starts with.</summary>
    public int First { get; private set; }

    /// <summary>Starts a paint; false when this image's bands were already converted more than twice over, and it should be converted whole.</summary>
    public bool Begin(DisplayImage image, DisplayImageSamples samples, DisplayImageSamples? soft, PdfColorConverter converter, PdfColorConverter? baseConverter, PixelModel model)
    {
        if (_image is null || samples != _samples || soft != _soft || !ReferenceEquals(converter, _converter) || model != _model || !ReferenceEquals(image, _image))
        {
            _image = image;
            _samples = samples;
            _soft = soft;
            _converter = converter;
            _model = model;
            _converted = 0;
            First = _end = 0;
        }

        _baseConverter = baseConverter;
        if (_converted > 2L * samples.Height)
        {
            Release();
            return false;
        }

        return true;
    }

    /// <summary>The buffer, holding rows <paramref name="first"/> to <paramref name="last"/> of the image from row <see cref="First"/> on.</summary>
    public uint[] Require(int first, int last)
    {
        if (first >= First && last < _end)
        {
            return _pixels;
        }

        int width = _samples.Width;
        int height = _samples.Height;
        int rows = Math.Min(height, Math.Max(last - first + 1, BandPixels / width));

        // The next rows down the image, or up it when it is drawn upside down.
        int start = first < First && last < _end ? Math.Max(0, last + 1 - rows) : Math.Min(first, height - rows);
        First = _end = 0;
        Pooled.Ensure(ref _pixels, checked(rows * width));
        source.ConvertRows(_image!, _samples, _soft, _converter!, _baseConverter, _model, _pixels, start, start + rows);
        First = start;
        _end = start + rows;
        _converted += rows;
        return _pixels;
    }

    /// <summary>Forgets the image and gives the buffer back.</summary>
    public void Release()
    {
        _image = null;
        _samples = default;
        _soft = null;
        _converter = null;
        _baseConverter = null;
        First = _end = 0;
        Pooled.Return(ref _pixels);
    }
}
