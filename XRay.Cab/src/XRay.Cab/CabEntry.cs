namespace XRay.Cab;

/// <summary>How a folder of a cabinet is compressed.</summary>
public enum CabCompression
{
    /// <summary>Not compressed.</summary>
    None = 0,

    /// <summary>MSZIP: Deflate in blocks of 32 KB.</summary>
    MSZip = 1,

    /// <summary>Quantum. Its files are listed and cannot be opened.</summary>
    Quantum = 2,

    /// <summary>LZX.</summary>
    Lzx = 3,
}

/// <summary>A file in a cabinet.</summary>
public sealed class CabEntry
{
    internal CabEntry(CabArchive archive, string name, long length, long offset, DateTime? lastWriteTime, FileAttributes attributes, CabFolder? folder, bool isSpanned)
    {
        Archive = archive;
        Name = name;
        Length = length;
        Offset = offset;
        LastWriteTime = lastWriteTime;
        Attributes = attributes;
        Folder = folder;
        IsSpanned = isSpanned;
    }

    /// <summary>
    /// The name as it is stored, with <c>\</c> between folders. It comes from the file: it may hold <c>..</c> or a drive, so do
    /// not use it as a path without checking it.
    /// </summary>
    public string Name { get; }

    /// <summary>The unpacked size in bytes, as the cabinet states it.</summary>
    public long Length { get; }

    /// <summary>The time the file was changed, in the local time of whoever made the cabinet. Null when it is not a valid date.</summary>
    public DateTime? LastWriteTime { get; }

    /// <summary>Read-only, hidden, system and archive.</summary>
    public FileAttributes Attributes { get; }

    /// <summary>How the file is compressed. Null when the cabinet does not hold its folder.</summary>
    public CabCompression? Compression => Folder?.Compression;

    /// <summary>The file starts in the previous cabinet of a set or goes on in the next one. It cannot be opened.</summary>
    public bool IsSpanned { get; }

    internal CabArchive Archive { get; }

    internal CabFolder? Folder { get; }

    /// <summary>Where the file starts in its unpacked folder.</summary>
    internal long Offset { get; }

    /// <summary>
    /// Opens the file. The stream reads forward only. A folder is one compressed stream, so files are cheapest to read in the order
    /// of <see cref="CabArchive.Entries"/>, each disposed before the next is opened.
    /// </summary>
    /// <param name="cancellationToken">Cancels reading the stream, too.</param>
    /// <exception cref="CabFormatException">The file cannot be read. Reading the stream throws it as well when the data is damaged.</exception>
    public Stream Open(CancellationToken cancellationToken = default) => Archive.Open(this, cancellationToken);
}

/// <summary>A folder of a cabinet: one compressed stream with several files in it.</summary>
/// <param name="DataOffset">Where its first block is in the cabinet.</param>
/// <param name="BlockCount">How many blocks it has.</param>
/// <param name="Compression">The kind of compression.</param>
/// <param name="WindowBits">For LZX, how far back it refers, as a power of two.</param>
internal sealed record CabFolder(long DataOffset, int BlockCount, CabCompression Compression, int WindowBits);
