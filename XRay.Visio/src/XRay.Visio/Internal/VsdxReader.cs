using System.Globalization;
using System.Xml;

namespace XRay.Visio.Internal;

/// <summary>Reads the parts of an XML drawing (.vsdx and its relatives, [MS-VSDX]) into <see cref="DrawingData"/>.</summary>
internal sealed class VsdxReader(Package package, ReadContext context)
{
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string StrictRelationshipNamespace = "http://purl.oclc.org/ooxml/officeDocument/relationships";

    private readonly DrawingData _data = new();

    public DrawingData Read(string documentPart)
    {
        var relationships = package.Relationships(documentPart);
        Sheet? documentSheet = null;
        if (!package.ReadXml(documentPart, reader => documentSheet = ReadDocument(reader)))
        {
            throw new VisioFormatException("The main part of the drawing is missing or damaged.");
        }

        foreach (var theme in relationships.Where(r => r is { Kind: "theme", IsExternal: false }).Take(64))
        {
            package.ReadXml(theme.Target, reader => _data.Themes.Add(Theme.Read(reader)));
        }

        foreach (var masters in relationships.Where(r => r is { Kind: "masters", IsExternal: false }))
        {
            ReadPages(masters.Target, "Master", page => _data.Masters.TryAdd(page.Id, page));
        }

        foreach (var pages in relationships.Where(r => r is { Kind: "pages", IsExternal: false }))
        {
            ReadPages(pages.Target, "Page", _data.Pages.Add);
        }

        foreach (var comments in relationships.Where(r => r is { Kind: "comments", IsExternal: false }))
        {
            package.ReadXml(comments.Target, ReadComments);
        }

        _data.HasMacros = relationships.Any(r => r.Kind == "vbaProject");
        AddAnnotations(_data, documentSheet);
        return _data;
    }

    /// <summary>Comments of Visio 2010 and before: rows of the page sheet, their authors rows of the document sheet.</summary>
    public static void AddAnnotations(DrawingData data, Sheet? documentSheet)
    {
        foreach (var page in data.Pages)
        {
            if (page.Find("Annotation") is not { } section)
            {
                continue;
            }

            foreach (var row in section.Rows)
            {
                var text = row["Comment"]?.Text;
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var reviewer = (int)(row["ReviewerID"]?.Number is { } id && !double.IsNaN(id) ? id : -1);
                var author = documentSheet?.Find("Reviewer")?.Rows.FirstOrDefault(r => r["ReviewerID"]?.Number == reviewer || (r["ReviewerID"] is null && r.Index == reviewer));
                data.Comments.Add(new CommentData(page.Id, null, author?["Name"]?.Text ?? "", ParseDate(row["Date"]), text));
            }
        }
    }

    /// <summary>A date is written as days since 30 December 1899, or as text.</summary>
    public static DateTimeOffset? ParseDate(Cell? cell)
    {
        if (cell is null)
        {
            return null;
        }

        if (!double.IsNaN(cell.Number))
        {
            return cell.Number is > 1 and < 2_900_000 ? new DateTimeOffset(DateTime.FromOADate(cell.Number), TimeSpan.Zero) : null;
        }

        return DateTimeOffset.TryParse(cell.Text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }

    private Sheet? ReadDocument(XmlReader reader)
    {
        Sheet? documentSheet = null;
        ForEachElement(reader, () =>
        {
            switch (reader.LocalName)
            {
                case "ColorEntry":
                    if (Integer(reader, "IX") is { } index && Rgba.ParseHex(reader.GetAttribute("RGB")) is { } colour && _data.Colours.Count < 100_000)
                    {
                        _data.Colours[index] = colour;
                    }

                    break;
                case "FaceName":
                    if (Integer(reader, "ID") is { } font && (reader.GetAttribute("NameU") ?? reader.GetAttribute("Name")) is { } name && _data.Fonts.Count < 100_000)
                    {
                        _data.Fonts[font] = name;
                    }

                    break;
                case "StyleSheet":
                    var style = new Sheet();
                    ReadSheetAttributes(reader, style);
                    ReadSheet(reader, style, null, 0);
                    _data.Styles.TryAdd(style.Id, style);
                    return true;
                case "DocumentSheet":
                    documentSheet = new Sheet();
                    ReadSheet(reader, documentSheet, null, 0);
                    return true;
            }

            return false;
        });

        return documentSheet;
    }

    /// <summary>Reads pages.xml or masters.xml, and the part with the shapes of each entry.</summary>
    private void ReadPages(string part, string element, Action<PageSheet> add)
    {
        var relationships = new Dictionary<string, Relationship>(StringComparer.Ordinal);
        foreach (var relationship in package.Relationships(part))
        {
            relationships.TryAdd(relationship.Id, relationship);
        }

        var parts = new List<(PageSheet Page, string? Relationship)>();
        package.ReadXml(part, reader =>
        {
            ForEachElement(reader, () =>
            {
                if (reader.LocalName != element)
                {
                    return false;
                }

                context.CountShape();
                var page = new PageSheet
                {
                    IsBackground = Boolean(reader, "Background"),
                    BackPage = Integer(reader, "BackPage"),
                    UniqueId = reader.GetAttribute("UniqueID"),
                    Prompt = reader.GetAttribute("Prompt"),
                    IsHiddenMaster = Boolean(reader, "Hidden"),
                };
                ReadSheetAttributes(reader, page);
                string? id = null;
                ForEachChild(reader, child =>
                {
                    if (child.LocalName == "PageSheet")
                    {
                        page.LineStyle = Integer(child, "LineStyle");
                        page.FillStyle = Integer(child, "FillStyle");
                        page.TextStyle = Integer(child, "TextStyle");
                        ReadSheet(child, page, null, 0);
                    }
                    else
                    {
                        if (child.LocalName == "Rel")
                        {
                            id = RelationshipId(child);
                        }

                        child.Skip();
                    }
                });
                parts.Add((page, id));
                return true;
            });
        });

        // Not nested in the reader above: a damaged page must not end the list of pages.
        foreach (var (page, id) in parts)
        {
            add(page);
            if (id is not null && relationships.TryGetValue(id, out var target) && !target.IsExternal)
            {
                ReadContents(target.Target, page);
            }
            else
            {
                context.Warn($"The {element.ToLowerInvariant()} \"{page.Name ?? page.NameU}\" has no contents.");
            }
        }
    }

    private void ReadContents(string part, PageSheet page)
    {
        var relationships = new Dictionary<string, Relationship>(StringComparer.Ordinal);
        foreach (var relationship in package.Relationships(part))
        {
            relationships.TryAdd(relationship.Id, relationship);
        }

        package.ReadXml(part, reader =>
        {
            ForEachElement(reader, () =>
            {
                if (reader.LocalName == "Shapes")
                {
                    ReadShapes(reader, page.Shapes, relationships, 1);
                    return true;
                }

                if (reader.LocalName == "Connect" && Integer(reader, "FromSheet") is { } from && Integer(reader, "ToSheet") is { } to)
                {
                    context.CountCell();
                    page.Connects.Add((from, reader.GetAttribute("FromCell") ?? "", to, reader.GetAttribute("ToCell")));
                }

                return false;
            });
        });
    }

    private void ReadShapes(XmlReader reader, List<ShapeSheet> shapes, Dictionary<string, Relationship> relationships, int depth) => ForEachChild(reader, child =>
    {
        if (child.LocalName != "Shape")
        {
            child.Skip();
            return;
        }

        if (depth > ReadContext.MaxDepth)
        {
            context.Warn($"Groups nested deeper than {ReadContext.MaxDepth} levels were left out.");
            child.Skip();
            return;
        }

        context.CountShape();
        var shape = new ShapeSheet
        {
            Type = child.GetAttribute("Type"),
            Master = Integer(child, "Master"),
            MasterShape = Integer(child, "MasterShape"),
            IsDeleted = Boolean(child, "Del"),
        };
        ReadSheetAttributes(child, shape);

        // Added first: when the XML ends in the middle of the shape, what was read of it stays.
        shapes.Add(shape);
        ReadSheet(child, shape, relationships, depth);
    });

    private void ReadSheet(XmlReader reader, Sheet sheet, Dictionary<string, Relationship>? relationships, int depth) => ForEachChild(reader, child =>
    {
        switch (child.LocalName)
        {
            case "Cell":
                ReadCell(child, sheet.Cells);
                return;
            case "Section":
                ReadSection(child, sheet);
                return;
            case "Text" when sheet is ShapeSheet shape:
                shape.Text = ReadText(child);
                return;
            case "ForeignData" when sheet is ShapeSheet shape && relationships is not null:
                shape.Foreign = ReadForeign(child, relationships);
                return;
            case "Shapes" when sheet is ShapeSheet shape && relationships is not null:
                ReadShapes(child, shape.Shapes, relationships, depth + 1);
                return;
            default:
                child.Skip();
                return;
        }
    });

    private void ReadCell(XmlReader reader, Dictionary<string, Cell> cells)
    {
        context.CountCell();
        if (reader.GetAttribute("N") is { } name)
        {
            if (reader.GetAttribute("V") is { } value)
            {
                cells[name] = new Cell(value, reader.GetAttribute("F"), reader.GetAttribute("U"));
            }
            else if (reader.GetAttribute("E") is not null || reader.GetAttribute("F") == "No Formula")
            {
                cells[name] = new Cell("", "No Formula");
            }
        }

        reader.Skip();
    }

    private void ReadSection(XmlReader reader, Sheet sheet)
    {
        var section = new Section(reader.GetAttribute("N") ?? "", Integer(reader, "IX") ?? 0) { IsDeleted = Boolean(reader, "Del") };
        sheet.Sections.Add(section);
        ForEachChild(reader, child =>
        {
            if (child.LocalName == "Cell")
            {
                ReadCell(child, section.Cells);
            }
            else if (child.LocalName == "Row")
            {
                context.CountCell();
                var row = new Row(Integer(child, "IX") ?? section.Rows.Count)
                {
                    Name = child.GetAttribute("N") ?? child.GetAttribute("LocalName"),
                    Type = child.GetAttribute("T"),
                    IsDeleted = Boolean(child, "Del"),
                };
                section.Rows.Add(row);
                ForEachChild(child, cell =>
                {
                    if (cell.LocalName == "Cell")
                    {
                        ReadCell(cell, row.Cells);
                    }
                    else
                    {
                        cell.Skip();
                    }
                });
            }
            else
            {
                child.Skip();
            }
        });
    }

    /// <summary>Reads a Text element. A field is written with the text it showed last.</summary>
    private List<TextPiece> ReadText(XmlReader reader) => ReadText(reader, context);

    public static List<TextPiece> ReadText(XmlReader reader, ReadContext context)
    {
        var pieces = new List<TextPiece>();
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return pieces;
        }

        int character = 0, paragraph = 0, tabs = 0;
        var end = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == end))
        {
            context.CountCell();
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.LocalName == "cp":
                    character = Integer(reader, "IX") ?? 0;
                    break;
                case XmlNodeType.Element when reader.LocalName == "pp":
                    paragraph = Integer(reader, "IX") ?? 0;
                    break;
                case XmlNodeType.Element when reader.LocalName == "tp":
                    tabs = Integer(reader, "IX") ?? 0;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    var text = reader.Value.ReplaceLineEndings("\n").Replace('\u2029', '\n');
                    pieces.Add(new TextPiece(text, character, paragraph, tabs));
                    break;
            }
        }

        reader.Read();
        return pieces;
    }

    private ForeignData ReadForeign(XmlReader reader, Dictionary<string, Relationship> relationships)
    {
        string? type = reader.GetAttribute("ForeignType"), compression = reader.GetAttribute("CompressionType");
        byte[]? bytes = null;
        ForEachChild(reader, child =>
        {
            if (child.LocalName == "Rel" && RelationshipId(child) is { } id && relationships.TryGetValue(id, out var relationship))
            {
                bytes = ReadPicture(relationship);
            }

            child.Skip();
        });
        return new ForeignData { Type = type, Compression = compression, Data = bytes };
    }

    /// <summary>The picture a relationship leads to. An embedded object is shown by the picture it is related to in turn.</summary>
    private byte[]? ReadPicture(Relationship relationship)
    {
        if (relationship.IsExternal)
        {
            context.Warn("A picture outside the file was not read.");
            return null;
        }

        if (relationship.Kind == "image")
        {
            var data = package.ReadShared(relationship.Target);
            if (data is not null && ImageData.Sniff(data) != ImageKind.Unknown)
            {
                return data;
            }
        }

        foreach (var fallback in package.Relationships(relationship.Target))
        {
            if (fallback is { Kind: "image", IsExternal: false })
            {
                return package.ReadShared(fallback.Target);
            }
        }

        context.Warn($"{relationship.Target} is not a picture this library reads.");
        return null;
    }

    private void ReadComments(XmlReader reader)
    {
        var authors = new Dictionary<int, string>();
        ForEachElement(reader, () =>
        {
            if (reader.LocalName == "AuthorEntry" && Integer(reader, "ID") is { } id)
            {
                authors.TryAdd(id, reader.GetAttribute("Name") ?? reader.GetAttribute("Initials") ?? "");
            }
            else if (reader.LocalName == "CommentEntry")
            {
                context.CountCell();
                var author = authors.GetValueOrDefault(Integer(reader, "AuthorID") ?? -1, "");
                var date = DateTimeOffset.TryParse(reader.GetAttribute("Date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : (DateTimeOffset?)null;
                int? page = Integer(reader, "PageID"), shape = Integer(reader, "ShapeID");
                var text = string.Concat(ReadText(reader).Select(p => p.Text));
                _data.Comments.Add(new CommentData(page ?? -1, shape, author, date, text));
                return true;
            }

            return false;
        });
    }

    private static void ReadSheetAttributes(XmlReader reader, Sheet sheet)
    {
        sheet.Id = Integer(reader, "ID") ?? -1;
        sheet.Name = reader.GetAttribute("Name");
        sheet.NameU = reader.GetAttribute("NameU");
        sheet.LineStyle = Integer(reader, "LineStyle");
        sheet.FillStyle = Integer(reader, "FillStyle");
        sheet.TextStyle = Integer(reader, "TextStyle");
    }

    private static string? RelationshipId(XmlReader reader) => reader.GetAttribute("id", RelationshipNamespace) ?? reader.GetAttribute("id", StrictRelationshipNamespace);

    /// <summary>Visits every element at any depth. The action tells whether it consumed the element with its end.</summary>
    public static void ForEachElement(XmlReader reader, Func<bool> action)
    {
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || !action())
            {
                reader.Read();
            }
        }
    }

    /// <summary>
    /// Visits the child elements of the element the reader is on, and leaves the reader behind its end. The action must consume the child:
    /// read it to its end or skip it.
    /// </summary>
    public static void ForEachChild(XmlReader reader, Action<XmlReader> action)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }

        var depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                action(reader);
            }
            else
            {
                reader.Read();
            }
        }

        reader.Read();
    }

    public static int? Integer(XmlReader reader, string attribute) =>
        reader.GetAttribute(attribute) is { } text && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value is >= int.MinValue and <= int.MaxValue ? (int)value : -1
            : null;

    public static bool Boolean(XmlReader reader, string attribute) => reader.GetAttribute(attribute) is "1" or "true";
}
