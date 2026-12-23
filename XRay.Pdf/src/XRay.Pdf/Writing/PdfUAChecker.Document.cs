using System.Globalization;
using System.Text;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;

namespace XRay.Pdf.Writing;

/// <content>
/// The PDF/UA checks outside the structure tree and the page content: optional content configurations, file
/// specifications, the encryption dictionary, the outline, destinations and actions, media clip data and human-readable text strings.
/// </content>
/// <remarks>
/// <para>ISO 14289-1 §7.2, §7.10, §7.11, §7.16, §7.18.6.2 and §7.18.7.</para>
/// <para>ISO 14289-2 §8.6, §8.7, §8.8, §8.9.2.4.10 and §8.14.1.</para>
/// <para>Well-Tagged PDF 1.0 §8.6, §8.7, §8.8, §8.9.2.4.10 and §8.14.1.</para>
/// </remarks>
internal sealed partial class PdfUAChecker
{
    private static readonly CosName A = new("A");
    private static readonly CosName AA = new("AA");
    private static readonly CosName AFRelationship = new("AFRelationship");
    private static readonly CosName Alt = new("Alt");
    private static readonly CosName AS = new("AS");
    private static readonly CosName C = new("C");
    private static readonly CosName Configs = new("Configs");
    private static readonly CosName CT = new("CT");
    private static readonly CosName D = new("D");
    private static readonly CosName Desc = new("Desc");
    private static readonly CosName Dest = new("Dest");
    private static readonly CosName EF = new("EF");
    private static readonly CosName EmbeddedFiles = new("EmbeddedFiles");
    private static readonly CosName First = new("First");
    private static readonly CosName FS = new("FS");
    private static readonly CosName Name = new("Name");
    private static readonly CosName Names = new("Names");
    private static readonly CosName Next = new("Next");
    private static readonly CosName OCProperties = new("OCProperties");
    private static readonly CosName OpenAction = new("OpenAction");
    private static readonly CosName Outlines = new("Outlines");
    private static readonly CosName P = new("P");
    private static readonly CosName R = new("R");
    private static readonly CosName Renditions = new("Renditions");
    private static readonly CosName S = new("S");
    private static readonly CosName SD = new("SD");
    private static readonly CosName Title = new("Title");
    private static readonly CosName TU = new("TU");
    private static readonly CosName TypeKey = new("Type");
    private static readonly CosName UF = new("UF");

    private readonly HashSet<CosObject> _actions = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CosObject> _fileSpecifications = new(ReferenceEqualityComparer.Instance);
    private bool _catalogLanguage;

    /// <summary>Whether <paramref name="key"/> of <paramref name="owner"/> is a string that is not empty.</summary>
    private bool HasText(CosDictionary owner, CosName key) => Resolve(owner.GetValueOrDefault(key)) is CosString { Bytes.Length: > 0 };

    /// <summary>The document-level checks: optional content, file specifications, the outline, the open action and named renditions.</summary>
    private void CheckDocumentLevel()
    {
        CheckOptionalContent();
        CheckFileSpecifications();
        CheckOutline();
        CheckDestinationOrAction(_document.Catalog.GetValueOrDefault(OpenAction), null, "the catalog's OpenAction");
        if (Dictionary(_document.Catalog, Names) is { } names && _document.GetNameTree(names.GetValueOrDefault(Renditions)) is { } renditions)
        {
            foreach (KeyValuePair<CosString, CosObject> rendition in renditions)
            {
                CheckRendition(rendition.Value, rendition.Value as CosReference, 0);
            }
        }

        CheckTextString(_document.Catalog, Lang, "the catalog's Lang", null);
    }

    /// <summary>
    /// The optional content configurations (ISO 32000-2 §8.11.4.3): the default configuration and each one in <c>Configs</c> has a
    /// <c>Name</c> that is not empty (ISO 14289-1 §7.10, veraPDF rule 7.10-1, Matterhorn 20-001 for one in <c>Configs</c> and 20-002
    /// for the default; ISO 14289-2 §8.7, rule 8.7-1), and none has an <c>AS</c> entry (7.10-2, Matterhorn 20-003; 8.7-2). Both
    /// clauses ask for the names when <c>Configs</c> lists a configuration, which is what is checked for PDF/UA-2, as veraPDF does;
    /// for PDF/UA-1 the Matterhorn Protocol and veraPDF ask for the default configuration's name whenever there is optional content.
    /// </summary>
    private void CheckOptionalContent()
    {
        if (Dictionary(_document.Catalog, OCProperties) is not { } properties)
        {
            return;
        }

        var configurations = new List<(CosDictionary Configuration, CosReference? Reference, bool IsDefault)>();
        if (Dictionary(properties, D) is { } defaultConfiguration)
        {
            configurations.Add((defaultConfiguration, properties.GetValueOrDefault(D) as CosReference, true));
        }

        if (Resolve(properties.GetValueOrDefault(Configs)) is CosArray configs)
        {
            foreach (CosObject item in configs)
            {
                if (Resolve(item) is CosDictionary configuration)
                {
                    configurations.Add((configuration, item as CosReference, false));
                }
            }
        }

        foreach ((CosDictionary configuration, CosReference? reference, bool isDefault) in configurations)
        {
            if ((_part == 1 || configurations.Exists(one => !one.IsDefault)) && !HasText(configuration, Name))
            {
                Report(
                    "7.10-1",
                    $"{(isDefault ? "the default optional content configuration" : "an optional content configuration in Configs")} has no Name, or an empty one",
                    reference,
                    isDefault ? "20-002" : "20-001");
            }

            CheckTextString(configuration, Name, "an optional content configuration's Name", reference);
            if (configuration.ContainsKey(AS))
            {
                Report("7.10-2", $"{(isDefault ? "the default optional content configuration" : "an optional content configuration in Configs")} has an AS entry", reference);
            }
        }
    }

    /// <summary>
    /// The file specifications: one with an embedded file (<c>EF</c>) has both <c>F</c> and <c>UF</c> (ISO 14289-1 §7.11, veraPDF
    /// rule 7.11-1, Matterhorn 21-001), and each one in the <c>EmbeddedFiles</c> name tree has a <c>Desc</c> (ISO 14289-2 §8.14.1,
    /// rule 8.14.1-1). PDF/UA-1's rule covers every file specification dictionary of the file, wherever it is referenced from.
    /// </summary>
    private void CheckFileSpecifications()
    {
        if (_part == 1)
        {
            // First, so that a specification is reported with its object reference; the name tree hands out resolved values.
            foreach (CosReference reference in _document.EnumerateObjectReferences())
            {
                if (Resolve(reference) is CosDictionary dictionary && dictionary.ContainsKey(EF))
                {
                    CheckEmbeddedFileNames(dictionary, reference);
                }
            }
        }

        if (Dictionary(_document.Catalog, Names) is { } names && _document.GetNameTree(names.GetValueOrDefault(EmbeddedFiles)) is { } embedded)
        {
            foreach (KeyValuePair<CosString, CosObject> file in embedded)
            {
                if (Resolve(file.Value) is not CosDictionary specification)
                {
                    continue;
                }

                CheckEmbeddedFileNames(specification, file.Value as CosReference);
                CheckTextString(specification, Desc, "a file specification's Desc", file.Value as CosReference);
                if (_part == 2 && !HasText(specification, Desc))
                {
                    Report("8.14.1-1", $"the file specification of the embedded file '{file.Key.DecodeText()}' has no Desc entry, or an empty one", file.Value as CosReference);
                }
            }
        }
    }

    /// <summary>A file specification with an embedded file has <c>F</c> and <c>UF</c> (ISO 14289-1 §7.11, rule 7.11-1).</summary>
    private void CheckEmbeddedFileNames(CosDictionary specification, CosReference? reference)
    {
        if (_part != 1 || !specification.ContainsKey(EF) || !_fileSpecifications.Add(specification))
        {
            return;
        }

        bool f = specification.ContainsKey(F);
        bool uf = specification.ContainsKey(UF);
        if (!f || !uf)
        {
            Report("7.11-1", $"the file specification of an embedded file has no {(f ? "UF" : uf ? "F" : "F and no UF")} entry", reference);
        }
    }

    /// <summary>
    /// An encrypted file's encryption dictionary has a <c>P</c> entry (Matterhorn 26-001) whose bit 10, extraction for accessibility,
    /// is set (26-002): ISO 14289-1 §7.16, veraPDF rule 7.16-1. Checked on a file as read; what a save encrypts with always sets
    /// the bit (ISO 32000-2 Table 22 deprecates clearing it).
    /// </summary>
    private void CheckSecurity()
    {
        if (_part != 1 || _document.Security is not { } security)
        {
            return;
        }

        if (Resolve(security.EncryptionDictionary.GetValueOrDefault(P)) is not CosInteger permissions)
        {
            Report("7.16-1", "the file is encrypted and its encryption dictionary has no P entry", checkpoint: "26-001");
        }
        else if ((permissions.Value & (1 << 9)) == 0)
        {
            Report("7.16-1", "the file is encrypted and bit 10 of its encryption dictionary's P entry (extraction for accessibility) is not set", checkpoint: "26-002");
        }
    }

    /// <summary>
    /// The outline (ISO 32000-2 §12.3.3): the language of its items' titles can be determined, which without a language escape in
    /// the string takes the catalog's <c>Lang</c> (ISO 14289-1 §7.2, veraPDF rule 7.2-2, Matterhorn 11-003); in PDF/UA-2 an item's
    /// destination in the document is a structure destination (ISO 14289-2 §8.8, rules 8.8-1 and 8.8-2) and its title does not
    /// use the Private Use Area (§8.6, rule 8.6-1).
    /// </summary>
    private void CheckOutline()
    {
        if (Dictionary(_document.Catalog, Outlines) is not { } outline)
        {
            return;
        }

        var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<CosObject?>();
        pending.Push(outline.GetValueOrDefault(First));
        while (pending.TryPop(out CosObject? next))
        {
            if (Resolve(next) is not CosDictionary item || !seen.Add(item))
            {
                continue;
            }

            var reference = next as CosReference;
            if (!_catalogLanguage && HasText(item, Title))
            {
                Report("7.2-2", "the natural language of an outline item's title cannot be determined: the catalog has no Lang entry", reference);
            }

            CheckTextString(item, Title, "an outline item's Title", reference);
            CheckDestinationOrAction(item.GetValueOrDefault(item.ContainsKey(A) ? A : Dest), reference, "an outline item");
            pending.Push(item.GetValueOrDefault(Next));
            pending.Push(item.GetValueOrDefault(First));
        }
    }

    /// <summary>
    /// Checks a <c>Dest</c> value (an array, or the name of a named destination) or an action with those chained after it
    /// (<c>Next</c>, ISO 32000-2 §12.6.2). PDF/UA-2: a destination in the document is a structure destination (ISO 14289-2 §8.8,
    /// veraPDF rule 8.8-1; ISO 32000-2 §12.3.2.3) and a go-to action has an <c>SD</c> entry (rule 8.8-2; ISO 32000-2 Table 202),
    /// or names a destination whose dictionary has one (ISO 32000-2 §12.3.2.4).
    /// PDF/UA-1: a rendition action's media clip data has <c>CT</c> and <c>Alt</c> (ISO 14289-1 §7.18.6.2).
    /// </summary>
    private void CheckDestinationOrAction(CosObject? value, CosReference? owner, string where)
    {
        switch (Resolve(value))
        {
            case CosArray destination:
                CheckDestination(destination, owner, where);
                break;
            case CosName or CosString when Resolve(value) is var name && _document.FindNamedStructureDestination(name) is null
                && _document.FindNamedDestination(name, out _) is { } named:
                // A named destination that is a dictionary with an SD entry is a structure destination (ISO 32000-2 §12.3.2.4).
                CheckDestination(named.Array, owner, where);
                break;
            case CosDictionary action:
                var pending = new Stack<(CosObject? Action, CosReference? Reference)>();
                pending.Push((action, value as CosReference ?? owner));
                while (pending.TryPop(out (CosObject? Action, CosReference? Reference) next))
                {
                    switch (Resolve(next.Action))
                    {
                        case CosArray several:
                            foreach (CosObject item in several)
                            {
                                pending.Push((item, item as CosReference ?? next.Reference));
                            }

                            break;
                        case CosDictionary one when _actions.Add(one):
                            CheckAction(one, next.Reference, where);
                            pending.Push((one.GetValueOrDefault(Next), next.Reference));
                            break;
                    }
                }

                break;
        }
    }

    private void CheckAction(CosDictionary action, CosReference? reference, string where)
    {
        switch (NameOf(action, S))
        {
            case "GoTo" when _part == 2 && !action.ContainsKey(SD)
                && !(Resolve(action.GetValueOrDefault(D)) is (CosName or CosString) and var name && _document.FindNamedStructureDestination(name) is not null):
                Report("8.8-2", $"a go-to action of {where} has no structure destination (SD)", reference);
                break;
            case "Rendition":
                CheckRendition(action.GetValueOrDefault(R), reference, 0);
                break;
        }
    }

    private void CheckDestination(CosArray destination, CosReference? owner, string where)
    {
        if (_part != 2 || destination.Count == 0)
        {
            return;
        }

        // ISO 32000-2 §12.3.2.3: a structure destination's first element is a structure element, not a page.
        bool structure = Resolve(destination[0]) is CosDictionary target
            && (NameOf(target, TypeKey) is "StructElem" || (NameOf(target, TypeKey) is null && target.ContainsKey(S) && target.ContainsKey(P)));
        if (!structure)
        {
            Report("8.8-1", $"the destination of {where} is in the document and is not a structure destination", owner);
        }
    }

    /// <summary>
    /// A rendition (ISO 32000-2 §13.2.3): a media rendition's clip, when it is media clip data (<c>S</c> <c>MCD</c>), has a
    /// <c>CT</c> entry (ISO 14289-1 §7.18.6.2, veraPDF rule 7.18.6.2-1, Matterhorn 28-014) and an <c>Alt</c> array with text in it
    /// (7.18.6.2-2, Matterhorn 28-015); a selector rendition's renditions are checked in turn.
    /// </summary>
    private void CheckRendition(CosObject? value, CosReference? reference, int depth)
    {
        if (_part != 1 || depth > 16 || Resolve(value) is not CosDictionary rendition || !_actions.Add(rendition))
        {
            return;
        }

        reference = value as CosReference ?? reference;
        switch (NameOf(rendition, S))
        {
            case "SR" when Resolve(rendition.GetValueOrDefault(R)) is CosArray selected:
                foreach (CosObject item in selected)
                {
                    CheckRendition(item, reference, depth + 1);
                }

                break;
            case "MR" when Dictionary(rendition, C) is { } clip && NameOf(clip, S) == "MCD":
                CosReference? clipReference = rendition.GetValueOrDefault(C) as CosReference ?? reference;
                if (!clip.ContainsKey(CT))
                {
                    Report("7.18.6.2-1", "a media clip data dictionary has no CT entry (the content type of its data)", clipReference);
                }

                // A multi-language text array (ISO 32000-2 §14.9.2.5): pairs of a language and the text in it.
                bool described = false;
                if (Resolve(clip.GetValueOrDefault(Alt)) is CosArray alternates)
                {
                    for (int index = 1; index < alternates.Count; index += 2)
                    {
                        described |= Resolve(alternates[index]) is CosString { Bytes.Length: > 0 };
                    }
                }

                if (!described)
                {
                    Report("7.18.6.2-2", "a media clip data dictionary has no Alt entry with a description of the clip", clipReference);
                }

                break;
        }
    }

    /// <summary>
    /// A text string meant to be read by a person does not use the Unicode Private Use Area (ISO 14289-2 §8.6, veraPDF rule 8.6-1;
    /// ISO 32000-2 §7.9.2.2): U+E000 to U+F8FF, or planes 15 and 16.
    /// </summary>
    private void CheckTextString(CosDictionary owner, CosName key, string what, CosReference? reference)
    {
        if (_part != 2 || Resolve(owner.GetValueOrDefault(key)) is not CosString text)
        {
            return;
        }

        foreach (Rune rune in text.DecodeText().EnumerateRunes())
        {
            if (rune.Value is (>= 0xE000 and <= 0xF8FF) or >= 0xF0000)
            {
                Report("8.6-1", string.Create(CultureInfo.InvariantCulture, $"{what} uses the Unicode Private Use Area (U+{rune.Value:X4})"), reference);
                return;
            }
        }
    }
}
