namespace XRay.Publisher;

/// <summary>How to write pages as PDF.</summary>
public sealed class PublisherPdfOptions
{
    /// <summary>Whether to draw the master pages behind the pages that use them.</summary>
    public bool IncludeMasterPages { get; set; } = true;

    /// <summary>The most pages to write; 0 for all.</summary>
    public int MaxPages { get; set; }

    /// <summary>Whether to write bookmarks with the names of the pages when there are several.</summary>
    public bool IncludeBookmarks { get; set; } = true;

    /// <summary>Directories to look for fonts in, instead of those of the operating system. An empty list leaves the built-in fonts only.</summary>
    public IReadOnlyList<string>? FontDirectories { get; set; }
}
