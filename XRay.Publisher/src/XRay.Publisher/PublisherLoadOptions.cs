namespace XRay.Publisher;

/// <summary>Limits for reading a publication. The defaults suit files from an untrusted source.</summary>
public sealed class PublisherLoadOptions
{
    /// <summary>The most bytes the compressed pictures of a file may expand to, all together.</summary>
    public long MaxDecompressedSize { get; set; } = 1024L * 1024 * 1024;

    /// <summary>The most bytes one stream or one picture may have.</summary>
    public long MaxPartSize { get; set; } = 256L * 1024 * 1024;

    /// <summary>The most objects a file may hold, those of its master pages included.</summary>
    public int MaxShapes { get; set; } = 500_000;

    /// <summary>The most records and fields a file may hold.</summary>
    public long MaxRecords { get; set; } = 50_000_000;

    /// <summary>The most characters of text a file may hold.</summary>
    public int MaxCharacters { get; set; } = 50_000_000;

    /// <summary>The most items (paths, texts, pictures) one page may draw. A page over it is cut, with a warning.</summary>
    public int MaxDrawItems { get; set; } = 1_000_000;

    /// <summary>The most pixels of a picture that has to be decoded.</summary>
    public int MaxImagePixels { get; set; } = 100_000_000;

    /// <summary>The most warnings kept in <see cref="PublisherDocument.Warnings"/>.</summary>
    public int MaxWarnings { get; set; } = 200;
}
