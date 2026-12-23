using XRay.Pdf.Annotations;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>A viewport: a rectangular region of a page with its own measurement scale (an element of the page's <c>VP</c> array).</summary>
/// <remarks>ISO 32000-2 §12.9.1 (PDF 1.6), Table 265. A live view over the viewport dictionary.</remarks>
public sealed class PdfViewport
{
    internal static readonly CosName VpKey = new("VP");
    private static readonly CosName TypeKey = new("Type");
    private static readonly CosName ViewportName = new("Viewport");
    private static readonly CosName BBoxKey = new("BBox");
    private static readonly CosName NameKey = new("Name");
    private static readonly CosName MeasureKey = new("Measure");

    private readonly PdfDocument _document;
    private readonly CosReference? _owner;

    private PdfViewport(PdfDocument document, CosDictionary dictionary, PdfRectangle box, CosReference? owner)
    {
        _document = document;
        Dictionary = dictionary;
        BoundingBox = box;
        _owner = owner;
    }

    /// <summary>Gets the viewport dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 265.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the viewport's location on the page in default user space (<c>BBox</c>, required), normalized.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 265.</remarks>
    public PdfRectangle BoundingBox { get; }

    /// <summary>Gets the viewport's title for a user interface (<c>Name</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 265.</remarks>
    public string? Name => _document.Resolve(Dictionary.GetValueOrDefault(NameKey)) is CosString text ? text.DecodeText() : null;

    /// <summary>Gets the scale and units of measurements taken in the viewport (<c>Measure</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Tables 265 and 266.</remarks>
    public PdfMeasure? Measure => PdfMeasure.Read(_document, Dictionary.GetValueOrDefault(MeasureKey), _owner);

    /// <summary>Gets the point data of the viewport (<c>PtData</c>, PDF 2.0): tables of extended data for points in it; empty when it has none.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 265, and §12.10.5, Table 272: one point data dictionary or an array of them.</remarks>
    public IReadOnlyList<PdfPointData> PointData => PdfPointData.Read(_document, Dictionary.GetValueOrDefault(PdfPointData.PtDataKey), _owner);

    /// <summary>Returns whether a point in default user space is inside the viewport (its boundary included).</summary>
    /// <param name="x">The x coordinate.</param>
    /// <param name="y">The y coordinate.</param>
    /// <returns>Whether <see cref="BoundingBox"/> contains the point.</returns>
    /// <remarks>ISO 32000-2 §12.9.1.</remarks>
    public bool Contains(double x, double y) =>
        x >= BoundingBox.Left && x <= BoundingBox.Right && y >= BoundingBox.Bottom && y <= BoundingBox.Top;

    /// <summary>Reads a page's <c>VP</c> array; an element without a usable <c>BBox</c> is skipped with a diagnostic.</summary>
    internal static IReadOnlyList<PdfViewport> Read(PdfDocument document, CosObject? value, CosReference? owner)
    {
        switch (document.Resolve(value))
        {
            case null or CosNull:
                return [];
            case CosArray array:
                var viewports = new List<PdfViewport>(array.Count);
                foreach (CosObject element in array)
                {
                    if (document.Resolve(element) is not CosDictionary dictionary)
                    {
                        PdfNumberFormat.Report(document, owner, "An element of the page's VP array is not a viewport dictionary; it is skipped.");
                        continue;
                    }

                    if (AnnotationValues.ReadRectangle(document, dictionary.GetValueOrDefault(BBoxKey)) is not { } box)
                    {
                        PdfNumberFormat.Report(document, element as CosReference ?? owner, "A viewport dictionary has no usable BBox, which Table 265 requires; it is skipped.");
                        continue;
                    }

                    viewports.Add(new PdfViewport(document, dictionary, box, element as CosReference ?? owner));
                }

                return viewports;
            default:
                PdfNumberFormat.Report(document, owner, "The page's VP entry shall be an array of viewport dictionaries; it is ignored.");
                return [];
        }
    }

    /// <summary>Creates a viewport dictionary.</summary>
    internal static CosDictionary Create(PdfDocument document, PdfRectangle box, PdfMeasure? measure, string? name)
    {
        var dictionary = new CosDictionary
        {
            [TypeKey] = ViewportName,
            [BBoxKey] = new CosArray { new CosReal(box.Left), new CosReal(box.Bottom), new CosReal(box.Right), new CosReal(box.Top) },
        };
        if (name is not null)
        {
            dictionary[NameKey] = new CosString(TextStringEncoder.Encode(name));
        }

        if (measure is not null)
        {
            dictionary[MeasureKey] = measure.For(document);
        }

        return dictionary;
    }

    internal static PdfViewport Wrap(PdfDocument document, CosDictionary dictionary, PdfRectangle box, CosReference? owner) => new(document, dictionary, box, owner);
}
