using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XRay.Pdf.Text;

/// <summary>
/// A named set of extraction rules for one kind of document (an invoice layout, a statement), run by
/// <see cref="PdfDocument.ExtractData"/> and stored as JSON (<see cref="Save"/>, <see cref="Open"/>) so it can be kept and versioned.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.10 and §14.8.2.5. No standard governs extraction templates: the JSON form is the library's own, version 1:
/// <c>{"version": 1, "name": "...", "rules": [...]}</c>, each rule an object with <c>kind</c> (<c>label</c>, <c>region</c> or
/// <c>table</c>) and <c>name</c>; a label rule has <c>label</c> or <c>labelPattern</c>, and optionally <c>direction</c>
/// (<c>right</c>, <c>below</c>, <c>rightOrBelow</c>), <c>maxDistance</c> and <c>valuePattern</c>; a region rule has <c>region</c>
/// (<c>[left, bottom, right, top]</c>) and optionally <c>pageIndex</c> and <c>anchorText</c>; a table rule has <c>headers</c>.
/// </para>
/// <para>
/// Only a regular expression's pattern is stored. A loaded template compiles its patterns with
/// <see cref="RegexOptions.NonBacktracking"/>, so a pattern from an untrusted template runs in time linear in the text it reads
/// (patterns that need backtracking, such as back-references and lookarounds, are refused), and with
/// <see cref="RegexOptions.CultureInvariant"/>; a label pattern also ignores case, as a literal label does, and a value pattern
/// takes case as written (use <c>(?i)</c> to ignore it).
/// </para>
/// <para>Immutable: a template may be shared between threads.</para>
/// </remarks>
public sealed class ExtractionTemplate
{
    /// <summary>The version of the JSON form <see cref="Save"/> writes and <see cref="Open"/> reads.</summary>
    private const int JsonVersion = 1;

    private static readonly TimeSpan LoadedPatternTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Creates a template.</summary>
    /// <param name="name">The template's name.</param>
    /// <param name="rules">The rules, in the order their results are reported.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/>, empty or white space; <paramref name="rules"/> holds a <see langword="null"/> rule or two rules with the same name.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> is <see langword="null"/>.</exception>
    public ExtractionTemplate(string name, IReadOnlyList<ExtractionRule> rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(rules);
        var copy = new ExtractionRule[rules.Count];
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < copy.Length; index++)
        {
            ExtractionRule rule = rules[index] ?? throw new ArgumentException("A template's rules shall not be null.", nameof(rules));
            if (!names.Add(rule.Name))
            {
                throw new ArgumentException($"Two rules are named '{rule.Name}'.", nameof(rules));
            }

            copy[index] = rule;
        }

        Name = name;
        Rules = copy;
    }

    /// <summary>Gets the template's name.</summary>
    public string Name { get; }

    /// <summary>Gets the rules, in the order their results are reported.</summary>
    public IReadOnlyList<ExtractionRule> Rules { get; }

    /// <summary>Reads a template from its JSON form.</summary>
    /// <param name="json">The JSON, UTF-8; read to its end and left open.</param>
    /// <returns>The template.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">
    /// The JSON is malformed, has a member the form does not define, is of another version, or describes an invalid template (a
    /// rule without a name, of an unknown kind, with an invalid pattern or one that needs backtracking).
    /// </exception>
    /// <remarks>The form is described on <see cref="ExtractionTemplate"/>; patterns are compiled with <see cref="RegexOptions.NonBacktracking"/>.</remarks>
    public static ExtractionTemplate Open(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        ExtractionTemplateJson? form;
        try
        {
            form = JsonSerializer.Deserialize(json, ExtractionJsonContext.Default.ExtractionTemplateJson);
        }
        catch (JsonException exception)
        {
            throw new FormatException($"The extraction template is not valid JSON: {exception.Message}", exception);
        }

        if (form is null)
        {
            throw new FormatException("The extraction template is null.");
        }

        if (form.Version is { } version && version != JsonVersion)
        {
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Extraction template version {version} is not supported; this library reads version {JsonVersion}."));
        }

        if (string.IsNullOrWhiteSpace(form.Name))
        {
            throw new FormatException("The extraction template has no name.");
        }

        var rules = new List<ExtractionRule>();
        foreach (ExtractionRuleJson? rule in form.Rules ?? [])
        {
            rules.Add(ToRule(rule ?? throw new FormatException("A rule of the extraction template is null.")));
        }

        try
        {
            return new ExtractionTemplate(form.Name, rules);
        }
        catch (ArgumentException exception)
        {
            throw new FormatException(exception.Message, exception);
        }
    }

    /// <summary>Writes the template's JSON form.</summary>
    /// <param name="json">The stream to write UTF-8 JSON to; left open.</param>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is <see langword="null"/>.</exception>
    /// <remarks>The form is described on <see cref="ExtractionTemplate"/>. Only patterns are written, not a regular expression's options.</remarks>
    public void Save(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var form = new ExtractionTemplateJson { Version = JsonVersion, Name = Name, Rules = [] };
        foreach (ExtractionRule rule in Rules)
        {
            form.Rules.Add(rule switch
            {
                LabelRule label => new ExtractionRuleJson
                {
                    Kind = "label",
                    Name = label.Name,
                    Label = label.Label,
                    LabelPattern = label.LabelPattern?.ToString(),
                    Direction = label.Direction switch
                    {
                        ValueDirection.Below => "below",
                        ValueDirection.RightOrBelow => "rightOrBelow",
                        _ => "right",
                    },
                    MaxDistance = label.MaxDistance,
                    ValuePattern = label.ValuePattern?.ToString(),
                },
                RegionRule region => new ExtractionRuleJson
                {
                    Kind = "region",
                    Name = region.Name,
                    Region = [region.Region.Left, region.Region.Bottom, region.Region.Right, region.Region.Top],
                    PageIndex = region.PageIndex,
                    AnchorText = region.AnchorText,
                },
                TableRule table => new ExtractionRuleJson { Kind = "table", Name = table.Name, Headers = [.. table.Headers] },
                _ => throw new InvalidOperationException("Unknown rule kind."),
            });
        }

        JsonSerializer.Serialize(json, form, ExtractionJsonContext.Default.ExtractionTemplateJson);
    }

    /// <summary>Returns the template's name.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;

    private static ExtractionRule ToRule(ExtractionRuleJson form)
    {
        string name = string.IsNullOrWhiteSpace(form.Name) ? throw new FormatException("A rule of the extraction template has no name.") : form.Name;
        try
        {
            switch (form.Kind)
            {
                case "label":
                    Refuse(name, form.Region is null && form.PageIndex is null && form.AnchorText is null && form.Headers is null, "label");
                    if ((form.Label is null) == (form.LabelPattern is null))
                    {
                        throw new FormatException($"Label rule '{name}' shall have one of 'label' and 'labelPattern'.");
                    }

                    ValueDirection direction = form.Direction switch
                    {
                        null or "right" => ValueDirection.Right,
                        "below" => ValueDirection.Below,
                        "rightOrBelow" => ValueDirection.RightOrBelow,
                        _ => throw new FormatException($"Label rule '{name}' has an unknown direction '{form.Direction}'."),
                    };
                    double maxDistance = form.MaxDistance ?? 200;
                    Regex? valuePattern = form.ValuePattern is null ? null : Compile(name, form.ValuePattern, RegexOptions.None);
                    return form.Label is not null
                        ? new LabelRule(name, form.Label) { Direction = direction, MaxDistance = maxDistance, ValuePattern = valuePattern }
                        : new LabelRule(name, Compile(name, form.LabelPattern!, RegexOptions.IgnoreCase))
                        {
                            Direction = direction,
                            MaxDistance = maxDistance,
                            ValuePattern = valuePattern,
                        };

                case "region":
                    Refuse(name, form.Label is null && form.LabelPattern is null && form.Direction is null && form.MaxDistance is null
                        && form.ValuePattern is null && form.Headers is null, "region");
                    if (form.Region is not { Length: 4 } r || !r.All(double.IsFinite))
                    {
                        throw new FormatException($"Region rule '{name}' shall have a 'region' of four numbers.");
                    }

                    return new RegionRule(name, new PdfRectangle(r[0], r[1], r[2], r[3]), form.PageIndex ?? 0) { AnchorText = form.AnchorText };

                case "table":
                    Refuse(name, form.Label is null && form.LabelPattern is null && form.Direction is null && form.MaxDistance is null
                        && form.ValuePattern is null && form.Region is null && form.PageIndex is null && form.AnchorText is null, "table");
                    return new TableRule(name, form.Headers is null
                        ? throw new FormatException($"Table rule '{name}' has no 'headers'.")
                        : [.. form.Headers.Select(header => header ?? throw new FormatException($"Table rule '{name}' has a null header."))]);

                default:
                    throw new FormatException($"Rule '{name}' has an unknown kind '{form.Kind}'.");
            }
        }
        catch (ArgumentException exception)
        {
            throw new FormatException($"Rule '{name}' is invalid: {exception.Message}", exception);
        }
    }

    private static void Refuse(string name, bool valid, string kind)
    {
        if (!valid)
        {
            throw new FormatException($"Rule '{name}' has members a {kind} rule does not have.");
        }
    }

    private static Regex Compile(string name, string pattern, RegexOptions options)
    {
        try
        {
            return new Regex(pattern, options | RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, LoadedPatternTimeout);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw new FormatException($"Rule '{name}' has a pattern that cannot run without backtracking or is invalid: {exception.Message}", exception);
        }
    }
}
