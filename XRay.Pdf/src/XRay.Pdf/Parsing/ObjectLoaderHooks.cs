using System.Diagnostics.CodeAnalysis;
using XRay.Pdf.Caching;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Parsing;

/// <summary>Where an object being loaded comes from.</summary>
internal enum ObjectOrigin : byte
{
    /// <summary>An indirect object in the file body, located by a cross-reference entry (§7.3.10).</summary>
    FileBody,

    /// <summary>
    /// An object inside an object stream (§7.5.7). Never decrypted on its own (§7.6.2): its container is decrypted as a whole, and the
    /// loader does not run hooks 1 and 2 for members.
    /// </summary>
    ObjectStream,
}

/// <summary>What the loader knows about the object it is loading, passed to every hook.</summary>
/// <param name="Reference">The object's number and generation.</param>
/// <param name="Offset">The absolute byte offset of the object's <c>N G obj</c> header; for an object-stream member, of the object stream.</param>
/// <param name="Origin">Whether the object is in the file body or in an object stream.</param>
/// <param name="Depth">How many loads are in progress beneath this one (an indirect <c>Length</c> loads while its stream loads).</param>
internal readonly record struct ObjectLoadContext(CosReference Reference, long Offset, ObjectOrigin Origin, int Depth);

/// <summary>
/// Hook 2 of the object loader: decrypts the strings and stream data of a freshly parsed object (§7.6). Runs after parsing and before
/// the object is published to the cache. Issue 42 upstream supplies the security-handler implementation; until a file's <c>Encrypt</c>
/// dictionary has been read the loader uses <see cref="NullObjectDecryptor"/>.
/// </summary>
/// <remarks>
/// Must not decrypt cross-reference streams (they never pass through the loader: <see cref="XrefStreamReader"/> reads them), objects
/// inside object streams (never passed to it: they are decrypted with their container, an ordinary <see cref="ObjectOrigin.FileBody"/>
/// stream), or the <c>Encrypt</c> dictionary itself (§7.6.2). Must not mark anything dirty.
/// </remarks>
internal interface IObjectDecryptor
{
    /// <summary>Returns <paramref name="value"/> with its strings and stream data decrypted.</summary>
    /// <param name="value">The object as parsed.</param>
    /// <param name="context">The object being loaded.</param>
    /// <returns>The decrypted object; may be <paramref name="value"/> itself.</returns>
    CosObject Decrypt(CosObject value, in ObjectLoadContext context);
}

/// <summary>
/// Hook 3 of the object loader: the cache loaded objects are published to, so each indirect object is parsed once and every
/// reference to it yields the same instance (a live view needs one instance to view). The loader runs the whole load (locate, parse,
/// hooks 1 and 2) inside <see cref="GetOrLoad"/>, so the cache decides how many times an object is parsed.
/// </summary>
/// <remarks>
/// ISO 32000-2 §7.5.4: objects are reached at random through the cross-reference table, on first use. The concurrency contract of a
/// document (CLAUDE.md): concurrent reads are safe while nobody mutates it, so an implementation must be safe for concurrent calls
/// and must parse each object once however many threads ask for it (<see cref="Caching.OnceCache{TKey, TValue}"/>).
/// </remarks>
internal interface IObjectCache
{
    /// <summary>Looks up a loaded object.</summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <param name="value">The object, when cached.</param>
    /// <returns><see langword="true"/> when cached.</returns>
    bool TryGet(CosReference reference, [NotNullWhen(true)] out CosObject? value);

    /// <summary>Returns the cached object, or loads it with <paramref name="load"/> once, however many threads ask at the same time.</summary>
    /// <typeparam name="TState">The loader's state for the factories.</typeparam>
    /// <param name="reference">The object's number and generation.</param>
    /// <param name="state">The factories' state.</param>
    /// <param name="load">Locates, parses and decrypts the object; its result is cached unless it says otherwise.</param>
    /// <param name="cycle">The value for a load that needs itself (on this thread, or through threads waiting on each other); not cached.</param>
    /// <returns>The cached instance, which every caller must use.</returns>
    CosObject GetOrLoad<TState>(
        CosReference reference,
        TState state,
        Func<CosReference, TState, Created<CosObject>> load,
        Func<CosReference, TState, CosObject> cycle);

    /// <summary>Publishes an object loaded outside <see cref="GetOrLoad"/>, or returns the one cached first.</summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <param name="value">The loaded object.</param>
    /// <returns>The cached instance, which every caller must use.</returns>
    CosObject Publish(CosReference reference, CosObject value);

    /// <summary>
    /// Forgets the object <paramref name="reference"/> names, which the document no longer holds (a removed object, ISO 32000-2
    /// §7.5.4). A mutation: called only while nothing reads the document.
    /// </summary>
    /// <param name="reference">The object's number and generation.</param>
    void Remove(CosReference reference);

    /// <summary>Gets how many objects the cache holds or is loading.</summary>
    int Count { get; }

    /// <summary>The objects loaded so far: a moment's view, for the single-threaded open.</summary>
    /// <returns>Each loaded object by reference.</returns>
    IEnumerable<KeyValuePair<CosReference, CosObject>> Loaded();
}

/// <summary>
/// Hook 1 of the object loader, the parser's <see cref="IStreamLengthResolver"/> for one object load: resolves a stream's
/// <c>Length</c> so the parser can find the end of the data (§7.3.8.2), a direct integer or an indirect reference loaded through the
/// loader. A <c>Length</c> that refers, directly or through other streams' lengths, to a stream whose length is being resolved on
/// this thread is unknown, so the parser recovers the extent from <c>endstream</c> with a diagnostic instead of looping.
/// </summary>
/// <param name="loader">The loader, to resolve a reference with.</param>
/// <param name="context">The stream object being loaded.</param>
/// <remarks>ISO 32000-2 §7.3.8.</remarks>
internal sealed class StreamLengthResolver(ObjectLoader loader, ObjectLoadContext context) : IStreamLengthResolver
{
    /// <summary>The streams whose <c>Length</c> this thread is resolving, across loaders.</summary>
    [ThreadStatic]
    private static List<(ObjectLoader Loader, CosReference Stream)>? _resolving;

    /// <inheritdoc/>
    public bool ChecksIndirectLength => true;

    /// <inheritdoc/>
    public long? ResolveLength(CosObject lengthEntry)
    {
        if (lengthEntry is not CosReference reference)
        {
            return lengthEntry is CosInteger { Value: >= 0 } direct ? direct.Value : null;
        }

        List<(ObjectLoader Loader, CosReference Stream)> resolving = _resolving ??= [];
        if (reference.Equals(context.Reference) || resolving.Contains((loader, reference)))
        {
            return null;
        }

        resolving.Add((loader, context.Reference));
        try
        {
            return loader.Load(reference, context.Depth + 1) is CosInteger { Value: >= 0 } length ? length.Value : null;
        }
        finally
        {
            resolving.RemoveAt(resolving.Count - 1);
        }
    }
}

/// <summary>
/// The <see cref="IStreamLengthResolver"/> that only looks: it resolves an indirect <c>Length</c> from the objects already loaded and
/// loads nothing, recording in <see cref="Deferred"/> that it met one. The loader parses with it in a window that may not hold the
/// whole object, whose parse it may discard: a load there would read, and report on, objects the parse of the whole object never asks
/// for (issue 620 upstream, third 1.1.0-rc.1 run). A class of its own, so the resolver every load makes carries no probe state (fourth
/// 1.1.0-rc.1 run).
/// </summary>
/// <param name="loader">The loader, to look up loaded objects in.</param>
/// <param name="context">The stream object being loaded.</param>
/// <remarks>ISO 32000-2 §7.3.8.</remarks>
internal sealed class StreamLengthProbe(ObjectLoader loader, ObjectLoadContext context) : IStreamLengthResolver
{
    /// <summary>Gets a value indicating whether the probe met an indirect <c>Length</c>, so the object must be parsed again to keep it.</summary>
    public bool Deferred { get; private set; }

    /// <inheritdoc/>
    public bool ChecksIndirectLength => false;

    /// <inheritdoc/>
    public long? ResolveLength(CosObject lengthEntry)
    {
        if (lengthEntry is not CosReference reference)
        {
            return lengthEntry is CosInteger { Value: >= 0 } direct ? direct.Value : null;
        }

        // Whether or not the length is known already, the parse that keeps the object resolves it again, and reports a wrong one.
        Deferred = true;
        return !reference.Equals(context.Reference) && loader.TryGetLoaded(reference, out CosObject? loaded) && loaded is CosInteger { Value: >= 0 } known
            ? known.Value
            : null;
    }
}

/// <summary>The <see cref="IObjectDecryptor"/> of an unencrypted file: returns every object unchanged.</summary>
internal sealed class NullObjectDecryptor : IObjectDecryptor
{
    /// <summary>Gets the shared instance; it holds no state.</summary>
    public static NullObjectDecryptor Instance { get; } = new();

    /// <inheritdoc/>
    public CosObject Decrypt(CosObject value, in ObjectLoadContext context) => value;
}

/// <summary>
/// The default <see cref="IObjectCache"/>: every object loaded once and kept for the document's lifetime, so references keep
/// resolving to one instance. Memory stays bounded by the objects' dictionaries and arrays: stream data is not held (a stream read
/// from a file or stream source reads its data from the source on each access).
/// </summary>
/// <remarks>ISO 32000-2 §7.5.3 and §7.5.4: objects are loaded on demand through the cross-reference table, by number and generation.</remarks>
internal sealed class ObjectCache : IObjectCache
{
    private readonly OnceCache<CosReference, CosObject> _objects = new();

    /// <inheritdoc/>
    public bool TryGet(CosReference reference, [NotNullWhen(true)] out CosObject? value) => _objects.TryGet(reference, out value);

    /// <inheritdoc/>
    public CosObject GetOrLoad<TState>(
        CosReference reference,
        TState state,
        Func<CosReference, TState, Created<CosObject>> load,
        Func<CosReference, TState, CosObject> cycle) => _objects.GetOrCreate(reference, state, load, cycle);

    /// <inheritdoc/>
    public CosObject Publish(CosReference reference, CosObject value) => _objects.Add(reference, value);

    /// <inheritdoc/>
    public void Remove(CosReference reference) => _objects.Remove(reference);

    public int Count => _objects.Count;

    public IEnumerable<KeyValuePair<CosReference, CosObject>> Loaded() => _objects.Completed();
}

/// <summary>
/// The hooks of one document's <see cref="ObjectLoader"/>, which runs them in a fixed order for every object: stream extent (during
/// parsing, <see cref="StreamLengthResolver"/>), then decryption, then cache publication. Later issues implement a hook; they do not
/// restructure the loader.
/// </summary>
internal sealed class ObjectLoaderHooks
{
    private volatile IObjectDecryptor _decryptor = NullObjectDecryptor.Instance;

    /// <summary>
    /// Gets or sets hook 2, decryption. Set once during open, after the <c>Encrypt</c> dictionary is read and before the
    /// catalog is loaded; objects loaded before then (the <c>Encrypt</c> dictionary) are never decrypted.
    /// </summary>
    public IObjectDecryptor Decryptor
    {
        get => _decryptor;
        set => _decryptor = value;
    }

    /// <summary>Gets hook 3, cache publication: load once, publish, share across threads.</summary>
    public IObjectCache Cache { get; init; } = new ObjectCache();
}
