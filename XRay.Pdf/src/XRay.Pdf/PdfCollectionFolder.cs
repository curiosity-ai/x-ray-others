using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <summary>A folder of a portable collection. Its entries are read live; its place in the tree is a snapshot of the walk that found it.</summary>
/// <remarks>
/// ISO 32000-2 §12.3.5 (PDF 2.0), Table 159, "Folders". The tree is reached from the collection's <c>Folders</c> root through
/// <c>Child</c> (first child) and <c>Next</c> (next sibling); <see cref="Parent"/> and <see cref="Children"/> reflect that walk,
/// not the <c>Parent</c> entries. A file belongs to a folder through the <c>&lt;id&gt;</c> prefix of its EmbeddedFiles key.
/// </remarks>
public sealed class PdfCollectionFolder
{
    private readonly PdfDocument _document;
    private readonly List<PdfCollectionFolder> _children = [];

    internal PdfCollectionFolder(PdfDocument document, CosDictionary dictionary, CosReference? reference, PdfCollectionFolder? parent)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
        Parent = parent;
    }

    /// <summary>Gets the folder dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the folder, or <see langword="null"/>.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the folder's ID (<c>ID</c>, a non-negative integer unique in the collection), or -1 when missing or invalid.</summary>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, when the ID is missing or invalid.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Table 159 (required). A missing, negative or non-integer ID reads as -1 and a real holding a whole number
    /// as that number, each with a <c>CollectionFolderInvalid</c> diagnostic.
    /// </remarks>
    public int Id
    {
        get
        {
            switch (ViewReading.Int32(_document, Dictionary, FileAndLayerNames.ID, Issue))
            {
                case >= 0 and var id:
                    return id;
                case { }:
                    Issue.Report("The collection folder's ID shall be a non-negative integer; it reads as -1.");
                    return -1;
                case null when ViewReading.Get(_document, Dictionary, FileAndLayerNames.ID) is null:
                    Issue.Report("The collection folder has no ID, which Table 159 requires; it reads as -1.");
                    return -1;
                default:
                    return -1;
            }
        }
    }

    /// <summary>Gets the folder's name (<c>Name</c>); empty when missing.</summary>
    /// <exception cref="Diagnostics.DiagnosticException">In strict mode, when the name is missing or not a text string.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Table 159 (required; file-name rules apply). A missing name reads as empty and a name or number as its
    /// text, each with a <c>CollectionFolderInvalid</c> diagnostic.
    /// </remarks>
    public string Name
    {
        get
        {
            if (ViewReading.Text(_document, Dictionary, FileAndLayerNames.Name, Issue) is { } name)
            {
                return name;
            }

            if (ViewReading.Get(_document, Dictionary, FileAndLayerNames.Name) is null)
            {
                Issue.Report("The collection folder has no Name, which Table 159 requires; it reads as empty.");
            }

            return string.Empty;
        }
    }

    /// <summary>Gets the folder's description (<c>Desc</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159.</remarks>
    public string? Description => ViewReading.Text(_document, Dictionary, FileAndLayerNames.Desc);

    /// <summary>Gets the folder this one was found under, or <see langword="null"/> for the root.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159 (<c>Parent</c>).</remarks>
    public PdfCollectionFolder? Parent { get; }

    /// <summary>Gets the subfolders, in <c>Child</c>/<c>Next</c> order.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159 (<c>Child</c>, <c>Next</c>).</remarks>
    public IReadOnlyList<PdfCollectionFolder> Children => _children;

    /// <summary>Gets the folder's collection item (<c>CI</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159, and §7.11.6.</remarks>
    public PdfCollectionItem? CollectionItem =>
        ViewReading.Get(_document, Dictionary, FileAndLayerNames.CI) is CosDictionary item ? new PdfCollectionItem(_document, item) : null;

    /// <summary>Gets the creation date (<c>CreationDate</c>), or <see langword="null"/> when absent or unreadable.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159, and §7.9.4.</remarks>
    public PdfDate? CreationDate => ViewReading.Date(_document, Dictionary, FileAndLayerNames.CreationDate, Reference);

    /// <summary>Gets the modification date (<c>ModDate</c>), or <see langword="null"/> when absent or unreadable.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159, and §7.9.4.</remarks>
    public PdfDate? ModificationDate => ViewReading.Date(_document, Dictionary, FileAndLayerNames.ModDate, Reference);

    /// <summary>Gets the folder's thumbnail image (<c>Thumb</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159, and §12.3.4.</remarks>
    public CosStream? Thumbnail => ViewReading.Get(_document, Dictionary, FileAndLayerNames.Thumb) as CosStream;

    /// <summary>Gets the folder's thumbnail image (<c>Thumb</c>) as an image, or <see langword="null"/> when it has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Table 159, and §12.3.4. The typed view of <see cref="Thumbnail"/>, read as
    /// <see cref="PdfPage.Thumbnail"/> is, with the same <c>ThumbnailInvalid</c> diagnostics.
    /// </remarks>
    public Images.PdfImage? ThumbnailImage => PdfPage.ReadThumbnail(_document, Dictionary, Reference);

    /// <summary>Gets the ranges of IDs free for new folders (<c>Free</c>, root folder only).</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159: an array of pairs of integers.</remarks>
    public IReadOnlyList<PdfCollectionIdRange> FreeIds
    {
        get
        {
            if (ViewReading.Get(_document, Dictionary, FileAndLayerNames.Free) is not CosArray array)
            {
                return [];
            }

            var ranges = new List<PdfCollectionIdRange>(array.Count / 2);
            for (int index = 0; index + 1 < array.Count; index += 2)
            {
                if (_document.Resolve(array[index]) is CosInteger { Value: >= 0 and <= int.MaxValue } low
                    && _document.Resolve(array[index + 1]) is CosInteger { Value: >= 0 and <= int.MaxValue } high)
                {
                    ranges.Add(new PdfCollectionIdRange((int)low.Value, (int)high.Value));
                }
            }

            return ranges;
        }
    }

    /// <summary>Adds a subfolder, with an ID taken from the root folder's free IDs.</summary>
    /// <param name="name">The folder's name, a file name unique among its siblings ignoring case (§12.3.5.2).</param>
    /// <param name="description">The folder's description (<c>Desc</c>), or <see langword="null"/>.</param>
    /// <returns>The new folder, also added to <see cref="Children"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="name"/> is not a valid file name (empty, longer than 255 characters, holding NUL or one of
    /// <c>/ \ : * " &lt; &gt; |</c>, or ending in a full stop), or a sibling has the same name ignoring case.
    /// </exception>
    /// <exception cref="InvalidOperationException">This folder is not part of the document's collection, or is a direct object.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5.2, Table 159: an indirect <c>&lt;&lt; /Type /Folder /ID … /Name … /Parent … &gt;&gt;</c>, linked from this
    /// folder's <c>Child</c> or a sibling's <c>Next</c> so siblings stay ordered by name, as the clause recommends without a collection
    /// sort. The ID is the lowest of the root's <c>Free</c> ranges not in use, and <c>Free</c> is updated; without free IDs it is one
    /// more than the highest in use. PDF 2.0. A mutation: no read may run concurrently with it.
    /// </remarks>
    public PdfCollectionFolder AddFolder(string name, string? description = null)
    {
        PdfCollection.ValidateFileName(name, nameof(name));
        PdfCollection collection = OwningCollection();
        if (Reference is not { } reference)
        {
            throw new InvalidOperationException("A child folder refers to its parent indirectly (ISO 32000-2 §12.3.5.2, Table 159), so the parent shall be an indirect object.");
        }

        var siblings = new List<(CosDictionary Dictionary, string Name)>();
        var visited = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        Dictionary.TryGetValue(FileAndLayerNames.Child, out CosObject? link);
        while (link is not null && _document.Resolve(link) is CosDictionary sibling && visited.Add(sibling))
        {
            string siblingName = ViewReading.Text(_document, sibling, FileAndLayerNames.Name) ?? string.Empty;
            if (string.Equals(siblingName, name, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"The folder already has a subfolder named '{siblingName}'; sibling names differ after case normalization (ISO 32000-2 §12.3.5.2, Table 159).", nameof(name));
            }

            siblings.Add((sibling, siblingName));
            sibling.TryGetValue(FileAndLayerNames.Next, out link);
        }

        CosDictionary root = (CosDictionary)ViewReading.Get(_document, collection.Dictionary, FileAndLayerNames.Folders)!;
        int id = collection.AllocateFolderId(root, collection.FolderIds(out _));
        var folder = new CosDictionary
        {
            [KnownNames.Type] = FileAndLayerNames.Folder,
            [FileAndLayerNames.ID] = new CosInteger(id),
            [FileAndLayerNames.Name] = new CosString(TextStringEncoder.Encode(name)),
            [KnownNames.Parent] = reference,
        };
        if (description is not null)
        {
            folder[FileAndLayerNames.Desc] = new CosString(TextStringEncoder.Encode(description));
        }

        CosReference folderReference = _document.AddObject(folder);
        int index = siblings.FindIndex(sibling => CompareNames(name, sibling.Name) < 0);
        if (index < 0)
        {
            index = siblings.Count;
        }

        CosDictionary previous = index == 0 ? Dictionary : siblings[index - 1].Dictionary;
        CosName previousKey = index == 0 ? FileAndLayerNames.Child : FileAndLayerNames.Next;
        if (index < siblings.Count && previous.TryGetValue(previousKey, out CosObject? following))
        {
            folder[FileAndLayerNames.Next] = following;
        }

        previous[previousKey] = folderReference;
        _document.RequireFeature(VersionedFeatures.CollectionFolders);
        var view = new PdfCollectionFolder(_document, folder, folderReference, this);
        if (_children.Count == siblings.Count)
        {
            _children.Insert(index, view);
        }

        return view;
    }

    /// <summary>Moves an embedded file into this folder by giving its EmbeddedFiles key this folder's <c>&lt;id&gt;</c> prefix.</summary>
    /// <param name="file">An entry of the document's EmbeddedFiles name tree; its <see cref="PdfEmbeddedFileEntry.Key"/> changes.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="file"/> is not an entry of this document's EmbeddedFiles tree, its file name (the key without a folder prefix)
    /// is not a valid file name, or another file in this folder has the same name ignoring case.
    /// </exception>
    /// <exception cref="InvalidOperationException">This folder is not part of the document's collection.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5.2: a file belongs to the folder whose ID its key's <c>&lt;id&gt;</c> prefix names, so the entry moves to the
    /// key <c>&lt;id&gt;name</c> (a text string), replacing any prefix it had; <see cref="PdfEmbeddedFileEntry.FolderId"/> then reads
    /// this folder's ID. A collection <c>D</c> that named the old key names the new one. A mutation: no read may run concurrently
    /// with it.
    /// </remarks>
    public void Add(PdfEmbeddedFileEntry file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!ReferenceEquals(file.File.Document, _document))
        {
            throw new ArgumentException("The embedded file belongs to another document.", nameof(file));
        }

        PdfCollection collection = OwningCollection();
        if (_document.Names?.EmbeddedFiles is not { } tree
            || !tree.TryGetValue(file.Key, out CosObject? value)
            || !ReferenceEquals(_document.Resolve(value), file.File.Value))
        {
            throw new ArgumentException("The file is not an entry of the document's EmbeddedFiles name tree.", nameof(file));
        }

        string fileName = file.FileName;
        PdfCollection.ValidateFileName(fileName, nameof(file));
        int id = Id;
        HashSet<int> ids = collection.FolderIds(out int rootId);
        foreach (PdfEmbeddedFileEntry other in _document.EmbeddedFiles)
        {
            int folder = other.FolderId is { } otherId && ids.Contains(otherId) ? otherId : rootId;
            if (folder == id && !other.Key.Equals(file.Key) && string.Equals(other.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"The folder already holds a file named '{other.FileName}'; file names in a folder differ after case normalization (ISO 32000-2 §12.3.5.2).", nameof(file));
            }
        }

        var key = new CosString(TextStringEncoder.Encode(string.Create(CultureInfo.InvariantCulture, $"<{id}>{fileName}")));
        if (key.Equals(file.Key))
        {
            return;
        }

        CosString previous = file.Key;
        tree.Remove(previous);
        tree.Set(key, value);
        if (ViewReading.Get(_document, collection.Dictionary, FileAndLayerNames.D) is CosString initial && initial.Equals(previous))
        {
            collection.Dictionary[FileAndLayerNames.D] = key;
        }

        file.Rekey(key);
        _document.RequireFeature(VersionedFeatures.CollectionFolders);
    }

    /// <inheritdoc/>
    public override string ToString() => Name;

    internal void AddChild(PdfCollectionFolder child) => _children.Add(child);

    private static int CompareNames(string left, string right)
    {
        int order = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        return order != 0 ? order : string.CompareOrdinal(left, right);
    }

    /// <summary>The document's collection, when this folder is one of its folders.</summary>
    private PdfCollection OwningCollection() =>
        _document.Collection is { } collection && collection.FindFolder(Id) is { } found && ReferenceEquals(found.Dictionary, Dictionary)
            ? collection
            : throw new InvalidOperationException("The folder is not part of the document's collection.");

    private EntryReport Issue => new(_document, FileSpecificationDiagnostics.CollectionFolderInvalid, Reference, "The collection folder");
}
