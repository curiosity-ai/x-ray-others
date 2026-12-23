namespace XRay.Visio;

/// <summary>How to write pages as PDF.</summary>
public sealed class VisioPdfOptions
{
    /// <summary>Whether to include the pages that Visio does not show (page property "UIVisibility").</summary>
    public bool IncludeHiddenPages { get; set; }

    /// <summary>Whether to draw the background pages behind the pages that use them.</summary>
    public bool IncludeBackgroundPages { get; set; } = true;

    /// <summary>
    /// Whether to write the masters, one on a page, when the file has no page with a shape, as a stencil has none. Without them the PDF of
    /// such a file is one empty page.
    /// </summary>
    public bool IncludeMastersOfStencils { get; set; } = true;

    /// <summary>The most pages to write; 0 for all.</summary>
    public int MaxPages { get; set; }

    /// <summary>Whether to write bookmarks with the names of the pages when there are several.</summary>
    public bool IncludeBookmarks { get; set; } = true;

    /// <summary>Directories to look for fonts in, instead of those of the operating system. An empty list leaves the built-in fonts only.</summary>
    public IReadOnlyList<string>? FontDirectories { get; set; }
}
