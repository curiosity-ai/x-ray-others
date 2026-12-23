namespace XRay.Pdf.Structure;

/// <summary>How often a standard structure type, or a content item, may occur as a child of another: one cell of the containment table.</summary>
/// <remarks>ISO 32000-2 §14.8.4.2 and Annex L, Table L.1; ISO/TS 32005 §7.2, Table 4.</remarks>
internal enum StructureOccurrence
{
    /// <summary>Shall not occur.</summary>
    Never,

    /// <summary>Shall not occur unless the parent element is used as a grouping level element: a use no machine check decides.</summary>
    NeverUnlessGrouping,

    /// <summary>May occur any number of times (<c>0..n</c>).</summary>
    Any,

    /// <summary>May occur, but not more than once (<c>0..1</c>).</summary>
    AtMostOnce,

    /// <summary>Shall occur exactly once (<c>1</c>): a <c>Document</c> in the structure tree root.</summary>
    ExactlyOnce,

    /// <summary>Governed by the parent type's description: <c>Part</c>, <c>Div</c> and <c>NonStruct</c> take their parent's rules (§14.8.4.4).</summary>
    ByDescription,

    /// <summary>Allowed as the ruby assembly of §14.8.4.7.3 lays it out (<c>[a]</c>).</summary>
    Ruby,

    /// <summary>Allowed as the warichu assembly of §14.8.4.7.3 lays it out (<c>[b]</c>).</summary>
    Warichu,
}

/// <summary>
/// The parent-child relationships between the standard structure types of the PDF 1.7 and PDF 2.0 standard structure namespaces.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4.2 and Annex L, Table L.2 (the PDF 2.0 types) and ISO/TS 32005 §5.5 and §7.2, Table 5 (the same table extended with the eleven types
/// defined solely in the PDF 1.7 namespace). Transcribed from the children columns of ISO/TS 32005:2023 Table 5, whose parents
/// columns say the same; the cells between PDF 2.0 types equal the matrix attached to ISO 32000-2 (errata of July 2024,
/// <c>ISO32000-2_AnnexL_matrix-version072024.xlsx</c>).
/// </para>
/// <para>
/// Two cells follow that matrix where the printed tables differ. <c>P</c> may hold <c>Table</c> (the matrix and ISO/TS 32005 Table
/// 5; the printed Table L.2 has no such row). <c>WP</c> may hold <c>Figure</c> (the matrix; both printed tables show a stray
/// <c>c</c> where the occurrence should be).
/// </para>
/// </remarks>
internal static class StructureNestingTable
{
    /// <summary>The index of the structure tree root, a parent only (Table 354; not a structure type).</summary>
    public const int StructTreeRoot = 0;

    /// <summary>The index of a content item, a child only: a marked-content reference or an object reference (§14.7.5).</summary>
    public const int ContentItem = 53;

    /// <summary>The names of the rows and columns, in the order of ISO/TS 32005 Table 5; numbered headings are <c>Hn</c>.</summary>
    private static readonly string[] Names =
    [
        "StructTreeRoot", "Document", "DocumentFragment", "Part", "Div", "Art", "Sect", "TOC", "TOCI", "Aside", "BlockQuote", "NonStruct", "Private",
        "Title", "Sub", "P", "Note", "Code", "Hn", "H", "Lbl", "Em", "Strong", "Span", "Quote", "Link", "Reference", "Annot", "Form", "Ruby", "RB",
        "RT", "RP", "Warichu", "WT", "WP", "FENote", "Index", "L", "LI", "LBody", "BibEntry", "Table", "TR", "TH", "TD", "THead", "TBody", "TFoot",
        "Caption", "Figure", "Formula", "Artifact", "content item",
    ];

    /// <summary>
    /// One row per parent, one character per child, both in the order of <see cref="Names"/>: <c>.</c> shall not occur, <c>*</c> shall
    /// not occur unless the parent is used as a grouping level element, <c>n</c> 0..n, <c>?</c> 0..1, <c>1</c> exactly once, <c>=</c>
    /// see the parent type's description, <c>a</c> and <c>b</c> the ruby and warichu provisions.
    /// </summary>
    private static readonly string[] Rows =
    [
        // StructTreeRoot Document DocumentFragment Part Div Art Sect TOC TOCI Aside BlockQuote NonStruct Private Title Sub P Note Code Hn H Lbl Em Strong Span Quote Link Reference Annot Form Ruby RB RT RP Warichu WT WP FENote Index L LI LBody BibEntry Table TR TH TD THead TBody TFoot Caption Figure Formula Artifact content item
        ".1....................................................", // StructTreeRoot
        ".nnnnnnn.nnnnn.nnnn?.....n.nn.......nnn...n.......nnn.", // Document
        ".nnnnnnn.nnnnn.nnnn?.....n.nn.......nnn...n.......nnn.", // DocumentFragment
        ".====================....====.......===..==......====.", // Part
        ".====================================================.", // Div
        "..nnn.nn.nnnnn.nnnn?n....n.nn.......nnn...n......nnnn.", // Art
        "..nnnnnn.nnnnn.nnnn?n....n.nn.......nnn...n......nnnn.", // Sect
        "...n...nn..nn....................................?..n.", // TOC
        "....n..n...nn..n....n.....n.........................n.", // TOCI
        ".nnnnnnn..nnn..nnnn?n....nnnn.......nnn...n......?nnnn", // Aside
        ".nnnnnnn..nnnn.nnnn?n....nnnn.......nnn...n......?nnnn", // BlockQuote
        ".=====================================================", // NonStruct
        ".nnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnn", // Private
        "...nn....n.nn..nnn..nnnnnnnnnn...n..n.n..nn......?nnnn", // Title
        "...........nn...nn..nnnnnnnnnn...n..n.n..n........nnnn", // Sub
        "...........nn.n.nn..nnnnnnnnnn...n..n.n..nn.......nnnn", // P
        "..*nnnn..nnnn.nnnn..nnnnnnnnnn...n..nnn..nn......*nnnn", // Note
        "..*nn......nn...n....nnn.nnn........n....n..........nn", // Code
        ".....??....nn.n.nn..nnnnnnnnnn...n..n....n........nnnn", // Hn
        ".....??....nn.n.nn..nnnnnnnnnn...n..n....n........nnnn", // H
        "...........nn.n.nn...nnnnnnnnn...n..n....n........nnnn", // Lbl
        "...........nn.n.nn..nnnnnnnnnn...n..n....n........nnnn", // Em
        "...........nn.n.nn..nnnnnnnnnn...n..n....n........nnnn", // Strong
        "...........nn.n.nn..nnnnnnnnnn...n..n....n........nnnn", // Span
        "...........nn.n.nn..nnnnnnnnnn...n..n....n........nnnn", // Quote
        "..**nnn..**nn*n*nn**nnnnn.nn*n...n..n.*..n*......*nnnn", // Link
        "...........nn...n...nnnn.n.n........n....n........n.nn", // Reference
        "..**nnn..**n.*n*nn**nnnnnn*n*n...n..n.*..n*......*nnnn", // Annot
        "...*n......nn...n*..n.....*.........n.*..n*......?**nn", // Form
        "...........nn.................aaa....................n", // Ruby
        "...........nn.n......nnnnnnnn.......................n=", // RB
        "...........nn.n......nnnnnnnn.......................n=", // RT
        "...........nn.n......nnnnnnnn.......................n=", // RP
        "...........nn.....................bb.................n", // Warichu
        "...........nn.n......nnnnnnnn.......................n=", // WT
        "...........nn.n......nnnnnnnn.....................n.n=", // WP
        "..*nnnn..nnnn.nnnn..nnnnnnnnnn...n..n.n...n......*nnnn", // FENote
        "...nn.n....nn..nn.nn......nn........n.n...n......nnnn.", // Index
        "...........nn.........................nn.........?..n.", // L
        "....n......nn.......n...................n...........nn", // LI
        "...nnnn..nnnn.nnnnn?.nnnnnnnnn...n..nnn..nn......?nnnn", // LBody
        "...nn......nn..nn...nnnn.nnn........n.............n.nn", // BibEntry
        "...........nn..............................n..?n??..n.", // Table
        "...........nn...............................nn......n.", // TR
        "....nnn....nn..nnnn?nnnnnnnnnn...n..nnn..nn.......nnnn", // TH
        "....nnn....nn..nnnn?nnnnnnnnnn...n..nnn..nn.......nnnn", // TD
        "...........nn..............................n........n.", // THead
        "...........nn..............................n........n.", // TBody
        "...........nn..............................n........n.", // TFoot
        "..*nnnn..nnnn.nnnnn?nnnnnnnnnn...n..nnn..nn.......nnnn", // Caption
        "...nnnn..nnnn.*nnnn?nnnnnnnnnn...n..nnn..nn......?nnnn", // Figure
        "...nn....nnnn.nnnnn?nnnnnnnnnn...n..nnn..nn......?nnnn", // Formula
        ".nnnnnnnnnnnnnnnnnn?nnnnnnnnnnnnnnnnnnnnnnnnnnnnn?nnnn", // Artifact
    ];

    private static readonly Dictionary<string, int> Indexes = BuildIndexes();

    /// <summary>The number of rows and columns: the structure tree root, the 52 standard types and the content item.</summary>
    public static int Count => Names.Length;

    /// <summary>The name of a row or column: a standard type (<c>Hn</c> for numbered headings), <c>StructTreeRoot</c> or <c>content item</c>.</summary>
    public static string Name(int index) => Names[index];

    /// <summary>
    /// The index of a standard structure type of either standard structure namespace, or -1 when <paramref name="type"/> is none:
    /// <c>H1</c>, <c>H2</c> and so on are <c>Hn</c> (§14.8.4.5).
    /// </summary>
    public static int IndexOf(string type) =>
        Indexes.TryGetValue(type, out int index) ? index : StandardStructureTypes.IsHn(type) ? Indexes["Hn"] : -1;

    /// <summary>How often <paramref name="child"/> may occur directly in <paramref name="parent"/>.</summary>
    public static StructureOccurrence Get(int parent, int child) => parent == ContentItem
        ? StructureOccurrence.Never
        : Rows[parent][child] switch
        {
            '*' => StructureOccurrence.NeverUnlessGrouping,
            'n' => StructureOccurrence.Any,
            '?' => StructureOccurrence.AtMostOnce,
            '1' => StructureOccurrence.ExactlyOnce,
            '=' => StructureOccurrence.ByDescription,
            'a' => StructureOccurrence.Ruby,
            'b' => StructureOccurrence.Warichu,
            _ => StructureOccurrence.Never,
        };

    /// <summary>
    /// Whether a type takes the containment rules of its parent (§14.8.4.4, Table 365: <c>Part</c>, <c>Div</c> and <c>NonStruct</c>
    /// "shall inherit the containment requirements and limitations of its parent element").
    /// </summary>
    public static bool InheritsContainment(int index) => Names[index] is "Part" or "Div" or "NonStruct";

    private static Dictionary<string, int> BuildIndexes()
    {
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 1; index < ContentItem; index++)
        {
            indexes[Names[index]] = index;
        }

        return indexes;
    }
}
