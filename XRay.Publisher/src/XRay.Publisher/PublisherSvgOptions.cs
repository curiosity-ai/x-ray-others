namespace XRay.Publisher;

/// <summary>How to write a page as SVG.</summary>
public sealed class PublisherSvgOptions
{
    /// <summary>Whether the root element has a width and a height in points; without them the page takes the room it is given.</summary>
    public bool IncludeSize { get; set; } = true;

    /// <summary>A colour as "#rrggbb" to put behind the page instead of white, or null for none.</summary>
    public string? Background { get; set; } = "#ffffff";

    /// <summary>Whether to draw the master page behind the page.</summary>
    public bool IncludeMasterPages { get; set; } = true;

    /// <summary>
    /// What the IDs in the SVG start with. Give each page its own when several are put into one HTML page. Letters, digits, '-' and '_'
    /// only, a letter first.
    /// </summary>
    public string IdPrefix
    {
        get;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            if (!char.IsAsciiLetter(value[0]) || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                throw new ArgumentException("An ID prefix starts with a letter and holds letters, digits, '-' and '_' only.", nameof(value));
            }

            field = value;
        }
    }

    = "p";

    /// <summary>Directories to look for fonts in, instead of those of the operating system. An empty list leaves the built-in fonts only.</summary>
    public IReadOnlyList<string>? FontDirectories { get; set; }
}
