using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Buffers that touch a page the process may not access: a kernel that reads or writes one element outside its spans ends the test
/// process there, where an array next to other arrays would hide it. Several buffers are placed one after the other, each in its own
/// pages, all of them either ending where the next, inaccessible page starts or starting where the inaccessible one before them ends.
/// </summary>
/// <remarks>
/// <c>mmap</c> and <c>mprotect</c> on 64-bit Linux and macOS, found by symbol lookup as <see cref="ThreadProcessorTime"/> does;
/// <see cref="IsSupported"/> is <see langword="false"/> elsewhere.
/// </remarks>
public sealed unsafe class GuardedPages : IDisposable
{
    private const int ReadWrite = 3;

    private static readonly nint Map = Symbol("mmap");
    private static readonly nint Protect = Symbol("mprotect");
    private static readonly nint Unmap = Symbol("munmap");

    private readonly byte* _start;
    private readonly int _slotBytes;
    private readonly int _usable;
    private readonly int[] _lengths;
    private int _used;

    /// <summary>Maps room for <paramref name="buffers"/> buffers of at most <paramref name="bytes"/> bytes each.</summary>
    /// <param name="buffers">The most buffers placed between two calls of <see cref="Clear"/>.</param>
    /// <param name="bytes">The most bytes one buffer takes.</param>
    public GuardedPages(int buffers, int bytes)
    {
        int page = Environment.SystemPageSize;
        _usable = (bytes + page - 1) / page * page;
        _slotBytes = _usable + page;
        _lengths = new int[buffers];

        // MAP_PRIVATE | MAP_ANONYMOUS, PROT_NONE; then each slot's pages but its first are made accessible.
        var map = (delegate* unmanaged<void*, nuint, int, int, int, long, byte*>)Map;
        _start = map(null, Size, 0, OperatingSystem.IsMacOS() ? 0x1002 : 0x22, -1, 0);
        if ((nint)_start == -1)
        {
            throw new InvalidOperationException("mmap failed.");
        }

        var protect = (delegate* unmanaged<byte*, nuint, int, int>)Protect;
        for (int i = 0; i < buffers; i++)
        {
            if (protect(_start + ((long)i * _slotBytes) + page, (nuint)_usable, ReadWrite) != 0)
            {
                throw new InvalidOperationException("mprotect failed.");
            }
        }
    }

    /// <summary>Gets whether the platform has what this class needs.</summary>
    public static bool IsSupported => Map != 0 && Protect != 0 && Unmap != 0;

    /// <summary>Gets or sets whether buffers end at an inaccessible page (<see langword="true"/>) or start after one.</summary>
    public bool AtEnd { get; set; } = true;

    private nuint Size => (nuint)(((long)_slotBytes * _lengths.Length) + Environment.SystemPageSize);

    /// <summary>Forgets the buffers placed so far.</summary>
    public void Clear() => _used = 0;

    /// <summary>Places a copy of <paramref name="contents"/> in the next buffer.</summary>
    /// <returns>The buffer, exactly as long as <paramref name="contents"/>.</returns>
    public Span<T> Place<T>(ReadOnlySpan<T> contents)
        where T : unmanaged
    {
        int bytes = checked(contents.Length * Unsafe.SizeOf<T>());
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, _usable, nameof(contents));
        _lengths[_used] = bytes;
        var span = new Span<T>(SlotStart(_used++), contents.Length);
        contents.CopyTo(span);
        return span;
    }

    /// <summary>The bytes of every buffer placed, in order: what a kernel left in its inputs and outputs.</summary>
    /// <returns>A copy.</returns>
    public byte[] Snapshot()
    {
        var all = new List<byte>();
        for (int i = 0; i < _used; i++)
        {
            all.AddRange(new ReadOnlySpan<byte>(SlotStart(i), _lengths[i]));
        }

        return [.. all];
    }

    /// <inheritdoc/>
    public void Dispose() => _ = ((delegate* unmanaged<byte*, nuint, int>)Unmap)(_start, Size);

    private static nint Symbol(string name) =>
        (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && Environment.Is64BitProcess
        && NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), name, out nint export) ? export : 0;

    private byte* SlotStart(int slot) =>
        _start + ((long)slot * _slotBytes) + Environment.SystemPageSize + (AtEnd ? _usable - _lengths[slot] : 0);
}
