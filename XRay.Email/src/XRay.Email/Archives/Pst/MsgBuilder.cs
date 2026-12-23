using System.Buffers.Binary;
using XRay.Email.Cfb;
using XRay.Email.Msg;
using static XRay.Email.Archives.Pst.PstBinary;

namespace XRay.Email.Archives.Pst;

/// <summary>
/// Turns a message of a store into the MSG file of it ([MS-OXMSG]). Both hold the same MAPI properties, so they are copied
/// as they are and not interpreted. Contents above 4 KB stay in the store until the file is read.
/// </summary>
internal sealed class MsgBuilder(PstStore store, string location, CancellationToken cancellationToken)
{
    private const int MaxEmbeddedDepth = 32;
    private const int MaxItems = 2_000_000; // properties, recipients and attachments
    private const int MaxMultiValue = 1 << 26;
    private const uint RecipientTable = 0x692;
    private const uint AttachmentTable = 0x671;
    private const int AttachmentNode = 5;
    private const uint Flags = 6; // readable and writable

    private readonly MsgNamesWriter _names = new(store.Names);
    private readonly HashSet<ulong> _ancestors = [];
    private readonly CancellationToken _cancellation = cancellationToken;
    private int _items;
    private long _content;

    public CfbDocument Build(PstNode node)
    {
        var document = new CfbDocument();
        Enter(document.Root, node, headerSize: 32);
        document.Root.AddStorage(_names.Build());
        return document;
    }

    private void Enter(CfbStorage target, PstNode node, int headerSize)
    {
        if (_ancestors.Count >= MaxEmbeddedDepth || !_ancestors.Add(node.Data))
        {
            throw new MailArchiveException("Messages are nested too deep or contain themselves.");
        }

        try
        {
            AddMessage(target, node, headerSize);
        }
        finally
        {
            _ancestors.Remove(node.Data);
        }
    }

    private void AddMessage(CfbStorage target, PstNode node, int headerSize)
    {
        var properties = new PstProperties(store.File, node);
        var output = new PropertyWriter(this, target, headerSize);
        var recipients = ReadTable(properties.Subnodes, RecipientTable, "recipients");
        var attachments = ReadAttachments(properties.Subnodes);
        output.SetCounts(recipients.Count, attachments.Count);

        foreach (var property in properties.All)
        {
            if (property.Id == 0x0037 && WriteSubject(output, properties, property))
            {
                continue;
            }

            output.Add(property);
        }

        if (store.File.Wide)
        {
            // Says that the text is UTF-16. Outlook does not store it, but MSG readers look for it.
            output.AddInt32(0x340D, (properties.Int32(0x340D) ?? 0) | 0x00040000, replace: true);
        }
        else if (properties.Find(0x3FFD) is null && store.CodePageId is { } codePage)
        {
            output.AddInt32(0x3FFD, codePage);
        }

        for (var index = 0; index < recipients.Count; index++)
        {
            Count();
            var storage = target.AddStorage(new CfbStorage($"{MsgConstants.RecipientStoragePrefix}{index:X8}"));
            var writer = new PropertyWriter(this, storage, headerSize: 8);
            recipients[index].ForEach(writer.Add);
            writer.AddInt32(0x3000, index);
            writer.Finish();
        }

        for (var index = 0; index < attachments.Count; index++)
        {
            Count();
            var storage = target.AddStorage(new CfbStorage($"{MsgConstants.AttachmentStoragePrefix}{index:X8}"));
            AddAttachment(storage, attachments[index], index);
        }

        output.Finish();
    }

    // The subject starts with a marker and the length of its prefix ("RE: "), which MSG files store as properties instead
    private bool WriteSubject(PropertyWriter output, PstProperties properties, PstProperty property)
    {
        var unit = property.Type == PstProperty.Unicode ? 2 : 1;
        if (property.Type is not PstProperty.Unicode and not PstProperty.String8 || LoadSmall(property) is not { } text ||
            text.Length < 2 * unit || text[0] != 1 || (unit == 2 && text[1] != 0))
        {
            return false;
        }

        var prefix = Math.Clamp((unit == 2 ? U16(text, 2) : text[1]) - 1, 0, (text.Length / unit) - 2) * unit;
        var subject = text.AsSpan(2 * unit);
        if (subject.Length >= unit && !subject[^unit..].ContainsAnyExcept((byte)0))
        {
            subject = subject[..^unit];
            prefix = Math.Min(prefix, subject.Length);
        }

        output.AddText(property.Id, property.Type, subject);
        if (properties.Find(0x003D) is null)
        {
            output.AddText(0x003D, property.Type, subject[..prefix]);
        }

        if (properties.Find(0x0E1D) is null)
        {
            output.AddText(0x0E1D, property.Type, subject[prefix..]);
        }

        return true;
    }

    private byte[]? LoadSmall(PstProperty property)
    {
        try
        {
            if (property.Load() is { Length: < MaxMultiValue } value)
            {
                var bytes = new byte[value.Length];
                value.Read(0, bytes, _cancellation);
                return bytes;
            }
        }
        catch (MailArchiveException)
        {
            // Reported when the property is written as it is
        }

        return null;
    }

    private void AddAttachment(CfbStorage storage, PstNode node, int index)
    {
        var writer = new PropertyWriter(this, storage, headerSize: 8);
        try
        {
            var properties = new PstProperties(store.File, node);
            foreach (var property in properties.All)
            {
                if (property is { Id: 0x3701, Type: PstProperty.Object })
                {
                    AddObject(writer, storage, properties, property);
                }
                else
                {
                    writer.Add(property);
                }
            }
        }
        catch (MailArchiveException exception)
        {
            Report($"Attachment {index + 1} is damaged: {exception.Message}");
        }

        writer.AddInt32(0x0E21, index);
        writer.Finish();
    }

    /// <summary>A message or an OLE object. In a store it is a subnode, in a file it is a storage.</summary>
    private void AddObject(PropertyWriter writer, CfbStorage attachment, PstProperties properties, PstProperty property)
    {
        var node = properties.Subnodes.Find(U32(property.Heap.Get(property.ValueId).Span, 0)) ?? throw new MailArchiveException("Its content is missing.");
        if (properties.Int32(0x3705) == MapiMessage.AttachMethodEmbedded)
        {
            var storage = new CfbStorage("__substg1.0_3701000D");
            Enter(storage, node, headerSize: 24);
            attachment.AddStorage(storage);
            writer.AddEntry(0x3701, PstProperty.Object, uint.MaxValue, 1);
            return;
        }

        var data = new PstData(store.File, node.Data);
        CountContent(data.Length);
        if (TryReadContainer(data) is { } content)
        {
            var storage = new CfbStorage("__substg1.0_3701000D") { Clsid = content.Clsid, StateBits = content.StateBits };
            foreach (var child in content.Children)
            {
                storage.Children.Add(child);
            }

            attachment.AddStorage(storage);
            writer.AddEntry(0x3701, PstProperty.Object, uint.MaxValue, 4);
        }
        else
        {
            writer.AddContent(0x3701, PstProperty.Binary, data);
        }
    }

    private CfbStorage? TryReadContainer(PstData data)
    {
        if (data.Length is < 512 or > MaxMultiValue)
        {
            return null;
        }

        try
        {
            using var reader = new CfbReader(data.ToArray(MaxMultiValue), _cancellation);
            return CfbDocument.FromReader(reader).Root;
        }
        catch (CfbException)
        {
            return null;
        }
    }

    private List<List<PstProperty>> ReadTable(PstSubnodes subnodes, uint id, string what)
    {
        var rows = new List<List<PstProperty>>();
        try
        {
            if (subnodes.Find(id) is { } node)
            {
                var table = new PstTable(store.File, node);
                foreach (var (_, row) in table.Rows())
                {
                    Count();
                    rows.Add(table.ReadRow(row));
                }
            }
        }
        catch (MailArchiveException exception)
        {
            Report($"Some {what} are missing: {exception.Message}");
        }

        return rows;
    }

    private List<PstNode> ReadAttachments(PstSubnodes subnodes)
    {
        var result = new List<PstNode>();
        try
        {
            if (subnodes.Find(AttachmentTable) is { } node)
            {
                foreach (var (id, _) in new PstTable(store.File, node).Rows())
                {
                    Count();
                    if (subnodes.Find(id) is { } attachment)
                    {
                        result.Add(attachment);
                    }
                    else
                    {
                        Report("An attachment is missing.");
                    }
                }
            }

            return result;
        }
        catch (MailArchiveException exception)
        {
            Report($"The list of attachments is damaged: {exception.Message}");
        }

        // The attachments are subnodes too, and the kind of a node is in its id
        try
        {
            result.Clear();
            result.AddRange(subnodes.Enumerate().Where(node => (node.Id & 0x1F) == AttachmentNode));
        }
        catch (MailArchiveException)
        {
            // Already reported
        }

        return result;
    }

    private void Report(string message) => store.File.Report(location, message);

    private void Count()
    {
        _cancellation.ThrowIfCancellationRequested();
        if (++_items > MaxItems)
        {
            throw new MailArchiveException("The message has too many parts.");
        }
    }

    private void CountContent(int length)
    {
        _content += length;
        if (_content > store.File.MaxMessageLength)
        {
            throw new MailArchiveException("The message is larger than the store allows.");
        }
    }

    /// <summary>Writes the property stream of a storage, and the streams of the values that do not fit in it.</summary>
    private sealed class PropertyWriter
    {
        private readonly MsgBuilder _builder;
        private readonly CfbStorage _storage;
        private readonly int _headerSize;
        private readonly List<byte> _data;
        private readonly HashSet<ushort> _written = [];

        public PropertyWriter(MsgBuilder builder, CfbStorage storage, int headerSize)
        {
            _builder = builder;
            _storage = storage;
            _headerSize = headerSize;
            _data = [.. new byte[headerSize]];
        }

        public void SetCounts(int recipients, int attachments)
        {
            Span<byte> counts = stackalloc byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(counts, recipients);
            BinaryPrimitives.WriteInt32LittleEndian(counts[4..], attachments);
            BinaryPrimitives.WriteInt32LittleEndian(counts[8..], recipients);
            BinaryPrimitives.WriteInt32LittleEndian(counts[12..], attachments);
            for (var index = 0; index < counts.Length; index++)
            {
                _data[8 + index] = counts[index];
            }
        }

        public void Finish() => _storage.AddStream(new CfbStream(MsgConstants.PropertyStreamName, [.. _data]));

        public void Add(PstProperty property)
        {
            _builder.Count();

            // 0x67F0 to 0x67FF are the store's own bookkeeping; a type of 1 says that there is no value
            if (property.Id is >= 0x67F0 and <= 0x67FF || property.Type is 0 or 1)
            {
                return;
            }

            var id = property.Id;
            if (id >= 0x8000)
            {
                if (_builder._names.Map(id) is not { } mapped)
                {
                    _builder.Report($"Property {id:x4} has no name in the store and is left out.");
                    return;
                }

                id = mapped;
            }

            if (_written.Contains(id))
            {
                return;
            }

            try
            {
                if (property.Type is not 0x48 && PstProperty.FixedSize(property.Type) is var size and > 0)
                {
                    var value = size == 8 ? property.Inline : property.Inline & ((1ul << (property.Type == 0x0B ? 8 : size * 8)) - 1);
                    AddEntry(id, property.Type, (uint)value, (uint)(value >> 32));
                }
                else if (property.Type is 0x101E or 0x101F or 0x1102)
                {
                    AddMultiValue(id, property);
                }
                else
                {
                    AddContent(id, property.Type, TrimEndMark(property.Type, property.Load() ?? CfbPayload.Empty));
                }
            }
            catch (MailArchiveException exception)
            {
                _builder.Report($"Property {property.Id:x4} is damaged: {exception.Message}");
            }
        }

        public void AddInt32(ushort id, int value, bool replace = false)
        {
            if (!_written.Contains(id))
            {
                AddEntry(id, 3, (uint)value, 0);
            }
            else if (replace)
            {
                for (var offset = _headerSize; offset < _data.Count; offset += 16)
                {
                    if (_data[offset + 2] == (byte)id && _data[offset + 3] == id >> 8)
                    {
                        _data.RemoveRange(offset, 16);
                        AddEntry(id, 3, (uint)value, 0);
                        break;
                    }
                }
            }
        }

        public void AddText(ushort id, ushort type, ReadOnlySpan<byte> text) => AddContent(id, type, CfbPayload.Of(text.ToArray()));

        public void AddContent(ushort id, ushort type, CfbPayload value)
        {
            _builder.CountContent(value.Length);

            // The sizes of texts count the end mark that the stream does not have
            AddEntry(id, type, (uint)value.Length + type switch { PstProperty.Unicode => 2u, PstProperty.String8 => 1u, _ => 0u }, 0);
            _storage.AddStream(new CfbStream($"__substg1.0_{id:X4}{type:X4}") { Deferred = value });
        }

        public void AddEntry(ushort id, ushort type, uint low, uint high)
        {
            Span<byte> entry = stackalloc byte[16];
            BinaryPrimitives.WriteUInt16LittleEndian(entry, type);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], id);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], low);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], high);
            _data.AddRange(entry);
            _written.Add(id);
        }

        // Some programs store a zero at the end of a text, which a file must not have
        private CfbPayload TrimEndMark(ushort type, CfbPayload value)
        {
            var unit = type switch { PstProperty.Unicode => 2, PstProperty.String8 => 1, _ => 0 };
            if (unit == 0 || value.Length < unit)
            {
                return value;
            }

            Span<byte> last = stackalloc byte[unit];
            value.Read(value.Length - unit, last, _builder._cancellation);
            return last.ContainsAnyExcept((byte)0) ? value : value.Take(value.Length - unit);
        }

        // In a store: a count, the offsets of the values, the values. In a file: a stream of lengths and one stream a value.
        private void AddMultiValue(ushort id, PstProperty property)
        {
            var value = property.Load() ?? CfbPayload.Empty;
            _builder.CountContent(value.Length);
            if (value.Length > MaxMultiValue)
            {
                throw new MailArchiveException("It is too large.");
            }

            var data = new byte[value.Length];
            value.Read(0, data, _builder._cancellation);
            var count = data.Length < 4 ? 0 : (int)Math.Min(U32(data, 0), (uint)(data.Length - 4) / 4);
            var isBinary = property.Type == 0x1102;
            var end = property.Type == 0x101F ? 2 : isBinary ? 0 : 1;
            var lengths = new byte[count * (isBinary ? 8 : 4)];
            var streams = new List<CfbStream>(count);
            for (var index = 0; index < count; index++)
            {
                _builder.Count();
                var start = (int)U32(data, 4 + (index * 4));
                var stop = index + 1 < count ? (int)U32(data, 8 + (index * 4)) : data.Length;
                var item = TrimEndMark((ushort)(property.Type & 0xFFF), CfbPayload.Of(PstBinary.Slice(data, start, stop - start).ToArray()));
                _builder.CountContent(item.Length);
                BinaryPrimitives.WriteInt32LittleEndian(lengths.AsSpan(index * (isBinary ? 8 : 4)), item.Length + end);
                streams.Add(new CfbStream($"__substg1.0_{id:X4}{property.Type:X4}-{index:X8}") { Deferred = item });
            }

            AddEntry(id, property.Type, (uint)lengths.Length, 0);
            _storage.AddStream(new CfbStream($"__substg1.0_{id:X4}{property.Type:X4}", lengths));
            streams.ForEach(stream => _storage.AddStream(stream));
        }
    }
}
