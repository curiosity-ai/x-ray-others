using System.Globalization;
using System.IO.Compression;
using System.Text;
using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;
using static XRay.ThreeD.Formats.Cad.DgnBinary;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>A level of the file's level table.</summary>
internal sealed record DgnLevel(uint Id, string Name, string? Description, bool Visible, uint? Color, bool Late);

/// <summary>A model of a V8 file: its header's numbers and the elements of its graphic pages.</summary>
internal sealed class DgnModelV8
{
    public string Name = "";
    public string? Description;
    public bool Is3D;
    public bool HasHeader;

    /// <summary>Storage units per master unit, and the size of the master unit in metres (0: not stated).</summary>
    public double UorPerMaster = 1;
    public double MetersPerUnit;
    public string? MasterLabel;
    public string? SubLabel;
    public V3 Origin;
    public List<DgnElement> Elements = [];
}

/// <summary>
/// DGN V8: an OLE compound file whose element pages are zlib streams. Ported from cadkit's <c>crates/cadkit-dgn/src/native/v8.rs</c>,
/// <c>native/decode_v8.rs</c> and <c>map/v8.rs</c> (MIT); the page and record framing and the search for the model header are ezdgn's (MIT).
/// See THIRD_PARTY_NOTICES.md.
/// </summary>
internal sealed class DgnV8
{
    private const double TextUnit = 6.0 / 1000;
    private const int HeaderLength = 0x68;
    private const int PageHeaderLength = 16;

    public readonly List<DgnModelV8> Models = [];

    /// <summary>The elements outside the models: tables, tag sets, shared cell definitions.</summary>
    public readonly List<DgnElement> Named = [];
    public readonly List<DgnLevel> Levels = [];
    public readonly SortedDictionary<uint, string> Fonts = [];
    public readonly Dictionary<ulong, DgnTagSet> TagSets = [];
    public readonly List<string> RasterFiles = [];
    public readonly int[] Palette = DgnPalette.Default();

    /// <summary>The colours behind the palette, 0xRRGGBB: the element colour (n + 1) * 256 + k stands for entry n.</summary>
    public readonly List<int> ExtendedColors = [];
    public readonly List<string> Notes = [];
    public readonly OlePropertySet? Summary;

    private readonly Encoding _encoding;
    private readonly CancellationToken _token;
    private readonly CompoundFile _file;
    private readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(uint Number, string Path)>> _pages = new(StringComparer.OrdinalIgnoreCase);
    private long _budget;
    private int _damagedPages;

    /// <summary>A compound file with the <c>Dgn~H</c> stream at its root.</summary>
    public static bool Sniff(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        // Looking for the name first keeps the directory of every other compound file from being read twice.
        if (!CompoundFile.HasSignature(data.Span) || data.Span.IndexOf("D\0g\0n\0~\0H\0\0\0"u8) < 0)
        {
            return false;
        }

        try
        {
            return new CompoundFile(data, token).StreamNames.Contains("Dgn~H", StringComparer.OrdinalIgnoreCase);
        }
        catch (ModelFormatException)
        {
            return false;
        }
    }

    public DgnV8(ReadOnlyMemory<byte> data, Encoding encoding, CancellationToken token)
    {
        _encoding = encoding;
        _token = token;
        _file = new CompoundFile(data, token);

        // A drawing compresses to a tenth or so. The floor lets small, very regular files through.
        _budget = Math.Clamp(data.Length * 200L, 256L << 20, 2L << 30);
        var storages = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _file.StreamNames)
        {
            Cancel.Every(token, _paths.Count);
            _paths.TryAdd(path, path);
            var slash = path.LastIndexOf('/');
            if (slash > 0 && slash + 1 < path.Length && path[slash + 1] == '$' && uint.TryParse(path.AsSpan(slash + 2), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (!_pages.TryGetValue(path[..slash], out var pages))
                {
                    _pages[path[..slash]] = pages = [];
                }

                pages.Add((number, path));
            }

            if (path.StartsWith("Dgn-Md/#", StringComparison.OrdinalIgnoreCase) && path.IndexOf('/', 8) is > 0 and var end)
            {
                storages.Add(path[7..end]);
            }
        }

        if (!_paths.ContainsKey("Dgn~H"))
        {
            throw new ModelFormatException("The compound file is not a DGN V8 file.");
        }

        foreach (var pages in _pages.Values)
        {
            pages.Sort();
        }

        if (Stream("\u0005SummaryInformation") is { } summary)
        {
            Summary = OlePropertySet.Parse(summary, token);
        }

        ReadPages("Dgn^Nm", Named);
        ReadTables();
        ReadExtendedColors();
        var index = ReadModelIndex();
        foreach (var storage in storages)
        {
            token.ThrowIfCancellationRequested();
            var model = ReadModelHeader("Dgn-Md/" + storage + "/Dgn~Mh");
            if (index.TryGetValue(storage, out var entry))
            {
                model.Name = entry.Name.Length > 0 ? entry.Name : model.Name;
                model.Description = entry.Description.Length > 0 ? entry.Description : model.Description;
            }

            model.Name = model.Name.Length > 0 ? model.Name : storage;
            ReadPages("Dgn-Md/" + storage + "/Dgn^G", model.Elements);
            var control = new List<DgnElement>();
            ReadPages("Dgn-Md/" + storage + "/Dgn^C", control);
            foreach (var e in control)
            {
                if (Header(e.Span) is { Type: DgnType.RasterReference } h
                    && (DgnLinkages.String(e.Span[h.Attributes..], 3, encoding) ?? DgnLinkages.String(e.Span[h.Attributes..], 0x1F, encoding)) is { } name && !RasterFiles.Contains(name) && RasterFiles.Count < 1000)
                {
                    RasterFiles.Add(name);
                }
            }

            Models.Add(model);
        }

        if (_damagedPages > 0)
        {
            Notes.Add($"{_damagedPages} element pages are damaged; what could be read of them is used.");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Container.

    private byte[]? Stream(string path)
    {
        if (!_paths.TryGetValue(path, out var actual))
        {
            return null;
        }

        try
        {
            // Directory entries may share one chain, so what is copied counts like what is inflated.
            var bytes = _file.Read(actual, _token, Math.Min(_budget, 1L << 30));
            Charge(bytes?.Length ?? 0);
            return bytes;
        }
        catch (ModelFormatException)
        {
            _damagedPages++;
            return null;
        }
    }

    private void Charge(long bytes)
    {
        _budget -= bytes;
        if (_budget < 0)
        {
            throw new ModelFormatException("The DGN file inflates to more data than a file of its size may.");
        }
    }

    private ReadOnlyMemory<byte> Inflate(byte[]? stream, int offset)
    {
        if (stream is null || stream.Length <= offset)
        {
            return default;
        }

        var output = new MemoryStream();
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(stream, offset, stream.Length - offset), CompressionMode.Decompress);
            while (true)
            {
                _token.ThrowIfCancellationRequested();
                var read = zlib.Read(buffer);
                if (read <= 0)
                {
                    break;
                }

                Charge(read);
                output.Write(buffer, 0, read);
            }
        }
        catch (InvalidDataException)
        {
            // What came out before the damage is still good.
            _damagedPages++;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }

        return output.GetBuffer().AsMemory(0, (int)output.Length);
    }

    private void ReadPages(string storage, List<DgnElement> elements)
    {
        if (!_pages.TryGetValue(storage, out var pages))
        {
            return;
        }

        foreach (var (_, path) in pages)
        {
            _token.ThrowIfCancellationRequested();
            var stream = Stream(path);
            var page = Inflate(stream, PageHeaderLength);
            var b = page.Span;
            var at = 0;
            var before = elements.Count;
            while (at + 16 <= b.Length)
            {
                Cancel.Every(_token, elements.Count);
                var length = 2L * U32(b, at + 8);
                if (length < 12 || length > b.Length - at - 4)
                {
                    break;
                }

                elements.Add(new DgnElement(page.Slice(at + 4, (int)length), 0));
                at += 4 + (int)length;
            }

            if (stream is not null && (at != b.Length || elements.Count - before != U32(stream, 0)))
            {
                _damagedPages++;
            }
        }
    }

    private Dictionary<string, (string Name, string Description)> ReadModelIndex()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var b = Inflate(Stream("Dgn^Ix/Dgn~Mix"), 0).Span;
        if (U32(b, 0) != 0xAA00BA11)
        {
            return result;
        }

        var count = U32(b, 8);
        var at = 16;
        for (var i = 0; i < count && Fits(b, at, 32); i++)
        {
            Cancel.Every(_token, i);
            var size = U16(b, at + 16);
            if (size < 32)
            {
                break;
            }

            var nameLength = U16(b, at + 18);
            var descriptionLength = U32(b, at + 20);
            var name = Fits(b, at + 32, nameLength) ? DgnText.DecodeUtf16Name(b.Slice(at + 32, nameLength)) : "";
            var description = Fits(b, at + 32 + nameLength, descriptionLength) ? DgnText.DecodeUtf16Name(b.Slice(at + 32 + nameLength, (int)descriptionLength)) : "";
            result.TryAdd("#" + U16(b, at).ToString("D6", CultureInfo.InvariantCulture), (name, description));
            at += size;
        }

        return result;
    }

    private DgnModelV8 ReadModelHeader(string path)
    {
        var model = new DgnModelV8 { Is3D = true };
        var all = Inflate(Stream(path), 0).Span;

        // The header is the element of type 66 that ends where the stream does.
        for (var at = 0; at + 16 < all.Length; at += 4)
        {
            if (U32(all, at) != 0 || U16(all, at + 4) != 66 || U32(all, at + 8) < 16 || at + 4 + 2L * U32(all, at + 8) != all.Length)
            {
                continue;
            }

            var b = all[(at + 4)..];
            if (!F64(b, 0xE0, out var uor) || !(uor > 0))
            {
                break;
            }

            var attributes = b[(int)Math.Min(2L * U32(b, 8), b.Length)..];
            model.HasHeader = true;
            model.Is3D = (U32(b, 0) & 0x00800000) == 0;
            F64(b, 0x50, out var numerator);
            F64(b, 0x58, out var denominator);
            model.MasterLabel = DgnLinkages.String(attributes, 0x13, _encoding);
            model.SubLabel = DgnLinkages.String(attributes, 0x14, _encoding);
            model.MetersPerUnit = numerator > 0 && denominator > 0 && double.IsFinite(denominator / numerator) ? denominator / numerator : DgnReader.MetersOf(model.MasterLabel);

            // The resolution is stated per storage unit, which has a definition of its own beside it: cadkit took it for the master unit because its
            // samples had metres for both. A drawing in millimetres with 1,000,000 units per metre has 1,000 per master unit.
            model.UorPerMaster = uor;
            if (F64(b, 0xE8, out var storageNumerator) & F64(b, 0xF0, out var storageDenominator) && storageNumerator > 0 && storageDenominator > 0
                && numerator > 0 && denominator > 0 && uor * (storageNumerator / storageDenominator) / (numerator / denominator) is > 0 and < double.PositiveInfinity and var perMaster)
            {
                model.UorPerMaster = perMaster;
            }

            model.Name = DgnLinkages.String(attributes, 1, _encoding) ?? "";
            model.Description = DgnLinkages.String(attributes, 2, _encoding);
            model.Origin = Point(b, 0x70, true, out var origin) ? model.Is3D ? origin : origin with { Z = 0 } : V3.Zero;
            return model;
        }

        Notes.Add("A model has no readable header; its coordinates are in storage units.");
        return model;
    }

    private void ReadTables()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<uint>();
        var repeating = false;
        for (var i = 0; i < Named.Count; i++)
        {
            Cancel.Every(_token, i);
            var b = Named[i].Span;
            var h = Header(b);
            var attributes = b[h.Attributes..];
            switch (h.Type)
            {
                case DgnType.GroupData when h.Level == 1 && Fits(b, 0x22, 768):
                    DgnPalette.Load(b.Slice(0x22, 768), Palette);
                    break;
                case DgnType.TagSetV8 when Fits(b, 0x3C, 0):
                {
                    var length = Math.Min(U32(b, 0x34), (uint)(b.Length - 0x3C));
                    TagSets.TryAdd(h.Id, new DgnTagSet(DgnLinkages.String(attributes, 1, _encoding), DgnTagSet.ReadNames(b.Slice(0x3C, (int)length), _encoding)));
                    break;
                }

                case DgnType.TableEntry when h.Level == 2 && Fits(b, 0x2E, U16(b, 0x2C)):
                {
                    var name = DgnText.DecodeUtf16Name(b.Slice(0x2E, U16(b, 0x2C)));
                    if (name.Length > 0)
                    {
                        Fonts[U32(b, 0x28)] = name;
                    }

                    break;
                }

                case DgnType.TableEntry when h.Level == 1 && Fits(b, 0x20, 4):
                {
                    // The table may be stored more than once: the first entry of a level counts, and a level that only shows up after the table
                    // starts repeating matters only when something is drawn on it.
                    var id = U32(b, 0x20);
                    if (!ids.Add(id))
                    {
                        repeating = true;
                        break;
                    }

                    var flags = U32(b, 0x28);

                    // Only entries with a 240-byte fixed part have a known place for the colour.
                    uint? color = U32(b, 8) == 120 && Fits(b, 0x48, 4) ? U32(b, 0x48) : null;
                    Levels.Add(new DgnLevel(id, Unique(DgnLinkages.String(attributes, 1, _encoding), id, names), DgnLinkages.String(attributes, 2, _encoding),
                        (flags & 0x00200000) != 0 && (flags & 0x40000000) == 0, color, repeating));
                    break;
                }
            }
        }
    }

    /// <summary>
    /// True colours and colour book entries. They are not in cadkit: GDAL's sample stores them as a small deflated XML text,
    /// <c>&lt;ExtendedColors&gt;&lt;Entry Color="(255,200,150)"/&gt; ...</c>, in an auxiliary record of the pages next to the tables, and its reference output
    /// (colours 256 and 512) says how elements refer to them.
    /// </summary>
    private void ReadExtendedColors()
    {
        const uint ExtendedColorsId = 0x57090000;
        if (!_pages.TryGetValue("Dgn^NmA", out var pages))
        {
            return;
        }

        foreach (var (_, path) in pages)
        {
            var b = Inflate(Stream(path), PageHeaderLength).Span;
            var at = 0;
            for (var i = 0; Fits(b, at, 28) && U32(b, at) == 0xA11B; i++)
            {
                Cancel.Every(_token, i);
                var length = U32(b, at + 4);
                if (!Fits(b, at + 28, length))
                {
                    break;
                }

                var payload = b.Slice(at + 28, (int)length);
                at += 28 + (int)length;
                if (U32(payload, 0) != ExtendedColorsId || payload.Length < 26)
                {
                    continue;
                }

                var xml = Encoding.Unicode.GetString(Inflate(payload.ToArray(), 24).Span);
                for (var entry = xml.IndexOf("<Entry", StringComparison.Ordinal); entry >= 0 && ExtendedColors.Count < 1 << 20;)
                {
                    Cancel.Every(_token, ExtendedColors.Count);
                    var next = xml.IndexOf("<Entry", entry + 6, StringComparison.Ordinal);
                    ExtendedColors.Add(ColorOf(xml.AsSpan(entry, (next < 0 ? xml.Length : next) - entry)));
                    entry = next;
                }

                return;
            }
        }

        static int ColorOf(ReadOnlySpan<char> entry)
        {
            const string Attribute = " Color=\"(";
            var start = entry.IndexOf(Attribute, StringComparison.Ordinal);
            var rest = start < 0 ? default : entry[(start + Attribute.Length)..];
            var end = rest.IndexOf(')');
            Span<Range> parts = stackalloc Range[4];
            var rgb = 0;
            if (end < 0 || rest[..end].Split(parts, ',') != 3)
            {
                return -1;
            }

            for (var i = 0; i < 3; i++)
            {
                if (!byte.TryParse(rest[..end][parts[i]], NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var channel))
                {
                    return -1;
                }

                rgb = (rgb << 8) | channel;
            }

            return rgb;
        }
    }

    /// <summary>Level names need not be unique; the id tells later ones apart (cadkit's <c>level_names.rs</c>).</summary>
    public static string Unique(string? name, uint id, HashSet<string> used)
    {
        name = string.IsNullOrEmpty(name) ? $"Level {id}" : name;
        var candidate = name;
        for (var i = 0; !used.Add(candidate); i++)
        {
            candidate = i == 0 ? $"{name} ({id})" : $"{name} ({id}, {i})";
        }

        return candidate;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Elements.

    public static DgnHeader Header(ReadOnlySpan<byte> b)
    {
        var word = U32(b, 0);
        var h = new DgnHeader
        {
            Type = (int)(word & 0xFFFF),
            IsHeader = (word & 0x20000000) != 0,
            IsComponent = (word & 0x40000000) != 0,
            Level = U32(b, 0x0C),
            Id = U64(b, 0x10),
            Attributes = (int)Math.Min(2L * U32(b, 8), b.Length),
        };
        h.HasDisplay = b.Length >= HeaderLength && h.Type is not (0 or 1 or 5 or 8 or 9 or 10 or DgnType.ApplicationData or 39 or 56 or 57 or 63 or 66 or >= 90 and <= 93 or >= 95 and <= 99);
        if (h.HasDisplay)
        {
            h.Properties = U32(b, 0x28);
            h.Style = U32(b, 0x2C);
            h.Weight = U32(b, 0x30);
            h.Color = U32(b, 0x34);
            h.Is3D = (h.Properties & 0x0800) != 0;
        }

        return h;
    }

    /// <summary>
    /// For every element the index behind its last descendant (see <see cref="DgnV7.BuildTree"/>), from the role bits and the counts in the headers.
    /// A header may count more components than follow: an element that is no component closes every group, and a chain or complex shape, which only
    /// holds plain curves, is closed by the next one.
    /// </summary>
    public static int[] BuildTree(List<DgnElement> elements, int maxDepth, CancellationToken token)
    {
        var result = new int[elements.Count];
        var stack = new List<(int Index, uint Remaining, int Type)>();
        void Close(int at)
        {
            result[stack[^1].Index] = at;
            stack.RemoveAt(stack.Count - 1);
        }

        for (var i = 0; i < result.Length; i++)
        {
            Cancel.Every(token, i);
            var b = elements[i].Span;
            var h = Header(b);
            while (stack.Count > 0 && stack[^1].Remaining == 0)
            {
                Close(i);
            }

            var chain = h.Type is DgnType.ComplexChain or DgnType.ComplexShape;
            while (stack.Count > 0 && (!h.IsComponent || h.IsHeader && chain && stack[^1].Type is (DgnType.ComplexChain or DgnType.ComplexShape)
                || stack[^1].Type == DgnType.Mesh && h.Type is < DgnType.MatrixHeader or > DgnType.MatrixDoubles))
            {
                Close(i);
            }

            if (stack.Count > 0 && stack[^1].Remaining != uint.MaxValue)
            {
                stack[^1] = stack[^1] with { Remaining = stack[^1].Remaining - 1 };
            }

            result[i] = i + 1;

            // A header without a readable count takes components until something else comes.
            // One of a mesh counts the elements below its matrices too, so what follows it says where it ends.
            var count = h.Type == DgnType.Mesh ? uint.MaxValue : !h.HasDisplay ? 0 : Fits(b, HeaderLength, 4) ? U32(b, HeaderLength) : uint.MaxValue;
            if (h.IsHeader && count != 0 && stack.Count < maxDepth)
            {
                stack.Add((i, count, h.Type));
            }
        }

        while (stack.Count > 0)
        {
            Close(result.Length);
        }

        return result;
    }

    public DgnBody? Decode(ReadOnlySpan<byte> whole, in DgnHeader h)
    {
        var b = whole[..h.Attributes];
        var is3D = h.Is3D;
        var size = is3D ? 24 : 16;
        switch (h.Type)
        {
            case DgnType.Cell or DgnType.SharedCellDefinition or DgnType.SharedCellInstance:
                return Cell(whole, b, h);
            case DgnType.Line:
                return Point(b, HeaderLength, is3D, out var from) & Point(b, HeaderLength + size, is3D, out var to) ? new DgnPoints([from, to]) : DgnDamaged.Instance;
            case DgnType.LineString or DgnType.Curve:
                return Points(b, is3D, 2);
            case DgnType.Shape or DgnType.Poles or DgnType.PointString:
                return Points(b, is3D, 1);
            case DgnType.Ellipse:
                return F64(b, 0x68, out var a1) & F64(b, 0x70, out var a2) & Rotation(b, 0x78, is3D, out var turn) & Point(b, is3D ? 0x98 : 0x80, is3D, out var center)
                    ? new DgnConic(a1, a2, turn, center, 0, Math.Tau)
                    : DgnDamaged.Instance;
            case DgnType.Arc:
                return F64(b, 0x68, out var start) & F64(b, 0x70, out var sweep) & F64(b, 0x78, out a1) & F64(b, 0x80, out a2)
                       & Rotation(b, 0x88, is3D, out turn) & Point(b, is3D ? 0xA8 : 0x90, is3D, out center)
                    ? new DgnConic(a1, a2, turn, center, start, sweep)
                    : DgnDamaged.Instance;
            case DgnType.Text:
                return Text(whole, b, h);
            case DgnType.BSplineCurve:
                // The bits are not those of V7: 0x80 says rational here, and in 9,077 curves of real files exactly the 2,262 with weights have it, and closed is the bit behind them.
                return Fits(b, 0x6C, 12)
                    ? new DgnSpline((b[0x6C] & 15) + 2, (b[0x6C] & 0x80) != 0, (b[0x6D] & 1) != 0, (int)Math.Min(U32(b, 0x74), int.MaxValue))
                    : DgnDamaged.Instance;
            case DgnType.Knots or DgnType.Weights:
            {
                var values = new double[Math.Max(0, b.Length - 0x20) / 8];
                for (var i = 0; i < values.Length; i++)
                {
                    F64(b, 0x20 + 8 * i, out values[i]);
                }

                return new DgnScalars(values);
            }

            case DgnType.Dimension when !h.IsHeader:
                return DgnDimension.ParseV8(b, is3D, EncodingOf(whole[h.Attributes..]));
            case DgnType.Cone:
                return DgnCone.ParseV8(b);
            case DgnType.Extended when IsEmpty(b):
                return DgnNothing.Instance;
            case DgnType.Tag:
                return Tag(whole, b, h);
            case DgnType.TextNode or DgnType.ComplexChain or DgnType.ComplexShape or DgnType.Surface or DgnType.Solid or DgnType.BSplineSurface:
                return new DgnGroup();
            default:
                return null;
        }
    }

    /// <summary>Whether the stored range is all zeros: such an extended element holds an application's data and nothing to see.</summary>
    private static bool IsEmpty(ReadOnlySpan<byte> b) => b[0x38..Math.Min(b.Length, HeaderLength)].IndexOfAnyExcept((byte)0) < 0;

    /// <summary>Whether application data (type 38) is a solid or surface body: a Parasolid transmit stream.</summary>
    public static bool IsBody(ReadOnlySpan<byte> b) => b.Length > 0x3C && b[0x28..0x30].SequenceEqual("rtSdpeRB"u8);

    private static bool Rotation(ReadOnlySpan<byte> b, int at, bool is3D, out DgnMatrix matrix)
    {
        matrix = DgnMatrix.Identity;
        if (!is3D)
        {
            var ok = F64(b, at, out var angle);
            matrix = DgnMatrix.Angle(angle);
            return ok;
        }

        if (F64(b, at, out var w) & F64(b, at + 8, out var x) & F64(b, at + 16, out var y) & F64(b, at + 24, out var z))
        {
            matrix = DgnMatrix.Quaternion(w, x, y, z);
            return true;
        }

        return false;
    }

    private static DgnBody Points(ReadOnlySpan<byte> b, bool is3D, int min)
    {
        var size = is3D ? 24 : 16;
        var count = U32(b, HeaderLength);
        if (count < min || 0x70 + (long)count * size > b.Length)
        {
            return DgnDamaged.Instance;
        }

        var points = new V3[count];
        for (var i = 0; i < points.Length; i++)
        {
            if (!Point(b, 0x70 + i * size, is3D, out points[i]))
            {
                return DgnDamaged.Instance;
            }
        }

        return new DgnPoints(points);
    }

    private DgnBody Cell(ReadOnlySpan<byte> whole, ReadOnlySpan<byte> b, in DgnHeader h)
    {
        var name = DgnLinkages.String(whole[h.Attributes..], 1, _encoding);
        if (h.Type == DgnType.Cell)
        {
            return new DgnGroup(name);
        }

        // Definitions are stored in the 3D form even when their flag says 2D, so the size decides.
        var is3D = b.Length >= 0x100;
        if (!is3D && b.Length < 0xC0 || !Point(b, is3D ? 0xE8 : 0xB0, is3D, out var origin))
        {
            return DgnDamaged.Instance;
        }

        Span<double> m = stackalloc double[9];
        for (var i = 0; i < (is3D ? 9 : 4); i++)
        {
            if (!F64(b, (is3D ? 0xA0 : 0x90) + 8 * i, out m[i]))
            {
                return DgnDamaged.Instance;
            }
        }

        var matrix = is3D ? new DgnMatrix(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8]) : new DgnMatrix(m[0], m[1], 0, m[2], m[3], 0, 0, 0, 1);
        return new DgnSharedCell(name, matrix, origin);
    }

    private Encoding EncodingOf(ReadOnlySpan<byte> attributes) => DgnText.ForCodePage(DgnLinkages.CodePage(attributes)) ?? _encoding;

    private DgnBody Text(ReadOnlySpan<byte> whole, ReadOnlySpan<byte> b, in DgnHeader h)
    {
        var textAt = h.Is3D ? 0xCA : 0xAA;
        var length = U16(b, 0x6E);
        if (!(F64(b, 0x70, out var width) & F64(b, 0x78, out var height) & Rotation(b, 0x90, h.Is3D, out var rotation) & Point(b, h.Is3D ? 0xB0 : 0x98, h.Is3D, out var origin))
            || !Fits(whole, textAt, length))
        {
            return DgnDamaged.Instance;
        }

        var text = DgnText.Decode(whole.Slice(textAt, length), EncodingOf(whole[h.Attributes..]));
        F64(b, 0x80, out var measured);
        if (!(measured > 0))
        {
            // Not measured by the writer: the range gives the length of unrotated text, unless property 0x1000 says it is no text box.
            var low = unchecked((long)U64(b, 0x38));
            var span = unchecked((long)U64(b, 0x50));
            measured = (h.Properties & 0x1000) == 0 && text.Length > 0 && span > 0 && Math.Abs(low - origin.X) <= 1
                       && Math.Abs(rotation.M0 - 1) + Math.Abs(rotation.M4 - 1) + Math.Abs(rotation.M8 - 1) < 1e-9 ? span : 0;
        }

        return new DgnTextBody(text, U32(b, 0x68), U16(b, 0x6C), width * TextUnit, height * TextUnit, rotation, origin, measured);
    }

    private DgnBody Tag(ReadOnlySpan<byte> whole, ReadOnlySpan<byte> b, in DgnHeader h)
    {
        var length = U32(b, 0x138);
        if (!Fits(b, 0x138, 4) || !Fits(whole, 0x140, length))
        {
            return DgnDamaged.Instance;
        }

        var raw = whole.Slice(0x140, (int)length);
        var type = U16(b, 0xD2);
        var value = type switch
        {
            1 => DgnText.Decode(raw, EncodingOf(whole[h.Attributes..])),
            3 when raw.Length >= 4 => ((int)U32(raw, 0)).ToString(CultureInfo.InvariantCulture),
            4 when F64(raw, 0, out var d) => d.ToString("R", CultureInfo.InvariantCulture),
            _ => null,
        };
        Point(b, 0xA0, true, out var origin);
        Point(b, 0xB8, true, out var offset);
        F64(b, 0xF0, out var width);
        F64(b, 0xF8, out var height);
        F64(b, 0x100, out var q0);
        F64(b, 0x108, out var q1);
        F64(b, 0x110, out var q2);
        F64(b, 0x118, out var q3);

        // A 2D tag stores an angle, unless its writer stored a quaternion all the same, which an angle followed by zeros cannot look like.
        var quaternion = h.Is3D || (q0, q1, q2, q3) == (-1, 0, 0, 0) || q1 == 0 && q2 == 0 && q3 != 0 && Math.Abs(q0 * q0 + q3 * q3 - 1) < 1e-9;
        return new DgnTag(DgnLinkages.Dependency(whole[h.Attributes..], DgnLinkages.TagSetDependency), U16(b, 0xD0), value, type == 1, U32(b, 0x12C), U16(b, 0x130),
            width * TextUnit, height * TextUnit, quaternion ? DgnMatrix.Quaternion(q0, q1, q2, q3) : DgnMatrix.Angle(q0), origin + offset);
    }
}
