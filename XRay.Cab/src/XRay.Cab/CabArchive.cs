using System.Buffers.Binary;
using System.Text;
using XRay.Cab.Internal;

namespace XRay.Cab;

/// <summary>
/// A Microsoft Cabinet file, open for reading. One thread at a time may use it and the streams opened from it.
/// </summary>
/// <remarks>Started as a port of cabfile/cabfile.go of google/go-cabfile (Apache-2.0); the format is [MS-CAB].</remarks>
public sealed class CabArchive : IDisposable
{
    private const int HeaderLength = 36;
    private const int FolderLength = 8;
    private const int EntryLength = 16;
    private const int MaxNameLength = 1024; // [MS-CAB] allows 256 bytes

    private const int HasPreviousFlag = 1;
    private const int HasNextFlag = 2;
    private const int HasReserveFlag = 4;

    // Values of a file's folder index for files that other cabinets of the set hold a part of
    private const int ContinuedFromPrevious = 0xFFFD;
    private const int ContinuedToNext = 0xFFFE;
    private const int ContinuedBothWays = 0xFFFF;

    private const int Utf8NameAttribute = 0x80;
    private const int FileAttributeMask = 0x27;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly long _start;
    private readonly int _blockReserve;
    private FolderReader? _idle; // what the last closed stream read with, so that the next file goes on from there
    private bool _disposed;

    private CabArchive(Stream stream, bool leaveOpen, CancellationToken cancellationToken)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _start = stream.Position;

        Span<byte> header = stackalloc byte[HeaderLength];

        if (stream.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false) < HeaderLength || !IsCab(header))
        {
            throw new CabFormatException("This is not a cabinet file.");
        }

        if (header[25] != 1)
        {
            throw new CabFormatException($"Cabinet version {header[25]}.{header[24]} is not supported.");
        }

        long entriesOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        int folderCount = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
        int entryCount = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
        int folderReserve = 0;

        SetId = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
        SetIndex = BinaryPrimitives.ReadUInt16LittleEndian(header[34..]);

        if ((flags & HasReserveFlag) != 0)
        {
            Span<byte> reserve = stackalloc byte[4];
            Fill(reserve);
            folderReserve = reserve[2];
            _blockReserve = reserve[3];
            stream.Seek(BinaryPrimitives.ReadUInt16LittleEndian(reserve), SeekOrigin.Current);
        }

        if ((flags & HasPreviousFlag) != 0)
        {
            PreviousCabinet = ReadName(utf8: false);
            ReadName(utf8: false); // the label of its disk
        }

        if ((flags & HasNextFlag) != 0)
        {
            NextCabinet = ReadName(utf8: false);
            ReadName(utf8: false);
        }

        var folders = new List<CabFolder>();
        Span<byte> record = stackalloc byte[EntryLength];

        for (int i = 0; i < folderCount; i++)
        {
            Fill(record[..FolderLength]);
            int type = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
            folders.Add(new CabFolder(
                BinaryPrimitives.ReadUInt32LittleEndian(record),
                BinaryPrimitives.ReadUInt16LittleEndian(record[4..]),
                (CabCompression)(type & 0xF),
                (type >> 8) & 0x1F));
            stream.Seek(folderReserve, SeekOrigin.Current);
        }

        if (entriesOffset > stream.Length - _start)
        {
            throw new CabFormatException("The cabinet ends before its list of files.");
        }

        stream.Position = _start + entriesOffset;
        var entries = new List<CabEntry>();

        for (int i = 0; i < entryCount; i++)
        {
            if ((i & 0xFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            Fill(record);
            int folderIndex = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]);
            int attributes = BinaryPrimitives.ReadUInt16LittleEndian(record[14..]);
            bool spanned = folderIndex is ContinuedFromPrevious or ContinuedToNext or ContinuedBothWays;

            CabFolder? folder = folderIndex switch
            {
                ContinuedFromPrevious or ContinuedBothWays => folders.FirstOrDefault(),
                ContinuedToNext => folders.LastOrDefault(),
                _ when folderIndex < folders.Count => folders[folderIndex],
                _ => null,
            };

            entries.Add(new CabEntry(
                this,
                ReadName((attributes & Utf8NameAttribute) != 0),
                BinaryPrimitives.ReadUInt32LittleEndian(record),
                BinaryPrimitives.ReadUInt32LittleEndian(record[4..]),
                ReadTime(BinaryPrimitives.ReadUInt16LittleEndian(record[10..]), BinaryPrimitives.ReadUInt16LittleEndian(record[12..])),
                (FileAttributes)(attributes & FileAttributeMask),
                folder,
                spanned));
        }

        Entries = entries;
    }

    /// <summary>The files, in the order they are stored.</summary>
    public IReadOnlyList<CabEntry> Entries { get; }

    /// <summary>The number shared by the cabinets of a set.</summary>
    public int SetId { get; }

    /// <summary>Which cabinet of its set this is, from 0.</summary>
    public int SetIndex { get; }

    /// <summary>The file name of the previous cabinet of the set, or null.</summary>
    public string? PreviousCabinet { get; }

    /// <summary>The file name of the next cabinet of the set, or null.</summary>
    public string? NextCabinet { get; }

    /// <summary>Whether the data starts like a cabinet.</summary>
    public static bool IsCab(ReadOnlySpan<byte> data) => data.StartsWith("MSCF"u8);

    /// <summary>Opens a cabinet file.</summary>
    /// <exception cref="CabFormatException">It is not a cabinet, or it is damaged.</exception>
    public static CabArchive Open(string path, CancellationToken cancellationToken = default) =>
        Open(File.OpenRead(path), leaveOpen: false, cancellationToken);

    /// <summary>Opens a cabinet in memory.</summary>
    /// <exception cref="CabFormatException">It is not a cabinet, or it is damaged.</exception>
    public static CabArchive Open(byte[] data, CancellationToken cancellationToken = default) =>
        Open(new MemoryStream(data, writable: false), leaveOpen: false, cancellationToken);

    /// <summary>Opens the cabinet at the current position of a stream that can seek.</summary>
    /// <param name="stream">The stream. The archive reads from it until it is disposed.</param>
    /// <param name="leaveOpen">Whether the stream stays open when the archive is disposed.</param>
    /// <param name="cancellationToken">Cancels reading the list of files.</param>
    /// <exception cref="CabFormatException">It is not a cabinet, or it is damaged.</exception>
    public static CabArchive Open(Stream stream, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (!stream.CanSeek)
        {
            throw new ArgumentException("The stream must be able to seek.", nameof(stream));
        }

        try
        {
            return new CabArchive(stream, leaveOpen, cancellationToken);
        }
        catch
        {
            if (!leaveOpen)
            {
                stream.Dispose();
            }

            throw;
        }
    }

    /// <summary>Closes the archive, and the stream unless it was to stay open.</summary>
    public void Dispose()
    {
        _disposed = true;
        _idle = null;

        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }

    internal Stream Open(CabEntry entry, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (entry.IsSpanned)
        {
            throw new CabFormatException($"'{entry.Name}' is spread over several cabinets, which is not supported.");
        }

        if (entry.Folder is not { } folder)
        {
            throw new CabFormatException($"'{entry.Name}' is in a folder the cabinet does not have.");
        }

        FolderReader? reader = _idle;
        _idle = null;

        if (reader is null || reader.Folder != folder || reader.Position > entry.Offset)
        {
            reader = new FolderReader(_stream, _start, folder, _blockReserve);
        }

        return new CabEntryStream(this, reader, entry, cancellationToken);
    }

    internal void Return(FolderReader reader) => _idle = _disposed ? null : reader;

    private void Fill(Span<byte> buffer)
    {
        if (_stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length)
        {
            throw new CabFormatException("The cabinet ends inside its list of files.");
        }
    }

    private string ReadName(bool utf8)
    {
        Span<byte> buffer = stackalloc byte[MaxNameLength];
        int length = 0;

        while (true)
        {
            int value = _stream.ReadByte();

            if (value < 0)
            {
                throw new CabFormatException("The cabinet ends inside its list of files.");
            }

            if (value == 0)
            {
                break;
            }

            if (length == buffer.Length)
            {
                throw new CabFormatException("A file name of the cabinet has no end.");
            }

            buffer[length++] = (byte)value;
        }

        ReadOnlySpan<byte> name = buffer[..length];

        if (utf8)
        {
            return Encoding.UTF8.GetString(name);
        }

        // Without the flag a name is in the code page of the machine that made the cabinet, which is not recorded. Some tools
        // write UTF-8 and forget the flag, and other text is hardly ever valid UTF-8.
        try
        {
            return StrictUtf8.GetString(name);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(name);
        }
    }

    private static DateTime? ReadTime(int date, int time)
    {
        int year = 1980 + (date >> 9);
        int month = (date >> 5) & 0xF;
        int day = date & 0x1F;
        int hour = time >> 11;
        int minute = (time >> 5) & 0x3F;
        int second = (time & 0x1F) * 2;

        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) && hour < 24 && minute < 60 && second < 60
            ? new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified)
            : null;
    }
}
