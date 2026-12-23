using System.Text;
using XRay.Pdf.Filters;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <content>
/// Authoring JavaScript actions, document-level scripts and the document's triggers: ISO 32000-2 §12.6.4.17, §12.6.3 and
/// §7.7.4. Scripts are data: the library writes them and never runs, evaluates or checks them.
/// </content>
public sealed partial class PdfDocument
{
    /// <summary>The longest script, in characters, written as a text string; a longer one is a text stream.</summary>
    private const int MaxScriptStringLength = 4096;

    /// <summary>Creates an ECMAScript (JavaScript) action holding <paramref name="script"/>, as a new indirect object.</summary>
    /// <param name="script">The script. Never run, evaluated or checked: the caller owns it.</param>
    /// <returns>The action, to give to a trigger setter such as <see cref="Forms.PdfField.SetAction"/> or <see cref="SetOpenAction"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="script"/> is null or empty.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.6.4.17, Table 221 (PDF 1.3), and §7.9.2.2. Writes <c>&lt;&lt; /S /JavaScript /JS … &gt;&gt;</c>. A script of
    /// ASCII characters up to 4096 long is a text string; a longer one, or one with any other character, is a text stream: UTF-16BE
    /// with a byte order mark, <c>FlateDecode</c>-compressed. A later save of a document below PDF 1.3 raises it to 1.3. A mutation.
    /// </remarks>
    public PdfJavaScriptAction CreateJavaScriptAction(string script)
    {
        ArgumentException.ThrowIfNullOrEmpty(script);
        CosObject js;
        if (script.Length <= MaxScriptStringLength && Ascii.IsValid(script))
        {
            js = new CosString(Encoding.ASCII.GetBytes(script));
        }
        else
        {
            var stream = new CosStream(new CosDictionary { [FilterNames.Filter] = FilterNames.FlateDecode }, ReadOnlyMemory<byte>.Empty);
            EncodeStream(stream, TextStringEncoder.EncodeUtf16(script));
            js = AddObject(stream);
        }

        var dictionary = new CosDictionary
        {
            [NavigationNames.S] = ActionNames.JavaScript,
            [ActionNames.JS] = js,
        };
        CosReference reference = AddObject(dictionary);
        RequireFeature(VersionedFeatures.JavaScriptActions);
        return (PdfJavaScriptAction)PdfAction.Create(this, reference, owner: null)!;
    }

    /// <summary>Adds the document-level script <paramref name="name"/>, or replaces the one of that name.</summary>
    /// <param name="name">The script's name, a key of the name dictionary's <c>JavaScript</c> tree; names are arbitrary.</param>
    /// <param name="script">The script, written as <see cref="CreateJavaScriptAction"/> writes it. Never run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="script"/> is null or empty.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.7.4, Table 32 (PDF 1.3), and §12.6.4.17: a viewer runs these when it opens the document. The name dictionary
    /// and its tree are created when absent; an existing key is found as <see cref="PdfNameDictionary.JavaScriptActions"/> reads it
    /// (PDFDocEncoding, then UTF-16BE, then every key decoded). Read back through <see cref="PdfNameDictionary.JavaScriptActions"/>.
    /// A mutation.
    /// </remarks>
    public void SetDocumentScript(string name, string script)
    {
        ArgumentNullException.ThrowIfNull(name);
        PdfJavaScriptAction action = CreateJavaScriptAction(script);
        CosDictionary names = NameDictionaryForWriting();
        PdfNameTree? tree = GetNameTree(names.TryGetValue(ActionNames.JavaScript, out CosObject? root) ? root : null);
        if (tree is null)
        {
            tree = CreateNameTree([]);
            names[ActionNames.JavaScript] = tree.RootReference!;
        }

        CosString key = FindTextKey(tree, name) ?? new CosString(TextStringEncoder.Encode(name));
        tree.Set(key, action.Reference!);
    }

    /// <summary>Removes the document-level script <paramref name="name"/>.</summary>
    /// <param name="name">The script's name, found as <see cref="SetDocumentScript"/> finds it.</param>
    /// <returns><see langword="true"/> when the document had a script of that name.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.7.4, Table 32. The tree's entry is removed; the tree itself goes with its last entry. The action object stays
    /// until a save drops it as unreachable. A mutation.
    /// </remarks>
    public bool RemoveDocumentScript(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Names?.JavaScript is not { } tree || FindTextKey(tree, name) is not { } key || !tree.Remove(key))
        {
            return false;
        }

        if (!tree.Any() && Catalog.TryGetValue(NavigationNames.Names, out CosObject? entry) && Resolve(entry) is CosDictionary names)
        {
            names.Remove(ActionNames.JavaScript);
        }

        return true;
    }

    /// <summary>Sets the action performed when the document is opened (the catalog's <c>OpenAction</c>), or removes it.</summary>
    /// <param name="action">An action of this document, such as one from <see cref="CreateJavaScriptAction"/>; <see langword="null"/> removes the open action.</param>
    /// <exception cref="ArgumentException"><paramref name="action"/> belongs to another document.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29 (PDF 1.1), and §12.6. An action replaces an open destination (<see cref="OpenDestination"/>);
    /// <see langword="null"/> removes an open action and leaves an open destination. Read back through <see cref="OpenAction"/>. A mutation.
    /// </remarks>
    public void SetOpenAction(PdfAction? action)
    {
        if (action is null)
        {
            if (Catalog.TryGetValue(ActionNames.OpenAction, out CosObject? entry) && Resolve(entry) is CosDictionary)
            {
                Catalog.Remove(ActionNames.OpenAction);
            }

            return;
        }

        Catalog[ActionNames.OpenAction] = AdditionalActionsWriter.ActionValue(this, action, nameof(action));
    }

    /// <summary>Sets the action for one of the document's trigger events (the catalog's <c>AA</c>), or removes it.</summary>
    /// <param name="trigger">The event.</param>
    /// <param name="action">An action of this document; <see langword="null"/> removes the trigger.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="trigger"/> is not a defined value.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> belongs to another document.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.6.3, Table 200 (PDF 1.4), and §7.7.2. The additional-actions dictionary is created when absent and removed
    /// when its last trigger is; <see cref="AdditionalActions"/> reads the change at once. A damaged <c>AA</c> is replaced with an
    /// <c>AdditionalActionsInvalid</c> diagnostic. A later save of a document below PDF 1.4 raises it to 1.4. A mutation.
    /// </remarks>
    public void SetAction(PdfDocumentTrigger trigger, PdfAction? action)
    {
        CosName key = trigger switch
        {
            PdfDocumentTrigger.WillClose => new CosName("WC"),
            PdfDocumentTrigger.WillSave => new CosName("WS"),
            PdfDocumentTrigger.DidSave => new CosName("DS"),
            PdfDocumentTrigger.WillPrint => new CosName("WP"),
            PdfDocumentTrigger.DidPrint => new CosName("DP"),
            _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Not a document trigger."),
        };
        AdditionalActionsWriter.Set(this, Catalog, CatalogReference, key, action, VersionedFeatures.DocumentAdditionalActions);
    }

    /// <summary>The key of <paramref name="tree"/> whose text is <paramref name="name"/>: PDFDocEncoding, then UTF-16BE, then every key decoded.</summary>
    private static CosString? FindTextKey(PdfNameTree tree, string name)
    {
        if (TextStringEncoder.TryEncodePdfDoc(name, out byte[]? pdfDoc) && tree.ContainsKey(new CosString(pdfDoc)))
        {
            return new CosString(pdfDoc);
        }

        var utf16 = new CosString(TextStringEncoder.EncodeUtf16(name));
        if (tree.ContainsKey(utf16))
        {
            return utf16;
        }

        foreach ((CosString key, _) in tree.Reader.EnumerateRaw())
        {
            if (string.Equals(key.DecodeText(), name, StringComparison.Ordinal))
            {
                return key;
            }
        }

        return null;
    }
}
