using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace XRay.Pdf.IO;

/// <summary>
/// A file mapped into memory: windows are views of the mapping, so parsing an object reads only the pages it touches and copies
/// nothing, whatever the size of the file.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.5.4: random access through the cross-reference table. The whole file is mapped once, read-only. A span cannot
/// exceed <see cref="int.MaxValue"/> bytes, so the mapping is handed out through overlapping segments that start every 1 GiB and
/// reach up to 2 GiB: a window from any offset has at least 1 GiB (or the rest of the file) in it.
/// </para>
/// <para>
/// Reads copy out of the mapping while holding a reference on it, and the parsers use windows inside <see cref="HoldWindows"/>, so
/// disposing the source while another thread reads or parses makes that thread throw <see cref="ObjectDisposedException"/> or
/// complete, never fault; the last reference unmaps. The file must not be truncated while it is open: the operating system raises an
/// access violation for a page that is gone, which ends the process.
/// </para>
/// <para>ISO 32000-2 §7.5.1.</para>
/// </remarks>
internal sealed unsafe class MappedFileSource : PdfSource
{
    private const long SegmentStride = 1L << 30;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly FileStream? _ownedFile;
    private readonly byte* _start;
    private readonly long _length;
    private readonly Segment?[] _segments;
    private int _released;

    private MappedFileSource(MemoryMappedFile file, MemoryMappedViewAccessor view, FileStream? ownedFile, long start, long length)
    {
        _file = file;
        _view = view;
        _ownedFile = ownedFile;
        _length = length;
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _start = pointer + view.PointerOffset + start;
        _segments = new Segment?[(int)((length + SegmentStride - 1) / SegmentStride)];
    }

    /// <inheritdoc/>
    public override long Length => _length;

    /// <summary>Maps <paramref name="file"/> from its current position to its end.</summary>
    /// <param name="file">The file; it must be readable.</param>
    /// <param name="ownsFile">Whether the source disposes the file.</param>
    /// <returns>The source, or <see langword="null"/> when the platform or the file cannot be mapped.</returns>
    public static PdfSource? TryCreate(FileStream file, bool ownsFile)
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            return null;
        }

        long start = file.Position;
        long length = file.Length - start;
        if (length <= 0)
        {
            if (ownsFile)
            {
                file.Dispose();
            }

            return FromMemory(ReadOnlyMemory<byte>.Empty);
        }

        MemoryMappedFile? mapping = null;
        try
        {
            mapping = MemoryMappedFile.CreateFromFile(file, mapName: null, capacity: 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
            MemoryMappedViewAccessor view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            // The file may have been cut since its length was read: nothing past the view may be handed out.
            length = Math.Min(length, view.Capacity - start);
            if (length <= 0)
            {
                view.Dispose();
                mapping.Dispose();
                return null;
            }

            return new MappedFileSource(mapping, view, ownsFile ? file : null, start, length);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException)
        {
            mapping?.Dispose();
            return null;
        }
    }

    /// <inheritdoc/>
    public override int Read(long offset, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (offset < 0 || offset >= _length)
        {
            return 0;
        }

        int count = (int)Math.Min(destination.Length, _length - offset);
        bool added = false;
        try
        {
            // Holds the mapping open across the copy: Dispose unmaps only after the last reader releases it.
            _view.SafeMemoryMappedViewHandle.DangerousAddRef(ref added);
            new ReadOnlySpan<byte>(_start + offset, count).CopyTo(destination);
        }
        finally
        {
            if (added)
            {
                _view.SafeMemoryMappedViewHandle.DangerousRelease();
            }
        }

        return count;
    }

    /// <inheritdoc/>
    public override ReadOnlyMemory<byte> GetWindow(long offset, int minimumLength)
    {
        ThrowIfDisposed();
        if (offset < 0 || offset >= _length)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        int index = (int)(offset / SegmentStride);
        Segment segment = Volatile.Read(ref _segments[index]) ?? CreateSegment(index);
        return segment.Memory[(int)(offset - (index * SegmentStride))..];
    }

    /// <inheritdoc/>
    public override WindowHold HoldWindows()
    {
        ThrowIfDisposed();
        bool added = false;
        _view.SafeMemoryMappedViewHandle.DangerousAddRef(ref added);
        return new WindowHold(_view.SafeMemoryMappedViewHandle);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        // Once, whatever thread comes first: releasing the pointer again would take away the reference of a read in progress.
        if (disposing && Interlocked.Exchange(ref _released, 1) == 0)
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
            _ownedFile?.Dispose();
        }

        base.Dispose(disposing);
    }

    private Segment CreateSegment(int index)
    {
        long start = index * SegmentStride;
        var segment = new Segment(_view.SafeMemoryMappedViewHandle, _start + start, (int)Math.Min(int.MaxValue, _length - start));
        return Interlocked.CompareExchange(ref _segments[index], segment, null) ?? segment;
    }

    /// <summary>Up to 2 GiB of the mapping as <see cref="Memory{T}"/>.</summary>
    private sealed class Segment(SafeHandle view, byte* pointer, int length) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan()
        {
            ObjectDisposedException.ThrowIf(view.IsClosed, typeof(MappedFileSource));
            return new(pointer, length);
        }

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            ObjectDisposedException.ThrowIf(view.IsClosed, typeof(MappedFileSource));
            return new(pointer + elementIndex);
        }

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
