namespace XRay.Pdf.Structure;

/// <summary>The category each standard structure type has by itself, before its context is looked at.</summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.1 and the Category column of Tables 364 to 375; ISO/TS 32005 Tables 2 and 3 for the types only the PDF 1.7
/// namespace has. <c>FENote</c>, <c>Link</c>, <c>Annot</c>, <c>Form</c>, <c>Figure</c>, <c>Formula</c> and <c>Artifact</c>
/// ("Grouping, Block or Inline") and <c>L</c> ("Block or Inline") have none: §14.8.4.1 decides from where they are used.
/// <c>Caption</c> ("Grouping or Block") is taken as block level, the one of its two categories that places content.
/// </remarks>
internal static class StructureCategories
{
    /// <summary>The kind digit of the types that are block level or inline level depending on where they are used.</summary>
    private const byte ContextualKind = (byte)'5';

    /// <summary>
    /// The named types, each as its kind digit, its name and a space: the digit is the value of its
    /// <see cref="PdfStructureCategory"/>, or <see cref="ContextualKind"/>. Bytes in the program image rather than a switch over
    /// the names, which costs several times the code in every program that resolves an attribute.
    /// </summary>
    private static ReadOnlySpan<byte> Kinds =>
        "0Document 0DocumentFragment "u8
        + "1Part 1Sect 1Div 1Aside 1NonStruct 1Title 1Art 1BlockQuote 1TOC 1TOCI 1Index 1Private "u8
        + "2P 2H 2Table 2Caption "u8
        + "3Sub 3Lbl 3Span 3Em 3Strong 3Ruby 3RB 3RT 3RP 3Warichu 3WT 3WP 3Quote 3Note 3Reference 3BibEntry 3Code "u8
        + "4LI 4LBody 4TR 4TH 4TD 4THead 4TBody 4TFoot "u8
        + "5FENote 5Link 5Annot 5Form 5L 5Figure 5Formula 5Artifact "u8;

    /// <summary>
    /// The category of standard type <paramref name="type"/> when its type alone decides it; <see langword="null"/> when the type
    /// can be block level or inline level, or is not a standard type of the PDF 1.7 or PDF 2.0 namespace.
    /// </summary>
    public static PdfStructureCategory? Fixed(string type)
    {
        int kind = Kind(type) - '0';
        return kind is >= 0 and < ContextualKind - '0' ? (PdfStructureCategory)kind
            : kind < 0 && StandardStructureTypes.IsHn(type) ? PdfStructureCategory.Block
            : null;
    }

    /// <summary>Whether standard type <paramref name="type"/> is block level or inline level depending on where it is used (§14.8.4.1).</summary>
    public static bool IsContextual(string type) => Kind(type) == ContextualKind;

    /// <summary>The kind digit <see cref="Kinds"/> gives <paramref name="type"/>, or 0 when the table does not name it.</summary>
    private static int Kind(string type)
    {
        ReadOnlySpan<byte> kinds = Kinds;
        int at = 0;
        while (at < kinds.Length)
        {
            byte kind = kinds[at++];
            int matched = 0;
            while (matched < type.Length && kinds[at + matched] != (byte)' ' && kinds[at + matched] == type[matched])
            {
                matched++;
            }

            at += matched;
            if (matched == type.Length && kinds[at] == (byte)' ')
            {
                return kind;
            }

            at += kinds[at..].IndexOf((byte)' ') + 1;
        }

        return 0;
    }

    /// <summary>Whether an element of standard type <paramref name="type"/> has no structural meaning, so what is inside it is used where it is (Table 365).</summary>
    public static bool IsTransparent(string type) => type is "NonStruct" or "Private";
}
