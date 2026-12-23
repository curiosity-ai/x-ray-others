using XRay.Pdf.Objects;

namespace XRay.Pdf.Structure;

/// <summary>
/// The checks behind <see cref="PdfDocument.ValidateTaggedPdf"/>: a document's structure tree against the rules of
/// tagged PDF and, when asked, the rules ISO/TS 32005 adds for the PDF 1.7 and PDF 2.0 standard structure namespaces used together.
/// It reads the tree and changes nothing.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2: §14.8.1 (<c>Marked</c>), §14.8.4.1 (every type standard or role mapped), §14.8.6.2 (namespaces in the root's
/// <c>Namespaces</c>), §14.8.4.2 and Annex L (nesting, through <see cref="StructureNestingValidator"/>), §14.8.4.3 (<c>H</c> and
/// <c>Hn</c> are not mixed within a <c>Document</c>), §14.8.4.7.3 (ruby and warichu assemblies), §14.8.5.3 to §14.8.5.8 (attributes
/// that are not inheritable only on the elements they are meaningful for).
/// </para>
/// <para>
/// ISO/TS 32005: §5.1 (a PDF 2.0 file), §5.2 (a document of PDF 1.7 elements alone is exempt from §5.3 to §5.5 and Table 5), §5.3
/// (a type both namespaces define uses the PDF 2.0 namespace), §5.4 (a PDF 2.0 type declares the PDF 2.0 namespace), §5.5 (the
/// types of Tables 2 and 3 are the PDF 1.7 elements left, nested by Table 5), §5.6 (a custom type has an explicit namespace), §6.2
/// (attributes as their definitions restrict them) and §7.2 (Table 5).
/// </para>
/// </remarks>
internal static class TaggedPdfValidator
{
    private const string Iso32000 = "ISO 32000-2";
    private const string Iso32005 = "ISO/TS 32005";

    private static readonly PdfVersion Pdf20 = new(2, 0);

    /// <summary>
    /// The attributes that are not inheritable and that their definition ties to element types (§14.8.5.3: "Non-inheritable attributes
    /// may be specified only for elements on which they would be meaningful"): owner, attribute names (none for every attribute of
    /// the owner), the standard types they apply to, and the clause that says so.
    /// </summary>
    private static readonly (string Owner, string[] Names, string[] Types, string Clause)[] AttributeRules =
    [
        ("Layout", ["Width", "Height"], ["Figure", "Form", "Formula", "Table", "TH", "TD"], "14.8.5.4.3"),
        ("List", ["ContinuedList", "ContinuedFrom"], ["L"], "14.8.5.5"),
        ("PrintField", ["Role", "Checked", "checked", "Desc"], ["Form"], "14.8.5.6"),
        ("Table", ["RowSpan", "ColSpan", "Headers"], ["TH", "TD"], "14.8.5.7"),
        ("Table", ["Scope", "Short"], ["TH"], "14.8.5.7"),
        ("Table", ["Summary"], ["Table"], "14.8.5.7"),
        ("Artifact", [], ["Artifact"], "14.8.5.8"),
    ];

    /// <summary>Lists the rules the document's structure tree does not meet.</summary>
    /// <param name="document">The document.</param>
    /// <param name="namespaceInclusion">Whether the rules of ISO/TS 32005 are checked too.</param>
    /// <param name="usesOnlyPdf17">Whether every structure element is a PDF 1.7 element (ISO/TS 32005 §5.2).</param>
    public static IReadOnlyList<PdfTaggedPdfRuleViolation> Validate(PdfDocument document, bool namespaceInclusion, out bool usesOnlyPdf17)
    {
        var violations = new List<PdfTaggedPdfRuleViolation>();
        usesOnlyPdf17 = false;
        if (!document.MarkInfo.Marked)
        {
            violations.Add(Violation(Iso32000, "14.8.1", "the mark information dictionary's Marked entry is not true", null));
        }

        if (namespaceInclusion && document.Version < Pdf20)
        {
            violations.Add(Violation(Iso32005, "5.1", $"the file is PDF {document.Version}, by its header and the catalog's Version; a conforming file is PDF 2.0", null));
        }

        if (document.StructureTree is not { } root)
        {
            violations.Add(Violation(Iso32000, "14.7.2", "the catalog has no structure tree root (StructTreeRoot)", null));
            return violations;
        }

        usesOnlyPdf17 = StructureNestingValidator.UsesOnlyPdf17(root);
        bool inclusion = namespaceInclusion && !usesOnlyPdf17;
        var declared = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        foreach (PdfStructureNamespace ns in root.Namespaces)
        {
            declared.Add(ns.Dictionary!);
        }

        var undeclared = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        var headings = new Dictionary<CosDictionary, (bool H, bool Hn)>(ReferenceEqualityComparer.Instance);
        foreach (PdfStructureElement element in root.Elements)
        {
            string? own = element.StructureType?.Value;
            PdfStructureNamespace ns = element.Namespace;
            PdfStructureType? standard = element.ResolvedStandardType;
            if (ns.Dictionary is { } dictionary && !declared.Contains(dictionary) && undeclared.Add(dictionary))
            {
                violations.Add(Violation(Iso32000, "14.8.6.2", $"the namespace {ns.Name} of a structure element is not in the structure tree root's Namespaces array", element.Reference));
            }

            if (standard is null)
            {
                violations.Add(Violation(
                    Iso32000,
                    "14.8.4.1",
                    own is null
                        ? "a structure element has no structure type (S)"
                        : $"the structure type {own} of the namespace {ns.Name} is not a standard structure type and is not role mapped to one",
                    element.Reference));
            }

            if (inclusion)
            {
                CheckNamespaceUse(violations, element, own, ns, standard);
            }

            if (standard is not null)
            {
                CheckAttributes(violations, element, standard.Name);
                bool inScope = standard.Namespace.Kind == PdfStructureNamespaceKind.Pdf20 || (inclusion && standard.Namespace.Kind == PdfStructureNamespaceKind.Pdf17);
                if (inScope && (standard.Name == "H" || StandardStructureTypes.IsHn(standard.Name)))
                {
                    CheckHeading(violations, headings, element, numbered: standard.Name != "H");
                }
            }
        }

        foreach (StructureNestingFinding finding in StructureNestingValidator.Check(root, inclusion ? StructureNestingScope.Pdf17AndPdf20 : StructureNestingScope.Pdf20))
        {
            if (finding.Kind == StructureNestingKind.Sequence)
            {
                violations.Add(Violation(Iso32000, "14.8.4.7.3", finding.Message, finding.Reference));
                continue;
            }

            (string standard, string clause) = finding.BothPdf20 ? (Iso32000, "Annex L") : (Iso32005, "7.2");
            violations.Add(new PdfTaggedPdfRuleViolation($"{standard} {clause} {finding.Parent}-{finding.Child}", finding.Message)
            {
                Standard = standard,
                Clause = clause,
                Reference = finding.Reference,
            });
        }

        return violations;
    }

    /// <summary>
    /// ISO/TS 32005 §5.3, §5.4 and §5.6, for a document §5.2 does not exempt: a type both namespaces define shall use the PDF 2.0
    /// namespace; a type only the PDF 2.0 namespace defines shall declare it; a custom type shall have an explicit namespace.
    /// </summary>
    private static void CheckNamespaceUse(List<PdfTaggedPdfRuleViolation> violations, PdfStructureElement element, string? own, PdfStructureNamespace ns, PdfStructureType? standard)
    {
        if (own is not null && ns.Kind == PdfStructureNamespaceKind.Pdf17 && !StandardStructureTypes.IsPdf17(own))
        {
            if (StandardStructureTypes.IsPdf20(own) && element.RoleMapping.Count == 1)
            {
                violations.Add(Violation(Iso32005, "5.4", $"a {own} element, a type of the PDF 2.0 namespace alone, does not declare the PDF 2.0 namespace", element.Reference));
            }
            else if (ns.IsDefault)
            {
                violations.Add(Violation(Iso32005, "5.6", $"the custom structure type {own} has no explicit namespace", element.Reference));
            }
        }

        if (standard is { Namespace.Kind: PdfStructureNamespaceKind.Pdf17 } && StandardStructureTypes.IsCommon(standard.Name))
        {
            violations.Add(Violation(
                Iso32005,
                "5.3",
                $"a {standard.Name} element is in the PDF 1.7 namespace; a type both standard structure namespaces define shall use the PDF 2.0 namespace",
                element.Reference));
        }
    }

    /// <summary>
    /// ISO 32000-2 §14.8.5.3 with the definitions of §14.8.5.4.3 to §14.8.5.8 (ISO/TS 32005 §6.2: attributes "as restricted by those
    /// attributes' definition"), on the attribute objects of the element's <c>A</c> entry and of its classes.
    /// </summary>
    private static void CheckAttributes(List<PdfTaggedPdfRuleViolation> violations, PdfStructureElement element, string type)
    {
        foreach (PdfAttributeObject attributes in element.Attributes.Concat(element.ClassAttributes))
        {
            if (attributes.Owner?.Value is not { } owner)
            {
                continue;
            }

            foreach ((string ruleOwner, string[] names, string[] types, string clause) in AttributeRules)
            {
                if (ruleOwner != owner || types.Contains(type))
                {
                    continue;
                }

                foreach (CosName key in attributes.Dictionary.Keys)
                {
                    if (key.Value is "O" or "NS" || (names.Length > 0 && !names.Contains(key.Value)))
                    {
                        continue;
                    }

                    violations.Add(Violation(
                        Iso32000,
                        clause,
                        $"the {owner} attribute {key.Value} is on a {type} element; it applies only to {string.Join(", ", types)}",
                        element.Reference));
                }
            }
        }
    }

    /// <summary>
    /// ISO 32000-2 §14.8.4.3: "Within each Document or DocumentFragment structure element, all heading structure elements shall
    /// either be Hn or H", reported once, on the <c>Document</c> or <c>DocumentFragment</c> nearest to the headings.
    /// </summary>
    private static void CheckHeading(List<PdfTaggedPdfRuleViolation> violations, Dictionary<CosDictionary, (bool H, bool Hn)> headings, PdfStructureElement heading, bool numbered)
    {
        PdfStructureElement? document = heading.Parent;
        while (document is not null && document.ResolvedStandardType?.Name is not ("Document" or "DocumentFragment"))
        {
            document = document.Parent;
        }

        if (document is null)
        {
            return;
        }

        (bool h, bool hn) = headings.GetValueOrDefault(document.Dictionary);
        bool mixed = h && hn;
        (h, hn) = (h || !numbered, hn || numbered);
        headings[document.Dictionary] = (h, hn);
        if (h && hn && !mixed)
        {
            violations.Add(Violation(Iso32000, "14.8.4.3", $"a {document.ResolvedStandardType!.Name} element holds both H and numbered headings", document.Reference));
        }
    }

    private static PdfTaggedPdfRuleViolation Violation(string standard, string clause, string message, CosReference? reference) =>
        new($"{standard} {clause}", message) { Standard = standard, Clause = clause, Reference = reference };
}
