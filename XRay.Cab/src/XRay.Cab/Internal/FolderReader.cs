using System.Buffers.Binary;
using System.IO.Compression;

namespace XRay.Cab.Internal;

/// <summary>Unpacks a folder block by block, forward only. It keeps one block, and for LZX its window.</summary>
internal sealed class FolderReader
{
    /// <summary>What a block unpacks to at most.</summary>
    public const int MaxBlockLength = 32768;

    private const int MaxStoredLength = MaxBlockLength + 6144; // [MS-CAB] 2.5
    private const int BlockHeaderLength = 8;
    private const int StoredBlockHeaderLength = 5; // of Deflate

    private readonly Stream _stream;
    private readonly long _start;
    private readonly int _blockReserve;
    private readonly byte[] _header;
    private readonly byte[] _stored = new byte[MaxStoredLength];
    private readonly byte[] _block = new byte[MaxBlockLength];
    private readonly LzxDecoder? _lzx;
    private readonly byte[]? _primed; // MSZIP: the previous block as a stored block of Deflate, then the block itself
    private long _next;
    private int _blockIndex;
    private int _length;
    private int _offset;

    public FolderReader(Stream stream, long start, CabFolder folder, int blockReserve)
    {
        _stream = stream;
        _start = start;
        _blockReserve = blockReserve;
        _header = new byte[BlockHeaderLength + blockReserve];
        _next = folder.DataOffset;
        Folder = folder;

        switch (folder.Compression)
        {
            case CabCompression.None:
                break;
            case CabCompression.MSZip:
                _primed = new byte[StoredBlockHeaderLength + MaxBlockLength + MaxStoredLength];
                break;
            case CabCompression.Lzx:
                _lzx = new LzxDecoder(folder.WindowBits);
                break;
            default:
                throw new CabFormatException($"{folder.Compression} compression is not supported.");
        }
    }

    public CabFolder Folder { get; }

    /// <summary>How much of the unpacked folder was read or skipped.</summary>
    public long Position { get; private set; }

    public void SkipTo(long position, CancellationToken cancellationToken)
    {
        while (Position < position)
        {
            if (_offset == _length && !NextBlock(cancellationToken))
            {
                throw new CabFormatException("A file of the cabinet starts after the end of its folder.");
            }

            Advance((int)Math.Min(position - Position, _length - _offset));
        }
    }

    public int Read(Span<byte> buffer, CancellationToken cancellationToken)
    {
        if (_offset == _length && !NextBlock(cancellationToken))
        {
            return 0;
        }

        int count = Math.Min(buffer.Length, _length - _offset);
        _block.AsSpan(_offset, count).CopyTo(buffer);
        Advance(count);
        return count;
    }

    private void Advance(int count)
    {
        _offset += count;
        Position += count;
    }

    /// <returns>False at the end of the folder.</returns>
    private bool NextBlock(CancellationToken cancellationToken)
    {
        do
        {
            if (_blockIndex == Folder.BlockCount)
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReadBlock();
        }
        while (_length == 0);

        return true;
    }

    private void ReadBlock()
    {
        int previousLength = _length;
        _length = 0; // so that a failure is not taken for data
        _offset = 0;

        if (_next > _stream.Length - _start)
        {
            throw new CabFormatException("A block of the cabinet starts after its end.");
        }

        _stream.Position = _start + _next;
        Fill(_header);

        uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(_header);
        int storedLength = BinaryPrimitives.ReadUInt16LittleEndian(_header.AsSpan(4));
        int length = BinaryPrimitives.ReadUInt16LittleEndian(_header.AsSpan(6));

        if (storedLength > MaxStoredLength || length > MaxBlockLength)
        {
            throw new CabFormatException("A block of the cabinet is larger than the format allows.");
        }

        Span<byte> stored = _stored.AsSpan(0, storedLength);
        Fill(stored);

        // 0 says that no checksum was written
        if (checksum != 0 && Checksum(_header.AsSpan(4), Checksum(stored, 0)) != checksum)
        {
            throw new CabFormatException("A block of the cabinet is damaged: its checksum is wrong.");
        }

        Span<byte> block = _block.AsSpan(0, length);

        switch (Folder.Compression)
        {
            case CabCompression.None when storedLength == length:
                stored.CopyTo(block);
                break;
            case CabCompression.MSZip:
                Inflate(stored, previousLength, block);
                break;
            case CabCompression.Lzx:
                _lzx!.Decode(stored, block);
                break;
            default:
                throw new CabFormatException("A block of the cabinet has two different lengths.");
        }

        _next += _header.Length + storedLength;
        _blockIndex++;
        _length = length;
    }

    /// <summary>
    /// A block of MSZIP is a Deflate stream of its own that may refer back into the block before it. DeflateStream takes no
    /// dictionary, so the previous block goes in front as a stored block, and what comes out of it is skipped.
    /// </summary>
    /// <param name="stored">The block, with its signature.</param>
    /// <param name="previousLength">The length of the previous block, which <paramref name="block"/> still holds.</param>
    /// <param name="block">Receives the unpacked block.</param>
    private void Inflate(ReadOnlySpan<byte> stored, int previousLength, Span<byte> block)
    {
        if (!stored.StartsWith("CK"u8))
        {
            throw new CabFormatException("A block of the cabinet is not MSZIP.");
        }

        Span<byte> primed = _primed;
        primed[0] = 0; // not the last block, stored
        BinaryPrimitives.WriteUInt16LittleEndian(primed[1..], (ushort)previousLength);
        BinaryPrimitives.WriteUInt16LittleEndian(primed[3..], (ushort)~previousLength);
        _block.AsSpan(0, previousLength).CopyTo(primed[StoredBlockHeaderLength..]);
        stored[2..].CopyTo(primed[(StoredBlockHeaderLength + previousLength)..]);

        using var input = new MemoryStream(_primed!, 0, StoredBlockHeaderLength + previousLength + stored.Length - 2, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);

        try
        {
            if (deflate.ReadAtLeast(_block.AsSpan(0, previousLength), previousLength, throwOnEndOfStream: false) < previousLength
                || deflate.ReadAtLeast(block, block.Length, throwOnEndOfStream: false) < block.Length)
            {
                throw new CabFormatException("A block of the cabinet ends too early.");
            }
        }
        catch (InvalidDataException e)
        {
            throw new CabFormatException("A block of the cabinet is damaged.", e);
        }
    }

    private void Fill(Span<byte> buffer)
    {
        if (_stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length)
        {
            throw new CabFormatException("The cabinet ends inside a block.");
        }
    }

    /// <summary>The checksum of [MS-CAB] 3.1: exclusive or of the 32-bit words, the last one to three bytes the other way round.</summary>
    private static uint Checksum(ReadOnlySpan<byte> data, uint seed)
    {
        while (data.Length >= 4)
        {
            seed ^= BinaryPrimitives.ReadUInt32LittleEndian(data);
            data = data[4..];
        }

        uint rest = 0;

        foreach (byte value in data)
        {
            rest = (rest << 8) | value;
        }

        return seed ^ rest;
    }
}
