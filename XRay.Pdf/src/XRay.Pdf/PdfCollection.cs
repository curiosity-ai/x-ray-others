using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <summary>A portable collection (portfolio): how a user interface presents the document's embedded files. A live view.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.3.5 (PDF 1.7), Tables 153-159, reached through the catalog's <c>Collection</c> entry (§7.7.2, Table 29). The
/// files are the entries of the EmbeddedFiles name tree (<see cref="PdfDocument.EmbeddedFiles"/>); each file's values for the schema
/// fields are in its collection item (<see cref="PdfFileSpecification.CollectionItem"/>).
/// </para>
/// <para>
/// Folders (PDF 2.0) are walked from <c>Folders</c> through <c>Child</c> and <c>Next</c> each time <see cref="RootFolder"/> is read;
/// a folder reached twice (a cycle) is skipped with <c>CollectionFolderCycle</c>, and of folders sharing an ID the first one found
/// keeps it (<c>CollectionFolderIdDuplicate</c>).
/// </para>
/// </remarks>
public sealed class PdfCollection
{
    private static readonly System.Buffers.SearchValues<char> ForbiddenFileNameCharacters = System.Buffers.SearchValues.Create("\0/\\:*\"<>|");

    private readonly PdfDocument _document;

    internal PdfCollection(PdfDocument document, CosDictionary dictionary, CosReference? reference)
    {
        _document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>Gets the collection dictionary.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 153.</remarks>
    public CosDictionary Dictionary { get; }

    /// <summary>Gets the indirect reference to the collection dictionary, or <see langword="null"/>.</summary>
    public CosReference? Reference { get; }

    /// <summary>Gets the initial presentation (<c>View</c>, default details).</summary>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Table 153. The navigator view (<c>C</c>, PDF 2.0) requires a <c>Navigator</c> entry; without one it
    /// reads as details with a <c>CollectionInvalid</c> diagnostic.
    /// </remarks>
    public PdfCollectionView View
    {
        get
        {
            switch (ViewReading.Name(_document, Dictionary, FileAndLayerNames.View)?.Value)
            {
                case "T":
                    return PdfCollectionView.Tile;
                case "H":
                    return PdfCollectionView.Hidden;
                case "C" when Navigator is not null:
                    return PdfCollectionView.Navigator;
                case "C":
                    ViewReading.Warn(_document, FileSpecificationDiagnostics.CollectionInvalid, "The collection's View is C (navigator) but it has no Navigator; details view is used.", Reference);
                    return PdfCollectionView.Details;
                default:
                    return PdfCollectionView.Details;
            }
        }
    }

    /// <summary>Gets the EmbeddedFiles key of the document shown first (<c>D</c>), or <see langword="null"/> for the collection itself.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 153. A key that matches no file means the first file.</remarks>
    public string? InitialDocument => ViewReading.Text(_document, Dictionary, FileAndLayerNames.D);

    /// <summary>Gets the navigator dictionary (<c>Navigator</c>, PDF 2.0), as is, or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 153. Navigators are parse-and-preserve.</remarks>
    public CosDictionary? Navigator => ViewReading.Get(_document, Dictionary, FileAndLayerNames.Navigator) as CosDictionary;

    /// <summary>Gets the schema fields (<c>Schema</c>), in the order they are stored; see <see cref="PdfCollectionField.Order"/> for the column order.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Tables 154 and 155. Entries that are not dictionaries are skipped.</remarks>
    public IReadOnlyList<PdfCollectionField> Schema => ViewReading.Get(_document, Dictionary, FileAndLayerNames.Schema) is CosDictionary schema
        ? [.. schema.Where(entry => !entry.Key.Equals(KnownNames.Type) && _document.Resolve(entry.Value) is CosDictionary)
            .Select(entry => new PdfCollectionField(_document, entry.Key, (CosDictionary)_document.Resolve(entry.Value)))]
        : [];

    /// <summary>Gets the sort order (<c>Sort</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 156.</remarks>
    public PdfCollectionSort? Sort => ViewReading.Get(_document, Dictionary, FileAndLayerNames.Sort) is CosDictionary sort ? new PdfCollectionSort(_document, sort) : null;

    /// <summary>Gets the user-interface colours (<c>Colors</c>, PDF 2.0), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 157.</remarks>
    public PdfCollectionColors? Colors => ViewReading.Get(_document, Dictionary, FileAndLayerNames.Colors) is CosDictionary colors ? new PdfCollectionColors(_document, colors) : null;

    /// <summary>Gets the split of the user interface (<c>Split</c>, PDF 2.0), with the defaults the view implies.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 158.</remarks>
    public PdfCollectionSplit Split
    {
        get
        {
            PdfCollectionView view = View;
            PdfCollectionSplitDirection fallback = view switch
            {
                PdfCollectionView.Details => PdfCollectionSplitDirection.Horizontal,
                PdfCollectionView.Tile => PdfCollectionSplitDirection.Vertical,
                _ => PdfCollectionSplitDirection.None,
            };
            if (ViewReading.Get(_document, Dictionary, FileAndLayerNames.Split) is not CosDictionary split)
            {
                return new PdfCollectionSplit(fallback, null);
            }

            PdfCollectionSplitDirection direction = ViewReading.Name(_document, split, FileAndLayerNames.Direction)?.Value switch
            {
                "H" => PdfCollectionSplitDirection.Horizontal,
                "V" => PdfCollectionSplitDirection.Vertical,
                "N" => PdfCollectionSplitDirection.None,
                _ => fallback,
            };
            return new PdfCollectionSplit(direction, ViewReading.Number(_document, split, FileAndLayerNames.Position));
        }
    }

    /// <summary>Gets the root folder (<c>Folders</c>, PDF 2.0) with its subtree, or <see langword="null"/> when the collection has no folders.</summary>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159.</remarks>
    public PdfCollectionFolder? RootFolder => BuildFolders(out _);

    /// <summary>Returns the folder with ID <paramref name="id"/>, or <see langword="null"/>.</summary>
    /// <param name="id">The folder ID.</param>
    /// <returns>The first folder found with that ID.</returns>
    /// <remarks>ISO 32000-2 §12.3.5, Table 159.</remarks>
    public PdfCollectionFolder? FindFolder(int id)
    {
        BuildFolders(out Dictionary<int, PdfCollectionFolder> byId);
        return byId.GetValueOrDefault(id);
    }

    /// <summary>Returns the folder an embedded file belongs to: the folder its key's <c>&lt;id&gt;</c> prefix names, else the root folder.</summary>
    /// <param name="file">An entry of <see cref="PdfDocument.EmbeddedFiles"/>.</param>
    /// <returns>The folder; <see langword="null"/> when the collection has no folders.</returns>
    /// <remarks>ISO 32000-2 §12.3.5, "Folders": a key without a valid folder prefix, or naming no folder, places the file in the root.</remarks>
    public PdfCollectionFolder? GetFolder(PdfEmbeddedFileEntry file)
    {
        ArgumentNullException.ThrowIfNull(file);
        PdfCollectionFolder? root = BuildFolders(out Dictionary<int, PdfCollectionFolder> byId);
        return file.FolderId is { } id && byId.TryGetValue(id, out PdfCollectionFolder? folder) ? folder : root;
    }

    /// <summary>Adds a field (a column of the details view) to the schema, creating the schema when absent.</summary>
    /// <param name="key">The field's key, which collection items use for their values (<see cref="PdfEmbeddedFileEntry.SetCollectionValue(string, string)"/>).</param>
    /// <param name="name">The field's name for the user interface (<c>N</c>).</param>
    /// <param name="type">The kind of data the field shows (<c>Subtype</c>).</param>
    /// <param name="visible">Whether the field is shown initially (<c>V</c>).</param>
    /// <param name="editable">Whether the user interface should offer to edit the field (<c>E</c>).</param>
    /// <returns>A live view of the new field.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty, is <c>Type</c>, or names a field the schema already has.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is <see cref="PdfCollectionFieldType.Unknown"/> or not a defined value.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Tables 154 and 155: <c>&lt;&lt; /Type /CollectionField /Subtype … /N … /O … /V … /E … &gt;&gt;</c> under
    /// <paramref name="key"/> in <c>Schema</c> (<c>Type</c> <c>CollectionSchema</c>). <c>O</c> is one more than the highest order the
    /// schema has, so fields show in the order they are added. Subtypes: <c>S</c>, <c>N</c> and <c>D</c> for values the collection
    /// items hold; <c>F</c>, <c>Desc</c>, <c>ModDate</c>, <c>CreationDate</c>, <c>Size</c> and <c>CompressedSize</c> (PDF 2.0, which
    /// a later save raises the document to) for values read from the file specification. A mutation: no read may run concurrently
    /// with it.
    /// </remarks>
    public PdfCollectionField AddField(string key, string name, PdfCollectionFieldType type, bool visible = true, bool editable = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(name);
        CosName subtype = FieldSubtype(type);
        var fieldKey = new CosName(key);
        if (fieldKey.Equals(KnownNames.Type))
        {
            throw new ArgumentException("Type is the schema's own entry, not a field key (ISO 32000-2 §12.3.5, Table 154).", nameof(key));
        }

        CosDictionary schema = SchemaForWriting();
        if (schema.ContainsKey(fieldKey))
        {
            throw new ArgumentException($"The collection schema already has a field '{key}'.", nameof(key));
        }

        long order = 0;
        foreach (PdfCollectionField existing in Schema)
        {
            if (existing.Order is { } value && value >= order)
            {
                order = Math.Min((long)value + 1, int.MaxValue);
            }
        }

        var field = new CosDictionary
        {
            [KnownNames.Type] = FileAndLayerNames.CollectionField,
            [FileAndLayerNames.Subtype] = subtype,
            [FileAndLayerNames.N] = new CosString(TextStringEncoder.Encode(name)),
            [FileAndLayerNames.O] = new CosInteger(order),
            [FileAndLayerNames.V] = Bool(visible),
            [FileAndLayerNames.E] = Bool(editable),
        };
        schema[fieldKey] = field;
        _document.RequireFeature(VersionedFeatures.Collection);
        if (type == PdfCollectionFieldType.CompressedSize)
        {
            _document.RequireFeature(VersionedFeatures.CollectionCompressedSizeField);
        }

        return new PdfCollectionField(_document, fieldKey, field);
    }

    /// <summary>Removes the schema field <paramref name="key"/>, and the key from the sort order.</summary>
    /// <param name="key">The field's key.</param>
    /// <returns><see langword="true"/> when the schema had the field.</returns>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Tables 154 and 156: a sort key shall name a schema field, so the key leaves <c>S</c> (with its <c>A</c>
    /// flag) too, and a sort left without keys is removed. Values the collection items hold for the key stay. A mutation: no read
    /// may run concurrently with it.
    /// </remarks>
    public bool RemoveField(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length == 0 || ViewReading.Get(_document, Dictionary, FileAndLayerNames.Schema) is not CosDictionary schema || !schema.Remove(new CosName(key)))
        {
            return false;
        }

        if (Sort is { } sort && sort.Keys.Contains(key))
        {
            var keys = new List<string>(sort.Keys);
            var ascending = new List<bool>(sort.Ascending);
            for (int index = keys.Count - 1; index >= 0; index--)
            {
                if (keys[index] == key)
                {
                    keys.RemoveAt(index);
                    ascending.RemoveAt(index);
                }
            }

            if (keys.Count == 0)
            {
                Dictionary.Remove(FileAndLayerNames.Sort);
            }
            else
            {
                WriteSort(keys, ascending);
            }
        }

        return true;
    }

    /// <summary>Sets the order the files are listed in: by <paramref name="keys"/>, the first key primary and later ones breaking ties.</summary>
    /// <param name="keys">Keys of schema fields, at least one.</param>
    /// <param name="ascending">Whether every key sorts ascending (<see langword="true"/>) or descending.</param>
    /// <exception cref="ArgumentException"><paramref name="keys"/> is empty or names a field the schema does not have.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Table 156: <c>&lt;&lt; /Type /CollectionSort /S … /A … &gt;&gt;</c>, with <c>S</c> a name and <c>A</c> a
    /// boolean for one key, and arrays of the same length for several, replacing any sort the collection has. A mutation: no read may
    /// run concurrently with it.
    /// </remarks>
    public void SetSort(IReadOnlyList<string> keys, bool ascending = true)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            throw new ArgumentException("A collection sort names at least one field (ISO 32000-2 §12.3.5, Table 156).", nameof(keys));
        }

        HashSet<string> fields = [.. Schema.Select(field => field.Key)];
        foreach (string key in keys)
        {
            if (key is null || !fields.Contains(key))
            {
                throw new ArgumentException($"The collection schema has no field '{key}' to sort by (ISO 32000-2 §12.3.5, Table 156).", nameof(keys));
            }
        }

        WriteSort(keys, [.. Enumerable.Repeat(ascending, keys.Count)]);
    }

    /// <summary>Sets the initial presentation (<c>View</c>).</summary>
    /// <param name="view">Details, tile or hidden; <see cref="PdfCollectionView.Navigator"/> is refused.</param>
    /// <exception cref="ArgumentException"><paramref name="view"/> is <see cref="PdfCollectionView.Navigator"/>, which needs a navigator (§12.3.6, parse-and-preserve).</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="view"/> is not a defined value.</exception>
    /// <remarks>ISO 32000-2 §12.3.5, Table 153: <c>D</c>, <c>T</c> or <c>H</c>. A mutation: no read may run concurrently with it.</remarks>
    public void SetView(PdfCollectionView view) => Dictionary[FileAndLayerNames.View] = ViewName(view);

    /// <summary>Sets the document shown first (<c>D</c>): an embedded file, or the collection's own document.</summary>
    /// <param name="embeddedFileName">
    /// The file's EmbeddedFiles key, as text (<see cref="PdfEmbeddedFileEntry.Name"/>); <see langword="null"/> removes <c>D</c>, so the
    /// document holding the collection is shown first.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="embeddedFileName"/> is empty.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5, Table 153: <c>D</c> holds the key's bytes as stored, or the name as a text string when no entry has that
    /// key yet. A key that matches no file makes viewers show the first file. Moving the file into a folder
    /// (<see cref="PdfCollectionFolder.Add"/>) updates <c>D</c> with the key. A mutation: no read may run concurrently with it.
    /// </remarks>
    public void SetInitialDocument(string? embeddedFileName)
    {
        if (embeddedFileName is null)
        {
            Dictionary.Remove(FileAndLayerNames.D);
            return;
        }

        ArgumentException.ThrowIfNullOrEmpty(embeddedFileName);
        CosString? key = _document.Names?.EmbeddedFiles?.Select(entry => entry.Key).FirstOrDefault(key => key.DecodeText() == embeddedFileName);
        Dictionary[FileAndLayerNames.D] = key ?? new CosString(TextStringEncoder.Encode(embeddedFileName));
    }

    /// <summary>Creates the collection's root folder (<c>Folders</c>, PDF 2.0), the common ancestor of every folder and file.</summary>
    /// <param name="name">The root folder's name, a file name (§12.3.5.2).</param>
    /// <returns>The root folder; add subfolders with <see cref="PdfCollectionFolder.AddFolder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid file name: empty, longer than 255 characters, holding NUL or one of <c>/ \ : * " &lt; &gt; |</c>, or ending in a full stop.</exception>
    /// <exception cref="InvalidOperationException">The collection already has folders.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.3.5.2, Table 159: an indirect <c>&lt;&lt; /Type /Folder /ID 0 /Name … /Free [1 2147483647] &gt;&gt;</c>; new
    /// folders take their IDs from <c>Free</c>. Files whose keys have no folder prefix belong to the root folder. Folders are PDF 2.0,
    /// which a later save raises the document to (or refuses in strict mode), and many viewers other than Acrobat show a collection's
    /// files as a flat list. A mutation: no read may run concurrently with it.
    /// </remarks>
    public PdfCollectionFolder CreateRootFolder(string name)
    {
        ValidateFileName(name, nameof(name));
        if (ViewReading.Get(_document, Dictionary, FileAndLayerNames.Folders) is CosDictionary)
        {
            throw new InvalidOperationException("The collection already has a root folder (ISO 32000-2 §12.3.5, Table 153, Folders).");
        }

        var root = new CosDictionary
        {
            [KnownNames.Type] = FileAndLayerNames.Folder,
            [FileAndLayerNames.ID] = new CosInteger(0),
            [FileAndLayerNames.Name] = new CosString(TextStringEncoder.Encode(name)),
            [FileAndLayerNames.Free] = new CosArray([new CosInteger(1), new CosInteger(int.MaxValue)]),
        };
        CosReference reference = _document.AddObject(root);
        Dictionary[FileAndLayerNames.Folders] = reference;
        _document.RequireFeature(VersionedFeatures.Collection);
        _document.RequireFeature(VersionedFeatures.CollectionFolders);
        return new PdfCollectionFolder(_document, root, reference, null);
    }

    /// <summary>The <c>View</c> name of a view the library writes; the navigator view is refused.</summary>
    internal static CosName ViewName(PdfCollectionView view, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(view))] string? parameter = null) => view switch
    {
        PdfCollectionView.Details => FileAndLayerNames.D,
        PdfCollectionView.Tile => new CosName("T"),
        PdfCollectionView.Hidden => new CosName("H"),
        PdfCollectionView.Navigator => throw new ArgumentException("The navigator view needs a navigator, which X-Ray.Pdf does not write (ISO 32000-2 §12.3.6).", parameter),
        _ => throw new ArgumentOutOfRangeException(parameter, view, "Not a collection view."),
    };

    /// <summary>Checks a folder or file name against the file-name rules of §12.3.5.2.</summary>
    internal static void ValidateFileName(string name, string parameter)
    {
        ArgumentNullException.ThrowIfNull(name, parameter);
        if (name.Length is 0 or > 255 || name.AsSpan().ContainsAny(ForbiddenFileNameCharacters) || name[^1] == '.')
        {
            throw new ArgumentException(
                $"'{name}' is not a valid file name: 1 to 255 characters, none of NUL / \\ : * \" < > |, not ending in a full stop (ISO 32000-2 §12.3.5.2).",
                parameter);
        }
    }

    /// <summary>The IDs of the folders reachable from the root, and the root's ID (-1 without folders).</summary>
    internal HashSet<int> FolderIds(out int rootId)
    {
        PdfCollectionFolder? root = BuildFolders(out Dictionary<int, PdfCollectionFolder> byId);
        rootId = root?.Id ?? -1;
        return [.. byId.Keys];
    }

    /// <summary>
    /// Takes a new folder ID from the root folder's <c>Free</c> ranges, skipping IDs in use, and writes the ranges back without it;
    /// with no free ID left, one more than the highest in use.
    /// </summary>
    /// <exception cref="InvalidOperationException">Every ID up to 2147483647 is in use.</exception>
    /// <remarks>ISO 32000-2 §12.3.5.2, Table 159 (<c>Free</c>): "If an ID value is used from the Free entry array, the array shall be updated."</remarks>
    internal int AllocateFolderId(CosDictionary root, HashSet<int> used)
    {
        var ranges = new List<(long Low, long High)>();
        if (ViewReading.Get(_document, root, FileAndLayerNames.Free) is CosArray free)
        {
            for (int index = 0; index + 1 < free.Count; index += 2)
            {
                if (_document.Resolve(free[index]) is CosInteger { Value: >= 0 and <= int.MaxValue } low
                    && _document.Resolve(free[index + 1]) is CosInteger { Value: >= 0 and <= int.MaxValue } high
                    && low.Value <= high.Value)
                {
                    ranges.Add((low.Value, high.Value));
                }
            }
        }

        for (int index = 0; index < ranges.Count; index++)
        {
            (long low, long high) = ranges[index];
            for (long id = low; id <= high; id++)
            {
                if (used.Contains((int)id))
                {
                    continue;
                }

                ranges.RemoveAt(index);
                if (id < high)
                {
                    ranges.Insert(index, (id + 1, high));
                }

                if (id > low)
                {
                    ranges.Insert(index, (low, id - 1));
                }

                root[FileAndLayerNames.Free] = new CosArray([.. ranges.SelectMany(range => new CosObject[] { new CosInteger(range.Low), new CosInteger(range.High) })]);
                return (int)id;
            }
        }

        long next = used.Count == 0 ? 1 : (long)used.Max() + 1;
        return next <= int.MaxValue ? (int)next : throw new InvalidOperationException("Every collection folder ID is in use.");
    }

    private static CosName FieldSubtype(PdfCollectionFieldType type) => type switch
    {
        PdfCollectionFieldType.Text => FileAndLayerNames.S,
        PdfCollectionFieldType.Date => FileAndLayerNames.D,
        PdfCollectionFieldType.Number => FileAndLayerNames.N,
        PdfCollectionFieldType.FileName => FileAndLayerNames.F,
        PdfCollectionFieldType.Description => FileAndLayerNames.Desc,
        PdfCollectionFieldType.ModificationDate => FileAndLayerNames.ModDate,
        PdfCollectionFieldType.CreationDate => FileAndLayerNames.CreationDate,
        PdfCollectionFieldType.Size => FileAndLayerNames.Size,
        PdfCollectionFieldType.CompressedSize => new CosName("CompressedSize"),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "A collection field is written with one of the subtypes of ISO 32000-2 Table 155."),
    };

    private static CosBoolean Bool(bool value) => value ? CosBoolean.True : CosBoolean.False;

    private CosDictionary SchemaForWriting()
    {
        if (ViewReading.Get(_document, Dictionary, FileAndLayerNames.Schema) is CosDictionary schema)
        {
            return schema;
        }

        var created = new CosDictionary { [KnownNames.Type] = FileAndLayerNames.CollectionSchema };
        Dictionary[FileAndLayerNames.Schema] = created;
        return created;
    }

    private void WriteSort(IReadOnlyList<string> keys, List<bool> ascending)
    {
        var sort = new CosDictionary { [KnownNames.Type] = FileAndLayerNames.CollectionSort };
        if (keys.Count == 1)
        {
            sort[FileAndLayerNames.S] = new CosName(keys[0]);
            sort[FileAndLayerNames.A] = Bool(ascending[0]);
        }
        else
        {
            sort[FileAndLayerNames.S] = new CosArray([.. keys.Select(key => (CosObject)new CosName(key))]);
            sort[FileAndLayerNames.A] = new CosArray([.. ascending.Select(flag => (CosObject)Bool(flag))]);
        }

        Dictionary[FileAndLayerNames.Sort] = sort;
    }

    private PdfCollectionFolder? BuildFolders(out Dictionary<int, PdfCollectionFolder> byId)
    {
        byId = [];
        if (!Dictionary.TryGetValue(FileAndLayerNames.Folders, out CosObject? entry) || _document.Resolve(entry) is not CosDictionary rootDictionary)
        {
            return null;
        }

        var root = new PdfCollectionFolder(_document, rootDictionary, entry as CosReference, null);
        var visited = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance) { rootDictionary };
        var pending = new Stack<PdfCollectionFolder>();
        pending.Push(root);
        Register(root, byId);
        while (pending.TryPop(out PdfCollectionFolder? folder))
        {
            folder.Dictionary.TryGetValue(FileAndLayerNames.Child, out CosObject? link);
            var siblings = new List<PdfCollectionFolder>();
            while (link is not null && _document.Resolve(link) is CosDictionary child)
            {
                if (!visited.Add(child))
                {
                    ViewReading.Warn(_document, FileSpecificationDiagnostics.CollectionFolderCycle, "A collection folder's Child or Next leads back to a folder already reached; the link is ignored.", folder.Reference ?? Reference);
                    break;
                }

                var view = new PdfCollectionFolder(_document, child, link as CosReference, folder);
                folder.AddChild(view);
                Register(view, byId);
                siblings.Add(view);
                child.TryGetValue(FileAndLayerNames.Next, out link);
            }

            for (int index = siblings.Count - 1; index >= 0; index--)
            {
                pending.Push(siblings[index]);
            }
        }

        return root;

        void Register(PdfCollectionFolder folder, Dictionary<int, PdfCollectionFolder> index)
        {
            int id = folder.Id;
            if (id >= 0 && !index.TryAdd(id, folder))
            {
                ViewReading.Warn(_document, FileSpecificationDiagnostics.CollectionFolderIdDuplicate, $"Two collection folders have the ID {id}; the first one found keeps it.", folder.Reference ?? Reference);
            }
        }
    }
}
