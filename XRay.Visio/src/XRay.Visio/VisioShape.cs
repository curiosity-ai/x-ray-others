using System.Globalization;
using XRay.Visio.Internal;

namespace XRay.Visio;

/// <summary>A layer of a page.</summary>
/// <param name="Index">The number by which shapes refer to it.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsVisible">Whether its shapes are shown.</param>
/// <param name="IsPrinted">Whether its shapes are printed.</param>
public sealed record VisioLayer(int Index, string Name, bool IsVisible, bool IsPrinted);

/// <summary>A connector and the shapes its ends are glued to.</summary>
/// <param name="ConnectorId">The ID of the connector.</param>
/// <param name="BeginShapeId">The ID of the shape at its begin, or null.</param>
/// <param name="EndShapeId">The ID of the shape at its end, or null.</param>
public sealed record VisioConnection(int ConnectorId, int? BeginShapeId, int? EndShapeId);

/// <summary>A comment.</summary>
/// <param name="Author">Who wrote it, or an empty text.</param>
/// <param name="Date">When.</param>
/// <param name="Text">What it says.</param>
/// <param name="ShapeId">The shape it belongs to; null for a comment on the page.</param>
public sealed record VisioComment(string Author, DateTimeOffset? Date, string Text, int? ShapeId);

/// <summary>A hyperlink of a shape, as the file has it. The address may be anything; check it before following it.</summary>
/// <param name="Address">The address; empty for a link inside the drawing.</param>
/// <param name="SubAddress">The page or the place in the target.</param>
/// <param name="Description">The text to show.</param>
public sealed record VisioHyperlink(string Address, string SubAddress, string Description);

/// <summary>A field of the shape data (also called custom properties).</summary>
/// <param name="Name">The name of the row.</param>
/// <param name="Label">What Visio shows for it.</param>
/// <param name="Value">The value as text; a date as yyyy-MM-dd with the time when it has one.</param>
/// <param name="Prompt">The hint for whoever fills it in.</param>
/// <param name="IsHidden">Whether Visio hides it.</param>
public sealed record VisioShapeData(string Name, string Label, string Value, string Prompt, bool IsHidden);

/// <summary>A shape with what it takes from its master.</summary>
public sealed class VisioShape
{
    private readonly ShapeNode _node;
    private readonly VisioPage _page;
    private readonly Lazy<string> _text;
    private readonly Lazy<IReadOnlyList<VisioShape>> _children;

    internal VisioShape(ShapeNode node, VisioPage page)
    {
        (_node, _page) = (node, page);
        _text = new Lazy<string>(() => node.First(l => l.Text) is { } text ? string.Concat(TextLayout.Clean(text).Select(p => p.Text)).Replace('\u2028', '\n') : "");
        _children = new Lazy<IReadOnlyList<VisioShape>>(() => [.. node.Children.Select(n => new VisioShape(n, page))]);
    }

    /// <summary>The ID, unique on a page. A shape that a group takes over from its master has the ID of the master's shape.</summary>
    public int Id => _node.Id;

    public string Name => _node.Name ?? string.Create(CultureInfo.InvariantCulture, $"Sheet.{Id}");

    /// <summary>The name of the master, or null.</summary>
    public string? MasterName => _node.MasterName;

    public bool IsGroup => _node.IsGroup;

    /// <summary>Whether the shape is a line between two points, as connectors are.</summary>
    public bool IsConnector => _node.Is1D;

    public bool IsPicture => _node.Type == "Foreign";

    /// <summary>The text, with "\n" between lines. A field has the value it showed last.</summary>
    public string Text => _text.Value;

    /// <summary>The width in points, before the shape is turned.</summary>
    public double Width => _node.Width * SceneBuilder.Measure(_page.Document.Data, _node.Page).Scale;

    /// <summary>The height in points, before the shape is turned.</summary>
    public double Height => _node.Height * SceneBuilder.Measure(_page.Document.Data, _node.Page).Scale;

    /// <summary>The members of a group.</summary>
    public IReadOnlyList<VisioShape> Children => _children.Value;

    /// <summary>The layers of the page the shape is on.</summary>
    public IReadOnlyList<VisioLayer> Layers
    {
        get
        {
            var ids = SceneBuilder.LayerIds(_node.Get("LayerMember")?.Text ?? "").ToHashSet();
            return ids.Count == 0 ? [] : [.. _page.Layers.Where(l => ids.Contains(l.Index))];
        }
    }

    public IReadOnlyList<VisioHyperlink> Hyperlinks =>
        [.. _node.Rows("Hyperlink").Select(r => new VisioHyperlink(r.Text("Address"), r.Text("SubAddress"), r.Text("Description"))).Where(h => h.Address.Length + h.SubAddress.Length > 0)];

    public IReadOnlyList<VisioShapeData> Data => [.. _node.Rows("Property").Select(Field)];

    public override string ToString() => Name;

    private static VisioShapeData Field(MergedRow row)
    {
        var name = row.Name ?? string.Create(CultureInfo.InvariantCulture, $"Row_{row.Index + 1}");
        var value = row["Value"];
        var text = value?.Text ?? "";
        if (value is not null && row["Type"]?.Number == 5 && !double.IsNaN(value.Number) && VsdxReader.ParseDate(value) is { } date)
        {
            text = date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        var label = row.Text("Label");
        return new VisioShapeData(name, label.Length > 0 ? label : row.Text("Name") is { Length: > 0 } own ? own : name, text, row.Text("Prompt"), row["Invisible"] is { Number: not (0 or double.NaN) });
    }
}
