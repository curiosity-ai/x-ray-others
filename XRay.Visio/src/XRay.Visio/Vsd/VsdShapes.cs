// This file is part of X-Ray.Visio and derives from the libvisio project (version 0.1.12, src/lib/VSDParser.cpp, VSD6Parser.cpp, VSD5Parser.cpp and VSDStencils.cpp),
// https://wiki.documentfoundation.org/DLP/Libraries/libvisio.
//
// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
// with this file, You can obtain one at http://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using XRay.Visio.Internal;

namespace XRay.Visio.Vsd;

/// <summary>A page or a master while it is read.</summary>
internal sealed class VsdPage(PageSheet sheet, bool isMaster)
{
    public PageSheet Sheet { get; } = sheet;

    public bool IsMaster { get; } = isMaster;

    /// <summary>The unit in which lengths of the drawing are shown.</summary>
    public int DrawingUnit { get; set; } = 65;

    public List<VsdShape> Shapes { get; } = [];

    public Dictionary<uint, uint> ShapeIds { get; } = [];

    public List<uint> ShapeOrder { get; } = [];

    public VsdShape? ShapeById(uint id)
    {
        if (_byId is null)
        {
            _byId = [];
            foreach (var shape in Shapes)
            {
                _byId.TryAdd((uint)shape.Sheet.Id, shape);
            }
        }

        return _byId.GetValueOrDefault(id);
    }

    private Dictionary<uint, VsdShape>? _byId;
}

/// <summary>A stretch of a text with one format.</summary>
/// <param name="Count">How many characters it has; bytes before version 11.</param>
/// <param name="CodePage">The code page of the font, for text in bytes.</param>
/// <param name="Cells">The cells of the row.</param>
internal sealed record VsdRun(uint Count, int CodePage, Dictionary<string, Cell> Cells);

/// <summary>A shape while it is read.</summary>
internal sealed class VsdShape
{
    public ShapeSheet Sheet { get; } = new();

    public uint Parent { get; set; }

    public uint MasterPage { get; set; } = 0xFFFFFFFF;

    public uint MasterShape { get; set; } = 0xFFFFFFFF;

    /// <summary>The text as it is stored; null when the shape has none of its own.</summary>
    public byte[]? Text { get; set; }

    public Dictionary<uint, string> Names { get; } = [];

    public SortedDictionary<uint, VsdRun> Characters { get; } = [];

    public List<uint> CharacterOrder { get; } = [];

    public SortedDictionary<uint, VsdRun> Paragraphs { get; } = [];

    public List<uint> ParagraphOrder { get; } = [];

    public SortedDictionary<uint, VsdRun> Tabs { get; } = [];

    public SortedDictionary<uint, VsdField> Fields { get; } = [];

    public List<uint> FieldOrder { get; } = [];

    public Dictionary<uint, uint> ShapeIds { get; } = [];

    public List<uint> ShapeOrder { get; } = [];

    /// <summary>The section that geometry records go to, the numbers of its rows in order, and all sections so far.</summary>
    public List<(Section Section, List<uint> Order)> Geometry { get; } = [];

    /// <summary>Rows whose points are in a record of their own.</summary>
    public List<(Row Row, uint DataId)> Splines { get; } = [];

    public Dictionary<uint, string> SplineData { get; } = [];

    public int PictureFormat { get; set; }

    public int PictureType { get; set; } = -1;

    public MemoryStream? Picture { get; set; }

    /// <summary>The glued ends of a connector: the cell and the shape.</summary>
    public List<(string Cell, int Shape)> Glue { get; } = [];

    /// <summary>The values of a list in its order; those the order does not name come last.</summary>
    public static List<T> InOrder<T>(IDictionary<uint, T> records, List<uint> order)
    {
        if (order.Count == 0)
        {
            return [.. records.Values];
        }

        var seen = new HashSet<uint>();
        var result = new List<T>(records.Count);
        foreach (var id in order.Concat(records.Keys))
        {
            if (seen.Add(id) && records.TryGetValue(id, out var record))
            {
                result.Add(record);
            }
        }

        return result;
    }
}

internal sealed partial class VsdReader
{
    // Pages and shapes

    private void ReadPage(VsdStream input)
    {
        input.Skip(_version < 6 ? 0 : 8);
        var background = Id(input);
        if (_page is { } page && !input.Overrun && background != None && background != page.Sheet.Id)
        {
            page.Sheet.BackPage = Optional(background);
        }
    }

    private void ReadPageProperties(VsdStream input)
    {
        if (_page is not { } page)
        {
            return;
        }

        double width = input.Quantity(), height = input.Quantity(), shadowX = input.Quantity(), shadowY = input.Quantity(), pageScale = input.Quantity();
        int unit = input.U8();
        var drawingScale = input.Double();
        if (input.Overrun)
        {
            return;
        }

        var cells = page.Sheet.Cells;
        Set(cells, "PageWidth", width);
        Set(cells, "PageHeight", height);
        Set(cells, "ShdwOffsetX", shadowX);
        Set(cells, "ShdwOffsetY", shadowY);
        Set(cells, "PageScale", Math.Abs(pageScale));
        Set(cells, "DrawingScale", drawingScale == 0 ? 1 : Math.Abs(drawingScale));
        page.DrawingUnit = unit;
    }

    private void ReadShape(VsdStream input)
    {
        context.CountShape();
        var id = _chunk.Id != None ? _chunk.Id : _streamShapeId;
        _streamShapeId = None;
        _shapeLevel = _chunk.Level;
        var shape = _shape = new VsdShape();
        uint line, fill, text;
        if (_version < 6)
        {
            input.Skip(2);
            shape.Parent = Id(input);
            input.Skip(2);
            (shape.MasterPage, shape.MasterShape) = (Id(input), Id(input));
            (line, fill, text) = (Id(input), Id(input), Id(input));
        }
        else
        {
            input.Skip(10);
            shape.Parent = input.U32();
            input.Skip(4);
            shape.MasterPage = input.U32();
            input.Skip(4);
            shape.MasterShape = input.U32();
            input.Skip(4);
            fill = input.U32();
            input.Skip(4);
            line = input.U32();
            input.Skip(4);
            text = input.U32();
        }

        if (input.Overrun)
        {
            (line, fill, text) = (None, None, None);
        }

        var sheet = shape.Sheet;
        sheet.Id = Optional(id) ?? -1;
        sheet.Type = _chunk.Type switch { 0x47 => "Group", 0x4E => "Foreign", _ => "Shape" };
        (sheet.LineStyle, sheet.FillStyle, sheet.TextStyle) = (Optional(line), Optional(fill), Optional(text));
        _page?.Shapes.Add(shape);
    }

    private void ReadStyleSheet(VsdStream input)
    {
        if (!_inStyles)
        {
            return;
        }

        context.CountShape();
        uint line, fill, text;
        if (_version < 6)
        {
            input.Skip(10);
            (line, fill, text) = (Id(input), Id(input), Id(input));
        }
        else
        {
            input.Skip(0x22);
            line = input.U32();
            input.Skip(4);
            fill = input.U32();
            input.Skip(4);
            text = input.U32();
        }

        _style = new Sheet { Id = Optional(_chunk.Id) ?? -1 };
        if (!input.Overrun)
        {
            (_style.LineStyle, _style.FillStyle, _style.TextStyle) = (Optional(line), Optional(fill), Optional(text));
        }

        _data.Styles.TryAdd(_style.Id, _style);
    }

    private void ReadTransform(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        var cells = shape.Sheet.Cells;
        Set(cells, input, "PinX", "PinY", "Width", "Height", "LocPinX", "LocPinY", "Angle");
        byte flipX = input.U8(), flipY = input.U8();
        if (!input.Overrun)
        {
            Set(cells, "FlipX", flipX != 0 ? 1 : 0);
            Set(cells, "FlipY", flipY != 0 ? 1 : 0);
        }
    }

    private void ReadTextTransform(VsdStream input) =>
        Set(_shape?.Sheet.Cells, input, "TxtPinX", "TxtPinY", "TxtWidth", "TxtHeight", "TxtLocPinX", "TxtLocPinY", "TxtAngle");

    private void ReadMisc(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        var start = input.Position;
        var end = Math.Min(input.Length, start + _chunk.Length + _chunk.Trailer);
        Set(shape.Sheet.Cells, "HideText", (input.U8() >> 5) & 1);
        if (_version < 6)
        {
            return;
        }

        // Formulas follow. Those of the triggers of a connector name the shapes that its ends are glued to.
        input.Position = start + (_version == 6 ? 23 : 45);
        while (input.Position < end)
        {
            var next = input.Position;
            var length = input.U32();
            if (length < 6 || input.Overrun)
            {
                break;
            }

            next += length;
            int type = input.U8(), cell = input.U8();
            if (type == 2 && cell is 0x0B or 0x0C && input.U8() == 0x74 && input.U32() == 0x6000004E)
            {
                var id = input.U32();
                if (input.U8() == 0x7A && input.U32() == 0x40000073 && !input.Overrun && shape.Glue.Count < 2 && id <= int.MaxValue)
                {
                    context.CountCell();
                    shape.Glue.Add((cell == 0x0C ? "EndX" : "BeginX", (int)id));
                }
            }

            input.Position = next;
        }
    }

    /// <summary>
    /// The settings of a group. libvisio does not know this record; its meaning was found by comparing files that Visio saved both as .vsd
    /// and as .vdx.
    /// </summary>
    private void ReadGroup(VsdStream input)
    {
        input.Skip(1);
        int mode = input.U8();
        if (_shape is { } shape && !input.Overrun && mode <= 2)
        {
            // Whether the group's own drawing and text are hidden, behind its members or in front of them.
            Set(shape.Sheet.Cells, "DisplayMode", mode);
        }
    }

    // Layers

    private void ReadLayer(VsdStream input)
    {
        if (_page is not { } page)
        {
            return;
        }

        input.Skip(8);
        int index = input.U8();
        var colour = ReadColour(input);
        input.Skip(1);
        byte visible = input.U8(), printed = input.U8();
        if (input.Overrun)
        {
            return;
        }

        var section = page.Sheet.Find("Layer");
        if (section is null)
        {
            page.Sheet.Sections.Add(section = new Section("Layer", 0));
        }

        var row = new Row(Optional(_chunk.Id) ?? -1);
        if (index != 0xFF)
        {
            Set(row.Cells, "Color", colour);
        }

        Set(row.Cells, "Visible", visible);
        Set(row.Cells, "Print", printed);
        section.Rows.Add(row);
    }

    private void ReadLayerMembership(VsdStream input)
    {
        input.Skip(13);
        int length = input.U8();
        var text = Decode(input.Bytes(_version == 11 ? length * 2 : length));
        if (text.Length > 0 && _shape is { } shape)
        {
            shape.Sheet.Cells["LayerMember"] = new Cell(text);
        }
    }

    // Formats

    private Dictionary<string, Cell>? FormatCells => _inStyles ? _style?.Cells : _shape?.Sheet.Cells;

    private void ReadLine(VsdStream input)
    {
        if (FormatCells is not { } cells)
        {
            return;
        }

        var weight = input.Quantity();
        Rgba colour;
        if (_version < 6)
        {
            colour = ColourAt(input.U8());
        }
        else
        {
            input.Skip(1);
            colour = ReadColour(input);
        }

        int pattern = input.U8();
        var rounding = input.Quantity();
        int endSize = input.U8(), begin = input.U8(), end = input.U8(), cap = input.U8();
        if (input.Overrun)
        {
            return;
        }

        Set(cells, "LineWeight", weight);
        Set(cells, "LineColor", colour);
        Set(cells, "LinePattern", pattern);
        Set(cells, "Rounding", rounding);
        Set(cells, "BeginArrow", begin);
        Set(cells, "EndArrow", end);
        Set(cells, "LineCap", cap);
        if (endSize <= 6)
        {
            // The sizes stand around the arrows in the order in which Visio writes these cells as XML.
            Set(cells, "EndArrowSize", endSize);
            int beginSize = input.U8();
            if (!input.Overrun && beginSize <= 6)
            {
                Set(cells, "BeginArrowSize", beginSize);
            }
        }
    }

    private void ReadFill(VsdStream input)
    {
        if (FormatCells is not { } cells)
        {
            return;
        }

        var (foreground, background) = Pair();
        int pattern = input.U8();
        var (shadow, shadowBackground) = Pair();
        int shadowPattern = input.U8();
        if (input.Overrun)
        {
            return;
        }

        Set(cells, "FillForegnd", foreground);
        Set(cells, "FillBkgnd", background);
        Set(cells, "FillPattern", pattern);
        Set(cells, "ShdwForegnd", shadow);
        Set(cells, "ShdwBkgnd", shadowBackground);
        Set(cells, "ShdwPattern", shadowPattern);
        if (_version != 11)
        {
            return;
        }

        int type = input.U8();
        double x = input.Quantity(), y = input.Quantity();
        if (!input.Overrun && type <= 3)
        {
            Set(cells, "ShapeShdwType", type);
            Set(cells, "ShapeShdwOffsetX", x);
            Set(cells, "ShapeShdwOffsetY", y);
        }

        (Rgba, Rgba) Pair()
        {
            if (_version < 6)
            {
                int first = input.U8(), second = input.U8();
                return (ColourAt(first), ColourAt(second));
            }

            int one = input.U8();
            var a = ReadColour(input);
            int two = input.U8();
            var b = ReadColour(input);
            return a == Rgba.Black && b == Rgba.Black ? (ColourAt(one), ColourAt(two)) : (a, b);
        }
    }

    private void ReadTextBlock(VsdStream input)
    {
        if (FormatCells is not { } cells)
        {
            return;
        }

        Set(cells, input, "LeftMargin", "RightMargin", "TopMargin", "BottomMargin");
        int align = input.U8(), background = input.U8();
        if (input.Overrun)
        {
            return;
        }

        Set(cells, "VerticalAlign", align);
        Set(cells, "TextBkgnd", background == 0xFF ? 0 : background);
        if (_version < 6)
        {
            return;
        }

        input.Skip(4);
        var tab = input.Quantity();
        input.Skip(12);
        int direction = input.U8();
        if (!input.Overrun)
        {
            Set(cells, "DefaultTabStop", tab);
            Set(cells, "TextDirection", direction);
        }
    }

    // Geometry

    private void ReadGeometryList(VsdStream input)
    {
        if (_shape is { } shape)
        {
            var order = new List<uint>();
            ReadOrder(input, order);
            shape.Geometry.Add((new Section("Geometry", shape.Geometry.Count) { IsComplete = true }, order));
        }
    }

    private void ReadGeometry(VsdStream input)
    {
        if (_shape is not { Geometry: [.., var (section, _)] } shape)
        {
            return;
        }

        if (_chunk.Type == 0x89)
        {
            var flags = input.U8();
            Set(section.Cells, "NoFill", flags & 1);
            Set(section.Cells, "NoLine", (flags >> 1) & 1);
            Set(section.Cells, "NoShow", (flags >> 2) & 1);
            return;
        }

        var type = _chunk.Type switch
        {
            0x8A => "MoveTo",
            0x8B => "LineTo",
            0x8C => "ArcTo",
            0x8D => "InfiniteLine",
            0x8F => "Ellipse",
            0x90 => "EllipticalArcTo",
            0xA5 => "SplineStart",
            0xA6 => "SplineKnot",
            0xC1 => "PolylineTo",
            _ => "NURBSTo",
        };
        var row = new Row(unchecked((int)_chunk.Id)) { Type = type };
        var cells = row.Cells;
        Set(cells, input, "X", "Y");
        switch (type)
        {
            case "ArcTo":
                Set(cells, input, "A");
                break;
            case "InfiniteLine":
                Set(cells, input, "A", "B");
                break;
            case "Ellipse" or "EllipticalArcTo":
                Set(cells, input, "A", "B", "C", "D");
                break;
            case "SplineStart":
                Set(cells, "A", input.Double());
                Set(cells, "B", input.Double());
                Set(cells, "C", input.Double());
                Set(cells, "D", input.U8());
                break;
            case "SplineKnot":
                Set(cells, "A", input.Double());
                break;
            case "NURBSTo":
                Set(cells, "A", input.Double());
                Set(cells, "B", input.Double());
                Set(cells, "C", input.Double());
                Set(cells, "D", input.Double());
                ReadPoints(input, shape, row, 6, 0x50);
                break;
            case "PolylineTo":
                ReadPoints(input, shape, row, 2, 0x30);
                break;
        }

        if (!input.Overrun)
        {
            section.Rows.Add(row);
        }
    }

    /// <summary>Reads the points of a NURBSTo or PolylineTo row: from a record of their own, or from the formula of a cell.</summary>
    private void ReadPoints(VsdStream input, VsdShape shape, Row row, int cell, int formulas)
    {
        var start = input.Position;
        input.Skip(1);
        int kind = input.U8();
        if (kind is 0x8A or 0x8B)
        {
            input.Skip(3);
            shape.Splines.Add((row, input.U32()));
            return;
        }

        input.Skip(9);
        var end = Math.Min(input.Length, start + _chunk.Length - formulas + 11);
        while (input.Position + 6 < end)
        {
            var next = input.Position;
            var length = input.U32();
            if (length < 6)
            {
                break;
            }

            next += length;
            input.Skip(1);
            int found = input.U8();
            if (found == cell)
            {
                ReadPointFormula(input, row, Math.Min(next, input.Length));
                return;
            }

            if (found > cell)
            {
                break;
            }

            input.Position = next;
        }

        // Without its points, the row is a straight line.
    }

    private void ReadPointFormula(VsdStream input, Row row, long end)
    {
        var isSpline = row.Type == "NURBSTo";
        var values = new StringBuilder(isSpline ? "NURBS(" : "POLYLINE(");
        var first = true;
        if (isSpline && input.U8() is var kind)
        {
            if (kind == 0x8A)
            {
                Add(input.Double());
                Add(input.U16());
                Add(input.U8());
                Add(input.U8());
                var count = input.U32();
                for (var i = 0u; i < count && input.Position + 32 <= end; i++)
                {
                    AddDoubles(4);
                }

                Finish();
                return;
            }

            input.Skip(-1);
        }

        // The arguments of the function, each after a byte that tells its type, up to the function itself.
        while (input.Position < end)
        {
            int type = input.U8();
            if (type == 0x20)
            {
                Add(input.Double());
            }
            else if (type == 0x62)
            {
                Add(input.U16());
            }
            else
            {
                break;
            }
        }

        Finish();

        void AddDoubles(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Add(input.Double());
            }
        }

        void Add(double value)
        {
            context.CountCell();
            values.Append(first ? "" : ",").Append(CultureInfo.InvariantCulture, $"{value:R}");
            first = false;
        }

        void Finish() => row.Cells[isSpline ? "E" : "A"] = new Cell(values.Append(')').ToString());
    }

    private void ReadShapeData(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        int type = input.U8();
        input.Skip(15);
        if (type is not (0x80 or 0x82))
        {
            return;
        }

        var text = new StringBuilder(type == 0x82 ? "NURBS(" : "POLYLINE(");
        if (type == 0x82)
        {
            text.Append(CultureInfo.InvariantCulture, $"{input.Double():R},{input.U16()},");
        }

        text.Append(CultureInfo.InvariantCulture, $"{input.U8()},{input.U8()}");
        var size = type == 0x82 ? 4 : 2;
        var count = Math.Min(input.U32(), input.Remaining / (8 * size)) * size;
        for (var i = 0L; i < count; i++)
        {
            context.CountCell();
            text.Append(CultureInfo.InvariantCulture, $",{input.Double():R}");
        }

        shape.SplineData[_chunk.Id] = text.Append(')').ToString();
    }

    // Pictures

    private void ReadForeignType(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        Set(shape.Sheet.Cells, input, "ImgOffsetX", "ImgOffsetY", "ImgWidth", "ImgHeight");
        int type = input.U16(), mapMode = input.U16();
        input.Skip(9);
        var format = input.U32();
        if (!input.Overrun)
        {
            shape.PictureType = mapMode == 8 ? 4 : type;
            shape.PictureFormat = (int)Math.Min(format, 255);
        }
    }

    /// <param name="input">The stream.</param>
    /// <param name="append">An embedded object is spread over several streams.</param>
    private void ReadForeignData(VsdStream input, bool append)
    {
        if (_chunk.Length == 0)
        {
            return;
        }

        if (_shape is not { } shape)
        {
            // Outside of the pages, the object is the project of the macros.
            if (append && _page is null)
            {
                var part = input.Bytes(_chunk.Length);
                context.CountBytes(part.Length);
                _project.Write(part);
            }

            return;
        }

        var bytes = input.Bytes(_chunk.Length);
        if (bytes.Length < _chunk.Length)
        {
            context.Warn("A picture is damaged and was not read.");
            return;
        }

        context.CountBytes(bytes.Length);
        if (!append || shape.Picture is null)
        {
            shape.Picture = new MemoryStream(bytes.Length);
        }

        shape.Picture.Write(bytes);
    }

    // The end: what refers to something else is resolved when everything is read.

    private void Finish()
    {
        _data.HasMacros = HasProject();
        var masters = new Dictionary<uint, VsdPage>();
        foreach (var page in _pages.Where(p => p.IsMaster))
        {
            if (masters.TryAdd((uint)page.Sheet.Id, page))
            {
                _data.Masters.TryAdd(page.Sheet.Id, page.Sheet);
            }
        }

        foreach (var page in _pages.OrderBy(p => p.IsMaster ? 0 : 1))
        {
            if (!page.IsMaster)
            {
                _data.Pages.Add(page.Sheet);
            }

            foreach (var shape in page.Shapes)
            {
                context.CountShape();
                VsdShape? master = null;
                if (masters.TryGetValue(shape.MasterPage, out var from) && from != page)
                {
                    master = shape.MasterShape == None ? from.Shapes.FirstOrDefault() : from.ShapeById(shape.MasterShape);
                }

                FinishGeometry(shape);
                FinishPicture(shape);
                FinishText(shape, master, page.DrawingUnit);
            }

            BuildTree(page);
        }
    }

    private bool HasProject()
    {
        var data = _project.GetBuffer().AsMemory(0, (int)_project.Length);
        if (!CompoundFile.HasSignature(data.Span))
        {
            return false;
        }

        try
        {
            return new CompoundFile(data, context.Token).StreamNames.Any(n => n.EndsWith("VBA/dir", StringComparison.OrdinalIgnoreCase));
        }
        catch (VisioFormatException)
        {
            return true;
        }
    }

    private void FinishGeometry(VsdShape shape)
    {
        foreach (var (row, id) in shape.Splines)
        {
            // Points that the master has are found there when the shape is drawn.
            if (shape.SplineData.TryGetValue(id, out var data))
            {
                row.Cells[row.Type == "NURBSTo" ? "E" : "A"] = new Cell(data);
            }
        }

        foreach (var (section, order) in shape.Geometry)
        {
            if (section.Rows.Count == 0)
            {
                continue;
            }

            if (order.Count > 0)
            {
                var places = new Dictionary<int, int>();
                foreach (var id in order)
                {
                    places.TryAdd(unchecked((int)id), places.Count);
                }

                var sorted = section.Rows.OrderBy(r => places.GetValueOrDefault(r.Index, int.MaxValue)).ToList();
                section.Rows.Clear();
                section.Rows.AddRange(sorted);
            }

            shape.Sheet.Sections.Add(section);
        }
    }

    private void FinishPicture(VsdShape shape)
    {
        if (shape.PictureType < 0 && shape.Picture is null)
        {
            return;
        }

        byte[]? data = null;
        if (shape.Picture is { Length: > 0 } stored)
        {
            var bytes = stored.GetBuffer().AsMemory(0, (int)stored.Length);
            data = shape.PictureType == 2 ? OlePreview.Find(bytes, context) : VdxReader.PictureOf(bytes.Span);
            if (data is null)
            {
                context.Warn("An embedded object has no picture that this library reads.");
            }
        }

        shape.Sheet.Foreign = new ForeignData
        {
            Type = shape.PictureType switch { 0 => "Metafile", 1 => "Bitmap", 2 => "Object", 4 => "EnhMetaFile", _ => null },
            Data = data,
        };
    }

    /// <summary>Puts the shapes into their groups and in the order in which they are drawn.</summary>
    private void BuildTree(VsdPage page)
    {
        var byId = new Dictionary<uint, VsdShape>();
        foreach (var shape in page.Shapes)
        {
            byId.TryAdd((uint)shape.Sheet.Id, shape);
        }

        var parents = new Dictionary<VsdShape, VsdShape>();
        foreach (var shape in page.Shapes)
        {
            if (byId.TryGetValue(shape.Parent, out var parent) && parent != shape && parent.Sheet.Type == "Group")
            {
                parents[shape] = parent;
            }
        }

        // Groups that contain each other are taken apart.
        var settled = new HashSet<VsdShape>();
        foreach (var shape in page.Shapes)
        {
            var path = new HashSet<VsdShape>();
            var current = shape;
            while (!settled.Contains(current) && path.Add(current) && parents.TryGetValue(current, out var parent))
            {
                if (path.Contains(parent))
                {
                    context.Warn("A group contains itself.");
                    parents.Remove(current);
                    break;
                }

                current = parent;
            }

            settled.UnionWith(path);
        }

        var children = page.Shapes.ToLookup(s => parents.GetValueOrDefault(s));
        page.Sheet.Shapes.AddRange(Ordered(children[null], page.ShapeIds, page.ShapeOrder));
        foreach (var shape in page.Shapes)
        {
            if (children.Contains(shape))
            {
                shape.Sheet.Shapes.AddRange(Ordered(children[shape], shape.ShapeIds, shape.ShapeOrder));
            }

            foreach (var (cell, target) in shape.Glue)
            {
                page.Sheet.Connects.Add((shape.Sheet.Id, cell, target, null));
            }

            if (shape.MasterPage == None)
            {
                continue;
            }

            // The members of a group refer to the master of the group by themselves; in the model the group does it for them.
            shape.Sheet.MasterShape = Optional(shape.MasterShape) ?? _data.Masters.GetValueOrDefault(Optional(shape.MasterPage) ?? -1)?.Shapes.FirstOrDefault()?.Id;
            var top = shape;
            while (parents.TryGetValue(top, out var parent) && parent.MasterPage != shape.MasterPage)
            {
                top = parent;
            }

            shape.Sheet.Master = parents.TryGetValue(top, out _) ? null : Optional(shape.MasterPage);
        }
    }

    private static IEnumerable<ShapeSheet> Ordered(IEnumerable<VsdShape> shapes, Dictionary<uint, uint> ids, List<uint> order)
    {
        var places = new Dictionary<uint, int>();
        foreach (var record in order.Count > 0 ? order : [.. ids.Keys.Order()])
        {
            if (ids.TryGetValue(record, out var id))
            {
                places.TryAdd(id, places.Count);
            }
        }

        return shapes.OrderBy(s => places.GetValueOrDefault((uint)s.Sheet.Id, int.MaxValue)).Select(s => s.Sheet);
    }
}
