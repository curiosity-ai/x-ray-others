using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Forms;

/// <summary>A signature field: the place of a digital signature, signed when its value is a signature dictionary.</summary>
/// <remarks>
/// ISO 32000-2 §12.7.5.5, Tables 235 to 237; field type <c>Sig</c> (PDF 1.3). A signature field "shall never refer to more than one
/// annotation"; one with several widgets keeps them all and records <c>SignatureFieldMultipleWidgets</c>. <see cref="Signature"/> and
/// <see cref="Seed"/> are the typed views of the signature dictionary and the seed value dictionary.
/// </remarks>
public sealed class PdfSignatureField : PdfTerminalField
{
    internal PdfSignatureField(FieldInfo info, CosObject[] widgets)
        : base(info, PdfFieldKind.Signature, widgets)
    {
    }

    /// <summary>Gets the signature dictionary the field holds when it is signed (<c>V</c>, inheritable), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5 and §12.8.1, Table 255. A value that is not a dictionary reads as absent with a <c>FieldValueTypeInvalid</c> diagnostic.</remarks>
    public CosDictionary? SignatureDictionary
    {
        get
        {
            switch (ValueObject)
            {
                case null:
                    return null;
                case CosDictionary signature:
                    return signature;
                default:
                    ReportValueType(FormNames.V, "a signature dictionary; it reads as absent");
                    return null;
            }
        }
    }

    /// <summary>Gets the signature the field holds when it is signed, as a view of its signature dictionary, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5 and §12.8.1, Table 255. Reads as <see cref="SignatureDictionary"/> does.</remarks>
    public Signatures.PdfSignature? Signature => SignatureDictionary is { } dictionary ? new Signatures.PdfSignature(this, dictionary) : null;

    /// <summary>Gets a value indicating whether the field has a signature value.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5.</remarks>
    public bool IsSigned => SignatureDictionary is not null;

    /// <summary>
    /// Gets a value indicating whether the signature is visible: it has a widget whose rectangle has a width or height and whose
    /// Hidden and NoView flags are clear.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5: processors "shall treat such signatures as not visible".</remarks>
    public bool IsVisible => Widgets.Any(widget =>
        (widget.Rect.Width != 0 || widget.Rect.Height != 0) && (widget.Flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) == 0);

    /// <summary>Gets the fields locked when the field is signed (<c>Lock</c>, PDF 1.5), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Tables 235 and 236; shall be an indirect reference, else read with <c>SignatureFieldDictNotIndirect</c>.</remarks>
    public PdfSignatureFieldLock? Lock => ReadIndirectDictionary(FormNames.Lock) is { } dictionary ? new PdfSignatureFieldLock(this, dictionary) : null;

    /// <summary>Gets the seed value dictionary that constrains the signature applied to the field (<c>SV</c>, PDF 1.5), as stored, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Tables 235 and 237; shall be an indirect reference, else read with <c>SignatureFieldDictNotIndirect</c>.</remarks>
    public CosDictionary? SeedValue => ReadIndirectDictionary(FormNames.SV);

    /// <summary>
    /// Gets what the author asks of the signature applied to the field (<c>SV</c>, PDF 1.5), as a view of the seed value dictionary, or
    /// <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Tables 235, 237 and 238; ISO/TS 32001 §5.1.2. Reads as <see cref="SeedValue"/> does.</remarks>
    public PdfSignatureSeedValue? Seed => SeedValue is { } dictionary ? new PdfSignatureSeedValue(this, dictionary) : null;

    /// <summary>
    /// Regenerates the normal appearance of every widget of an unsigned field: its background and border (<c>MK</c> <c>BG</c> and
    /// <c>BC</c>), as <see cref="PdfAcroForm.AddSignatureField"/> draws it. Call it after changing the widget's rectangle or colors.
    /// </summary>
    /// <exception cref="InvalidOperationException">The field is signed: its appearance is part of what was signed.</exception>
    /// <remarks>ISO 32000-2 §12.7.5.5 and §12.5.6.19 (Table 192). Each widget gets a new form XObject as its normal appearance; its appearance state is removed.</remarks>
    public void WriteAppearances()
    {
        if (IsSigned)
        {
            throw new InvalidOperationException($"The signature field {FullyQualifiedName} is signed; its appearance is not regenerated (ISO 32000-2 §12.7.5.5).");
        }

        SignatureRemoval.ResetAppearances(this);
    }

    /// <summary>Removes the field's signature: the field stays, unsigned and ready to be signed again.</summary>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.5.5 (Tables 235 and 236), §12.8.1 (Table 255), §12.8.2.2 (Table 263) and §12.7.3 (Table 225). The field's
    /// value (<c>V</c>) is removed, so the signature dictionary is no longer reachable from it, and each widget's normal appearance
    /// becomes an empty form of the widget's size that draws its background and border, as a field
    /// <see cref="PdfAcroForm.AddSignatureField"/> creates has. Another signature field whose value is the same signature dictionary
    /// (a malformed file) is cleared too; a value that is not a dictionary is removed all the same. When the catalog's
    /// permissions dictionary (<c>Perms</c>) names the signature as the document's certification (<c>DocMDP</c>), that entry is
    /// removed, and <c>Perms</c> with it when nothing else is left. The field's lock dictionary (<c>Lock</c>) is kept: it describes
    /// what the next signature locks. The form's <c>SigFlags</c> loses AppendOnly when no signed field remains; SignaturesExist
    /// stays while a signature field exists. An unsigned field is left as it is.
    /// </para>
    /// <para>
    /// The signature's bytes are still in the file the document was opened from, and an incremental save keeps them in the earlier
    /// revision: save with a full rewrite that leaves out unreachable objects
    /// (<see cref="PdfSaveOptions.RemoveUnreachableObjects"/>, as <see cref="Signatures.PdfSignatureRemoval.CreateSaveOptions"/>
    /// returns) to drop them. A certification that permits no changes does not prevent clearing: modification detection is a
    /// validation concern. Removal never raises the document's version. The view stays valid: <see cref="IsSigned"/> reads
    /// <see langword="false"/> afterwards. A mutation: no read may run concurrently with it; on failure nothing is changed.
    /// </para>
    /// </remarks>
    public void ClearSignature() => SignatureRemoval.Clear(this);

    private CosDictionary? ReadIndirectDictionary(CosName key)
    {
        switch (Own(key))
        {
            case null:
                return null;
            case CosDictionary dictionary:
                if (Dictionary[key] is not CosReference)
                {
                    Report(FormDiagnostics.SignatureFieldDictNotIndirect, $"The signature field's {key.Value} entry shall be an indirect reference; it is a direct dictionary, read anyway.");
                }

                return dictionary;
            default:
                return InvalidEntry<CosDictionary>(key, "a dictionary");
        }
    }
}

/// <summary>A signature field lock dictionary: the fields whose values may no longer change once the signature field is signed.</summary>
/// <remarks>ISO 32000-2 §12.7.5.5, Table 236 (PDF 1.5). A live view over the dictionary.</remarks>
public sealed class PdfSignatureFieldLock
{
    private readonly PdfSignatureField _field;

    internal PdfSignatureFieldLock(PdfSignatureField field, CosDictionary dictionary)
    {
        _field = field;
        Dictionary = dictionary;
    }

    /// <summary>Gets the lock dictionary.</summary>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets which fields are locked (<c>Action</c>, required).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 236. A missing or unknown name reads as <see cref="PdfSignatureFieldLockAction.Unknown"/> with a diagnostic.</remarks>
    public PdfSignatureFieldLockAction Action
    {
        get
        {
            PdfSignatureFieldLockAction action = (FieldTree.Get(_field.Document, Dictionary, FormNames.Action) as CosName)?.Value switch
            {
                "All" => PdfSignatureFieldLockAction.All,
                "Include" => PdfSignatureFieldLockAction.Include,
                "Exclude" => PdfSignatureFieldLockAction.Exclude,
                _ => PdfSignatureFieldLockAction.Unknown,
            };
            if (action == PdfSignatureFieldLockAction.Unknown)
            {
                _field.Report(FormDiagnostics.FieldEntryInvalid, "The signature field lock dictionary's Action shall be All, Include or Exclude (Table 236).");
            }

            return action;
        }
    }

    /// <summary>Gets the fully qualified names of the fields included or excluded (<c>Fields</c>); empty when absent.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 236: required for Include and Exclude. Resolve them with <see cref="PdfAcroForm.FindFields(string)"/>.</remarks>
    public IReadOnlyList<string> FieldNames
    {
        get
        {
            if (FieldTree.Get(_field.Document, Dictionary, FormNames.Fields) is not CosArray array)
            {
                if (Action is PdfSignatureFieldLockAction.Include or PdfSignatureFieldLockAction.Exclude)
                {
                    _field.Report(FormDiagnostics.FieldEntryInvalid, "The signature field lock dictionary has no Fields array, which Table 236 requires for Include and Exclude.");
                }

                return [];
            }

            return [.. array.Select(element => _field.Document.Resolve(element)).OfType<CosString>().Select(name => name.DecodeText())];
        }
    }

    /// <summary>Gets the access permissions granted once signed (<c>P</c>, PDF 2.0): 1, 2 or 3; <see langword="null"/> when absent (no effect).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.5, Table 236. Another value reads as absent with a diagnostic.</remarks>
    public int? Permissions
    {
        get
        {
            switch (FieldTree.Get(_field.Document, Dictionary, FormNames.P))
            {
                case null:
                    return null;
                case CosInteger { Value: >= 1 and <= 3 } integer:
                    return (int)integer.Value;
                default:
                    _field.Report(FormDiagnostics.FieldEntryInvalid, "The signature field lock dictionary's P shall be 1, 2 or 3 (Table 236); it is ignored.", DiagnosticSeverity.Warning);
                    return null;
            }
        }
    }
}

/// <summary>A terminal field whose type (<c>FT</c>) is missing or is not one Table 226 defines.</summary>
/// <remarks>ISO 32000-2 §12.7.4.1, Table 226: <c>FT</c> is required for terminal fields. Read with a <c>FieldTypeMissing</c> diagnostic, its widgets kept.</remarks>
public sealed class PdfUnknownField : PdfTerminalField
{
    internal PdfUnknownField(FieldInfo info, CosObject[] widgets)
        : base(info, PdfFieldKind.Unknown, widgets)
    {
    }
}
