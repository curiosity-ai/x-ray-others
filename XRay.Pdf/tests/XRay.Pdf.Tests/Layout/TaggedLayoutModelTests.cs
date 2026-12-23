using XRay.Pdf.Layout;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// Tagged PDF reading through the layout tree: block-level and inline-level elements (ISO 32000-2 §14.8.3, §14.8.4.1),
/// the headers of a table cell (§14.8.4.8.3), continued lists and the standard attributes (§14.8.5), an annotation's
/// <c>Contents</c> as alternate description (§14.9.3, §14.8.2.5.2) and pronunciation hints (§14.9.6).
/// </summary>
public sealed class TaggedLayoutModelTests
{
    private const string Attributes = "layout-tagged-attributes.pdf";

    private static readonly CosName Layout = new("Layout");

    private static readonly CosName TextAlign = new("TextAlign");

    private static readonly CosName TextDecorationType = new("TextDecorationType");

    private static readonly CosName Placement = new("Placement");

    private static readonly CosName Css2 = new("CSS-2");

    [Fact]
    public void The_file_reads_with_no_diagnostic()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        Assert.Empty(document.Diagnostics);
        Assert.Equal(LayoutNodeKind.Section, Assert.Single(tree.Root.Children).Kind);
    }

    [Fact]
    public void Fixed_categories_follow_the_standard_structure_type()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        Assert.Equal(PdfStructureCategory.Document, tree.Root.Category);
        Assert.Equal(PdfStructureCategory.Grouping, tree.Root.Children[0].Category);
        Assert.Equal(PdfStructureCategory.Block, Node(tree, LayoutNodeKind.Heading, "Plan").Category);
        Assert.Equal(PdfStructureCategory.Block, Node(tree, LayoutNodeKind.Paragraph, "Between").Category);
        Assert.Equal(PdfStructureCategory.Block, Nodes(tree).First(static node => node.Kind == LayoutNodeKind.Table).Category);
        Assert.All(
            Nodes(tree).Where(static node => node.Kind is LayoutNodeKind.ListItem or LayoutNodeKind.ListBody or LayoutNodeKind.TableRow or LayoutNodeKind.TableCell),
            static node => Assert.Equal(PdfStructureCategory.Internal, node.Category));
        Assert.All(Nodes(tree).Where(static node => node.Kind == LayoutNodeKind.Label), static node => Assert.Equal(PdfStructureCategory.Inline, node.Category));
        Assert.Equal(PdfStructureCategory.Inline, Node(tree, LayoutNodeKind.Span, "twice").Category);
        Assert.Equal(PdfStructureCategory.Grouping, Node(tree, LayoutNodeKind.Paragraph, "Not struck").Parent!.Category);
    }

    [Fact]
    public void A_type_that_can_be_either_is_inline_level_inside_a_block_level_element_and_block_level_elsewhere()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // 14.8.4.1: Link and Figure inside the P are ILSEs; the Figure and the lists under the Sect, and the lists inside an LBody
        // (internal to a list, not a block-level element), are BLSEs.
        LayoutNode paragraph = Nodes(tree).First(static node => node.Kind == LayoutNodeKind.Paragraph);
        Assert.All(paragraph.Children.Where(static node => node.Kind == LayoutNodeKind.Link), static node => Assert.Equal(PdfStructureCategory.Inline, node.Category));
        LayoutNode[] figures = [.. Nodes(tree).Where(static node => node.Kind == LayoutNodeKind.Figure)];
        Assert.Equal(2, figures.Length);
        Assert.Same(paragraph, figures[0].Parent);
        Assert.Equal(PdfStructureCategory.Inline, figures[0].Category);
        Assert.Equal(PdfStructureCategory.Block, figures[1].Category);
        Assert.All(Nodes(tree).OfType<LayoutList>(), static list => Assert.Equal(PdfStructureCategory.Block, list.Category));
        Assert.Equal(PdfStructureCategory.Inline, figures[0].StructureElement!.Category);
    }

    [Fact]
    public void Placement_defaults_by_category_and_any_value_but_Inline_makes_an_inline_element_block_level()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // Table 378: "Default value: Block for BLSEs, Inline for ILSEs"; a Span with Placement Block is treated as a BLSE.
        LayoutNode callout = Node(tree, LayoutNodeKind.Span, "Callout");
        Assert.Equal(PdfStructureCategory.Block, callout.Category);
        Assert.Equal("Block", Name(callout.StructureElement!.GetAttributeValue(Layout, Placement)));
        Assert.Equal("Block", Name(callout.Parent!.StructureElement!.GetAttributeValue(Layout, Placement)));
        Assert.Equal("Inline", Name(Node(tree, LayoutNodeKind.Link, "guide").StructureElement!.GetAttributeValue(Layout, Placement)));
        Assert.Equal("Inline", Name(Node(tree, LayoutNodeKind.Span, "twice").StructureElement!.GetAttributeValue(Layout, Placement)));
        Assert.Null(tree.Root.Children[0].StructureElement!.GetAttributeValue(Layout, Placement));
    }

    [Fact]
    public void TextDecorationType_reaches_nested_inline_elements_only()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // Table 380: "inheritable only for directly nested ILSEs". The Span and the Em in it take the P's Underline; the P in the Div
        // does not take the Div's LineThrough.
        LayoutNode em = Node(tree, LayoutNodeKind.Span, "twice");
        Assert.Equal("Em", em.StructureElement!.StructureType!.Value);
        Assert.Equal("Underline", Name(em.StructureElement.GetAttributeValue(Layout, TextDecorationType)));
        Assert.Equal("Underline", Name(em.Parent!.StructureElement!.GetAttributeValue(Layout, TextDecorationType)));
        Assert.Equal("Underline", Name(em.Parent.Parent!.StructureElement!.GetAttributeValue(Layout, TextDecorationType)));
        LayoutNode plain = Node(tree, LayoutNodeKind.Paragraph, "Not struck");
        Assert.Equal("LineThrough", Name(plain.Parent!.StructureElement!.GetAttributeValue(Layout, TextDecorationType)));
        Assert.Equal("None", Name(plain.StructureElement!.GetAttributeValue(Layout, TextDecorationType)));
    }

    [Fact]
    public void A_format_owner_overrides_the_standard_owner_when_its_format_is_asked_for()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // 14.8.5.3 step 1: A holds TextAlign Start (Layout), Center (CSS-2) and End (O NSO with a namespace).
        PdfStructureElement paragraph = Node(tree, LayoutNodeKind.Paragraph, "Underlined twice").StructureElement!;
        PdfStructureNamespace export = Assert.Single(paragraph.Attributes, static attributes => attributes.Namespace is not null).Namespace!;
        Assert.Equal("https://example.com/ns/export", export.Name);
        Assert.Equal("Start", Name(paragraph.GetAttributeValue(Layout, TextAlign)));
        Assert.Equal("Center", Name(paragraph.GetAttributeValue(Layout, TextAlign, Css2)));
        Assert.Equal("End", Name(paragraph.GetAttributeValue(Layout, TextAlign, export)));
        Assert.Equal("Start", Name(paragraph.GetAttributeValue(Layout, TextAlign, new CosName("HTML-5.00"))));
        Assert.Equal("Start", Name(paragraph.GetAttributeValue(Layout, TextAlign, PdfStructureNamespace.MathML)));

        // An inherited value is resolved for the same format on the parent.
        PdfStructureElement em = Node(tree, LayoutNodeKind.Span, "twice").StructureElement!;
        Assert.Equal("Start", Name(em.GetAttributeValue(Layout, TextAlign)));
        Assert.Equal("Center", Name(em.GetAttributeValue(Layout, TextAlign, Css2)));
        Assert.Equal("End", Name(em.GetAttributeValue(Layout, TextAlign, export)));
    }

    [Fact]
    public void A_format_owner_in_an_attribute_class_overrides_the_standard_owner_of_the_class()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // The Div has class Fmt: Layout TextAlign End and CSS-2 TextAlign Justify (14.7.6.2); the P in it inherits both.
        PdfStructureElement paragraph = Node(tree, LayoutNodeKind.Paragraph, "Not struck").StructureElement!;
        Assert.Equal("End", Name(paragraph.Parent!.GetAttributeValue(Layout, TextAlign)));
        Assert.Equal("Justify", Name(paragraph.Parent.GetAttributeValue(Layout, TextAlign, Css2)));
        Assert.Equal("End", Name(paragraph.GetAttributeValue(Layout, TextAlign)));
        Assert.Equal("Justify", Name(paragraph.GetAttributeValue(Layout, TextAlign, Css2)));
    }

    [Fact]
    public void A_header_cell_with_no_Scope_takes_the_scope_of_its_position()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // Table 384: first row and column Both, first row Column, first column Row; Beta names Row itself.
        LayoutTableCell[] cells = Cells(tree);
        Assert.Equal(
            ["Item:Both", "Q1:Column", "Q2:Column", "Alpha:Row", "1:", "2:", "Beta:Row", "3:", "4:", "Total:Row", "4:", "6:"],
            cells.Select(static cell => $"{cell.Text}:{cell.Scope}"));
    }

    [Fact]
    public void A_cell_with_no_Headers_finds_its_row_headers_then_its_column_headers()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // 14.8.4.8.3: towards the first cell of the row, then of the column. The corner cell is in neither for a data cell.
        LayoutTableCell[] cells = Cells(tree);
        Assert.Equal(["Alpha", "Q1"], Headers(cells[4]));
        Assert.Equal(["Alpha", "Q2"], Headers(cells[5]));
        Assert.Equal(["Beta", "Q1"], Headers(cells[7]));
        Assert.Equal(["Beta", "Q2"], Headers(cells[8]));
        Assert.Equal(["Item"], Headers(cells[1]));
        Assert.Equal(["Item"], Headers(cells[3]));
        Assert.Empty(cells[0].EffectiveHeaders);

        // The explicit list stays what the Headers attribute names.
        Assert.Empty(cells[4].Headers);
    }

    [Fact]
    public void A_header_cell_with_Headers_ends_the_search_and_adds_the_headers_it_names()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // Total names Item in Headers: a data cell of its row gets Total, then Item, then its column header.
        LayoutTableCell[] cells = Cells(tree);
        Assert.Equal(["Item"], cells[9].Headers.Select(static cell => cell.Text));
        Assert.Equal(["Item"], Headers(cells[9]));
        Assert.Equal(["Total", "Item", "Q1"], Headers(cells[10]));
        Assert.Equal(["Total", "Item", "Q2"], Headers(cells[11]));
        Assert.Same(cells[10].EffectiveHeaders, cells[10].EffectiveHeaders);
    }

    [Fact]
    public void A_continued_list_names_the_list_it_continues()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // Table 382: ContinuedFrom names a list by ID; ContinuedList alone continues the list before it at the same level.
        LayoutList[] lists = [.. Nodes(tree).OfType<LayoutList>()];
        Assert.Equal(5, lists.Length);
        Assert.Null(lists[0].ContinuedFrom);
        Assert.Null(lists[1].ContinuedFrom);
        Assert.Same(lists[0], lists[2].ContinuedFrom);
        Assert.Same(lists[1], lists[3].ContinuedFrom);
        Assert.Same(lists[0], lists[4].ContinuedFrom);
        Assert.Equal("LowerAlpha", lists[3].Numbering);
    }

    [Fact]
    public void An_annotation_is_placed_at_its_object_reference_and_its_Contents_describe_a_node_with_no_Alt()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // 14.8.2.5.2: the Link element holds the annotation through an OBJR; 14.9.3: Contents is its alternate description.
        LayoutNode guide = Node(tree, LayoutNodeKind.Link, "guide");
        Assert.Equal("Open the user guide", Assert.Single(guide.Annotations).Contents);
        Assert.Equal("Open the user guide", guide.AlternateDescription);
        Assert.Null(guide.StructureElement!.AlternateDescription);

        // The element's own Alt comes first.
        LayoutNode site = Node(tree, LayoutNodeKind.Link, "site");
        Assert.Equal("Not the description", Assert.Single(site.Annotations).Contents);
        Assert.Equal("The site", site.AlternateDescription);
    }

    [Fact]
    public void Pronunciation_hints_are_read_from_the_elements_of_the_tree()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Attributes));

        LayoutTree tree = document.ExtractLayout();

        // 14.9.6: Phoneme on the Span, PhoneticAlphabet inherited from the P, the lexicon on the root.
        LayoutNode word = Node(tree, LayoutNodeKind.Span, "tomato");
        Assert.Equal("t@\"meItoU", word.StructureElement!.Phoneme);
        Assert.Equal("x-sampa", word.StructureElement.PhoneticAlphabet);
        Assert.Null(word.Parent!.StructureElement!.Phoneme);
        Assert.Equal("ipa", tree.Root.StructureElement!.PhoneticAlphabet);
        CosArray lexicons = Assert.IsType<CosArray>(document.StructureTree!.PronunciationLexicon);
        Assert.Equal("lexicon.pls", ((CosString)((CosDictionary)document.Resolve(Assert.Single(lexicons)))[new CosName("F")]).DecodeText());
    }

    [Fact]
    public void Nodes_detected_from_geometry_take_the_category_of_their_kind()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-headings-lists.pdf"));

        LayoutTree tree = document.ExtractLayout();

        Assert.Equal(PdfStructureCategory.Document, tree.Root.Category);
        Assert.All(Nodes(tree).Where(static node => node.Kind is LayoutNodeKind.Heading or LayoutNodeKind.Paragraph), static node => Assert.Equal(PdfStructureCategory.Block, node.Category));
        LayoutList list = Nodes(tree).OfType<LayoutList>().First();
        Assert.Equal(PdfStructureCategory.Block, list.Category);
        Assert.Null(list.ContinuedFrom);
        Assert.Equal(PdfStructureCategory.Internal, list.Children[0].Category);
        Assert.Equal(PdfStructureCategory.Inline, list.Children[0].Children[0].Category);
    }

    private static IEnumerable<LayoutNode> Nodes(LayoutTree tree)
    {
        var pending = new Stack<LayoutNode>();
        pending.Push(tree.Root);
        while (pending.Count > 0)
        {
            LayoutNode node = pending.Pop();
            yield return node;
            for (int index = node.Children.Count - 1; index >= 0; index--)
            {
                pending.Push(node.Children[index]);
            }
        }
    }

    private static LayoutNode Node(LayoutTree tree, LayoutNodeKind kind, string text) =>
        Assert.Single(Nodes(tree), node => node.Kind == kind && node.Text == text);

    private static LayoutTableCell[] Cells(LayoutTree tree) => [.. Nodes(tree).OfType<LayoutTableCell>()];

    private static IEnumerable<string> Headers(LayoutTableCell cell) => cell.EffectiveHeaders.Select(static header => header.Text);

    private static string? Name(CosObject? value) => (value as CosName)?.Value;
}
