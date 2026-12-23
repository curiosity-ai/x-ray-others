namespace XRay.Email.Cfb;

public sealed class CfbStream : CfbNode
{
    public CfbStream(string name, byte[]? data = null)
        : base(name)
    {
        Data = data ?? [];
    }

    public byte[] Data { get; set; }

    /// <summary>Content that is fetched when the container is written. It takes the place of <see cref="Data"/>.</summary>
    internal CfbPayload? Deferred { get; init; }
}
