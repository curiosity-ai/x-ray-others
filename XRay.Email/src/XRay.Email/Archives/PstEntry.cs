using System.Buffers.Binary;
using System.Security.Cryptography;
using XRay.Email.Archives.Pst;
using XRay.Email.Cfb;
using XRay.Email.Msg;
using XRay.Email.Msg.Mime;

namespace XRay.Email.Archives;

/// <summary>One item of an Outlook store as a message file: mail, or a contact, an appointment, a task, a note, a journal entry.</summary>
public sealed class PstEntry : MailArchiveEntry
{
    private readonly PstArchive _archive;
    private readonly PstNode _node;
    private readonly bool _isEml;

    internal PstEntry(PstArchive archive, PstItem item)
        : base(item.Folder + EntryNames.File(item.Subject, item.Node.Id, archive.IsEml(item.MessageClass) ? "eml" : "msg"), item.Subject, item.Date)
    {
        _archive = archive;
        _node = item.Node;
        _isEml = archive.IsEml(item.MessageClass);
        MessageClass = item.MessageClass;
        StoredSize = item.Size;
    }

    /// <summary>The id of the message in the store. It does not change while the message is in the store.</summary>
    public uint NodeId => _node.Id;

    /// <summary>What the item is, such as <c>IPM.Note</c> (mail), <c>IPM.Contact</c> or <c>IPM.Appointment</c>.</summary>
    public string? MessageClass { get; }

    /// <summary>The size that Outlook shows for the item, or null. The file is somewhat larger.</summary>
    public long? StoredSize { get; }

    /// <summary>Always null: the store does not say how large the file is.</summary>
    public override long? Length => null;

    /// <inheritdoc/>
    public override long GetLength(CancellationToken cancellationToken = default)
    {
        using var stream = Open(cancellationToken);
        return stream.Length;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The stream can seek. An Outlook message is laid out by this call and its large contents are fetched from the store as they
    /// are read. A block of an attachment that is damaged reads as zeros and is reported in <see cref="PstArchive.Issues"/>. An
    /// Internet message is written whole by this call, on disk above 1 MB.
    /// </remarks>
    public override Stream Open(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Stream message;
        try
        {
            message = CfbWriter.OpenRead(new MsgBuilder(_archive.Store, Path, cancellationToken).Build(_node), cancellationToken);
        }
        catch (Exception exception) when (exception is CfbException or OverflowException)
        {
            throw new MailArchiveException("The message cannot be written: " + exception.Message, exception);
        }

        return _isEml ? ToEml(message, cancellationToken) : message;
    }

    private SpillStream ToEml(Stream message, CancellationToken cancellationToken)
    {
        // Boundaries have to be the same every time, and different for different messages
        Span<byte> seed = stackalloc byte[20];
        _archive.Store.RecordKey.CopyTo(seed);
        BinaryPrimitives.WriteUInt32LittleEndian(seed[16..], _node.Id);

        var output = new SpillStream();
        try
        {
            using var _ = message;
            using var mapi = MapiMessage.FromStream(message, cancellationToken);
            mapi.SaveToEml(output, new MimeBoundaryFactory(Convert.ToHexString(SHA256.HashData(seed).AsSpan(0, 8))), cancellationToken);
            return output.PrepareForReading();
        }
        catch (Exception exception) when (exception is CfbException or MsgException)
        {
            output.Dispose();
            throw new MailArchiveException("The message cannot be converted: " + exception.Message, exception);
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }
}
