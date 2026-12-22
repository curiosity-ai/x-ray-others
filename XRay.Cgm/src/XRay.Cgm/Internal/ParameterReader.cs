namespace XRay.Cgm.Internal;

/// <summary>Thrown when an element's parameters do not hold what the element needs. The interpreter turns it into a warning and skips the element.</summary>
internal sealed class ParameterException(string message) : Exception(message);

internal enum SizeMode
{
    Absolute,
    Scaled,
    Fractional,
    Millimetres,
}

/// <summary>
/// What the numbers of the metafile look like. The precision elements change it as they are read, in both encodings, and everything read
/// after them uses the new value.
/// </summary>
internal sealed class NumberFormat
{
    public int IntegerBits { get; set; } = 16;

    public int IndexBits { get; set; } = 16;

    public int NameBits { get; set; } = 16;

    public int ColourBits { get; set; } = 8;

    public int ColourIndexBits { get; set; } = 8;

    public RealFormat Real { get; set; } = RealFormat.Fixed32;

    public bool RealIsVdc { get; set; }

    public int VdcIntegerBits { get; set; } = 16;

    public RealFormat VdcReal { get; set; } = RealFormat.Fixed32;

    public bool DirectColour { get; set; }

    public int ColourComponents { get; set; } = 3;

    public NumberFormat Clone() => (NumberFormat)MemberwiseClone();

    public void CopyFrom(NumberFormat other)
    {
        IntegerBits = other.IntegerBits;
        IndexBits = other.IndexBits;
        NameBits = other.NameBits;
        ColourBits = other.ColourBits;
        ColourIndexBits = other.ColourIndexBits;
        Real = other.Real;
        RealIsVdc = other.RealIsVdc;
        VdcIntegerBits = other.VdcIntegerBits;
        VdcReal = other.VdcReal;
        DirectColour = other.DirectColour;
        ColourComponents = other.ColourComponents;
    }
}

internal enum RealFormat
{
    Float32,
    Float64,
    Fixed32,
    Fixed64,
}

/// <summary>One member of a structured data record: its data type (ISO/IEC 8632-1, annex C) and its values as text or numbers.</summary>
internal sealed record SdrMember(int Type, List<byte[]> Strings, List<double> Numbers);

/// <summary>
/// The parameters of one element, read in order. Both encodings implement it, so the interpreter does not know which one it is reading.
/// </summary>
internal abstract class ParameterReader
{
    public abstract bool HasMore { get; }

    public abstract int Integer();

    public abstract int Index();

    public abstract int Name();

    public abstract int Enum(string[] words);

    public abstract double Real();

    /// <summary>A real that the binary encoding always writes as floating point (the metric scale factor).</summary>
    public abstract double FloatingReal();

    public abstract double Vdc();

    /// <summary>A viewport coordinate: a real when the viewport is a fraction of the display, an integer otherwise.</summary>
    public abstract double ViewportCoordinate(bool isFraction);

    public abstract ColourSpec DirectColour();

    public abstract ColourSpec IndexedColour();

    public abstract byte[] String();

    /// <summary>A structured data record.</summary>
    public abstract List<SdrMember> Record();

    /// <summary>The rest of the element as raw bits.</summary>
    public abstract byte[] Bitstream();

    /// <summary>
    /// The colour list of a cell array or pattern, after its local colour precision was read with <see cref="LocalColourPrecision"/>.
    /// Missing cells repeat the last one.
    /// </summary>
    public abstract void Cells(Action<int, ColourSpec> set, int nx, int ny, int precision, bool hasRepresentationMode, CancellationToken token);

    public abstract int LocalColourPrecision();

    /// <summary>Reads REAL PRECISION and VDC REAL PRECISION, whose parameters differ between the encodings.</summary>
    public abstract void ReadRealPrecision(NumberFormat format, bool vdc);

    /// <summary>Reads one of the other precision elements.</summary>
    public abstract void ReadPrecision(NumberFormat format, int elementCode);

    /// <summary>The points of the incremental forms of the clear-text encoding are offsets from the previous point.</summary>
    public bool Incremental { get; protected set; }

    public ColourSpec Colour(NumberFormat format) => format.DirectColour ? DirectColour() : IndexedColour();

    public Pt Point() => new(Vdc(), Vdc());

    public double Size(SizeMode mode) => mode == SizeMode.Absolute ? Vdc() : Real();

    public List<Pt> Points(CancellationToken token)
    {
        var points = new List<Pt>();
        while (HasMore)
        {
            if ((points.Count & 0xFFF) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            try
            {
                points.Add(NextPoint(points));
            }
            catch (ParameterException) when (points.Count > 0)
            {
                break; // a list cut short still has its complete points
            }
        }

        return points;
    }

    public Pt NextPoint(List<Pt> previous)
    {
        var p = Point();
        return Incremental && previous.Count > 0 ? previous[^1] + p : p;
    }
}

/// <summary>A source of elements: the metafile itself, or the elements inside a METAFILE DEFAULTS REPLACEMENT.</summary>
internal abstract class ElementReader
{
    public int Code { get; protected set; }

    public ParameterReader Parameters { get; protected set; } = null!;

    /// <summary>The metafile ended inside an element.</summary>
    public bool Truncated { get; protected set; }

    /// <summary>Moves to the next element. False at the end of the data.</summary>
    public abstract bool Read();

    /// <summary>The elements of a METAFILE DEFAULTS REPLACEMENT, when the current element is one that nests them (binary only).</summary>
    public abstract ElementReader? Nested();
}
