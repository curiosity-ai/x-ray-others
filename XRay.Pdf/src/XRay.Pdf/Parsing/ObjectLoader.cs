using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using XRay.Pdf.Caching;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.IO;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;
using Microsoft.Extensions.Logging;

namespace XRay.Pdf.Parsing;

/// <summary>
/// Loads indirect objects on demand: cross-reference entry, then <c>N G obj</c> … <c>endobj</c> at its offset, then the hooks.
/// The single choke point every object of a document is read through.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.3.10 and §7.5.4. A reference to an object number with no entry, a free entry, or a different generation resolves
/// to <see cref="CosNull"/> without a diagnostic: the specification defines it so.
/// </para>
/// <para>
/// Order for every object (see <see cref="ObjectLoaderHooks"/>): cache lookup; locate; parse, with hook 1 resolving stream extents;
/// hook 2 decryption; hook 3 cache publication. When the header at an entry's offset does not match, <see cref="LoadMisplaced"/>
/// looks for the object near the offset and then in a scan of the whole file.
/// </para>
/// <para>
/// An object stored in an object stream (§7.5.7, a <see cref="XrefEntryKind.Compressed"/> entry) is parsed from its container's
/// decoded data, which is decoded once per container and shared (<see cref="ObjectStream"/>). The container is an ordinary object
/// loaded through this loader, hooks included, so it is decrypted as a whole; its members are never decrypted on their own and skip
/// hooks 1 and 2 (§7.6.2: strings in an object stream are not separately encrypted). Members publish to the cache like any object.
/// A member reference with a generation other than 0 resolves to null (§7.5.7: members have generation 0).
/// </para>
/// <para>ISO 32000-2 §7.5.3.</para>
/// </remarks>
internal sealed class ObjectLoader
{
    /// <summary>How many loads may nest (an indirect <c>Length</c> loads while its stream loads) before the inner one reads null.</summary>
    public const int MaxDepth = 32;

    /// <summary>The first window a windowed source is asked for per object: most objects are smaller.</summary>
    private const int InitialObjectWindow = 4096;

    /// <summary>The largest window an object is parsed in; an object that does not end within 1 GiB is read as repaired.</summary>
    private const int MaxObjectWindow = 1 << 30;

    /// <summary>How far before and after a wrong offset the object's header is looked for before the whole file is scanned.</summary>
    private const int NearSearchDistance = 1024;

    private readonly DiagnosticSink _diagnostics;
    private PdfSource _source;
    private readonly StreamDecoder _streams;
    private OnceCache<int, ObjectStream?>? _objectStreams;
    private ConcurrentDictionary<CosReference, ObjectSourceBytes>? _sourceBytes;
    private Dictionary<int, CosObject>? _added;
    private Dictionary<int, int>? _removed;
    private HashSet<int>? _removedAdded; // numbers of added objects removed again: Restore may put them back
    private HashSet<int>? _referencedAbove;
    private int _nextNumber; // Negative once no number is left above: minus the lowest number LowestUnusedNumber may take next.
    private volatile bool _objectRunsToEndOfFile;

    /// <summary>Initializes a new instance of the <see cref="ObjectLoader"/> class.</summary>
    /// <param name="source">The file.</param>
    /// <param name="header">The header; entry offsets are relative to it.</param>
    /// <param name="crossReference">The cross-reference information.</param>
    /// <param name="diagnostics">Where to report deviations.</param>
    /// <param name="hooks">The hooks.</param>
    /// <param name="streams">The filter pipeline object streams are decoded with.</param>
    public ObjectLoader(
        PdfSource source,
        FileHeader header,
        CrossReference crossReference,
        DiagnosticSink diagnostics,
        ObjectLoaderHooks hooks,
        StreamDecoder streams)
    {
        _source = source;
        _streams = streams;
        Header = header;
        CrossReference = crossReference;
        _diagnostics = diagnostics;
        Hooks = hooks;
        Scan = new Lazy<FileScan>(() => FileScan.Run(source), LazyThreadSafetyMode.PublicationOnly);
        CosMutation.Adopt(crossReference.Trailer, Owner);
    }

    /// <summary>
    /// Gets the owner of every object the loader loads or adds, and of the trailer: changes to them advance the document's epoch
    /// (<see cref="CosMutation.EpochOf"/>), and only its, so other documents' caches stay current.
    /// </summary>
    public CosOwner Owner { get; } = new();

    /// <summary>Gets the file header.</summary>
    public FileHeader Header { get; }

    /// <summary>
    /// Gets the cross-reference information the loader locates objects with; an incremental save adds the section it wrote
    /// (<see cref="Rebase"/>).
    /// </summary>
    public CrossReference CrossReference { get; private set; }

    /// <summary>Gets the hooks.</summary>
    public ObjectLoaderHooks Hooks { get; }

    /// <summary>Gets the logger loads are traced through (<see cref="ObjectLog"/>), or <see langword="null"/>.</summary>
    public ILogger? Logger { get; init; }

    /// <summary>
    /// Gets the scan of the whole file that objects whose entries are wrong are searched in, run on first use. The open
    /// path shares one scan between cross-reference repair and the loader.
    /// </summary>
    public Lazy<FileScan> Scan { get; set; }

    /// <summary>
    /// Gets the objects added with <see cref="Add"/> since the document's file was read or last rebased, by object number; each has
    /// generation 0 and is in the cache.
    /// </summary>
    public IReadOnlyDictionary<int, CosObject> AddedObjects => (IReadOnlyDictionary<int, CosObject>?)_added ?? EmptyAdded;

    /// <summary>
    /// Gets the objects of the file removed with <see cref="Remove"/> since it was read or last rebased: object number to the
    /// generation the removed object had.
    /// </summary>
    public IReadOnlyDictionary<int, int> RemovedObjects => (IReadOnlyDictionary<int, int>?)_removed ?? EmptyRemoved;

    private static IReadOnlyDictionary<int, CosObject> EmptyAdded { get; } = new Dictionary<int, CosObject>();

    private static IReadOnlyDictionary<int, int> EmptyRemoved { get; } = new Dictionary<int, int>();

    /// <summary>
    /// Gets a number that changes every time an object is added (<see cref="Add"/>) or removed (<see cref="Remove"/>), and never by
    /// reading or loading: what a reference resolves to can change only then. A cache that recorded the <c>Version</c> of every
    /// container it read also records this, since a removal changes what a reference in an unchanged container resolves to, and an
    /// addition can give a dangling reference an object (§7.3.10). Every change also advances the document's epoch
    /// (<see cref="CosMutation.EpochOf"/>).
    /// </summary>
    public int ObjectsVersion { get; private set; }

    /// <summary>
    /// Gets whether an object read from the file so far did not end before the end of the file (an unterminated string, array or
    /// dictionary, no <c>endobj</c>): bytes appended to the file, an incremental update's among them, would be read as part of it.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.3.10, §7.5.6.</remarks>
    public bool ObjectRunsToEndOfFile => _objectRunsToEndOfFile;

    /// <summary>
    /// Gets whether anything changed since the document was read or last re-pointed (an incremental save): an object was added or
    /// removed, the trailer changed, or a loaded object is dirty. Objects nobody loaded have not changed and are not loaded.
    /// </summary>
    public bool HasChanges
    {
        get
        {
            if (AddedObjects.Count > 0 || RemovedObjects.Count > 0 || CrossReference.Trailer.IsDirty)
            {
                return true;
            }

            foreach ((int number, XrefEntry entry) in CrossReference.Entries)
            {
                if (entry.Kind != XrefEntryKind.Free
                    && TryGetLoaded(new CosReference(number, entry.Kind == XrefEntryKind.InUse ? entry.Generation : 0), out CosObject? value)
                    && value.IsDirty)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Gets the object number <see cref="Add"/> gives the next new object, without taking it: the lowest number above every number
    /// the file lists, its trailer's <c>Size</c> and every added object, that no reference in the document names. Every new indirect
    /// object of a document is numbered here: added objects and a save's new encryption dictionary (and, through
    /// <see cref="NextNumberFrom"/>, the streams a save adds).
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §7.3.10: a reference to an undefined object is a reference to the null object, so a new object must not take the
    /// number of a dangling reference (a damaged file's <c>Kids [3 0 R 4 0 R]</c> with no object 4 would gain a page on save). The
    /// numbers references name are found once, on first use, by reading every object the file lists; only those at or above the
    /// first unused number are kept, so a well-formed file keeps an empty set.
    /// </remarks>
    public int NextNumber => NextNumberFrom(0);

    /// <summary>
    /// Gets the lowest object number at or above both <paramref name="lowest"/> and every number <see cref="NextNumber"/> stays
    /// above, that no reference in the document names, without taking it. A save numbers the object streams and the
    /// cross-reference stream it adds here (§7.5.7, §7.5.8), above the objects it writes, so they never take a dangling
    /// reference's number either; the next added object's number is unchanged.
    /// </summary>
    /// <param name="lowest">The lowest number the caller may take.</param>
    /// <returns>The number, or <see cref="int.MaxValue"/> when no number is left.</returns>
    /// <remarks>ISO 32000-2 §7.3.10.</remarks>
    public int NextNumberFrom(int lowest)
    {
        // A negative _nextNumber means the numbers above ran out: added objects took them up to 2147483647, so the first unused
        // number of the file (below them) must not be handed out again (fuzz finding: two added objects under one number).
        int next = _nextNumber switch
        {
            > 0 => Math.Max(lowest, _nextNumber),
            < 0 => int.MaxValue,
            _ => Math.Max(lowest, FirstUnusedNumber()),
        };
        HashSet<int> referenced = Volatile.Read(ref _referencedAbove) ?? FindReferencedNumbers();
        while (next < int.MaxValue && referenced.Contains(next))
        {
            next++;
        }

        return next;
    }

    /// <summary>
    /// Makes <paramref name="value"/> a new indirect object under <see cref="NextNumber"/>, generation 0 (§7.3.10), resolvable at
    /// once; when no number is left above (a file that holds object 2147483647), under the lowest number no section lists, no object
    /// was added under and no reference names, recording <c>ObjectNumberOutOfRange</c>. A mutation: single-threaded,
    /// like every change to a document.
    /// </summary>
    /// <param name="value">The object.</param>
    /// <returns>The reference to the new object.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a reference, which an indirect object cannot be.</exception>
    /// <exception cref="DiagnosticException">In strict mode, when no number is left above; nothing is added.</exception>
    /// <exception cref="InvalidOperationException">Every object number is used.</exception>
    public CosReference Add(CosObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is CosReference)
        {
            throw new ArgumentException("An indirect object cannot be a reference.", nameof(value));
        }

        int number = NextNumber;
        if (number == int.MaxValue)
        {
            number = LowestUnusedNumber();
        }
        else
        {
            _nextNumber = number + 1;
        }

        var reference = new CosReference(number, 0);
        CosMutation.Adopt(value, Owner);
        (_added ??= [])[number] = value;
        Hooks.Cache.Publish(reference, value);
        ObjectsChanged();
        CosChangeLog.OnRevert(() => Remove(reference));
        return reference;
    }

    /// <summary>
    /// Removes the object <paramref name="reference"/> names: references to it resolve to null from now on (§7.3.10), and a save
    /// writes its number as a free entry (§7.5.4). A mutation: single-threaded, like every change to a document.
    /// </summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <returns><see langword="false"/> when the document holds no object under that number and generation.</returns>
    public bool Remove(CosReference reference)
    {
        int number = reference.ObjectNumber;
        if (_added is { } added && reference.Generation == 0 && added.Remove(number, out CosObject? addedValue))
        {
            (_removedAdded ??= []).Add(number);
            Hooks.Cache.Remove(reference);
            ObjectsChanged();
            CosChangeLog.OnRevert(() =>
            {
                _removedAdded.Remove(number);
                added[number] = addedValue;
                Hooks.Cache.Publish(reference, addedValue);
                ObjectsChanged();
            });
            return true;
        }

        if ((_removed is { } removed && removed.ContainsKey(number))
            || !CrossReference.TryGetEntry(number, out XrefEntry entry)
            || entry.Kind switch
            {
                XrefEntryKind.InUse => entry.Generation != reference.Generation,
                XrefEntryKind.Compressed => reference.Generation != 0,
                _ => true,
            })
        {
            return false;
        }

        bool loaded = TryGetLoaded(reference, out CosObject? value);
        (_removed ??= [])[number] = reference.Generation;
        Hooks.Cache.Remove(reference);
        ObjectsChanged();
        CosChangeLog.OnRevert(() =>
        {
            _removed!.Remove(number);
            if (loaded)
            {
                Hooks.Cache.Publish(reference, value!);
            }

            ObjectsChanged();
        });
        return true;
    }

    /// <summary>
    /// Puts back an object <see cref="Remove"/> took out, as <paramref name="value"/> under the same number and generation, so
    /// references to it resolve again (a page whose removal is undone, issue 654 upstream). Only until the next incremental update in place
    /// (<see cref="Rebase"/>), which writes the number as free.
    /// </summary>
    /// <param name="reference">The removed object's number and generation.</param>
    /// <param name="value">The object, as it was when removed.</param>
    /// <returns><see langword="false"/> when the object was not removed through this loader, or the number is in use again.</returns>
    public bool Restore(CosReference reference, CosObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int number = reference.ObjectNumber;
        if (_removed is { } removed && removed.TryGetValue(number, out int generation) && generation == reference.Generation)
        {
            removed.Remove(number);
            Hooks.Cache.Publish(reference, value);
            ObjectsChanged();
            CosChangeLog.OnRevert(() => Remove(reference));
            return true;
        }

        if (_removedAdded is { } removedAdded && reference.Generation == 0 && removedAdded.Remove(number))
        {
            (_added ??= [])[number] = value;
            Hooks.Cache.Publish(reference, value);
            ObjectsChanged();
            CosChangeLog.OnRevert(() => Remove(reference));
            return true;
        }

        return false;
    }

    /// <summary>Records that an object was added or removed: caches that resolved references through the loader are stale.</summary>
    private void ObjectsChanged()
    {
        ObjectsVersion++;
        CosMutation.Advance(Owner);
    }

    /// <summary>
    /// Takes every object loaded so far, and every object stream decoded, out of the caches, so each loads again when next asked
    /// for; <paramref name="keep"/> stays. Called once, when decryption is installed while the document opens: what loaded before
    /// it (the encryption dictionary and whatever its entries reach) was read undecrypted, which is right only for the encryption
    /// dictionary itself (§7.6.2; issue 398 upstream). Open is single-threaded.
    /// </summary>
    /// <param name="keep">The object that stays loaded as it was read (the encryption dictionary), or <see langword="null"/>.</param>
    /// <returns>The objects taken out, as they were read, or <see langword="null"/> when there were none.</returns>
    public Dictionary<CosReference, CosObject>? ForgetLoaded(CosReference? keep)
    {
        _objectStreams = null;
        if (Hooks.Cache.Count <= (keep is null ? 0 : 1))
        {
            return null;
        }

        Dictionary<CosReference, CosObject>? forgotten = null;
        foreach ((CosReference reference, CosObject value) in Hooks.Cache.Loaded().ToList())
        {
            if (!reference.Equals(keep))
            {
                (forgotten ??= [])[reference] = value;
                Hooks.Cache.Remove(reference);
                _sourceBytes?.TryRemove(reference, out _);
            }
        }

        return forgotten;
    }

    /// <summary>Finds an object that has been loaded (or added) without loading it.</summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <param name="value">The object, when loaded.</param>
    /// <returns><see langword="true"/> when the object is loaded.</returns>
    public bool TryGetLoaded(CosReference reference, [NotNullWhen(true)] out CosObject? value) => Hooks.Cache.TryGet(reference, out value);

    /// <summary>
    /// Re-points the loader at a file an incremental update was appended to (§7.5.6): objects are located through the update's
    /// cross-reference section first, the written objects' bytes are where the update put them, and they are no longer dirty. Added
    /// and removed objects are now ordinary entries of the cross-reference information. Loaded objects stay loaded, as the same
    /// instances.
    /// </summary>
    /// <param name="source">The updated file.</param>
    /// <param name="section">The update's cross-reference section.</param>
    /// <param name="replacesAll">
    /// Whether the section lists every object, so the older sections are no longer read (an update to a file whose cross-reference
    /// information was rebuilt has no previous section to point at).
    /// </param>
    /// <param name="written">The objects the update wrote and where their bytes are in <paramref name="source"/>.</param>
    public void Rebase(PdfSource source, XrefSection section, bool replacesAll, IReadOnlyList<WrittenObject> written)
    {
        _source = source;
        Scan = new Lazy<FileScan>(() => FileScan.Run(source), LazyThreadSafetyMode.PublicationOnly);
        CrossReference = new CrossReference(replacesAll ? [section] : [section, .. CrossReference.Sections]);
        CosMutation.Adopt(CrossReference.Trailer, Owner);
        foreach (WrittenObject item in written)
        {
            SourceBytes[item.Reference] = ObjectSourceBytes.InFile(item.Offset, item.Length);
            item.Value.MarkClean();
        }

        if (_removed is { } removed)
        {
            foreach ((int number, int generation) in removed)
            {
                SourceBytes.TryRemove(new CosReference(number, generation), out _);
            }
        }

        _added = null;
        _removed = null;
        _removedAdded = null;
        _nextNumber = 0;
    }

    /// <summary>
    /// The lowest object number above every number the file uses: its entries and the trailer's <c>Size</c> (§7.5.5, Table 15),
    /// unless <c>Size</c> is out of range.
    /// </summary>
    private int FirstUnusedNumber()
    {
        long next = 1;
        foreach (int number in CrossReference.Entries.Keys)
        {
            next = Math.Max(next, (long)number + 1);
        }

        if (CrossReference.Trailer.TryGetValue(KnownNames.Size, out CosObject? size) && size is CosInteger { Value: > 0 and < int.MaxValue } count)
        {
            next = Math.Max(next, count.Value);
        }

        return (int)Math.Min(next, int.MaxValue);
    }

    /// <summary>
    /// Reads the trailer and every object the file lists (and every added one) once, and keeps the object numbers their references
    /// name at or above <see cref="FirstUnusedNumber"/>: the dangling references a new object must not come to reach. Lower numbers
    /// are listed, so never handed out. The set outlives <see cref="Rebase"/>, which only raises the first unused number.
    /// </summary>
    private HashSet<int> FindReferencedNumbers()
    {
        HashSet<int> numbers = CollectReferencedNumbers(FirstUnusedNumber());
        return Interlocked.CompareExchange(ref _referencedAbove, numbers, null) ?? numbers;
    }

    /// <summary>
    /// The object number <see cref="Add"/> gives a new object when <see cref="NextNumber"/> has none left above: the
    /// lowest number, from 1, that no section lists (in use, compressed or free, so a freed number keeps its generation), no object
    /// was added under and no reference anywhere in the document names, so a dangling reference never comes to reach the object
    /// (§7.3.10). Records <c>ObjectNumberOutOfRange</c> first, a Warning that strict mode throws before anything changes. The numbers
    /// references name are found once, the first time, and replace the set <see cref="NextNumberFrom"/> reads (a superset of it);
    /// the search goes on from <c>-_nextNumber</c>, so no field is added for this rare case. A full save renumbers the file anyway
    /// (ISO 32000-2 Annex C, Table C.1), and an incremental update of such a file is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">Every object number is used.</exception>
    private int LowestUnusedNumber()
    {
        _diagnostics.Report(
            SavingDiagnostics.ObjectNumberOutOfRange,
            DiagnosticSeverity.Warning,
            "The file holds object number 2147483647, so no number is left above it for a new object (ISO 32000-2 §7.3.10; Annex C, Table C.1); new objects take the lowest numbers the file neither lists nor refers to, and a save renumbers the file.");
        int number = 1;
        if (_nextNumber < 0)
        {
            number = -_nextNumber;
        }
        else
        {
            Volatile.Write(ref _referencedAbove, CollectReferencedNumbers(1));
        }

        HashSet<int> referenced = _referencedAbove!;
        while (number < int.MaxValue
            && (CrossReference.TryGetEntry(number, out _) || (_added is { } added && added.ContainsKey(number)) || referenced.Contains(number)))
        {
            number++;
        }

        if (number == int.MaxValue)
        {
            throw new InvalidOperationException("The document has no object number left for a new object.");
        }

        _nextNumber = -(number + 1);
        return number;
    }

    /// <summary>
    /// Reads the trailer and every object the file lists (and every added one) and returns the object numbers their references name
    /// at or above <paramref name="floor"/>.
    /// </summary>
    private HashSet<int> CollectReferencedNumbers(int floor)
    {
        var numbers = new HashSet<int>();
        var pending = new Stack<CosObject>();
        pending.Push(CrossReference.Trailer);
        foreach ((int number, XrefEntry entry) in CrossReference.Entries)
        {
            if (entry.Kind != XrefEntryKind.Free && (_removed is null || !_removed.ContainsKey(number)))
            {
                pending.Push(Load(new CosReference(number, entry.Kind == XrefEntryKind.InUse ? entry.Generation : 0)));
            }
        }

        foreach (CosObject value in AddedObjects.Values)
        {
            pending.Push(value);
        }

        while (pending.TryPop(out CosObject? item))
        {
            switch (item)
            {
                case CosReference reference when reference.ObjectNumber >= floor:
                    numbers.Add(reference.ObjectNumber);
                    break;
                case CosArray array:
                    foreach (CosObject element in array)
                    {
                        pending.Push(element);
                    }

                    break;
                case CosDictionary dictionary:
                    foreach (CosObject element in dictionary.Values)
                    {
                        pending.Push(element);
                    }

                    break;
                case CosStream stream:
                    pending.Push(stream.Dictionary);
                    break;
                default:
                    break;
            }
        }

        return numbers;
    }

    /// <summary>
    /// Finds the source bytes of an object this loader has loaded and read without repairs, so a writer can copy them instead of
    /// re-serializing the object.
    /// </summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <param name="bytes">Where the object's bytes are.</param>
    /// <returns><see langword="true"/> when the object was loaded, read without any repair, and its bytes are known.</returns>
    public bool TryGetSourceBytes(CosReference reference, out ObjectSourceBytes bytes)
    {
        if (Volatile.Read(ref _sourceBytes) is { } sourceBytes)
        {
            return sourceBytes.TryGetValue(reference, out bytes);
        }

        bytes = default;
        return false;
    }

    /// <summary>Returns <paramref name="value"/>, or the object it refers to when it is an indirect reference.</summary>
    /// <param name="value">A direct object, a reference, or <see langword="null"/> for an absent entry.</param>
    /// <returns>The direct object; <see cref="CosNull"/> for an absent entry or a reference to nothing.</returns>
    public CosObject Resolve(CosObject? value) => value switch
    {
        null => CosNull.Instance,
        CosReference reference => Load(reference),
        _ => value,
    };

    /// <summary>Loads the object <paramref name="reference"/> names.</summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <returns>The object, or <see cref="CosNull"/>.</returns>
    public CosObject Load(CosReference reference) => Load(reference, depth: 0);

    /// <summary>Loads the object <paramref name="reference"/> names, <paramref name="depth"/> loads deep.</summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <param name="depth">How many loads are in progress beneath this one.</param>
    /// <returns>The object, or <see cref="CosNull"/>.</returns>
    public CosObject Load(CosReference reference, int depth)
    {
        if (Hooks.Cache.TryGet(reference, out CosObject? cached))
        {
            return cached;
        }

        if ((_removed is { } removed && removed.ContainsKey(reference.ObjectNumber))
            || !CrossReference.TryGetEntry(reference.ObjectNumber, out XrefEntry entry)
            || entry.Kind switch
            {
                XrefEntryKind.InUse => entry.Generation != reference.Generation,
                XrefEntryKind.Compressed => reference.Generation != 0,
                _ => true,
            })
        {
            return CosNull.Instance;
        }

        if (depth > MaxDepth)
        {
            _diagnostics.Report(
                FileStructureDiagnostics.ReferenceChainTooDeep,
                DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"Loading the object needs more than {MaxDepth} nested loads; read as null."),
                objectReference: reference);
            return CosNull.Instance;
        }

        // Hook 3 runs the load at most once per object, however many threads ask.
        return Hooks.Cache.GetOrLoad(
            reference,
            (Loader: this, Entry: entry, Depth: depth),
            static (reference, state) => state.Loader.Adopted(state.Loader.LoadUncached(reference, state.Entry, state.Depth)),
            static (reference, state) => state.Loader.ReportCycle(reference, state.Entry));
    }

    /// <summary>Makes a loaded object, before it is published, belong to the document (<see cref="Owner"/>).</summary>
    private Created<CosObject> Adopted(Created<CosObject> loaded)
    {
        CosMutation.Adopt(loaded.Value, Owner);
        return loaded;
    }

    /// <summary>Locates and parses an object nobody has loaded yet, then runs hook 2.</summary>
    private Created<CosObject> LoadUncached(CosReference reference, XrefEntry entry, int depth)
    {
        if (entry.Kind == XrefEntryKind.Compressed)
        {
            return LoadCompressed(reference, entry, depth);
        }

        var context = new ObjectLoadContext(reference, Header.Offset + entry.Offset, ObjectOrigin.FileBody, depth);

        // Offset 0 is the header, never an object (an object right after it would otherwise parse from there, past the comment).
        CosObject loaded = entry.Offset == 0 ? LoadMisplaced(context) : ParseIndirectObject(context);
        if (Logger is { } logger)
        {
            ObjectLog.ObjectParsed(logger, reference.ObjectNumber, reference.Generation, context.Offset, objectStream: null);
        }

        return new(Hooks.Decryptor.Decrypt(loaded, context));
    }

    /// <summary>Reads as null an object whose loading needs the object itself, which the cache detected; the null is not cached.</summary>
    private CosNull ReportCycle(CosReference reference, XrefEntry entry)
    {
        if (entry.Kind == XrefEntryKind.Compressed)
        {
            _diagnostics.Report(
                FileStructureDiagnostics.ObjectStreamCycle,
                DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"Object stream {entry.Offset} needs this object, which it holds, to be decoded; read as null."),
                objectReference: reference);
        }
        else
        {
            _diagnostics.Report(
                FileStructureDiagnostics.ObjectReferenceCycle,
                DiagnosticSeverity.Error,
                "Loading the object needs the object itself (a stream's Length refers back to it); read as null where it is needed.",
                objectReference: reference);
        }

        return CosNull.Instance;
    }

    /// <summary>Loads an object stored in an object stream (§7.5.7): container, then the member at the entry's index.</summary>
    private Created<CosObject> LoadCompressed(CosReference reference, XrefEntry entry, int depth)
    {
        int containerNumber = (int)entry.Offset;
        ObjectStream? container = ObjectStreams.GetOrCreate(
            containerNumber,
            (Loader: this, Member: reference, Depth: depth),
            static (number, state) => new Created<ObjectStream?>(state.Loader.ReadObjectStream(number, state.Member, state.Depth)),
            static (_, _) => null);
        if (container is null)
        {
            // The container is being decoded further up this thread's stack (its N, First, Filter or Length is one of its own
            // members) or by a thread waiting for this one. The null depends on how the member was reached: not cached.
            ReportCycle(reference, entry);
            return new(CosNull.Instance, Keep: false);
        }

        CosObject loaded = container.Parse(reference, entry.Generation, _diagnostics, out ReadOnlyMemory<byte>? memberBytes);
        if (memberBytes is { } bytes)
        {
            SourceBytes[reference] = ObjectSourceBytes.InObjectStream(bytes);
        }

        if (Logger is { } logger)
        {
            ObjectLog.ObjectParsed(logger, reference.ObjectNumber, reference.Generation, offset: null, containerNumber);
        }

        return new(loaded);
    }

    /// <summary>Loads and decodes object stream <paramref name="number"/> and reads its header (§7.5.7, Table 16).</summary>
    private ObjectStream ReadObjectStream(int number, CosReference member, int depth)
    {
        var reference = new CosReference(number, 0);
        if (CrossReference.TryGetEntry(number, out XrefEntry entry) && entry.Kind == XrefEntryKind.Compressed)
        {
            _diagnostics.Report(
                FileStructureDiagnostics.ObjectStreamNested,
                DiagnosticSeverity.Error,
                "The object stream holding this object is itself listed as stored in an object stream, which a stream cannot be; read as null.",
                objectReference: member);
            return ObjectStream.Unreadable(reference);
        }

        if (Load(reference, depth + 1) is not CosStream stream)
        {
            _diagnostics.Report(
                FileStructureDiagnostics.ObjectStreamInvalid,
                DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"The cross-reference entry places the object in object {number}, which is not a stream; read as null."),
                objectReference: member);
            return ObjectStream.Unreadable(reference);
        }

        if (!stream.Dictionary.TryGetValue(KnownNames.Type, out CosObject? type) || !KnownNames.ObjStm.Equals(type))
        {
            _diagnostics.Report(
                FileStructureDiagnostics.ObjectStreamTypeInvalid,
                DiagnosticSeverity.Warning,
                "The object stream's Type entry shall be /ObjStm; the stream is read as one.",
                objectReference: reference);
        }

        CosObject count = Resolve(stream.Dictionary.TryGetValue(KnownNames.N, out CosObject? n) ? n : null, depth + 1);
        CosObject first = Resolve(stream.Dictionary.TryGetValue(KnownNames.First, out CosObject? f) ? f : null, depth + 1);
        ObjectStream container = ObjectStream.Read(reference, _streams.Decode(stream), count, first, _diagnostics);
        if (Logger is { } logger)
        {
            ObjectLog.ObjectStreamDecoded(logger, number, container.ObjectNumbers.Count);
        }

        return container;
    }

    /// <summary>Gets the decoded object streams by object number, created on first use so a file without them pays nothing.</summary>
    private OnceCache<int, ObjectStream?> ObjectStreams
    {
        get
        {
            OnceCache<int, ObjectStream?>? objectStreams = Volatile.Read(ref _objectStreams);
            return objectStreams ?? Interlocked.CompareExchange(ref _objectStreams, new(), null) ?? _objectStreams;
        }
    }

    /// <summary>Gets the recorded source bytes by object, created on first use.</summary>
    private ConcurrentDictionary<CosReference, ObjectSourceBytes> SourceBytes
    {
        get
        {
            ConcurrentDictionary<CosReference, ObjectSourceBytes>? sourceBytes = Volatile.Read(ref _sourceBytes);
            return sourceBytes ?? Interlocked.CompareExchange(ref _sourceBytes, DeterministicTable.Create<CosReference, ObjectSourceBytes>(), null) ?? _sourceBytes;
        }
    }

    private CosObject Resolve(CosObject? value, int depth) => value is CosReference reference ? Load(reference, depth) : value ?? CosNull.Instance;

    /// <summary>
    /// Handles an entry whose offset does not hold the expected <c>N G obj</c> header: looks for the header near the stated offset,
    /// then anywhere in the file (the newest copy), and parses the object where it is found. An entry at offset 0 (the
    /// header) says nothing about where the object is: only the newest copy in the file is looked for.
    /// </summary>
    private CosObject LoadMisplaced(in ObjectLoadContext context)
    {
        CosReference reference = context.Reference;
        long nearStart = context.Offset - NearSearchDistance;
        bool atHeader = context.Offset == Header.Offset;
        bool found = (!atHeader && FileScan.Run(_source, nearStart, context.Offset + NearSearchDistance)
                .TryFindObject(reference.ObjectNumber, reference.Generation, context.Offset, out long offset))
            || Scan.Value.TryFindObject(reference.ObjectNumber, reference.Generation, near: null, out offset);
        if (!found || offset == context.Offset)
        {
            _diagnostics.Report(
                FileStructureDiagnostics.XrefEntryOffsetInvalid,
                DiagnosticSeverity.Error,
                "The cross-reference entry's offset does not point at the object's header, and the file holds no such header; read as null.",
                context.Offset,
                reference);
            return CosNull.Instance;
        }

        _diagnostics.Report(
            FileStructureDiagnostics.XrefEntryOffsetInvalid,
            DiagnosticSeverity.Warning,
            string.Create(CultureInfo.InvariantCulture, $"The cross-reference entry's offset does not point at the object's header; the object is read from offset {offset}, where its header is."),
            context.Offset,
            reference);
        return ParseIndirectObject(context with { Offset = offset });
    }

    /// <summary>
    /// Parses <c>N G obj</c> object <c>endobj</c> at the context's offset (§7.3.10). A source that reads in windows (a stream) is
    /// asked for a small window first and a larger one while the object does not end inside it.
    /// </summary>
    private CosObject ParseIndirectObject(in ObjectLoadContext context)
    {
        using PdfSource.WindowHold hold = _source.HoldWindows();
        long available = _source.Length - context.Offset;
        int minimum = Math.Max(Math.Min(InitialObjectWindow, _source.InitialWindow), _source.ExpectedObjectWindow(context.Offset));
        while (true)
        {
            ReadOnlyMemory<byte> window = _source.GetWindow(context.Offset, minimum);
            bool truncated = window.Length < available;
            if (ParseIndirectObject(context, window.Span, final: !truncated || window.Length >= MaxObjectWindow) is { } value)
            {
                return value;
            }

            minimum = (int)Math.Min(MaxObjectWindow, (long)window.Length * 2);
        }
    }

    /// <summary>
    /// Parses the object in <paramref name="window"/>; returns <see langword="null"/>, reporting nothing, when it does not end inside a
    /// window that is not <paramref name="final"/>.
    /// </summary>
    private CosObject? ParseIndirectObject(in ObjectLoadContext context, ReadOnlySpan<byte> window, bool final)
    {
        var lexer = new CosLexer(window);
        if (!StructureTokens.TryReadUnsigned(ref lexer, out long number)
            || !StructureTokens.TryReadUnsigned(ref lexer, out long generation)
            || !StructureTokens.TryReadKeyword(ref lexer, "obj"u8)
            || number != context.Reference.ObjectNumber
            || generation != context.Reference.Generation)
        {
            // A header cut off by the end of a window that is not final is read again in a larger one.
            return !final && lexer.Position >= window.Length ? null : LoadMisplaced(context);
        }

        lexer.SkipWhitespaceAndComments();
        int bodyStart = lexer.Position;

        // A window that may not hold the whole object is parsed with a resolver that loads nothing: a parse that is discarded must not
        // load, and report on, the objects its stream lengths name, which the parse of the whole object may never ask for (issue
        // #620, third 1.1.0-rc.1 run). When the object ends inside the window and a stream length is indirect, it is parsed again,
        // loading them.
        StreamLengthProbe? probe = final ? null : new StreamLengthProbe(this, context);
        (CosObject value, CosRepairLog repairs, int bodyEnd, CosToken end, bool ended) = ParseBody(context, window, bodyStart, probe);
        if (!final && (!ended || repairs.Count > 0 || end.End >= window.Length))
        {
            return null;
        }

        if (probe is { Deferred: true })
        {
            (value, repairs, bodyEnd, end, ended) = ParseBody(context, window, bodyStart, resolver: null);
            if (!ended || repairs.Count > 0 || end.End >= window.Length)
            {
                return null;
            }
        }

        foreach (CosRepair repair in repairs.All)
        {
            _diagnostics.Report(repair.Code, DiagnosticSeverity.Warning, repair.Message, context.Offset + repair.Offset, context.Reference);
        }

        if (!ended)
        {
            if (end.Kind == CosTokenKind.EndOfInput && context.Offset + window.Length >= _source.Length)
            {
                _objectRunsToEndOfFile = true;
            }

            _diagnostics.Report(
                FileStructureDiagnostics.MissingEndobj,
                DiagnosticSeverity.Warning,
                "The object is not followed by the endobj keyword; it ends here.",
                context.Offset + end.Start,
                context.Reference);
        }
        else if (repairs.Count == 0)
        {
            // Only bytes read without any repair may be copied by a writer; a repaired object is re-serialized.
            SourceBytes[context.Reference] = ObjectSourceBytes.InFile(context.Offset + bodyStart, bodyEnd - bodyStart);
        }

        return value;
    }

    /// <summary>
    /// Parses the object body at <paramref name="bodyStart"/> and the token after it, resolving stream lengths with
    /// <paramref name="resolver"/>, or with one that loads when it is <see langword="null"/>.
    /// </summary>
    private (CosObject Value, CosRepairLog Repairs, int BodyEnd, CosToken End, bool Ended) ParseBody(
        in ObjectLoadContext context, ReadOnlySpan<byte> window, int bodyStart, IStreamLengthResolver? resolver)
    {
        var repairs = new CosRepairLog(keepAll: true);
        var parser = new CosParser(window, repairs, bodyStart, resolver ?? new StreamLengthResolver(this, context), new StreamDataFactory(_source, context.Offset));
        CosObject value = parser.ParseObject();
        int bodyEnd = parser.Position;
        var lexer = new CosLexer(window, bodyEnd);
        CosToken end = lexer.Next();
        return (value, repairs, bodyEnd, end, StructureTokens.IsKeyword(window, end, "endobj"u8));
    }

    /// <summary>Keeps a parsed stream's data in the source: the parser's window starts at <paramref name="windowOffset"/>.</summary>
    private sealed class StreamDataFactory(PdfSource source, long windowOffset) : IStreamDataFactory
    {
        public CosStream CreateStream(CosDictionary dictionary, int start, int length) => source.CreateStream(dictionary, windowOffset + start, length);
    }
}
