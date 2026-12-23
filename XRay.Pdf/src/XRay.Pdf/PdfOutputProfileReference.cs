using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>
/// A <c>DestOutputProfileRef</c> dictionary: what an output intent says about an ICC profile that is referenced rather than
/// embedded, and where to find it.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.11.5 (PDF 2.0), Table 402. Read from <see cref="PdfOutputIntent.DestinationProfileReference"/>. A live view over
/// the dictionary: every property reads it when called and nothing is written.
/// </para>
/// <para>
/// The referenced profile is never fetched: <see cref="Urls"/> lists where it is, and a caller that wants it reads the embedded file
/// or retrieves the URL itself. A malformed entry is ignored with an <c>OutputIntentInvalid</c> diagnostic.
/// </para>
/// </remarks>
public sealed class PdfOutputProfileReference
{
    private static readonly CosName CheckSumKey = new("CheckSum");
    private static readonly CosName ColorantTableKey = new("ColorantTable");
    private static readonly CosName IccVersionKey = new("ICCVersion");
    private static readonly CosName ProfileCSKey = new("ProfileCS");
    private static readonly CosName ProfileNameKey = new("ProfileName");
    private static readonly CosName UrlsKey = new("URLs");

    private readonly DictionaryView _view;

    internal PdfOutputProfileReference(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _view = new DictionaryView(document, dictionary, reference);
    }

    /// <summary>Gets the <c>DestOutputProfileRef</c> dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 402.</remarks>
    public CosDictionary Dictionary => _view.Dictionary;

    /// <summary>Gets the MD5 digest of the uncompressed ICC profile file (<c>CheckSum</c>, 16 bytes); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 402, computed as for an embedded file stream (§7.11.4). A checksum, not a security measure. A string that is not 16 bytes long is returned as it is with a diagnostic.</remarks>
    public ReadOnlyMemory<byte> CheckSum
    {
        get
        {
            byte[]? bytes = Bytes(CheckSumKey);
            if (bytes is { Length: not 16 })
            {
                _view.Report(DocumentDiagnostics.OutputIntentInvalid, "A DestOutputProfileRef dictionary's CheckSum shall be a 16-byte MD5 digest (Table 402); it is read as it is.");
            }

            return bytes;
        }
    }

    /// <summary>Gets the names of the colourants of the profile, in the order of its <c>colorantTableTag</c> (<c>ColorantTable</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 402. Elements that are not names are skipped with a diagnostic.</remarks>
    public IReadOnlyList<string> ColorantTable
    {
        get
        {
            switch (_view.Get(ColorantTableKey))
            {
                case null:
                    return [];
                case CosArray array:
                    var names = new List<string>(array.Count);
                    foreach (CosObject element in array)
                    {
                        if (_view.Document.Resolve(element) is CosName name)
                        {
                            names.Add(name.Value);
                        }
                        else
                        {
                            _view.Report(DocumentDiagnostics.OutputIntentInvalid, "An element of a DestOutputProfileRef dictionary's ColorantTable is not a name (Table 402); it is skipped.");
                        }
                    }

                    return names;
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "A DestOutputProfileRef dictionary's ColorantTable shall be an array of names (Table 402); it is ignored.");
                    return [];
            }
        }
    }

    /// <summary>Gets the ICC profile version number (<c>ICCVersion</c>): bytes 8 to 11 of the profile's header; empty when absent.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 402.</remarks>
    public ReadOnlyMemory<byte> IccVersion => Bytes(IccVersionKey);

    /// <summary>Gets the four-character colour space signature of the profile (<c>ProfileCS</c>), spaces included, such as <c>CMYK</c> or <c>RGB </c>; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 402.</remarks>
    public string? ProfileColorSpace => Bytes(ProfileCSKey) is { } bytes ? Encoding.Latin1.GetString(bytes) : null;

    /// <summary>Gets the profile's description (<c>ProfileName</c>): the value of its <c>profileDescriptionTag</c>; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §14.11.5, Table 402.</remarks>
    public string? ProfileName => _view.ReadText(ProfileNameKey, DocumentDiagnostics.OutputIntentInvalid);

    /// <summary>Gets where the profile is (<c>URLs</c>): embedded file specifications or URL file specifications; empty when absent.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.11.5, Table 402; §7.11.4 and §7.11.5. Never retrieved. A profile referenced here need not meet the ICCBased
    /// requirements, so it may have any number of components. Elements that are not file specifications are skipped with a diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfFileSpecification> Urls
    {
        get
        {
            switch (_view.Get(UrlsKey))
            {
                case null:
                    return [];
                case CosArray array:
                    var files = new List<PdfFileSpecification>(array.Count);
                    foreach (CosObject element in array)
                    {
                        if (PdfFileSpecification.Create(_view.Document, element) is { } file)
                        {
                            files.Add(file);
                        }
                        else
                        {
                            _view.Report(DocumentDiagnostics.OutputIntentInvalid, "An element of a DestOutputProfileRef dictionary's URLs is not a file specification (Table 402); it is skipped.");
                        }
                    }

                    return files;
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "A DestOutputProfileRef dictionary's URLs shall be an array of file specifications (Table 402); it is ignored.");
                    return [];
            }
        }
    }

    private byte[]? Bytes(CosName key)
    {
        switch (_view.Get(key))
        {
            case null:
                return null;
            case CosString value:
                return value.Bytes.ToArray();
            default:
                _view.Report(DocumentDiagnostics.OutputIntentInvalid, $"A DestOutputProfileRef dictionary's {key.Value} shall be a string (Table 402); it is ignored.");
                return null;
        }
    }
}
