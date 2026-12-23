using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Forms;

/// <summary>The XFA resource of an interactive form: XML Data Package packets, kept as data (parse-and-preserve).</summary>
/// <remarks>
/// ISO 32000-2 Annex K and §12.7.3, Table 224 (<c>XFA</c>, PDF 1.5, deprecated in PDF 2.0). The packets are neither parsed nor
/// rendered; the interactive form's fields remain what X-Ray.Pdf reads. Opening a document with a non-empty XFA resource records an
/// <c>XfaFormPresent</c> Information diagnostic, and <c>XfaFormDynamic</c> too when the catalog's <c>NeedsRendering</c> is true.
/// </remarks>
public sealed class PdfXfaForm
{
    private readonly PdfAcroForm _form;
    private PdfXfaData? _data;
    private bool _dataRead;

    internal PdfXfaForm(PdfAcroForm form, CosObject value)
    {
        _form = form;
        Value = value;
    }

    /// <summary>Gets the XFA entry, resolved: one stream holding the whole XDP document, or an array of packet names and streams.</summary>
    /// <remarks>ISO 32000-2 Annex K.</remarks>
    public CosObject Value { get; }

    /// <summary>
    /// Gets a value indicating whether the form is dynamic: the catalog's <c>NeedsRendering</c> is true, so the pages are placeholders
    /// and the content comes from the XFA template.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.7.2, Table 29 (<c>NeedsRendering</c>, PDF 1.7, deprecated in PDF 2.0), and Annex K.</remarks>
    public bool IsDynamic => FieldTree.Get(_form.Document, _form.Document.Catalog, FormNames.NeedsRendering) is CosBoolean { Value: true };

    /// <summary>Gets the packets in order: one unnamed packet when the entry is a stream, else one per name and stream pair.</summary>
    /// <remarks>
    /// ISO 32000-2 Annex K: the array form is <c>[name1 stream1 name2 stream2 ...]</c>, names being text strings such as
    /// <c>template</c> and <c>datasets</c>. A pair whose name is not a string or whose value is not a stream, and an odd element
    /// left over, are skipped with an <c>XfaPacketsInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfXfaPacket> Packets
    {
        get
        {
            PdfDocument document = _form.Document;
            switch (Value)
            {
                case CosStream stream:
                    return [new PdfXfaPacket(null, stream, XfaReference())];
                case CosArray array:
                    var packets = new List<PdfXfaPacket>(array.Count / 2);
                    bool invalid = array.Count % 2 != 0;
                    for (int index = 0; index + 1 < array.Count; index += 2)
                    {
                        if (document.Resolve(array[index]) is CosString name && document.Resolve(array[index + 1]) is CosStream packet)
                        {
                            packets.Add(new PdfXfaPacket(name.DecodeText(), packet, array[index + 1] as CosReference));
                        }
                        else
                        {
                            invalid = true;
                        }
                    }

                    if (invalid)
                    {
                        _form.Report(FormDiagnostics.XfaPacketsInvalid, "The XFA array shall alternate packet names (text strings) and streams (Annex K); the elements that do not are skipped.");
                    }

                    return packets;
                default:
                    return [];
            }
        }
    }

    /// <summary>
    /// Gets the form's data, the <c>xfa:data</c> element of its <c>datasets</c> packet, to read and set values without rendering XFA;
    /// <see langword="null"/> when there is no such packet or element, or the packet is not well-formed.
    /// </summary>
    /// <exception cref="DiagnosticException">In strict mode, when the packet is not well-formed UTF-8 XML.</exception>
    /// <remarks>
    /// ISO 32000-2 Annex K; XFA 3.3 (Adobe), "Data Model". In the array form the packet is the one named <c>datasets</c>; when the
    /// entry is one stream, the <c>xfa:datasets</c> element is found in the whole XDP document, and a change rewrites only its bytes.
    /// A packet that is not well-formed is kept unchanged, with an <c>XfaDatasetsInvalid</c> warning. Read once per instance of this
    /// class: see <see cref="PdfXfaData"/>.
    /// </remarks>
    public PdfXfaData? Data
    {
        get
        {
            if (!_dataRead)
            {
                _data = PdfXfaData.Read(_form, this);
                _dataRead = true;
            }

            return _data;
        }
    }

    /// <summary>
    /// Removes the XFA resource from the interactive form, and the catalog's <c>NeedsRendering</c>, so every processor uses the
    /// AcroForm fields: the explicit choice for a hybrid form whose XFA data should not be kept.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.3, Table 224 (<c>XFA</c>) and §7.7.2, Table 29 (<c>NeedsRendering</c>), both deprecated in PDF 2.0. This is
    /// destructive: a dynamic form (<see cref="IsDynamic"/>) has no AcroForm fields to fall back to, so its pages show their
    /// placeholder content. The packet streams are no longer referenced; a full rewrite that removes unreachable objects drops them.
    /// The document is changed; this instance and <see cref="Data"/> are then detached from it.
    /// </remarks>
    public void RemoveFromDocument()
    {
        _ = _form.Dictionary.Remove(FormNames.XFA);
        _ = _form.Document.Catalog.Remove(FormNames.NeedsRendering);
    }

    /// <summary>Reads the <c>template</c> packet (any XFA template version), or <see langword="null"/> when there is none or it is not well-formed.</summary>
    internal XmpXmlElement? ReadTemplate()
    {
        IReadOnlyList<PdfXfaPacket> packets = Packets;
        PdfXfaPacket? packet = Value is CosStream ? (packets.Count > 0 ? packets[0] : null) : packets.FirstOrDefault(candidate => candidate.Name == "template");
        if (packet is null)
        {
            return null;
        }

        try
        {
            string text = new System.Text.UTF8Encoding(false, true).GetString(_form.Document.DecodeStream(packet.Stream).Span);
            XmpXmlElement? template = XmpXmlReader.ReadElement(text, text.Length, null, "template", out _);
            return template is not null && template.NamespaceName.StartsWith("http://www.xfa.org/schema/xfa-template/", StringComparison.Ordinal) ? template : null;
        }
        catch (System.Text.DecoderFallbackException)
        {
            return null;
        }
    }

    private CosReference? XfaReference() => _form.Dictionary.TryGetValue(FormNames.XFA, out CosObject? entry) ? entry as CosReference : null;
}

/// <summary>One packet of an XFA resource: a named part of the XML Data Package, such as <c>template</c> or <c>datasets</c>.</summary>
/// <remarks>ISO 32000-2 Annex K. Decode <see cref="Stream"/> with <see cref="PdfDocument.DecodeStream(CosStream)"/> to read its XML.</remarks>
public sealed class PdfXfaPacket
{
    internal PdfXfaPacket(string? name, CosStream stream, CosReference? reference)
    {
        Name = name;
        Stream = stream;
        Reference = reference;
    }

    /// <summary>Gets the packet name, or <see langword="null"/> when the XFA entry is a single stream.</summary>
    public string? Name { get; }

    /// <summary>Gets the stream holding the packet's XML.</summary>
    public CosStream Stream { get; }

    /// <summary>Gets the indirect reference to <see cref="Stream"/>, or <see langword="null"/>.</summary>
    public CosReference? Reference { get; }
}
