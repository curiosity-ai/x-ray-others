namespace XRay.Visio;

/// <summary>How to write a page as SVG.</summary>
public sealed class VisioSvgOptions
{
    /// <summary>Whether the root element has a width and a height in points; without them the drawing takes the room it is given.</summary>
    public bool IncludeSize { get; set; } = true;

    /// <summary>A colour as "#rrggbb" to put behind the page, or null for none.</summary>
    public string? Background { get; set; }

    /// <summary>Whether to draw the background pages behind the page.</summary>
    public bool IncludeBackgroundPages { get; set; } = true;

    /// <summary>
    /// What the IDs in the SVG start with. Give each drawing its own when several are put into one HTML page. Letters, digits, '-' and '_'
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

    = "v";

    /// <summary>
    /// Gives the address of another page of the document, for links between pages; null leaves such links out. Only addresses that are
    /// relative or use http, https or mailto are written.
    /// </summary>
    public Func<VisioPage, string?>? PageLink { get; set; }

    /// <summary>Directories to look for fonts in, instead of those of the operating system. An empty list leaves the built-in fonts only.</summary>
    public IReadOnlyList<string>? FontDirectories { get; set; }
}
