using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Workflow.Domain.Data;

/// <summary>
/// An immutable map from text keys to values. It lists its entries in the order they were written, and it equals
/// another map with the same keys and equal values in any order (two JSON objects that differ only in the order of
/// their properties are the same map). Keys are compared ordinally.
/// Written as a collection expression: <c>OrderedMap&lt;int&gt; map = [new("a", 1), new("b", 2)];</c>
/// </summary>
[CollectionBuilder(typeof(OrderedMap), nameof(OrderedMap.Create))]
public sealed class OrderedMap<TValue> : IReadOnlyDictionary<string, TValue>, IEquatable<OrderedMap<TValue>>
{
    private readonly KeyValuePair<string, TValue>[] _entries;
    private readonly Dictionary<string, int> _positions;

    internal OrderedMap(KeyValuePair<string, TValue>[] entries)
    {
        _entries = entries;
        _positions = new Dictionary<string, int>(entries.Length, StringComparer.Ordinal);
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Key is null)
            {
                throw new ArgumentException("A map key cannot be null.", nameof(entries));
            }

            if (!_positions.TryAdd(entries[i].Key, i))
            {
                throw new ArgumentException($"The key '{entries[i].Key}' is written twice.", nameof(entries));
            }
        }
    }

    public static OrderedMap<TValue> Empty { get; } = new([]);

    public int Count => _entries.Length;

    /// <summary>The keys in the order they were written.</summary>
    public IEnumerable<string> Keys => _entries.Select(entry => entry.Key);

    /// <summary>The values in the order they were written.</summary>
    public IEnumerable<TValue> Values => _entries.Select(entry => entry.Value);

    public TValue this[string key] =>
        _positions.TryGetValue(key, out var position) ? _entries[position].Value : throw new KeyNotFoundException($"The map has no key '{key}'.");

    public static bool operator ==(OrderedMap<TValue>? left, OrderedMap<TValue>? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(OrderedMap<TValue>? left, OrderedMap<TValue>? right) => !(left == right);

    public bool ContainsKey(string key) => _positions.ContainsKey(key);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_positions.TryGetValue(key, out var position))
        {
            value = _entries[position].Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>The value of <paramref name="key"/>, or the default of the type when the map has no such key.</summary>
    public TValue? Find(string key) => _positions.TryGetValue(key, out var position) ? _entries[position].Value : default;

    /// <summary>The entries by key in ordinal sequence: the one way to walk a map when the result must not depend on how it was written.</summary>
    public IEnumerable<KeyValuePair<string, TValue>> SortedByKey() => _entries.OrderBy(entry => entry.Key, StringComparer.Ordinal);

    /// <summary>A map with <paramref name="key"/> set: replaced where it stands, or added at the end.</summary>
    public OrderedMap<TValue> Set(string key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        KeyValuePair<string, TValue>[] entries;
        if (_positions.TryGetValue(key, out var position))
        {
            entries = (KeyValuePair<string, TValue>[])_entries.Clone();
            entries[position] = new KeyValuePair<string, TValue>(key, value);
        }
        else
        {
            entries = new KeyValuePair<string, TValue>[_entries.Length + 1];
            _entries.CopyTo(entries, 0);
            entries[^1] = new KeyValuePair<string, TValue>(key, value);
        }

        return new OrderedMap<TValue>(entries);
    }

    /// <summary>A map without <paramref name="key"/>; this map when it has no such key.</summary>
    public OrderedMap<TValue> Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _positions.ContainsKey(key)
            ? new OrderedMap<TValue>([.. _entries.Where(entry => !string.Equals(entry.Key, key, StringComparison.Ordinal))])
            : this;
    }

    public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, TValue>>)_entries).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _entries.GetEnumerator();

    public bool Equals(OrderedMap<TValue>? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_entries.Length != other._entries.Length)
        {
            return false;
        }

        var comparer = EqualityComparer<TValue>.Default;
        foreach (var entry in _entries)
        {
            if (!other._positions.TryGetValue(entry.Key, out var position) || !comparer.Equals(entry.Value, other._entries[position].Value))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as OrderedMap<TValue>);

    public override int GetHashCode()
    {
        // A sum, so that the place of an entry does not change the result.
        var hash = _entries.Length;
        foreach (var entry in _entries)
        {
            hash = unchecked(hash + HashCode.Combine(StringComparer.Ordinal.GetHashCode(entry.Key), entry.Value));
        }

        return hash;
    }

    public override string ToString() => "{" + string.Join(", ", _entries.Select(entry => $"{entry.Key}: {entry.Value}")) + "}";
}

/// <summary>Builds an <see cref="OrderedMap{TValue}"/>.</summary>
public static class OrderedMap
{
    /// <summary>The entries in the given order. A key written twice is refused with an <see cref="ArgumentException"/>.</summary>
    public static OrderedMap<TValue> Create<TValue>(ReadOnlySpan<KeyValuePair<string, TValue>> entries) =>
        entries.IsEmpty ? OrderedMap<TValue>.Empty : new OrderedMap<TValue>(entries.ToArray());

    public static OrderedMap<TValue> Of<TValue>(params (string Key, TValue Value)[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.Length == 0
            ? OrderedMap<TValue>.Empty
            : new OrderedMap<TValue>([.. entries.Select(entry => new KeyValuePair<string, TValue>(entry.Key, entry.Value))]);
    }

    public static OrderedMap<TValue> ToOrderedMap<TValue>(this IEnumerable<KeyValuePair<string, TValue>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries is OrderedMap<TValue> map)
        {
            return map;
        }

        var array = entries.ToArray();
        return array.Length == 0 ? OrderedMap<TValue>.Empty : new OrderedMap<TValue>(array);
    }

    /// <summary>The map, or the empty map when the document did not write it.</summary>
    public static OrderedMap<TValue> OrEmpty<TValue>(this OrderedMap<TValue>? map) => map ?? OrderedMap<TValue>.Empty;
}
