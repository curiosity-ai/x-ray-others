using System.Text;
using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// The layout tree split into chunks for retrieval and language models: heading paths, tables kept whole or split with
/// their header row repeated, sentence splitting, overlap within a section, page ranges and the two formats.
/// ISO 32000-2 §14.8.4 (the structure types that bound chunks) and §14.8.2.5 (logical content order).
/// </summary>
public sealed class ChunkerTests
{
    private const string Sentence = "The quick brown fox jumps over the lazy dog.";

    [Fact]
    public void Each_heading_of_level_one_or_two_starts_a_chunk_with_the_path_of_headings_above_it()
    {
        LayoutChunk[] chunks = Chunks(new Element(
            "Document",
            new Element("P", new Run("Before any heading.")),
            new Element("H1", new Run("1 Introduction")),
            new Element("P", new Run("Intro text.")),
            new Element("H2", new Run("1.1 Background")),
            new Element("P", new Run("Background text.")),
            new Element("H1", new Run("2 Methods")),
            new Element("H2", new Run("2.3 Sampling")),
            new Element("P", new Run("Sampling text.")),
            new Element("H3", new Run("2.3.1 Detail")),
            new Element("P", new Run("Detail text."))));

        Assert.Equal(
            [
                ("Before any heading.", ""),
                ("1 Introduction\n\nIntro text.", "1 Introduction"),
                ("1.1 Background\n\nBackground text.", "1 Introduction > 1.1 Background"),
                ("2 Methods\n\n2.3 Sampling\n\nSampling text.\n\n2.3.1 Detail\n\nDetail text.", "2 Methods > 2.3 Sampling"),
            ],
            chunks.Select(static chunk => (chunk.Text, string.Join(" > ", chunk.HeadingPath))));
    }

    [Fact]
    public void A_lower_heading_that_does_not_fit_moves_to_the_next_chunk_with_the_block_after_it()
    {
        string paragraph = string.Join(' ', Enumerable.Repeat(Sentence, 2));
        LayoutChunk[] chunks = Chunks(
            new Element(
                "Document",
                new Element("H1", new Run("Top")),
                new Element("P", new Run(paragraph)),
                new Element("H3", new Run("Sub")),
                new Element("P", new Run(paragraph))),
            new ChunkOptions().WithMaxCharacters(110).WithOverlap(0));

        Assert.Equal(2, chunks.Length);
        Assert.Equal("Top\n\n" + paragraph, chunks[0].Text);
        Assert.Equal("Sub\n\n" + paragraph, chunks[1].Text);
        Assert.Equal(["Top", "Sub"], chunks[1].HeadingPath);
    }

    [Fact]
    public void A_table_that_fits_is_kept_whole_and_starts_a_new_chunk_when_the_current_one_is_full()
    {
        string paragraph = string.Join(' ', Enumerable.Repeat(Sentence, 3));
        LayoutChunk[] chunks = Chunks(
            new Element("Document", new Element("P", new Run(paragraph)), SmallTable(rows: 4)),
            new ChunkOptions().WithMaxCharacters(200).WithOverlap(0));

        Assert.Equal(2, chunks.Length);
        Assert.Equal(paragraph, chunks[0].Text);
        Assert.Equal(
            "| Name | Value |\n| --- | --- |\n| Row 1 | 1 |\n| Row 2 | 2 |\n| Row 3 | 3 |\n| Row 4 | 4 |",
            chunks[1].Text);
        Assert.Equal(LayoutNodeKind.Table, Assert.Single(chunks[1].Nodes).Kind);
    }

    [Fact]
    public void A_table_longer_than_a_chunk_is_split_between_rows_each_part_repeating_the_header_row()
    {
        LayoutChunk[] chunks = Chunks(new Element("Document", SmallTable(rows: 12)), new ChunkOptions().WithMaxCharacters(90));

        Assert.True(chunks.Length > 1);
        int row = 0;
        foreach (LayoutChunk chunk in chunks)
        {
            string[] lines = chunk.Text.Split('\n');
            Assert.Equal("| Name | Value |", lines[0]);
            Assert.Equal("| --- | --- |", lines[1]);
            foreach (string line in lines.Skip(2))
            {
                row++;
                Assert.Equal($"| Row {row} | {row} |", line);
            }

            Assert.True(chunk.Text.Length <= 90, chunk.Text);
        }

        Assert.Equal(12, row);
    }

    [Fact]
    public void A_table_not_kept_whole_fills_the_room_left_in_the_current_chunk()
    {
        LayoutChunk[] chunks = Chunks(
            new Element("Document", new Element("P", new Run("Short intro.")), SmallTable(rows: 4)),
            new ChunkOptions().WithMaxCharacters(80).WithTablesWhole(false));

        Assert.StartsWith("Short intro.\n\n| Name | Value |\n| --- | --- |\n| Row 1 | 1 |", chunks[0].Text, StringComparison.Ordinal);
        Assert.All(chunks.Skip(1), static chunk => Assert.StartsWith("| Name | Value |\n| --- | --- |\n", chunk.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void A_paragraph_longer_than_a_chunk_is_split_at_sentence_boundaries()
    {
        string[] sentences = [.. Enumerable.Range(1, 10).Select(static index => $"Sentence number {index} ends here.")];
        LayoutChunk[] chunks = Chunks(
            new Element("Document", new Element("P", new Run(string.Join(' ', sentences)))),
            new ChunkOptions().WithMaxCharacters(100).WithOverlap(0));

        Assert.True(chunks.Length > 1);
        Assert.All(chunks, static chunk => Assert.True(chunk.Text.Length <= 100, chunk.Text));
        Assert.All(chunks, static chunk => Assert.EndsWith("ends here.", chunk.Text, StringComparison.Ordinal));
        Assert.Equal(string.Join(' ', sentences), string.Join(' ', chunks.Select(static chunk => chunk.Text)));
    }

    [Fact]
    public void A_sentence_longer_than_a_chunk_is_split_between_words()
    {
        string sentence = string.Join(' ', Enumerable.Repeat("word", 60)) + ".";
        LayoutChunk[] chunks = Chunks(new Element("Document", new Element("P", new Run(sentence))), new ChunkOptions().WithMaxCharacters(50).WithOverlap(0));

        Assert.All(chunks, static chunk => Assert.True(chunk.Text.Length <= 50, chunk.Text));
        Assert.All(chunks, static chunk => Assert.DoesNotContain("wor ", chunk.Text, StringComparison.Ordinal));
        Assert.Equal(sentence, string.Join(' ', chunks.Select(static chunk => chunk.Text)));
    }

    [Fact]
    public void A_chunk_that_continues_a_section_repeats_the_last_sentences_of_the_one_before()
    {
        string[] sentences = [.. Enumerable.Range(1, 8).Select(static index => $"Fact {index} is stated.")];
        LayoutChunk[] chunks = Chunks(
            new Element("Document", new Element("H1", new Run("Facts")), new Element("P", new Run(string.Join(' ', sentences)))),
            new ChunkOptions().WithMaxCharacters(80).WithOverlap(40));

        Assert.True(chunks.Length > 1);
        for (int index = 1; index < chunks.Length; index++)
        {
            string previous = chunks[index - 1].Text;
            string lastSentence = previous[(previous.LastIndexOf("Fact", StringComparison.Ordinal))..];
            string firstSentence = chunks[index].Text[..(chunks[index].Text.IndexOf('.', StringComparison.Ordinal) + 1)];
            Assert.Contains(firstSentence, previous, StringComparison.Ordinal);
            Assert.Contains(lastSentence, chunks[index].Text, StringComparison.Ordinal);
            Assert.True(chunks[index].Text.Length <= 80, chunks[index].Text);
            Assert.Equal(["Facts"], chunks[index].HeadingPath);
        }
    }

    [Fact]
    public void A_chunk_that_starts_at_a_heading_repeats_nothing_of_the_section_before()
    {
        LayoutChunk[] chunks = Chunks(
            new Element(
                "Document",
                new Element("H1", new Run("One")),
                new Element("P", new Run("First section text.")),
                new Element("H2", new Run("Two")),
                new Element("P", new Run("Second section text."))),
            new ChunkOptions().WithOverlap(100));

        Assert.Equal(["One\n\nFirst section text.", "Two\n\nSecond section text."], chunks.Select(static chunk => chunk.Text));
    }

    [Fact]
    public void Chunks_carry_the_pages_their_blocks_come_from()
    {
        Element root = new(
            "Document",
            new Element("P", new Run("On page one.")),
            TaggedSample.PageBreak,
            new Element("P", new Run("On page two.")));

        LayoutChunk[] small = Chunks(root, new ChunkOptions().WithMaxCharacters(15));
        LayoutChunk whole = Assert.Single(Chunks(root));

        Assert.Equal([(0, 0), (1, 1)], small.Select(static chunk => (chunk.FirstPageIndex, chunk.LastPageIndex)));
        Assert.Equal((0, 1), (whole.FirstPageIndex, whole.LastPageIndex));
    }

    [Fact]
    public void List_items_are_one_per_line_and_markdown_keeps_their_markers()
    {
        Element root = new(
            "Document",
            new Element("H1", new Run("Steps")),
            new Element("L", Item("1.", "Open the file"), Item("2.", "Read the text")) { Entries = "/A << /O /List /ListNumbering /Decimal >>" });

        LayoutChunk plain = Assert.Single(Chunks(root));
        LayoutChunk markdown = Assert.Single(Chunks(root, new ChunkOptions().WithFormat(ChunkFormat.Markdown)));

        Assert.Equal("Steps\n\n1. Open the file\n2. Read the text", plain.Text);
        Assert.Equal("# Steps\n\n1. Open the file\n2. Read the text", markdown.Text);
        Assert.Equal([LayoutNodeKind.Heading, LayoutNodeKind.ListItem, LayoutNodeKind.ListItem], markdown.Nodes.Select(static node => node.Kind));
    }

    [Fact]
    public void Markdown_chunks_keep_emphasis_and_plain_text_chunks_drop_it()
    {
        Element root = new("Document", new Element("P", new Run("Plain "), new Run("bold", "F2"), new Run(" text.")));

        Assert.Equal("Plain bold text.", Assert.Single(Chunks(root)).Text);
        Assert.Equal("Plain **bold** text.", Assert.Single(Chunks(root, new ChunkOptions().WithFormat(ChunkFormat.Markdown))).Text);
    }

    [Fact]
    public void A_figure_is_its_alternate_description()
    {
        Element root = new("Document", new Element("Figure", new Run("x")) { Entries = "/Alt (A bar chart of sales)" });

        Assert.Equal("A bar chart of sales", Assert.Single(Chunks(root)).Text);
        Assert.Equal("*A bar chart of sales*", Assert.Single(Chunks(root, new ChunkOptions().WithFormat(ChunkFormat.Markdown))).Text);
    }

    [Fact]
    public void An_inline_note_follows_the_block_that_refers_to_it()
    {
        Element root = new(
            "Document",
            new Element("P", new Run("Claim"), new Element("Note", new Run("1 Source.")), new Run(" stands.")),
            new Element("P", new Run("Next.")));

        LayoutChunk chunk = Assert.Single(Chunks(root, new ChunkOptions().WithFormat(ChunkFormat.Markdown)));

        Assert.Equal("Claim stands.\n\n1 Source.\n\nNext.", chunk.Text);
    }

    [Fact]
    public void The_chunks_hold_the_trees_own_nodes()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", new Element("H1", new Run("Title")), new Element("P", new Run("Body.")))));
        LayoutTree tree = document.ExtractLayout();

        LayoutChunk chunk = Assert.Single(tree.Chunk());

        Assert.Same(tree.Root.Children[0], chunk.Nodes[0]);
        Assert.Same(tree.Root.Children[1], chunk.Nodes[1]);
    }

    [Fact]
    public void A_document_without_text_has_no_chunks()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(new PdfRectangle(0, 0, 612, 792));

        Assert.Empty(document.ExtractLayout().Chunk());
    }

    [Fact]
    public void Chunks_are_built_lazily()
    {
        Element[] paragraphs = [.. Enumerable.Range(1, 50).Select(static index => new Element("H1", new Run($"Section {index}")))];
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", paragraphs)));
        LayoutTree tree = document.ExtractLayout();

        using IEnumerator<LayoutChunk> enumerator = tree.Chunk().GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("Section 1", enumerator.Current.Text);
    }

    [Fact]
    public void Options_reject_values_out_of_range_and_return_changed_copies()
    {
        var defaults = new ChunkOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => defaults.WithMaxCharacters(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => defaults.WithOverlap(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => defaults.WithFormat((ChunkFormat)7));
        Assert.Equal((2000, 200, true, ChunkFormat.PlainText), (defaults.MaxCharacters, defaults.OverlapCharacters, defaults.KeepTablesWhole, defaults.Format));

        ChunkOptions changed = defaults.WithMaxCharacters(500).WithOverlap(10).WithTablesWhole(false).WithFormat(ChunkFormat.Markdown);

        Assert.Equal((500, 10, false, ChunkFormat.Markdown), (changed.MaxCharacters, changed.OverlapCharacters, changed.KeepTablesWhole, changed.Format));
        Assert.Equal(2000, defaults.MaxCharacters);
    }

    [Theory]
    [InlineData("One. Two! Three? Four", "One.|Two!|Three?|Four")]
    [InlineData("See e.g. the note. Then p. 4 says so.", "See e.g. the note.|Then p. 4 says so.")]
    [InlineData("He said \"Stop.\" Then left.", "He said \"Stop.\"|Then left.")]
    [InlineData("一。二。", "一。|二。")]
    [InlineData("Line one\nLine two", "Line one|Line two")]
    [InlineData("3.14 is pi.", "3.14 is pi.")]
    public void Sentences_end_at_terminal_punctuation_before_white_space(string text, string expected)
    {
        Assert.Equal(expected, string.Join('|', LayoutChunker.Sentences(text)));
    }

    [Fact]
    public void A_word_longer_than_a_piece_is_cut_outside_surrogate_pairs()
    {
        string word = string.Concat(Enumerable.Repeat("\U0001F600", 5));

        string[] pieces = [.. LayoutChunker.Pieces(word, 3)];

        Assert.Equal(word, string.Concat(pieces));
        Assert.All(pieces, static piece => Assert.False(char.IsHighSurrogate(piece[^1])));
    }

    private static Element SmallTable(int rows) => new(
        "Table",
        [
            new Element("TR", new Element("TH", new Run("Name")), new Element("TH", new Run("Value"))),
            .. Enumerable.Range(1, rows).Select(static row => new Element("TR", new Element("TD", new Run($"Row {row}")), new Element("TD", new Run($"{row}")))),
        ]);

    private static Element Item(string label, string body) => new("LI", new Element("Lbl", new Run(label)), new Element("LBody", new Run(body)));

    private static LayoutChunk[] Chunks(Element root, ChunkOptions? options = null)
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(root));
        return [.. document.ExtractLayout().Chunk(options)];
    }
}

/// <summary>Chunks of tagged and untagged corpus files, snapshotted. ISO 32000-2 §14.8.4 and §14.8.2.5.</summary>
public sealed class ChunkSnapshotTests
{
    public static TheoryData<string> Files => ["layout-tagged.pdf", "layout-headings-lists.pdf", "layout-tables.pdf"];

    [Theory]
    [MemberData(nameof(Files))]
    public async Task A_corpus_file_splits_into_the_expected_chunks(string fileName)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Path(fileName), TestContext.Current.CancellationToken);
        LayoutTree tree = document.ExtractLayout();
        var output = new StringBuilder();
        foreach (ChunkFormat format in new[] { ChunkFormat.PlainText, ChunkFormat.Markdown })
        {
            int index = 0;
            foreach (LayoutChunk chunk in tree.Chunk(new ChunkOptions().WithMaxCharacters(240).WithOverlap(60).WithFormat(format)))
            {
                output.Append("==== ").Append(format).Append(" chunk ").Append(++index)
                    .Append(" pages ").Append(chunk.FirstPageIndex + 1).Append('-').Append(chunk.LastPageIndex + 1)
                    .Append(" path [").Append(string.Join(" > ", chunk.HeadingPath)).Append("] nodes [")
                    .Append(string.Join(", ", chunk.Nodes.Select(static node => node.Kind))).Append("]\n")
                    .Append(chunk.Text).Append('\n');
            }
        }

        await Verify(output.ToString()).UseParameters(fileName);
    }
}
