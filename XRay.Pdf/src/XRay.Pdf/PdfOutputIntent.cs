using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf;

/// <summary>
/// An output intent: the colour characteristics of a device or production condition the document's content is meant for, with the
/// ICC profile that describes it.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.11.5, Tables 401 and 402. Read from <see cref="PdfDocument.OutputIntents"/> (the catalog's <c>OutputIntents</c>,
/// PDF 1.4) or <see cref="PdfPage.OutputIntents"/> (a page's, PDF 2.0, which takes precedence for that page). A live view over the
/// dictionary. <c>DestOutputProfileRef</c> (<see cref="DestinationProfileReference"/>), <c>MixingHints</c> and
/// <c>SpectralData</c> are exposed and not used: the specification lets a processor ignore them, and a referenced profile is never
/// fetched. <see cref="PdfDocument.AddOutputIntent"/> and <see cref="PdfPage.AddOutputIntent"/> write one.
/// </para>
/// <para>
/// When rendering, the output intent in effect (<see cref="GraphicsState.OutputIntent"/>) travels with every conversion
/// (<see cref="ColorConversion.OutputIntent"/>); a colour management that honours it, such as the ICC engine of XRay.Pdf.Rendering,
/// treats DeviceCMYK colours (and DeviceRGB or DeviceGray ones when the profile is of that kind) as described by
/// <see cref="DestinationProfile"/>. The managed default ignores it, as §14.11.5 allows.
/// </para>
/// </remarks>
public sealed class PdfOutputIntent
{
    private static readonly CosName SKey = new("S");
    private static readonly CosName OutputConditionKey = new("OutputCondition");
    private static readonly CosName OutputConditionIdentifierKey = new("OutputConditionIdentifier");
    private static readonly CosName RegistryNameKey = new("RegistryName");
    private static readonly CosName InfoKey = new("Info");
    private static readonly CosName DestOutputProfileKey = new("DestOutputProfile");
    private static readonly CosName IccBasedName = new("ICCBased");
    private static readonly CosName DestOutputProfileRefKey = new("DestOutputProfileRef");
    private static readonly CosName MixingHintsKey = new("MixingHints");
    private static readonly CosName SpectralDataKey = new("SpectralData");
    private static readonly CosName OutputIntentsKey = new("OutputIntents");
    private static readonly CosName OutputIntentType = new("OutputIntent");
    private static readonly CosName NKey = new("N");

    private readonly DictionaryView _view;
    private ProfileState? _profile;

    private PdfOutputIntent(PdfDocument document, CosDictionary dictionary, CosReference? reference, CosReference? owner)
    {
        Dictionary = dictionary;
        Reference = reference;
        _view = new DictionaryView(document, dictionary, reference ?? owner);
    }

    /// <summary>Gets the output intent dictionary.</summary>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the dictionary's reference, or <see langword="null"/> when it is a direct object.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the subtype (<c>S</c>), such as <c>GTS_PDFX</c>, <c>GTS_PDFA1</c> or <c>ISO_PDFE1</c>; <see langword="null"/> when missing.</summary>
    /// <remarks>ISO 32000-2 Table 401 (required). A subtype that is not a name reads as missing with an <c>OutputIntentInvalid</c> diagnostic.</remarks>
    public string? Subtype
    {
        get
        {
            switch (_view.Get(SKey))
            {
                case null:
                    return null;
                case CosName name:
                    return name.Value;
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "The output intent's S entry shall be a name; it is ignored.");
                    return null;
            }
        }
    }

    /// <summary>Gets the human-readable name of the output condition (<c>OutputCondition</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 401 (optional).</remarks>
    public string? OutputCondition => _view.ReadText(OutputConditionKey, DocumentDiagnostics.OutputIntentInvalid);

    /// <summary>Gets the identifier of the output condition (<c>OutputConditionIdentifier</c>), such as a registry name or <c>Custom</c>.</summary>
    /// <remarks>ISO 32000-2 Table 401 (required).</remarks>
    public string? OutputConditionIdentifier => _view.ReadText(OutputConditionIdentifierKey, DocumentDiagnostics.OutputIntentInvalid);

    /// <summary>Gets the registry the condition is defined in (<c>RegistryName</c>), conventionally a URI, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 401 (optional).</remarks>
    public string? RegistryName => _view.ReadText(RegistryNameKey, DocumentDiagnostics.OutputIntentInvalid);

    /// <summary>Gets further human-readable information on the condition (<c>Info</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 401.</remarks>
    public string? Info => _view.ReadText(InfoKey, DocumentDiagnostics.OutputIntentInvalid);

    /// <summary>
    /// Gets the ICC profile of the output condition (<c>DestOutputProfile</c>) as an ICCBased colour space, or <see langword="null"/>
    /// when the dictionary has none.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 Table 401: "the same format as that used in specifying an ICCBased colour space" (§8.6.5.5), so the stream is read
    /// as one, with the repairs and diagnostics of <see cref="PdfIccBasedColorSpace"/>; its alternate is the device space with as many
    /// components. A value that is not a stream reads as missing with an <c>OutputIntentInvalid</c> diagnostic. The same space is
    /// returned until the entry changes.
    /// </remarks>
    public PdfIccBasedColorSpace? DestinationProfile
    {
        get
        {
            Dictionary.TryGetValue(DestOutputProfileKey, out CosObject? entry);
            ProfileState? state = Volatile.Read(ref _profile);
            if (state is not null && ReferenceEquals(state.Entry, entry))
            {
                return state.Space;
            }

            PdfIccBasedColorSpace? space = null;
            switch (_view.Get(DestOutputProfileKey))
            {
                case null:
                    break;
                case CosStream:
                    space = _view.Document.ColorSpaces.Find(new CosArray([IccBasedName, entry!]), _view.Reference, inline: false, out _) as PdfIccBasedColorSpace;
                    break;
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "The output intent's DestOutputProfile shall be an ICC profile stream; it is ignored.");
                    break;
            }

            Volatile.Write(ref _profile, new ProfileState(entry, space));
            return space;
        }
    }

    /// <summary>
    /// Gets what the output intent says about an ICC profile that is referenced rather than embedded (<c>DestOutputProfileRef</c>,
    /// PDF 2.0), or <see langword="null"/> when the dictionary has none.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.11.5, Tables 401 and 402. The referenced profile is never fetched, and it does not take part in rendering:
    /// only <see cref="DestinationProfile"/> does. A value that is not a dictionary reads as missing with an
    /// <c>OutputIntentInvalid</c> diagnostic.
    /// </remarks>
    public PdfOutputProfileReference? DestinationProfileReference
    {
        get
        {
            switch (_view.Get(DestOutputProfileRefKey))
            {
                case null:
                    return null;
                case CosDictionary reference:
                    return new PdfOutputProfileReference(_view.Document, reference, ViewReading.ReferenceOf(Dictionary, DestOutputProfileRefKey) ?? _view.Reference);
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "The output intent's DestOutputProfileRef shall be a dictionary; it is ignored.");
                    return null;
            }
        }
    }

    /// <summary>Gets how the colourants of the output condition combine (<c>MixingHints</c>, PDF 2.0), or <see langword="null"/> when the dictionary has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.11.5, Table 401, and §8.6.6.5, Table 72: a DeviceN mixing hints dictionary that "shall not contain a DotGain
    /// key". Exposed, not used. A value that is not a dictionary reads as missing, and one with a <c>DotGain</c> entry is still read,
    /// each with an <c>OutputIntentInvalid</c> diagnostic.
    /// </remarks>
    public PdfDeviceNMixingHints? MixingHints
    {
        get
        {
            switch (_view.Get(MixingHintsKey))
            {
                case null:
                    return null;
                case CosDictionary hints:
                    if (hints.ContainsKey(ColorSpaceNames.DotGain))
                    {
                        _view.Report(DocumentDiagnostics.OutputIntentInvalid, "The output intent's MixingHints shall not contain a DotGain key (Table 401); it is read anyway.");
                    }

                    return new PdfDeviceNMixingHints(_view.Document.ColorSpaces, hints);
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "The output intent's MixingHints shall be a dictionary; it is ignored.");
                    return null;
            }
        }
    }

    /// <summary>
    /// Gets the spectral characterisation of spot colourants (<c>SpectralData</c>, PDF 2.0): for each colourant name, the stream
    /// holding its CxF/X-4 data. Empty when the dictionary has none.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.11.5, Table 401: each stream conforms to ISO 17972-4, and several names may share one stream. Exposed, never
    /// parsed. A value that is not a dictionary reads as empty, and an entry that is not a stream is skipped, each with an
    /// <c>OutputIntentInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyDictionary<CosName, CosStream> SpectralData
    {
        get
        {
            var data = new Dictionary<CosName, CosStream>();
            switch (_view.Get(SpectralDataKey))
            {
                case null:
                    break;
                case CosDictionary entries:
                    foreach (KeyValuePair<CosName, CosObject> pair in entries)
                    {
                        if (_view.Document.Resolve(pair.Value) is CosStream stream)
                        {
                            data[pair.Key] = stream;
                        }
                        else
                        {
                            _view.Report(DocumentDiagnostics.OutputIntentInvalid, $"The output intent's SpectralData entry {pair.Key.Value} shall be a stream of CxF/X-4 data (Table 401); it is skipped.");
                        }
                    }

                    break;
                default:
                    _view.Report(DocumentDiagnostics.OutputIntentInvalid, "The output intent's SpectralData shall be a dictionary; it is ignored.");
                    break;
            }

            return data;
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Subtype} {OutputConditionIdentifier}";

    /// <summary>Appends a new output intent to the <c>OutputIntents</c> array of the catalog or of a page (§14.11.5, Table 401).</summary>
    /// <param name="document">The document.</param>
    /// <param name="holder">The catalog or the page object.</param>
    /// <param name="owner">The holder's reference, for diagnostics.</param>
    /// <param name="subtype">The output intent subtype (<c>S</c>).</param>
    /// <param name="outputConditionIdentifier">The identifier of the output condition.</param>
    /// <param name="destinationProfile">The ICC profile, or empty for none.</param>
    /// <param name="outputCondition">The human-readable name of the output condition, or <see langword="null"/>.</param>
    /// <param name="registryName">The registry of the condition, or <see langword="null"/>.</param>
    /// <param name="info">Further information, or <see langword="null"/>.</param>
    /// <returns>The view of the new output intent.</returns>
    internal static PdfOutputIntent Add(
        PdfDocument document,
        CosDictionary holder,
        CosReference? owner,
        string subtype,
        string outputConditionIdentifier,
        ReadOnlyMemory<byte> destinationProfile,
        string? outputCondition,
        string? registryName,
        string? info)
    {
        ArgumentException.ThrowIfNullOrEmpty(subtype);
        ArgumentException.ThrowIfNullOrEmpty(outputConditionIdentifier);
        IccProfileHeader? header = null;
        if (!destinationProfile.IsEmpty)
        {
            header = IccProfileHeader.Parse(destinationProfile.Span);
            if (header is not { IsSupportedForPdf: true })
            {
                throw new ArgumentException(
                    "The output intent's profile shall be an ICC profile of a kind an ICCBased colour space allows (ISO 32000-2 §14.11.5, Table 401; §8.6.5.5).",
                    nameof(destinationProfile));
            }
        }

        var dictionary = new CosDictionary
        {
            [KnownNames.Type] = OutputIntentType,
            [SKey] = new CosName(subtype),
        };
        if (outputCondition is not null)
        {
            dictionary[OutputConditionKey] = Text(outputCondition);
        }

        dictionary[OutputConditionIdentifierKey] = Text(outputConditionIdentifier);
        if (registryName is not null)
        {
            dictionary[RegistryNameKey] = Text(registryName);
        }

        if (info is not null)
        {
            dictionary[InfoKey] = Text(info);
        }

        if (header is not null)
        {
            var stream = new CosStream(new CosDictionary { [NKey] = new CosInteger(header.ComponentCount) }, ReadOnlyMemory<byte>.Empty);
            stream.Dictionary[FilterNames.Filter] = FilterNames.FlateDecode;
            document.EncodeStream(stream, destinationProfile.Span);
            dictionary[DestOutputProfileKey] = document.AddObject(stream);
        }

        CosReference reference = document.AddObject(dictionary);
        if (document.Resolve(holder.GetValueOrDefault(OutputIntentsKey)) is CosArray intents)
        {
            intents.Add(reference);
        }
        else
        {
            holder[OutputIntentsKey] = new CosArray([reference]);
        }

        Dictionary<CosDictionary, PdfOutputIntent> cache = document.OutputIntentViews;
        lock (cache)
        {
            var intent = new PdfOutputIntent(document, dictionary, reference, owner);
            cache[dictionary] = intent;
            return intent;
        }

        static CosString Text(string text) => new(TextStringEncoder.Encode(text));
    }

    /// <summary>Removes an output intent from the <c>OutputIntents</c> array of the catalog or of a page; the entry goes with its last element.</summary>
    /// <param name="document">The document.</param>
    /// <param name="holder">The catalog or the page object.</param>
    /// <param name="intent">The output intent.</param>
    /// <returns>Whether the array held the output intent.</returns>
    internal static bool Remove(PdfDocument document, CosDictionary holder, PdfOutputIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (document.Resolve(holder.GetValueOrDefault(OutputIntentsKey)) is not CosArray intents)
        {
            return false;
        }

        for (int index = 0; index < intents.Count; index++)
        {
            if (ReferenceEquals(document.Resolve(intents[index]), intent.Dictionary))
            {
                intents.RemoveAt(index);
                if (intents.Count == 0)
                {
                    holder.Remove(OutputIntentsKey);
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>Reads an <c>OutputIntents</c> array (§14.11.5); entries that are not dictionaries are skipped with a diagnostic.</summary>
    /// <param name="document">The document.</param>
    /// <param name="value">The array, or a reference to it; <see langword="null"/> for none.</param>
    /// <param name="owner">The catalog or page holding the entry, for diagnostics.</param>
    /// <param name="cache">The views read before, by dictionary, so every read returns the same instances.</param>
    /// <returns>The output intents in order; empty when there are none.</returns>
    internal static IReadOnlyList<PdfOutputIntent> Read(PdfDocument document, CosObject? value, CosReference? owner, Dictionary<CosDictionary, PdfOutputIntent> cache)
    {
        switch (document.Resolve(value))
        {
            case CosNull:
                return [];
            case CosArray array:
                var intents = new List<PdfOutputIntent>(array.Count);
                foreach (CosObject element in array)
                {
                    if (document.Resolve(element) is not CosDictionary dictionary)
                    {
                        document.DiagnosticSink.Report(
                            DocumentDiagnostics.OutputIntentInvalid,
                            Diagnostics.DiagnosticSeverity.Warning,
                            "An OutputIntents element is not an output intent dictionary; it is skipped.",
                            objectReference: element as CosReference ?? owner);
                        continue;
                    }

                    lock (cache)
                    {
                        if (!cache.TryGetValue(dictionary, out PdfOutputIntent? intent))
                        {
                            intent = new PdfOutputIntent(document, dictionary, element as CosReference, owner);
                            cache.Add(dictionary, intent);
                        }

                        intents.Add(intent);
                    }
                }

                return intents;
            default:
                document.DiagnosticSink.Report(
                    DocumentDiagnostics.OutputIntentInvalid,
                    Diagnostics.DiagnosticSeverity.Warning,
                    "The OutputIntents entry shall be an array of output intent dictionaries; it is ignored.",
                    objectReference: value as CosReference ?? owner);
                return [];
        }
    }

    /// <summary>Returns the output intent whose profile applies: the first of <paramref name="intents"/> with a destination profile.</summary>
    /// <param name="intents">The page's output intents, or the document's.</param>
    /// <returns>The output intent, or <see langword="null"/> when none has a profile.</returns>
    /// <remarks>
    /// ISO 32000-2 §14.11.5 leaves the choice among several output intents to the workflow; X-Ray.Pdf takes the first that has a
    /// <c>DestOutputProfile</c>.
    /// </remarks>
    internal static PdfOutputIntent? FirstWithProfile(IReadOnlyList<PdfOutputIntent> intents)
    {
        foreach (PdfOutputIntent intent in intents)
        {
            if (intent._view.Get(DestOutputProfileKey) is CosStream)
            {
                return intent;
            }
        }

        return null;
    }

    private sealed record ProfileState(CosObject? Entry, PdfIccBasedColorSpace? Space);
}
