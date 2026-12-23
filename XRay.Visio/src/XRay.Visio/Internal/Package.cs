using System.IO.Compression;
using System.Xml;

namespace XRay.Visio.Internal;

internal readonly record struct Relationship(string Id, string Type, string Target, bool IsExternal)
{
    /// <summary>The last word of the type, which is the same in the transitional and strict forms.</summary>
    public string Kind => Type[(Type.LastIndexOf('/') + 1)..];
}

/// <summary>An OPC package (ECMA-376 part 2): parts and the relationships between them.</summary>
internal sealed class Package : IDisposable
{
    private readonly ZipArchive _zip;
    private readonly ReadContext _context;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]?> _binaries = new(StringComparer.OrdinalIgnoreCase);

    public Package(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        try
        {
            _zip = new ZipArchive(new MemoryStream(data.ToArray(), writable: false), ZipArchiveMode.Read);
            foreach (var entry in _zip.Entries)
            {
                _entries.TryAdd(Normalize(entry.FullName), entry);
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or NotSupportedException or OverflowException)
        {
            throw new VisioFormatException("The package is damaged: it is not a readable ZIP file.", e);
        }
    }

    public static XmlReaderSettings XmlSettings { get; } = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersFromEntities = 1024,
        CloseInput = true,
        CheckCharacters = false,
    };

    public bool Contains(string part) => _entries.ContainsKey(Normalize(part));

    public string? FirstPart(Func<string, bool> predicate) => _entries.Keys.FirstOrDefault(predicate);

    /// <summary>The bytes of a part; null, with a warning, when it is missing or damaged.</summary>
    public byte[]? ReadBytes(string part)
    {
        if (!_entries.TryGetValue(Normalize(part), out var entry))
        {
            _context.Warn($"The part {part} is missing.");
            return null;
        }

        using var output = new MemoryStream();
        try
        {
            using var input = entry.Open();
            var block = new byte[81920];
            int read;
            while ((read = input.Read(block, 0, block.Length)) > 0)
            {
                _context.CountBytes(read);
                if (output.Length + read > _context.Options.MaxPartSize)
                {
                    throw new VisioFormatException($"The part {part} expands to more than VisioLoadOptions.MaxPartSize allows.");
                }

                output.Write(block, 0, read);
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
        {
            // What came before the damage is kept: the XML reader stops where the text does.
            _context.Warn($"The part {part} is damaged.");
        }

        return output.Length == 0 ? null : output.ToArray();
    }

    /// <summary>As <see cref="ReadBytes"/>, reading a part that several shapes use once.</summary>
    public byte[]? ReadShared(string part)
    {
        if (!_binaries.TryGetValue(part, out var data))
        {
            _binaries[part] = data = ReadBytes(part);
        }

        return data;
    }

    /// <summary>Runs an action over a part's XML. Damaged XML ends the action with a warning; what was read before stays.</summary>
    /// <returns>False when the part is missing.</returns>
    public bool ReadXml(string part, Action<XmlReader> action)
    {
        if (ReadBytes(part) is not { } bytes)
        {
            return false;
        }

        XmlGuard(_context, part, () =>
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes, writable: false), XmlSettings);
            action(reader);
        });
        return true;
    }

    public static void XmlGuard(ReadContext context, string part, Action action)
    {
        try
        {
            action();
        }
        catch (XmlException e)
        {
            context.Warn($"The XML of {part} is damaged at line {e.LineNumber}.");
        }
        catch (Exception e) when (e is System.Text.DecoderFallbackException or ArgumentException or InvalidOperationException or IOException)
        {
            context.Warn($"The XML of {part} is damaged.");
        }
    }

    /// <summary>The relationships of a part; those of the package when the part is empty.</summary>
    public List<Relationship> Relationships(string part)
    {
        part = Normalize(part);
        var slash = part.LastIndexOf('/');
        var folder = slash < 0 ? "" : part[..(slash + 1)];
        var name = $"{folder}_rels/{part[(slash + 1)..]}.rels";
        var result = new List<Relationship>();
        if (!Contains(name))
        {
            return result;
        }

        ReadXml(name, reader =>
        {
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && result.Count < 1_000_000)
                {
                    var target = reader.GetAttribute("Target") ?? "";
                    var external = reader.GetAttribute("TargetMode") == "External";
                    result.Add(new Relationship(reader.GetAttribute("Id") ?? "", reader.GetAttribute("Type") ?? "", external ? target : Resolve(folder, target), external));
                }
            }
        });
        return result;
    }

    public void Dispose() => _zip.Dispose();

    private static string Normalize(string part) => part.Replace('\\', '/').TrimStart('/');

    private static string Resolve(string folder, string target)
    {
        target = target.Replace('\\', '/');
        var hash = target.IndexOf('#', StringComparison.Ordinal);
        target = hash < 0 ? target : target[..hash];
        var stack = new List<string>();
        foreach (var piece in (target.StartsWith('/') ? target : folder + target).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (piece == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
            }
            else if (piece != ".")
            {
                stack.Add(piece);
            }
        }

        return string.Join('/', stack);
    }
}
