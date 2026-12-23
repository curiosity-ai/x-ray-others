namespace XRay.Publisher;

/// <summary>What a publication says about itself: the core, extended and custom properties of the file.</summary>
public sealed class PublisherProperties
{
    private readonly Dictionary<string, string> _custom = new(StringComparer.Ordinal);

    internal PublisherProperties()
    {
    }

    public string? Title { get; internal set => field = Clean(value); }

    public string? Subject { get; internal set => field = Clean(value); }

    public string? Author { get; internal set => field = Clean(value); }

    public string? LastModifiedBy { get; internal set => field = Clean(value); }

    public string? Keywords { get; internal set => field = Clean(value); }

    public string? Description { get; internal set => field = Clean(value); }

    public string? Category { get; internal set => field = Clean(value); }

    public string? Company { get; internal set => field = Clean(value); }

    public string? Manager { get; internal set => field = Clean(value); }

    public string? Language { get; internal set => field = Clean(value); }

    /// <summary>The program that wrote the file.</summary>
    public string? Application { get; internal set => field = Clean(value); }

    /// <summary>The template the page was made from.</summary>
    public string? Template { get; internal set => field = Clean(value); }

    public DateTimeOffset? Created { get; internal set; }

    public DateTimeOffset? Modified { get; internal set; }

    /// <summary>The custom properties, as text.</summary>
    public IReadOnlyDictionary<string, string> Custom => _custom;

    internal void AddCustom(string name, string value)
    {
        if (_custom.Count < 10_000)
        {
            _custom.TryAdd(name, value);
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
