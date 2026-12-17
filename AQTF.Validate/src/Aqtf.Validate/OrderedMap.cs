using System.Collections;

namespace Aqtf.Validate;

/// <summary>Insertion-ordered dictionary (the Python reference relies on dict ordering for stable output).</summary>
public sealed class OrderedMap<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>> where TKey : notnull
{
    private readonly Dictionary<TKey, int> _index = new();
    private readonly List<KeyValuePair<TKey, TValue>> _items = new();

    public int Count => _items.Count;
    public IEnumerable<TKey> Keys => _items.Select(p => p.Key);
    public IEnumerable<TValue> Values => _items.Select(p => p.Value);
    public bool ContainsKey(TKey key) => _index.ContainsKey(key);

    public bool TryGetValue(TKey key, out TValue value)
    {
        if (_index.TryGetValue(key, out var i)) { value = _items[i].Value; return true; }
        value = default!;
        return false;
    }

    public TValue this[TKey key]
    {
        get => _items[_index[key]].Value;
        set
        {
            if (_index.TryGetValue(key, out var i)) _items[i] = new(key, value);   // keeps first-insertion position
            else { _index[key] = _items.Count; _items.Add(new(key, value)); }
        }
    }

    public TValue GetOrAdd(TKey key, Func<TValue> create)
    {
        if (TryGetValue(key, out var v)) return v;
        v = create();
        this[key] = v;
        return v;
    }

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
