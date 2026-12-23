using XRay.Pdf.Objects;

namespace XRay.Pdf.Structure;

/// <summary>Which structure elements <see cref="StructureNestingValidator"/> holds to the containment table.</summary>
internal enum StructureNestingScope
{
    /// <summary>
    /// The elements in the PDF 2.0 standard structure namespace, by their <c>NS</c> entry or by role mapping: ISO 32000-2 Annex L,
    /// which says nothing about an element of the PDF 1.7 namespace.
    /// </summary>
    Pdf20,

    /// <summary>
    /// The elements in either standard structure namespace: ISO/TS 32005 §7.2, Table 5. The caller leaves out a document of PDF 1.7
    /// elements alone, which §5.2 exempts (<see cref="StructureNestingValidator.UsesOnlyPdf17"/>).
    /// </summary>
    Pdf17AndPdf20,
}

/// <summary>What a <see cref="StructureNestingFinding"/> found.</summary>
internal enum StructureNestingKind
{
    /// <summary>A child the table does not list for its parent ("shall not occur"), or content held directly where none may be.</summary>
    NotAllowed,

    /// <summary>A second child of a type that may occur once (<c>0..1</c>, or the root's single <c>Document</c>).</summary>
    TooMany,

    /// <summary>The structure tree root has no <c>Document</c> (occurrence <c>1</c>).</summary>
    Missing,

    /// <summary>A <c>Ruby</c> or <c>Warichu</c> element whose children are not the assembly §14.8.4.7.3 requires.</summary>
    Sequence,
}

/// <summary>One breach of the containment rules between standard structure elements.</summary>
/// <param name="Kind">What was found.</param>
/// <param name="Parent">
/// The standard type of the element that holds the child, as the table names it (<c>Hn</c> for a numbered heading), or
/// <c>StructTreeRoot</c>.
/// </param>
/// <param name="EffectiveParent">
/// The type whose row decided: <paramref name="Parent"/>, or, when that is a <c>Part</c>, <c>Div</c> or <c>NonStruct</c> taking its
/// parent's rules (§14.8.4.4), the first ancestor that does not.
/// </param>
/// <param name="Child">The child's standard type as the table names it, or <c>content item</c>.</param>
/// <param name="BothPdf20">
/// Whether every element involved is in the PDF 2.0 namespace, so that ISO 32000-2 Annex L itself has the rule; otherwise it is ISO/TS
/// 32005 Table 5's.
/// </param>
/// <param name="Message">What in the tree breaks the rule.</param>
/// <param name="Reference">The child element (the parent for content, a missing child or a sequence), when it is an indirect object.</param>
/// <remarks>ISO 32000-2 §14.8.4.2 and Annex L; ISO/TS 32005 §7.2.</remarks>
internal readonly record struct StructureNestingFinding(
    StructureNestingKind Kind,
    string Parent,
    string EffectiveParent,
    string Child,
    bool BothPdf20,
    string Message,
    CosReference? Reference);

/// <summary>
/// Checks a structure tree against the parent-child relationships between the standard structure elements: the entry point the
/// tagged-PDF validation uses and a PDF/UA check can share.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4.2, §14.8.4.7.3 and Annex L (Table L.2); ISO/TS 32005 §5.5 and §7.2 (Table 5); ISO 32000-2 §14.8.4.4 for <c>Part</c>, <c>Div</c> and
/// <c>NonStruct</c>, which take the containment rules of their parent; §14.8.4.7.3 for the ruby and warichu assemblies. An element
/// counts by the standard type it resolves to through the role maps ("shall also apply to structure elements that are role mapped").
/// An element that resolves to no standard type, or to one of another namespace such as MathML (§14.8.6.3), is outside the table: no
/// rule is applied between it and its parent or its children.
/// </para>
/// <para>
/// A cell that says "shall not occur unless the parent element is used as a grouping level element" is not reported: whether an
/// element is used at the grouping level is not something its dictionary states.
/// </para>
/// </remarks>
internal static class StructureNestingValidator
{
    private static readonly int Document = StructureNestingTable.IndexOf("Document");
    private static readonly int Artifact = StructureNestingTable.IndexOf("Artifact");
    private static readonly int Ruby = StructureNestingTable.IndexOf("Ruby");
    private static readonly int Warichu = StructureNestingTable.IndexOf("Warichu");
    private static readonly int[][] RubyAssemblies =
    [
        [StructureNestingTable.IndexOf("RB"), StructureNestingTable.IndexOf("RT")],
        [StructureNestingTable.IndexOf("RB"), StructureNestingTable.IndexOf("RP"), StructureNestingTable.IndexOf("RT"), StructureNestingTable.IndexOf("RP")],
    ];

    private static readonly int[][] WarichuAssemblies =
    [
        [StructureNestingTable.IndexOf("WP"), StructureNestingTable.IndexOf("WT"), StructureNestingTable.IndexOf("WP")],
    ];

    /// <summary>Lists every breach of the containment rules in the tree, in document order. Reads the tree and changes nothing.</summary>
    /// <param name="root">The structure tree root.</param>
    /// <param name="scope">The elements the rules are applied to.</param>
    public static IReadOnlyList<StructureNestingFinding> Check(PdfStructureTreeRoot root, StructureNestingScope scope)
    {
        var walker = new Walker(scope);
        walker.Walk(root);
        return walker.Findings;
    }

    /// <summary>
    /// Whether every structure element is a PDF 1.7 element: in the PDF 1.7 namespace, by its <c>NS</c> entry or by having none, or
    /// role mapped to a type of it. ISO/TS 32005 §5.2 holds such a document to the requirements of ISO 32000-1 and exempts it from
    /// §5.3 to §5.5 and from Table 5.
    /// </summary>
    public static bool UsesOnlyPdf17(PdfStructureTreeRoot root)
    {
        foreach (PdfStructureElement element in root.Elements)
        {
            if (element.Namespace.Kind != PdfStructureNamespaceKind.Pdf17 && element.ResolvedStandardType?.Namespace.Kind != PdfStructureNamespaceKind.Pdf17)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>An element on the path from the root: its row in the table (-1 when the table does not have it) and its namespace.</summary>
    private readonly record struct Frame(int Type, bool Pdf20);

    private sealed class Walker(StructureNestingScope scope)
    {
        private readonly List<Frame> _path = [new Frame(StructureNestingTable.StructTreeRoot, Pdf20: true)];
        private readonly HashSet<CosDictionary> _seen = new(ReferenceEqualityComparer.Instance);

        public List<StructureNestingFinding> Findings { get; } = [];

        public void Walk(PdfStructureTreeRoot root) => CheckChildren(root.Children, root.Reference);

        private void CheckChildren(IReadOnlyList<PdfStructureItem> children, CosReference? parentReference)
        {
            Frame parent = _path[^1];
            string parentName = parent.Type < 0 ? string.Empty : StructureNestingTable.Name(parent.Type);
            Dictionary<int, int>? counts = null;
            List<int>? assembly = parent.Type == Ruby || parent.Type == Warichu ? [] : null;
            bool contentChecked = false;
            bool anyInScope = false;
            bool hasDocument = false;
            bool allPdf20 = true;
            foreach (PdfStructureItem item in children)
            {
                if (item is not PdfStructureElement element)
                {
                    if (!contentChecked && parent.Type > StructureNestingTable.StructTreeRoot)
                    {
                        contentChecked = true;
                        (StructureOccurrence occurrence, bool pdf20, int effective) = Resolve(StructureNestingTable.ContentItem, childPdf20: true);
                        if (occurrence == StructureOccurrence.Never)
                        {
                            Report(StructureNestingKind.NotAllowed, parent, effective, StructureNestingTable.ContentItem, pdf20, $"a {parentName} element holds content directly{Inherited(parent, effective)}", parentReference);
                        }
                    }

                    continue;
                }

                if (!_seen.Add(element.Dictionary))
                {
                    continue;
                }

                Frame child = Classify(element);
                if (child.Type >= 0 && parent.Type >= 0)
                {
                    (StructureOccurrence occurrence, bool pdf20, int effective) = Resolve(child.Type, child.Pdf20);
                    if (effective >= 0)
                    {
                        anyInScope = true;
                        hasDocument |= child.Type == Document;
                        allPdf20 &= child.Pdf20;
                        assembly?.Add(child.Type);
                        string childName = StructureNestingTable.Name(child.Type);
                        switch (occurrence)
                        {
                            case StructureOccurrence.Never:
                                Report(
                                    StructureNestingKind.NotAllowed,
                                    parent,
                                    effective,
                                    child.Type,
                                    pdf20,
                                    parent.Type == StructureNestingTable.StructTreeRoot
                                        ? $"a {childName} element is a child of the structure tree root"
                                        : $"a {childName} element is in a {parentName} element{Inherited(parent, effective)}",
                                    element.Reference);
                                break;
                            case StructureOccurrence.AtMostOnce or StructureOccurrence.ExactlyOnce:
                                counts ??= [];
                                int count = counts.GetValueOrDefault(child.Type) + 1;
                                counts[child.Type] = count;
                                if (count == 2)
                                {
                                    Report(
                                        StructureNestingKind.TooMany,
                                        parent,
                                        effective,
                                        child.Type,
                                        pdf20,
                                        parent.Type == StructureNestingTable.StructTreeRoot
                                            ? $"the structure tree root has more than one {childName} element"
                                            : $"a {parentName} element has more than one {childName}{Inherited(parent, effective)}",
                                        element.Reference);
                                }

                                break;
                        }
                    }
                }

                _path.Add(child);
                CheckChildren(element.Children, element.Reference);
                _path.RemoveAt(_path.Count - 1);
            }

            if (parent.Type == StructureNestingTable.StructTreeRoot && anyInScope && !hasDocument)
            {
                Report(StructureNestingKind.Missing, parent, parent.Type, Document, allPdf20, "the structure tree root has no Document element", parentReference);
            }

            if (assembly is { Count: > 0 })
            {
                CheckAssembly(parent, assembly, parentReference);
            }
        }

        /// <summary>
        /// The ruby and warichu assemblies (§14.8.4.7.3, Table 369): a <c>Ruby</c> "shall contain one RB element followed by either an
        /// RT element or a three-element sequence consisting of RP, RT, and RP"; a <c>Warichu</c> "a three-element sequence consisting
        /// of WP, WT, and WP". Artifacts between the parts are left out; an assembly wrapped in grouping elements is not judged.
        /// </summary>
        private void CheckAssembly(Frame parent, List<int> kids, CosReference? reference)
        {
            kids.RemoveAll(static kid => kid == Artifact);
            if (kids.Count == 0 || kids.Exists(StructureNestingTable.InheritsContainment))
            {
                return;
            }

            bool ruby = parent.Type == Ruby;
            foreach (int[] allowed in ruby ? RubyAssemblies : WarichuAssemblies)
            {
                if (kids.SequenceEqual(allowed))
                {
                    return;
                }
            }

            string found = string.Join(", ", kids.Select(StructureNestingTable.Name));
            Findings.Add(new StructureNestingFinding(
                StructureNestingKind.Sequence,
                StructureNestingTable.Name(parent.Type),
                StructureNestingTable.Name(parent.Type),
                StructureNestingTable.Name(kids[0]),
                parent.Pdf20,
                ruby
                    ? $"a Ruby element's children ({found}) are not RB followed by RT, or by RP, RT and RP"
                    : $"a Warichu element's children ({found}) are not WP, WT and WP",
                reference));
        }

        /// <summary>
        /// The cell that governs <paramref name="child"/> under the element on top of the path: its parent's, or, while the parent is a
        /// <c>Part</c>, <c>Div</c> or <c>NonStruct</c> that defers to its own parent, the first ancestor's that decides. The effective
        /// parent is -1 when an element on the way is outside the table.
        /// </summary>
        private (StructureOccurrence Occurrence, bool Pdf20, int Effective) Resolve(int child, bool childPdf20)
        {
            bool pdf20 = childPdf20;
            for (int index = _path.Count - 1; ; index--)
            {
                Frame frame = _path[index];
                if (frame.Type < 0)
                {
                    return (StructureOccurrence.Any, pdf20, -1);
                }

                pdf20 &= frame.Pdf20;
                StructureOccurrence occurrence = StructureNestingTable.Get(frame.Type, child);
                if (occurrence != StructureOccurrence.ByDescription || !StructureNestingTable.InheritsContainment(frame.Type) || index == 0)
                {
                    return (occurrence, pdf20, frame.Type);
                }
            }
        }

        private Frame Classify(PdfStructureElement element)
        {
            if (element.ResolvedStandardType is not { } standard)
            {
                return new Frame(-1, false);
            }

            return standard.Namespace.Kind switch
            {
                PdfStructureNamespaceKind.Pdf20 => new Frame(StructureNestingTable.IndexOf(standard.Name), true),
                PdfStructureNamespaceKind.Pdf17 when scope == StructureNestingScope.Pdf17AndPdf20 => new Frame(StructureNestingTable.IndexOf(standard.Name), false),
                _ => new Frame(-1, false),
            };
        }

        private void Report(StructureNestingKind kind, Frame parent, int effective, int child, bool pdf20, string message, CosReference? reference) =>
            Findings.Add(new StructureNestingFinding(kind, StructureNestingTable.Name(parent.Type), StructureNestingTable.Name(effective), StructureNestingTable.Name(child), pdf20, message, reference));

        private static string Inherited(Frame parent, int effective) =>
            effective == parent.Type ? string.Empty : $", which takes the containment rules of the {(effective == StructureNestingTable.StructTreeRoot ? "structure tree root" : StructureNestingTable.Name(effective))} above it";
    }
}
