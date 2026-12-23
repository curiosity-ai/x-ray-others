using System.Xml;

namespace XRay.Visio.Internal;

/// <summary>
/// Reads a drawing of Visio 2003 to 2010 as XML (.vdx, .vsx, .vtx). The cells are those of [MS-VSDX], but each is an element named after
/// the cell inside one named after the block it belongs to, such as XForm or Line.
/// </summary>
internal sealed class VdxReader(ReadContext context)
{
    private readonly DrawingData _data = new();

    /// <summary>The elements that are rows of a section, under the name the section has in [MS-VSDX].</summary>
    private static string? SectionOf(string element) => element switch
    {
        "Char" => "Character",
        "Para" => "Paragraph",
        "Tabs" => "Tabs",
        "Prop" => "Property",
        "Hyperlink" => "Hyperlink",
        "Layer" => "Layer",
        "User" => "User",
        "Connection" => "Connection",
        "Field" => "Field",
        "Act" => "Actions",
        "Annotation" => "Annotation",
        "Reviewer" => "Reviewer",
        _ => null,
    };

    /// <summary>Whether data starts like such a drawing.</summary>
    public static bool IsVdx(ReadOnlySpan<byte> data)
    {
        var start = data[..Math.Min(data.Length, 4096)];
        if (start.Length > 3 && (start[1] == 0 || start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])))
        {
            var narrow = new byte[start.Length / 2];
            for (var i = 0; i < narrow.Length; i++)
            {
                narrow[i] = start[i * 2];
            }

            start = narrow;
        }
        else if (start.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            var narrow = new byte[(start.Length / 2) - 1];
            for (var i = 0; i < narrow.Length; i++)
            {
                narrow[i] = start[(i * 2) + 3];
            }

            start = narrow;
        }

        return start.IndexOf("<VisioDocument"u8) >= 0;
    }

    public DrawingData Read(ReadOnlyMemory<byte> data)
    {
        context.CountBytes(data.Length);
        Sheet? documentSheet = null;
        Package.XmlGuard(context, "the drawing", () =>
        {
            using var reader = XmlReader.Create(new MemoryStream(data.ToArray(), writable: false), Package.XmlSettings);
            VsdxReader.ForEachElement(reader, () =>
            {
                switch (reader.LocalName)
                {
                    case "DocumentProperties":
                        VsdxReader.ForEachChild(reader, ReadProperty);
                        return true;
                    case "ColorEntry":
                        if (VsdxReader.Integer(reader, "IX") is { } index && Rgba.ParseHex(reader.GetAttribute("RGB")) is { } colour && _data.Colours.Count < 100_000)
                        {
                            _data.Colours[index] = colour;
                        }

                        return false;
                    case "FaceName":
                        if (VsdxReader.Integer(reader, "ID") is { } font && reader.GetAttribute("Name") is { } name && _data.Fonts.Count < 100_000)
                        {
                            _data.Fonts[font] = name;
                        }

                        return false;
                    case "StyleSheet":
                        var style = new Sheet();
                        ReadAttributes(reader, style);
                        ReadSheet(reader, style, 0);
                        _data.Styles.TryAdd(style.Id, style);
                        return true;
                    case "DocumentSheet":
                        documentSheet = new Sheet();
                        ReadSheet(reader, documentSheet, 0);
                        return true;
                    case "Master":
                        ReadPage(reader, page => _data.Masters.TryAdd(page.Id, page));
                        return true;
                    case "Page":
                        ReadPage(reader, _data.Pages.Add);
                        return true;
                    case "VBProjectData":
                        _data.HasMacros = true;
                        reader.Skip();
                        return true;
                    default:
                        return false;
                }
            });
        });
        VsdxReader.AddAnnotations(_data, documentSheet);
        return _data;
    }

    private void ReadProperty(XmlReader reader)
    {
        var name = reader.LocalName;
        if (name is "PreviewPicture" or "CustomProps")
        {
            if (name == "PreviewPicture")
            {
                reader.Skip();
                return;
            }

            VsdxReader.ForEachChild(reader, child =>
            {
                var key = child.GetAttribute("Name");
                var value = ReadValue(child);
                if (key is not null)
                {
                    _data.Properties.AddCustom(key, value);
                }
            });
            return;
        }

        var text = ReadValue(reader);
        var properties = _data.Properties;
        switch (name)
        {
            case "Title":
                properties.Title = text;
                break;
            case "Subject":
                properties.Subject = text;
                break;
            case "Creator":
                properties.Author = text;
                break;
            case "Manager":
                properties.Manager = text;
                break;
            case "Company":
                properties.Company = text;
                break;
            case "Category":
                properties.Category = text;
                break;
            case "Keywords":
                properties.Keywords = text;
                break;
            case "Desc":
                properties.Description = text;
                break;
            case "Template":
                properties.Template = text;
                break;
            case "TimeCreated":
                properties.Created = VsdxReader.ParseDate(new Cell(text));
                break;
            case "TimeSaved":
                properties.Modified = VsdxReader.ParseDate(new Cell(text));
                break;
        }
    }

    private static void ReadAttributes(XmlReader reader, Sheet sheet)
    {
        sheet.Id = VsdxReader.Integer(reader, "ID") ?? -1;
        sheet.Name = reader.GetAttribute("Name");
        sheet.NameU = reader.GetAttribute("NameU");
        ReadStyles(reader, sheet);
    }

    private static void ReadStyles(XmlReader reader, Sheet sheet)
    {
        sheet.LineStyle = VsdxReader.Integer(reader, "LineStyle");
        sheet.FillStyle = VsdxReader.Integer(reader, "FillStyle");
        sheet.TextStyle = VsdxReader.Integer(reader, "TextStyle");
    }

    private void ReadPage(XmlReader reader, Action<PageSheet> add)
    {
        context.CountShape();
        var page = new PageSheet
        {
            IsBackground = VsdxReader.Boolean(reader, "Background"),
            BackPage = VsdxReader.Integer(reader, "BackPage"),
            UniqueId = reader.GetAttribute("UniqueID"),
            Prompt = reader.GetAttribute("Prompt"),
            IsHiddenMaster = VsdxReader.Boolean(reader, "Hidden"),
        };
        ReadAttributes(reader, page);
        add(page);
        VsdxReader.ForEachChild(reader, child =>
        {
            switch (child.LocalName)
            {
                case "PageSheet":
                    ReadStyles(child, page);
                    ReadSheet(child, page, 0);
                    break;
                case "Shapes":
                    ReadShapes(child, page.Shapes, 1);
                    break;
                case "Connects":
                    VsdxReader.ForEachChild(child, connect =>
                    {
                        if (connect.LocalName == "Connect" && VsdxReader.Integer(connect, "FromSheet") is { } from && VsdxReader.Integer(connect, "ToSheet") is { } to)
                        {
                            context.CountCell();
                            page.Connects.Add((from, connect.GetAttribute("FromCell") ?? "", to, connect.GetAttribute("ToCell")));
                        }

                        connect.Skip();
                    });
                    break;
                default:
                    child.Skip();
                    break;
            }
        });
    }

    private void ReadShapes(XmlReader reader, List<ShapeSheet> shapes, int depth) => VsdxReader.ForEachChild(reader, child =>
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
            Master = VsdxReader.Integer(child, "Master"),
            MasterShape = VsdxReader.Integer(child, "MasterShape"),
            IsDeleted = VsdxReader.Boolean(child, "Del"),
        };
        ReadAttributes(child, shape);
        shapes.Add(shape);
        ReadSheet(child, shape, depth);
    });

    private void ReadSheet(XmlReader reader, Sheet sheet, int depth) => VsdxReader.ForEachChild(reader, child =>
    {
        var name = child.LocalName;
        switch (name)
        {
            case "Text" when sheet is ShapeSheet shape:
                shape.Text = VsdxReader.ReadText(child, context);
                return;
            case "ForeignData" when sheet is ShapeSheet shape:
                shape.Foreign = ReadForeign(child);
                return;
            case "Shapes" when sheet is ShapeSheet shape:
                ReadShapes(child, shape.Shapes, depth + 1);
                return;
            case "Text" or "ForeignData" or "Shapes" or "Icon" or "Data1" or "Data2" or "Data3":
                child.Skip();
                return;
            case "Geom":
                ReadGeometry(child, sheet);
                return;
        }

        if (SectionOf(name) is not { } sectionName)
        {
            ReadCells(child, sheet.Cells);
            return;
        }

        var section = sheet.Find(sectionName);
        if (section is null)
        {
            sheet.Sections.Add(section = new Section(sectionName, 0));
        }

        var id = VsdxReader.Integer(child, "ID");
        var row = new Row(VsdxReader.Integer(child, "IX") ?? id ?? section.Rows.Count)
        {
            Name = id is null ? null : child.GetAttribute("NameU") ?? child.GetAttribute("Name") ?? $"Row_{id}",
            IsDeleted = VsdxReader.Boolean(child, "Del"),
        };
        if (child.GetAttribute("Name") is { } own)
        {
            // What the shape data window shows when the row has no label.
            row.Cells["Name"] = new Cell(own);
        }

        section.Rows.Add(row);
        if (name == "Tabs")
        {
            VsdxReader.ForEachChild(child, tab =>
            {
                var suffix = (VsdxReader.Integer(tab, "IX") ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                ReadCells(tab, row.Cells, suffix);
            });
            return;
        }

        ReadCells(child, row.Cells);
    });

    private void ReadGeometry(XmlReader reader, Sheet sheet)
    {
        var section = new Section("Geometry", VsdxReader.Integer(reader, "IX") ?? sheet.Sections.Count(s => s.Name == "Geometry")) { IsDeleted = VsdxReader.Boolean(reader, "Del") };
        sheet.Sections.Add(section);
        VsdxReader.ForEachChild(reader, child =>
        {
            if (child.LocalName is "NoFill" or "NoLine" or "NoShow" or "NoSnap" or "NoQuickDrag")
            {
                ReadCell(child, section.Cells, "");
                return;
            }

            context.CountCell();
            var row = new Row(VsdxReader.Integer(child, "IX") ?? section.Rows.Count + 1) { Type = child.LocalName, IsDeleted = VsdxReader.Boolean(child, "Del") };
            section.Rows.Add(row);
            ReadCells(child, row.Cells);
        });
    }

    private void ReadCells(XmlReader reader, Dictionary<string, Cell> cells, string suffix = "") => VsdxReader.ForEachChild(reader, child => ReadCell(child, cells, suffix));

    private void ReadCell(XmlReader reader, Dictionary<string, Cell> cells, string suffix)
    {
        context.CountCell();
        var name = reader.LocalName + suffix;
        string? formula = reader.GetAttribute("F"), unit = reader.GetAttribute("Unit");
        var error = reader.GetAttribute("Err") is not null;
        var text = ReadValue(reader);
        cells[name] = error || formula == "No Formula" ? new Cell("", "No Formula") : new Cell(text, formula, unit);
    }

    /// <summary>The text of an element, whose child elements are skipped, and leaves the reader behind it.</summary>
    private static string ReadValue(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return "";
        }

        var depth = reader.Depth;
        var text = "";
        reader.Read();
        while (!reader.EOF && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                reader.Skip();
                continue;
            }

            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)
            {
                text = text.Length == 0 ? reader.Value : text + reader.Value;
            }

            reader.Read();
        }

        reader.Read();
        return text;
    }

    private ForeignData ReadForeign(XmlReader reader)
    {
        string? type = reader.GetAttribute("ForeignType"), compression = reader.GetAttribute("CompressionType");
        byte[]? bytes = null;
        var text = ReadValue(reader);
        if (text.Length > 0)
        {
            var buffer = new byte[(text.Length / 4 * 3) + 3];
            if (Convert.TryFromBase64String(text, buffer, out var length))
            {
                context.CountBytes(length);
                bytes = PictureOf(buffer.AsSpan(0, length));
            }
            else
            {
                context.Warn("A picture is damaged and was not read.");
            }
        }

        return new ForeignData { Type = type, Compression = compression, Data = bytes };
    }

    /// <summary>The bytes of a picture, with the file header that a stored bitmap lacks.</summary>
    public static byte[] PictureOf(ReadOnlySpan<byte> data) =>
        ImageData.Sniff(data) == ImageKind.Unknown && ImageData.FromDib(data, default) is { } bitmap ? bitmap.Bytes : data.ToArray();
}
