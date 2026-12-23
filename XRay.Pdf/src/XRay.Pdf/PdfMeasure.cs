using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>The kind of coordinate system a measure dictionary describes: its <c>Subtype</c>.</summary>
/// <remarks>ISO 32000-2 §12.9.1, Table 266.</remarks>
public enum PdfMeasureCoordinateSystem
{
    /// <summary>A rectilinear coordinate system (<c>RL</c>, the default): perpendicular axes whose units increment linearly.</summary>
    Rectilinear,

    /// <summary>A geospatial coordinate system (<c>GEO</c>, PDF 2.0, §12.10): read as stored; distances and areas are not computed.</summary>
    Geospatial,

    /// <summary>Another subtype: read as stored; distances and areas are not computed.</summary>
    Other,
}

/// <summary>
/// A measure dictionary: the scale and units of a drawing in a viewport or on a line, polyline or polygon annotation, with the number
/// formats that turn a distance or an area in default user space into real-world text such as <c>12 ft 6 in</c>.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.9 (PDF 1.6), Tables 266 and 267. A live view: every property reads <see cref="Dictionary"/> when called. A
/// rectilinear dictionary without a usable <c>X</c>, <c>D</c> or <c>A</c> array is read leniently: the missing array falls back to
/// default user space units (<c>pt</c>, or <c>X</c>'s first unit), with a <c>MeasureInvalid</c> diagnostic (§12.9 says these entries
/// are required). A geospatial dictionary (§12.10) is read as stored and measures nothing.
/// </para>
/// <para>
/// Distances and areas follow §12.9.1: a change along x is scaled by <c>X</c>'s first factor, a change along y by <c>Y</c>'s (or
/// <c>X</c>'s, when there is no <c>Y</c>) and then by <c>CYX</c> into x units, and the distance or area so measured by the first
/// factor of <c>D</c> or <c>A</c>. The axes' directions (the viewport's <c>BBox</c>) and origin (<c>O</c>) do not change a distance
/// or an area.
/// </para>
/// </remarks>
public sealed class PdfMeasure
{
    private static readonly CosName TypeKey = new("Type");
    private static readonly CosName MeasureName = new("Measure");
    private static readonly CosName SubtypeKey = new("Subtype");
    private static readonly CosName RlName = new("RL");
    private static readonly CosName RKey = new("R");
    private static readonly CosName XKey = new("X");
    private static readonly CosName YKey = new("Y");
    private static readonly CosName DKey = new("D");
    private static readonly CosName AKey = new("A");
    private static readonly CosName TKey = new("T");
    private static readonly CosName SKey = new("S");
    private static readonly CosName OKey = new("O");
    private static readonly CosName CyxKey = new("CYX");

    private readonly PdfDocument? _document;
    private readonly CosReference? _owner;
    private CosReference? _reference;
    private Formats? _formats;

    private PdfMeasure(PdfDocument? document, CosDictionary dictionary, CosReference? owner)
    {
        _document = document;
        Dictionary = dictionary;
        _owner = owner;
    }

    /// <summary>Gets the measure dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 266.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the kind of coordinate system (<c>Subtype</c>; default rectilinear).</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 266.</remarks>
    public PdfMeasureCoordinateSystem CoordinateSystem => Resolve(Dictionary.GetValueOrDefault(SubtypeKey)) switch
    {
        null => PdfMeasureCoordinateSystem.Rectilinear,
        CosName { Value: "RL" } => PdfMeasureCoordinateSystem.Rectilinear,
        CosName { Value: "GEO" } => PdfMeasureCoordinateSystem.Geospatial,
        _ => PdfMeasureCoordinateSystem.Other,
    };

    /// <summary>Gets whether distances and areas can be computed: the dictionary is rectilinear.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 266.</remarks>
    public bool CanMeasure => CoordinateSystem == PdfMeasureCoordinateSystem.Rectilinear;

    /// <summary>Gets the geospatial entries of the dictionary when it is geospatial (<c>Subtype</c> <c>GEO</c>, PDF 2.0), else <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.10.2, Table 269. Exposed as stored: no position, distance or area is computed from it.</remarks>
    public PdfGeospatialMeasure? Geospatial =>
        CoordinateSystem == PdfMeasureCoordinateSystem.Geospatial ? new PdfGeospatialMeasure(_document, Dictionary, _owner) : null;

    /// <summary>Gets the scale ratio of the drawing as text (<c>R</c>), such as <c>1/4 in = 1 ft</c>, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public string? ScaleRatio => Resolve(Dictionary.GetValueOrDefault(RKey)) is CosString text ? text.DecodeText() : null;

    /// <summary>Gets the number format array for changes along x (<c>X</c>); default user space units (<c>pt</c>) when it is missing or empty.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public IReadOnlyList<PdfNumberFormat> XFormats => Read().X;

    /// <summary>Gets the number format array for changes along y (<c>Y</c>); <see cref="XFormats"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public IReadOnlyList<PdfNumberFormat> YFormats => Read().Y ?? Read().X;

    /// <summary>Gets the number format array for distances (<c>D</c>); <c>X</c>'s first unit when it is missing or empty.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public IReadOnlyList<PdfNumberFormat> DistanceFormats => Read().D;

    /// <summary>Gets the number format array for areas (<c>A</c>); the square of <c>X</c>'s first unit when it is missing or empty.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public IReadOnlyList<PdfNumberFormat> AreaFormats => Read().A;

    /// <summary>Gets the number format array for angles (<c>T</c>), or an empty list.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public IReadOnlyList<PdfNumberFormat> AngleFormats => Read().T;

    /// <summary>Gets the number format array for slopes (<c>S</c>), or an empty list.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public IReadOnlyList<PdfNumberFormat> SlopeFormats => Read().S;

    /// <summary>Gets the origin of the measuring coordinate system in default user space (<c>O</c>), or <see langword="null"/> for the viewport's lower-left corner.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267.</remarks>
    public PathPoint? Origin => Resolve(Dictionary.GetValueOrDefault(OKey)) is CosArray { Count: 2 } array
        && Resolve(array[0]) is CosNumber x && Resolve(array[1]) is CosNumber y
        ? new PathPoint(x.ToDouble(), y.ToDouble())
        : null;

    /// <summary>Gets the factor converting the largest y unit to the largest x unit (<c>CYX</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 267: meaningful only when <c>Y</c> is present; when it is absent, y is taken in x units.</remarks>
    public double? YToXFactor => Resolve(Dictionary.GetValueOrDefault(CyxKey)) is CosNumber number && double.IsFinite(number.ToDouble()) ? number.ToDouble() : null;

    /// <summary>Gets the unit of a distance: the label of <see cref="DistanceFormats"/>' first element.</summary>
    public string DistanceUnit => DistanceFormats[0].Unit;

    /// <summary>Gets the unit of an area: the label of <see cref="AreaFormats"/>' first element.</summary>
    public string AreaUnit => AreaFormats[0].Unit;

    /// <summary>
    /// Creates a rectilinear measure dictionary (<c>Subtype</c> <c>RL</c>), direct, for a viewport (<see cref="PdfPage.AddViewport"/>)
    /// or an annotation (<see cref="Annotations.PdfLineAnnotation.SetMeasure"/>); <see cref="CreateUniform"/> makes the common one.
    /// </summary>
    /// <param name="scaleRatio">The scale ratio as text (<c>R</c>), such as <c>1 in = 10 ft</c>.</param>
    /// <param name="x">The number format array along x (<c>X</c>): the first element's factor converts default user space units into its unit.</param>
    /// <param name="distance">The number format array for distances (<c>D</c>): the first element's factor converts <c>X</c>'s first unit into its unit.</param>
    /// <param name="area">The number format array for areas (<c>A</c>): the first element's factor converts <c>X</c>'s first unit, squared, into its unit.</param>
    /// <param name="y">The number format array along y (<c>Y</c>), or <see langword="null"/> when y is scaled as x is.</param>
    /// <param name="yToX">The factor from <c>Y</c>'s first unit to <c>X</c>'s (<c>CYX</c>), or <see langword="null"/>.</param>
    /// <returns>The measure dictionary's view.</returns>
    /// <exception cref="ArgumentException">An array is empty, or a factor is not a positive finite number.</exception>
    /// <remarks>ISO 32000-2 §12.9.1, Tables 266 to 268. Writing it into a document records PDF 1.7, the version that kept measure dictionaries with the dimension intents.</remarks>
    public static PdfMeasure CreateRectilinear(
        string scaleRatio,
        IReadOnlyList<PdfNumberFormat> x,
        IReadOnlyList<PdfNumberFormat> distance,
        IReadOnlyList<PdfNumberFormat> area,
        IReadOnlyList<PdfNumberFormat>? y = null,
        double? yToX = null)
    {
        ArgumentNullException.ThrowIfNull(scaleRatio);
        var dictionary = new CosDictionary
        {
            [TypeKey] = MeasureName,
            [SubtypeKey] = RlName,
            [RKey] = new CosString(TextStringEncoder.Encode(scaleRatio)),
            [XKey] = ToCos(x, nameof(x)),
        };
        if (y is not null)
        {
            dictionary[YKey] = ToCos(y, nameof(y));
        }

        dictionary[DKey] = ToCos(distance, nameof(distance));
        dictionary[AKey] = ToCos(area, nameof(area));
        if (yToX is { } factor)
        {
            if (!double.IsFinite(factor) || factor <= 0)
            {
                throw new ArgumentException("CYX shall be a positive number.", nameof(yToX));
            }

            dictionary[CyxKey] = new CosReal(factor);
        }

        return new PdfMeasure(null, dictionary, null) { _formats = new Formats(x, y, distance, area) };
    }

    /// <summary>
    /// Creates a rectilinear measure dictionary for a uniform scale: <paramref name="pointsPerUnit"/> default user space units are one
    /// <paramref name="unit"/> along both axes, distances are in that unit and areas in its square (labelled <c>sq </c> and the unit),
    /// and the scale ratio (<c>R</c>) reads such as <c>72 pt = 1 in</c>.
    /// </summary>
    /// <param name="pointsPerUnit">How many default user space units make one unit (72 for inches drawn at full size).</param>
    /// <param name="unit">The unit's label, such as <c>ft</c>.</param>
    /// <param name="precision">The number of decimal places shown, 0 to 9.</param>
    /// <returns>The measure dictionary's view.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pointsPerUnit"/> is not a positive finite number, or <paramref name="precision"/> is outside 0 to 9.</exception>
    /// <remarks>ISO 32000-2 §12.9.1, Tables 266 to 268.</remarks>
    public static PdfMeasure CreateUniform(double pointsPerUnit, string unit, int precision = 2)
    {
        ArgumentException.ThrowIfNullOrEmpty(unit);
        if (!double.IsFinite(pointsPerUnit) || pointsPerUnit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pointsPerUnit), pointsPerUnit, "The scale is a positive number.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(precision);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(precision, 9);
        int denominator = (int)Math.Pow(10, precision);
        double factor = 1 / pointsPerUnit;
        var linear = new PdfNumberFormat(unit, factor) { Denominator = denominator };
        var same = new PdfNumberFormat(unit, 1) { Denominator = denominator };
        var square = new PdfNumberFormat("sq " + unit, 1) { Denominator = denominator };
        string ratio = FormattableString.Invariant($"{pointsPerUnit:0.####} pt = 1 {unit}");
        return CreateRectilinear(ratio, [linear], [same], [square]);
    }

    /// <summary>Returns the length of the path through <paramref name="points"/> in <see cref="DistanceUnit"/>s: the sum of its segments.</summary>
    /// <param name="points">The points in default user space.</param>
    /// <returns>The distance; 0 for fewer than two points, or when <see cref="CanMeasure"/> is <see langword="false"/>.</returns>
    /// <remarks>ISO 32000-2 §12.9.1 (the distance function) and Table 267 (<c>X</c>, <c>Y</c>, <c>CYX</c>, <c>D</c>).</remarks>
    public double GetDistance(ReadOnlySpan<PathPoint> points)
    {
        if (!CanMeasure || points.Length < 2)
        {
            return 0;
        }

        (double sx, double sy) = AxisFactors();
        double sum = 0;
        for (int i = 1; i < points.Length; i++)
        {
            double dx = (points[i].X - points[i - 1].X) * sx, dy = (points[i].Y - points[i - 1].Y) * sy;
            sum += Math.Sqrt((dx * dx) + (dy * dy));
        }

        return sum * Factor(DistanceFormats);
    }

    /// <summary>Returns the area of the polygon through <paramref name="points"/> (closed back to the first) in <see cref="AreaUnit"/>s, by the shoelace formula.</summary>
    /// <param name="points">The vertices in default user space.</param>
    /// <returns>The area, never negative; 0 for fewer than three points, or when <see cref="CanMeasure"/> is <see langword="false"/>.</returns>
    /// <remarks>ISO 32000-2 §12.9.1 (the area function) and Table 267 (<c>X</c>, <c>Y</c>, <c>CYX</c>, <c>A</c>).</remarks>
    public double GetArea(ReadOnlySpan<PathPoint> points)
    {
        if (!CanMeasure || points.Length < 3)
        {
            return 0;
        }

        (double sx, double sy) = AxisFactors();
        double twice = 0;
        for (int i = 0; i < points.Length; i++)
        {
            PathPoint a = points[i], b = points[(i + 1) % points.Length];
            twice += (a.X * sx * b.Y * sy) - (b.X * sx * a.Y * sy);
        }

        return Math.Abs(twice) / 2 * Factor(AreaFormats);
    }

    /// <summary>Formats a distance in <see cref="DistanceUnit"/>s with <see cref="DistanceFormats"/> (§12.9.2, from step c).</summary>
    /// <param name="distance">The distance, as <see cref="GetDistance"/> returns it.</param>
    /// <returns>The text, such as <c>12 ft 6 in</c>.</returns>
    /// <remarks>ISO 32000-2 §12.9.2.</remarks>
    public string FormatDistance(double distance) => FormatScaled(distance, DistanceFormats);

    /// <summary>Formats an area in <see cref="AreaUnit"/>s with <see cref="AreaFormats"/> (§12.9.2, from step c).</summary>
    /// <param name="area">The area, as <see cref="GetArea"/> returns it.</param>
    /// <returns>The text, such as <c>42.5 sq ft</c>.</returns>
    /// <remarks>ISO 32000-2 §12.9.2.</remarks>
    public string FormatArea(double area) => FormatScaled(area, AreaFormats);

    /// <summary>Formats a distance like <see cref="FormatDistance"/> into a buffer, without allocating.</summary>
    /// <param name="distance">The distance in <see cref="DistanceUnit"/>s.</param>
    /// <param name="destination">Receives the text.</param>
    /// <param name="charsWritten">The number of characters written.</param>
    /// <returns>Whether the text fit.</returns>
    /// <remarks>ISO 32000-2 §12.9.2.</remarks>
    public bool TryFormatDistance(double distance, Span<char> destination, out int charsWritten) =>
        PdfNumberFormat.TryFormatScaled(distance, DistanceFormats, destination, out charsWritten);

    /// <summary>Formats an area like <see cref="FormatArea"/> into a buffer, without allocating.</summary>
    /// <param name="area">The area in <see cref="AreaUnit"/>s.</param>
    /// <param name="destination">Receives the text.</param>
    /// <param name="charsWritten">The number of characters written.</param>
    /// <returns>Whether the text fit.</returns>
    /// <remarks>ISO 32000-2 §12.9.2.</remarks>
    public bool TryFormatArea(double area, Span<char> destination, out int charsWritten) =>
        PdfNumberFormat.TryFormatScaled(area, AreaFormats, destination, out charsWritten);

    /// <summary>Reads a measure dictionary, or <see langword="null"/> when the value is absent or not a dictionary (reported).</summary>
    internal static PdfMeasure? Read(PdfDocument document, CosObject? value, CosReference? owner)
    {
        switch (document.Resolve(value))
        {
            case null or CosNull:
                return null;
            case CosDictionary dictionary:
                return new PdfMeasure(document, dictionary, value as CosReference ?? owner) { _reference = value as CosReference };
            default:
                PdfNumberFormat.Report(document, owner, "A Measure entry shall be a measure dictionary; it is ignored.");
                return null;
        }
    }

    /// <summary>
    /// The value that puts this measure in an entry of <paramref name="document"/>: its indirect reference when it is an indirect object
    /// of that document (so a viewport and the annotations measured in it share one dictionary), else a copy of the dictionary, so no
    /// two entries share a direct object; another document's indirect measure is copied across.
    /// </summary>
    internal CosObject For(PdfDocument document)
    {
        if (_document is not null && !ReferenceEquals(_document, document))
        {
            return new PdfObjectCopier(_document, document).Copy((CosObject?)_reference ?? Dictionary);
        }

        return (CosObject?)_reference ?? CopyDirect(Dictionary);
    }

    private static CosObject CopyDirect(CosObject value) => value switch
    {
        CosArray array => new CosArray([.. array.Select(CopyDirect)]),
        CosDictionary dictionary => CopyDictionary(dictionary),
        _ => value,
    };

    private static CosDictionary CopyDictionary(CosDictionary dictionary)
    {
        var copy = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
        {
            copy[entry.Key] = CopyDirect(entry.Value);
        }

        return copy;
    }

    private static string FormatScaled(double value, IReadOnlyList<PdfNumberFormat> formats)
    {
        Span<char> buffer = stackalloc char[256];
        return PdfNumberFormat.TryFormatScaled(value, formats, buffer, out int written)
            ? new string(buffer[..written])
            : PdfNumberFormat.Format(value / Factor(formats), formats);
    }

    private static double Factor(IReadOnlyList<PdfNumberFormat> formats) =>
        formats.Count > 0 && double.IsFinite(formats[0].ConversionFactor) ? formats[0].ConversionFactor : 1;

    private static CosArray ToCos(IReadOnlyList<PdfNumberFormat> formats, string name)
    {
        ArgumentNullException.ThrowIfNull(formats, name);
        if (formats.Count == 0)
        {
            throw new ArgumentException("A number format array has at least one element.", name);
        }

        var array = new CosArray();
        foreach (PdfNumberFormat format in formats)
        {
            ArgumentNullException.ThrowIfNull(format, name);
            if (!double.IsFinite(format.ConversionFactor) || format.ConversionFactor <= 0)
            {
                throw new ArgumentException("A number format's conversion factor shall be a positive number.", name);
            }

            array.Add(format.ToCos());
        }

        return array;
    }

    private (double X, double Y) AxisFactors()
    {
        Formats formats = Read();
        double x = Factor(formats.X);
        if (formats.Y is not { } y)
        {
            return (x, x);
        }

        return (x, Factor(y) * (YToXFactor ?? 1));
    }

    private CosObject? Resolve(CosObject? value) => value is null ? null : _document is null ? value : _document.Resolve(value);

    // The arrays are read once per view, with their diagnostics reported once.
    private Formats Read()
    {
        if (Volatile.Read(ref _formats) is { } cached)
        {
            return cached;
        }

        var formats = new Formats(this);
        return Interlocked.CompareExchange(ref _formats, formats, null) ?? formats;
    }

    private IReadOnlyList<PdfNumberFormat> ReadArray(CosName key) => _document is null
        ? []
        : PdfNumberFormat.ReadArray(_document, Dictionary.GetValueOrDefault(key), key, _owner);

    private sealed class Formats
    {
        private static readonly PdfNumberFormat Points = new("pt", 1);
        private static readonly PdfNumberFormat SquarePoints = new("sq pt", 1);

        public Formats(IReadOnlyList<PdfNumberFormat> x, IReadOnlyList<PdfNumberFormat>? y, IReadOnlyList<PdfNumberFormat> d, IReadOnlyList<PdfNumberFormat> a)
        {
            X = [.. x];
            Y = y is null ? null : [.. y];
            D = [.. d];
            A = [.. a];
            T = [];
            S = [];
        }

        public Formats(PdfMeasure measure)
        {
            bool rectilinear = measure.CanMeasure;
            IReadOnlyList<PdfNumberFormat> x = measure.ReadArray(XKey);
            if (x.Count == 0)
            {
                if (rectilinear)
                {
                    measure.Report("The measure dictionary has no usable X entry, which Table 267 requires; default user space units are used.");
                }

                x = [Points];
            }

            X = x;
            Y = measure.Dictionary.ContainsKey(YKey) && measure.ReadArray(YKey) is { Count: > 0 } y ? y : null;
            IReadOnlyList<PdfNumberFormat> d = measure.ReadArray(DKey);
            if (d.Count == 0)
            {
                if (rectilinear)
                {
                    measure.Report("The measure dictionary has no usable D entry, which Table 267 requires; distances are shown in X's first unit.");
                }

                d = [new PdfNumberFormat(x[0].Unit, 1)];
            }

            D = d;
            IReadOnlyList<PdfNumberFormat> a = measure.ReadArray(AKey);
            if (a.Count == 0)
            {
                if (rectilinear)
                {
                    measure.Report("The measure dictionary has no usable A entry, which Table 267 requires; areas are shown in the square of X's first unit.");
                }

                a = [ReferenceEquals(x[0], Points) ? SquarePoints : new PdfNumberFormat("sq " + x[0].Unit, 1)];
            }

            A = a;
            T = measure.ReadArray(TKey);
            S = measure.ReadArray(SKey);
            if (rectilinear && measure.Resolve(measure.Dictionary.GetValueOrDefault(RKey)) is not CosString)
            {
                measure.Report("The measure dictionary has no R entry (the scale ratio as text), which Table 267 requires.");
            }
        }

        public IReadOnlyList<PdfNumberFormat> X { get; }

        public IReadOnlyList<PdfNumberFormat>? Y { get; }

        public IReadOnlyList<PdfNumberFormat> D { get; }

        public IReadOnlyList<PdfNumberFormat> A { get; }

        public IReadOnlyList<PdfNumberFormat> T { get; }

        public IReadOnlyList<PdfNumberFormat> S { get; }
    }

    private void Report(string message)
    {
        if (_document is not null)
        {
            PdfNumberFormat.Report(_document, _owner, message);
        }
    }
}
