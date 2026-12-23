using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace XRay.Pdf.Caching;

/// <summary>What a <see cref="OnceCache{TKey, TValue}"/> factory produced, and whether the cache keeps it.</summary>
/// <typeparam name="TValue">The value type.</typeparam>
/// <param name="Value">The value, returned to the caller (and to the threads that waited for it).</param>
/// <param name="Keep">
/// <see langword="false"/> when the value depends on how it was reached (it was cut short by a cycle) rather than on the key alone:
/// it is returned but not cached, and the next request computes the value again.
/// </param>
internal readonly record struct Created<TValue>(TValue Value, bool Keep = true);

/// <summary>
/// The thread-safety rule for every lazily computed cache of a document (CLAUDE.md, spec #33 "Thread safety"): each value is
/// computed at most once per key however many threads ask for it at the same time; threads that ask while it is being computed wait
/// for it; a value whose computation needs itself, on the same thread or through threads waiting on each other, does not deadlock.
/// </summary>
/// <remarks>
/// <para>
/// Used for objects (ISO 32000-2 §7.5.3, §7.5.4) and object streams (§7.5.7); later caches of derived state (fonts, images,
/// display lists) use it too, so the rule holds everywhere.
/// </para>
/// <para>
/// Why not <see cref="Lazy{T}"/> with <see cref="LazyThreadSafetyMode.ExecutionAndPublication"/>: a factory that reaches its own
/// value on the same thread makes <see cref="Lazy{T}"/> throw, and two threads each computing a value the other needs deadlock. A
/// malformed file can do both (a stream whose <c>Length</c> is a stream whose <c>Length</c> is the first stream, an object stream
/// whose <c>N</c> is one of its own members). Here the thread that would close such a cycle gets the cycle fallback instead of
/// waiting, and that fallback is not cached.
/// </para>
/// <para>
/// What the cache allocates depends only on how many keys it holds, never on how they hash (<see cref="DeterministicTable"/>,
/// issue 288 upstream). Its table is created by the first value it holds: a document opens with a few dozen of these caches,
/// most of which a given use never reaches, and an empty table cost about 470 bytes each.
/// </para>
/// <para>
/// A cached value is read without a lock. A factory exception is cached and rethrown to every later caller: the same input gives the
/// same outcome (strict mode throws the same diagnostic again rather than recording it twice). The one exception is
/// <see cref="PdfRangeNotLoadedException"/>, which says nothing about the value, only that a remote file's bytes have not been
/// fetched yet: it is not cached, and the next request computes the value again.
/// </para>
/// </remarks>
/// <typeparam name="TKey">The key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
internal sealed class OnceCache<TKey, TValue>
    where TKey : notnull
{
    private readonly IEqualityComparer<TKey>? _comparer;
    private ConcurrentDictionary<TKey, Entry>? _table;

    /// <summary>Creates an empty cache comparing keys with their default equality.</summary>
    public OnceCache()
    {
    }

    /// <summary>Creates an empty cache comparing keys with <paramref name="comparer"/> (for instance by reference, for COS containers).</summary>
    /// <param name="comparer">The key comparer.</param>
    public OnceCache(IEqualityComparer<TKey> comparer) => _comparer = comparer;

    /// <summary>The table, created on first use; every thread that races to create it gets the same one.</summary>
    private ConcurrentDictionary<TKey, Entry> Entries
    {
        get
        {
            return Volatile.Read(ref _table) ?? Create();

            ConcurrentDictionary<TKey, Entry> Create()
            {
                ConcurrentDictionary<TKey, Entry> table = _comparer is null
                    ? DeterministicTable.Create<TKey, Entry>()
                    : DeterministicTable.Create<TKey, Entry>(_comparer);
                return Interlocked.CompareExchange(ref _table, table, null) ?? table;
            }
        }
    }

    /// <summary>Returns the cached value for <paramref name="key"/>, when one has been computed.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when cached; a cached exception is rethrown.</returns>
    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (Volatile.Read(ref _table) is { } table && table.TryGetValue(key, out Entry? entry) && entry.IsCompleted)
        {
            value = entry.Result;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Caches <paramref name="value"/> for <paramref name="key"/> unless a value is cached or being computed already.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns>The cached value when there is one, else <paramref name="value"/>.</returns>
    public TValue Add(TKey key, TValue value)
    {
        Entry entry = Entries.GetOrAdd(key, static (_, value) => Entry.Completed(value), value);
        return entry.IsCompleted ? entry.Result : value;
    }

    /// <summary>
    /// Forgets the value for <paramref name="key"/>, so the next request computes it again. Only for a mutation of what the cache was
    /// built from, which the concurrency contract makes single-threaded: no request may run at the same time.
    /// </summary>
    /// <param name="key">The key.</param>
    public void Remove(TKey key) => Volatile.Read(ref _table)?.TryRemove(key, out _);

    /// <summary>Gets how many keys the cache holds, computed or being computed.</summary>
    public int Count => Volatile.Read(ref _table)?.Count ?? 0;

    /// <summary>The computed values, a moment's view of a cache nobody else is changing.</summary>
    /// <returns>Each key with its value.</returns>
    public IEnumerable<KeyValuePair<TKey, TValue>> Completed()
    {
        if (Volatile.Read(ref _table) is not { } table)
        {
            yield break;
        }

        foreach (KeyValuePair<TKey, Entry> entry in table)
        {
            if (entry.Value.IsCompleted)
            {
                yield return new(entry.Key, entry.Value.Result);
            }
        }
    }

    /// <summary>Returns the value for <paramref name="key"/>, computing it with <paramref name="create"/> when nobody has.</summary>
    /// <typeparam name="TState">What the factories need, passed through so they can be static.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="state">The factories' state.</param>
    /// <param name="create">Computes the value; runs at most once per key while its results are kept.</param>
    /// <param name="cycle">
    /// The value for a request that would wait on itself: the key is being computed further up this thread's stack, or by a thread
    /// that is (directly or through others) waiting for this one. Not cached.
    /// </param>
    /// <returns>The value.</returns>
    public TValue GetOrCreate<TState>(TKey key, TState state, Func<TKey, TState, Created<TValue>> create, Func<TKey, TState, TValue> cycle) =>
        GetOrCreate(key, stamp: null, state, create, cycle);

    /// <summary>
    /// Returns the value for <paramref name="key"/> computed at <paramref name="stamp"/>, computing it with <paramref name="create"/>
    /// when nobody has. A value (or exception) cached at another stamp is stale: it is replaced, not kept beside the new one.
    /// </summary>
    /// <remarks>
    /// For values that depend on more than the key can say, such as what an indirect reference in an unchanged container resolves to
    /// (ISO 32000-2 §7.3.10): the stamp is the document's <c>ObjectsVersion</c>, read before the factory reads anything, so an
    /// object added or removed since makes the value stale. Putting the stamp in the key instead would leave one entry behind per
    /// stamp. The stamp changes only by a mutation, which the concurrency contract makes single-threaded, so concurrent
    /// requests agree on it; any of them may replace a stale entry, and the value is still computed once.
    /// </remarks>
    /// <typeparam name="TState">What the factories need, passed through so they can be static.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="stamp">What the value is computed at; <see langword="null"/> for a value the key alone decides.</param>
    /// <param name="state">The factories' state.</param>
    /// <param name="create">Computes the value; runs at most once per key and stamp while its results are kept.</param>
    /// <param name="cycle">The value for a request that would wait on itself, as for the overload without a stamp. Not cached.</param>
    /// <returns>The value.</returns>
    public TValue GetOrCreate<TState>(TKey key, int? stamp, TState state, Func<TKey, TState, Created<TValue>> create, Func<TKey, TState, TValue> cycle) =>
        GetOrCreate(key, stamp, state, create, cycle, isCurrent: null);

    /// <summary>
    /// Returns the value for <paramref name="key"/> computed at <paramref name="stamp"/>, as the overload without
    /// <paramref name="isCurrent"/> does, except that a value cached at another stamp is first asked whether it still holds: when
    /// <paramref name="isCurrent"/> says it does, the same value is kept and recorded at <paramref name="stamp"/>.
    /// </summary>
    /// <remarks>
    /// For values whose identity callers rely on (a colour space view that converters and renders key on, issue 305 upstream): an object
    /// added or removed elsewhere in the document leaves such a value as it was, and only a value that read a reference whose target
    /// changed is computed again. A cached exception is never asked; it is replaced.
    /// </remarks>
    /// <typeparam name="TState">What the factories need, passed through so they can be static.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="stamp">What the value is computed at; <see langword="null"/> for a value the key alone decides.</param>
    /// <param name="state">The factories' state.</param>
    /// <param name="create">Computes the value; runs at most once per key and stamp while its results are kept.</param>
    /// <param name="cycle">The value for a request that would wait on itself, as for the overload without a stamp. Not cached.</param>
    /// <param name="isCurrent">
    /// Whether a value computed at another stamp still holds at <paramref name="stamp"/>; <see langword="null"/> to replace every
    /// such value. It may run on several threads at once for the same value, and must give each the same answer.
    /// </param>
    /// <returns>The value.</returns>
    public TValue GetOrCreate<TState>(
        TKey key,
        int? stamp,
        TState state,
        Func<TKey, TState, Created<TValue>> create,
        Func<TKey, TState, TValue> cycle,
        Func<TKey, TValue, TState, bool>? isCurrent)
    {
        ConcurrentDictionary<TKey, Entry> table = Entries;
        while (true)
        {
            if (table.TryGetValue(key, out Entry? entry))
            {
                if (entry.IsCompleted)
                {
                    if (entry.Stamp == stamp)
                    {
                        return entry.Result;
                    }

                    if (isCurrent is not null && entry.HasValue && isCurrent(key, entry.Result, state))
                    {
                        // Still right: keep the value (and its identity) and record it at this stamp. Only this exact entry is
                        // replaced; a request that got there first already did the same.
                        table.TryUpdate(key, Entry.Completed(entry.Result, stamp), entry);
                        return entry.Result;
                    }

                    // Stale: replace it. Only this exact entry is removed, so a request that replaced it first is not undone.
                    table.TryRemove(new KeyValuePair<TKey, Entry>(key, entry));
                    continue;
                }

                if (entry.IsAbandoned)
                {
                    table.TryRemove(new KeyValuePair<TKey, Entry>(key, entry));
                    continue;
                }

                if (entry.Owner == Environment.CurrentManagedThreadId || !WaitGraph.Wait(entry))
                {
                    return cycle(key, state);
                }

                continue;
            }

            var mine = new Entry { Stamp = stamp };
            if (!table.TryAdd(key, mine))
            {
                continue;
            }

            Created<TValue> created;
            try
            {
                created = create(key, state);
            }
            catch (PdfRangeNotLoadedException)
            {
                // The bytes were not fetched yet: nothing is known about the value, so nothing is cached.
                table.TryRemove(new KeyValuePair<TKey, Entry>(key, mine));
                mine.Abandon();
                throw;
            }
            catch (Exception exception)
            {
                mine.Fail(ExceptionDispatchInfo.Capture(exception));
                throw;
            }

            if (created.Keep)
            {
                mine.Complete(created.Value);
            }
            else
            {
                table.TryRemove(new KeyValuePair<TKey, Entry>(key, mine));
                mine.Abandon();
            }

            return created.Value;
        }
    }

    /// <summary>One key's computation: running on its owner thread, then completed, failed or abandoned.</summary>
    private sealed class Entry : OnceEntry
    {
        private TValue? _value;
        private ExceptionDispatchInfo? _error;

        /// <summary>Gets what the value was computed at; <see langword="null"/> for an unstamped value.</summary>
        public int? Stamp { get; init; }

        /// <summary>Gets the value of a completed entry, or rethrows the exception of a failed one.</summary>
        public TValue Result
        {
            get
            {
                _error?.Throw();
                return _value!;
            }
        }

        /// <summary>Gets a value indicating whether the entry completed with a value rather than an exception.</summary>
        public bool HasValue => IsCompleted && _error is null;

        public static Entry Completed(TValue value, int? stamp = null)
        {
            var entry = new Entry { _value = value, Stamp = stamp };
            entry.Finish(OnceEntryState.Completed);
            return entry;
        }

        public void Complete(TValue value)
        {
            _value = value;
            Finish(OnceEntryState.Completed);
        }

        public void Fail(ExceptionDispatchInfo error)
        {
            _error = error;
            Finish(OnceEntryState.Completed);
        }

        public void Abandon() => Finish(OnceEntryState.Abandoned);
    }
}

/// <summary>The state of a <see cref="OnceEntry"/>.</summary>
internal enum OnceEntryState
{
    /// <summary>The owner thread is computing the value.</summary>
    Running,

    /// <summary>The value (or the exception) is available.</summary>
    Completed,

    /// <summary>The owner computed a value it does not keep; ask again.</summary>
    Abandoned,
}

/// <summary>The part of a cache entry the process-wide wait graph sees: its owner and whether it is still running.</summary>
internal abstract class OnceEntry
{
    private int _state;
    private object? _gate;

    /// <summary>Gets the managed thread id of the thread computing the value.</summary>
    public int Owner { get; } = Environment.CurrentManagedThreadId;

    /// <summary>Gets a value indicating whether the owner is still computing the value.</summary>
    public bool IsRunning => State == OnceEntryState.Running;

    /// <summary>Gets a value indicating whether the value or exception is available.</summary>
    public bool IsCompleted => State == OnceEntryState.Completed;

    /// <summary>Gets a value indicating whether the owner dropped its value.</summary>
    public bool IsAbandoned => State == OnceEntryState.Abandoned;

    private OnceEntryState State => (OnceEntryState)Volatile.Read(ref _state);

    /// <summary>Publishes the final state and wakes the waiting threads, if any.</summary>
    /// <param name="state">The final state.</param>
    protected void Finish(OnceEntryState state)
    {
        // A full fence between the state write and the gate read pairs with the one in WaitUntilFinished between the gate write and
        // the state read: either the waiter sees the final state, or the owner sees the waiter's gate and pulses it.
        Interlocked.Exchange(ref _state, (int)state);
        if (Volatile.Read(ref _gate) is { } gate)
        {
            lock (gate)
            {
                Monitor.PulseAll(gate);
            }
        }
    }

    /// <summary>Blocks until the owner finishes. The wait gate is created by the first waiter: an uncontended entry has none.</summary>
    internal void WaitUntilFinished()
    {
        object gate = Volatile.Read(ref _gate) ?? Interlocked.CompareExchange(ref _gate, new object(), null) ?? _gate!;
        lock (gate)
        {
            while (IsRunning)
            {
                Monitor.Wait(gate);
            }
        }
    }
}

/// <summary>
/// Which thread waits for which running entry, across every <see cref="OnceCache{TKey, TValue}"/> of the process, so a wait that
/// would close a cycle (thread A waits for B's entry while B waits for A's) is refused instead of deadlocking. Touched only when a
/// thread finds a value still being computed by another thread.
/// </summary>
internal static class WaitGraph
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<int, OnceEntry> WaitingOn = [];

    /// <summary>Waits until <paramref name="entry"/> finishes, unless waiting would deadlock.</summary>
    /// <param name="entry">An entry another thread owns.</param>
    /// <returns><see langword="false"/> when waiting would close a cycle; the caller takes its cycle fallback.</returns>
    public static bool Wait(OnceEntry entry)
    {
        int self = Environment.CurrentManagedThreadId;
        lock (Gate)
        {
            // Follow owner -> the entry that owner waits for -> its owner ...; reaching this thread means a cycle. No other cycle can
            // exist in the graph: the thread that would have closed it was refused.
            OnceEntry? next = entry;
            while (next is { IsRunning: true })
            {
                if (next.Owner == self)
                {
                    return false;
                }

                WaitingOn.TryGetValue(next.Owner, out next);
            }

            WaitingOn[self] = entry;
        }

        try
        {
            entry.WaitUntilFinished();
        }
        finally
        {
            lock (Gate)
            {
                WaitingOn.Remove(self);
            }
        }

        return true;
    }
}
