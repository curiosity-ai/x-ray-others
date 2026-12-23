using System.Text.Json.Serialization;

namespace XRay.Pdf.Text;

/// <summary>
/// The JSON forms of <see cref="ExtractionTemplate"/> and <see cref="ExtractionResult"/>, serialized by the source
/// generator so that trimming and native AOT keep working. The shapes are documented in <c>site/articles/extracting-text.md</c>.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true,
    NewLine = "\n")]
[JsonSerializable(typeof(ExtractionTemplateJson))]
[JsonSerializable(typeof(ExtractionResultJson))]
internal sealed partial class ExtractionJsonContext : JsonSerializerContext;

/// <summary>A template: <c>{"version": 1, "name": ..., "rules": [...]}</c>.</summary>
internal sealed class ExtractionTemplateJson
{
    public int? Version { get; set; }

    public string? Name { get; set; }

    public List<ExtractionRuleJson?>? Rules { get; set; }
}

/// <summary>A rule: <c>kind</c> is <c>label</c>, <c>region</c> or <c>table</c>, and the other members are those of that kind.</summary>
internal sealed class ExtractionRuleJson
{
    public string? Kind { get; set; }

    public string? Name { get; set; }

    public string? Label { get; set; }

    public string? LabelPattern { get; set; }

    public string? Direction { get; set; }

    public double? MaxDistance { get; set; }

    public string? ValuePattern { get; set; }

    public double[]? Region { get; set; }

    public int? PageIndex { get; set; }

    public string? AnchorText { get; set; }

    public List<string?>? Headers { get; set; }
}

/// <summary>A result: <c>{"fields": [...], "tables": [...]}</c>.</summary>
internal sealed class ExtractionResultJson
{
    public List<ExtractedFieldJson> Fields { get; set; } = [];

    public List<ExtractedTableJson> Tables { get; set; } = [];
}

/// <summary>A field; <c>value</c> and <c>bounds</c> are written as <c>null</c> when the field has none.</summary>
internal sealed class ExtractedFieldJson
{
    public string Name { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Value { get; set; }

    public int PageIndex { get; set; }

    /// <summary>The box around the value as <c>[left, bottom, right, top]</c> in default user space.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double[]? Bounds { get; set; }

    public double Confidence { get; set; }
}

/// <summary>A table: its rows of cells.</summary>
internal sealed class ExtractedTableJson
{
    public string Name { get; set; } = string.Empty;

    public List<IReadOnlyList<string>> Rows { get; set; } = [];
}
