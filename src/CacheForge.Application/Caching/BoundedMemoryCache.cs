using CacheForge.Application.Abstractions;
using CacheForge.Domain;

namespace CacheForge.Application.Caching;

/// <summary>
/// Thread-safe bounded L1 cache with O(1) LRU and O(1) LFU eviction,
/// constrained by both entry count and byte budget.
/// </summary>
public sealed class BoundedMemoryCache : IL1Cache
{
    private readonly object _gate = new();
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private readonly EvictionPolicy _policy;
    private readonly Action<CacheEntry>? _onEvicted;
    private readonly Dictionary<string, Node> _map;
    private readonly Dictionary<string, HashSet<string>> _tagIndex;
    private readonly LinkedList<Node> _lru;
    private readonly Dictionary<int, LinkedList<Node>> _freqLists;
    private int _minFreq;
    private long _bytes;

    public BoundedMemoryCache(
        int maxEntries,
        long maxBytes,
        EvictionPolicy policy,
        Action<CacheEntry>? onEvicted = null)
    {
        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "Max entries must be positive.");
        }

        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "Max bytes must be positive.");
        }

        _maxEntries = maxEntries;
        _maxBytes = maxBytes;
        _policy = policy;
        _onEvicted = onEvicted;
        _map = new Dictionary<string, Node>(StringComparer.Ordinal);
        _tagIndex = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        _lru = new LinkedList<Node>();
        _freqLists = new Dictionary<int, LinkedList<Node>>();
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _map.Count;
            }
        }
    }

    public long CurrentBytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    public bool TryGet(string key, out CacheEntry? entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var node))
            {
                entry = null;
                return false;
            }

            Touch(node);
            node.Entry.AccessCount++;
            node.Entry.LastAccessedAt = DateTimeOffset.UtcNow;
            entry = node.Entry.Snapshot();
            return true;
        }
    }

    public void Set(CacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Key);

        lock (_gate)
        {
            if (_map.TryGetValue(entry.Key, out var existing))
            {
                UnindexTags(existing);
                _bytes -= existing.Size;
                existing.Entry = entry.Snapshot();
                existing.Size = existing.Entry.EstimatedSizeBytes;
                _bytes += existing.Size;
                IndexTags(existing);
                Touch(existing);
            }
            else
            {
                var node = new Node
                {
                    Key = entry.Key,
                    Entry = entry.Snapshot(),
                    Size = entry.EstimatedSizeBytes,
                    Freq = 1
                };
                _map[entry.Key] = node;
                _bytes += node.Size;
                IndexTags(node);
                InsertNew(node);
            }

            EvictIfNeeded(entry.Key);
        }
    }

    public bool Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (_gate)
        {
            return RemoveUnlocked(key, invokeEviction: false);
        }
    }

    public IReadOnlyList<string> RemoveByTag(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        lock (_gate)
        {
            if (!_tagIndex.TryGetValue(tag, out var keys) || keys.Count == 0)
            {
                return [];
            }

            var snapshot = keys.ToArray();
            foreach (var key in snapshot)
            {
                RemoveUnlocked(key, invokeEviction: false);
            }

            return snapshot;
        }
    }

    public bool Contains(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (_gate)
        {
            return _map.ContainsKey(key);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _tagIndex.Clear();
            _lru.Clear();
            _freqLists.Clear();
            _minFreq = 0;
            _bytes = 0;
        }
    }

    private void InsertNew(Node node)
    {
        if (_policy == EvictionPolicy.LRU)
        {
            node.ListNode = _lru.AddFirst(node);
            return;
        }

        node.Freq = 1;
        var list = GetFreqList(1);
        node.ListNode = list.AddFirst(node);
        _minFreq = 1;
    }

    private void Touch(Node node)
    {
        if (_policy == EvictionPolicy.LRU)
        {
            if (node.ListNode is not null)
            {
                _lru.Remove(node.ListNode);
            }

            node.ListNode = _lru.AddFirst(node);
            return;
        }

        var oldFreq = node.Freq;
        var oldList = GetFreqList(oldFreq);
        if (node.ListNode is not null)
        {
            oldList.Remove(node.ListNode);
        }

        if (oldList.Count == 0)
        {
            _freqLists.Remove(oldFreq);
            if (_minFreq == oldFreq)
            {
                _minFreq = oldFreq + 1;
            }
        }

        node.Freq = oldFreq + 1;
        var newList = GetFreqList(node.Freq);
        node.ListNode = newList.AddFirst(node);
    }

    private void EvictIfNeeded(string protectedKey)
    {
        while (_map.Count > _maxEntries || _bytes > _maxBytes)
        {
            var victim = SelectVictim(protectedKey);
            if (victim is null)
            {
                break;
            }

            var evicted = victim.Entry;
            RemoveUnlocked(victim.Key, invokeEviction: false);
            _onEvicted?.Invoke(evicted);
        }
    }

    private Node? SelectVictim(string protectedKey)
    {
        if (_policy == EvictionPolicy.LRU)
        {
            var current = _lru.Last;
            while (current is not null)
            {
                if (!string.Equals(current.Value.Key, protectedKey, StringComparison.Ordinal) || _map.Count == 1)
                {
                    return current.Value;
                }

                current = current.Previous;
            }

            return _lru.Last?.Value;
        }

        if (_freqLists.TryGetValue(_minFreq, out var list) && list.Last is not null)
        {
            var current = list.Last;
            while (current is not null)
            {
                if (!string.Equals(current.Value.Key, protectedKey, StringComparison.Ordinal) || _map.Count == 1)
                {
                    return current.Value;
                }

                current = current.Previous;
            }
        }

        foreach (var pair in _freqLists.OrderBy(static p => p.Key))
        {
            if (pair.Value.Last is not null)
            {
                return pair.Value.Last.Value;
            }
        }

        return null;
    }

    private bool RemoveUnlocked(string key, bool invokeEviction)
    {
        if (!_map.Remove(key, out var node))
        {
            return false;
        }

        UnindexTags(node);
        _bytes -= node.Size;
        Detach(node);

        if (invokeEviction)
        {
            _onEvicted?.Invoke(node.Entry);
        }

        return true;
    }

    private void Detach(Node node)
    {
        if (node.ListNode is null)
        {
            return;
        }

        if (_policy == EvictionPolicy.LRU)
        {
            _lru.Remove(node.ListNode);
        }
        else
        {
            var list = GetFreqList(node.Freq);
            list.Remove(node.ListNode);
            if (list.Count == 0)
            {
                _freqLists.Remove(node.Freq);
                if (_minFreq == node.Freq)
                {
                    _minFreq = _freqLists.Count == 0 ? 0 : _freqLists.Keys.Min();
                }
            }
        }

        node.ListNode = null;
    }

    private LinkedList<Node> GetFreqList(int freq)
    {
        if (!_freqLists.TryGetValue(freq, out var list))
        {
            list = new LinkedList<Node>();
            _freqLists[freq] = list;
        }

        return list;
    }

    private void IndexTags(Node node)
    {
        foreach (var tag in node.Entry.Tags)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (!_tagIndex.TryGetValue(tag, out var keys))
            {
                keys = new HashSet<string>(StringComparer.Ordinal);
                _tagIndex[tag] = keys;
            }

            keys.Add(node.Key);
        }
    }

    private void UnindexTags(Node node)
    {
        foreach (var tag in node.Entry.Tags)
        {
            if (!_tagIndex.TryGetValue(tag, out var keys))
            {
                continue;
            }

            keys.Remove(node.Key);
            if (keys.Count == 0)
            {
                _tagIndex.Remove(tag);
            }
        }
    }

    private sealed class Node
    {
        public required string Key { get; init; }

        public required CacheEntry Entry { get; set; }

        public int Size { get; set; }

        public int Freq { get; set; }

        public LinkedListNode<Node>? ListNode { get; set; }
    }
}
