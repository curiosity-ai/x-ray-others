using System.Globalization;

namespace XRay.Visio.Internal;

/// <summary>Reads the property parts of an OPC package (ECMA-376 Part 2, clause 11, and Part 1, clause 22).</summary>
internal static class PropertyReader
{
    public static void Read(Package package, IEnumerable<Relationship> relationships, VisioProperties properties)
    {
        foreach (var relationship in relationships.Where(r => !r.IsExternal))
        {
            if (relationship.Kind == "core-properties")
            {
                Each(package, relationship.Target, (name, text) => Core(properties, name, text));
            }
            else if (relationship.Kind == "extended-properties")
            {
                Each(package, relationship.Target, (name, text) => Extended(properties, name, text));
            }
            else if (relationship.Kind == "custom-properties")
            {
                package.ReadXml(relationship.Target, reader =>
                {
                    string? key = null;
                    while (reader.Read())
                    {
                        if (reader.NodeType == System.Xml.XmlNodeType.Element && reader.LocalName == "property")
                        {
                            key = reader.GetAttribute("name");
                        }
                        else if (reader.NodeType == System.Xml.XmlNodeType.Text && key is not null)
                        {
                            properties.AddCustom(key, reader.Value);
                        }
                    }
                });
            }
        }
    }

    private static void Each(Package package, string part, Action<string, string> action) => package.ReadXml(part, reader =>
    {
        var name = "";
        while (reader.Read())
        {
            if (reader.NodeType == System.Xml.XmlNodeType.Element)
            {
                name = reader.LocalName;
            }
            else if (reader.NodeType is System.Xml.XmlNodeType.Text or System.Xml.XmlNodeType.CDATA)
            {
                action(name, reader.Value);
            }
        }
    });

    private static DateTimeOffset? Date(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    private static void Core(VisioProperties properties, string name, string text)
    {
        switch (name)
        {
            case "title":
                properties.Title = text;
                break;
            case "subject":
                properties.Subject = text;
                break;
            case "creator":
                properties.Author = text;
                break;
            case "lastModifiedBy":
                properties.LastModifiedBy = text;
                break;
            case "keywords":
                properties.Keywords = text;
                break;
            case "description":
                properties.Description = text;
                break;
            case "category":
                properties.Category = text;
                break;
            case "language":
                properties.Language = text;
                break;
            case "created":
                properties.Created = Date(text);
                break;
            case "modified":
                properties.Modified = Date(text);
                break;
        }
    }

    private static void Extended(VisioProperties properties, string name, string text)
    {
        switch (name)
        {
            case "Company":
                properties.Company = text;
                break;
            case "Manager":
                properties.Manager = text;
                break;
            case "Application":
                properties.Application = text;
                break;
            case "Template":
                properties.Template = text;
                break;
        }
    }
}
