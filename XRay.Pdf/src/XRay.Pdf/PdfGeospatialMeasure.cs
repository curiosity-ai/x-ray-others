using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>
/// The geospatial entries of a measure dictionary whose subtype is <c>GEO</c>: the earth-based coordinate system of a viewport, image
/// or form, and the points that register it to the object.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.10.2 (PDF 2.0), Table 269. Read from <see cref="PdfMeasure.Geospatial"/>. A live view over the measure dictionary:
/// every property reads it when called and nothing is written.
/// </para>
/// <para>
/// The registration is exposed as stored and never evaluated: X-Ray.Pdf holds no geodetic database, so it does not turn a position
/// on the page into a latitude and longitude, and <see cref="PdfMeasure.CanMeasure"/> stays <see langword="false"/>. Malformed
/// entries are reported as <c>GeospatialMeasureInvalid</c> when the property that reads them is called.
/// </para>
/// </remarks>
public sealed class PdfGeospatialMeasure
{
    private static readonly CosName BoundsKey = new("Bounds");
    private static readonly CosName GcsKey = new("GCS");
    private static readonly CosName DcsKey = new("DCS");
    private static readonly CosName PduKey = new("PDU");
    private static readonly CosName GptsKey = new("GPTS");
    private static readonly CosName LptsKey = new("LPTS");
    private static readonly CosName PcsmKey = new("PCSM");

    private static readonly double[] UnitSquare = [0, 0, 0, 1, 1, 1, 1, 0];

    private readonly PdfDocument? _document;
    private readonly CosReference? _owner;

    internal PdfGeospatialMeasure(PdfDocument? document, CosDictionary dictionary, CosReference? owner)
    {
        _document = document;
        _owner = owner;
        Dictionary = dictionary;
    }

    /// <summary>Gets the measure dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 266, and §12.10.2, Table 269.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>
    /// Gets the bounding polygon (the neatline) inside which the geospatial registration is valid (<c>Bounds</c>): numbers taken
    /// pairwise as points in the unit square of the object's bounding box. The full unit square when absent or malformed.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269: default <c>[0 0 0 1 1 1 1 0]</c>. An array that is not pairs of numbers reads as the default with a diagnostic.</remarks>
    public IReadOnlyList<double> Bounds
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, BoundsKey) is null)
            {
                return UnitSquare;
            }

            if (ViewReading.Numbers(_document, Dictionary, BoundsKey) is { Length: > 0 } bounds && bounds.Length % 2 == 0)
            {
                return bounds;
            }

            Report("A geospatial measure's Bounds shall be an array of numbers taken pairwise (Table 269); the full unit square is used.");
            return UnitSquare;
        }
    }

    /// <summary>Gets the coordinate system the points are expressed in (<c>GCS</c>, required), or <see langword="null"/> when missing or not a dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269; §12.10.3 and §12.10.4. A missing or malformed entry is reported.</remarks>
    public PdfGeospatialCoordinateSystem? CoordinateSystem
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, GcsKey) is CosDictionary system)
            {
                return new PdfGeospatialCoordinateSystem(_document, system, ViewReading.ReferenceOf(Dictionary, GcsKey) ?? _owner);
            }

            Report("A geospatial measure shall have a GCS coordinate system dictionary (Table 269); it has none.");
            return null;
        }
    }

    /// <summary>Gets the coordinate system positions are displayed in (<c>DCS</c>), or <see langword="null"/> when absent: positions are displayed in <see cref="CoordinateSystem"/>.</summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269.</remarks>
    public PdfGeospatialCoordinateSystem? DisplayCoordinateSystem =>
        ViewReading.Get(_document, Dictionary, DcsKey) is CosDictionary system
            ? new PdfGeospatialCoordinateSystem(_document, system, ViewReading.ReferenceOf(Dictionary, DcsKey) ?? _owner)
            : null;

    /// <summary>Gets the preferred unit for displaying distances (<c>PDU</c>, first name), such as <c>M</c>, <c>KM</c>, <c>FT</c>, <c>USFT</c>, <c>MI</c> or <c>NM</c>; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269.</remarks>
    public CosName? LinearDisplayUnit => DisplayUnit(0);

    /// <summary>Gets the preferred unit for displaying areas (<c>PDU</c>, second name), such as <c>SQM</c>, <c>HA</c>, <c>SQKM</c>, <c>SQFT</c>, <c>A</c> or <c>SQMI</c>; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269.</remarks>
    public CosName? AreaDisplayUnit => DisplayUnit(1);

    /// <summary>Gets the preferred unit for displaying angles (<c>PDU</c>, third name), <c>DEG</c> or <c>GRD</c>; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269.</remarks>
    public CosName? AngularDisplayUnit => DisplayUnit(2);

    /// <summary>
    /// Gets the points in geographic space (<c>GPTS</c>, required) as stored: numbers taken pairwise, degrees of latitude then
    /// longitude for a geographic coordinate system and eastings then northings for a projected one. Empty when missing or malformed.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.10.2, Table 269. In a 3D annotation's measure the numbers are triples, the third an elevation, so the count is
    /// not checked against pairs. A missing array, or one holding something other than numbers, is reported.
    /// </remarks>
    public IReadOnlyList<double> GeographicPoints
    {
        get
        {
            if (ViewReading.Numbers(_document, Dictionary, GptsKey) is { } points)
            {
                return points;
            }

            Report("A geospatial measure shall have a GPTS array of numbers (Table 269); it has no usable one.");
            return [];
        }
    }

    /// <summary>
    /// Gets the points of the object's unit square that correspond to <see cref="GeographicPoints"/> (<c>LPTS</c>) as stored: numbers
    /// taken pairwise. Empty when absent or malformed.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.10.2, Table 269: as many points as <c>GPTS</c>. An array that is not numbers, or whose length differs from
    /// that of <c>GPTS</c>, is reported; it is still returned when it holds numbers.
    /// </remarks>
    public IReadOnlyList<double> LocalPoints
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, LptsKey) is null)
            {
                return [];
            }

            if (ViewReading.Numbers(_document, Dictionary, LptsKey) is not { } points)
            {
                Report("A geospatial measure's LPTS shall be an array of numbers (Table 269); it is ignored.");
                return [];
            }

            if (ViewReading.Numbers(_document, Dictionary, GptsKey) is { } geographic && geographic.Length != points.Length)
            {
                Report("A geospatial measure's LPTS shall hold as many points as its GPTS (Table 269); both are read as stored.");
            }

            return points;
        }
    }

    /// <summary>
    /// Gets the 12-element matrix from the object's position coordinates to the projected coordinate system (<c>PCSM</c>), or
    /// <see langword="null"/> when absent or not twelve numbers.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269: when present it has priority over <c>GPTS</c>, and is ignored for a geographic coordinate system.</remarks>
    public IReadOnlyList<double>? ProjectionMatrix
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, PcsmKey) is null)
            {
                return null;
            }

            if (ViewReading.Numbers(_document, Dictionary, PcsmKey) is { Length: 12 } matrix)
            {
                return matrix;
            }

            Report("A geospatial measure's PCSM shall be an array of 12 numbers (Table 269); it is ignored.");
            return null;
        }
    }

    private CosName? DisplayUnit(int index)
    {
        switch (ViewReading.Get(_document, Dictionary, PduKey))
        {
            case null:
                return null;
            case CosArray { Count: 3 } units when EntryReader.Resolve(_document, units[index]) is CosName unit:
                return unit;
            default:
                Report("A geospatial measure's PDU shall be an array of three names: a linear, an area and an angular unit (Table 269); it is ignored.");
                return null;
        }
    }

    private void Report(string message)
    {
        if (_document is not null)
        {
            ViewReading.Warn(_document, DocumentDiagnostics.GeospatialMeasureInvalid, message, _owner);
        }
    }
}

/// <summary>A geographic or projected coordinate system dictionary, described by an EPSG reference code, a Well Known Text string, or both.</summary>
/// <remarks>
/// ISO 32000-2 §12.10.3 and §12.10.4 (PDF 2.0), Tables 270 and 271. A live view over the dictionary; the code and the text are
/// exposed, never looked up or parsed.
/// </remarks>
public sealed class PdfGeospatialCoordinateSystem
{
    private static readonly CosName EpsgKey = new("EPSG");
    private static readonly CosName WktKey = new("WKT");

    private readonly PdfDocument? _document;
    private readonly CosReference? _owner;

    internal PdfGeospatialCoordinateSystem(PdfDocument? document, CosDictionary dictionary, CosReference? owner)
    {
        _document = document;
        _owner = owner;
        Dictionary = dictionary;
    }

    /// <summary>Gets the coordinate system dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.10.3, Table 270, and §12.10.4, Table 271.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>
    /// Gets whether this is a projected coordinate system (<c>Type</c> <c>PROJCS</c>): planar eastings and northings over an
    /// embedded geographic system. <see langword="false"/> for a geographic one (<c>GEOGCS</c>): latitude and longitude.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.10.3, Table 270, and §12.10.4, Table 271. A <c>Type</c> that is neither reads as geographic with a diagnostic.</remarks>
    public bool IsProjected
    {
        get
        {
            switch (ViewReading.Get(_document, Dictionary, KnownNames.Type))
            {
                case CosName { Value: "PROJCS" }:
                    return true;
                case CosName { Value: "GEOGCS" }:
                    return false;
                default:
                    Report("A coordinate system dictionary's Type shall be GEOGCS or PROJCS (Tables 270 and 271); it is read as a geographic coordinate system.");
                    return false;
            }
        }
    }

    /// <summary>Gets the EPSG reference code of the coordinate system (<c>EPSG</c>), or <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.10.3, Table 270, and §12.10.4, Table 271. A dictionary with neither <c>EPSG</c> nor <c>WKT</c> is reported.</remarks>
    public int? Epsg
    {
        get
        {
            EntryReport? report = _document is null ? null : new EntryReport(_document, DocumentDiagnostics.GeospatialMeasureInvalid, _owner, "The coordinate system");
            int? code = ViewReading.Int32(_document, Dictionary, EpsgKey, report);
            if (code is null && ViewReading.Get(_document, Dictionary, WktKey) is not CosString)
            {
                ReportNeither();
            }

            return code;
        }
    }

    /// <summary>Gets the Well Known Text describing the coordinate system (<c>WKT</c>, an ASCII string), or <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.10.3, Table 270, and §12.10.4, Table 271; the format is that of ISO 19162. A dictionary with neither <c>EPSG</c> nor <c>WKT</c> is reported.</remarks>
    public string? WellKnownText
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, WktKey) is CosString text)
            {
                return System.Text.Encoding.Latin1.GetString(text.Bytes);
            }

            if (ViewReading.Get(_document, Dictionary, EpsgKey) is not CosInteger)
            {
                ReportNeither();
            }

            return null;
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Epsg is { } code ? $"EPSG:{code}" : WellKnownText ?? string.Empty;

    private void ReportNeither() =>
        Report("A coordinate system dictionary shall have an EPSG code or a WKT string (§12.10.3, §12.10.4); it has neither.");

    private void Report(string message)
    {
        if (_document is not null)
        {
            ViewReading.Warn(_document, DocumentDiagnostics.GeospatialMeasureInvalid, message, _owner);
        }
    }
}

/// <summary>A point data dictionary: a table of extended data (such as latitude, longitude and altitude) for points of a 2D object.</summary>
/// <remarks>
/// ISO 32000-2 §12.10.5 (PDF 2.0), Table 272. Read from the <c>PtData</c> entry of a viewport (<see cref="PdfViewport.PointData"/>),
/// an image or a form XObject. A live view over the dictionary.
/// </remarks>
public sealed class PdfPointData
{
    internal static readonly CosName PtDataKey = new("PtData");
    private static readonly CosName NamesKey = new("Names");
    private static readonly CosName XptsKey = new("XPTS");

    private readonly PdfDocument _document;
    private readonly CosReference? _owner;

    private PdfPointData(PdfDocument document, CosDictionary dictionary, CosReference? owner)
    {
        _document = document;
        _owner = owner;
        Dictionary = dictionary;
    }

    /// <summary>Gets the point data dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.10.5, Table 272.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the names of the columns (<c>Names</c>, required): <c>LAT</c>, <c>LON</c> and <c>ALT</c> are predefined. Empty when missing.</summary>
    /// <remarks>ISO 32000-2 §12.10.5, Table 272. A missing array, or one holding something other than names, is reported; elements that are not names are skipped.</remarks>
    public IReadOnlyList<CosName> Names
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, NamesKey) is not CosArray array)
            {
                Report("A point data dictionary shall have a Names array (Table 272); it has none.");
                return [];
            }

            var names = new List<CosName>(array.Count);
            foreach (CosObject element in array)
            {
                if (_document.Resolve(element) is CosName name)
                {
                    names.Add(name);
                }
                else
                {
                    Report("An element of a point data dictionary's Names array is not a name (Table 272); it is skipped.");
                }
            }

            return names;
        }
    }

    /// <summary>Gets the rows of the table (<c>XPTS</c>, required): one array of values per point, each value under the name at the same position in <see cref="Names"/>.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.10.5, Table 272: a collection of tuples in no guaranteed order. The values are resolved and otherwise as
    /// stored. A missing array is reported; a row that is not an array, or that does not have one value per name, is skipped with a
    /// diagnostic.
    /// </remarks>
    public IReadOnlyList<IReadOnlyList<CosObject>> Points
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, XptsKey) is not CosArray array)
            {
                Report("A point data dictionary shall have an XPTS array (Table 272); it has none.");
                return [];
            }

            int columns = ViewReading.Get(_document, Dictionary, NamesKey) is CosArray names ? names.Count : 0;
            var rows = new List<IReadOnlyList<CosObject>>(array.Count);
            foreach (CosObject element in array)
            {
                if (_document.Resolve(element) is not CosArray row || row.Count != columns)
                {
                    Report("Each element of a point data dictionary's XPTS array shall be an array with one value per name (Table 272); the row is skipped.");
                    continue;
                }

                var values = new CosObject[row.Count];
                for (int index = 0; index < values.Length; index++)
                {
                    values[index] = _document.Resolve(row[index]);
                }

                rows.Add(values);
            }

            return rows;
        }
    }

    /// <summary>Reads a <c>PtData</c> entry (§12.10.5): one point data dictionary or an array of them.</summary>
    internal static IReadOnlyList<PdfPointData> Read(PdfDocument document, CosObject? value, CosReference? owner)
    {
        switch (document.Resolve(value))
        {
            case null or CosNull:
                return [];
            case CosDictionary dictionary:
                return [new PdfPointData(document, dictionary, value as CosReference ?? owner)];
            case CosArray array:
                var data = new List<PdfPointData>(array.Count);
                foreach (CosObject element in array)
                {
                    if (document.Resolve(element) is CosDictionary item)
                    {
                        data.Add(new PdfPointData(document, item, element as CosReference ?? owner));
                    }
                    else
                    {
                        ViewReading.Warn(document, DocumentDiagnostics.GeospatialMeasureInvalid, "An element of a PtData array is not a point data dictionary; it is skipped.", element as CosReference ?? owner);
                    }
                }

                return data;
            default:
                ViewReading.Warn(document, DocumentDiagnostics.GeospatialMeasureInvalid, "A PtData entry shall be a point data dictionary or an array of them (§12.10.5); it is ignored.", value as CosReference ?? owner);
                return [];
        }
    }

    private void Report(string message) => ViewReading.Warn(_document, DocumentDiagnostics.GeospatialMeasureInvalid, message, _owner);
}
