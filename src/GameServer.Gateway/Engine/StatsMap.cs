using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

/// <summary>
/// Observer interface mirroring Path of Exile's native <c>StatsMap</c> listener slot
/// (<c>0x1421ca070</c>, <c>0x1424d66d0</c>, <c>0x1424d67d0</c>).
/// </summary>
public interface IStatsListener
{
    void OnStatChanged(StatsMap source, uint statId);
    void OnStatsBatchChanged(StatsMap source, ReadOnlySpan<uint> changedKeys);
}

/// <summary>
/// 1:1 port of Path of Exile's native <c>Stats</c> container (<c>0x1421ca070</c>, <c>0x1424d6510</c>,
/// <c>0x1424d65c0</c>, <c>0x1424d66d0</c>, <c>0x1424d67d0</c>):
/// <list type="bullet">
/// <item>Contiguous sorted 8-byte <c>(uint Key, int Value)</c> entries (8 per 64-byte cache line)</item>
/// <item>O(log N) binary search with optional <see cref="Parent"/> pointer delegation (<c>+0xe0</c>)</item>
/// <item>Native listener list with re-entrancy depth guard &amp; deferred null-compaction (<c>0x1424d67d0</c>)</item>
/// <item>Exact child shadow pruning (<c>0x1424d66d0</c>): if a child locally overrides a stat ID, parent mutations to
/// that stat do not propagate further down the chain</item>
/// </list>
/// </summary>
public sealed class StatsMap : IReadOnlyDictionary<uint, int>, IStatsListener
{
    public static readonly StatsMap Empty = new([], 0, parent: null, isReadOnly: true);

    public readonly struct Entry(uint key, int value)
    {
        public readonly uint Key = key;
        public readonly int Value = value;
    }

    Entry[] entries;
    int count;
    StatsMap? parent;
    bool isReadOnly;

    // Native listener vector with re-entrancy guard (0x1424d67d0: +0x30/+0x38, depth at +0xc8).
    List<IStatsListener?>? listeners;
    int notifyDepth;
    bool hasNullListeners;
    bool subscribedToParent;

    // Optional tombstone set for sparse parented overrides that explicitly clear a parent stat to absent (0).
    uint[]? tombstones;
    int tombstoneCount;

    public StatsMap(int initialCapacity = 0, StatsMap? parent = null, bool subscribeToParent = false)
    {
        entries = initialCapacity > 0 ? new Entry[initialCapacity] : [];
        this.parent = parent;
        if (subscribeToParent && parent is not null)
        {
            parent.AddListener(this);
            subscribedToParent = true;
        }
    }

    internal StatsMap(Entry[] sortedEntries, int count, StatsMap? parent, bool isReadOnly)
    {
        entries = sortedEntries;
        this.count = count;
        this.parent = parent;
        this.isReadOnly = isReadOnly;
    }

    public StatsMap? Parent => parent;
    public int OwnCount => count;
    public bool IsFrozen => isReadOnly;
    public ReadOnlySpan<Entry> OwnSpan => entries.AsSpan(0, count);

    public int Count
    {
        get
        {
            if (parent is null) return count;
            int total = count;
            var parentSpan = parent.OwnSpan;
            if (parent.parent is null)
            {
                for (int i = 0; i < parentSpan.Length; i++)
                {
                    uint k = parentSpan[i].Key;
                    if (!HasOwnOrTombstone(k)) total++;
                }
                return total;
            }
            foreach (var kv in parent)
                if (!HasOwnOrTombstone(kv.Key)) total++;
            return total;
        }
    }

    /// <summary>Changes the parent pointer (updating native listener subscription if active).</summary>
    public void SetParent(StatsMap? nextParent, bool subscribe = false)
    {
        if (ReferenceEquals(parent, nextParent) && subscribedToParent == (subscribe && nextParent is not null))
            return;
        if (subscribedToParent && parent is not null)
        {
            parent.RemoveListener(this);
            subscribedToParent = false;
        }
        parent = nextParent;
        if (subscribe && parent is not null)
        {
            parent.AddListener(this);
            subscribedToParent = true;
        }
    }

    /// <summary>Detaches from parent listener chain (called when an entity or skill is destroyed).</summary>
    public void DetachParentListener()
    {
        if (subscribedToParent && parent is not null)
        {
            parent.RemoveListener(this);
            subscribedToParent = false;
        }
    }

    // ---- Native O(log N) binary search lookups (0x1424d6510) ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int FindOwnIndex(uint key)
    {
        var arr = entries;
        int lo = 0, hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            uint k = arr[mid].Key;
            if (k < key) lo = mid + 1;
            else if (k > key) hi = mid;
            else return mid;
        }
        return ~lo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int FindTombstoneIndex(uint key)
    {
        var arr = tombstones;
        if (arr is null || tombstoneCount == 0) return ~0;
        int lo = 0, hi = tombstoneCount;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            uint k = arr[mid];
            if (k < key) lo = mid + 1;
            else if (k > key) hi = mid;
            else return mid;
        }
        return ~lo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool HasOwnOrTombstone(uint key) => FindOwnIndex(key) >= 0 || FindTombstoneIndex(key) >= 0;

    /// <summary>Checks only this table's own sorted entries without walking <see cref="Parent"/> (<c>0x1424d66d0</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetOwn(uint key, out int value)
    {
        int idx = FindOwnIndex(key);
        if (idx >= 0)
        {
            value = entries[idx].Value;
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>1:1 port of <c>StatsMap::GetStat</c> (<c>0x1424d6510</c>): own sorted vector → parent delegation → 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetStat(uint key) => TryGetValue(key, out int v) ? v : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetOrDefault(uint key) => TryGetValue(key, out int v) ? v : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetValueOrDefault(uint key, int fallback = 0) => TryGetValue(key, out int v) ? v : fallback;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(uint key, out int value)
    {
        int idx = FindOwnIndex(key);
        if (idx >= 0)
        {
            value = entries[idx].Value;
            return true;
        }
        if (tombstoneCount > 0 && FindTombstoneIndex(key) >= 0)
        {
            value = 0;
            return false;
        }
        if (parent is { } p) return p.TryGetValue(key, out value);
        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(uint key) => TryGetValue(key, out _);

    public int this[uint key] => TryGetValue(key, out int v) ? v : throw new KeyNotFoundException($"Stat {key} not found.");

    // ---- Native sorted mutations + listener notification (0x1424d65c0 / 0x1424d67d0) ----

    /// <summary>1:1 port of <c>StatsMap::SetStat</c> (<c>0x1424d65c0</c>): binary search insert/update + notify.</summary>
    public bool SetStat(uint key, int value, bool notify = true)
    {
        ThrowIfFrozen();
        RemoveTombstone(key);
        int idx = FindOwnIndex(key);
        if (idx >= 0)
        {
            if (entries[idx].Value == value) return false;
            entries[idx] = new Entry(key, value);
        }
        else
        {
            int insertAt = ~idx;
            EnsureCapacity(count + 1);
            if (insertAt < count)
                Array.Copy(entries, insertAt, entries, insertAt + 1, count - insertAt);
            entries[insertAt] = new Entry(key, value);
            count++;
        }
        if (notify) NotifyStatChanged(key);
        return true;
    }

    /// <summary>Adds <paramref name="delta"/> (clamped to int32) to this table's own entry for <paramref name="key"/>.</summary>
    public void AddOwnStat(uint key, int delta, bool notify = true)
    {
        if (delta == 0) return;
        int current = TryGetOwn(key, out int cur) ? cur : 0;
        long next = (long)current + delta;
        int clamped = (int)Math.Clamp(next, int.MinValue, int.MaxValue);
        if (clamped == 0) RemoveOwnStat(key, notify);
        else SetStat(key, clamped, notify);
    }

    /// <summary>Removes <paramref name="key"/> from own entries. If <paramref name="tombstoneParent"/> is true and a parent exists, masks the parent value.</summary>
    public bool RemoveOwnStat(uint key, bool notify = true, bool tombstoneParent = false)
    {
        ThrowIfFrozen();
        bool changed = false;
        int idx = FindOwnIndex(key);
        if (idx >= 0)
        {
            int last = count - 1;
            if (idx < last)
                Array.Copy(entries, idx + 1, entries, idx, last - idx);
            entries[last] = default;
            count = last;
            changed = true;
        }
        if (tombstoneParent && parent is not null)
        {
            if (AddTombstone(key)) changed = true;
        }
        if (changed && notify) NotifyStatChanged(key);
        return changed;
    }

    /// <summary>Replaces all own entries from a pre-sorted array and notifies listeners of all changed keys.</summary>
    public void ReplaceOwnSorted(ReadOnlySpan<Entry> sorted, List<uint>? changedKeysOut = null, bool notify = true)
    {
        ThrowIfFrozen();
        tombstoneCount = 0;

        if (changedKeysOut is not null || (notify && listeners is { Count: > 0 }))
        {
            var diff = changedKeysOut ?? [];
            if (changedKeysOut is not null) diff.Clear();
            DiffSortedSpans(entries.AsSpan(0, count), sorted, diff);

            CopySortedIntoOwn(sorted);
            if (notify && diff.Count > 0)
                NotifyStatsBatchChanged(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(diff));
            return;
        }

        CopySortedIntoOwn(sorted);
    }

    public void Clear(bool notify = false)
    {
        ThrowIfFrozen();
        if (count == 0 && tombstoneCount == 0) return;
        if (notify && listeners is { Count: > 0 })
        {
            var removed = new uint[count];
            for (int i = 0; i < count; i++) removed[i] = entries[i].Key;
            count = 0;
            tombstoneCount = 0;
            NotifyStatsBatchChanged(removed);
            return;
        }
        count = 0;
        tombstoneCount = 0;
    }

    /// <summary>Freezes this instance in place (zero-copy) so it can be shared immutably across frames/skills.</summary>
    public StatsMap Freeze()
    {
        isReadOnly = true;
        return this;
    }

    public StatsMap WithParent(StatsMap? newParent) =>
        ReferenceEquals(parent, newParent) ? this : new StatsMap(entries, count, newParent, isReadOnly: true);

    public void CopyTo(Dictionary<uint, int> destination)
    {
        parent?.CopyTo(destination);
        if (tombstoneCount > 0 && tombstones is not null)
            for (int i = 0; i < tombstoneCount; i++) destination.Remove(tombstones[i]);
        for (int i = 0; i < count; i++)
            destination[entries[i].Key] = entries[i].Value;
    }

    // ---- Native listener propagation (0x1424d67d0) & child shadow pruning (0x1424d66d0) ----

    public void AddListener(IStatsListener listener)
    {
        listeners ??= [];
        for (int i = 0; i < listeners.Count; i++)
            if (ReferenceEquals(listeners[i], listener)) return;
        listeners.Add(listener);
    }

    public void RemoveListener(IStatsListener listener)
    {
        if (listeners is null) return;
        for (int i = 0; i < listeners.Count; i++)
        {
            if (!ReferenceEquals(listeners[i], listener)) continue;
            if (notifyDepth > 0)
            {
                listeners[i] = null;
                hasNullListeners = true;
            }
            else
            {
                listeners.RemoveAt(i);
            }
            return;
        }
    }

    public void NotifyStatChanged(uint statId)
    {
        if (listeners is null || listeners.Count == 0) return;
        notifyDepth++;
        try
        {
            int n = listeners.Count;
            for (int i = 0; i < n; i++)
                listeners[i]?.OnStatChanged(this, statId);
        }
        finally
        {
            EndNotify();
        }
    }

    public void NotifyStatsBatchChanged(ReadOnlySpan<uint> changedKeys)
    {
        if (changedKeys.Length == 0 || listeners is null || listeners.Count == 0) return;
        notifyDepth++;
        try
        {
            int n = listeners.Count;
            for (int i = 0; i < n; i++)
                listeners[i]?.OnStatsBatchChanged(this, changedKeys);
        }
        finally
        {
            EndNotify();
        }
    }

    void EndNotify()
    {
        notifyDepth--;
        if (notifyDepth == 0 && hasNullListeners && listeners is not null)
        {
            int write = 0;
            int n = listeners.Count;
            for (int i = 0; i < n; i++)
            {
                var l = listeners[i];
                if (l is null) continue;
                if (write != i) listeners[write] = l;
                write++;
            }
            if (write < n) listeners.RemoveRange(write, n - write);
            hasNullListeners = false;
        }
    }

    /// <summary>
    /// 1:1 port of <c>0x1424d66d0</c>: when parent changes <paramref name="statId"/>, if this child locally shadows
    /// <paramref name="statId"/> (override or tombstone), stop propagating immediately!
    /// </summary>
    void IStatsListener.OnStatChanged(StatsMap source, uint statId)
    {
        if (HasOwnOrTombstone(statId)) return;
        NotifyStatChanged(statId);
    }

    void IStatsListener.OnStatsBatchChanged(StatsMap source, ReadOnlySpan<uint> changedKeys)
    {
        if (listeners is null || listeners.Count == 0) return;
        if (count == 0 && tombstoneCount == 0)
        {
            NotifyStatsBatchChanged(changedKeys);
            return;
        }
        // Filter out locally shadowed keys (0x1424d66d0 batch equivalent).
        uint[]? unshadowed = null;
        int n = 0;
        for (int i = 0; i < changedKeys.Length; i++)
        {
            uint k = changedKeys[i];
            if (HasOwnOrTombstone(k)) continue;
            unshadowed ??= new uint[changedKeys.Length];
            unshadowed[n++] = k;
        }
        if (n > 0)
            NotifyStatsBatchChanged(unshadowed.AsSpan(0, n));
    }

    // ---- Static factories, merge & diff utilities ----

    public static StatsMap FromSorted(ReadOnlySpan<(uint Key, int Value)> sorted, StatsMap? parent = null)
    {
        if (sorted.Length == 0) return parent is null ? Empty : new StatsMap([], 0, parent, isReadOnly: true);
        var arr = new Entry[sorted.Length];
        for (int i = 0; i < sorted.Length; i++) arr[i] = new Entry(sorted[i].Key, sorted[i].Value);
        return new StatsMap(arr, arr.Length, parent, isReadOnly: true);
    }

    public static StatsMap From(IReadOnlyDictionary<uint, int> map, StatsMap? parent = null)
    {
        if (map is StatsMap sm && sm.IsFrozen && sm.tombstoneCount == 0) return sm.WithParent(parent);
        if (map.Count == 0) return parent is null ? Empty : new StatsMap([], 0, parent, isReadOnly: true);
        var arr = new Entry[map.Count];
        int i = 0;
        foreach (var (k, v) in map) arr[i++] = new Entry(k, v);
        Array.Sort(arr, static (a, b) => a.Key.CompareTo(b.Key));
        return new StatsMap(arr, arr.Length, parent, isReadOnly: true);
    }

    /// <summary>Produces a new frozen sorted <see cref="StatsMap"/> applying <paramref name="updates"/> (null removes key)
    /// via a single O(N + M log M) linear merge.</summary>
    public StatsMap WithUpdates(List<(uint Key, int? Value)> updates)
    {
        if (updates.Count == 0) return this;
        if (updates.Count > 1)
            updates.Sort(static (a, b) => a.Key.CompareTo(b.Key));
        var old = entries;
        int oldLen = count;
        int cap = oldLen + updates.Count;
        var dst = new Entry[cap];
        int oi = 0, ui = 0, wi = 0;
        while (oi < oldLen && ui < updates.Count)
        {
            uint ok = old[oi].Key;
            uint uk = updates[ui].Key;
            if (ok < uk)
            {
                dst[wi++] = old[oi++];
            }
            else if (ok > uk)
            {
                if (updates[ui].Value is int uv) dst[wi++] = new Entry(uk, uv);
                ui++;
            }
            else
            {
                if (updates[ui].Value is int uv) dst[wi++] = new Entry(uk, uv);
                oi++;
                ui++;
            }
        }
        if (oi < oldLen)
        {
            int rem = oldLen - oi;
            Array.Copy(old, oi, dst, wi, rem);
            wi += rem;
        }
        while (ui < updates.Count)
        {
            if (updates[ui].Value is int uv) dst[wi++] = new Entry(updates[ui].Key, uv);
            ui++;
        }
        if (wi == 0) return parent is null ? Empty : new StatsMap([], 0, parent, isReadOnly: true);
        // The immutable map exposes only count entries. Avoid copying the entire table
        // again for a value replacement, while releasing excess storage after mass removal.
        if (wi < dst.Length / 2) Array.Resize(ref dst, wi);
        return new StatsMap(dst, wi, parent, isReadOnly: true);
    }

    /// <summary>Merges a sorted parent <see cref="StatsMap"/> and sorted local overrides/tombstones in O(P + O) into ascending wire pairs.</summary>
    public static (uint Key, int Value)[] MergeSorted(StatsMap parent, ReadOnlySpan<(uint Key, int? Value)> sortedOverrides)
    {
        var p = parent.OwnSpan;
        var merged = new (uint Key, int Value)[p.Length + sortedOverrides.Length];
        int i = 0, j = 0, n = 0;
        while (i < p.Length && j < sortedOverrides.Length)
        {
            uint pk = p[i].Key, ok = sortedOverrides[j].Key;
            if (pk < ok)
            {
                merged[n++] = (pk, p[i].Value);
                i++;
            }
            else if (ok < pk)
            {
                if (sortedOverrides[j].Value is int ov) merged[n++] = (ok, ov);
                j++;
            }
            else
            {
                if (sortedOverrides[j].Value is int ov) merged[n++] = (ok, ov);
                i++;
                j++;
            }
        }
        while (i < p.Length)
        {
            merged[n++] = (p[i].Key, p[i].Value);
            i++;
        }
        while (j < sortedOverrides.Length)
        {
            if (sortedOverrides[j].Value is int ov) merged[n++] = (sortedOverrides[j].Key, ov);
            j++;
        }
        return n == merged.Length ? merged : merged[..n];
    }

    /// <summary>Computes sorted changed keys between two sorted <see cref="StatsMap"/> tables in O(A + B) with zero allocations.</summary>
    public static void DiffKeys(StatsMap a, StatsMap b, List<uint> changed)
    {
        changed.Clear();
        DiffSortedSpans(a.OwnSpan, b.OwnSpan, changed);
    }

    public static void DiffSortedSpans(ReadOnlySpan<Entry> sa, ReadOnlySpan<Entry> sb, List<uint> changed)
    {
        int i = 0, j = 0;
        while (i < sa.Length && j < sb.Length)
        {
            uint ka = sa[i].Key, kb = sb[j].Key;
            if (ka < kb) { changed.Add(ka); i++; }
            else if (kb < ka) { changed.Add(kb); j++; }
            else
            {
                if (sa[i].Value != sb[j].Value) changed.Add(ka);
                i++;
                j++;
            }
        }
        while (i < sa.Length) changed.Add(sa[i++].Key);
        while (j < sb.Length) changed.Add(sb[j++].Key);
    }

    /// <summary>Returns true if two ascending-sorted key lists share any key in O(min(|A|, |B|)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IntersectsSorted(ReadOnlySpan<uint> sortedA, ReadOnlySpan<uint> sortedB)
    {
        int i = 0, j = 0;
        while (i < sortedA.Length && j < sortedB.Length)
        {
            uint a = sortedA[i], b = sortedB[j];
            if (a == b) return true;
            if (a < b) i++;
            else j++;
        }
        return false;
    }

    /// <summary>
    /// Native <c>0x1424d66d0</c> child-override pruning check: returns true if any key in ascending
    /// <paramref name="changedKeys"/> is NOT locally shadowed in ascending <paramref name="sortedOverrides"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AnyUnshadowed(ReadOnlySpan<uint> changedKeys, ReadOnlySpan<(uint Key, int? Value)> sortedOverrides)
    {
        int i = 0, j = 0;
        while (i < changedKeys.Length)
        {
            uint ck = changedKeys[i];
            while (j < sortedOverrides.Length && sortedOverrides[j].Key < ck) j++;
            if (j >= sortedOverrides.Length || sortedOverrides[j].Key != ck) return true;
            i++;
        }
        return false;
    }

    // ---- Internal helpers ----

    void CopySortedIntoOwn(ReadOnlySpan<Entry> sorted)
    {
        EnsureCapacity(sorted.Length);
        sorted.CopyTo(entries);
        count = sorted.Length;
    }

    void EnsureCapacity(int needed)
    {
        if (entries.Length >= needed) return;
        int next = entries.Length == 0 ? Math.Max(8, needed) : Math.Max(needed, entries.Length * 2);
        Array.Resize(ref entries, next);
    }

    bool AddTombstone(uint key)
    {
        int idx = FindTombstoneIndex(key);
        if (idx >= 0) return false;
        int insertAt = ~idx;
        if (tombstones is null)
            tombstones = new uint[4];
        else if (tombstoneCount == tombstones.Length)
            Array.Resize(ref tombstones, tombstones.Length * 2);
        if (insertAt < tombstoneCount)
            Array.Copy(tombstones, insertAt, tombstones, insertAt + 1, tombstoneCount - insertAt);
        tombstones[insertAt] = key;
        tombstoneCount++;
        return true;
    }

    void RemoveTombstone(uint key)
    {
        if (tombstoneCount == 0) return;
        int idx = FindTombstoneIndex(key);
        if (idx < 0) return;
        int last = tombstoneCount - 1;
        if (idx < last)
            Array.Copy(tombstones!, idx + 1, tombstones!, idx, last - idx);
        tombstoneCount = last;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ThrowIfFrozen()
    {
        if (isReadOnly) throw new InvalidOperationException("Cannot mutate a frozen StatsMap.");
    }

    // ---- IReadOnlyDictionary enumeration ----

    public IEnumerable<uint> Keys
    {
        get
        {
            for (int i = 0; i < count; i++) yield return entries[i].Key;
            if (parent is not null)
                foreach (uint k in parent.Keys)
                    if (!HasOwnOrTombstone(k)) yield return k;
        }
    }

    public IEnumerable<int> Values
    {
        get
        {
            for (int i = 0; i < count; i++) yield return entries[i].Value;
            if (parent is not null)
                foreach (var kv in parent)
                    if (!HasOwnOrTombstone(kv.Key)) yield return kv.Value;
        }
    }

    public Enumerator GetEnumerator() => new(entries, count);
    IEnumerator<KeyValuePair<uint, int>> IEnumerable<KeyValuePair<uint, int>>.GetEnumerator() =>
        parent is null ? new Enumerator(entries, count) : EnumerateWithParent();
    IEnumerator IEnumerable.GetEnumerator() =>
        parent is null ? new Enumerator(entries, count) : EnumerateWithParent();

    IEnumerator<KeyValuePair<uint, int>> EnumerateWithParent()
    {
        for (int i = 0; i < count; i++) yield return new(entries[i].Key, entries[i].Value);
        if (parent is not null)
            foreach (var kv in parent)
                if (!HasOwnOrTombstone(kv.Key)) yield return kv;
    }

    public struct Enumerator(Entry[] entries, int count) : IEnumerator<KeyValuePair<uint, int>>
    {
        int index = -1;
        public KeyValuePair<uint, int> Current => new(entries[index].Key, entries[index].Value);
        object IEnumerator.Current => Current;
        public bool MoveNext() => ++index < count;
        public void Reset() => index = -1;
        public void Dispose() { }
    }
}

/// <summary>
/// Mutable stat view abstraction used by <see cref="StatGraph.StatView"/>, <see cref="StatsScratchMap"/>, and
/// <see cref="StatsOverlay"/> so stat calculation code runs uniformly on graph rules, off-frame snapshots, and
/// parented skill overlays with zero redundant copying.
/// </summary>
public abstract class StatMap : IDictionary<uint, int>, IReadOnlyDictionary<uint, int>
{
    public abstract bool TryGetValue(uint id, [MaybeNullWhen(false)] out int value);
    protected abstract void Set(uint id, int value);
    public abstract bool Remove(uint id);
    protected abstract List<KeyValuePair<uint, int>> Pairs();

    public int GetValueOrDefault(uint id) => TryGetValue(id, out int value) ? value : 0;
    public int GetValueOrDefault(uint id, int fallback) => TryGetValue(id, out int value) ? value : fallback;
    public bool ContainsKey(uint id) => TryGetValue(id, out _);

    public int this[uint id]
    {
        get => TryGetValue(id, out int value) ? value : throw new KeyNotFoundException($"stat {id}");
        set => Set(id, value);
    }

    public void Add(uint id, int value)
    {
        if (ContainsKey(id)) throw new ArgumentException($"stat {id} is already present");
        Set(id, value);
    }

    public bool TryAdd(uint id, int value)
    {
        if (ContainsKey(id)) return false;
        Set(id, value);
        return true;
    }

    public int Count => Pairs().Count;
    public ICollection<uint> Keys => Pairs().Select(p => p.Key).ToList();
    public ICollection<int> Values => Pairs().Select(p => p.Value).ToList();
    IEnumerable<uint> IReadOnlyDictionary<uint, int>.Keys => Keys;
    IEnumerable<int> IReadOnlyDictionary<uint, int>.Values => Values;
    public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() => Pairs().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public bool IsReadOnly => false;
    public void Add(KeyValuePair<uint, int> item) => Add(item.Key, item.Value);
    public void Clear() { foreach (var (id, _) in Pairs()) Remove(id); }
    public bool Contains(KeyValuePair<uint, int> item) => TryGetValue(item.Key, out int v) && v == item.Value;
    public void CopyTo(KeyValuePair<uint, int>[] array, int index) { foreach (var p in Pairs()) array[index++] = p; }
    public bool Remove(KeyValuePair<uint, int> item) => Contains(item) && Remove(item.Key);
}

/// <summary>A <see cref="StatMap"/> backed by a mutable <see cref="Dictionary{TKey, TValue}"/> (for off-frame/snapshot rules).</summary>
public sealed class StatsScratchMap(Dictionary<uint, int> stats) : StatMap
{
    public StatsScratchMap() : this([]) { }
    public Dictionary<uint, int> Stats => stats;
    public override bool TryGetValue(uint id, [MaybeNullWhen(false)] out int value) => stats.TryGetValue(id, out value);
    protected override void Set(uint id, int value) => stats[id] = value;
    public override bool Remove(uint id) => stats.Remove(id);
    protected override List<KeyValuePair<uint, int>> Pairs() => [.. stats];
}

/// <summary>
/// Read-tracking wrapper over a <see cref="StatsMap"/> / <see cref="IReadOnlyDictionary{TKey, TValue}"/> recording
/// every read stat ID into a caller-supplied <see cref="HashSet{T}"/> for exact incremental invalidation.
/// </summary>
public sealed class StatsReadView : IReadOnlyDictionary<uint, int>
{
    IReadOnlyDictionary<uint, int> inner = StatsMap.Empty;
    HashSet<uint> reads = null!;
    public IReadOnlyDictionary<uint, int> Inner => inner;
    public bool ReadsAll;
    public bool AnyRead;

    public void Reset(IReadOnlyDictionary<uint, int> source, HashSet<uint> readSet)
    {
        inner = source;
        reads = readSet;
        ReadsAll = false;
        AnyRead = false;
    }

    public int this[uint key]
    {
        get { AnyRead = true; reads.Add(key); return inner[key]; }
    }

    public bool TryGetValue(uint key, [MaybeNullWhen(false)] out int value)
    {
        AnyRead = true;
        reads.Add(key);
        return inner.TryGetValue(key, out value);
    }

    public bool ContainsKey(uint key)
    {
        AnyRead = true;
        reads.Add(key);
        return inner.ContainsKey(key);
    }

    public int Count { get { ReadsAll = true; AnyRead = true; return inner.Count; } }
    public IEnumerable<uint> Keys { get { ReadsAll = true; AnyRead = true; return inner.Keys; } }
    public IEnumerable<int> Values { get { ReadsAll = true; AnyRead = true; return inner.Values; } }
    public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() { ReadsAll = true; AnyRead = true; return inner.GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Parented <see cref="StatMap"/> overlay over an immutable <see cref="StatsMap"/> or read-only dictionary: stores
/// only local overrides/tombstones (never cloning the 400+ parent entries) and optionally tracks every parent stat ID read.
/// </summary>
public sealed class StatsOverlay : StatMap
{
    IReadOnlyDictionary<uint, int> parent = StatsMap.Empty;
    readonly Dictionary<uint, int?> overrides;
    HashSet<uint>? readKeys;
    public bool ReadsAll;

    public StatsOverlay(int initialCapacity = 64) => overrides = new(initialCapacity);

    public StatsOverlay(IReadOnlyDictionary<uint, int> parent, int initialCapacity = 32)
    {
        this.parent = parent;
        overrides = new(initialCapacity);
    }

    public void Reset(StatsMap baseStats, HashSet<uint>? reads = null)
    {
        parent = baseStats;
        overrides.Clear();
        readKeys = reads;
        ReadsAll = false;
    }

    public override bool TryGetValue(uint id, [MaybeNullWhen(false)] out int value)
    {
        if (overrides.TryGetValue(id, out int? own))
        {
            if (own.HasValue) { value = own.Value; return true; }
            value = 0;
            return false;
        }
        readKeys?.Add(id);
        return parent.TryGetValue(id, out value);
    }

    protected override void Set(uint id, int value) => overrides[id] = value;

    public override bool Remove(uint id)
    {
        bool had = ContainsKey(id);
        overrides[id] = null;
        return had;
    }

    protected override List<KeyValuePair<uint, int>> Pairs()
    {
        ReadsAll = true;
        if (parent is StatsMap sm)
        {
            var span = sm.OwnSpan;
            var list = new List<KeyValuePair<uint, int>>(span.Length + overrides.Count);
            if (sm.Parent is null)
            {
                for (int i = 0; i < span.Length; i++)
                {
                    uint k = span[i].Key;
                    if (!overrides.ContainsKey(k)) list.Add(new(k, span[i].Value));
                }
            }
            else
            {
                foreach (var kv in sm)
                    if (!overrides.ContainsKey(kv.Key)) list.Add(kv);
            }
            foreach (var (k, v) in overrides)
                if (v.HasValue) list.Add(new(k, v.Value));
            return list;
        }
        var res = new List<KeyValuePair<uint, int>>(parent.Count + overrides.Count);
        foreach (var kv in parent)
            if (!overrides.ContainsKey(kv.Key)) res.Add(kv);
        foreach (var (k, v) in overrides)
            if (v.HasValue) res.Add(new(k, v.Value));
        return res;
    }

    public (uint Key, int? Value)[] CaptureSortedOverrides()
    {
        if (overrides.Count == 0) return [];
        var arr = new (uint Key, int? Value)[overrides.Count];
        int i = 0;
        foreach (var (k, v) in overrides) arr[i++] = (k, v);
        if (arr.Length > 1) Array.Sort(arr, static (a, b) => a.Key.CompareTo(b.Key));
        return arr;
    }

    /// <summary>Returns an immutable read-only view detached from any reusable <see cref="StatsReadView"/> wrapper.</summary>
    public IReadOnlyDictionary<uint, int> Freeze()
    {
        var immutableParent = parent is StatsReadView tracked ? tracked.Inner : parent;
        if (overrides.Count == 0) return immutableParent;
        if (ReferenceEquals(immutableParent, parent)) return this;
        return new FrozenOverlay(immutableParent, overrides);
    }

    sealed class FrozenOverlay(IReadOnlyDictionary<uint, int> parent, Dictionary<uint, int?> overrides) : IReadOnlyDictionary<uint, int>
    {
        public int this[uint key] => TryGetValue(key, out int v) ? v : throw new KeyNotFoundException($"stat {key}");
        public bool TryGetValue(uint key, [MaybeNullWhen(false)] out int value)
        {
            if (overrides.TryGetValue(key, out int? own))
            {
                if (own.HasValue) { value = own.Value; return true; }
                value = 0;
                return false;
            }
            return parent.TryGetValue(key, out value);
        }
        public bool ContainsKey(uint key) => TryGetValue(key, out _);
        public int Count => Entries().Count;
        public IEnumerable<uint> Keys => Entries().Select(static p => p.Key);
        public IEnumerable<int> Values => Entries().Select(static p => p.Value);
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() => Entries().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        List<KeyValuePair<uint, int>> Entries()
        {
            var list = new List<KeyValuePair<uint, int>>(parent.Count + overrides.Count);
            foreach (var kv in parent)
                if (!overrides.ContainsKey(kv.Key)) list.Add(kv);
            foreach (var (k, v) in overrides)
                if (v.HasValue) list.Add(new(k, v.Value));
            return list;
        }
    }
}

/// <summary>
/// Lazy parented wire stat list mirroring PoE's native <c>ActiveSkillInstance</c> (<c>0x141eedc30</c>,
/// <c>0x1424d66d0</c>): holds only a pointer to the immutable parent <see cref="StatsMap"/> and this skill's small
/// sorted local overrides array (24 bytes total). Avoids allocating and merging 450-entry arrays on stat-only frames
/// so <c>SkillStatDeltas</c> emits sparse <c>0x01b4</c> packets in O(|changedKeys|) with zero full-list scans.
/// Materializes lazily only if full enumeration is requested (e.g. a full <c>0x02bc</c> skill list send).
/// </summary>
public sealed class ParentedSkillStatList(StatsMap parent, (uint Key, int? Value)[] sortedOverrides) : IReadOnlyList<(uint Key, int Value)>
{
    public readonly StatsMap Parent = parent;
    public readonly (uint Key, int? Value)[] SortedOverrides = sortedOverrides;
    (uint Key, int Value)[]? materialized;

    public (uint Key, int Value)[] Materialize() =>
        materialized ??= StatsMap.MergeSorted(Parent, SortedOverrides);

    /// <summary>Checks whether <paramref name="key"/> is locally shadowed by <see cref="SortedOverrides"/> (<c>0x1424d66d0</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Shadows(uint key)
    {
        var arr = SortedOverrides;
        int lo = 0, hi = arr.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            uint k = arr[mid].Key;
            if (k < key) lo = mid + 1;
            else if (k > key) hi = mid;
            else return true;
        }
        return false;
    }

    public int Count => Materialize().Length;
    public (uint Key, int Value) this[int index] => Materialize()[index];
    public IEnumerator<(uint Key, int Value)> GetEnumerator() => ((IEnumerable<(uint Key, int Value)>)Materialize()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => Materialize().GetEnumerator();
}
