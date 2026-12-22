namespace XRay.Cgm.Internal;

/// <summary>Element class and id, as (class &lt;&lt; 8) | id: the numbers of the binary encoding (ISO/IEC 8632-3, tables 3 to 12).</summary>
internal static class ElementCode
{
    public const int NoOp = 0x000;
    public const int BeginMetafile = 0x001;
    public const int EndMetafile = 0x002;
    public const int BeginPicture = 0x003;
    public const int BeginPictureBody = 0x004;
    public const int EndPicture = 0x005;
    public const int BeginSegment = 0x006;
    public const int EndSegment = 0x007;
    public const int BeginFigure = 0x008;
    public const int EndFigure = 0x009;
    public const int BeginProtectionRegion = 0x00D;
    public const int EndProtectionRegion = 0x00E;
    public const int BeginCompoundLine = 0x00F;
    public const int EndCompoundLine = 0x010;
    public const int BeginCompoundTextPath = 0x011;
    public const int EndCompoundTextPath = 0x012;
    public const int BeginTileArray = 0x013;
    public const int EndTileArray = 0x014;
    public const int BeginApplicationStructure = 0x015;
    public const int BeginApplicationStructureBody = 0x016;
    public const int EndApplicationStructure = 0x017;

    public const int MetafileVersion = 0x101;
    public const int MetafileDescription = 0x102;
    public const int VdcType = 0x103;
    public const int IntegerPrecision = 0x104;
    public const int RealPrecision = 0x105;
    public const int IndexPrecision = 0x106;
    public const int ColourPrecision = 0x107;
    public const int ColourIndexPrecision = 0x108;
    public const int MaximumColourIndex = 0x109;
    public const int ColourValueExtent = 0x10A;
    public const int MetafileElementList = 0x10B;
    public const int MetafileDefaultsReplacement = 0x10C;
    public const int FontList = 0x10D;
    public const int CharacterSetList = 0x10E;
    public const int CharacterCodingAnnouncer = 0x10F;
    public const int NamePrecision = 0x110;
    public const int MaximumVdcExtent = 0x111;
    public const int SegmentPriorityExtent = 0x112;
    public const int ColourModel = 0x113;
    public const int ColourCalibration = 0x114;
    public const int FontProperties = 0x115;
    public const int GlyphMapping = 0x116;
    public const int SymbolLibraryList = 0x117;
    public const int PictureDirectory = 0x118;

    public const int ScalingMode = 0x201;
    public const int ColourSelectionMode = 0x202;
    public const int LineWidthMode = 0x203;
    public const int MarkerSizeMode = 0x204;
    public const int EdgeWidthMode = 0x205;
    public const int VdcExtent = 0x206;
    public const int BackgroundColour = 0x207;
    public const int DeviceViewport = 0x208;
    public const int DeviceViewportMode = 0x209;
    public const int DeviceViewportMapping = 0x20A;
    public const int LineRepresentation = 0x20B;
    public const int MarkerRepresentation = 0x20C;
    public const int TextRepresentation = 0x20D;
    public const int FillRepresentation = 0x20E;
    public const int EdgeRepresentation = 0x20F;
    public const int InteriorStyleMode = 0x210;
    public const int LineAndEdgeTypeDefinition = 0x211;
    public const int HatchStyleDefinition = 0x212;
    public const int GeometricPatternDefinition = 0x213;
    public const int ApplicationStructureDirectory = 0x214;

    public const int VdcIntegerPrecision = 0x301;
    public const int VdcRealPrecision = 0x302;
    public const int AuxiliaryColour = 0x303;
    public const int Transparency = 0x304;
    public const int ClipRectangle = 0x305;
    public const int ClipIndicator = 0x306;
    public const int LineClippingMode = 0x307;
    public const int MarkerClippingMode = 0x308;
    public const int EdgeClippingMode = 0x309;
    public const int NewRegion = 0x30A;
    public const int SavePrimitiveContext = 0x30B;
    public const int RestorePrimitiveContext = 0x30C;
    public const int ProtectionRegionIndicator = 0x311;
    public const int GeneralizedTextPathMode = 0x312;
    public const int MitreLimit = 0x313;
    public const int TransparentCellColour = 0x314;

    public const int Polyline = 0x401;
    public const int DisjointPolyline = 0x402;
    public const int Polymarker = 0x403;
    public const int Text = 0x404;
    public const int RestrictedText = 0x405;
    public const int AppendText = 0x406;
    public const int Polygon = 0x407;
    public const int PolygonSet = 0x408;
    public const int CellArray = 0x409;
    public const int GeneralizedDrawingPrimitive = 0x40A;
    public const int Rectangle = 0x40B;
    public const int Circle = 0x40C;
    public const int CircularArc3Point = 0x40D;
    public const int CircularArc3PointClose = 0x40E;
    public const int CircularArcCentre = 0x40F;
    public const int CircularArcCentreClose = 0x410;
    public const int Ellipse = 0x411;
    public const int EllipticalArc = 0x412;
    public const int EllipticalArcClose = 0x413;
    public const int CircularArcCentreReversed = 0x414;
    public const int ConnectingEdge = 0x415;
    public const int HyperbolicArc = 0x416;
    public const int ParabolicArc = 0x417;
    public const int NonUniformBSpline = 0x418;
    public const int NonUniformRationalBSpline = 0x419;
    public const int Polybezier = 0x41A;
    public const int Polysymbol = 0x41B;
    public const int BitonalTile = 0x41C;
    public const int Tile = 0x41D;

    public const int LineBundleIndex = 0x501;
    public const int LineType = 0x502;
    public const int LineWidth = 0x503;
    public const int LineColour = 0x504;
    public const int MarkerBundleIndex = 0x505;
    public const int MarkerType = 0x506;
    public const int MarkerSize = 0x507;
    public const int MarkerColour = 0x508;
    public const int TextBundleIndex = 0x509;
    public const int TextFontIndex = 0x50A;
    public const int TextPrecision = 0x50B;
    public const int CharacterExpansionFactor = 0x50C;
    public const int CharacterSpacing = 0x50D;
    public const int TextColour = 0x50E;
    public const int CharacterHeight = 0x50F;
    public const int CharacterOrientation = 0x510;
    public const int TextPath = 0x511;
    public const int TextAlignment = 0x512;
    public const int CharacterSetIndex = 0x513;
    public const int AlternateCharacterSetIndex = 0x514;
    public const int FillBundleIndex = 0x515;
    public const int InteriorStyle = 0x516;
    public const int FillColour = 0x517;
    public const int HatchIndex = 0x518;
    public const int PatternIndex = 0x519;
    public const int EdgeBundleIndex = 0x51A;
    public const int EdgeType = 0x51B;
    public const int EdgeWidth = 0x51C;
    public const int EdgeColour = 0x51D;
    public const int EdgeVisibility = 0x51E;
    public const int FillReferencePoint = 0x51F;
    public const int PatternTable = 0x520;
    public const int PatternSize = 0x521;
    public const int ColourTable = 0x522;
    public const int AspectSourceFlags = 0x523;
    public const int PickIdentifier = 0x524;
    public const int LineCap = 0x525;
    public const int LineJoin = 0x526;
    public const int LineTypeContinuation = 0x527;
    public const int LineTypeInitialOffset = 0x528;
    public const int TextScoreType = 0x529;
    public const int RestrictedTextType = 0x52A;
    public const int InterpolatedInterior = 0x52B;
    public const int EdgeCap = 0x52C;
    public const int EdgeJoin = 0x52D;
    public const int EdgeTypeContinuation = 0x52E;
    public const int EdgeTypeInitialOffset = 0x52F;
    public const int SymbolLibraryIndex = 0x530;
    public const int SymbolColour = 0x531;
    public const int SymbolSize = 0x532;
    public const int SymbolOrientation = 0x533;

    public const int Escape = 0x601;
    public const int Message = 0x701;
    public const int ApplicationData = 0x702;

    public const int CopySegment = 0x801;
    public const int InheritanceFilter = 0x802;
    public const int ClipInheritance = 0x803;
    public const int SegmentTransformation = 0x804;
    public const int SegmentHighlighting = 0x805;
    public const int SegmentDisplayPriority = 0x806;
    public const int SegmentPickPriority = 0x807;

    public const int ApplicationStructureAttribute = 0x901;
}

/// <summary>The words the clear-text encoding uses for enumerated values, in the order of their binary values.</summary>
internal static class EnumWords
{
    public static readonly string[] OffOn = ["OFF", "ON"];
    public static readonly string[] NoYes = ["NO", "YES"];
    public static readonly string[] VdcType = ["INTEGER", "REAL"];
    public static readonly string[] Scaling = ["ABSTRACT", "METRIC"];
    public static readonly string[] ColourSelection = ["INDEXED", "DIRECT"];
    public static readonly string[] SizeMode = ["ABS", "SCALED", "FRACTIONAL", "MM"];
    public static readonly string[] ViewportMode = ["FRACTION", "MM", "PHYDEVCOORD"];
    public static readonly string[] Final = ["NOTFINAL", "FINAL"];
    public static readonly string[] EdgeFlag = ["INVIS", "VIS", "CLOSEINVIS", "CLOSEVIS"];
    public static readonly string[] ArcClose = ["PIE", "CHORD"];
    public static readonly string[] TextPrecision = ["STRING", "CHAR", "STROKE"];
    public static readonly string[] TextPath = ["RIGHT", "LEFT", "UP", "DOWN"];
    public static readonly string[] Horizontal = ["NORMHORIZ", "LEFT", "CTR", "RIGHT", "CONTHORIZ"];
    public static readonly string[] Vertical = ["NORMVERT", "TOP", "CAP", "HALF", "BASE", "BOTTOM", "CONTVERT"];
    public static readonly string[] Interior = ["HOLLOW", "SOLID", "PAT", "HATCH", "EMPTY", "GEOPAT", "INTERP"];
    public static readonly string[] HatchStyle = ["PARALLEL", "CROSSHATCH"];
    public static readonly string[] TextPathMode = ["OFF", "NONAXIS", "AXIS"];
    public static readonly string[] SymbolScale = ["HEIGHT", "WIDTH", "BOTH"];
    public static readonly string[] Inheritance = ["STLIST", "APS"];
    public static readonly string[] Bundling = ["INDIV", "BUNDLED"];
    public static readonly string[] CellDirection = ["0", "90", "180", "270"];
    public static readonly string[] LineDirection = ["90", "270"];
    public static readonly string[] CharacterSet = ["STD94", "STD96", "STD94MULTIBYTE", "STD96MULTIBYTE", "COMPLETECODE"];
    public static readonly string[] AspectSource =
    [
        "LINETYPE", "LINEWIDTH", "LINECOLR", "MARKERTYPE", "MARKERSIZE", "MARKERCOLR", "TEXTFONTINDEX", "TEXTPREC", "CHAREXPAN",
        "CHARSPACE", "TEXTCOLR", "INTSTYLE", "FILLCOLR", "HATCHINDEX", "PATINDEX", "EDGETYPE", "EDGEWIDTH", "EDGECOLR",
        "ALL", "ALLLINE", "ALLMARKER", "ALLTEXT", "ALLFILL", "ALLEDGE",
    ];
}
