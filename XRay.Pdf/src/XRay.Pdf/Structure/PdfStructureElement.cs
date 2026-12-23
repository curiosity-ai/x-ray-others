using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Structure;

/// <summary>A structure element: one node of a document's structure tree, a live view over its structure element dictionary.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.7.2, Table 355. Every property reads the dictionary when called; <see cref="Children"/> enumerates
/// <c>K</c> on each call. Two views of the same dictionary are equal.
/// </para>
/// <para>
/// The tree's shape comes from <c>K</c>, read downward from the root: <see cref="Parent"/> is the element whose <c>K</c> holds this one,
/// not what this element's <c>P</c> entry says. A <c>P</c> that disagrees is a <c>StructElemParentMismatch</c> diagnostic. A child
/// that is the element itself or one of its ancestors (a cycle) is left out of <see cref="Children"/> with a <c>StructTreeCycle</c>
/// diagnostic, and the hierarchy is cut below 256 levels (<c>StructTreeDepthExceeded</c>), so a recursive walk over
/// <see cref="Children"/> always ends.
/// </para>
/// <para>ISO 32000-2 §14.8.1.</para>
/// </remarks>
public sealed class PdfStructureElement : PdfStructureItem, IEquatable<PdfStructureElement>
{
    private readonly StructureContext _context;
    private readonly PdfStructureElement? _parent;
    private readonly bool _parentKnown;

    /// <summary>Gets the document.</summary>
    internal PdfDocument Document => _context.Document;

    internal PdfStructureElement(StructureContext context, CosDictionary dictionary, CosReference? reference, PdfStructureElement? parent, bool parentKnown, int depth)
    {
        _context = context;
        Dictionary = dictionary;
        Reference = reference;
        _parent = parent;
        _parentKnown = parentKnown;
        Depth = depth;
    }

    /// <summary>Gets the structure element dictionary.</summary>
    /// <remarks>ISO 32000-2 §14.7.2, Table 355.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the element, when it was reached through one.</summary>
    public CosReference? Reference { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §14.7.2. The element whose <c>K</c> holds this one, found by walking the tree from the root; <see langword="null"/>
    /// for a child of the root, and for an element that is not reachable from the root.
    /// </remarks>
    public override PdfStructureElement? Parent =>
        _parentKnown ? _parent : _context.Walk.TryGet(Dictionary, out PdfStructureElement? walked) ? walked.Parent : null;

    /// <summary>Gets the structure type (<c>S</c>), or <see langword="null"/> when the element has none.</summary>
    /// <remarks>ISO 32000-2 §14.7.3, Table 355 (required).</remarks>
    public CosName? StructureType => ViewReading.Name(_context.Document, Dictionary, StructureNames.S);

    /// <summary>
    /// Gets the namespace the element is in: its <c>NS</c> namespace dictionary, or <see cref="PdfStructureNamespace.Pdf17"/>, the
    /// default namespace, when it has none.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.7.4, Table 355 (<c>NS</c>, PDF 2.0) and §14.8.6.2: a namespace an element uses shall be listed in the root's
    /// <c>Namespaces</c> array; one that is not is still used, with a <c>NamespaceNotDeclared</c> diagnostic.
    /// </remarks>
    public PdfStructureNamespace Namespace
    {
        get
        {
            if (!Dictionary.TryGetValue(StructureNames.NS, out CosObject? value) || _context.Resolve(value) is not CosDictionary ns)
            {
                return PdfStructureNamespace.Pdf17;
            }

            if (!_context.IsDeclared(ns))
            {
                _context.Report(StructureDiagnostics.NamespaceNotDeclared, "A structure element's namespace is not in the structure tree root's Namespaces array (§14.8.6.2); used anyway.", Reference);
            }

            return _context.Namespace(ns, value as CosReference);
        }
    }

    /// <summary>Gets the standard structure type the element's type resolves to through the role maps, or <see langword="null"/> when it resolves to none.</summary>
    /// <remarks>
    /// ISO 32000-2 §14.7.3, §14.7.4.2, §14.8.6.2; ISO/TS 32005 §5.6. In a tagged PDF (<see cref="PdfMarkInfo.Marked"/>) every element shall
    /// resolve to a standard type (§14.8.4.1); one that does not is a <c>StructureTypeUnresolved</c> diagnostic. See
    /// <see cref="RoleMapping"/> for the chain followed.
    /// </remarks>
    public PdfStructureType? StandardType
    {
        get
        {
            if (StructureType is not { } type)
            {
                return null;
            }

            RoleResolution resolution = _context.ResolveRole(type, Namespace);
            if (resolution.Standard is null && _context.IsTagged)
            {
                _context.Report(StructureDiagnostics.StructureTypeUnresolved, $"The structure type /{type.Value} does not resolve to a standard structure type through the role maps (§14.8.4.1).", Reference);
            }

            return resolution.Standard;
        }
    }

    /// <summary>
    /// Gets the element's category in the basic layout model: the one its standard type has, and for a type that can be block level
    /// or inline level, inline level when the element is used inside a block-level or inline-level element and block level
    /// otherwise. <see langword="null"/> when the type resolves to no standard type of the PDF 1.7 or PDF 2.0 namespace.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.3.2 and §14.8.4.1 (the Category column of Tables 364 to 375; ISO/TS 32005 Tables 2 and 3): "If the
    /// structure element is used inside a block level element, it is an inline level structure element. In all other cases it is
    /// a block level structure element." The element it is used inside is its nearest ancestor that is not a <c>NonStruct</c> or
    /// <c>Private</c> element or of an unresolved type; inside an element that is itself inline level, or of a type that can be
    /// either, it is inline level too. Parts internal to lists and tables (<c>LBody</c>, <c>TD</c>) are not block-level elements,
    /// so a list nested in a list item body is block level, and so is a link there.
    /// </para>
    /// <para>
    /// Table 378: the element's own <c>Placement</c> attribute decides for block-level and inline-level types: <c>Inline</c> is
    /// inline level, any other value block level ("When applied to an ILSE, any value except Inline shall cause the element to be
    /// treated as a BLSE instead").
    /// </para>
    /// </remarks>
    public PdfStructureCategory? Category
    {
        get
        {
            if (StandardName(this) is not { } type)
            {
                return null;
            }

            PdfStructureCategory? ofType = StructureCategories.Fixed(type);
            if (ofType is PdfStructureCategory.Document or PdfStructureCategory.Grouping or PdfStructureCategory.Internal
                || (ofType is null && !StructureCategories.IsContextual(type)))
            {
                return ofType;
            }

            if ((Find(Attributes, StructureNames.Layout, StructureNames.Placement) ?? Find(ClassAttributes, StructureNames.Layout, StructureNames.Placement)) is CosName placement)
            {
                return placement.Value == "Inline" ? PdfStructureCategory.Inline : PdfStructureCategory.Block;
            }

            if (ofType is not null)
            {
                return ofType;
            }

            int depth = 0;
            for (PdfStructureElement? above = Parent; above is not null && depth <= StructureContext.MaxDepth; above = above.Parent, depth++)
            {
                if (StandardName(above) is not { } container || StructureCategories.IsTransparent(container))
                {
                    continue;
                }

                // An element of a type that can be either is block level or inline level: what is inside it is inline level.
                return StructureCategories.Fixed(container) is null or PdfStructureCategory.Block or PdfStructureCategory.Inline
                    ? PdfStructureCategory.Inline
                    : PdfStructureCategory.Block;
            }

            return PdfStructureCategory.Block;
        }
    }

    /// <summary>
    /// Gets the role-mapping chain: the element's own type in its namespace, then each type the root's <c>RoleMap</c> (default
    /// namespace) or a namespace's <c>RoleMapNS</c> maps it to, until no map applies or a type repeats.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.7.3 (cycles are permitted, NOTE 2), §14.7.4.2, §14.8.6.2. Empty when the element has no type.</remarks>
    public IReadOnlyList<PdfStructureType> RoleMapping => StructureType is { } type ? _context.ResolveRole(type, Namespace).Chain : [];

    /// <summary>
    /// The standard type <see cref="StandardType"/> resolves to, without its <c>StructureTypeUnresolved</c> diagnostic: for checks that
    /// report an unresolved type under their own rule.
    /// </summary>
    internal PdfStructureType? ResolvedStandardType => StructureType is { } type ? _context.ResolveRole(type, Namespace).Standard : null;

    /// <summary>Whether <see cref="RoleMapping"/> returns to a type it has already visited (§14.7.3, NOTE 2), which PDF/A level A forbids.</summary>
    internal bool RoleMappingEndsInCycle => StructureType is { } type && _context.ResolveRole(type, Namespace).EndsInCycle;

    /// <summary>Gets or sets the element identifier (<c>ID</c>), a byte string unique in the document, or <see langword="null"/>; setting keeps the root's <c>IDTree</c> in step.</summary>
    /// <remarks>ISO 32000-2 Table 355; looked up through <see cref="PdfStructureTreeRoot.FindElementById(ReadOnlySpan{byte})"/>.</remarks>
    public CosString? Id
    {
        get => ViewReading.Get(_context.Document, Dictionary, StructureNames.ID) as CosString;
        set => SetId(value);
    }

    /// <summary>Gets or sets the title (<c>T</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355.</remarks>
    public string? Title
    {
        get => ViewReading.Text(_context.Document, Dictionary, StructureNames.T);
        set => StructureWriter.SetText(Dictionary, StructureNames.T, value);
    }

    /// <summary>Gets or sets the element's own natural language (<c>Lang</c>, a BCP 47 tag), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355 (PDF 1.4), §14.9.2.</remarks>
    public string? Language
    {
        get => ViewReading.Text(_context.Document, Dictionary, StructureNames.Lang);
        set => StructureWriter.SetText(Dictionary, StructureNames.Lang, value);
    }

    /// <summary>Gets the natural language in effect: <see cref="Language"/>, else the nearest ancestor's, else the catalog's <c>Lang</c>; <see langword="null"/> when none says.</summary>
    /// <remarks>ISO 32000-2 §14.9.2.3: a language specification applies to the element and everything nested in it.</remarks>
    public string? EffectiveLanguage
    {
        get
        {
            for (PdfStructureElement? element = this; element is not null; element = element.Parent)
            {
                if (element.Language is { } language)
                {
                    return language;
                }
            }

            return ViewReading.Text(_context.Document, _context.Document.Catalog, StructureNames.Lang);
        }
    }

    /// <summary>Gets or sets the alternate description (<c>Alt</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355, §14.9.3.</remarks>
    public string? AlternateDescription
    {
        get => ViewReading.Text(_context.Document, Dictionary, StructureNames.Alt);
        set => StructureWriter.SetText(Dictionary, StructureNames.Alt, value);
    }

    /// <summary>Gets or sets the expansion of an abbreviation or acronym (<c>E</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355 (PDF 1.5), §14.9.5.</remarks>
    public string? Expansion
    {
        get => ViewReading.Text(_context.Document, Dictionary, StructureNames.E);
        set => StructureWriter.SetText(Dictionary, StructureNames.E, value);
    }

    /// <summary>Gets or sets the replacement text (<c>ActualText</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355 (PDF 1.4), §14.9.4.</remarks>
    public string? ActualText
    {
        get => ViewReading.Text(_context.Document, Dictionary, StructureNames.ActualText);
        set => StructureWriter.SetText(Dictionary, StructureNames.ActualText, value);
    }

    /// <summary>Gets the element's revision number (<c>R</c>); 0 when absent.</summary>
    /// <remarks>ISO 32000-2 Table 355, §14.7.6.3 (deprecated in PDF 2.0).</remarks>
    public int Revision => ViewReading.Int32(_context.Document, Dictionary, StructureNames.R) is { } revision and >= 0 ? revision : 0;

    /// <summary>Gets the phonetic alphabet in effect for <see cref="Phoneme"/>: the element's <c>PhoneticAlphabet</c>, else the nearest ancestor's, else <c>ipa</c>.</summary>
    /// <remarks>ISO 32000-2 Table 355 (PDF 2.0), §14.9.6.</remarks>
    public string PhoneticAlphabet
    {
        get
        {
            for (PdfStructureElement? element = this; element is not null; element = element.Parent)
            {
                if (ViewReading.Name(_context.Document, element.Dictionary, StructureNames.PhoneticAlphabet) is { } alphabet)
                {
                    return alphabet.Value;
                }
            }

            return "ipa";
        }
    }

    /// <summary>Gets the pronunciation hint (<c>Phoneme</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355 (PDF 2.0), §14.9.6.</remarks>
    public string? Phoneme => ViewReading.Text(_context.Document, Dictionary, StructureNames.Phoneme);

    /// <summary>Gets the page named by the element's own <c>Pg</c>, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 Table 355. Content items carry their effective page (<see cref="PdfMarkedContentReference.Page"/>).</remarks>
    public PdfPage? Page => _context.FindPage(Dictionary.TryGetValue(StructureNames.Pg, out CosObject? page) ? page : null);

    /// <summary>Gets the elements this element refers to (<c>Ref</c>), such as the footnote a reference points at.</summary>
    /// <remarks>ISO 32000-2 Table 355 (PDF 2.0).</remarks>
    public IReadOnlyList<PdfStructureElement> References
    {
        get
        {
            if (ViewReading.Get(_context.Document, Dictionary, StructureNames.Ref) is not CosArray array)
            {
                return [];
            }

            var references = new List<PdfStructureElement>(array.Count);
            foreach (CosObject item in array)
            {
                if (_context.Resolve(item) is CosDictionary element)
                {
                    references.Add(_context.Walk.TryGet(element, out PdfStructureElement? walked)
                        ? walked
                        : new PdfStructureElement(_context, element, item as CosReference, null, parentKnown: false, depth: 0));
                }
            }

            return references;
        }
    }

    /// <summary>Gets the files associated with the element (<c>AF</c>), in order.</summary>
    /// <remarks>ISO 32000-2 Tables 354 and 355 (PDF 2.0), and §14.13.6. Read on every call, as <see cref="PdfDocument.AssociatedFiles"/> is.</remarks>
    public IReadOnlyList<PdfFileSpecification> AssociatedFiles => AssociatedFileReader.ReadOwner(_context.Document, Dictionary, Reference);

    /// <summary>Gets the attribute objects of the <c>A</c> entry, in order, each with its revision number.</summary>
    /// <remarks>ISO 32000-2 Table 355 (<c>A</c>), §14.7.6.1, §14.7.6.3.</remarks>
    public IReadOnlyList<PdfAttributeObject> Attributes =>
        AttributeReader.ReadObjects(_context, Dictionary.TryGetValue(StructureNames.A, out CosObject? value) ? value : null, Reference);

    /// <summary>Gets the attribute class names of the <c>C</c> entry, in order.</summary>
    /// <remarks>ISO 32000-2 Table 355 (<c>C</c>), §14.7.6.2.</remarks>
    public IReadOnlyList<CosName> ClassNames => [.. ReadClassNames().Select(static entry => entry.Name)];

    /// <summary>Gets the attribute objects the classes of <see cref="ClassNames"/> stand for in the root's <c>ClassMap</c>, in class order.</summary>
    /// <remarks>ISO 32000-2 §14.7.6.2. A class not in the class map contributes nothing.</remarks>
    public IReadOnlyList<PdfAttributeObject> ClassAttributes
    {
        get
        {
            var attributes = new List<PdfAttributeObject>();
            foreach ((CosName name, int revision) in ReadClassNames())
            {
                attributes.AddRange(AttributeReader.ReadClass(_context, name, revision, Reference));
            }

            return attributes;
        }
    }

    /// <summary>
    /// Gets the children (<c>K</c>), in logical order: structure elements, marked-content references and object references.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 Table 355 (<c>K</c>), §14.7.5, §14.8.2.5 (the order of <c>K</c> is the logical reading order). Entries that are not
    /// valid children, and children that would close a cycle or exceed the depth limit, are left out with a diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfStructureItem> Children
    {
        get
        {
            var children = new List<PdfStructureItem>();
            foreach (CosObject entry in KidReader.Entries(_context, Dictionary))
            {
                Kid kid = KidReader.Classify(_context, entry, Reference);
                switch (kid.Kind)
                {
                    case KidKind.Element:
                        if (IsSelfOrAncestor(kid.Dictionary!))
                        {
                            _context.Report(StructureDiagnostics.StructTreeCycle, "A structure element's K holds the element itself or one of its ancestors (§14.7.2); left out.", kid.Reference ?? Reference);
                        }
                        else if (Depth + 1 >= StructureContext.MaxDepth)
                        {
                            _context.Report(StructureDiagnostics.StructTreeDepthExceeded, $"The structure hierarchy nests deeper than {StructureContext.MaxDepth} levels; the rest is not read.", Reference);
                        }
                        else
                        {
                            children.Add(new PdfStructureElement(_context, kid.Dictionary!, kid.Reference, this, parentKnown: true, Depth + 1));
                        }

                        break;
                    case KidKind.MarkedContent:
                        children.Add(CreateMarkedContent(kid));
                        break;
                    case KidKind.Object:
                        children.Add(CreateObjectReference(kid));
                        break;
                }
            }

            return children;
        }
    }

    /// <summary>The depth of the element below the root (a child of the root is 0), as far as the view knows it.</summary>
    internal int Depth { get; }

    /// <summary>Changes the element's structure type and namespace (<c>S</c> and <c>NS</c>).</summary>
    /// <param name="type">The new type.</param>
    /// <exception cref="ArgumentException">The type's name is empty, or its namespace is a namespace dictionary of another document.</exception>
    /// <remarks>ISO 32000-2 Table 355 (<c>S</c>, <c>NS</c>), §14.7.4; see <see cref="PdfStructureTreeRoot.AddElement(PdfStructureType)"/> for how the namespace is written.</remarks>
    public void SetStructureType(PdfStructureType type) => StructureWriter.SetType(_context, Dictionary, type);

    /// <summary>Adds a structure element of <paramref name="type"/> as the element's last child.</summary>
    /// <param name="type">The child's structure type and namespace.</param>
    /// <returns>The new element: a new indirect object whose <c>P</c> is this element.</returns>
    /// <exception cref="ArgumentException">The type's name is empty, or its namespace is a namespace dictionary of another document.</exception>
    /// <remarks>ISO 32000-2 §14.7.2, Table 355 (<c>K</c>, <c>P</c>); §14.8.2.5: the order of <c>K</c> is the logical reading order.</remarks>
    public PdfStructureElement AddElement(PdfStructureType type) =>
        StructureWriter.AddElement(_context, Dictionary, StructureWriter.ElementReference(_context, this), this, type);

    /// <summary>Adds a structure element of <paramref name="type"/>, in the default namespace, as the element's last child.</summary>
    /// <param name="type">The structure type, such as <c>P</c>.</param>
    /// <returns>The new element.</returns>
    /// <remarks>ISO 32000-2 §14.7.2, Table 355. See <see cref="AddElement(PdfStructureType)"/>.</remarks>
    public PdfStructureElement AddElement(string type) => AddElement(new PdfStructureType(type, PdfStructureNamespace.Pdf17));

    /// <summary>Allocates the next MCID of <paramref name="page"/>'s content and makes that marked-content sequence the element's last content item.</summary>
    /// <param name="page">The page whose content will hold the sequence; give its <c>BDC</c> the returned item's <see cref="PdfMarkedContentReference.Mcid"/>.</param>
    /// <returns>The content item.</returns>
    /// <remarks>
    /// ISO 32000-2 §14.7.5.2 (Table 357), §14.7.5.4 (Table 359). The page gets a <c>StructParents</c> key when it has none
    /// (<c>ParentTreeNextKey</c> advances), and its parent-tree array lists this element at the MCID: the MCID is the first one that
    /// array and the tree's <c>K</c> entries do not use. MCIDs already in the content but in neither are not seen; pass them to
    /// <see cref="AddMarkedContent(PdfPage, int)"/>. The item is written as an integer when the element's <c>Pg</c> is the page (an
    /// element without <c>Pg</c> gets this page), else as an MCR dictionary with its own <c>Pg</c>. <c>K</c> entries naming MCIDs of
    /// 1,000,000 or more, past the longest parent-tree array the reader takes, do not move the allocation.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The content already uses every MCID below 1,000,000, the longest parent-tree array the reader takes.</exception>
    public PdfMarkedContentReference AddMarkedContent(PdfPage page) => StructureWriter.AddMarkedContent(_context, this, page, null, null);

    /// <summary>Makes the marked-content sequence <paramref name="mcid"/> of <paramref name="page"/>'s content the element's last content item.</summary>
    /// <param name="page">The page whose content holds the sequence.</param>
    /// <param name="mcid">The sequence's MCID.</param>
    /// <returns>The content item.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mcid"/> is negative, or 1,000,000 or more: the parent-tree array is padded to the MCID and the reader takes only its first 1,000,000 entries.</exception>
    /// <exception cref="InvalidOperationException">The parent tree already lists an element for that MCID of the page's content.</exception>
    /// <remarks>ISO 32000-2 §14.7.5.2, §14.7.5.4. See <see cref="AddMarkedContent(PdfPage)"/>.</remarks>
    public PdfMarkedContentReference AddMarkedContent(PdfPage page, int mcid) => StructureWriter.AddMarkedContent(_context, this, page, null, mcid);

    /// <summary>Allocates the next MCID of <paramref name="form"/>'s content, drawn on <paramref name="page"/>, and makes that sequence the element's last content item.</summary>
    /// <param name="page">The page the form is drawn on.</param>
    /// <param name="form">The form XObject whose content will hold the sequence; it must be an indirect object.</param>
    /// <returns>The content item: an MCR with <c>Stm</c> naming the form.</returns>
    /// <exception cref="InvalidOperationException">The content already uses every MCID below 1,000,000, the longest parent-tree array the reader takes.</exception>
    /// <remarks>
    /// ISO 32000-2 §14.7.5.2 (Table 357, <c>Stm</c>), §14.7.5.4: MCIDs are scoped to their content stream, so the form gets its own
    /// <c>StructParents</c> key and parent-tree array.
    /// </remarks>
    public PdfMarkedContentReference AddMarkedContent(PdfPage page, PdfFormXObject form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return StructureWriter.AddMarkedContent(_context, this, page, form, null);
    }

    /// <summary>Makes the marked-content sequence <paramref name="mcid"/> of <paramref name="form"/>'s content, drawn on <paramref name="page"/>, the element's last content item.</summary>
    /// <param name="page">The page the form is drawn on.</param>
    /// <param name="form">The form XObject whose content holds the sequence; it must be an indirect object.</param>
    /// <param name="mcid">The sequence's MCID.</param>
    /// <returns>The content item.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mcid"/> is negative, or 1,000,000 or more (see <see cref="AddMarkedContent(PdfPage, int)"/>).</exception>
    /// <remarks>ISO 32000-2 §14.7.5.2, §14.7.5.4. See <see cref="AddMarkedContent(PdfPage, PdfFormXObject)"/>.</remarks>
    public PdfMarkedContentReference AddMarkedContent(PdfPage page, PdfFormXObject form, int mcid)
    {
        ArgumentNullException.ThrowIfNull(form);
        return StructureWriter.AddMarkedContent(_context, this, page, form, mcid);
    }

    /// <summary>Makes the annotation or XObject <paramref name="target"/> the element's last content item (an object reference).</summary>
    /// <param name="target">The indirect reference to the annotation dictionary or XObject stream.</param>
    /// <param name="page">The page the object is on, written as the OBJR's <c>Pg</c>; <see langword="null"/> to leave it out.</param>
    /// <returns>The content item.</returns>
    /// <exception cref="ArgumentException"><paramref name="target"/> is neither a dictionary nor a stream.</exception>
    /// <exception cref="InvalidOperationException">The object already has a <c>StructParent</c>.</exception>
    /// <remarks>
    /// ISO 32000-2 §14.7.5.3 (Table 358), §14.7.5.4 (Table 359): the object gets a <c>StructParent</c> key, and the parent tree maps that
    /// key to this element.
    /// </remarks>
    public PdfObjectReference AddObjectReference(CosReference target, PdfPage? page) => StructureWriter.AddObjectReference(_context, this, target, page);

    /// <summary>Adds an attribute object of <paramref name="owner"/> to the element's <c>A</c> entry.</summary>
    /// <param name="owner">The attribute owner, such as <c>Layout</c>, <c>List</c>, <c>Table</c> or <c>PrintField</c>.</param>
    /// <returns>The new, empty attribute object, typed by its owner; set its values with <see cref="PdfAttributeObject.SetValue"/>.</returns>
    /// <remarks>ISO 32000-2 Table 355 (<c>A</c>), §14.7.6.1 (Table 360), §14.8.5.2 (Table 376). Later attribute objects win over earlier ones.</remarks>
    public PdfAttributeObject AddAttributes(CosName owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (StructureNames.NSO.Equals(owner))
        {
            throw new ArgumentException("Attributes owned by a namespace are added with AddAttributes(PdfStructureNamespace).", nameof(owner));
        }

        return AddAttributeObject(new CosDictionary { [StructureNames.O] = owner });
    }

    /// <summary>Adds an attribute object owned by the namespace <paramref name="ns"/> (<c>O</c> <c>NSO</c>) to the element's <c>A</c> entry.</summary>
    /// <param name="ns">The owning namespace; it is listed in the root's <c>Namespaces</c> when it is not yet.</param>
    /// <returns>The new, empty attribute object.</returns>
    /// <remarks>ISO 32000-2 §14.7.6.1, Table 360 (<c>NS</c>, PDF 2.0); ISO/TS 32005 §6.</remarks>
    public PdfAttributeObject AddAttributes(PdfStructureNamespace ns)
    {
        ArgumentNullException.ThrowIfNull(ns);
        CosReference reference = StructureWriter.NamespaceReference(_context, ns)
            ?? StructureWriter.GetOrAddNamespace(_context, PdfStructureNamespace.Pdf17Name).Reference!;
        return AddAttributeObject(new CosDictionary { [StructureNames.O] = StructureNames.NSO, [StructureNames.NS] = reference });
    }

    /// <summary>Adds the attribute class <paramref name="className"/> to the element's <c>C</c> entry.</summary>
    /// <param name="className">A class of the root's <c>ClassMap</c> (<see cref="PdfStructureTreeRoot.AddClassAttributes"/>).</param>
    /// <remarks>ISO 32000-2 Table 355 (<c>C</c>), §14.7.6.2.</remarks>
    public void AddClassName(CosName className)
    {
        ArgumentNullException.ThrowIfNull(className);
        StructureWriter.AppendTo(_context, Dictionary, StructureNames.C, className);
    }

    /// <summary>Removes the element, with everything under it, from the structure tree.</summary>
    /// <exception cref="InvalidOperationException">The element is not reachable from the root.</exception>
    /// <remarks>
    /// ISO 32000-2 §14.7.2, §14.7.5.4. The element leaves its parent's <c>K</c>; for it and every element under it, the parent tree
    /// stops listing them (their MCIDs' array entries become null, their objects lose <c>StructParent</c> and its key), and their IDs
    /// leave the ID tree. The marked content in the page content stays; the dictionaries stay objects of the document until a full save
    /// drops unreachable objects.
    /// </remarks>
    public void Remove() => StructureWriter.Remove(_context, this);

    /// <summary>Returns the content items among <see cref="Children"/>: the marked-content and object references, in order.</summary>
    /// <returns>The content items.</returns>
    /// <remarks>ISO 32000-2 §14.7.5.1.1.</remarks>
    public IReadOnlyList<PdfStructureItem> GetContentItems() => [.. Children.Where(static item => item is not PdfStructureElement)];

    /// <summary>
    /// Returns the value of attribute <paramref name="name"/> of <paramref name="owner"/> in effect for this element: from its
    /// <c>A</c> entry, else from its classes (<c>C</c>), else inherited from the parent when the attribute is inheritable, else the
    /// attribute's default.
    /// </summary>
    /// <param name="owner">The attribute owner, such as <c>Layout</c>, <c>List</c>, <c>PrintField</c> or <c>Table</c>.</param>
    /// <param name="name">The attribute name.</param>
    /// <returns>
    /// The value, or <see langword="null"/> when no source gives one or the default depends on what only the content or the table
    /// tells: <c>Color</c> and <c>BorderColor</c> (the text fill color in effect), and <c>Scope</c> (computed from the cell's
    /// position; <see cref="Layout.LayoutTableCell.Scope"/> has it).
    /// </returns>
    /// <remarks>
    /// ISO 32000-2 §14.8.5.3 steps 2-5 and §14.7.6.2: within <c>A</c>, and within the classes, a later object wins; <c>A</c> wins over
    /// <c>C</c>. Inheritable attributes and defaults follow Tables 378-385 (errata Table 377). <c>Placement</c> defaults to
    /// <c>Block</c> for a block-level element and <c>Inline</c> for an inline-level one (Table 378, <see cref="Category"/>).
    /// <c>TextDecorationType</c> is inherited by an inline-level element only, from the element it is directly nested in
    /// (Table 380). Format owners (step 1, <c>CSS-3</c> and the like) are consulted by the overloads that name a format.
    /// </remarks>
    public CosObject? GetAttributeValue(CosName owner, CosName name)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(name);
        bool decoration = IsTextDecoration(owner, name);
        int depth = 0;
        for (PdfStructureElement? element = this; element is not null && depth <= StructureContext.MaxDepth; element = element.Parent, depth++)
        {
            if ((Find(element.Attributes, owner, name) ?? Find(element.ClassAttributes, owner, name)) is { } value)
            {
                return value;
            }

            if (!element.PassesDown(owner, name, decoration))
            {
                break;
            }
        }

        return DefaultAttribute(owner, name);
    }

    /// <summary>
    /// Returns the value of attribute <paramref name="name"/> in effect for this element when its content is processed for the
    /// export format <paramref name="format"/>: an attribute object owned by the format wins over one owned by
    /// <paramref name="owner"/>.
    /// </summary>
    /// <param name="owner">The standard attribute owner: <c>Layout</c>, <c>List</c>, <c>PrintField</c>, <c>Table</c> or <c>Artifact</c>.</param>
    /// <param name="name">The attribute name.</param>
    /// <param name="format">The format's owner name, such as <c>CSS-2</c> or <c>HTML-5.00</c> (Table 376).</param>
    /// <returns>The value, or <see langword="null"/> as <see cref="GetAttributeValue(CosName, CosName)"/> gives it.</returns>
    /// <remarks>
    /// ISO 32000-2 §14.8.5.3 step 1 and §14.8.5.2: "Such format-specific attributes shall override any corresponding attributes
    /// owned by Layout, List, PrintField, Table or Artifact." At each element the format's value in <c>A</c> comes first, then the
    /// standard owner's in <c>A</c>, then the same two in the classes; an inherited value is resolved the same way on the parent.
    /// </remarks>
    public CosObject? GetAttributeValue(CosName owner, CosName name, CosName format)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(format);
        return ResolveFormatAttribute(owner, name, format, null);
    }

    /// <summary>
    /// Returns the value of attribute <paramref name="name"/> in effect for this element when its content is processed for the
    /// export format a namespace stands for: an attribute object owned by that namespace (<c>O</c> <c>NSO</c> with this
    /// <c>NS</c>) wins over one owned by <paramref name="owner"/>.
    /// </summary>
    /// <param name="owner">The standard attribute owner: <c>Layout</c>, <c>List</c>, <c>PrintField</c>, <c>Table</c> or <c>Artifact</c>.</param>
    /// <param name="name">The attribute name.</param>
    /// <param name="format">The namespace that owns the format's attributes.</param>
    /// <returns>The value, or <see langword="null"/> as <see cref="GetAttributeValue(CosName, CosName)"/> gives it.</returns>
    /// <remarks>ISO 32000-2 §14.8.5.3 step 1 ("or, if the value of the O entry is NSO, the NS entry") and Table 360.</remarks>
    public CosObject? GetAttributeValue(CosName owner, CosName name, PdfStructureNamespace format)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(format);
        return ResolveFormatAttribute(owner, name, null, format);
    }

    /// <inheritdoc/>
    public bool Equals(PdfStructureElement? other) => other is not null && ReferenceEquals(Dictionary, other.Dictionary);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as PdfStructureElement);

    /// <inheritdoc/>
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Dictionary);

    /// <inheritdoc/>
    public override string ToString() => Reference is { } reference ? $"{StructureType?.Value} {reference}" : StructureType?.Value ?? string.Empty;

    /// <summary>Creates the marked-content reference for a classified <c>K</c> entry, with its effective page.</summary>
    internal PdfMarkedContentReference CreateMarkedContent(Kid kid)
    {
        CosDictionary? mcr = kid.Dictionary;
        CosStream? stream = mcr is null ? null : ViewReading.Get(_context.Document, mcr, StructureNames.Stm) as CosStream;
        CosObject? owner = mcr is null ? null : ViewReading.Get(_context.Document, mcr, StructureNames.StmOwn);
        CosDictionary? pageObject = EffectivePage(mcr, kid.Mcid, reportMissing: stream is null);
        PdfPage? page = pageObject is not null && _context.Document.Pages.TryGetPage(pageObject, out PdfPage? found) ? found : null;
        return new PdfMarkedContentReference(this, mcr, kid.Mcid, page, pageObject, stream, owner);
    }

    /// <summary>Creates the object reference for a classified <c>K</c> entry.</summary>
    internal PdfObjectReference CreateObjectReference(Kid kid)
    {
        CosDictionary objr = kid.Dictionary!;
        objr.TryGetValue(StructureNames.Obj, out CosObject? target);
        CosObject referenced = _context.Resolve(target);
        CosDictionary? pageObject = ViewReading.Get(_context.Document, objr, StructureNames.Pg) as CosDictionary
            ?? ViewReading.Get(_context.Document, Dictionary, StructureNames.Pg) as CosDictionary
            ?? (referenced is CosDictionary annotation ? ViewReading.Get(_context.Document, annotation, StructureNames.P) as CosDictionary : null);
        PdfPage? page = pageObject is not null && _context.Document.Pages.TryGetPage(pageObject, out PdfPage? found) ? found : null;
        return new PdfObjectReference(this, objr, referenced, target as CosReference, page);
    }

    /// <summary>
    /// The page object of a marked-content item: the MCR's <c>Pg</c>, else the element's (Table 357); else, as a repair, the nearest
    /// ancestor's, with a <c>StructElemPageMissing</c> diagnostic. Failing that, the page whose parent-tree array lists the element at
    /// that MCID.
    /// </summary>
    internal CosDictionary? EffectivePage(CosDictionary? item, int mcid, bool reportMissing)
    {
        if (item is not null && ViewReading.Get(_context.Document, item, StructureNames.Pg) is CosDictionary itemPage)
        {
            return itemPage;
        }

        if (ViewReading.Get(_context.Document, Dictionary, StructureNames.Pg) is CosDictionary ownPage)
        {
            return ownPage;
        }

        for (PdfStructureElement? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ViewReading.Get(_context.Document, ancestor.Dictionary, StructureNames.Pg) is CosDictionary inherited)
            {
                _context.Report(StructureDiagnostics.StructElemPageMissing, "A structure element holds MCIDs but has no Pg (Table 355); the nearest ancestor's page is used.", Reference);
                return inherited;
            }
        }

        if (!reportMissing)
        {
            return null;
        }

        CosDictionary? fromParentTree = _context.PageFromParentTree(Dictionary, mcid);
        _context.Report(
            StructureDiagnostics.StructElemPageMissing,
            fromParentTree is null
                ? "A structure element holds MCIDs but no Pg names their page (Table 355); their page is unknown."
                : "A structure element holds MCIDs but no Pg names their page (Table 355); the page whose parent-tree entry lists it is used.",
            Reference);
        return fromParentTree;
    }

    /// <summary>The standard type name of an element in the PDF 1.7 or PDF 2.0 namespace, through the role maps, or <see langword="null"/>.</summary>
    private static string? StandardName(PdfStructureElement element) =>
        element.ResolvedStandardType is { IsStandard: true } type && type.Namespace.Kind is PdfStructureNamespaceKind.Pdf17 or PdfStructureNamespaceKind.Pdf20 ? type.Name : null;

    /// <summary>
    /// §14.8.5.3 for an export format: the first of the format's value in <c>A</c> (step 1), the standard owner's in <c>A</c>
    /// (step 2), the classes' (step 3), the parent's resolved value when the attribute is inherited (step 4), and the default
    /// (step 5). A walk of its own, so that a program that names no format does not carry the format lookup.
    /// </summary>
    private CosObject? ResolveFormatAttribute(CosName owner, CosName name, CosName? format, PdfStructureNamespace? formatNamespace)
    {
        bool decoration = IsTextDecoration(owner, name);
        int depth = 0;
        for (PdfStructureElement? element = this; element is not null && depth <= StructureContext.MaxDepth; element = element.Parent, depth++)
        {
            IReadOnlyList<PdfAttributeObject> own = element.Attributes;
            IReadOnlyList<PdfAttributeObject> classes = element.ClassAttributes;
            if ((FindFormat(own, name, format, formatNamespace) ?? Find(own, owner, name)
                ?? FindFormat(classes, name, format, formatNamespace) ?? Find(classes, owner, name)) is { } value)
            {
                return value;
            }

            if (!element.PassesDown(owner, name, decoration))
            {
                break;
            }
        }

        return DefaultAttribute(owner, name);
    }

    private static bool IsTextDecoration(CosName owner, CosName name) =>
        StructureNames.Layout.Equals(owner) && StructureNames.TextDecorationType.Equals(name);

    /// <summary>
    /// Step 4: whether what is nested in this element takes the attribute from it. Table 380: <c>TextDecorationType</c> reaches an
    /// inline-level element from the element it is directly nested in, and no further than the block-level element its line is in.
    /// </summary>
    private bool PassesDown(CosName owner, CosName name, bool decoration) =>
        decoration ? Category == PdfStructureCategory.Inline : StandardAttributes.IsInheritable(owner, name);

    /// <summary>Step 5. Table 378 for <c>Placement</c>: "Default value: Block for BLSEs, Inline for ILSEs."</summary>
    private CosObject? DefaultAttribute(CosName owner, CosName name)
    {
        if (StructureNames.Layout.Equals(owner) && StructureNames.Placement.Equals(name))
        {
            return Category switch
            {
                PdfStructureCategory.Block => StructureNames.Block,
                PdfStructureCategory.Inline => StructureNames.Inline,
                _ => null,
            };
        }

        return StandardAttributes.DefaultValue(owner, name);
    }

    /// <summary>The value of <paramref name="name"/> in the last attribute object owned by the format: by its owner name, or by its namespace under <c>NSO</c>.</summary>
    private static CosObject? FindFormat(IReadOnlyList<PdfAttributeObject> attributes, CosName name, CosName? format, PdfStructureNamespace? formatNamespace)
    {
        for (int index = attributes.Count - 1; index >= 0; index--)
        {
            PdfAttributeObject candidate = attributes[index];
            bool owned = format is not null ? format.Equals(candidate.Owner) : formatNamespace!.Equals(candidate.Namespace);
            if (owned && candidate.GetValue(name) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static CosObject? Find(IReadOnlyList<PdfAttributeObject> attributes, CosName owner, CosName name)
    {
        for (int index = attributes.Count - 1; index >= 0; index--)
        {
            PdfAttributeObject candidate = attributes[index];
            if (owner.Equals(candidate.Owner) && candidate.GetValue(name) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private PdfAttributeObject AddAttributeObject(CosDictionary attributes)
    {
        StructureWriter.AppendTo(_context, Dictionary, StructureNames.A, attributes);
        return PdfAttributeObject.Create(_context, attributes, null, 0);
    }

    /// <summary>Sets <c>ID</c> and moves the element's entry in the ID tree (created when the root has none).</summary>
    private void SetId(CosString? value)
    {
        CosReference reference = StructureWriter.ElementReference(_context, this);
        var root = new PdfStructureTreeRoot(_context);
        if (value is not null && root.FindElementById(value.Bytes) is { } other && !other.Equals(this))
        {
            throw new InvalidOperationException("Another structure element has this ID (Table 355: unique in the document).");
        }

        PdfNameTree? tree = root.IdTree;
        if (Id is { } old && tree is not null && tree.TryGetValue(old.Bytes, out CosObject? listed) && ReferenceEquals(listed, Dictionary))
        {
            tree.Remove(old);
        }

        if (value is null)
        {
            Dictionary.Remove(StructureNames.ID);
            return;
        }

        Dictionary[StructureNames.ID] = value;
        if (tree is null)
        {
            _context.Root[StructureNames.IDTree] = _context.Document.CreateNameTree([KeyValuePair.Create(value, (CosObject)reference)]).RootReference!;
        }
        else
        {
            tree.Set(value, reference);
        }
    }

    private List<(CosName Name, int Revision)> ReadClassNames() =>
        AttributeReader.ReadClassNames(_context, Dictionary.TryGetValue(StructureNames.C, out CosObject? value) ? value : null, Reference);

    private bool IsSelfOrAncestor(CosDictionary candidate)
    {
        int steps = 0;
        for (PdfStructureElement? element = this; element is not null && steps <= StructureContext.MaxDepth; element = element.Parent, steps++)
        {
            if (ReferenceEquals(element.Dictionary, candidate))
            {
                return true;
            }
        }

        return false;
    }
}
