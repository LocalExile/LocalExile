using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// An area's awake monsters, by id: the area's frame owns them (Debug builds check that only it adds or removes one). A
/// monster put here has its stat changes listed for the world's Stats phase (<see cref="TakeMarked"/>), so the phase steps
/// only the monsters a change marked, never all of them.
/// </summary>
public sealed class MonsterTable(GameArea area) : SortedDictionary<uint, SpawnedMonster>,
    IDictionary<uint, SpawnedMonster>, ICollection<KeyValuePair<uint, SpawnedMonster>>,
    IReadOnlyDictionary<uint, SpawnedMonster>, IEnumerable<KeyValuePair<uint, SpawnedMonster>>
{
    static readonly IComparer<KeyValuePair<uint, SpawnedMonster>> KeyOrder =
        Comparer<KeyValuePair<uint, SpawnedMonster>>.Create(static (a, b) => a.Key.CompareTo(b.Key));

    readonly ConcurrentDictionary<SpawnedMonster, byte> marked = new(ReferenceEqualityComparer.Instance);
    // O(1) lookup backing + lazily sorted dense array for zero-alloc ascending-id iteration (avoiding SortedDictionary's
    // per-foreach Stack<Node> allocation and O(log N) tree traversal on hot paths while keeping SortedDictionary binary compat).
    readonly Dictionary<uint, SpawnedMonster> fast = [];
    // Single volatile snapshot reference: null means dirty; publish-on-write guarantees acquire/release visibility.
    KeyValuePair<uint, SpawnedMonster>[]? sorted = [];

    internal KeyValuePair<uint, SpawnedMonster>[] EnsureSorted()
    {
        var cached = Volatile.Read(ref sorted);
        if (cached is not null) return cached;
        int n = fast.Count;
        if (n == 0) { Volatile.Write(ref sorted, []); return []; }
        var arr = new KeyValuePair<uint, SpawnedMonster>[n];
        int i = 0;
        foreach (var kv in fast) arr[i++] = kv;
        Array.Sort(arr, KeyOrder);
        Volatile.Write(ref sorted, arr);
        return arr;
    }

    public new int Count => fast.Count;
    public new bool ContainsKey(uint id) => fast.ContainsKey(id);
    public new bool TryGetValue(uint id, [MaybeNullWhen(false)] out SpawnedMonster value) => fast.TryGetValue(id, out value);
    public SpawnedMonster? GetValueOrDefault(uint id) => fast.GetValueOrDefault(id);

    // Adding, replacing or removing a body changes which monsters are alive, so the living-monster cache
    // (GameArea.SyncLivingMonsters) must rebuild even when the table's count comes back to the same value.
    public new SpawnedMonster this[uint id]
    {
        get => fast[id];
        set
        {
            area.AssertOwner();
            if (fast.TryGetValue(id, out var previous) && ReferenceEquals(previous, value)) previous = null;
            if (previous is not null) Detach(id, previous, replaced: true);
            fast[id] = value;
            base[id] = value;
            Volatile.Write(ref sorted, null);
            Join(id, value);
            area.MonstersVersion++;
            previous?.OnLeftArea(area, id);
        }
    }

    public new void Add(uint id, SpawnedMonster monster)
    {
        area.AssertOwner();
        fast.Add(id, monster);
        base.Add(id, monster);
        Volatile.Write(ref sorted, null);
        Join(id, monster);
        area.MonstersVersion++;
    }

    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        if (fast.ContainsKey(id)) return false;
        Add(id, monster);
        return true;
    }

    public new bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, out SpawnedMonster monster)
    {
        area.AssertOwner();
        if (!fast.Remove(id, out monster!)) return false;
        base.Remove(id);
        Volatile.Write(ref sorted, null);
        Detach(id, monster);
        area.Grid.Remove(new(id));
        area.MonstersVersion++;
        monster.OnLeftArea(area, id);
        return true;
    }

    public new void Clear()
    {
        area.AssertOwner();
        var departing = EnsureSorted();
        for (int i = 0; i < departing.Length; i++)
        {
            var (id, monster) = departing[i];
            Detach(id, monster);
            area.Grid.Remove(new(id));
        }
        fast.Clear();
        base.Clear();
        Volatile.Write(ref sorted, []);
        marked.Clear();
        area.MonstersVersion++;
        for (int i = 0; i < departing.Length; i++) departing[i].Value.OnLeftArea(area, departing[i].Key);
    }

    public new Enumerator GetEnumerator() => new(EnsureSorted());
    public new KeyView Keys => new(this);
    public new ValueView Values => new(this);

    SpawnedMonster IDictionary<uint, SpawnedMonster>.this[uint key] { get => this[key]; set => this[key] = value; }
    ICollection<uint> IDictionary<uint, SpawnedMonster>.Keys => base.Keys;
    ICollection<SpawnedMonster> IDictionary<uint, SpawnedMonster>.Values => base.Values;
    void IDictionary<uint, SpawnedMonster>.Add(uint key, SpawnedMonster value) => Add(key, value);
    bool IDictionary<uint, SpawnedMonster>.Remove(uint key) => Remove(key);
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.Add(KeyValuePair<uint, SpawnedMonster> item) => Add(item.Key, item.Value);
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.Clear() => Clear();
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.Contains(KeyValuePair<uint, SpawnedMonster> item) =>
        fast.TryGetValue(item.Key, out var v) && EqualityComparer<SpawnedMonster>.Default.Equals(v, item.Value);
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.Remove(KeyValuePair<uint, SpawnedMonster> item) =>
        fast.TryGetValue(item.Key, out var v) && EqualityComparer<SpawnedMonster>.Default.Equals(v, item.Value) && Remove(item.Key);
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.CopyTo(KeyValuePair<uint, SpawnedMonster>[] array, int arrayIndex) =>
        EnsureSorted().CopyTo(array, arrayIndex);
    int ICollection<KeyValuePair<uint, SpawnedMonster>>.Count => Count;
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.IsReadOnly => false;

    IEnumerable<uint> IReadOnlyDictionary<uint, SpawnedMonster>.Keys => Keys;
    IEnumerable<SpawnedMonster> IReadOnlyDictionary<uint, SpawnedMonster>.Values => Values;
    IEnumerator<KeyValuePair<uint, SpawnedMonster>> IEnumerable<KeyValuePair<uint, SpawnedMonster>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public new struct Enumerator(KeyValuePair<uint, SpawnedMonster>[] entries) : IEnumerator<KeyValuePair<uint, SpawnedMonster>>
    {
        int index = -1;
        public KeyValuePair<uint, SpawnedMonster> Current => (uint)index < (uint)entries.Length ? entries[index] : default;
        object IEnumerator.Current => Current;
        public bool MoveNext() => ++index < entries.Length;
        public void Reset() => index = -1;
        public readonly void Dispose() { }
    }

    public readonly struct KeyView(MonsterTable owner) : ICollection<uint>, IReadOnlyCollection<uint>
    {
        public int Count => owner.Count;
        bool ICollection<uint>.IsReadOnly => true;
        public bool Contains(uint key) => owner.ContainsKey(key);
        public void CopyTo(uint[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            var entries = owner.EnsureSorted();
            if ((uint)arrayIndex > (uint)array.Length || array.Length - arrayIndex < entries.Length)
                throw new ArgumentOutOfRangeException(nameof(arrayIndex));
            for (int i = 0; i < entries.Length; i++) array[arrayIndex + i] = entries[i].Key;
        }
        void ICollection<uint>.Add(uint item) => throw new NotSupportedException();
        void ICollection<uint>.Clear() => throw new NotSupportedException();
        bool ICollection<uint>.Remove(uint item) => throw new NotSupportedException();
        public KeyEnumerator GetEnumerator() => new(owner.EnsureSorted());
        IEnumerator<uint> IEnumerable<uint>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public struct KeyEnumerator(KeyValuePair<uint, SpawnedMonster>[] entries) : IEnumerator<uint>
    {
        int index = -1;
        public uint Current => (uint)index < (uint)entries.Length ? entries[index].Key : default;
        object IEnumerator.Current => Current;
        public bool MoveNext() => ++index < entries.Length;
        public void Reset() => index = -1;
        public readonly void Dispose() { }
    }

    public readonly struct ValueView(MonsterTable owner) : ICollection<SpawnedMonster>, IReadOnlyCollection<SpawnedMonster>
    {
        public int Count => owner.Count;
        bool ICollection<SpawnedMonster>.IsReadOnly => true;
        public bool Contains(SpawnedMonster value)
        {
            var entries = owner.EnsureSorted();
            var cmp = EqualityComparer<SpawnedMonster>.Default;
            for (int i = 0; i < entries.Length; i++)
                if (cmp.Equals(entries[i].Value, value)) return true;
            return false;
        }
        public void CopyTo(SpawnedMonster[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            var entries = owner.EnsureSorted();
            if ((uint)arrayIndex > (uint)array.Length || array.Length - arrayIndex < entries.Length)
                throw new ArgumentOutOfRangeException(nameof(arrayIndex));
            for (int i = 0; i < entries.Length; i++) array[arrayIndex + i] = entries[i].Value;
        }
        void ICollection<SpawnedMonster>.Add(SpawnedMonster item) => throw new NotSupportedException();
        void ICollection<SpawnedMonster>.Clear() => throw new NotSupportedException();
        bool ICollection<SpawnedMonster>.Remove(SpawnedMonster item) => throw new NotSupportedException();
        public ValueEnumerator GetEnumerator() => new(owner.EnsureSorted());
        IEnumerator<SpawnedMonster> IEnumerable<SpawnedMonster>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public struct ValueEnumerator(KeyValuePair<uint, SpawnedMonster>[] entries) : IEnumerator<SpawnedMonster>
    {
        int index = -1;
        public SpawnedMonster Current => (uint)index < (uint)entries.Length ? entries[index].Value : default!;
        object IEnumerator.Current => Current;
        public bool MoveNext() => ++index < entries.Length;
        public void Reset() => index = -1;
        public readonly void Dispose() { }
    }

    void Detach(uint id, SpawnedMonster monster, bool replaced = false)
    {
        if (monster.Binding is { } current && ReferenceEquals(current.Area, area) && current.Id != id) return;
        marked.TryRemove(monster, out _);
        // A transfer can attach the body to the next area before the old table lets go.
        if (!ReferenceEquals(monster.StatsMarked, marked)) return;
        monster.StatsMarked = null;
        monster.Bind(null, replaced);
        monster.LifeChanged = null;
        monster.LifeReservedChanged = null;
    }

    // Its marks come here from now on, a monster new to the table is stepped once (its first build), and it is in the
    // area's grid at once, not only from the next movement phase.
    void Join(uint id, SpawnedMonster monster)
    {
        if (monster.Binding is not { } current || !ReferenceEquals(current.Area, area) || current.Id != id)
            monster.Bind(new(area, id));
        if (!monster.Dead) area.Grid.Set(new(id), monster.Walk.Position(area.Time), monster.StopRange);
        else area.Grid.Remove(new(id));
        monster.StatsMarked = marked;
        monster.LifeChanged = () =>
        {
            if (monster.Life == 0) monster.LastLifeEndedAt = area.Time;
            area.Life.Changed(id, monster);
        };
        monster.LifeReservedChanged = () => area.Life.Changed(id, monster, InstanceProtocol.LifeReasonClamp);
        marked.TryAdd(monster, 0);
    }

    /// <summary>The monsters whose stats a change marked since the last call, taken off the list.</summary>
    public List<SpawnedMonster> TakeMarked()
    {
        var taken = new List<SpawnedMonster>(marked.Count);
        foreach (var monster in marked.Keys)
            if (marked.TryRemove(monster, out _)) taken.Add(monster);
        return taken;
    }
}

/// <summary>Buried monsters can change without a life event or an active roster change. Writes through this type
/// advance <see cref="Version"/>; legacy writes through the restored base-typed <see cref="GameArea.DormantMonsters"/>
/// field are observed at the next read/Version, so both paths keep the same entries.</summary>
public sealed class DormantMonsterTable : SortedDictionary<uint, SpawnedMonster>,
    IDictionary<uint, SpawnedMonster>, ICollection<KeyValuePair<uint, SpawnedMonster>>,
    IReadOnlyDictionary<uint, SpawnedMonster>, IEnumerable<KeyValuePair<uint, SpawnedMonster>>
{
    static readonly IComparer<KeyValuePair<uint, SpawnedMonster>> KeyOrder =
        Comparer<KeyValuePair<uint, SpawnedMonster>>.Create(static (a, b) => a.Key.CompareTo(b.Key));

    sealed class KeyComparer : IComparer<uint>
    {
        public DormantMonsterTable? Owner;
        public int Compare(uint x, uint y) { Owner?.Remember(x, y); return x.CompareTo(y); }
    }

    readonly Dictionary<uint, SpawnedMonster> fast = [];
    KeyValuePair<uint, SpawnedMonster>[]? sorted = [];
    // Read-only lookups through the base field visit the same keys over and over. Stamped open addressing records
    // each visited key once in O(1) and clears in O(1); only more than TouchLimit distinct keys need the full compare.
    const int TouchSlots = 2048, TouchLimit = 1024;
    readonly uint[] touched = new uint[TouchSlots];
    readonly int[] touchedStamps = new int[TouchSlots];
    readonly uint[] touchedOrder = new uint[TouchLimit];
    int touchedStamp = 1;
    int touchedCount;
    int touchedOverflow;
    bool tracking = true;
    int version;

    public DormantMonsterTable() : this(new KeyComparer()) { }
    DormantMonsterTable(KeyComparer comparer) : base(comparer) { comparer.Owner = this; }

    internal KeyValuePair<uint, SpawnedMonster>[] EnsureSorted()
    {
        ObserveLegacyChanges();
        var cached = Volatile.Read(ref sorted);
        if (cached is not null) return cached;
        int n = fast.Count;
        if (n == 0) { Volatile.Write(ref sorted, []); return []; }
        var arr = new KeyValuePair<uint, SpawnedMonster>[n];
        int i = 0;
        foreach (var kv in fast) arr[i++] = kv;
        Array.Sort(arr, KeyOrder);
        Volatile.Write(ref sorted, arr);
        return arr;
    }

    public int Version { get { ObserveLegacyChanges(); return version; } }
    public new int Count { get { ObserveLegacyChanges(); return fast.Count; } }
    public new bool ContainsKey(uint id) { ObserveLegacyChanges(); return fast.ContainsKey(id); }
    public new bool TryGetValue(uint id, [MaybeNullWhen(false)] out SpawnedMonster value) { ObserveLegacyChanges(); return fast.TryGetValue(id, out value); }
    public SpawnedMonster? GetValueOrDefault(uint id) { ObserveLegacyChanges(); return fast.GetValueOrDefault(id); }

    public new SpawnedMonster this[uint id]
    {
        get { ObserveLegacyChanges(); return fast[id]; }
        set { ObserveLegacyChanges(); fast[id] = value; base[id] = value; Volatile.Write(ref sorted, null); version++; ClearTouches(); }
    }

    public new void Add(uint id, SpawnedMonster monster)
    {
        ObserveLegacyChanges(); fast.Add(id, monster); base.Add(id, monster);
        Volatile.Write(ref sorted, null); version++; ClearTouches();
    }
    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        ObserveLegacyChanges();
        if (fast.ContainsKey(id)) { ClearTouches(); return false; }
        Add(id, monster);
        return true;
    }

    public new bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, out SpawnedMonster monster)
    {
        ObserveLegacyChanges();
        if (!fast.TryGetValue(id, out monster!)) { ClearTouches(); return false; }
        fast.Remove(id); base.Remove(id);
        Volatile.Write(ref sorted, null); version++; ClearTouches();
        return true;
    }

    public new void Clear()
    {
        ObserveLegacyChanges(); fast.Clear(); base.Clear();
        Volatile.Write(ref sorted, []); version++; ClearTouches();
    }

    public new MonsterTable.Enumerator GetEnumerator()
    {
        ObserveLegacyChanges(); return new(EnsureSorted());
    }
    public new KeyView Keys { get { ObserveLegacyChanges(); return new(this); } }
    public new ValueView Values { get { ObserveLegacyChanges(); return new(this); } }

    void Remember(uint x, uint y)
    {
        if (!tracking) return;
        Remember(x); Remember(y);
    }
    void Remember(uint id)
    {
        if (!tracking || Volatile.Read(ref touchedOverflow) != 0) return;
        int stamp = Volatile.Read(ref touchedStamp);
        int slot = (int)(id * 2654435761u) & (TouchSlots - 1);
        while (Volatile.Read(ref touchedStamps[slot]) == stamp)
        {
            if (Volatile.Read(ref touched[slot]) == id) return;
            slot = (slot + 1) & (TouchSlots - 1);
        }
        int count = Volatile.Read(ref touchedCount);
        if (count >= TouchLimit) { Volatile.Write(ref touchedOverflow, 1); return; }
        Volatile.Write(ref touched[slot], id);
        Volatile.Write(ref touchedStamps[slot], stamp);
        Volatile.Write(ref touchedOrder[count], id);
        Volatile.Write(ref touchedCount, count + 1);
    }
    void ClearTouches()
    {
        Volatile.Write(ref touchedCount, 0);
        Volatile.Write(ref touchedOverflow, 0);
        int stamp = Volatile.Read(ref touchedStamp);
        if (stamp == int.MaxValue)
        {
            Array.Clear(touchedStamps);
            Volatile.Write(ref touchedStamp, 1);
        }
        else Volatile.Write(ref touchedStamp, stamp + 1);
    }

    void ObserveLegacyChanges()
    {
        if (fast.Count != base.Count) { version++; RebuildFromBase(); return; }
        if (Volatile.Read(ref touchedOverflow) != 0)
        {
            if (MatchesBase()) ClearTouches();
            else { version++; RebuildFromBase(); }
            return;
        }
        bool changed = false;
        int count = Volatile.Read(ref touchedCount);
        for (int i = 0; i < count; i++)
        {
            uint id = Volatile.Read(ref touchedOrder[i]);
            bool had = fast.TryGetValue(id, out var was);
            bool trackingBefore = tracking; tracking = false;
            bool has;
            SpawnedMonster? now;
            try { has = base.TryGetValue(id, out now); } finally { tracking = trackingBefore; }
            if (had != has || (had && !ReferenceEquals(was, now))) { changed = true; break; }
        }
        if (changed) { version++; RebuildFromBase(); }
        else ClearTouches();
    }

    bool MatchesBase()
    {
        if (fast.Count != base.Count) return false;
        bool trackingBefore = tracking; tracking = false;
        try
        {
            foreach (var entry in (SortedDictionary<uint, SpawnedMonster>)this)
                if (!fast.TryGetValue(entry.Key, out var value) || !ReferenceEquals(value, entry.Value)) return false;
            return true;
        }
        finally { tracking = trackingBefore; }
    }

    void RebuildFromBase()
    {
        fast.Clear();
        foreach (var entry in (SortedDictionary<uint, SpawnedMonster>)this) fast.Add(entry.Key, entry.Value);
        Volatile.Write(ref sorted, null);
        ClearTouches();
    }

    SpawnedMonster IDictionary<uint, SpawnedMonster>.this[uint key] { get => this[key]; set => this[key] = value; }
    ICollection<uint> IDictionary<uint, SpawnedMonster>.Keys => base.Keys;
    ICollection<SpawnedMonster> IDictionary<uint, SpawnedMonster>.Values => base.Values;
    void IDictionary<uint, SpawnedMonster>.Add(uint key, SpawnedMonster value) => Add(key, value);
    bool IDictionary<uint, SpawnedMonster>.Remove(uint key) => Remove(key);
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.Add(KeyValuePair<uint, SpawnedMonster> item) => Add(item.Key, item.Value);
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.Clear() => Clear();
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.Contains(KeyValuePair<uint, SpawnedMonster> item)
    {
        ObserveLegacyChanges();
        return fast.TryGetValue(item.Key, out var v) && EqualityComparer<SpawnedMonster>.Default.Equals(v, item.Value);
    }
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.Remove(KeyValuePair<uint, SpawnedMonster> item)
    {
        ObserveLegacyChanges();
        return fast.TryGetValue(item.Key, out var v) && EqualityComparer<SpawnedMonster>.Default.Equals(v, item.Value) && Remove(item.Key);
    }
    void ICollection<KeyValuePair<uint, SpawnedMonster>>.CopyTo(KeyValuePair<uint, SpawnedMonster>[] array, int arrayIndex) =>
        EnsureSorted().CopyTo(array, arrayIndex);
    int ICollection<KeyValuePair<uint, SpawnedMonster>>.Count => Count;
    bool ICollection<KeyValuePair<uint, SpawnedMonster>>.IsReadOnly => false;

    IEnumerable<uint> IReadOnlyDictionary<uint, SpawnedMonster>.Keys => Keys;
    IEnumerable<SpawnedMonster> IReadOnlyDictionary<uint, SpawnedMonster>.Values => Values;
    IEnumerator<KeyValuePair<uint, SpawnedMonster>> IEnumerable<KeyValuePair<uint, SpawnedMonster>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public readonly struct KeyView(DormantMonsterTable owner) : ICollection<uint>, IReadOnlyCollection<uint>
    {
        public int Count => owner.Count;
        bool ICollection<uint>.IsReadOnly => true;
        public bool Contains(uint key) => owner.ContainsKey(key);
        public void CopyTo(uint[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            var entries = owner.EnsureSorted();
            if ((uint)arrayIndex > (uint)array.Length || array.Length - arrayIndex < entries.Length)
                throw new ArgumentOutOfRangeException(nameof(arrayIndex));
            for (int i = 0; i < entries.Length; i++) array[arrayIndex + i] = entries[i].Key;
        }
        void ICollection<uint>.Add(uint item) => throw new NotSupportedException();
        void ICollection<uint>.Clear() => throw new NotSupportedException();
        bool ICollection<uint>.Remove(uint item) => throw new NotSupportedException();
        public MonsterTable.KeyEnumerator GetEnumerator() => new(owner.EnsureSorted());
        IEnumerator<uint> IEnumerable<uint>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public readonly struct ValueView(DormantMonsterTable owner) : ICollection<SpawnedMonster>, IReadOnlyCollection<SpawnedMonster>
    {
        public int Count => owner.Count;
        bool ICollection<SpawnedMonster>.IsReadOnly => true;
        public bool Contains(SpawnedMonster value)
        {
            var entries = owner.EnsureSorted();
            var cmp = EqualityComparer<SpawnedMonster>.Default;
            for (int i = 0; i < entries.Length; i++)
                if (cmp.Equals(entries[i].Value, value)) return true;
            return false;
        }
        public void CopyTo(SpawnedMonster[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            var entries = owner.EnsureSorted();
            if ((uint)arrayIndex > (uint)array.Length || array.Length - arrayIndex < entries.Length)
                throw new ArgumentOutOfRangeException(nameof(arrayIndex));
            for (int i = 0; i < entries.Length; i++) array[arrayIndex + i] = entries[i].Value;
        }
        void ICollection<SpawnedMonster>.Add(SpawnedMonster item) => throw new NotSupportedException();
        void ICollection<SpawnedMonster>.Clear() => throw new NotSupportedException();
        bool ICollection<SpawnedMonster>.Remove(SpawnedMonster item) => throw new NotSupportedException();
        public MonsterTable.ValueEnumerator GetEnumerator() => new(owner.EnsureSorted());
        IEnumerator<SpawnedMonster> IEnumerable<SpawnedMonster>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
