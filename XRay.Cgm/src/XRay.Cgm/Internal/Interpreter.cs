using System.Text;
using C = XRay.Cgm.Internal.ElementCode;

namespace XRay.Cgm.Internal;

/// <summary>
/// Runs the elements of a metafile: keeps the graphics state, and turns the primitives into the display lists of the pictures. Section
/// numbers in comments are those of ISO/IEC 8632-1:1999.
/// </summary>
internal sealed partial class Interpreter
{
    private const int MaxNesting = 64;

    private readonly CgmDocument _document;
    private readonly CgmLoadOptions _options;
    private readonly CancellationToken _token;
    private readonly NumberFormat _format;
    private readonly MetafileTables _metafile = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    private GraphicsState _state = new();
    private PictureTables _tables = new();
    private GraphicsState _defaultState;
    private PictureTables _defaultTables;
    private NumberFormat _defaultFormat;

    private CgmPicture? _picture;
    private GraphicsState? _bodyState;
    private bool _inBody;
    private int _itemCount;

    private readonly Stack<List<DisplayItem>> _sinks = new();
    private readonly Stack<(CgmStructure Structure, GraphicsState? Saved, bool Pushed)> _structures = new();
    private readonly Dictionary<int, GraphicsState> _contexts = [];
    private readonly Dictionary<int, PathData> _regions = [];
    private readonly Stack<Segment> _segments = new();

    // Primitives between BEGIN and END of a figure, compound line, compound text path or protection region add to one path.
    private PathData? _figure;
    private PathData? _figureEdges;
    private bool _figureContinues;
    private bool _connectingEdge;
    private PathData? _compoundLine;
    private PathData? _compoundTextPath;
    private PathData? _textPath;
    private PathData? _protection;
    private int _protectionIndex;

    private ClipState? _clip;
    private bool _clipValid;

    public Interpreter(CgmDocument document, NumberFormat format, CgmLoadOptions options, CancellationToken token)
    {
        _document = document;
        _format = format;
        _options = options;
        _token = token;
        _defaultState = _state;
        _defaultTables = _tables;
        _defaultFormat = format.Clone();
    }

    public void Run(ElementReader reader)
    {
        var count = 0;
        var ended = false;
        while (!ended && reader.Read())
        {
            if ((count++ & 0xFF) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            ended = reader.Code == C.EndMetafile;
            Execute(reader);
        }

        if (reader.Truncated || !ended)
        {
            Warn("The metafile ends before its END METAFILE element.");
        }

        EndPicture();
    }

    private void Execute(ElementReader reader)
    {
        try
        {
            if (reader.Nested() is { } nested)
            {
                while (nested.Read())
                {
                    // A defaults replacement cannot hold another one, or delimiters.
                    if (nested.Code != C.MetafileDefaultsReplacement && nested.Code >> 8 != 0)
                    {
                        Execute(nested);
                    }
                }

                return;
            }

            if (_pendingText is not null && EndsText(reader.Code))
            {
                FlushText();
            }

            Element(reader.Code, reader.Parameters, reader);
        }
        catch (ParameterException e)
        {
            Warn($"Element {Describe(reader)} was skipped: {e.Message}");
        }
        catch (OverflowException)
        {
            Warn($"Element {Describe(reader)} was skipped: its numbers are out of range.");
        }
    }

    private static string Describe(ElementReader reader) =>
        reader is ClearTextElementReader text ? text.ElementName : $"{reader.Code >> 8}/{reader.Code & 0xFF}";

    private void Warn(string message)
    {
        if (_warned.Count < _options.MaxWarnings && _warned.Add(message))
        {
            _document.AddWarning(message);
        }
    }

    private void Element(int code, ParameterReader p, ElementReader reader)
    {
        switch (code >> 8)
        {
            case 0: Delimiter(code, p); break;
            case 1: MetafileDescriptor(code, p); break;
            case 2: PictureDescriptor(code, p); break;
            case 3: Control(code, p); break;
            case 4: Primitive(code, p); break;
            case 5: Attribute(code, p); break;
            case 6: Escape(p); break;
            case 8: SegmentElement(code, p); break;
            case 9: StructureAttribute(code, p); break;
            case 16 when code == ClearTextElementReader.Unknown: Warn($"Unknown element {Describe(reader)}."); break;
        }
    }

    private void Delimiter(int code, ParameterReader p)
    {
        switch (code)
        {
            case C.BeginMetafile:
                if (p.HasMore)
                {
                    _document.Name = CharacterSets.Decode(p.String(), FixedEncoding);
                }

                break;
            case C.BeginPicture:
                BeginPicture(p.HasMore ? CharacterSets.Decode(p.String(), FixedEncoding) : "");
                break;
            case C.BeginPictureBody:
                BeginBody();
                break;
            case C.EndPicture:
                EndPicture();
                break;
            case C.BeginSegment:
                var name = p.Name();
                var segment = new Segment();
                _metafile.Segments[name] = segment;
                _segments.Push(segment);
                _sinks.Push(segment.Items);
                break;
            case C.EndSegment:
                if (_segments.TryPop(out var ended))
                {
                    while (_sinks.TryPop(out var sink) && !ReferenceEquals(sink, ended.Items))
                    {
                    }

                    if (_inBody && _sinks.Count > 0)
                    {
                        Emit(new SegmentItem(ended, Affine.Identity, applySegmentTransform: true));
                    }
                }

                break;
            case C.BeginFigure:
                _figure = new PathData();
                _figureEdges = new PathData();
                _figureContinues = false;
                _connectingEdge = false;
                break;
            case C.EndFigure:
                EndFigure();
                break;
            case C.BeginProtectionRegion:
                _protectionIndex = p.Index();
                _protection = new PathData();
                break;
            case C.EndProtectionRegion:
                if (_protection is not null)
                {
                    _regions[_protectionIndex] = _protection;
                    _protection = null;
                    _clipValid = false;
                }

                break;
            case C.BeginCompoundLine:
                _compoundLine = new PathData();
                break;
            case C.EndCompoundLine:
                if (_compoundLine is { } line)
                {
                    _compoundLine = null;
                    EmitLine(line);
                }

                break;
            case C.BeginCompoundTextPath:
                _compoundTextPath = new PathData();
                break;
            case C.EndCompoundTextPath:
                _textPath = _compoundTextPath;
                _compoundTextPath = null;
                break;
            case C.BeginTileArray:
                BeginTileArray(p);
                break;
            case C.EndTileArray:
                _tiles = null;
                break;
            case C.BeginApplicationStructure:
                BeginStructure(p);
                break;
            case C.EndApplicationStructure:
                EndStructure();
                break;
        }
    }

    private void BeginPicture(string name)
    {
        EndPicture();
        _defaultFormat = _format.Clone();
        _picture = new CgmPicture(name, _document.PictureCount) { MaxItems = _options.MaxItems };
        _document.Add(_picture);
        _state = _defaultState.Clone();
        _tables = _defaultTables.Clone();
        _regions.Clear();
        _contexts.Clear();
        _textPath = null;
        _clipValid = false;
        _sinks.Clear();
        _structures.Clear();
        _segments.Clear();
        _sinks.Push(_picture.Items);
        _itemCount = 0;
    }

    private void BeginBody()
    {
        if (_picture is null)
        {
            BeginPicture("");
        }

        _inBody = true;
        _bodyState = _state.Clone();
        ApplyDescriptors();
    }

    private void ApplyDescriptors()
    {
        var picture = _picture!;
        (picture.Extent1, picture.Extent2) = Extent;
        picture.MillimetresPerUnit = _tables.Metric && _tables.MetricScale > 0 ? _tables.MetricScale : null;
        picture.BackgroundColour = _tables.Background;
    }

    private void EndPicture()
    {
        if (_picture is null)
        {
            return;
        }

        FlushText();
        if (_compoundLine is { } line)
        {
            _compoundLine = null;
            EmitLine(line);
        }

        EndFigure();
        while (_structures.Count > 0)
        {
            EndStructure();
        }

        ApplyDescriptors();
        _picture = null;
        _inBody = false;
        _bodyState = null;
        _protection = null;
        _compoundTextPath = null;
        _tiles = null;
        _sinks.Clear();
        _segments.Clear();
        _state = _defaultState;
        _tables = _defaultTables;
        _format.CopyFrom(_defaultFormat);
    }

    private void MetafileDescriptor(int code, ParameterReader p)
    {
        switch (code)
        {
            case C.MetafileVersion: _document.Version = p.Integer(); break;
            case C.MetafileDescription: _document.Description = CharacterSets.Decode(p.String(), FixedEncoding); break;
            case C.VdcType: _format.RealIsVdc = p.Enum(EnumWords.VdcType) == 1; break;
            case C.IntegerPrecision or C.IndexPrecision or C.ColourPrecision or C.ColourIndexPrecision or C.NamePrecision:
                p.ReadPrecision(_format, code);
                break;
            case C.RealPrecision: p.ReadRealPrecision(_format, vdc: false); break;
            case C.ColourModel:
                var model = p.Index();
                if (model is < 1 or > 5)
                {
                    Warn($"Colour model {model} is not supported; its colours are read as RGB.");
                    break;
                }

                _metafile.Colours.Model = (ColourModel)model;
                _format.ColourComponents = _metafile.Colours.Components;
                break;
            case C.ColourValueExtent: ReadColourValueExtent(p); break;
            case C.FontList:
                _metafile.Fonts.Clear();
                while (p.HasMore)
                {
                    var font = FontInfo.Parse(CharacterSets.Decode(p.String(), FixedEncoding));
                    _metafile.Fonts.Add(font);
                }

                _document.SetFonts(_metafile.Fonts.Select(f => f.Name));
                break;
            case C.CharacterSetList:
                _metafile.CharacterSets.Clear();
                while (p.HasMore)
                {
                    var type = p.Enum(EnumWords.CharacterSet);
                    _metafile.CharacterSets.Add(CharacterSets.ForDesignation(type, p.String()));
                }

                break;
            case ClearTextElementReader.BeginDefaults or ClearTextElementReader.EndDefaults:
                break;
        }
    }

    private void ReadColourValueExtent(ParameterReader p)
    {
        if (_metafile.Colours.Model is ColourModel.Rgb or ColourModel.Cmyk)
        {
            var low = p.DirectColour();
            var high = p.DirectColour();
            _metafile.Colours.Minimum = [low.C0, low.C1, low.C2, low.C3];
            _metafile.Colours.Maximum = [high.C0, high.C1, high.C2, high.C3];
            return;
        }

        _metafile.Colours.ScaleOffset = [p.Real(), p.Real(), p.Real(), p.Real(), p.Real(), p.Real()];
    }

    private void PictureDescriptor(int code, ParameterReader p)
    {
        switch (code)
        {
            case C.ScalingMode:
                _tables.Metric = p.Enum(EnumWords.Scaling) == 1;
                _tables.MetricScale = p.HasMore ? Math.Abs(p.FloatingReal()) : 1;
                break;
            case C.ColourSelectionMode: _format.DirectColour = p.Enum(EnumWords.ColourSelection) == 1; break;
            case C.LineWidthMode: _tables.LineWidthMode = Mode(p); break;
            case C.MarkerSizeMode: _tables.MarkerSizeMode = Mode(p); break;
            case C.EdgeWidthMode: _tables.EdgeWidthMode = Mode(p); break;
            case C.InteriorStyleMode: _tables.InteriorMode = Mode(p); break;
            case C.VdcExtent:
                var (first, second) = (p.Point(), p.Point());
                if (first.X == second.X || first.Y == second.Y)
                {
                    throw new ParameterException("The VDC extent is empty.");
                }

                (_tables.Extent1, _tables.Extent2) = (first, second);
                _clipValid = false;
                break;
            case C.BackgroundColour:
                _tables.Background = _metafile.Colours.Convert(p.DirectColour());
                _tables.Colours[0] = _tables.Background.Value;
                break;
            case C.LineRepresentation:
                _tables.LineBundles[p.Index()] = new LineBundle(p.Index(), Size(p, _tables.LineWidthMode), p.Colour(_format));
                break;
            case C.EdgeRepresentation:
                _tables.EdgeBundles[p.Index()] = new LineBundle(p.Index(), Size(p, _tables.EdgeWidthMode), p.Colour(_format));
                break;
            case C.MarkerRepresentation:
                _tables.MarkerBundles[p.Index()] = new MarkerBundle(p.Index(), Size(p, _tables.MarkerSizeMode), p.Colour(_format));
                break;
            case C.TextRepresentation:
                _tables.TextBundles[p.Index()] = new TextBundle(p.Index(), p.Enum(EnumWords.TextPrecision), p.Real(), p.Real(), p.Colour(_format));
                break;
            case C.FillRepresentation:
                _tables.FillBundles[p.Index()] = new FillBundle(p.Enum(EnumWords.Interior), p.Colour(_format), p.Index(), p.Index());
                break;
            case C.LineAndEdgeTypeDefinition:
                var type = p.Index();
                _tables.LineTypes[type] = new LineTypeDefinition(Size(p, _tables.LineWidthMode), Integers(p, int.MaxValue));
                break;
            case C.HatchStyleDefinition:
                var hatch = p.Index();
                var cross = p.Enum(EnumWords.HatchStyle) == 1;
                var mode = _tables.InteriorMode;
                var direction1 = new Pt(p.Size(mode), p.Size(mode));
                var direction2 = new Pt(p.Size(mode), p.Size(mode));
                var cycle = p.Size(mode);
                var lines = p.Integer();
                var gaps = Integers(p, lines);
                var types = new List<int>();
                while (types.Count < lines && p.HasMore)
                {
                    types.Add(p.Index());
                }

                _tables.Hatches[hatch] = new HatchDefinition(cross, direction1, direction2, mode, cycle, gaps, [.. types]);
                break;
            case C.GeometricPatternDefinition:
                _tables.GeometricPatterns[p.Index()] = new GeometricPattern(p.Name(), p.Point(), p.Point());
                break;
        }
    }

    private static SizeMode Mode(ParameterReader p) => p.Enum(EnumWords.SizeMode) switch
    {
        0 => SizeMode.Absolute,
        2 => SizeMode.Fractional,
        3 => SizeMode.Millimetres,
        _ => SizeMode.Scaled,
    };

    private static SizeValue Size(ParameterReader p, SizeMode mode) => new(p.Size(mode), mode);

    private static int[] Integers(ParameterReader p, int count)
    {
        var list = new List<int>();
        while (list.Count < count && p.HasMore)
        {
            list.Add(Math.Abs(p.Integer()));
        }

        return [.. list];
    }

    private void Control(int code, ParameterReader p)
    {
        switch (code)
        {
            case C.VdcIntegerPrecision: p.ReadPrecision(_format, code); break;
            case C.VdcRealPrecision: p.ReadRealPrecision(_format, vdc: true); break;
            case C.AuxiliaryColour: _state.AuxiliaryColour = p.Colour(_format); break;
            case C.Transparency: _state.Transparent = p.Enum(EnumWords.OffOn) != 0; break;
            case C.ClipRectangle:
                _state.ClipRectangle = (p.Point(), p.Point());
                _clipValid = false;
                break;
            case C.ClipIndicator:
                _state.ClipOn = p.Enum(EnumWords.OffOn) != 0;
                _clipValid = false;
                break;
            case C.NewRegion:
                _figureContinues = false;
                break;
            case C.SavePrimitiveContext:
                if (_contexts.Count < 10_000)
                {
                    _contexts[p.Name()] = _state.Clone();
                }

                break;
            case C.RestorePrimitiveContext:
                if (_contexts.TryGetValue(p.Name(), out var saved))
                {
                    _state = saved.Clone();
                    _clipValid = false;
                }

                break;
            case C.ProtectionRegionIndicator:
                _state.Protection = new Dictionary<int, int>(_state.Protection) { [p.Index()] = p.Index() };
                _clipValid = false;
                break;
            case C.GeneralizedTextPathMode: _state.TextPathMode = p.Enum(EnumWords.TextPathMode); break;
            case C.MitreLimit: _state.MitreLimit = p.Real(); break;
            case C.TransparentCellColour:
                var on = p.Enum(EnumWords.OffOn) != 0;
                _state.TransparentCell = on ? p.Colour(_format) : null;
                break;
        }
    }

    private void Attribute(int code, ParameterReader p)
    {
        var s = _state;
        switch (code)
        {
            case C.LineBundleIndex: s.LineBundle = p.Index(); break;
            case C.LineType: s.LineType = p.Index(); break;
            case C.LineWidth: s.LineWidth = Size(p, _tables.LineWidthMode); break;
            case C.LineColour: s.LineColour = p.Colour(_format); break;
            case C.LineCap:
                s.LineCap = p.Index();
                s.DashCap = p.HasMore ? p.Index() : 1;
                break;
            case C.LineJoin: s.LineJoin = p.Index(); break;
            case C.LineTypeContinuation: s.LineContinuation = p.Index(); break;
            case C.LineTypeInitialOffset: s.LineOffset = p.Real(); break;

            case C.MarkerBundleIndex: s.MarkerBundle = p.Index(); break;
            case C.MarkerType: s.MarkerType = p.Index(); break;
            case C.MarkerSize: s.MarkerSize = Size(p, _tables.MarkerSizeMode); break;
            case C.MarkerColour: s.MarkerColour = p.Colour(_format); break;

            case C.TextBundleIndex: s.TextBundle = p.Index(); break;
            case C.TextFontIndex: s.Font = p.Index(); break;
            case C.TextPrecision: s.TextPrecision = p.Enum(EnumWords.TextPrecision); break;
            case C.CharacterExpansionFactor: s.Expansion = p.Real(); break;
            case C.CharacterSpacing: s.Spacing = p.Real(); break;
            case C.TextColour: s.TextColour = p.Colour(_format); break;
            case C.CharacterHeight: s.CharacterHeight = p.Vdc(); break;
            case C.CharacterOrientation:
                (s.Up, s.Base) = (p.Point(), p.Point());
                break;
            case C.TextPath: s.TextPath = p.Enum(EnumWords.TextPath); break;
            case C.TextAlignment:
                s.Horizontal = p.Enum(EnumWords.Horizontal);
                s.Vertical = p.Enum(EnumWords.Vertical);
                s.ContinuousHorizontal = p.HasMore ? p.Real() : 0;
                s.ContinuousVertical = p.HasMore ? p.Real() : 0;
                break;
            case C.CharacterSetIndex: s.CharacterSet = p.Index(); break;
            case C.AlternateCharacterSetIndex: s.AlternateCharacterSet = p.Index(); break;
            case C.RestrictedTextType: s.RestrictionType = p.Index(); break;
            case C.TextScoreType:
                while (p.HasMore)
                {
                    var score = p.Index() switch { 1 => TextScore.Under, 2 => TextScore.Over, 3 => TextScore.Through, _ => TextScore.None };
                    s.Score = p.Enum(EnumWords.OffOn) != 0 ? s.Score | score : s.Score & ~score;
                }

                break;

            case C.FillBundleIndex: s.FillBundle = p.Index(); break;
            case C.InteriorStyle: s.InteriorStyle = p.Enum(EnumWords.Interior); break;
            case C.FillColour: s.FillColour = p.Colour(_format); break;
            case C.HatchIndex: s.HatchIndex = p.Index(); break;
            case C.PatternIndex: s.PatternIndex = p.Index(); break;
            case C.FillReferencePoint: s.FillReference = p.Point(); break;
            case C.PatternSize:
                var mode = _tables.InteriorMode;
                s.PatternSize = [Size(p, mode), Size(p, mode), Size(p, mode), Size(p, mode)];
                break;
            case C.InterpolatedInterior: ReadInterpolation(p); break;

            case C.EdgeBundleIndex: s.EdgeBundle = p.Index(); break;
            case C.EdgeType: s.EdgeType = p.Index(); break;
            case C.EdgeWidth: s.EdgeWidth = Size(p, _tables.EdgeWidthMode); break;
            case C.EdgeColour: s.EdgeColour = p.Colour(_format); break;
            case C.EdgeVisibility: s.EdgeVisible = p.Enum(EnumWords.OffOn) != 0; break;
            case C.EdgeCap:
                s.EdgeCap = p.Index();
                s.EdgeDashCap = p.HasMore ? p.Index() : 1;
                break;
            case C.EdgeJoin: s.EdgeJoin = p.Index(); break;
            case C.EdgeTypeContinuation: s.EdgeContinuation = p.Index(); break;
            case C.EdgeTypeInitialOffset: s.EdgeOffset = p.Real(); break;

            case C.PatternTable: ReadPattern(p); break;
            case C.ColourTable: ReadColourTable(p); break;
            case C.AspectSourceFlags: ReadAspectSourceFlags(p); break;
        }
    }

    private void ReadPattern(ParameterReader p)
    {
        var index = p.Index();
        var (nx, ny) = (p.Integer(), p.Integer());
        CheckCells(nx, ny, bytesPerCell: 24);
        var cells = new ColourSpec[nx * ny];
        p.Cells((i, c) => cells[i] = c, nx, ny, p.LocalColourPrecision(), hasRepresentationMode: false, _token);
        _tables.Patterns[index] = new PatternDefinition(nx, ny, cells);
    }

    private void CheckCells(int nx, int ny, int bytesPerCell)
    {
        if (nx <= 0 || ny <= 0)
        {
            throw new ParameterException("It has no cells.");
        }

        if ((long)nx * ny > _options.MaxCells / bytesPerCell)
        {
            throw new ParameterException($"{nx} x {ny} cells are more than CgmLoadOptions.MaxCells allows.");
        }
    }

    private void ReadColourTable(ParameterReader p)
    {
        var index = p.IndexedColour().Index;
        while (p.HasMore && index <= 0xFFFF)
        {
            var colour = _metafile.Colours.Convert(p.DirectColour());
            // Index 0 is the background of a picture until the picture body begins; what is drawn after that does not repaint it.
            if (index == 0 && !_inBody)
            {
                _tables.Background = colour;
            }

            _tables.Colours[index++] = colour;
        }
    }

    private void ReadAspectSourceFlags(ParameterReader p)
    {
        var flags = (bool[])_state.Bundled.Clone();
        while (p.HasMore)
        {
            var type = p.Enum(EnumWords.AspectSource);
            var bundled = p.Enum(EnumWords.Bundling) == 1;

            // 18 onwards are the clear-text shorthands for groups of flags.
            var (from, to) = type switch
            {
                >= 0 and < Asf.Count => (type, type),
                18 or 511 => (0, Asf.Count - 1),
                19 or 506 => (Asf.LineType, Asf.LineColour),
                20 or 507 => (Asf.MarkerType, Asf.MarkerColour),
                21 or 508 => (Asf.TextFont, Asf.TextColour),
                22 or 509 => (Asf.InteriorStyle, Asf.PatternIndex),
                23 or 510 => (Asf.EdgeType, Asf.EdgeColour),
                _ => (0, -1),
            };
            for (var i = from; i <= to; i++)
            {
                flags[i] = bundled;
            }
        }

        _state.Bundled = flags;
    }

    private void ReadInterpolation(ParameterReader p)
    {
        var style = p.Index();
        var mode = _tables.InteriorMode;
        var geometry = new List<Pt>();
        for (var i = 0; i < (style == 1 ? 1 : 2); i++)
        {
            geometry.Add(new Pt(p.Size(mode), p.Size(mode)));
        }

        var stages = new List<double>();
        for (var n = p.Integer(); n > 0 && p.HasMore; n--)
        {
            stages.Add(p.Real());
        }

        var colours = new List<ColourSpec>();
        while (p.HasMore && colours.Count < 4096)
        {
            colours.Add(p.Colour(_format));
        }

        _state.Interpolation = new Interpolation(style, [.. geometry], mode, [.. stages], [.. colours]);
    }

    // WebCGM's alpha transparency: escape 45 with one real, 0 to 1, in a structured data record.
    private void Escape(ParameterReader p)
    {
        if (p.Integer() == 45 && p.HasMore)
        {
            foreach (var member in p.Record())
            {
                if (member.Numbers.Count > 0)
                {
                    _state.Opacity = Math.Clamp(member.Numbers[0], 0, 1);
                    return;
                }
            }
        }
    }

    private void SegmentElement(int code, ParameterReader p)
    {
        switch (code)
        {
            case C.CopySegment:
                var name = p.Name();
                var matrix = Matrix(p);
                var apply = p.HasMore && p.Enum(EnumWords.NoYes) == 1;
                if (!_metafile.Segments.TryGetValue(name, out var segment))
                {
                    Warn($"COPY SEGMENT names segment {name}, which is not defined.");
                }
                else if (_segments.Contains(segment))
                {
                    Warn($"Segment {name} copies itself.");
                }
                else
                {
                    Emit(new SegmentItem(segment, matrix, apply) { Clip = Clip });
                }

                break;
            case C.SegmentTransformation:
                if (_metafile.Segments.TryGetValue(p.Name(), out var transformed))
                {
                    transformed.Transform = Matrix(p);
                }

                break;
            case C.InheritanceFilter:
                Warn("INHERITANCE FILTER is ignored: a copied segment keeps the attributes it was defined with.");
                break;
        }
    }

    private static Affine Matrix(ParameterReader p)
    {
        var (a11, a12, a21, a22) = (p.Real(), p.Real(), p.Real(), p.Real());
        return new Affine(a11, a21, a12, a22, p.Vdc(), p.Vdc());
    }

    private void BeginStructure(ParameterReader p)
    {
        var id = CharacterSets.Decode(p.String(), FixedEncoding);
        var type = p.HasMore ? CharacterSets.Decode(p.String(), FixedEncoding) : "";
        var ownContext = p.HasMore && p.Enum(EnumWords.Inheritance) == 1;
        if (_picture is null || !_inBody)
        {
            return;
        }

        var parent = _structures.Count > 0 ? _structures.Peek().Structure : null;
        var structure = new CgmStructure(id, type, parent);
        if (parent is null)
        {
            _picture.Add(structure);
        }
        else
        {
            parent.Add(structure);
        }

        // Structures nested deeper than any viewer needs keep their description, and draw into the last group there is.
        var push = _structures.Count < MaxNesting;
        if (push)
        {
            var group = new GroupItem(structure);
            Emit(group);
            _sinks.Push(group.Items);
        }

        GraphicsState? saved = null;
        if (ownContext && _bodyState is not null)
        {
            saved = _state;
            _state = _bodyState.Clone();
            _clipValid = false;
        }

        _structures.Push((structure, saved, push));
    }

    private void EndStructure()
    {
        if (!_structures.TryPop(out var ended))
        {
            return;
        }

        if (ended.Pushed && _sinks.Count > 1)
        {
            _sinks.Pop();
        }

        if (ended.Saved is not null)
        {
            _state = ended.Saved;
            _clipValid = false;
        }
    }

    private void StructureAttribute(int code, ParameterReader p)
    {
        if (code != C.ApplicationStructureAttribute || _structures.Count == 0)
        {
            return;
        }

        var structure = _structures.Peek().Structure;
        var name = CharacterSets.Decode(p.String(), FixedEncoding);
        var record = p.Record();
        var strings = record.SelectMany(m => m.Strings).Select(s => CharacterSets.Decode(s, FixedEncoding)).ToList();
        if (string.Equals(name, "linkuri", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < strings.Count; i += 3)
            {
                structure.Add(new CgmLink(strings[i], i + 1 < strings.Count ? strings[i + 1] : "", i + 2 < strings.Count ? strings[i + 2] : ""));
            }
        }

        var value = strings.Count > 0
            ? string.Join(" ", strings.Where(s => s.Length > 0))
            : string.Join(" ", record.SelectMany(m => m.Numbers).Select(n => n.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)));
        structure.Add(name, value);
    }

    /// <summary>The character set of strings that are not graphical text: names, descriptions, attributes. The first set of the list.</summary>
    private Encoding FixedEncoding => _metafile.CharacterSets.Count > 0 ? _metafile.CharacterSets[0] : DefaultEncoding;

    private static readonly Encoding DefaultEncoding = CharacterSets.ForDesignation(1, [(byte)'A']);
}
