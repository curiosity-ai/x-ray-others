namespace XRay.Email.Cfb;

/// <summary>
/// A container whose layout is decided and whose sectors are produced as they are read: the header, then runs of
/// consecutive sectors that each hold one piece of content.
/// </summary>
internal sealed class CfbImage(byte[] header, int sectorSize)
{
    private readonly List<(int FirstSector, int Count, CfbPayload Payload)> _runs = [];

    public int SectorSize => sectorSize;

    public int SectorCount { get; private set; }

    /// <summary>The size of the file: the header fills the place of one sector.</summary>
    public long Length => (long)sectorSize * (SectorCount + 1L);

    /// <summary>Adds the next sectors, which hold <paramref name="payload"/> padded with zeros.</summary>
    public void Add(CfbPayload payload, int count)
    {
        if (count > 0)
        {
            _runs.Add((SectorCount, count, payload));
            SectorCount += count;
        }
    }

    /// <summary>Reads at most to the end of the piece of content that <paramref name="position"/> is in. Returns 0 at the end of the file.</summary>
    public int Read(long position, Span<byte> buffer, CancellationToken cancellationToken)
    {
        if (position < sectorSize)
        {
            var count = Math.Min(buffer.Length, sectorSize - (int)position);
            header.AsSpan((int)position, count).CopyTo(buffer);
            return count;
        }

        if (position >= Length)
        {
            return 0;
        }

        var run = _runs[FindRun((int)((position / sectorSize) - 1))];
        var offset = position - ((run.FirstSector + 1L) * sectorSize);
        var available = ((long)run.Count * sectorSize) - offset;
        buffer = buffer[..(int)Math.Min(buffer.Length, available)];

        var content = (int)Math.Clamp(run.Payload.Length - offset, 0, buffer.Length);
        if (content > 0)
        {
            run.Payload.Read((int)offset, buffer[..content], cancellationToken);
        }

        buffer[content..].Clear();
        return buffer.Length;
    }

    private int FindRun(int sector)
    {
        int low = 0, high = _runs.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_runs[middle].FirstSector <= sector)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }
}
