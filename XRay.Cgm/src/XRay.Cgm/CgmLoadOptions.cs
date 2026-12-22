namespace XRay.Cgm;

/// <summary>Limits for reading a metafile. The defaults suit files from an untrusted source.</summary>
public sealed class CgmLoadOptions
{
    /// <summary>The largest size, in bytes, a compressed metafile (.cgmz, .cgm.gz) may expand to.</summary>
    public long MaxDecompressedSize { get; set; } = 512L * 1024 * 1024;

    /// <summary>The most items (shapes, texts, images) one metafile may draw, copies of segments included.</summary>
    public int MaxItems { get; set; } = 5_000_000;

    /// <summary>The most cells one cell array, pattern or tile may have.</summary>
    public int MaxCells { get; set; } = 100_000_000;

    /// <summary>The most warnings kept in <see cref="CgmDocument.Warnings"/>.</summary>
    public int MaxWarnings { get; set; } = 200;
}
