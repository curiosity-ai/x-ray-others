namespace XRay.Email.Archives.Pst;

/// <summary>The last used items, up to a number of them. Not safe for more than one thread.</summary>
internal sealed class PstCache<TKey, TValue>(int capacity)
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _items = [];
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();

    public bool TryGet(TKey key, out TValue value)
    {
        if (_items.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }

        value = default!;
        return false;
    }

    public void Add(TKey key, TValue value)
    {
        if (_items.Count >= capacity && _order.Last is { } last)
        {
            _items.Remove(last.Value.Key);
            _order.RemoveLast();
        }

        if (_items.Remove(key, out var old))
        {
            _order.Remove(old);
        }

        _items.Add(key, _order.AddFirst((key, value)));
    }
}
