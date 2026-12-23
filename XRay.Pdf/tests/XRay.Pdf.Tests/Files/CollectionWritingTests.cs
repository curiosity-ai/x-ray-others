using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Writing;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Files;

/// <summary>
/// Writing portable collections (portfolios): the collection dictionary, schema, sort, view, initial document, folders and
/// collection items, read back through the read model after a save. ISO 32000-2 §12.3.5, §7.11.6.
/// </summary>
public sealed class CollectionWritingTests
{
    private static readonly DateTimeOffset Received = new(2024, 3, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_collection_writes_an_indirect_collection_and_replaces_an_existing_one()
    {
        using PdfDocument document = PdfDocument.Create();

        PdfCollection first = document.CreateCollection();
        PdfCollection second = document.CreateCollection(PdfCollectionView.Tile);

        Assert.NotNull(first.Reference);
        Assert.Equal(second.Reference, document.Catalog[new CosName("Collection")]);
        Assert.NotEqual(first.Reference, second.Reference);
        Assert.Equal("Collection", ((CosName)second.Dictionary[new CosName("Type")]).Value);
        Assert.Equal(PdfCollectionView.Details, first.View);
        Assert.Equal(PdfCollectionView.Tile, document.Collection!.View);
        Assert.Empty(document.Collection.Schema);
    }

    [Theory]
    [InlineData(PdfCollectionView.Details, "D")]
    [InlineData(PdfCollectionView.Tile, "T")]
    [InlineData(PdfCollectionView.Hidden, "H")]
    public void Set_view_writes_the_view_name(PdfCollectionView view, string name)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();

        collection.SetView(view);

        Assert.Equal(name, ((CosName)collection.Dictionary[new CosName("View")]).Value);
        Assert.Equal(view, collection.View);
    }

    [Fact]
    public void The_navigator_view_and_undefined_views_are_refused()
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.Throws<ArgumentException>(() => document.CreateCollection(PdfCollectionView.Navigator));
        PdfCollection collection = document.CreateCollection();
        Assert.Throws<ArgumentException>(() => collection.SetView(PdfCollectionView.Navigator));
        Assert.Throws<ArgumentOutOfRangeException>(() => collection.SetView((PdfCollectionView)42));
        Assert.Equal(PdfCollectionView.Details, collection.View);
    }

    [Fact]
    public void Each_field_type_is_written_with_its_subtype_and_the_next_order()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        PdfCollectionFieldType[] types =
        [
            PdfCollectionFieldType.Text, PdfCollectionFieldType.Number, PdfCollectionFieldType.Date, PdfCollectionFieldType.FileName,
            PdfCollectionFieldType.Description, PdfCollectionFieldType.ModificationDate, PdfCollectionFieldType.CreationDate,
            PdfCollectionFieldType.Size, PdfCollectionFieldType.CompressedSize,
        ];

        for (int index = 0; index < types.Length; index++)
        {
            collection.AddField($"f{index}", $"Field {index}", types[index], visible: index != 1, editable: index == 2);
        }

        IReadOnlyList<PdfCollectionField> schema = document.Collection!.Schema;
        Assert.Equal(types, schema.Select(field => field.Type));
        Assert.Equal(["S", "N", "D", "F", "Desc", "ModDate", "CreationDate", "Size", "CompressedSize"], schema.Select(field => field.TypeName!.Value));
        Assert.Equal(Enumerable.Range(0, types.Length), schema.Select(field => field.Order ?? -1));
        Assert.Equal("Field 3", schema[3].Name);
        Assert.Equal([true, false, true], schema.Take(3).Select(field => field.IsVisible));
        Assert.Equal([false, false, true], schema.Take(3).Select(field => field.IsEditable));
        Assert.Equal("CollectionSchema", ((CosName)((CosDictionary)collection.Dictionary[new CosName("Schema")])[new CosName("Type")]).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => collection.AddField("u", "Unknown", PdfCollectionFieldType.Unknown));
    }

    [Fact]
    public void A_duplicate_or_reserved_field_key_is_refused()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        collection.AddField("from", "From", PdfCollectionFieldType.Text);

        Assert.Throws<ArgumentException>(() => collection.AddField("from", "Sender", PdfCollectionFieldType.Text));
        Assert.Throws<ArgumentException>(() => collection.AddField("Type", "Type", PdfCollectionFieldType.Text));
        Assert.Throws<ArgumentException>(() => collection.AddField(string.Empty, "Empty", PdfCollectionFieldType.Text));
        Assert.Single(collection.Schema);
    }

    [Fact]
    public void Sort_writes_one_key_as_a_name_and_several_as_arrays()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        collection.AddField("from", "From", PdfCollectionFieldType.Text);
        collection.AddField("received", "Received", PdfCollectionFieldType.Date);

        collection.SetSort(["from"]);
        var sort = (CosDictionary)collection.Dictionary[new CosName("Sort")];
        Assert.IsType<CosName>(sort[new CosName("S")]);
        Assert.Equal(["from"], collection.Sort!.Keys);
        Assert.Equal([true], collection.Sort.Ascending);

        collection.SetSort(["received", "from"], ascending: false);
        Assert.Equal(["received", "from"], collection.Sort!.Keys);
        Assert.Equal([false, false], collection.Sort.Ascending);

        Assert.Throws<ArgumentException>(() => collection.SetSort(["size"]));
        Assert.Throws<ArgumentException>(() => collection.SetSort([]));
        Assert.Equal(["received", "from"], collection.Sort!.Keys);
    }

    [Fact]
    public void Removing_a_field_takes_it_out_of_the_sort()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        collection.AddField("from", "From", PdfCollectionFieldType.Text);
        collection.AddField("received", "Received", PdfCollectionFieldType.Date);
        collection.SetSort(["received", "from"], ascending: false);

        Assert.True(collection.RemoveField("received"));
        Assert.False(collection.RemoveField("received"));

        Assert.Equal(["from"], collection.Schema.Select(field => field.Key));
        Assert.Equal(["from"], collection.Sort!.Keys);
        Assert.Equal([false], collection.Sort.Ascending);
        Assert.True(collection.RemoveField("from"));
        Assert.Null(collection.Sort);
        Assert.Equal(0, collection.AddField("to", "To", PdfCollectionFieldType.Text).Order);
    }

    [Fact]
    public void The_initial_document_names_an_embedded_file_or_the_container()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        document.AddEmbeddedFile("photo1.jpg", "jpeg"u8);

        collection.SetInitialDocument("photo1.jpg");
        Assert.Equal("photo1.jpg", collection.InitialDocument);
        Assert.Equal(document.EmbeddedFiles[0].Key, collection.Dictionary[new CosName("D")]);

        collection.SetInitialDocument(null);
        Assert.Null(collection.InitialDocument);
        Assert.Throws<ArgumentException>(() => collection.SetInitialDocument(string.Empty));
    }

    [Fact]
    public void Folders_take_nested_ids_from_free_and_keep_siblings_in_name_order()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();

        PdfCollectionFolder root = collection.CreateRootFolder("Claim 1042");
        Assert.Equal([new PdfCollectionIdRange(1, int.MaxValue)], root.FreeIds);
        PdfCollectionFolder photos = root.AddFolder("Photos");
        PdfCollectionFolder estimates = root.AddFolder("Estimates", "Contractor bids");
        PdfCollectionFolder exterior = photos.AddFolder("Exterior");

        Assert.Equal((0, 1, 2, 3), (root.Id, photos.Id, estimates.Id, exterior.Id));
        Assert.Equal(["Estimates", "Photos"], root.Children.Select(folder => folder.Name));
        PdfCollectionFolder read = document.Collection!.RootFolder!;
        Assert.Equal([new PdfCollectionIdRange(4, int.MaxValue)], read.FreeIds);
        Assert.Equal(["Estimates", "Photos"], read.Children.Select(folder => folder.Name));
        Assert.Equal("Contractor bids", read.Children[0].Description);
        Assert.Equal(["Exterior"], read.Children[1].Children.Select(folder => folder.Name));
        Assert.Same(read.Dictionary, document.Resolve(read.Children[1].Dictionary[new CosName("Parent")]));
        Assert.Equal(photos.Reference, exterior.Dictionary[new CosName("Parent")]);
        Assert.Throws<InvalidOperationException>(() => collection.CreateRootFolder("Other"));
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_folder_id_skips_ids_in_use_and_splits_the_free_range()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        PdfCollectionFolder root = collection.CreateRootFolder("Root");
        root.Dictionary[new CosName("Free")] = new CosArray([new CosInteger(5), new CosInteger(9)]);

        PdfCollectionFolder first = root.AddFolder("A");
        first.Dictionary[new CosName("ID")] = new CosInteger(6);
        root.Dictionary[new CosName("Free")] = new CosArray([new CosInteger(6), new CosInteger(9)]);
        PdfCollectionFolder second = root.AddFolder("B");

        Assert.Equal(7, second.Id);
        Assert.Equal([new PdfCollectionIdRange(6, 6), new PdfCollectionIdRange(8, 9)], document.Collection!.RootFolder!.FreeIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("a\0b")]
    [InlineData("trailing.")]
    public void A_folder_name_that_is_not_a_file_name_is_refused(string name)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        PdfCollectionFolder root = collection.CreateRootFolder("Root");

        Assert.Throws<ArgumentException>(() => root.AddFolder(name));
        Assert.Throws<ArgumentException>(() => document.CreateCollection().CreateRootFolder(name));
    }

    [Fact]
    public void Sibling_folder_names_differ_ignoring_case()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollectionFolder root = document.CreateCollection().CreateRootFolder("Root");
        root.AddFolder("Photos");

        Assert.Throws<ArgumentException>(() => root.AddFolder("PHOTOS"));
        Assert.Throws<ArgumentException>(() => root.AddFolder(new string('x', 256)));
        root.AddFolder(new string('x', 255));
    }

    [Fact]
    public void A_file_moved_into_a_folder_gets_the_folder_prefix_and_keeps_the_initial_document()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        PdfCollectionFolder root = collection.CreateRootFolder("Root");
        PdfCollectionFolder photos = root.AddFolder("Photos");
        PdfEmbeddedFileEntry entry = document.AddEmbeddedFile("front.jpg", "jpeg"u8);
        collection.SetInitialDocument("front.jpg");

        photos.Add(entry);

        Assert.Equal("<1>front.jpg", entry.Name);
        Assert.Equal(1, entry.FolderId);
        Assert.Equal("front.jpg", entry.FileName);
        PdfEmbeddedFileEntry read = Assert.Single(document.EmbeddedFiles);
        Assert.Equal("<1>front.jpg", read.Name);
        Assert.Same(photos.Dictionary, collection.GetFolder(read)!.Dictionary);
        Assert.Equal("<1>front.jpg", collection.InitialDocument);

        root.Add(entry);
        Assert.Equal("<0>front.jpg", Assert.Single(document.EmbeddedFiles).Name);
        Assert.Same(root.Dictionary, collection.GetFolder(entry)!.Dictionary);
    }

    [Fact]
    public void Two_files_in_a_folder_differ_ignoring_case()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollectionFolder photos = document.CreateCollection().CreateRootFolder("Root").AddFolder("Photos");
        photos.Add(document.AddEmbeddedFile("front.jpg", "a"u8));
        PdfEmbeddedFileEntry other = document.AddEmbeddedFile("FRONT.jpg", "b"u8);
        PdfEmbeddedFileEntry invalid = document.AddEmbeddedFile("a:b.jpg", "c"u8);

        Assert.Throws<ArgumentException>(() => photos.Add(other));
        Assert.Throws<ArgumentException>(() => photos.Add(invalid));
        Assert.Equal(["<1>front.jpg", "FRONT.jpg", "a:b.jpg"], document.EmbeddedFiles.Select(entry => entry.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_file_of_another_document_or_outside_the_tree_is_refused()
    {
        using PdfDocument document = PdfDocument.Create();
        using PdfDocument other = PdfDocument.Create();
        PdfCollectionFolder root = document.CreateCollection().CreateRootFolder("Root");
        PdfEmbeddedFileEntry foreign = other.AddEmbeddedFile("a.txt", "a"u8);
        PdfEmbeddedFileEntry removed = document.AddEmbeddedFile("b.txt", "b"u8);
        document.RemoveEmbeddedFile("b.txt");

        Assert.Throws<ArgumentException>(() => root.Add(foreign));
        Assert.Throws<ArgumentException>(() => root.Add(removed));
    }

    [Fact]
    public void A_folder_of_a_replaced_collection_is_refused()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollectionFolder root = document.CreateCollection().CreateRootFolder("Root");
        document.CreateCollection();

        Assert.Throws<InvalidOperationException>(() => root.AddFolder("A"));
        Assert.Throws<InvalidOperationException>(() => root.Add(document.AddEmbeddedFile("a.txt", "a"u8)));
    }

    [Fact]
    public void Item_values_of_each_type_are_written_with_optional_prefixes()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCollection collection = document.CreateCollection();
        collection.AddField("from", "From", PdfCollectionFieldType.Text);
        collection.AddField("received", "Received", PdfCollectionFieldType.Date);
        collection.AddField("amount", "Amount", PdfCollectionFieldType.Number);
        PdfEmbeddedFileEntry entry = document.AddEmbeddedFile("estimate.txt", "bid"u8);

        entry.SetCollectionValue("from", "Roofer", "Bid: ");
        entry.SetCollectionValue("received", Received);
        entry.SetCollectionValue("amount", 12400.5);

        Assert.IsType<CosReference>(entry.File.Dictionary![new CosName("CI")]);
        PdfCollectionItem item = entry.File.CollectionItem!;
        Assert.Equal(["from", "received", "amount"], item.Keys);
        Assert.Equal(("Roofer", "Bid: "), (item.GetValue("from")!.Text, item.GetValue("from")!.Prefix));
        Assert.Equal(Received, item.GetValue("received")!.Date!.Value.Value);
        Assert.Equal(12400.5, item.GetValue("amount")!.Number);

        entry.SetCollectionValue("amount", 3, "No. ");
        entry.SetCollectionValue("from", "Adjuster");
        entry.SetCollectionValue("received", Received, "On ");
        Assert.IsType<CosInteger>(((CosDictionary)item.Dictionary[new CosName("amount")])[new CosName("D")]);
        Assert.Equal((3d, "No. "), (item.GetValue("amount")!.Number, item.GetValue("amount")!.Prefix));
        Assert.Equal(("Adjuster", null), (item.GetValue("from")!.Text, item.GetValue("from")!.Prefix));
        Assert.Equal("On ", item.GetValue("received")!.Prefix);

        Assert.True(entry.RemoveCollectionValue("amount"));
        Assert.False(entry.RemoveCollectionValue("amount"));
        Assert.Equal(["from", "received"], entry.File.CollectionItem!.Keys);
    }

    [Fact]
    public void A_value_whose_type_does_not_match_the_field_is_refused()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfEmbeddedFileEntry entry = document.AddEmbeddedFile("a.txt", "a"u8);
        Assert.Throws<InvalidOperationException>(() => entry.SetCollectionValue("from", "x"));
        PdfCollection collection = document.CreateCollection();
        collection.AddField("from", "From", PdfCollectionFieldType.Text);
        collection.AddField("amount", "Amount", PdfCollectionFieldType.Number);
        collection.AddField("size", "Size", PdfCollectionFieldType.Size);

        Assert.Throws<ArgumentException>(() => entry.SetCollectionValue("from", 1));
        Assert.Throws<ArgumentException>(() => entry.SetCollectionValue("amount", "one"));
        Assert.Throws<ArgumentException>(() => entry.SetCollectionValue("amount", Received));
        Assert.Throws<ArgumentException>(() => entry.SetCollectionValue("size", 1));
        Assert.Throws<ArgumentException>(() => entry.SetCollectionValue("missing", "x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => entry.SetCollectionValue("amount", double.NaN));
        Assert.Null(entry.File.CollectionItem);
    }

    [Fact]
    public void A_collection_without_folders_saves_as_pdf_1_7_and_folders_raise_it_to_2_0()
    {
        using PdfDocument flat = BuildFlat();
        using PdfDocument reopenedFlat = PdfDocument.Open(Save(flat));
        Assert.Equal(new PdfVersion(1, 7), reopenedFlat.Version);

        using PdfDocument foldered = BuildFlat();
        foldered.Collection!.CreateRootFolder("Root");
        using PdfDocument reopenedFoldered = PdfDocument.Open(Save(foldered));
        Assert.Equal(new PdfVersion(2, 0), reopenedFoldered.Version);

        static PdfDocument BuildFlat()
        {
            PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf")); // PDF 1.7
            Assert.Equal(new PdfVersion(1, 7), document.Version);
            PdfCollection collection = document.CreateCollection();
            collection.AddField("from", "From", PdfCollectionFieldType.Text);
            document.AddEmbeddedFile("a.txt", "a"u8).SetCollectionValue("from", "Me");
            return document;
        }
    }

    [Fact]
    public void A_written_portfolio_round_trips_and_reads_like_the_corpus_file()
    {
        using PdfDocument document = BuildClaimPortfolio();

        byte[] file = Save(document);

        using PdfDocument written = PdfDocument.Open(file);
        using PdfDocument corpus = PdfDocument.Open(Corpus.Path("collection-folders-nested.pdf"));
        Assert.Equal(Describe(corpus), Describe(written));
        Assert.Empty(written.Diagnostics);
        Assert.Empty(corpus.Diagnostics);
        (int exitCode, string output) = ExternalTool.Run("qpdf", file, "--check");
        Assert.True(exitCode == 0, output);
    }

    /// <summary>Builds, through the writing API, the portfolio <c>collection-folders-nested.pdf</c> holds.</summary>
    private static PdfDocument BuildClaimPortfolio()
    {
        PdfDocument document = PdfDocument.Create();
        document.Pages.Add(new PdfRectangle(0, 0, 612, 792));
        PdfCollection collection = document.CreateCollection(PdfCollectionView.Tile);
        collection.AddField("from", "From", PdfCollectionFieldType.Text);
        collection.AddField("received", "Received", PdfCollectionFieldType.Date);
        collection.AddField("amount", "Amount", PdfCollectionFieldType.Number, editable: true);
        collection.AddField("file", "File", PdfCollectionFieldType.FileName);
        collection.AddField("size", "Size", PdfCollectionFieldType.Size, visible: false);
        collection.SetSort(["received", "from"], ascending: false);
        PdfCollectionFolder root = collection.CreateRootFolder("Claim 1042");
        PdfCollectionFolder photos = root.AddFolder("Photos");
        PdfCollectionFolder estimates = root.AddFolder("Estimates", "Contractor bids");
        PdfCollectionFolder exterior = photos.AddFolder("Exterior");

        PdfEmbeddedFileEntry estimate = document.AddEmbeddedFile("estimate.txt", "Roof: 12,400 USD.\n"u8);
        estimate.SetCollectionValue("from", "Roofer", "Bid: ");
        estimate.SetCollectionValue("received", Received);
        estimate.SetCollectionValue("amount", 12400.5);
        estimates.Add(estimate);
        PdfEmbeddedFileEntry roof = document.AddEmbeddedFile("roof.txt", "Shingles missing.\n"u8);
        roof.SetCollectionValue("from", "Adjuster");
        roof.SetCollectionValue("received", new DateTimeOffset(2024, 3, 1, 9, 30, 0, TimeSpan.Zero));
        roof.SetCollectionValue("amount", 3);
        exterior.Add(roof);
        PdfEmbeddedFileEntry claim = document.AddEmbeddedFile("claim.txt", "Claim 1042 v1.\n"u8);
        claim.SetCollectionValue("from", "Policyholder");
        collection.SetInitialDocument("claim.txt");
        return document;
    }

    /// <summary>Everything the read model gives for a portfolio, as text.</summary>
    private static List<string> Describe(PdfDocument document)
    {
        PdfCollection collection = document.Collection!;
        var lines = new List<string>
        {
            $"version {document.Version}",
            $"view {collection.View}",
            $"initial {collection.InitialDocument}",
            $"sort {string.Join(",", collection.Sort!.Keys)} {string.Join(",", collection.Sort.Ascending)}",
        };
        lines.AddRange(collection.Schema.Select(field => $"field {field.Key} {field.Type} {field.Name} {field.Order} {field.IsVisible} {field.IsEditable}"));
        Walk(collection.RootFolder!, 0);
        foreach (PdfEmbeddedFileEntry entry in document.EmbeddedFiles)
        {
            PdfCollectionItem item = entry.File.CollectionItem!;
            string values = string.Join("; ", item.Keys.Select(key => item.GetValue(key)!).Select(value => $"{value.Prefix}|{value.Text ?? value.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
            lines.Add($"file {entry.Name} {entry.FolderId} {collection.GetFolder(entry)!.Name} {entry.File.EmbeddedFile!.Decode().Length} [{values}]");
        }

        return lines;

        void Walk(PdfCollectionFolder folder, int depth)
        {
            lines.Add($"folder {new string(' ', depth)}{folder.Id} {folder.Name} {folder.Description} {string.Join(",", folder.FreeIds)}");
            foreach (PdfCollectionFolder child in folder.Children)
            {
                Walk(child, depth + 1);
            }
        }
    }

    private static byte[] Save(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions());
        return output.ToArray();
    }
}
