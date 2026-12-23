// This file is part of X-Ray.Visio and derives from the libvisio project (version 0.1.12, src/lib/VSDParser.cpp, VSD6Parser.cpp and VSD5Parser.cpp),
// https://wiki.documentfoundation.org/DLP/Libraries/libvisio.
//
// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
// with this file, You can obtain one at http://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using XRay.Visio.Internal;

namespace XRay.Visio.Vsd;

/// <summary>
/// Reads the "VisioDocument" stream of a binary drawing (.vsd, .vss, .vst): versions 1 to 5, 6 (Visio 2000 and 2002) and 11 (Visio 2003 to
/// 2010). The format has no published specification; what is known of it comes from libvisio.
/// </summary>
/// <remarks>
/// The file is a tree of streams, found by pointers, that hold records ("chunks"). A record has a level, and one that is not deeper than
/// the shape before it ends that shape. The records become the cells of [MS-VSDX], so that masters, styles and drawing are the same for all formats.
/// </remarks>
internal sealed partial class VsdReader(ReadContext context)
{
    /// <summary>Streams nested deeper than this are not read. Recursion follows them, and a stack overflow cannot be caught.</summary>
    private const int MaxStreamDepth = 48;

    private const uint None = 0xFFFFFFFF;

    private readonly DrawingData _data = new() { GroupsAreComplete = true };
    private readonly HashSet<uint> _visited = [];
    private readonly Dictionary<uint, string> _names = [];
    private readonly Dictionary<uint, Dictionary<uint, string>> _nameTables = [];
    private readonly Dictionary<uint, VsdFont> _fonts = [];
    private readonly List<Rgba> _colours = [];
    private readonly List<VsdPage> _pages = [];
    private readonly MemoryStream _project = new();

    private ReadOnlyMemory<byte> _file;
    private int _version;

    private Chunk _chunk;
    private uint _level;
    private uint _shapeLevel;
    private uint _streamShapeId = None;
    private VsdPage? _page;
    private VsdShape? _shape;
    private Sheet? _style;
    private bool _inStyles;

    private static ReadOnlySpan<byte> Magic => "Visio (TM) Drawing\r\n"u8;

    private struct Pointer
    {
        public uint Type;
        public uint Offset;
        public uint Length;
        public uint Format;

        public readonly bool IsCompressed => (Format & 2) != 0;
    }

    private struct Chunk
    {
        public uint Type;
        public uint Id;
        public uint List;
        public uint Length;
        public uint Level;
        public uint Trailer;
    }

    /// <summary>Whether data is the stream itself, outside of a compound file.</summary>
    public static bool IsDrawing(ReadOnlySpan<byte> data) => data.StartsWith(Magic);

    /// <summary>Reads the "VisioDocument" stream.</summary>
    public DrawingData Read(ReadOnlyMemory<byte> file)
    {
        _file = file;
        var span = file.Span;
        if (!IsDrawing(span) || span.Length < 0x36)
        {
            throw new VisioFormatException("The file is damaged: its drawing has no header.");
        }

        _version = span[0x1A];
        if (_version is not ((>= 1 and <= 6) or 11))
        {
            throw new VisioFormatException($"The drawing has version {_version} of the binary format, which this library does not read.");
        }

        var header = new VsdStream(span[0x24..0x36].ToArray());
        var trailer = ReadPointer(header);
        if (Open(trailer) is not { Length: > 0 } stream)
        {
            throw new VisioFormatException("The file is damaged: its drawing has no contents.");
        }

        ReadStreams(stream, 0x14, trailer.IsCompressed ? 4 : 0, 0);
        ChangeLevel(0);
        for (var i = 0; i < _colours.Count; i++)
        {
            _data.Colours[i] = _colours[i];
        }

        Finish();
        return _data;
    }

    // Streams

    private VsdStream? Open(Pointer pointer)
    {
        if (pointer.Offset >= _file.Length)
        {
            return null;
        }

        var bytes = _file.Span[(int)pointer.Offset..];
        bytes = bytes[..(int)Math.Min(bytes.Length, pointer.Length)];
        if (bytes.Length < 2)
        {
            return null;
        }

        if (pointer.IsCompressed)
        {
            return new VsdStream(VsdStream.Decompress(bytes, context.CountBytes));
        }

        context.CountBytes(bytes.Length);
        return new VsdStream(bytes.ToArray());
    }

    private Pointer ReadPointer(VsdStream input)
    {
        Pointer pointer = default;
        if (_version < 6)
        {
            pointer.Type = input.U16() & 0xFFu;
            pointer.Format = input.U16() & 0xFFu;
            input.Skip(4);
            pointer.Offset = input.U32();
            pointer.Length = input.U32();
        }
        else
        {
            pointer.Type = input.U32();
            input.Skip(4);
            pointer.Offset = input.U32();
            pointer.Length = input.U32();
            pointer.Format = input.U16();
        }

        return pointer;
    }

    /// <summary>Reads the pointers of a stream and then the streams they lead to.</summary>
    private void ReadStreams(VsdStream input, uint type, int shift, uint level)
    {
        long count, order = 0;
        input.Overrun = false;
        if (_version < 6)
        {
            input.Position = shift + (type switch
            {
                0x14 => 0x82,
                0x15 => 0x42,
                0x18 => 0x2E,
                0x1A => 0x12,
                0x1D or 0x4E => 0x1E,
                0x1E => 0x36,
                > 0x45 => 0x1E,
                _ => 0xA,
            });
            count = (short)input.U16();
        }
        else
        {
            input.Position = shift;
            var offset = input.U32();
            input.Position = (long)offset + shift - 4;
            order = input.U32();
            count = (int)input.U32();
            input.Skip(4);
        }

        var pointers = new SortedDictionary<uint, Pointer>();
        for (uint i = 0; i < count; i++)
        {
            var pointer = ReadPointer(input);
            if (input.Overrun)
            {
                // What the list claims to hold is not there: none of it can be trusted.
                return;
            }

            if (pointer.Type != 0)
            {
                context.CountCell();
                pointers.Add(i, pointer);
            }
        }

        var sequence = new List<uint>();
        for (var i = 0L; order > 1 && i < order && input.Remaining >= 4; i++)
        {
            sequence.Add(input.U32());
        }

        // Names, fonts and colours come first, since the records in the other streams refer to them.
        foreach (var early in (ReadOnlySpan<uint>)[0x32, 0xC9, 0x34, 0xD8, 0x18, 0x16])
        {
            foreach (var index in pointers.Where(p => p.Value.Type == early).Select(p => p.Key).ToList())
            {
                pointers.Remove(index, out var pointer);
                ReadStream(pointer, index, level + 1);
            }
        }

        foreach (var index in sequence.Concat(pointers.Keys).ToList())
        {
            if (pointers.Remove(index, out var pointer))
            {
                ReadStream(pointer, index, level + 1);
            }
        }
    }

    private void ReadStream(Pointer pointer, uint index, uint level)
    {
        _chunk = new Chunk { Level = level, Id = index, Type = pointer.Type };
        ChangeLevel(level);
        if (Open(pointer) is not { } input)
        {
            if (pointer.Length > 1)
            {
                context.Warn("A part of the drawing is missing: it lies beyond the end of the file.");
            }

            return;
        }

        _chunk.Length = (uint)input.Length;
        var shift = pointer.IsCompressed ? 4 : 0;
        switch (pointer.Type)
        {
            case 0x1A:
                _inStyles = true;
                break;
            case 0x15 or 0x1E:
                var name = _nameTables.GetValueOrDefault(level + 1)?.GetValueOrDefault(index);
                context.CountShape();
                _page = new VsdPage(new PageSheet { Id = (int)index, Name = name, IsBackground = pointer.Type == 0x15 && (pointer.Format & 1) == 0 }, pointer.Type == 0x1E);
                _pages.Add(_page);
                break;
            case 0x47 or 0x48 or 0x4E:
                _streamShapeId = index;
                break;
        }

        var kind = (pointer.Format >> 4) & 0xF;
        if (pointer.Format > 0xFF)
        {
            kind = 0xFF;
        }

        if (kind is 0 or 4 or 5)
        {
            _chunk.Level = level + 1;
            _chunk.Length -= (uint)Math.Min(shift, input.Length);
            input.Position = shift;
            ChangeLevel(_chunk.Level);
            ReadChunk(input);
            if (kind == 5 && pointer.Type != 0x16 && _visited.Add(pointer.Offset))
            {
                if (level < MaxStreamDepth)
                {
                    ReadStreams(input, pointer.Type, shift, level + 1);
                }
                else
                {
                    context.Warn("Parts of the drawing nested too deeply were left out.");
                }
            }
        }
        else if (kind is 8 or 0xC or 0xD)
        {
            ReadChunks(input, level + 1);
        }

        switch (pointer.Type)
        {
            case 0x1A:
                ChangeLevel(0);
                (_inStyles, _style) = (false, null);
                break;
            case 0x15 or 0x1E:
                ChangeLevel(0);
                _page = null;
                break;
        }
    }

    // Records

    private void ReadChunks(VsdStream input, uint level)
    {
        while (ReadHeader(input))
        {
            _chunk.Level += level;
            var next = input.Position + _chunk.Length + _chunk.Trailer;
            context.CountCell();
            ChangeLevel(_chunk.Level);
            ReadChunk(input);
            input.Position = next;
        }
    }

    private bool ReadHeader(VsdStream input)
    {
        byte first = 0;
        while (!input.IsEnd && first == 0)
        {
            first = input.U8();
        }

        if (first == 0)
        {
            return false;
        }

        input.Skip(-1);
        input.Overrun = false;
        _chunk = default;
        if (_version < 6)
        {
            _chunk.Type = Id(input);
            _chunk.Id = Id(input);
            _chunk.Level = input.U8();
            input.Skip(1);
            _chunk.List = Id(input);
            _chunk.Length = input.U32();
            return !input.Overrun;
        }

        _chunk.Type = input.U32();
        _chunk.Id = input.U32();
        _chunk.List = input.U32();
        _chunk.Length = input.U32();
        _chunk.Level = input.U16();
        var unknown = input.U8();
        if (input.Overrun)
        {
            return false;
        }

        uint type = _chunk.Type, trailer = 0;
        if (_version == 6)
        {
            trailer = _chunk.List != 0 || type is >= 0x64 and <= 0x71 or 0x72 or 0x73 or 0x76 or 0x2C or 0x0D ? 8u : 0;
            _chunk.Trailer = type is 0x1F or 0xC9 ? 0 : trailer;
            return true;
        }

        if (_chunk.List != 0 || type is 0x71 or 0x70 or 0x6B or 0x6A or 0x69 or 0x66 or 0x65 or 0x2C)
        {
            trailer = 8;
        }

        if (_chunk.List != 0 || (_chunk.Level == 2 && unknown == 0x55) || (_chunk.Level == 2 && unknown == 0x54 && type == 0xAA)
            || (_chunk.Level == 3 && unknown is not (0x50 or 0x54)))
        {
            trailer += 4;
        }

        if (type is 0x64 or 0x65 or 0x66 or 0x69 or 0x6A or 0x6B or 0x6F or 0x71 or 0x92 or 0xA9 or 0xB4 or 0xB6 or 0xB9 or 0xC7 && trailer is not (12 or 4))
        {
            trailer += 4;
        }

        _chunk.Trailer = type is 0x1F or 0xC9 or 0x2D or 0xD1 ? 0 : trailer;
        return true;
    }

    /// <summary>Ends the shape, the master or the style sheet that a record of this level is not a part of.</summary>
    private void ChangeLevel(uint level)
    {
        if (level == _level)
        {
            return;
        }

        if (level <= _shapeLevel)
        {
            _shape = null;
            _shapeLevel = 0;
        }

        _level = level;
    }

    private void ReadChunk(VsdStream input)
    {
        input.Overrun = false;
        switch (_chunk.Type)
        {
            case 0x0C:
                ReadForeignData(input, false);
                break;
            case 0x0E:
                ReadText(input);
                break;
            case 0x15:
                ReadPage(input);
                break;
            case 0x16:
                ReadColours(input);
                break;
            case 0x19:
                ReadFontWithCharset(input);
                break;
            case 0x1F:
                ReadForeignData(input, true);
                break;
            case 0x2C:
                _shape?.Names.Clear();
                RunRecords(input);
                break;
            case 0x2D:
                ReadName(input);
                break;
            case 0x32:
                _names.Clear();
                RunRecords(input);
                break;
            case 0x33:
                ReadDocumentName(input);
                break;
            case 0x34:
                ReadNamePairs(input);
                break;
            case 0x46:
                _shape = null;
                _shapeLevel = _chunk.Level;
                break;
            case 0x47 or 0x48 or 0x4E:
                ReadShape(input);
                break;
            case 0x4D:
                // A guide. Its records must not reach the shape before it.
                _shape = new VsdShape();
                _shapeLevel = _chunk.Level;
                break;
            case 0x4A:
                ReadStyleSheet(input);
                break;
            case 0x65:
                ReadOrder(input, _shape is { } shape ? shape.ShapeOrder : _page?.ShapeOrder);
                RunRecords(input);
                break;
            case 0x66:
                ReadOrder(input, _shape?.FieldOrder);
                RunRecords(input);
                break;
            case 0x68:
                RunRecords(input);
                break;
            case 0x69:
                ReadOrder(input, _shape?.CharacterOrder);
                RunRecords(input);
                break;
            case 0x6A:
                ReadOrder(input, _shape?.ParagraphOrder);
                RunRecords(input);
                break;
            case 0x6B:
                RunRecords(input);
                break;
            case 0x6C:
                ReadGeometryList(input);
                RunRecords(input);
                break;
            case 0x83:
                (_shape is { } owner ? owner.ShapeIds : _page?.ShapeIds)?.TryAdd(_chunk.Id, Id(input));
                break;
            case 0x85:
                ReadLine(input);
                break;
            case 0x86:
                ReadFill(input);
                break;
            case 0x87:
                ReadTextBlock(input);
                break;
            case 0x88 or 0x96 or 0x97:
                ReadTabs(input);
                break;
            case (>= 0x89 and <= 0x8D) or 0x8F or 0x90 or 0xA5 or 0xA6 or 0xC1 or 0xC3:
                ReadGeometry(input);
                break;
            case 0x92:
                ReadPageProperties(input);
                break;
            case 0x94:
                ReadCharacter(input);
                break;
            case 0x95:
                ReadParagraph(input);
                break;
            case 0x98:
                ReadForeignType(input);
                break;
            case 0x9B:
                ReadTransform(input);
                break;
            case 0x9C:
                ReadTextTransform(input);
                break;
            case 0x9D:
                Set(_shape?.Sheet.Cells, input, "BeginX", "BeginY", "EndX", "EndY");
                break;
            case 0xA1:
                ReadField(input);
                break;
            case 0xA4:
                ReadMisc(input);
                break;
            case 0xA7:
                ReadLayerMembership(input);
                break;
            case 0xA8:
                ReadLayer(input);
                break;
            case 0xBE:
                ReadGroup(input);
                break;
            case 0xC9:
                ReadNameIndex(input);
                break;
            case 0xD1:
                ReadShapeData(input);
                break;
            case 0xD7:
                ReadFont(input);
                break;
        }
    }

    /// <summary>In version 5, a list holds its records in itself, with their types and offsets at its end.</summary>
    private void RunRecords(VsdStream input)
    {
        if (_version >= 6)
        {
            return;
        }

        var start = input.Position;
        var end = start + _chunk.Length;
        input.Position = end - 4;
        var count = input.U16();
        int limit = input.U16();
        var table = end - (4 * (count + 1L));
        if (table <= start || end > input.Length)
        {
            return;
        }

        limit = (int)Math.Min(limit, table - start);
        input.Position = table;
        var records = new SortedDictionary<int, Chunk>();
        for (var i = 0; i < count; i++)
        {
            uint type = input.U16();
            int offset = input.U16();
            var aligned = (offset + 3) & ~3;
            if (aligned < limit)
            {
                records[aligned] = new Chunk { Type = type, Length = (uint)(limit - aligned), Level = _chunk.Level + 1 };
                limit = offset;
            }
        }

        uint id = 0;
        foreach (var (offset, record) in records)
        {
            context.CountCell();
            _chunk = record with { Id = id++ };
            input.Position = start + offset;

            // A list in a list is not known to exist and would let a file recurse.
            if (record.Type is < 0x64 or > 0x76 && record.Type != 0x32 && record.Type != 0x2C)
            {
                ReadChunk(input);
            }
        }
    }

    /// <summary>The numbers of the records of a list, in the order in which they count.</summary>
    private void ReadOrder(VsdStream input, List<uint>? order)
    {
        if (_chunk.Trailer == 0 || order is null)
        {
            return;
        }

        uint header = input.U32(), length = input.U32();
        input.Skip(header);
        order.Clear();
        for (var i = 0u; i < length / 4 && input.Remaining >= 4; i++)
        {
            order.Add(input.U32());
        }
    }

    /// <summary>A number of an object: 16 bits in version 5, 32 bits later. -1 is none.</summary>
    private uint Id(VsdStream input) => _version < 6 ? (uint)(int)(short)input.U16() : input.U32();

    private static int? Optional(uint id) => id > int.MaxValue ? null : (int)id;

    /// <summary>Reads quantities into cells, all or none of them.</summary>
    private void Set(Dictionary<string, Cell>? cells, VsdStream input, params ReadOnlySpan<string> names)
    {
        if (cells is null)
        {
            return;
        }

        Span<double> values = stackalloc double[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            values[i] = input.Quantity();
        }

        if (input.Overrun)
        {
            return;
        }

        for (var i = 0; i < names.Length; i++)
        {
            Set(cells, names[i], values[i]);
        }
    }

    private void Set(Dictionary<string, Cell> cells, string name, double value)
    {
        context.CountCell();
        cells[name] = new Cell(value);
    }

    private void Set(Dictionary<string, Cell> cells, string name, Rgba colour)
    {
        context.CountCell();
        cells[name] = new Cell(colour.Hex);
        cells[name + "Trans"] = new Cell(1 - colour.A);
    }

    // The colour table

    private static Rgba ReadColour(VsdStream input)
    {
        byte r = input.U8(), g = input.U8(), b = input.U8(), transparency = input.U8();
        return new Rgba(r, g, b, 1 - (transparency / 255.0));
    }

    private Rgba ColourAt(int index) => index < _colours.Count ? _colours[index] : _colours.Count == 0 ? Rgba.FromIndex(index, _data.Colours) : Rgba.Black;

    private void ReadColours(VsdStream input)
    {
        input.Skip(2);
        int count = input.U8();
        input.Skip(1);
        _colours.Clear();
        for (var i = 0; i < count && input.Remaining >= 4; i++)
        {
            _colours.Add(ReadColour(input));
        }
    }

    // Names

    private void ReadName(VsdStream input)
    {
        if (_shape is { } shape && input.Bytes(_chunk.Length) is { Length: > 0 } bytes)
        {
            shape.Names[_chunk.Id] = Decode(bytes);
        }
    }

    private void ReadDocumentName(VsdStream input)
    {
        input.Skip(_version < 6 ? 2 : 4);
        _names[_chunk.Id] = Decode(input.Bytes(_chunk.Length));
    }

    private void ReadNameIndex(VsdStream input)
    {
        var size = _version < 6 ? 4 : 13;
        var count = Math.Min(_version < 6 ? input.U16() : input.U32(), input.Remaining / size);
        var names = new Dictionary<uint, string>();
        for (var i = 0L; i < count; i++)
        {
            var name = _version < 6 ? input.U16() : input.U32();
            input.Skip(_version < 6 ? 0 : 4);
            var element = _version < 6 ? input.U16() : input.U32();
            input.Skip(_version < 6 ? 0 : 1);
            Name(names, element, name);
        }

        _nameTables[_chunk.Level] = names;
    }

    private void ReadNamePairs(VsdStream input)
    {
        var end = Math.Min(input.Length, input.Position + _chunk.Length);
        var names = new Dictionary<uint, string>();
        while (input.Position < end)
        {
            uint name = Id(input), element = Id(input);
            Name(names, element, name);
        }

        _nameTables[_chunk.Level] = names;
    }

    private void Name(Dictionary<uint, string> names, uint element, uint name)
    {
        context.CountCell();
        if (_names.TryGetValue(name, out var text))
        {
            names[element] = text;
        }
    }
}
