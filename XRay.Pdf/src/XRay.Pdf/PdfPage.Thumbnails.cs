using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>Reading and writing a page's thumbnail image (<c>Thumb</c>).</summary>
public sealed partial class PdfPage
{
    /// <summary>
    /// The entries a thumbnail keeps: the significant ones of §12.3.4 (Width, Height, ColorSpace, BitsPerComponent, Decode), the
    /// Type and Subtype that name it an image XObject, and the stream entries its data needs (Table 5: Filter, DecodeParms).
    /// </summary>
    private static readonly CosName[] ThumbnailEntries =
    [
        ImageNames.Type, ImageNames.Subtype, ImageNames.Width, ImageNames.Height, ImageNames.ColorSpace, ImageNames.BitsPerComponent,
        ImageNames.Decode, ImageNames.Filter, ImageNames.DecodeParms,
    ];

    /// <summary>Gets the page's thumbnail image (<c>Thumb</c>): the page in miniature; <see langword="null"/> when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.3.4 and §7.7.3.3 (Table 31, <c>Thumb</c>). Read on every call. Only <c>Width</c>, <c>Height</c>,
    /// <c>ColorSpace</c>, <c>BitsPerComponent</c> and <c>Decode</c> of a thumbnail are significant; the other entries of the image
    /// dictionary are still readable through the view. A value that is not an image XObject (not a stream, or one whose
    /// <c>Subtype</c> is not <c>Image</c>) is ignored, and an image whose colour space is not <c>DeviceGray</c>, <c>DeviceRGB</c> or
    /// <c>Indexed</c> over one of them is still returned, each with a <c>ThumbnailInvalid</c> diagnostic.
    /// </remarks>
    public PdfImage? Thumbnail => ReadThumbnail(_document, Dictionary, Reference);

    /// <summary>Makes <paramref name="image"/> the page's thumbnail image (<c>Thumb</c>), replacing any it has.</summary>
    /// <param name="image">
    /// The thumbnail: an image XObject (not inline, not an image mask) whose colour space is <c>DeviceGray</c>, <c>DeviceRGB</c>, or
    /// <c>Indexed</c> over one of them. An image of another document is copied into this one.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="image"/> is an inline image or an image mask, or its colour space is none of those §12.3.4 allows. Thrown in
    /// lenient and strict mode alike: it is a check of the caller's argument, not a repair of the file.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.3.4 and §7.7.3.3 (Table 31, <c>Thumb</c>, PDF 1.0); §8.9.5 (Table 87). Only <c>Width</c>, <c>Height</c>,
    /// <c>ColorSpace</c>, <c>BitsPerComponent</c> and <c>Decode</c> of a thumbnail are significant and the other Table 87 entries shall
    /// be ignored, so the thumbnail is written minimal: when the image has any other entry (<c>SMask</c>, <c>Mask</c>, <c>Intent</c>,
    /// <c>Alternates</c>, <c>Interpolate</c>, <c>Metadata</c>, <c>OC</c>, ...), <c>Thumb</c> refers to a new stream holding the same
    /// data with only the entries above, its filters and its <c>Type</c> and <c>Subtype</c>, and the image itself is left as it is
    /// for the places that draw it. An image already minimal is referred to as it is.
    /// </para>
    /// <para>
    /// The page's earlier thumbnail is no longer referred to from the page; a full save leaves it out when nothing else refers to it.
    /// Editing a page's content through redaction, image or text editing removes its thumbnail, which no longer shows it, and
    /// <see cref="PdfDocument.Sanitize(PdfSanitizeOptions)"/> removes thumbnails by default. A mutation.
    /// </para>
    /// </remarks>
    public void SetThumbnail(PdfImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Stream is not { } source)
        {
            throw new ArgumentException("A thumbnail shall be an image XObject (ISO 32000-2 §12.3.4); an inline image is not one.", nameof(image));
        }

        if (image.IsImageMask || !IsThumbnailColorSpace(image.ColorSpace))
        {
            throw new ArgumentException(
                "A thumbnail's colour space shall be DeviceGray, DeviceRGB, or an Indexed colour space based on one of these (ISO 32000-2 §12.3.4).",
                nameof(image));
        }

        CosReference thumbnail;
        bool sameDocument = ReferenceEquals(image.Document, _document);
        if (sameDocument && image.Reference is { } reference && IsMinimal(source.Dictionary))
        {
            thumbnail = reference;
        }
        else if (sameDocument)
        {
            thumbnail = _document.AddObject(Minimal(source, deepCopy: true));
        }
        else
        {
            CosObject copy = new PdfObjectCopier(image.Document, _document).Copy(Minimal(source, deepCopy: false));
            thumbnail = copy as CosReference ?? _document.AddObject(copy);
        }

        Dictionary[FileAndLayerNames.Thumb] = thumbnail;
    }

    /// <summary>Removes the page's thumbnail image (<c>Thumb</c>).</summary>
    /// <returns><see langword="true"/> when the page had a <c>Thumb</c> entry; <see langword="false"/> when it had none and nothing changed.</returns>
    /// <remarks>
    /// ISO 32000-2 §12.3.4 and §7.7.3.3 (Table 31). The thumbnail's stream is left unreferenced from the page; a full save leaves it
    /// out when nothing else refers to it. A mutation when it returns <see langword="true"/>.
    /// </remarks>
    public bool RemoveThumbnail() => Dictionary.Remove(FileAndLayerNames.Thumb);

    /// <summary>Reads the <c>Thumb</c> entry of a page, a file specification or a collection folder as a thumbnail image (§12.3.4).</summary>
    /// <param name="document">The document.</param>
    /// <param name="holder">The dictionary holding the entry.</param>
    /// <param name="owner">The holder's reference, for diagnostics.</param>
    /// <returns>The image, or <see langword="null"/> when there is none or the value is not an image XObject (reported).</returns>
    internal static PdfImage? ReadThumbnail(PdfDocument document, CosDictionary holder, CosReference? owner)
    {
        holder.TryGetValue(FileAndLayerNames.Thumb, out CosObject? entry);
        if (document.Resolve(entry) is CosNull)
        {
            return null;
        }

        if (PdfImage.Create(document, entry) is not { } image)
        {
            ViewReading.Warn(document, DocumentDiagnostics.ThumbnailInvalid, "A Thumb entry shall be an image XObject (§12.3.4); it is ignored.", entry as CosReference ?? owner);
            return null;
        }

        if (image.IsImageMask || !IsThumbnailColorSpace(image.ColorSpace))
        {
            ViewReading.Warn(
                document,
                DocumentDiagnostics.ThumbnailInvalid,
                "A thumbnail's colour space shall be DeviceGray, DeviceRGB, or an Indexed colour space based on one of these (§12.3.4); the image is read as it is.",
                entry as CosReference ?? owner);
        }

        return image;
    }

    private static bool IsThumbnailColorSpace(PdfColorSpace? space) => space switch
    {
        { Family: PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb } => true,
        PdfIndexedColorSpace indexed => indexed.Base.Family is PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb,
        _ => false,
    };

    private static bool IsMinimal(CosDictionary dictionary)
    {
        foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
        {
            if (!entry.Key.Equals(ImageNames.Length) && Array.IndexOf(ThumbnailEntries, entry.Key) < 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A new stream with <paramref name="source"/>'s data and only its <see cref="ThumbnailEntries"/>; direct containers are copied
    /// when <paramref name="deepCopy"/> is set (the stream stays in the same document), shared otherwise (an object copier copies it).
    /// </summary>
    private static CosStream Minimal(CosStream source, bool deepCopy)
    {
        var dictionary = new CosDictionary();
        foreach (CosName key in ThumbnailEntries)
        {
            if (source.Dictionary.TryGetValue(key, out CosObject? value))
            {
                dictionary[key] = deepCopy ? CopyDirect(value) : value;
            }
        }

        return new CosStream(dictionary, source.EncodedData);
    }

    private static CosObject CopyDirect(CosObject value) => value switch
    {
        CosArray array => new CosArray([.. array.Select(CopyDirect)]),
        CosDictionary dictionary => CopyDirect(dictionary),
        _ => value,
    };

    private static CosDictionary CopyDirect(CosDictionary dictionary)
    {
        var copy = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
        {
            copy[entry.Key] = CopyDirect(entry.Value);
        }

        return copy;
    }
}
