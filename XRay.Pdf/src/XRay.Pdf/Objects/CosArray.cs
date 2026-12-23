using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace XRay.Pdf.Objects;

/// <summary>An array object: a mutable, ordered, heterogeneous list of objects, written <c>[…]</c>.</summary>
/// <remarks>
/// ISO 32000-2 §7.3.6. Elements are never C# <see langword="null"/>; the PDF null is <see cref="CosNull.Instance"/>, which an array
/// keeps (unlike a dictionary, where null means absent). Any change through the list API marks the array dirty.
/// </remarks>
[SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "The name is the ISO 32000-2 term (§7.3.6); the Cos prefix is the convention for the COS layer.")]
public sealed class CosArray : CosObject, IList<CosObject>, IReadOnlyList<CosObject>
{
    private readonly List<CosObject> _items;
    private bool _changed;
    private int _version;

    /// <summary>Initializes a new, empty instance of the <see cref="CosArray"/> class.</summary>
    public CosArray() => _items = [];

    /// <summary>Initializes a new instance of the <see cref="CosArray"/> class holding <paramref name="items"/>.</summary>
    /// <param name="items">The elements, in order. None may be <see langword="null"/>.</param>
    /// <exception cref="ArgumentException">An element is <see langword="null"/>.</exception>
    public CosArray(IEnumerable<CosObject> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
        if (_items.Contains(null!))
        {
            throw new ArgumentException("An array element cannot be null; use CosNull.Instance.", nameof(items));
        }
    }

    private CosArray(List<CosObject> items, bool owned) => _items = owned ? items : [.. items];

    /// <inheritdoc/>
    public override bool IsDirty
    {
        get
        {
            if (_changed)
            {
                return true;
            }

            foreach (CosObject item in _items)
            {
                if (item.IsDirty)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <inheritdoc/>
    internal override void MarkClean()
    {
        _changed = false;
        foreach (CosObject item in _items)
        {
            item.MarkClean();
        }
    }

    /// <summary>
    /// Gets a number that changes every time an element is added, replaced or removed through the public API, and never by reading
    /// or loading: caches of state derived from the array record it and rebuild when it differs. Every change also advances
    /// the epoch of the document the array belongs to (<see cref="CosMutation.EpochOf"/>).
    /// </summary>
    internal int Version
    {
        get => _version;
        private set
        {
            if (value != _version)
            {
                _version = value;
                CosMutation.Advance(Owner);
            }
        }
    }

    /// <summary>
    /// Gets or sets the document the array belongs to, whose epoch its changes advance; <see langword="null"/> while it belongs to
    /// none (<see cref="CosMutation.Adopt"/>).
    /// </summary>
    internal CosOwner? Owner { get; set; }

    /// <summary>Gets the number of elements.</summary>
    public int Count => _items.Count;

    /// <inheritdoc/>
    bool ICollection<CosObject>.IsReadOnly => false;

    /// <summary>Gets or sets the element at <paramref name="index"/>. Setting marks the array dirty.</summary>
    /// <param name="index">The zero-based index.</param>
    public CosObject this[int index]
    {
        get => _items[index];
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            CosChangeLog.Changing(this);
            _items[index] = value;
            _changed = true;
            Adopt(value);
            Version++;
        }
    }

    /// <summary>Appends an element and marks the array dirty.</summary>
    /// <param name="item">The element.</param>
    public void Add(CosObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        CosChangeLog.Changing(this);
        _items.Add(item);
        _changed = true;
        Adopt(item);
        Version++;
    }

    /// <summary>Inserts an element and marks the array dirty.</summary>
    /// <param name="index">The zero-based index to insert at.</param>
    /// <param name="item">The element.</param>
    public void Insert(int index, CosObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        CosChangeLog.Changing(this);
        _items.Insert(index, item);
        _changed = true;
        Adopt(item);
        Version++;
    }

    /// <summary>Removes the element at <paramref name="index"/> and marks the array dirty.</summary>
    /// <param name="index">The zero-based index.</param>
    public void RemoveAt(int index)
    {
        CosChangeLog.Changing(this);
        _items.RemoveAt(index);
        _changed = true;
        Version++;
    }

    /// <summary>Removes the first element equal to <paramref name="item"/>; marks the array dirty when one was removed.</summary>
    /// <param name="item">The element to remove, compared with <see cref="object.Equals(object)"/>.</param>
    /// <returns><see langword="true"/> when an element was removed.</returns>
    public bool Remove(CosObject item)
    {
        CosChangeLog.Changing(this);
        bool removed = _items.Remove(item);
        _changed |= removed;
        Version += removed ? 1 : 0;
        return removed;
    }

    /// <summary>Removes every element; marks the array dirty when it was not already empty.</summary>
    public void Clear()
    {
        CosChangeLog.Changing(this);
        _changed |= _items.Count > 0;
        Version += _items.Count > 0 ? 1 : 0;
        _items.Clear();
    }

    /// <inheritdoc/>
    public int IndexOf(CosObject item) => _items.IndexOf(item);

    /// <inheritdoc/>
    public bool Contains(CosObject item) => _items.Contains(item);

    /// <inheritdoc/>
    public void CopyTo(CosObject[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc/>
    public IEnumerator<CosObject> GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    internal override Action CaptureState()
    {
        CosObject[] items = [.. _items];
        bool changed = _changed;
        return () =>
        {
            _items.Clear();
            _items.AddRange(items);
            foreach (CosObject item in items)
            {
                Adopt(item);
            }

            _changed = changed;
            Version++;
        };
    }

    /// <summary>Replaces the element at <paramref name="index"/> as part of loading (decryption), without marking the array dirty.</summary>
    /// <param name="index">The element's position.</param>
    /// <param name="value">The loaded value.</param>
    internal void ReplaceLoaded(int index, CosObject value)
    {
        _items[index] = value;
        Adopt(value);
    }

    /// <summary>Makes a value put into the array belong to the array's document, when it belongs to one.</summary>
    private void Adopt(CosObject value)
    {
        if (Owner is { } owner)
        {
            CosMutation.Adopt(value, owner);
        }
    }

    /// <summary>Wraps a list the caller gives up ownership of, without copying it and without marking the array dirty.</summary>
    internal static CosArray FromOwnedList(List<CosObject> items) => new(items, owned: true);
}
