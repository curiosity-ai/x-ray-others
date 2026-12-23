using System.Globalization;
using System.Numerics;
using System.Text;
using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// MicroStation DGN, V7 (ISFF) and V8, into a drawing: lines, text and fills by level, as <see cref="DxfReader"/> makes them. The rules for what an
/// element draws are ported from cadkit's <c>crates/cadkit-dgn/src/map/mod.rs</c>, <c>map/v7.rs</c> and <c>map/v8.rs</c> (MIT, see
/// THIRD_PARTY_NOTICES.md).
/// </summary>
internal static class DgnReader
{
    /// <summary>Groups in groups and shared cells in shared cells, together: deeper ones are not drawn (recursion must stay bounded).</summary>
    private const int MaxDepth = 64;
    private const int MaxTexts = 50_000;
    private const int MaxTriangulatedLoop = 20_000;

    /// <summary>Colour, weight and line style values that mean "as the cell".</summary>
    private const uint ByCell = 0xFFFFFFFE;
    private const uint StyleByCell = 0x7FFFFFFE;
    private const uint ByLevel = 0xFFFFFFFF;
    private const uint HiddenV8 = 0x0080;
    private const uint HoleProperty = 0x8000;

    public static bool Sniff(ReadOnlyMemory<byte> data, CancellationToken token) => DgnV7.Sniff(data.Span) || DgnV8.Sniff(data, token);

    /// <summary>The weaker test for a file whose extension says DGN already, so that a damaged one is reported as such.</summary>
    public static bool HasSignature(ReadOnlySpan<byte> head) => DgnV7.HasSignature(head) || CompoundFile.HasSignature(head) && head.Length >= 512;

    public static Model3D Read(ReadOnlyMemory<byte> data, LoadOptions options)
    {
        var model = new Model3D();
        model.Metadata.Format = ModelFormats.Dgn;
        var encoding = DgnText.ForCodePage(options.AssumedCodePage ?? 1252)
                       ?? throw new ModelFormatException($"Code page {options.AssumedCodePage} is not known.");
        var build = new Build(model, options);
        if (DgnV7.HasSignature(data.Span))
        {
            build.Read(new DgnV7(data, encoding, options.Cancellation));
        }
        else if (CompoundFile.HasSignature(data.Span))
        {
            build.Read(new DgnV8(data, encoding, options.Cancellation));
        }
        else
        {
            throw new ModelFormatException("Not a DGN file.");
        }

        return model;
    }

    /// <summary>The size of a unit in metres from its label ("m", "ft", "mm" ...), or 0.</summary>
    public static double MetersOf(string? label) => (label?.Trim().ToLowerInvariant() switch
    {
        "m" or "meter" or "meters" or "metre" or "metres" => LengthUnit.Meter,
        "mm" or "millimeter" or "millimeters" => LengthUnit.Millimeter,
        "cm" or "centimeter" or "centimeters" => LengthUnit.Centimeter,
        "dm" => LengthUnit.Decimeter,
        "km" => LengthUnit.Kilometer,
        "in" or "inch" or "inches" or "\"" => LengthUnit.Inch,
        "ft" or "foot" or "feet" or "'" => LengthUnit.Foot,
        "yd" or "yard" or "yards" => LengthUnit.Yard,
        "mi" or "mile" or "miles" => LengthUnit.Mile,
        "um" or "µm" => LengthUnit.Micrometer,
        _ => (LengthUnit?)null,
    })?.ToMeters() ?? 0;

    /// <summary>A list of elements with its groups, and the way to read them.</summary>
    private sealed class Source
    {
        public required List<DgnElement> Elements;

        /// <summary>The children of i are i + 1, End[i + 1], ... as long as they stay below End[i].</summary>
        public required int[] End;
        public DgnV7? V7;
        public DgnV8? V8;

        public DgnHeader Header(int i) => V7 is not null ? V7.Header(Elements[i].Span) : DgnV8.Header(Elements[i].Span);

        public DgnBody? Decode(int i, in DgnHeader h) => V7 is not null ? V7.Decode(Elements[i].Span, h) : V8!.Decode(Elements[i].Span, h);
    }

    private readonly record struct Affine(DgnMatrix M, V3 T)
    {
        public V3 Point(V3 p) => M.Apply(p) + T;

        /// <summary>The transform that applies <paramref name="m"/> about <paramref name="from"/>, moves to <paramref name="to"/> and goes on with this one.</summary>
        public Affine Before(DgnMatrix m, V3 from, V3 to)
        {
            V3 x = M.Apply(new V3(m.M0, m.M3, m.M6)), y = M.Apply(new V3(m.M1, m.M4, m.M7)), z = M.Apply(new V3(m.M2, m.M5, m.M8));
            var matrix = new DgnMatrix(x.X, y.X, z.X, x.Y, y.Y, z.Y, x.Z, y.Z, z.Z);
            return new Affine(matrix, Point(to) - matrix.Apply(from));
        }

        public static Affine Scale(double s, V3 origin, bool flat) => new(new DgnMatrix(s, 0, 0, 0, s, 0, 0, 0, flat ? 0 : s), new V3(-s * origin.X, -s * origin.Y, flat ? 0 : -s * origin.Z));
    }

    /// <summary>What an element inherits: the transform into the drawing, and the symbology of the cell it is in.</summary>
    private readonly record struct Context(Affine Transform, uint Level, int Rgb, int Weight, int Style, bool Hidden, int Depth, Scope? Scope);

    private readonly record struct Pen(int Layer, int Rgb, int Weight, int Style);

    private enum Kind
    {
        Lines,
        Points,
        Triangles,
    }

    private sealed class Sink
    {
        public readonly List<V3> Positions = [];
        public readonly List<uint> Indices = [];
    }

    private sealed record Fill(List<V3[]> Loops, int Layer, int Rgb);

    /// <summary>The filled areas and holes of one cell: a hole cuts the areas of its own cell.</summary>
    private sealed class Scope
    {
        public readonly List<Fill> Fills = [];
        public readonly List<V3[]> Holes = [];
    }

    private sealed record PlacedText(string Text, V3 Position, double Height, double Rotation, double Length, double Estimate, string Anchor, int Layer, int Rgb);

    private sealed class Build
    {
        private readonly Model3D _model;
        private readonly ModelMetadata _meta;
        private readonly LoadOptions _options;
        private readonly CancellationToken _token;
        private readonly Dictionary<(Pen Pen, Kind Kind), Sink> _sinks = [];
        private readonly List<Fill> _fills = [];
        private readonly List<PlacedText> _texts = [];
        private readonly Dictionary<uint, int> _layerOf = [];
        private readonly Dictionary<uint, int> _levelRgb = [];
        private readonly Dictionary<uint, DgnLevel> _lateLevels = [];
        private readonly HashSet<string> _layerNames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (Source Source, int Index)> _sharedCells = new(StringComparer.Ordinal);
        private readonly HashSet<(Source, int)> _open = [];
        private readonly SortedDictionary<int, int> _notDrawn = [];
        private readonly SortedDictionary<int, int> _damaged = [];
        private readonly SortedDictionary<int, int> _counts = [];
        private int[] _palette = [];
        private DgnV8? _v8;
        private double _definitionScale = 1;
        private bool _flat;
        private long _budget;
        private long _holeBudget = 50_000_000;
        private int _hidden, _extendedColors, _customStyles, _tooDeep, _cycles, _missingCells, _cutLoops, _knots, _textsNotDrawn;

        public Build(Model3D model, LoadOptions options)
        {
            _model = model;
            _meta = model.Metadata;
            _options = options;
            _token = options.Cancellation;
            _budget = Math.Min(options.MaxTriangles * 3, 50_000_000);
        }

        // --------------------------------------------------------------------------------------------------------
        // The two versions.

        public void Read(DgnV7 file)
        {
            _meta.FormatVersion = "V7";
            _meta.Notes.AddRange(file.Notes);
            _palette = file.Palette;
            var source = new Source { Elements = file.Elements, End = file.BuildTree(MaxDepth, _token), V7 = file };
            var scale = Units(file.UorPerMaster > 0 ? 1 / file.UorPerMaster : 1, MetersOf(file.MasterLabel), file.MasterLabel);
            if (file.UorPerMaster <= 0)
            {
                _meta.Notes.Add("The design header has no working units; the coordinates are in storage units.");
            }
            else
            {
                Property("units per master unit", file.UorPerMaster.ToString("R", CultureInfo.InvariantCulture), "model");
            }

            Property("master unit", file.MasterLabel, "model");
            Property("sub unit", file.SubLabel, "model");
            _flat = !file.Is3D;
            _definitionScale = scale;
            _meta.Sheets.Add("Default");

            // Only the levels in use are known, and they have numbers, not names.
            var used = new SortedSet<uint>();
            for (var i = 0; i < source.Elements.Count; i++)
            {
                Cancel.Every(_token, i);
                used.Add((uint)(source.Elements[i].Span[0] & 0x3F));
            }

            foreach (var level in used)
            {
                LayerOf(level);
            }

            Collect(source, file.TagSets);
            Draw(source, scale, file.Origin);
            Finish(file.Is3D);
            if (file.Deleted > 0)
            {
                Note($"{file.Deleted} deleted elements are still in the file; they are left out.");
            }
        }

        public void Read(DgnV8 file)
        {
            _v8 = file;
            _meta.FormatVersion = "V8";
            _meta.Notes.AddRange(file.Notes);
            _palette = file.Palette;
            if (file.Summary is { } summary)
            {
                _meta.Title = summary.Text(2);
                _meta.Author = summary.Text(4);
                _meta.LastModifiedBy = summary.Text(8);
                _meta.Application = summary.Text(18);
                _meta.Created = summary.Time(12);
                _meta.Modified = summary.Time(13);
            }

            foreach (var level in file.Levels)
            {
                if (level.Late)
                {
                    _lateLevels[level.Id] = level;
                }
                else
                {
                    AddLayer(level);
                }
            }

            foreach (var (number, name) in file.Fonts)
            {
                Property("font " + number.ToString(CultureInfo.InvariantCulture), name, "fonts");
            }

            foreach (var raster in file.RasterFiles)
            {
                _meta.ComponentFiles.Add(raster);
            }

            var named = new Source { Elements = file.Named, End = DgnV8.BuildTree(file.Named, MaxDepth, _token), V8 = file };
            var sources = new List<(DgnModelV8 Model, Source Source)>();
            foreach (var model in file.Models)
            {
                sources.Add((model, new Source { Elements = model.Elements, End = DgnV8.BuildTree(model.Elements, MaxDepth, _token), V8 = file }));
                _meta.Sheets.Add(model.Name);
            }

            // One model is drawn: they are separate drawings in coordinates of their own.
            var drawn = sources.FindIndex(s => s.Model.Elements.Count > 0);
            if (_options.SheetIndex is { } wanted)
            {
                drawn = wanted >= 0 && wanted < sources.Count ? wanted : throw new ModelFormatException($"The file has {sources.Count} models; there is no model {wanted}.");
            }

            Collect(named, file.TagSets, countTypes: false);
            for (var i = 0; i < sources.Count; i++)
            {
                Collect(sources[i].Source, file.TagSets, countTypes: i == drawn);
            }

            if (drawn >= 0)
            {
                var (model, source) = sources[drawn];
                Property("name", model.Name, "model");
                Property("description", model.Description, "model");
                Property("master unit", model.MasterLabel, "model");
                Property("sub unit", model.SubLabel, "model");
                if (model.HasHeader)
                {
                    Property("units per master unit", model.UorPerMaster.ToString("R", CultureInfo.InvariantCulture), "model");
                }

                var scale = Units(1 / model.UorPerMaster, model.MetersPerUnit, model.MasterLabel);

                // Shared cells belong to the file and are stored in the units of its first model.
                var first = file.Models.Find(m => m.HasHeader) ?? model;
                var ratio = first.MetersPerUnit > 0 && model.MetersPerUnit > 0 ? first.MetersPerUnit / model.MetersPerUnit : 1;
                _definitionScale = scale * (model.UorPerMaster / first.UorPerMaster) * ratio;
                _flat = !model.Is3D;
                Draw(source, scale, model.Origin);
                var others = sources.Count(s => s.Model != model && s.Model.Elements.Count > 0);
                if (others > 0)
                {
                    Note($"The file has {others + 1} models with content; '{model.Name}' is drawn. LoadOptions.SheetIndex picks another one.");
                }

                Finish(model.Is3D);
            }
            else
            {
                Finish(false);
            }
        }

        /// <summary>Records the unit and returns the scale from storage units; a unit without a name of its own becomes metres.</summary>
        private double Units(double scale, double metersPerUnit, string? label)
        {
            if (!(metersPerUnit > 0) || !double.IsFinite(metersPerUnit))
            {
                return scale;
            }

            if (UnitScaling.Named(metersPerUnit) is { } named)
            {
                _meta.Units = named;
                return scale;
            }

            _meta.Units = LengthUnit.Meter;
            Note($"The master unit{(string.IsNullOrEmpty(label) ? "" : " '" + label + "'")} is {metersPerUnit.ToString("R", CultureInfo.InvariantCulture)} metres, which is not a named unit; the coordinates are given in metres.");
            return scale * metersPerUnit;
        }

        private void Note(string text) => _meta.Notes.Add(text);

        private void Property(string name, string? value, string group)
        {
            if (!string.IsNullOrEmpty(value))
            {
                _meta.Properties.Add(new ModelProperty(name, value, group));
            }
        }

        // --------------------------------------------------------------------------------------------------------
        // Levels and symbology.

        private int AddLayer(DgnLevel level)
        {
            var index = _model.Layers.Count;
            _model.Layers.Add(new ModelLayer(level.Name) { Visible = level.Visible });
            _layerNames.Add(level.Name);
            _layerOf[level.Id] = index;
            if (level.Color is <= 255 and { } color)
            {
                _levelRgb[level.Id] = Ink(_palette[color]);
            }

            return index;
        }

        private int LayerOf(uint level)
        {
            if (_layerOf.TryGetValue(level, out var index))
            {
                return index;
            }

            if (_lateLevels.Remove(level, out var late))
            {
                return AddLayer(late);
            }

            if (_model.Layers.Count >= 100_000)
            {
                throw new ModelFormatException("The DGN file uses an implausible number of levels.");
            }

            index = _model.Layers.Count;
            _model.Layers.Add(new ModelLayer(DgnV8.Unique(null, level, _layerNames)));
            _layerOf[level] = index;
            return index;
        }

        /// <summary>White is the default colour on a dark screen; on paper it is drawn black, as the DXF reader does with colour 7.</summary>
        private static int Ink(int rgb) => (rgb >> 16) >= 240 && ((rgb >> 8) & 255) >= 240 && (rgb & 255) >= 240 ? 0 : rgb;

        private int Rgb(uint color, uint level, int byCell, bool fill = false)
        {
            if (color <= 255)
            {
                // Colour 255 is the view's background: an area filled with it hides what is behind, so it keeps its colour.
                return fill && color == 255 ? _palette[255] : Ink(_palette[color]);
            }

            if (color == ByCell)
            {
                return byCell;
            }

            if (color != ByLevel)
            {
                if (_v8 is not null && (color >> 8) - 1 is var entry && entry < _v8.ExtendedColors.Count && _v8.ExtendedColors[(int)entry] is >= 0 and var rgb)
                {
                    return fill ? rgb : Ink(rgb);
                }

                _extendedColors++;
            }

            return _levelRgb.GetValueOrDefault(level);
        }

        private Context Inherit(in DgnHeader h, in Context c)
        {
            // Level 0 of a V8 file is "by cell".
            var level = h.Level == 0 && _v8 is not null && c.Depth > 0 ? c.Level : h.Level;
            var style = h.Style == StyleByCell ? c.Style : h.Style <= 7 ? (int)h.Style : 0;
            if (h.Style is > 7 and < 0x7FFFFF00)
            {
                _customStyles++;
            }

            return c with
            {
                Level = level,
                Rgb = Rgb(h.Color, level, c.Rgb),
                Weight = h.Weight == ByCell ? c.Weight : h.Weight <= 31 ? (int)h.Weight : 0,
                Style = style,
                Hidden = c.Hidden || _v8 is not null && (h.Properties & HiddenV8) != 0,
                Depth = c.Depth + 1,
            };
        }

        // --------------------------------------------------------------------------------------------------------
        // What the file says, drawn or not.

        /// <summary>Every text and tag once, the cell names, the shared cell definitions and the number of elements of each type.</summary>
        private void Collect(Source source, Dictionary<ulong, DgnTagSet> tagSets, bool countTypes = true)
        {
            for (var i = 0; i < source.Elements.Count; i++)
            {
                Cancel.Every(_token, i);
                var h = source.Header(i);
                if (!h.HasDisplay)
                {
                    continue;
                }

                if (countTypes)
                {
                    _counts[h.Type] = _counts.GetValueOrDefault(h.Type) + 1;
                }

                switch (h.Type)
                {
                    case DgnType.Text when source.Decode(i, h) is DgnTextBody text:
                        CollectText("text", text.Text, "text");
                        break;
                    case DgnType.Tag when source.Decode(i, h) is DgnTag { Value: { } value } tag:
                    {
                        var name = tagSets.GetValueOrDefault(tag.Set)?.Names.GetValueOrDefault(tag.Index);
                        CollectText(string.IsNullOrEmpty(name) ? "tag " + tag.Index.ToString(CultureInfo.InvariantCulture) : name, value, "tag");
                        break;
                    }

                    case DgnType.Cell when source.Decode(i, h) is DgnGroup { Name: { } name }:
                        PartName(name);
                        break;
                    case DgnType.SharedCellDefinition when source.Decode(i, h) is DgnSharedCell cell:
                        _sharedCells.TryAdd(cell.Name ?? "", (source, i));
                        PartName(cell.Name);
                        break;
                }
            }
        }

        private readonly HashSet<string> _partNames = new(StringComparer.Ordinal);
        private int _collected;

        private void PartName(string? name)
        {
            if (!string.IsNullOrEmpty(name) && _partNames.Count < 20_000 && _partNames.Add(name))
            {
                _meta.PartNames.Add(name);
            }
        }

        private void CollectText(string name, string value, string group)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (++_collected <= MaxTexts)
            {
                Property(name, value, group);
            }
        }

        // --------------------------------------------------------------------------------------------------------
        // Drawing.

        private void Draw(Source source, double scale, V3 origin)
        {
            var root = new Context(Affine.Scale(scale, origin, _flat), 0, 0, 0, 0, false, 0, null);
            for (var i = 0; i < source.End.Length; i = source.End[i])
            {
                Cancel.Every(_token, i, 255);
                Visit(source, i, root);
            }
        }

        private void Charge(int vertices)
        {
            _budget -= vertices;
            if (_budget < 0)
            {
                throw new ModelFormatException("The DGN file produces more geometry than the configured limit.");
            }
        }

        private void Visit(Source source, int i, in Context parent)
        {
            Charge(1);
            Cancel.Every(_token, _budget, 255);
            var h = source.Header(i);
            if (!h.HasDisplay || h.Type == DgnType.SharedCellDefinition)
            {
                return;
            }

            var c = Inherit(h, parent);
            if (c.Hidden && !parent.Hidden)
            {
                _hidden++;
            }

            var body = source.Decode(i, h);
            switch (body)
            {
                case DgnPoints or DgnConic or DgnSpline when h.Type == DgnType.PointString:
                    foreach (var p in ((DgnPoints)body).Points)
                    {
                        Stroke(c, [p], false);
                    }

                    break;
                case DgnPoints or DgnConic or DgnSpline:
                {
                    if (body is DgnPoints { Truncated: true })
                    {
                        _damaged[h.Type] = _damaged.GetValueOrDefault(h.Type) + 1;
                    }

                    var path = Path(source, i, h, body);
                    Stroke(c, path, h.Type == DgnType.Shape);
                    if (body is DgnPoints { Arrow: true })
                    {
                        Arrow(c, path);
                    }

                    if (h.Type is DgnType.Shape or DgnType.Ellipse)
                    {
                        Area(source, i, h, c, path);
                    }

                    break;
                }

                case DgnTextBody text:
                    Text(c, text.Text, text.Rotation, text.Origin, text.Width, text.Height, text.Length, text.Justification);
                    break;
                case DgnTag { Value: { } value, Height: > 0 } tag:
                    Text(c, value, tag.Rotation, tag.Origin, tag.Width, tag.Height, 0, 2);
                    break;
                case DgnTag:
                    break;
                case DgnSharedCell cell:
                    Instance(source, i, cell, c);
                    break;
                case DgnDamaged:
                    _damaged[h.Type] = _damaged.GetValueOrDefault(h.Type) + 1;
                    goto default;
                default:
                {
                    if (source.End[i] == i + 1)
                    {
                        if (body is null)
                        {
                            _notDrawn[h.Type] = _notDrawn.GetValueOrDefault(h.Type) + 1;
                        }

                        break;
                    }

                    if (h.Type == DgnType.BSplineSurface)
                    {
                        // Its poles are drawn as curves, which shows where it is, not the surface.
                        _notDrawn[h.Type] = _notDrawn.GetValueOrDefault(h.Type) + 1;
                    }

                    var scope = h.Type == DgnType.Cell ? new Scope() : c.Scope;
                    Children(source, i, c with { Scope = scope });
                    if (h.Type == DgnType.ComplexShape)
                    {
                        Area(source, i, h, c, null);
                    }

                    if (h.Type == DgnType.Cell)
                    {
                        CutHoles(scope!);
                    }

                    break;
                }
            }
        }

        private void Children(Source source, int i, in Context c)
        {
            if (c.Depth >= MaxDepth)
            {
                _tooDeep++;
                return;
            }

            for (var child = i + 1; child < source.End[i]; child = source.End[child])
            {
                Visit(source, child, c);
            }
        }

        private void Instance(Source source, int i, DgnSharedCell cell, in Context c)
        {
            if (!_sharedCells.TryGetValue(cell.Name ?? "", out var definition))
            {
                _missingCells++;
                return;
            }

            if (!_open.Add(definition))
            {
                _cycles++;
                return;
            }

            // Definitions are stored about their own origin, in the units of the file's first model.
            var h = definition.Source.Header(definition.Index);
            var from = definition.Source.Decode(definition.Index, h) is DgnSharedCell d ? d.Origin : V3.Zero;
            var m = cell.Matrix;
            if (_instanceDepth == 0 && Math.Abs(c.Transform.M.M0) > 0)
            {
                var ratio = _definitionScale / c.Transform.M.M0;
                if (Math.Abs(ratio - 1) > 1e-12)
                {
                    m = new DgnMatrix(m.M0 * ratio, m.M1 * ratio, m.M2 * ratio, m.M3 * ratio, m.M4 * ratio, m.M5 * ratio, m.M6 * ratio, m.M7 * ratio, m.M8 * ratio);
                }
            }

            var scope = new Scope();
            _instanceDepth++;
            Children(definition.Source, definition.Index, c with { Transform = c.Transform.Before(m, from, cell.Origin), Scope = scope });
            _instanceDepth--;
            CutHoles(scope);
            _open.Remove(definition);
        }

        private int _instanceDepth;

        /// <summary>The points of a line, curve, arc or spline in storage units.</summary>
        private List<V3> Path(Source source, int i, in DgnHeader h, DgnBody body)
        {
            switch (body)
            {
                case DgnPoints p when h.Type == DgnType.Curve:
                    return DgnCurves.Interpolated(p.Points, _token);
                case DgnPoints p when h.Type == DgnType.Poles:
                    // Poles without a curve header: the rows of a surface.
                    return DgnCurves.Spline(new DgnSpline(Math.Clamp(p.Points.Length, 2, 4), false, false, 0), [.. p.Points], [], [], _token, out _);
                case DgnPoints p:
                    return [.. p.Points];
                case DgnConic conic:
                    return DgnCurves.Conic(conic);
                case DgnSpline spline:
                {
                    var poles = new List<V3>();
                    var knots = new List<double>();
                    var weights = new List<double>();
                    for (var child = i + 1; child < source.End[i]; child = source.End[child])
                    {
                        Cancel.Every(_token, child, 255);
                        var ch = source.Header(child);
                        switch (ch.Type)
                        {
                            case DgnType.Poles when source.Decode(child, ch) is DgnPoints p:
                                poles.AddRange(p.Points);
                                break;
                            case DgnType.Knots when source.Decode(child, ch) is DgnScalars s:
                                knots.AddRange(s.Values);
                                break;
                            case DgnType.Weights when source.Decode(child, ch) is DgnScalars s:
                                weights.AddRange(s.Values);
                                break;
                        }
                    }

                    var path = DgnCurves.Spline(spline, poles, knots, weights, _token, out var mismatch);
                    _knots += mismatch ? 1 : 0;
                    return path;
                }

                default:
                    return [];
            }
        }

        private Sink SinkOf(in Pen pen, Kind kind)
        {
            if (!_sinks.TryGetValue((pen, kind), out var sink))
            {
                _sinks[(pen, kind)] = sink = new Sink();
            }

            return sink;
        }

        private void Stroke(in Context c, List<V3> path, bool closed)
        {
            if (c.Hidden || path.Count == 0)
            {
                return;
            }

            Charge(path.Count);
            var flat = path.TrueForAll(p => p == path[0]);
            var pen = new Pen(LayerOf(c.Level), c.Rgb, flat ? 0 : c.Weight, flat ? 0 : c.Style);
            var sink = SinkOf(pen, flat ? Kind.Points : Kind.Lines);
            var first = (uint)sink.Positions.Count;
            if (flat)
            {
                // MicroStation draws a line of no length as a dot.
                sink.Positions.Add(c.Transform.Point(path[0]));
                return;
            }

            for (var i = 0; i < path.Count; i++)
            {
                sink.Positions.Add(c.Transform.Point(path[i]));
                if (i > 0)
                {
                    sink.Indices.Add(first + (uint)i - 1);
                    sink.Indices.Add(first + (uint)i);
                }
            }

            if (closed && path.Count > 2 && path[^1] != path[0])
            {
                sink.Indices.Add(first + (uint)path.Count - 1);
                sink.Indices.Add(first);
            }
        }

        /// <summary>The arrow of a leader. The file's own size for it is not known, so it takes a fifth of the first segment.</summary>
        private void Arrow(in Context c, List<V3> path)
        {
            if (c.Hidden || path.Count < 2)
            {
                return;
            }

            var tip = path[0];
            var back = (path[1] - tip) * 0.2;
            var side = new V3(-back.Y, back.X, 0) * 0.3;
            V3[] loop = [c.Transform.Point(tip), c.Transform.Point(tip + back + side), c.Transform.Point(tip + back - side)];
            Charge(3);
            _fills.Add(new Fill([loop], LayerOf(c.Level), c.Rgb));
        }

        /// <summary>The inside of a closed element: filled when it carries a fill, a hole for its cell when it says so.</summary>
        private void Area(Source source, int i, in DgnHeader h, in Context c, List<V3>? path)
        {
            if (c.Hidden)
            {
                return;
            }

            var hole = (h.Properties & HoleProperty) != 0 && c.Scope is not null;
            var b = source.Elements[i].Span;
            var filled = DgnLinkages.Fill(b[h.Attributes..], _v8 is not null, out var color, out var gradient);
            if (!hole && !filled)
            {
                return;
            }

            if (path is null)
            {
                // The outline of a complex shape is the run of its components. A component stored the other way round is turned.
                path = [];
                for (var child = i + 1; child < source.End[i]; child = source.End[child])
                {
                    var ch = source.Header(child);
                    if (!ch.HasDisplay || source.Decode(child, ch) is not (DgnPoints or DgnConic or DgnSpline) and not null || ch.Type is DgnType.PointString)
                    {
                        continue;
                    }

                    var part = source.Decode(child, ch) is { } body ? Path(source, child, ch, body) : [];
                    if (part.Count == 0)
                    {
                        continue;
                    }

                    if (path.Count > 0 && (path[^1] - part[^1]).Length < (path[^1] - part[0]).Length)
                    {
                        part.Reverse();
                    }

                    Charge(part.Count);
                    path.AddRange(part);
                }
            }

            if (path.Count < 3)
            {
                return;
            }

            Charge(path.Count);
            var loop = new V3[path.Count];
            for (var p = 0; p < loop.Length; p++)
            {
                loop[p] = c.Transform.Point(path[p]);
            }

            if (hole)
            {
                c.Scope!.Holes.Add(loop);
                return;
            }

            var fill = new Fill([loop], LayerOf(c.Level), gradient >= 0 ? gradient : Rgb(color, c.Level, c.Rgb, fill: true));
            _fills.Add(fill);
            c.Scope?.Fills.Add(fill);
        }

        private void CutHoles(Scope scope)
        {
            foreach (var hole in scope.Holes)
            {
                foreach (var fill in scope.Fills)
                {
                    Cancel.Every(_token, _holeBudget, 255);
                    _holeBudget -= fill.Loops[0].Length;
                    if (_holeBudget < 0)
                    {
                        return;
                    }

                    if (Contains(fill.Loops[0], hole[0]) || Contains(fill.Loops[0], (hole[0] + hole[hole.Length / 2]) * 0.5))
                    {
                        Charge(hole.Length);
                        fill.Loops.Add(hole);
                    }
                }
            }
        }

        private static bool Contains(V3[] loop, V3 p)
        {
            var inside = false;
            for (int i = 0, j = loop.Length - 1; i < loop.Length; j = i++)
            {
                if (loop[i].Y > p.Y != loop[j].Y > p.Y && p.X < (loop[j].X - loop[i].X) * (p.Y - loop[i].Y) / (loop[j].Y - loop[i].Y) + loop[i].X)
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        private void Text(in Context c, string text, DgnMatrix rotation, V3 origin, double width, double height, double length, int justification)
        {
            if (c.Hidden || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (_texts.Count >= MaxTexts)
            {
                _textsNotDrawn++;
                return;
            }

            Charge(4);
            var m = c.Transform.M;
            V3 along = m.Apply(rotation.AxisX), up = m.Apply(rotation.AxisY);
            var size = up.Length * Math.Abs(height);
            var angle = Math.Atan2(along.Y, along.X);
            if (!(size > 0) || !double.IsFinite(size))
            {
                return;
            }

            // The file stores the lower left corner whatever the justification is. When it gives no length, the text is hung up at the point its
            // justification means, from the length the character width makes, so that a different font shifts it less.
            var anchor = "start";
            var estimate = text.Length * Math.Abs(width);
            if (length <= 0 && justification is >= 6 and <= 14)
            {
                anchor = justification <= 8 ? "middle" : "end";
                origin += rotation.AxisX * (justification <= 8 ? estimate / 2 : estimate);
            }

            _texts.Add(new PlacedText(text, c.Transform.Point(origin), size, angle * 180 / Math.PI, length * along.Length, estimate * along.Length, anchor, LayerOf(c.Level), c.Rgb));
        }

        // --------------------------------------------------------------------------------------------------------
        // The scene.

        private void Finish(bool is3D)
        {
            Triangulate();
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            void Include(V3 p)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                minZ = Math.Min(minZ, p.Z);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
                maxZ = Math.Max(maxZ, p.Z);
            }

            var tick = 0L;
            foreach (var sink in _sinks.Values)
            {
                foreach (var p in sink.Positions)
                {
                    Cancel.Every(_token, tick++, 4095);
                    Include(p);
                }
            }

            foreach (var fill in _fills)
            {
                Cancel.Every(_token, tick++);
                foreach (var p in fill.Loops[0])
                {
                    Include(p);
                }
            }

            foreach (var text in _texts)
            {
                Include(text.Position);
            }

            var any = minX <= maxX;
            var extent = any ? Math.Max(maxX - minX, maxY - minY) : 0;
            var offset = V3.Zero;
            var far = any ? Math.Max(Math.Max(Math.Abs(minX), Math.Abs(maxX)), Math.Max(Math.Abs(minY), Math.Abs(maxY))) : 0;
            if (extent > 0 && far > 8 * extent)
            {
                // Map coordinates: single precision would lose what the drawing shows, so it is moved near the origin and the move recorded.
                offset = new V3(Math.Floor(minX), Math.Floor(minY), 0);
                _meta.Origin = [offset.X, offset.Y, 0];
                Note(string.Create(CultureInfo.InvariantCulture, $"The coordinates are far from the origin; the drawing is moved by ({-offset.X:R}, {-offset.Y:R}). Metadata.Origin has the offset."));
            }

            BuildScene(offset);
            foreach (var fill in _fills)
            {
                var result = new ModelFill { Layer = fill.Layer, Rgb = fill.Rgb };
                foreach (var loop in fill.Loops)
                {
                    result.Loops.Add(Array.ConvertAll(loop, p => (p - offset).ToFloat()));
                }

                _model.Fills.Add(result);
            }

            foreach (var t in _texts)
            {
                _model.Texts.Add(new ModelText
                {
                    Text = t.Text,
                    Position = (t.Position - offset).ToFloat(),
                    Height = (float)t.Height,
                    Rotation = (float)t.Rotation,
                    Length = (float)t.Length,
                    EstimatedLength = (float)t.Estimate,
                    Anchor = t.Anchor,
                    Layer = t.Layer,
                    Rgb = t.Rgb,
                });
            }

            foreach (var layer in _model.Layers)
            {
                _meta.LayerNames.Add(layer.Name);
            }

            foreach (var (type, count) in _counts)
            {
                Property(DgnType.Name(type), count.ToString(CultureInfo.InvariantCulture), "entities");
            }

            _model.Is2D = any && maxZ - minZ <= 1e-6 * extent;
            _meta.DocumentKind = _model.Is2D || !any && !is3D ? "drawing" : "model";
            _meta.UpAxis = UpAxis.Z;
            _meta.HasGeometry = _model.Meshes.Count > 0 || _model.Texts.Count > 0 || _model.Fills.Count > 0;
            _meta.Statistics = _model.ComputeStatisticsCore(_token);
            _meta.Bounds = _model.ComputeBounds();
            AddNotes();
            _model.Warnings.AddRange(_meta.Notes);
        }

        private void AddNotes()
        {
            void Counted(int count, string text)
            {
                if (count > 0)
                {
                    Note(count.ToString(CultureInfo.InvariantCulture) + " " + text);
                }
            }

            foreach (var (type, count) in _notDrawn)
            {
                Counted(count, type == DgnType.BSplineSurface ? "B-spline surfaces are drawn as the curves of their pole rows." : $"elements of type {type} ({DgnType.Name(type)}) are not drawn.");
            }

            foreach (var (type, count) in _damaged)
            {
                Counted(count, $"elements of type {type} ({DgnType.Name(type)}) are damaged.");
            }

            Counted(_hidden, "elements are marked as not displayed; they are not drawn.");
            Counted(_extendedColors, "uses of an extended colour (true colour or colour book) that is not in the file's table take the level's colour.");
            Counted(_customStyles, "uses of a custom line style are drawn solid.");
            Counted(_missingCells, "shared cells have no definition in the file.");
            Counted(_cycles, "shared cells contain themselves; they are drawn once.");
            Counted(_tooDeep, $"groups are nested deeper than {MaxDepth} levels; their contents are not drawn.");
            Counted(_knots, "B-splines have a knot count that does not fit their poles; uniform knots are used.");
            Counted(_cutLoops, "filled areas are too detailed to triangulate; they are in the SVG only.");
            Counted(_textsNotDrawn, $"texts beyond the first {MaxTexts} are not drawn.");
            Counted(Math.Max(0, _collected - MaxTexts), $"texts and tags beyond the first {MaxTexts} are not listed.");
            if (_model.Layers.Count > 0 && _layersUsed.Count > 0 && _layersUsed.All(l => !_model.Layers[l].Visible))
            {
                Note("Everything drawn is on levels that are turned off.");
            }
        }

        private readonly HashSet<int> _layersUsed = [];

        /// <summary>The filled areas as triangles for GLB; an area in space is flattened along its largest axis.</summary>
        private void Triangulate()
        {
            foreach (var fill in _fills)
            {
                _token.ThrowIfCancellationRequested();
                var points = new List<V3>();
                var loops = new List<int[]>();
                foreach (var loop in fill.Loops)
                {
                    var start = points.Count;
                    foreach (var p in loop)
                    {
                        if (points.Count == start || points[^1] != p)
                        {
                            points.Add(p);
                        }
                    }

                    if (points.Count - start > 1 && points[^1] == points[start])
                    {
                        points.RemoveAt(points.Count - 1);
                    }

                    if (points.Count - start < 3)
                    {
                        points.RemoveRange(start, points.Count - start);
                        continue;
                    }

                    var ids = new int[points.Count - start];
                    for (var i = 0; i < ids.Length; i++)
                    {
                        ids[i] = start + i;
                    }

                    loops.Add(ids);
                }

                if (loops.Count == 0)
                {
                    continue;
                }

                if (points.Count > MaxTriangulatedLoop)
                {
                    _cutLoops++;
                    continue;
                }

                var normal = V3.Zero;
                var outer = loops[0];
                for (var i = 0; i < outer.Length; i++)
                {
                    normal += (points[outer[i]] - points[outer[0]]).Cross(points[outer[(i + 1) % outer.Length]] - points[outer[0]]);
                }

                double nx = Math.Abs(normal.X), ny = Math.Abs(normal.Y), nz = Math.Abs(normal.Z);
                Converter<V3, (double, double)> plane = nz >= nx && nz >= ny ? p => (p.X, p.Y) : nx >= ny ? p => (p.Y, p.Z) : p => (p.Z, p.X);
                if (nx + ny + nz == 0)
                {
                    continue;
                }

                var triangles = Triangulator.TriangulateCancellable(points.ConvertAll(plane), loops, _token);
                Charge(points.Count);
                var sink = SinkOf(new Pen(fill.Layer, fill.Rgb, 0, 0), Kind.Triangles);
                var first = (uint)sink.Positions.Count;
                sink.Positions.AddRange(points);
                foreach (var t in triangles)
                {
                    sink.Indices.Add(first + (uint)t);
                }
            }
        }

        private void BuildScene(V3 offset)
        {
            var materials = new Dictionary<int, int>();
            int Material(int rgb)
            {
                if (!materials.TryGetValue(rgb, out var index))
                {
                    index = _model.Materials.Count;
                    materials[rgb] = index;
                    _model.Materials.Add(new ModelMaterial
                    {
                        Name = "#" + rgb.ToString("X6", CultureInfo.InvariantCulture),
                        BaseColor = new Vector4(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f),
                    });
                }

                return index;
            }

            foreach (var fill in _fills)
            {
                _layersUsed.Add(fill.Layer);
            }

            foreach (var text in _texts)
            {
                _layersUsed.Add(text.Layer);
            }

            var root = new SceneNode("drawing");
            var layerNodes = new Dictionary<int, SceneNode>();
            foreach (var ((pen, kind), sink) in _sinks.OrderBy(k => k.Key.Pen.Layer).ThenBy(k => k.Key.Kind).ThenBy(k => k.Key.Pen.Rgb).ThenBy(k => k.Key.Pen.Weight).ThenBy(k => k.Key.Pen.Style))
            {
                _token.ThrowIfCancellationRequested();
                _layersUsed.Add(pen.Layer);
                var layerName = _model.Layers[pen.Layer].Name;
                var positions = new float[sink.Positions.Count * 3];
                for (var i = 0; i < sink.Positions.Count; i++)
                {
                    var p = sink.Positions[i] - offset;
                    positions[3 * i] = (float)p.X;
                    positions[3 * i + 1] = (float)p.Y;
                    positions[3 * i + 2] = (float)p.Z;
                }

                var mesh = new MeshData { Name = layerName, Positions = positions };
                switch (kind)
                {
                    case Kind.Lines:
                        mesh.EdgeIndices = [.. sink.Indices];
                        mesh.EdgeMaterial = Material(pen.Rgb);
                        mesh.EdgeWidth = WidthOf(pen.Weight);
                        mesh.EdgeDash = Dash(pen.Style);
                        break;
                    case Kind.Triangles:
                        mesh.Indices = [.. sink.Indices];
                        mesh.Groups.Add(new MeshGroup(0, mesh.Indices.Length, Material(pen.Rgb)));
                        break;
                    case Kind.Points:
                        mesh.Colors = new float[sink.Positions.Count * 4];
                        for (var i = 0; i < sink.Positions.Count; i++)
                        {
                            mesh.Colors[4 * i] = ((pen.Rgb >> 16) & 255) / 255f;
                            mesh.Colors[4 * i + 1] = ((pen.Rgb >> 8) & 255) / 255f;
                            mesh.Colors[4 * i + 2] = (pen.Rgb & 255) / 255f;
                            mesh.Colors[4 * i + 3] = 1;
                        }

                        break;
                }

                _model.Meshes.Add(mesh);
                if (!layerNodes.TryGetValue(pen.Layer, out var node))
                {
                    node = new SceneNode(layerName) { Layer = pen.Layer };
                    layerNodes[pen.Layer] = node;
                    root.Children.Add(node);
                }

                node.Children.Add(new SceneNode(null) { Mesh = mesh, Layer = pen.Layer });
            }

            if (root.Children.Count > 0)
            {
                _model.Roots.Add(root);
            }
        }

        /// <summary>Weights 0 to 31 as a multiple of the drawing's thinnest line. The file has steps, not a width.</summary>
        private static float WidthOf(int weight) => 1 + weight * 0.5f;

        /// <summary>The seven built-in line styles, dash and gap in line widths: the file stores the number only, so the lengths are cadkit's proportions.</summary>
        private static float[] Dash(int style) => style switch
        {
            1 => [0, 4],
            2 => [8, 4],
            3 => [16, 4],
            4 => [12, 4, 0, 4],
            5 => [4, 4],
            6 => [12, 4, 0, 4, 0, 4],
            7 => [16, 4, 4, 4],
            _ => [],
        };
    }
}
