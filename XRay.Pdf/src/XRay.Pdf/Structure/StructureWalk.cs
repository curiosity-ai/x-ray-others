using System.Diagnostics.CodeAnalysis;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Structure;

/// <summary>
/// One document-order walk of the structure hierarchy from the root's <c>K</c>, and the reverse indexes it yields: element by
/// dictionary (with its parent), (content stream, MCID) to element, object (OBJR) to element, and ID to element.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.7.2 and §14.7.5. The walk is iterative with an explicit stack and one visited set across all levels, so a
/// <c>K</c> graph that is a DAG or has cycles is read as a tree: an element met a second time is skipped
/// (<c>StructTreeCycle</c>), the hierarchy is cut at <see cref="StructureContext.MaxDepth"/> (<c>StructTreeDepthExceeded</c>).
/// </para>
/// <para>
/// It is the fallback for the parent tree (§14.7.5.4) when that is missing or wrong, and the source of <see cref="PdfStructureElement.Parent"/>
/// for elements found through it. MCIDs are keyed by the content stream they are in: the MCR's <c>Stm</c>, else the page (MCIDs are
/// unique per content stream, §14.7.5.2); a second item with the same key keeps the first (<c>McidDuplicate</c>).
/// </para>
/// </remarks>
internal sealed class StructureWalk
{
    private readonly List<PdfStructureElement> _elements = [];
    private readonly Dictionary<CosDictionary, PdfStructureElement> _byDictionary = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CosObject, Dictionary<int, PdfStructureElement>> _markedContent = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CosObject, PdfStructureElement> _objects = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, PdfStructureElement> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<(CosObject StreamKey, int Mcid), int> _markedContentOrder = new(StreamMcidComparer.Instance);
    private readonly Dictionary<CosObject, int> _objectOrder = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStructureElement, int> _firstItems = new(ReferenceEqualityComparer.Instance);
    private readonly List<CosDictionary?> _itemPages = [];

    public static StructureWalk Empty { get; } = new();

    /// <summary>Gets every element reachable from the root, in document (depth-first, <c>K</c>) order.</summary>
    public IReadOnlyList<PdfStructureElement> Elements => _elements;

    /// <summary>Gets a value indicating whether any element has a content item.</summary>
    public bool HasContentItems { get; private set; }

    public static StructureWalk Build(StructureContext context, StructureStamps stamps)
    {
        var walk = new StructureWalk();
        var visited = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(CosObject Entry, PdfStructureElement? Parent, int Depth)>();
        Push(stack, KidReader.Entries(context, context.Root, stamps), null, 0);
        while (stack.TryPop(out (CosObject Entry, PdfStructureElement? Parent, int Depth) next))
        {
            (CosObject entry, PdfStructureElement? parent, int depth) = next;
            Kid kid = KidReader.Classify(context, entry, parent?.Reference ?? context.RootReference);
            if (parent is null && kid.Kind is KidKind.MarkedContent or KidKind.Object)
            {
                context.Report(StructureDiagnostics.StructTreeRootInvalid, "The structure tree root's K holds a content item; only structure elements may be its children (Table 354). Skipped.", context.RootReference);
                continue;
            }

            switch (kid.Kind)
            {
                case KidKind.Element:
                    walk.VisitElement(context, kid, parent, depth, visited, stack, stamps);
                    break;
                case KidKind.MarkedContent:
                    walk.VisitMarkedContent(context, parent!.CreateMarkedContent(kid));
                    break;
                case KidKind.Object:
                    PdfObjectReference reference = parent!.CreateObjectReference(kid);
                    walk.HasContentItems = true;
                    if (reference.ReferencedObject is not CosNull && walk._objects.TryAdd(reference.ReferencedObject, parent))
                    {
                        walk._objectOrder.Add(reference.ReferencedObject, walk.RecordItem(parent, reference.Page?.Dictionary));
                    }

                    break;
            }
        }

        context.CheckParentTree(walk);
        return walk;
    }

    public bool TryGet(CosDictionary dictionary, [MaybeNullWhen(false)] out PdfStructureElement element) => _byDictionary.TryGetValue(dictionary, out element);

    public bool TryGetObjectParent(CosObject value, [MaybeNullWhen(false)] out PdfStructureElement element) => _objects.TryGetValue(value, out element);

    public bool TryGetById(ReadOnlySpan<byte> id, [MaybeNullWhen(false)] out PdfStructureElement element) => _ids.TryGetValue(Encoding.Latin1.GetString(id), out element);

    /// <summary>
    /// Finds the element whose <c>K</c> holds marked-content sequence <paramref name="mcid"/> of a content stream (a page object
    /// or a stream), and the sequence's position in logical content order: the depth-first order of the hierarchy (§14.8.2.5.1).
    /// </summary>
    public bool TryGetMarkedContent(CosObject streamKey, int mcid, [MaybeNullWhen(false)] out PdfStructureElement element, out int order)
    {
        order = 0;
        element = null;
        return _markedContent.TryGetValue(streamKey, out Dictionary<int, PdfStructureElement>? map)
            && map.TryGetValue(mcid, out element)
            && _markedContentOrder.TryGetValue((streamKey, mcid), out order);
    }

    /// <summary>Finds the element whose <c>K</c> holds <paramref name="value"/> as an object content item, and the item's position in logical content order.</summary>
    public bool TryGetObject(CosObject value, [MaybeNullWhen(false)] out PdfStructureElement element, out int order)
    {
        order = 0;
        return _objects.TryGetValue(value, out element) && _objectOrder.TryGetValue(value, out order);
    }

    /// <summary>
    /// Finds the position in logical content order (§14.8.2.5.1) of the first content item of <paramref name="element"/> or of any
    /// element below it. The walk numbers content items depth first, so the items of an element's subtree are the consecutive
    /// positions from this one.
    /// </summary>
    public bool TryGetFirstItem(PdfStructureElement element, out int order) => _firstItems.TryGetValue(element, out order);

    /// <summary>
    /// Gets the page object of the content item at position <paramref name="order"/> in logical content order, or
    /// <see langword="null"/> when it names none (<c>Pg</c>, Table 355, Table 357, Table 358).
    /// </summary>
    public CosDictionary? ItemPage(int order) => _itemPages[order];

    /// <summary>The MCID-to-element map of one content stream (a page object or a stream), from <c>K</c>.</summary>
    public IReadOnlyDictionary<int, PdfStructureElement>? MarkedContent(CosObject streamKey) =>
        _markedContent.TryGetValue(streamKey, out Dictionary<int, PdfStructureElement>? map) ? map : null;

    /// <summary>The content streams (page objects or streams) whose MCIDs <c>K</c> claims, each with its MCID-to-element map.</summary>
    public IEnumerable<KeyValuePair<CosObject, Dictionary<int, PdfStructureElement>>> MarkedContentStreams => _markedContent;

    /// <summary>
    /// Gives the next content item, of <paramref name="parent"/> and on <paramref name="page"/>, its position in logical content order,
    /// and records that position as the first item of <paramref name="parent"/> and of each ancestor that has none yet. The walk meets
    /// content items in logical order, so an element that already has a first item has an ancestor chain that has one too.
    /// </summary>
    private int RecordItem(PdfStructureElement parent, CosDictionary? page)
    {
        int order = _itemPages.Count;
        _itemPages.Add(page);
        for (PdfStructureElement? element = parent; element is not null; element = element.Parent)
        {
            if (!_firstItems.TryAdd(element, order))
            {
                break;
            }
        }

        return order;
    }

    private static void Push(Stack<(CosObject, PdfStructureElement?, int)> stack, IReadOnlyList<CosObject> entries, PdfStructureElement? parent, int depth)
    {
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            stack.Push((entries[index], parent, depth));
        }
    }

    private void VisitElement(StructureContext context, Kid kid, PdfStructureElement? parent, int depth, HashSet<CosDictionary> visited, Stack<(CosObject, PdfStructureElement?, int)> stack, StructureStamps stamps)
    {
        CosDictionary dictionary = kid.Dictionary!;
        CosReference? where = kid.Reference ?? parent?.Reference;
        if (ReferenceEquals(dictionary, context.Root) || !visited.Add(dictionary))
        {
            context.Report(StructureDiagnostics.StructTreeCycle, "A structure element is reached a second time through K (§14.7.2: the hierarchy is a tree); the second occurrence is skipped.", where);
            return;
        }

        if (depth >= StructureContext.MaxDepth)
        {
            context.Report(StructureDiagnostics.StructTreeDepthExceeded, $"The structure hierarchy nests deeper than {StructureContext.MaxDepth} levels; the rest is not read.", where);
            return;
        }

        var element = new PdfStructureElement(context, dictionary, kid.Reference, parent, parentKnown: true, depth);
        _elements.Add(element);
        _byDictionary.Add(dictionary, element);

        CosDictionary expectedParent = parent?.Dictionary ?? context.Root;
        if (!dictionary.TryGetValue(StructureNames.P, out CosObject? declaredParent) || !ReferenceEquals(context.Resolve(declaredParent), expectedParent))
        {
            context.Report(StructureDiagnostics.StructElemParentMismatch, "A structure element's P is not the element (or root) whose K holds it (Table 355); the K hierarchy is used.", where);
        }

        if (ViewReading.Get(context.Document, dictionary, StructureNames.ID) is CosString id)
        {
            if (!_ids.TryAdd(Encoding.Latin1.GetString(id.Bytes), element))
            {
                context.Report(StructureDiagnostics.IdTreeDuplicate, "Two structure elements have the same ID (Table 355: unique in the document); lookups find the first.", where);
            }
            else if (context.IdTree is not { } idTree || !idTree.TryGetValue(id.Bytes, out CosObject? listed) || !ReferenceEquals(listed, dictionary))
            {
                context.Report(StructureDiagnostics.IdTreeEntryInvalid, "A structure element's ID is not in the structure tree root's IDTree, or maps to another element (Table 354); lookups find it through K.", where);
            }
        }

        Push(stack, KidReader.Entries(context, dictionary, stamps), element, depth + 1);
    }

    private void VisitMarkedContent(StructureContext context, PdfMarkedContentReference item)
    {
        HasContentItems = true;
        if (item.StreamKey is not { } key)
        {
            return;
        }

        if (!_markedContent.TryGetValue(key, out Dictionary<int, PdfStructureElement>? map))
        {
            map = [];
            _markedContent.Add(key, map);
        }

        if (map.TryAdd(item.Mcid, item.Parent))
        {
            _markedContentOrder.Add((key, item.Mcid), RecordItem(item.Parent, item.PageObject));
        }
        else
        {
            context.Report(
                StructureDiagnostics.McidDuplicate,
                $"MCID {item.Mcid} of one content stream is a content item of two structure elements (§14.7.5.2: MCIDs are unique per content stream); the first is kept.",
                item.Parent.Reference);
        }
    }

    private sealed class StreamMcidComparer : IEqualityComparer<(CosObject StreamKey, int Mcid)>
    {
        public static readonly StreamMcidComparer Instance = new();

        public bool Equals((CosObject StreamKey, int Mcid) x, (CosObject StreamKey, int Mcid) y) => ReferenceEquals(x.StreamKey, y.StreamKey) && x.Mcid == y.Mcid;

        public int GetHashCode((CosObject StreamKey, int Mcid) obj) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.StreamKey), obj.Mcid);
    }
}
