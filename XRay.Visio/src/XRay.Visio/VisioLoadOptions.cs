namespace XRay.Visio;

/// <summary>Limits for reading a drawing. The defaults suit files from an untrusted source.</summary>
public sealed class VisioLoadOptions
{
    /// <summary>The most bytes the parts of a file may expand to, all together.</summary>
    public long MaxDecompressedSize { get; set; } = 1024L * 1024 * 1024;

    /// <summary>The most bytes one part (a page, a picture) may expand to.</summary>
    public long MaxPartSize { get; set; } = 256L * 1024 * 1024;

    /// <summary>The most shapes a file may hold, those of its masters included.</summary>
    public int MaxShapes { get; set; } = 500_000;

    /// <summary>The most ShapeSheet cells a file may hold.</summary>
    public long MaxCells { get; set; } = 50_000_000;

    /// <summary>The most items (paths, texts, pictures) one page may draw. A page over it is cut, with a warning.</summary>
    public int MaxDrawItems { get; set; } = 1_000_000;

    /// <summary>The most pixels of a picture that has to be decoded.</summary>
    public int MaxImagePixels { get; set; } = 100_000_000;

    /// <summary>The most warnings kept in <see cref="VisioDocument.Warnings"/>.</summary>
    public int MaxWarnings { get; set; } = 200;
}
