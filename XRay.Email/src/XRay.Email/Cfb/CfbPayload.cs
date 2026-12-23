namespace XRay.Email.Cfb;

/// <summary>The content of a stream of a container, read when the container is written.</summary>
internal abstract class CfbPayload
{
    public static readonly CfbPayload Empty = new Bytes([]);

    public abstract int Length { get; }

    /// <summary>Fills <paramref name="buffer"/> from <paramref name="offset"/>; the range is always inside the content.</summary>
    public abstract void Read(int offset, Span<byte> buffer, CancellationToken cancellationToken);

    public static CfbPayload Of(byte[] data) => new Bytes(data);

    /// <summary>The first <paramref name="length"/> bytes.</summary>
    public CfbPayload Take(int length) => length == Length ? this : new Start(this, length);

    private sealed class Start(CfbPayload payload, int length) : CfbPayload
    {
        public override int Length => length;

        public override void Read(int offset, Span<byte> buffer, CancellationToken cancellationToken) => payload.Read(offset, buffer, cancellationToken);
    }

    private sealed class Bytes(byte[] data) : CfbPayload
    {
        public override int Length => data.Length;

        public override void Read(int offset, Span<byte> buffer, CancellationToken cancellationToken) => data.AsSpan(offset, buffer.Length).CopyTo(buffer);
    }
}
