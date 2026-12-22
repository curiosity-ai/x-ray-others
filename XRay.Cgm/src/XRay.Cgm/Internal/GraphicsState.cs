using System.Text;

namespace XRay.Cgm.Internal;

/// <summary>A width or size as written, with the mode that says what the number means.</summary>
internal readonly record struct SizeValue(double Value, SizeMode Mode);

internal sealed record LineBundle(int Type, SizeValue Width, ColourSpec Colour);

internal sealed record MarkerBundle(int Type, SizeValue Size, ColourSpec Colour);

internal sealed record TextBundle(int Font, int Precision, double Spacing, double Expansion, ColourSpec Colour);

internal sealed record FillBundle(int Style, ColourSpec Colour, int Hatch, int Pattern);

internal sealed record LineTypeDefinition(SizeValue Cycle, int[] Elements);

internal sealed record HatchDefinition(bool Cross, Pt First, Pt Second, SizeMode Mode, double DutyCycle, int[] Gaps, int[] Types);

internal sealed record PatternDefinition(int Nx, int Ny, ColourSpec[] Cells);

internal sealed record GeometricPattern(int Segment, Pt Corner1, Pt Corner2);

internal sealed record Interpolation(int Style, Pt[] Geometry, SizeMode Mode, double[] Stages, ColourSpec[] Colours);

/// <summary>The attribute that a flag of ASPECT SOURCE FLAGS takes from the bundle instead of from the individual element.</summary>
internal static class Asf
{
    public const int LineType = 0;
    public const int LineWidth = 1;
    public const int LineColour = 2;
    public const int MarkerType = 3;
    public const int MarkerSize = 4;
    public const int MarkerColour = 5;
    public const int TextFont = 6;
    public const int TextPrecision = 7;
    public const int Expansion = 8;
    public const int Spacing = 9;
    public const int TextColour = 10;
    public const int InteriorStyle = 11;
    public const int FillColour = 12;
    public const int HatchIndex = 13;
    public const int PatternIndex = 14;
    public const int EdgeType = 15;
    public const int EdgeWidth = 16;
    public const int EdgeColour = 17;
    public const int Count = 18;
}

/// <summary>
/// The attribute elements in effect. Null means "not set", so that a default which depends on something else (the VDC extent, the colour
/// selection mode) is worked out when it is used. Copies share the arrays and dictionaries, which are replaced and never changed.
/// </summary>
internal sealed class GraphicsState
{
    public int LineBundle { get; set; } = 1;
    public int LineType { get; set; } = 1;
    public SizeValue? LineWidth { get; set; }
    public ColourSpec? LineColour { get; set; }
    public int LineCap { get; set; } = 1;
    public int DashCap { get; set; } = 1;
    public int LineJoin { get; set; } = 1;
    public int LineContinuation { get; set; } = 1;
    public double LineOffset { get; set; }

    public int MarkerBundle { get; set; } = 1;
    public int MarkerType { get; set; } = 3;
    public SizeValue? MarkerSize { get; set; }
    public ColourSpec? MarkerColour { get; set; }

    public int TextBundle { get; set; } = 1;
    public int Font { get; set; } = 1;
    public int TextPrecision { get; set; }
    public double Expansion { get; set; } = 1;
    public double Spacing { get; set; }
    public ColourSpec? TextColour { get; set; }
    public double? CharacterHeight { get; set; }
    public Pt Up { get; set; } = new(0, 1);
    public Pt Base { get; set; } = new(1, 0);
    public int TextPath { get; set; }
    public int Horizontal { get; set; }
    public int Vertical { get; set; }
    public double ContinuousHorizontal { get; set; }
    public double ContinuousVertical { get; set; }
    public int CharacterSet { get; set; } = 1;
    public int AlternateCharacterSet { get; set; } = 1;
    public int RestrictionType { get; set; } = 1;
    public TextScore Score { get; set; }

    public int FillBundle { get; set; } = 1;
    public int InteriorStyle { get; set; }
    public ColourSpec? FillColour { get; set; }
    public int HatchIndex { get; set; } = 1;
    public int PatternIndex { get; set; } = 1;
    public Pt? FillReference { get; set; }
    public SizeValue[]? PatternSize { get; set; }
    public Interpolation? Interpolation { get; set; }

    public int EdgeBundle { get; set; } = 1;
    public int EdgeType { get; set; } = 1;
    public SizeValue? EdgeWidth { get; set; }
    public ColourSpec? EdgeColour { get; set; }
    public bool EdgeVisible { get; set; }
    public int EdgeCap { get; set; } = 1;
    public int EdgeDashCap { get; set; } = 1;
    public int EdgeJoin { get; set; } = 1;
    public int EdgeContinuation { get; set; } = 1;
    public double EdgeOffset { get; set; }

    public bool[] Bundled { get; set; } = new bool[Asf.Count];

    public ColourSpec? AuxiliaryColour { get; set; }
    public bool Transparent { get; set; } = true;
    public (Pt A, Pt B)? ClipRectangle { get; set; }
    public bool ClipOn { get; set; } = true;
    public double MitreLimit { get; set; } = 32767;
    public ColourSpec? TransparentCell { get; set; }
    public int TextPathMode { get; set; }
    public double Opacity { get; set; } = 1;

    /// <summary>PROTECTION REGION INDICATOR by region index: 1 off, 2 clip, 3 shield.</summary>
    public Dictionary<int, int> Protection { get; set; } = [];

    public GraphicsState Clone() => (GraphicsState)MemberwiseClone();
}

/// <summary>What picture descriptors and tables define. Each picture starts from a copy of the metafile's defaults.</summary>
internal sealed class PictureTables
{
    public Dictionary<int, Rgba> Colours { get; private set; } = [];
    public Dictionary<int, PatternDefinition> Patterns { get; private set; } = [];
    public Dictionary<int, LineTypeDefinition> LineTypes { get; private set; } = [];
    public Dictionary<int, HatchDefinition> Hatches { get; private set; } = [];
    public Dictionary<int, GeometricPattern> GeometricPatterns { get; private set; } = [];
    public Dictionary<int, LineBundle> LineBundles { get; private set; } = [];
    public Dictionary<int, LineBundle> EdgeBundles { get; private set; } = [];
    public Dictionary<int, MarkerBundle> MarkerBundles { get; private set; } = [];
    public Dictionary<int, TextBundle> TextBundles { get; private set; } = [];
    public Dictionary<int, FillBundle> FillBundles { get; private set; } = [];

    public Pt? Extent1 { get; set; }
    public Pt? Extent2 { get; set; }
    public bool Metric { get; set; }
    public double MetricScale { get; set; } = 1;
    public Rgba? Background { get; set; }
    public SizeMode LineWidthMode { get; set; } = SizeMode.Scaled;
    public SizeMode MarkerSizeMode { get; set; } = SizeMode.Scaled;
    public SizeMode EdgeWidthMode { get; set; } = SizeMode.Scaled;
    public SizeMode InteriorMode { get; set; } = SizeMode.Absolute;

    public PictureTables Clone()
    {
        var copy = (PictureTables)MemberwiseClone();
        copy.Colours = new(Colours);
        copy.Patterns = new(Patterns);
        copy.LineTypes = new(LineTypes);
        copy.Hatches = new(Hatches);
        copy.GeometricPatterns = new(GeometricPatterns);
        copy.LineBundles = new(LineBundles);
        copy.EdgeBundles = new(EdgeBundles);
        copy.MarkerBundles = new(MarkerBundles);
        copy.TextBundles = new(TextBundles);
        copy.FillBundles = new(FillBundles);
        return copy;
    }
}

/// <summary>What holds for the whole metafile.</summary>
internal sealed class MetafileTables
{
    public List<FontInfo> Fonts { get; } = [];

    public List<Encoding> CharacterSets { get; } = [];

    public ColourSpace Colours { get; } = new();

    public Dictionary<int, Segment> Segments { get; } = [];
}
