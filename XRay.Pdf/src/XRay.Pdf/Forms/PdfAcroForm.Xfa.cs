using System.Globalization;
using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Forms;

/// <summary>Copying AcroForm values into the XFA datasets of a hybrid form.</summary>
public sealed partial class PdfAcroForm
{
    /// <summary>
    /// Copies the value of every terminal field into the XFA datasets, for the fields whose data value is found by a name match or a
    /// simple data reference, so a processor that prefers XFA shows the same values as the AcroForm; nothing is laid out or rendered.
    /// </summary>
    /// <returns>The number of fields whose data value now holds the field's value; 0 when the form has no XFA datasets.</returns>
    /// <exception cref="DiagnosticException">In strict mode, when the datasets packet is not well-formed.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 Annex K and §12.7.3, Table 224; XFA 3.3 (Adobe), "Data Binding" (<c>bind</c>, its <c>match</c> and <c>ref</c>).
    /// Each terminal field's fully qualified name, such as <c>form1[0].#subform[0].name[0]</c>, is walked through the template:
    /// unnamed containers (<c>#subform</c>) and subforms bound with <c>match="none"</c> add no data group, and the field's own
    /// binding chooses its data value. The default (<c>match="once"</c>) and <c>match="global"</c> take the data value of the
    /// field's name and index in that data group; a global field not found there takes the first data value of its name anywhere.
    /// <c>match="dataRef"</c> follows a <c>ref</c> that is a dotted path from <c>$record</c>, <c>$data</c> or the current data group
    /// (<c>$</c>, or no prefix). A missing data value is created when its data group exists. Without a template packet the name match
    /// is used.
    /// </para>
    /// <para>
    /// Values: a text field's text; a choice field's one export value; a check box or radio group its export value, or when off the
    /// template's second <c>items</c> value (else empty). Push buttons and signature fields have no data. Skipped and counted, with
    /// one <c>XfaDataNotSynchronized</c> information: fields bound with <c>match="none"</c> or a <c>ref</c> that is not a simple
    /// path, fields whose data group does not exist, rich text data values, and list boxes with several values. A dynamic form
    /// (<see cref="PdfXfaForm.IsDynamic"/>) has no AcroForm values to copy: nothing is changed and the diagnostic records it.
    /// </para>
    /// <para>All values are written in one change of the datasets packet (see <see cref="PdfXfaData"/>). A signed document is changed as by any fill.</para>
    /// </remarks>
    public int SynchronizeXfaData()
    {
        PdfXfaForm? xfa = Xfa;
        if (xfa is null)
        {
            return 0;
        }

        if (xfa.IsDynamic)
        {
            Report(
                FormDiagnostics.XfaDataNotSynchronized,
                "The form is a dynamic XFA form (NeedsRendering): it has no AcroForm values to copy, so its XFA datasets are not changed.",
                DiagnosticSeverity.Information);
            return 0;
        }

        PdfXfaData? data = xfa.Data;
        if (data is null)
        {
            return 0;
        }

        Dictionary<string, XfaTemplateNode> template = XfaTemplateNode.Index(xfa.ReadTemplate());
        var plan = new XfaDataEditPlan(data);
        var skipped = new List<string>();
        int synchronized = 0;
        foreach (PdfTerminalField field in TerminalFields)
        {
            if (!HasXfaData(field))
            {
                continue;
            }

            string name = field.FullyQualifiedName;
            List<(string Name, int Index)>? target = XfaTarget(data, template, name, out XfaTemplateNode? node);
            string? value = XfaValue(field, node);
            if (target is null || value is null || plan.Set(target, value) is not null)
            {
                skipped.Add(name);
                continue;
            }

            synchronized++;
        }

        data.Commit(plan);
        if (skipped.Count > 0)
        {
            Report(
                FormDiagnostics.XfaDataNotSynchronized,
                $"{skipped.Count.ToString(CultureInfo.InvariantCulture)} field(s) were not copied into the XFA datasets (binding not followed, data group missing, rich text or several values): {string.Join(", ", skipped.Take(10))}{(skipped.Count > 10 ? ", ..." : string.Empty)}.",
                DiagnosticSeverity.Information);
        }

        return synchronized;
    }

    private static bool HasXfaData(PdfTerminalField field) => field is PdfTextField or PdfChoiceField or PdfToggleButtonField;

    /// <summary>The field's value as XFA data; <see langword="null"/> for a list box with several values.</summary>
    private static string? XfaValue(PdfTerminalField field, XfaTemplateNode? node) => field switch
    {
        PdfTextField text => text.Value ?? string.Empty,
        PdfChoiceField choice => choice.Values switch
        {
            [] => string.Empty,
            [string one] => one,
            _ => null,
        },
        PdfToggleButtonField toggle => toggle.ExportValue ?? node?.OffValue ?? string.Empty,
        _ => null,
    };

    /// <summary>The data path of a field's value, or <see langword="null"/> when its binding is not followed.</summary>
    private static List<(string Name, int Index)>? XfaTarget(PdfXfaData data, Dictionary<string, XfaTemplateNode> template, string fullyQualifiedName, out XfaTemplateNode? node)
    {
        node = null;
        var scope = new List<(string Name, int Index)>();
        string key = string.Empty;
        string[] parts = fullyQualifiedName.Split('.');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].StartsWith('#'))
            {
                continue;
            }

            if (!PdfXfaData.TryParsePath(parts[i], out List<(string Name, int Index)>? segment))
            {
                return null;
            }

            (string name, int index) = segment[0];
            key = key.Length == 0 ? name : $"{key}.{name}";
            XfaTemplateNode? current = template.GetValueOrDefault(key);
            if (i < parts.Length - 1)
            {
                if (current is null || current.IsDataScope)
                {
                    scope.Add((name, index));
                }

                continue;
            }

            node = current;
            switch (current?.Match ?? "once")
            {
                case "once":
                    return [.. scope, (name, index)];
                case "global":
                    List<(string Name, int Index)> local = [.. scope, (name, index)];
                    return PdfXfaData.Find(data.DataElement, local, local.Count) is not null ? local : FirstNamed(data.DataElement, name, []) ?? local;
                case "dataRef":
                    return DataReference(data, current!.Ref, scope);
                default:
                    return null;
            }
        }

        return null;
    }

    /// <summary>Resolves a <c>ref</c> that is a simple dotted path: from <c>$record</c>, <c>$data</c>, or the current data group.</summary>
    private static List<(string Name, int Index)>? DataReference(PdfXfaData data, string? reference, List<(string Name, int Index)> scope)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        reference = reference.Trim();
        List<(string Name, int Index)> start;
        string rest;
        if (reference.StartsWith("$record.", StringComparison.Ordinal))
        {
            if (data.DataElement.Children.FirstOrDefault() is not XmpXmlElement record)
            {
                return null;
            }

            start = [(record.LocalName, 0)];
            rest = reference["$record.".Length..];
        }
        else if (reference.StartsWith("$data.", StringComparison.Ordinal))
        {
            start = [];
            rest = reference["$data.".Length..];
        }
        else if (reference.StartsWith("$.", StringComparison.Ordinal))
        {
            start = [.. scope];
            rest = reference[2..];
        }
        else if (reference.StartsWith('$') || reference.StartsWith('!'))
        {
            return null;
        }
        else
        {
            start = [.. scope];
            rest = reference;
        }

        return PdfXfaData.TryParsePath(rest, out List<(string Name, int Index)>? path) ? [.. start, .. path] : null;
    }

    /// <summary>The path of the first data value named <paramref name="name"/> in document order, or <see langword="null"/>.</summary>
    private static List<(string Name, int Index)>? FirstNamed(XmpXmlElement group, string name, List<(string Name, int Index)> prefix)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XmpXmlElement child in group.Children)
        {
            int index = seen.GetValueOrDefault(child.LocalName);
            seen[child.LocalName] = index + 1;
            List<(string Name, int Index)> path = [.. prefix, (child.LocalName, index)];
            if (child.Children.Count == 0)
            {
                if (child.LocalName == name)
                {
                    return path;
                }
            }
            else if (!PdfXfaData.IsRichText(child) && FirstNamed(child, name, path) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}

/// <summary>A named container or field of an XFA template, with its data binding (XFA 3.3, "Data Binding").</summary>
internal sealed class XfaTemplateNode
{
    private XfaTemplateNode(string match, string? reference, bool isDataScope, string? offValue)
    {
        Match = match;
        Ref = reference;
        IsDataScope = isDataScope;
        OffValue = offValue;
    }

    /// <summary>Gets the <c>bind</c> element's <c>match</c>: <c>once</c> (the default), <c>global</c>, <c>none</c> or <c>dataRef</c>.</summary>
    public string Match { get; }

    /// <summary>Gets the <c>bind</c> element's <c>ref</c>, or <see langword="null"/>.</summary>
    public string? Ref { get; }

    /// <summary>Gets a value indicating whether a subform adds a data group to the scope of its children (it is not bound with <c>match="none"</c>).</summary>
    public bool IsDataScope { get; }

    /// <summary>Gets the off value of a check box: the second value of its <c>items</c>, or <see langword="null"/>.</summary>
    public string? OffValue { get; }

    /// <summary>Indexes the named subforms, fields and exclusion groups of a template by their dotted names.</summary>
    public static Dictionary<string, XfaTemplateNode> Index(XmpXmlElement? template)
    {
        var index = new Dictionary<string, XfaTemplateNode>(StringComparer.Ordinal);
        if (template is not null)
        {
            Walk(template, string.Empty, index, 0);
        }

        return index;
    }

    private static void Walk(XmpXmlElement container, string prefix, Dictionary<string, XfaTemplateNode> index, int depth)
    {
        if (depth > 256)
        {
            return;
        }

        foreach (XmpXmlElement child in container.Children)
        {
            string? name = child.Attributes.FirstOrDefault(attribute => attribute.LocalName == "name" && attribute.NamespaceName.Length == 0)?.Value;
            XmpXmlElement? bind = child.Children.FirstOrDefault(element => element.LocalName == "bind");
            string match = bind?.Attributes.FirstOrDefault(attribute => attribute.LocalName == "match" && attribute.NamespaceName.Length == 0)?.Value ?? "once";
            string? reference = bind?.Attributes.FirstOrDefault(attribute => attribute.LocalName == "ref" && attribute.NamespaceName.Length == 0)?.Value;
            switch (child.LocalName)
            {
                case "subform" when name is not null:
                    string key = prefix + name;
                    _ = index.TryAdd(key, new XfaTemplateNode(match, reference, match != "none", null));
                    Walk(child, key + ".", index, depth + 1);
                    break;
                case "subform" or "subformSet" or "area":
                    Walk(child, prefix, index, depth + 1);
                    break;
                case "field" or "exclGroup" when name is not null:
                    XmpXmlElement? items = child.Children.FirstOrDefault(element => element.LocalName == "items");
                    string? off = items is not null && items.Children.Count > 1 ? items.Children[1].Text : null;
                    _ = index.TryAdd(prefix + name, new XfaTemplateNode(match, reference, false, off));
                    break;
            }
        }
    }
}
