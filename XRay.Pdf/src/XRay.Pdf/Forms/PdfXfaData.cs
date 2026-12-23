using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Forms;

/// <summary>
/// The data of an XFA form: the <c>xfa:data</c> element of its <c>datasets</c> packet, read and written as XML data only. Nothing is
/// laid out, scripted or rendered.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 Annex K and §12.7.3, Table 224 (<c>XFA</c>); XFA 3.3 (Adobe), "Data Model" (the data DOM: data groups and data values)
/// and "Scripting Object Model" (the dotted names with <c>[n]</c> occurrence indices used here as paths). A path names elements
/// below <c>xfa:data</c> by local name, joined by <c>.</c>, each with an optional zero-based occurrence index among siblings of the
/// same name: <c>form1.customer.name</c>, <c>form1.item[2].price</c>.
/// </para>
/// <para>
/// The XML is a parsed copy, not a live view, because it is not a PDF object; every <see cref="SetValue"/> commits to
/// the packet's stream at once, so the stream stays the truth. Only the bytes of the changed values are rewritten: the rest of the
/// packet (the <c>dataDescription</c>, comments, white-space, attribute order, namespace declarations, and in a single-stream XFA
/// entry every other packet) keeps its bytes, and the stream keeps its object number and filters. The XML is read with X-Ray.Pdf's
/// own reader, without <c>System.Xml</c>; a document type declaration is refused, so no entity is expanded. The packet must be
/// UTF-8.
/// </para>
/// <para>
/// A data value written as rich text (XFA 3.3 "Rich Text": a value whose content is XHTML) is not a value here: it is left out of
/// <see cref="Paths"/>, <see cref="GetValue"/> returns <see langword="null"/> for it and <see cref="SetValue"/> refuses it. Setting
/// a value is a mutation: do not call it while another thread reads the document.
/// </para>
/// </remarks>
public sealed class PdfXfaData
{
    private const string XfaDataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";
    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly PdfDocument? _document;
    private readonly CosStream? _stream;
    private readonly bool _byteOrderMark;
    private XfaText _text;
    private XmpXmlElement _data;

    private PdfXfaData(PdfDocument? document, CosStream? stream, bool byteOrderMark, XfaText text, XmpXmlElement data)
    {
        _document = document;
        _stream = stream;
        _byteOrderMark = byteOrderMark;
        _text = text;
        _data = data;
    }

    /// <summary>Gets the path of every data value, in document order.</summary>
    /// <remarks>
    /// XFA 3.3 "Data Model": an element below <c>xfa:data</c> with no child elements is a data value, unless it is marked
    /// <c>xfa:dataNode="dataGroup"</c>. An index is written only when siblings share the name: <c>item[0]</c>, <c>item[1]</c>.
    /// </remarks>
    public IReadOnlyList<string> Paths
    {
        get
        {
            var paths = new List<string>();
            AddPaths(_data, string.Empty, paths);
            return paths;
        }
    }

    /// <summary>Gets the text of a data value.</summary>
    /// <param name="path">The value's path below <c>xfa:data</c>, such as <c>form1.customer.name</c> or <c>form1.item[1].price</c>.</param>
    /// <returns>The value's character data (references resolved); <see langword="null"/> when there is no such element or it is a data group or rich text.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is not a dotted path of names with optional <c>[n]</c> indices.</exception>
    /// <remarks>XFA 3.3 "Data Model" and "Scripting Object Model".</remarks>
    public string? GetValue(string path)
    {
        List<(string Name, int Index)> segments = ParsePath(path);
        XmpXmlElement? element = Find(_data, segments, segments.Count);
        return element is null || element.Children.Count > 0 ? null : element.Text;
    }

    /// <summary>
    /// Sets the text of a data value and writes the packet's stream; a missing value is created as the last child of the same name
    /// in its data group, which must exist.
    /// </summary>
    /// <param name="path">The value's path below <c>xfa:data</c>; to create a value, its index is the number of siblings of that name.</param>
    /// <param name="value">The text; <see langword="null"/> or empty for an empty value.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="path"/> is malformed, its data group does not exist, its index is beyond the next new occurrence, a name is
    /// not an XML name, or <paramref name="value"/> holds a character XML does not allow.
    /// </exception>
    /// <exception cref="InvalidOperationException">The path names a data group or a rich text value.</exception>
    /// <remarks>
    /// XFA 3.3 "Data Model". The text is escaped (<c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, and a carriage return as a character
    /// reference). A value equal to the current one writes nothing, so the packet keeps its bytes.
    /// </remarks>
    public void SetValue(string path, string? value)
    {
        List<(string Name, int Index)> segments = ParsePath(path);
        CheckText(value ?? string.Empty, nameof(value));
        var plan = new XfaDataEditPlan(this);
        string? problem = plan.Set(segments, value ?? string.Empty);
        if (problem is not null)
        {
            throw problem.StartsWith('!') ? new InvalidOperationException(problem[1..]) : new ArgumentException(problem, nameof(path));
        }

        Commit(plan);
    }

    /// <summary>Gets the <c>xfa:data</c> element.</summary>
    internal XmpXmlElement DataElement => _data;

    /// <summary>Reads the data of <paramref name="form"/>'s XFA resource; <see langword="null"/> when it has no <c>datasets</c> packet with an <c>xfa:data</c> element or the packet is not well-formed (with an <c>XfaDatasetsInvalid</c> warning).</summary>
    internal static PdfXfaData? Read(PdfAcroForm owner, PdfXfaForm form)
    {
        IReadOnlyList<PdfXfaPacket> packets = form.Packets;
        PdfXfaPacket? packet = form.Value is CosStream
            ? (packets.Count > 0 ? packets[0] : null)
            : packets.FirstOrDefault(candidate => candidate.Name == "datasets");
        if (packet is null)
        {
            return null;
        }

        ReadOnlyMemory<byte> bytes = owner.Document.DecodeStream(packet.Stream);
        PdfXfaData? data = Parse(owner.Document, packet.Stream, bytes.Span, out string? error);
        if (error is not null)
        {
            owner.Report(
                FormDiagnostics.XfaDatasetsInvalid,
                $"The XFA datasets packet is not well-formed UTF-8 XML ({error}); it is kept unchanged and its data is not read.");
        }

        return data;
    }

    /// <summary>Parses XFA packet bytes for their <c>xfa:datasets</c>/<c>xfa:data</c> element.</summary>
    /// <param name="document">The document the stream belongs to, or <see langword="null"/> for a copy that cannot be written (the fuzz target).</param>
    /// <param name="stream">The packet's stream, or <see langword="null"/>.</param>
    /// <param name="bytes">The decoded packet.</param>
    /// <param name="error">Why the packet cannot be read, or <see langword="null"/>.</param>
    /// <returns>The data, or <see langword="null"/>.</returns>
    internal static PdfXfaData? Parse(PdfDocument? document, CosStream? stream, ReadOnlySpan<byte> bytes, out string? error)
    {
        bool byteOrderMark = bytes.StartsWith("\xEF\xBB\xBF"u8);
        string original;
        try
        {
            original = StrictUtf8.GetString(byteOrderMark ? bytes[3..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            error = "the bytes are not UTF-8";
            return null;
        }

        XmpXmlElement? data = ReadData(original, out XfaText text, out error);
        return data is null ? null : new PdfXfaData(document, stream, byteOrderMark, text, data);
    }

    /// <summary>Whether <paramref name="element"/> is a rich text value: XHTML content (XFA 3.3 "Rich Text").</summary>
    internal static bool IsRichText(XmpXmlElement element) => element.Children.Any(child => child.NamespaceName == XhtmlNamespace);

    /// <summary>Returns the element at the first <paramref name="count"/> segments below <paramref name="root"/>, or <see langword="null"/>.</summary>
    internal static XmpXmlElement? Find(XmpXmlElement root, List<(string Name, int Index)> segments, int count)
    {
        XmpXmlElement? current = root;
        for (int i = 0; i < count && current is not null; i++)
        {
            if (IsRichText(current))
            {
                return null;
            }

            current = Child(current, segments[i].Name, segments[i].Index);
        }

        return current is not null && IsRichText(current) ? null : current;
    }

    /// <summary>Returns the <paramref name="index"/>th child named <paramref name="name"/>, or <see langword="null"/>.</summary>
    internal static XmpXmlElement? Child(XmpXmlElement parent, string name, int index)
    {
        foreach (XmpXmlElement child in parent.Children)
        {
            if (child.LocalName == name && index-- == 0)
            {
                return child;
            }
        }

        return null;
    }

    /// <summary>Parses a dotted path of names with optional <c>[n]</c> indices.</summary>
    internal static List<(string Name, int Index)> ParsePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return TryParsePath(path, out List<(string Name, int Index)>? segments)
            ? segments
            : throw new ArgumentException($"'{path}' is not a dotted path of names with optional [n] indices, such as form1.item[1].price.", nameof(path));
    }

    /// <summary>Parses a dotted path of names with optional <c>[n]</c> indices; <see langword="false"/> when it is not one.</summary>
    internal static bool TryParsePath(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out List<(string Name, int Index)>? segments)
    {
        segments = [];
        foreach (string part in path.Split('.'))
        {
            string name = part;
            int index = 0;
            int open = part.IndexOf('[', StringComparison.Ordinal);
            if (open >= 0)
            {
                if (!part.EndsWith(']')
                    || !int.TryParse(part.AsSpan(open + 1, part.Length - open - 2), NumberStyles.None, CultureInfo.InvariantCulture, out index))
                {
                    segments = null;
                    return false;
                }

                name = part[..open];
            }

            if (!IsName(name))
            {
                segments = null;
                return false;
            }

            segments.Add((name, index));
        }

        return true;
    }

    /// <summary>Whether <paramref name="name"/> is an XML name without a colon (an NCName).</summary>
    internal static bool IsName(string name)
    {
        if (name.Length == 0 || !XmpXmlNames.IsStartChar(name[0]) || name[0] == ':')
        {
            return false;
        }

        foreach (char c in name)
        {
            if (c == ':' || !XmpXmlNames.IsNameChar(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Applies <paramref name="plan"/> to the packet, writes the stream, and reads the data again.</summary>
    internal void Commit(XfaDataEditPlan plan)
    {
        List<(int Start, int End, string Text)> edits = plan.Edits();
        if (edits.Count == 0)
        {
            return;
        }

        var builder = new StringBuilder(_text.Original.Length + 64);
        int position = 0;
        int last = 0;
        foreach ((int start, int end, string text) in edits)
        {
            if (start < last)
            {
                throw new InvalidOperationException("Two planned edits of the XFA data overlap.");
            }

            last = end;
            int originalStart = _text.ToOriginal(start);
            _ = builder.Append(_text.Original, position, originalStart - position).Append(text);
            position = _text.ToOriginal(end);
        }

        _ = builder.Append(_text.Original, position, _text.Original.Length - position);
        string original = builder.ToString();
        XmpXmlElement data = ReadData(original, out XfaText edited, out string? error)
            ?? throw new InvalidOperationException($"The edited XFA datasets packet does not read again ({error}).");
        if (_document is not null && _stream is not null)
        {
            byte[] bytes = new byte[(_byteOrderMark ? 3 : 0) + Encoding.UTF8.GetByteCount(original)];
            if (_byteOrderMark)
            {
                "\xEF\xBB\xBF"u8.CopyTo(bytes);
            }

            _ = Encoding.UTF8.GetBytes(original, bytes.AsSpan(_byteOrderMark ? 3 : 0));
            _document.EncodeStream(_stream, bytes);
        }

        _text = edited;
        _data = data;
    }

    /// <summary>Checks that <paramref name="value"/> holds only characters XML allows (XML 1.0 §2.2).</summary>
    internal static void CheckText(string value, string parameter)
    {
        if (!IsText(value))
        {
            throw new ArgumentException("The text holds a character XML does not allow (XML 1.0 §2.2).", parameter);
        }
    }

    /// <summary>Whether <paramref name="value"/> holds only characters XML allows (XML 1.0 §2.2).</summary>
    internal static bool IsText(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            if (!(c is '\t' or '\n' or '\r' or (>= ' ' and < '\uD800') or (>= '' and <= '�')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Escapes character data: <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, and a carriage return as <c>&amp;#xD;</c> so it survives line-end normalization.</summary>
    internal static string Escape(string value)
    {
        if (value.AsSpan().IndexOfAny("&<>\r") < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 16);
        foreach (char c in value)
        {
            _ = c switch
            {
                '&' => builder.Append("&amp;"),
                '<' => builder.Append("&lt;"),
                '>' => builder.Append("&gt;"),
                '\r' => builder.Append("&#xD;"),
                _ => builder.Append(c),
            };
        }

        return builder.ToString();
    }

    private static XmpXmlElement? ReadData(string original, out XfaText text, out string? error)
    {
        text = XfaText.Create(original);
        XmpXmlElement? datasets = XmpXmlReader.ReadElement(text.Normalized, text.Normalized.Length, XfaDataNamespace, "datasets", out error);
        return datasets?.Element(XfaDataNamespace, "data");
    }

    private static void AddPaths(XmpXmlElement group, string prefix, List<string> paths)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XmpXmlElement child in group.Children)
        {
            int index = seen.TryGetValue(child.LocalName, out int count) ? count : 0;
            seen[child.LocalName] = index + 1;
            bool shared = index > 0 || group.Children.Count(other => other.LocalName == child.LocalName) > 1;
            string path = $"{prefix}{child.LocalName}{(shared ? $"[{index.ToString(CultureInfo.InvariantCulture)}]" : string.Empty)}";
            if (IsRichText(child))
            {
                continue;
            }

            if (child.Children.Count > 0)
            {
                AddPaths(child, path + ".", paths);
            }
            else if (child.Attribute(XfaDataNamespace, "dataNode")?.Value != "dataGroup")
            {
                paths.Add(path);
            }
        }
    }
}

/// <summary>
/// The text of an XFA packet: as decoded, and with its line ends normalized (XML 1.0 §2.11), which is what the reader's positions
/// count in, with the map between the two so an edit keeps every other byte.
/// </summary>
internal sealed class XfaText
{
    private readonly int[]? _map;

    private XfaText(string original, string normalized, int[]? map)
    {
        Original = original;
        Normalized = normalized;
        _map = map;
    }

    /// <summary>Gets the text as decoded.</summary>
    public string Original { get; }

    /// <summary>Gets the text with line ends normalized.</summary>
    public string Normalized { get; }

    /// <summary>Creates the two texts and their map.</summary>
    public static XfaText Create(string original)
    {
        if (!original.Contains('\r', StringComparison.Ordinal))
        {
            return new XfaText(original, original, null);
        }

        var builder = new StringBuilder(original.Length);
        var map = new List<int>(original.Length + 1);
        for (int i = 0; i < original.Length; i++)
        {
            map.Add(i);
            char c = original[i];
            if (c == '\r')
            {
                _ = builder.Append('\n');
                if (i + 1 < original.Length && original[i + 1] == '\n')
                {
                    i++;
                }
            }
            else
            {
                _ = builder.Append(c);
            }
        }

        map.Add(original.Length);
        return new XfaText(original, builder.ToString(), [.. map]);
    }

    /// <summary>Returns the position in <see cref="Original"/> of a position in <see cref="Normalized"/>.</summary>
    public int ToOriginal(int position) => _map is null ? position : _map[position];
}

/// <summary>
/// Edits planned against one reading of the data: value replacements and new values, merged so several can be applied in one write
/// (<see cref="PdfAcroForm.SynchronizeXfaData"/>).
/// </summary>
internal sealed class XfaDataEditPlan(PdfXfaData data)
{
    private readonly Dictionary<XmpXmlElement, string> _values = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(XmpXmlElement Parent, string Name), List<string>> _created = [];

    /// <summary>Plans setting the value at <paramref name="segments"/>; returns why it cannot be set (prefixed with <c>!</c> for a wrong kind of node), or <see langword="null"/>.</summary>
    public string? Set(List<(string Name, int Index)> segments, string value)
    {
        XmpXmlElement root = data.DataElement;
        XmpXmlElement? parent = PdfXfaData.Find(root, segments, segments.Count - 1);
        string path = string.Join('.', segments.Select(segment => $"{segment.Name}[{segment.Index.ToString(CultureInfo.InvariantCulture)}]"));
        if (parent is null)
        {
            return $"The data group of {path} does not exist.";
        }

        (string name, int index) = segments[^1];
        XmpXmlElement? element = PdfXfaData.Child(parent, name, index);
        if (element is not null)
        {
            if (PdfXfaData.IsRichText(element))
            {
                return $"!{path} is a rich text value, which is not set.";
            }

            if (element.Children.Count > 0 || _created.Keys.Any(key => ReferenceEquals(key.Parent, element)))
            {
                return $"!{path} is a data group, not a data value.";
            }

            _values[element] = value;
            return null;
        }

        if (_values.ContainsKey(parent) || (parent.Children.Count == 0 && !string.IsNullOrWhiteSpace(parent.Text)))
        {
            return $"!The parent of {path} is a data value, not a data group.";
        }

        int existing = parent.Children.Count(child => child.LocalName == name);
        List<string> created = _created.TryGetValue((parent, name), out List<string>? list) ? list : _created[(parent, name)] = [];
        int newIndex = index - existing;
        if (newIndex < 0 || newIndex > created.Count)
        {
            return $"{path} is beyond the next new occurrence, {name}[{(existing + created.Count).ToString(CultureInfo.InvariantCulture)}].";
        }

        if (newIndex == created.Count)
        {
            created.Add(value);
        }
        else
        {
            created[newIndex] = value;
        }

        return null;
    }

    /// <summary>Returns the planned edits as non-overlapping replacements in normalized-text positions, in order.</summary>
    public List<(int Start, int End, string Text)> Edits()
    {
        var edits = new List<(int Start, int End, string Text)>();
        foreach ((XmpXmlElement element, string value) in _values)
        {
            if (element.Text == value)
            {
                continue;
            }

            string escaped = PdfXfaData.Escape(value);
            if (element.IsEmptyElementTag)
            {
                edits.Add((element.TagStart, element.End, $"{OpenTag(element)}{escaped}</{QualifiedName(element)}>"));
            }
            else
            {
                edits.Add((element.ContentStart, element.ContentEnd, escaped));
            }
        }

        // New values: after the last sibling of the same name, else at the end of the group; an empty group tag is opened.
        var insertions = new Dictionary<int, StringBuilder>();
        var opened = new Dictionary<XmpXmlElement, StringBuilder>(ReferenceEqualityComparer.Instance);
        foreach (((XmpXmlElement parent, string name), List<string> values) in _created)
        {
            if (values.Count == 0)
            {
                continue;
            }

            XmpXmlElement? sibling = parent.Children.LastOrDefault(child => child.LocalName == name);
            StringBuilder markup;
            if (sibling is not null)
            {
                markup = insertions.TryGetValue(sibling.End, out StringBuilder? at) ? at : insertions[sibling.End] = new StringBuilder();
            }
            else if (parent.IsEmptyElementTag)
            {
                markup = opened.TryGetValue(parent, out StringBuilder? at) ? at : opened[parent] = new StringBuilder();
            }
            else
            {
                markup = insertions.TryGetValue(parent.ContentEnd, out StringBuilder? at) ? at : insertions[parent.ContentEnd] = new StringBuilder();
            }

            string qualified = sibling is null ? name : QualifiedName(sibling);
            foreach (string value in values)
            {
                _ = value.Length == 0
                    ? markup.Append('<').Append(qualified).Append("/>")
                    : markup.Append('<').Append(qualified).Append('>').Append(PdfXfaData.Escape(value)).Append("</").Append(qualified).Append('>');
            }
        }

        foreach ((int position, StringBuilder markup) in insertions)
        {
            edits.Add((position, position, markup.ToString()));
        }

        foreach ((XmpXmlElement parent, StringBuilder markup) in opened)
        {
            edits.Add((parent.TagStart, parent.End, $"{OpenTag(parent)}{markup}</{QualifiedName(parent)}>"));
        }

        // A replaced empty element tag and an insertion just after it touch but do not overlap; equal starts keep insertion last.
        edits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : (b.End - b.Start).CompareTo(a.End - a.Start));
        return edits;
    }

    /// <summary>The start tag of an empty-element tag, opened: <c>&lt;a x="1"/&gt;</c> becomes <c>&lt;a x="1"&gt;</c>.</summary>
    private static string OpenTag(XmpXmlElement element)
    {
        ReadOnlySpan<char> tag = element.Source.AsSpan(element.TagStart, element.StartTagEnd - element.TagStart);
        return string.Concat(tag[..^2].TrimEnd(" \t\n"), ">");
    }

    /// <summary>The element's name as written in its start tag, prefix included.</summary>
    private static string QualifiedName(XmpXmlElement element)
    {
        ReadOnlySpan<char> tag = element.Source.AsSpan(element.TagStart + 1, element.StartTagEnd - element.TagStart - 1);
        int end = tag.IndexOfAny(" \t\n/>");
        return tag[..end].ToString();
    }
}
