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
            if (previous is not null) Detach(id, previous);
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

    void Detach(uint id, SpawnedMonster monster)
    {
        if (monster.Binding is { } current && ReferenceEquals(current.Area, area) && current.Id != id) return;
        marked.TryRemove(monster, out _);
        // A transfer can attach the body to the next area before the old table lets go.
        if (!ReferenceEquals(monster.StatsMarked, marked)) return;
        monster.StatsMarked = null;
        monster.Bind(null);
        monster.LifeChanged = null;
        monster.LifeReservedChanged = null;
    }

    // Its marks come here from now on, a monster new to the table is stepped once (its first build), and it is in the
    // area's grid at once, not only from the next movement phase.
    void Join(uint id, SpawnedMonster monster)
    {
        if (!monster.Dead) area.Grid.Set(new(id), monster.Walk.Position(area.Time), monster.StopRange);
        else area.Grid.Remove(new(id));
        if (monster.Binding is not { } current || !ReferenceEquals(current.Area, area) || current.Id != id)
            monster.Bind(new(area, id));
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

/// <summary>Buried monsters can change without a life event or an active roster change. Writes through this type advance
/// <see cref="Version"/> directly. Legacy code can still write the base <see cref="SortedDictionary{TKey, TValue}"/>
/// methods through <see cref="GameArea.DormantMonsters"/> (their non-virtual dispatch cannot be intercepted); those
/// changes are observed before <see cref="Version"/> is returned, including a same-key replacement.
///
/// The version stays an O(1) read in the steady state. Comparisons made by the dictionary during reads and writes name
/// the keys that may have changed; only those keys are checked against the snapshot. A changed count covers mutations
/// that do no comparison, such as clearing the table. An overflow of the small comparison buffer falls back to checking
/// the whole table.</summary>
public sealed class DormantMonsterTable : SortedDictionary<uint, SpawnedMonster>
{
    sealed class KeyComparer : IComparer<uint>
    {
        public DormantMonsterTable? Owner;
        public int Compare(uint x, uint y)
        {
            Owner?.Remember(x, y);
            return x.CompareTo(y);
        }
    }

    readonly Dictionary<uint, SpawnedMonster> observed = [];
    readonly uint[] touched = new uint[256];
    int touchedCount;
    int touchedOverflow;
    bool tracking = true;
    int version;

    public DormantMonsterTable() : this(new KeyComparer()) { }
    DormantMonsterTable(KeyComparer comparer) : base(comparer)
    {
        comparer.Owner = this;
    }

    public int Version
    {
        get
        {
            ObserveLegacyChanges();
            return version;
        }
    }

    public new SpawnedMonster this[uint id]
    {
        get => base[id];
        set
        {
            ObserveLegacyChanges();
            base[id] = value;
            version++;
            observed[id] = value;
            ClearTouches();
        }
    }

    public new void Add(uint id, SpawnedMonster monster)
    {
        ObserveLegacyChanges();
        base.Add(id, monster);
        RecordOwnAddition(id, monster);
    }

    public bool TryAdd(uint id, SpawnedMonster monster)
    {
        ObserveLegacyChanges();
        if (base.ContainsKey(id))
        {
            ClearTouches();
            return false;
        }
        base.Add(id, monster);
        RecordOwnAddition(id, monster);
        return true;
    }

    public new bool Remove(uint id) => Remove(id, out _);

    public bool Remove(uint id, out SpawnedMonster monster)
    {
        ObserveLegacyChanges();
        if (!base.TryGetValue(id, out monster!))
        {
            ClearTouches();
            return false;
        }
        if (!base.Remove(id))
        {
            ClearTouches();
            return false;
        }
        version++;
        observed.Remove(id);
        ClearTouches();
        return true;
    }

    public new void Clear()
    {
        ObserveLegacyChanges();
        base.Clear();
        version++;
        observed.Clear();
        ClearTouches();
    }

    void RecordOwnAddition(uint id, SpawnedMonster monster)
    {
        version++;
        observed.Add(id, monster);
        ClearTouches();
    }

    void Remember(uint x, uint y)
    {
        if (!tracking) return;
        Remember(x);
        Remember(y);
    }

    void Remember(uint id)
    {
        if (Volatile.Read(ref touchedCount) >= touched.Length)
        {
            Volatile.Write(ref touchedOverflow, 1);
            return;
        }
        int at = Interlocked.Increment(ref touchedCount) - 1;
        if (at < touched.Length) Volatile.Write(ref touched[at], id);
        else Volatile.Write(ref touchedOverflow, 1);
    }

    void ClearTouches()
    {
        Volatile.Write(ref touchedCount, 0);
        Volatile.Write(ref touchedOverflow, 0);
    }

    void ObserveLegacyChanges()
    {
        if (observed.Count != Count)
        {
            version++;
            Capture();
            return;
        }
        if (Volatile.Read(ref touchedOverflow) != 0)
        {
            if (!MatchesObserved())
            {
                version++;
                Capture();
                return;
            }
            ClearTouches();
            return;
        }
        int count = Volatile.Read(ref touchedCount);
        for (int i = 0; i < count; i++)
        {
            uint id = Volatile.Read(ref touched[i]);
            bool duplicate = false;
            for (int j = 0; j < i; j++)
                if (Volatile.Read(ref touched[j]) == id) { duplicate = true; break; }
            if (!duplicate && !MatchesObserved(id))
            {
                version++;
                Capture();
                return;
            }
        }
        ClearTouches();
    }

    bool MatchesObserved(uint id)
    {
        bool had = observed.TryGetValue(id, out var was);
        bool trackingBefore = tracking;
        tracking = false;
        try
        {
            bool has = base.TryGetValue(id, out var now);
            return had == has && (!had || ReferenceEquals(was, now));
        }
        finally { tracking = trackingBefore; }
    }

    bool MatchesObserved()
    {
        if (observed.Count != Count) return false;
        using var enumerator = GetEnumerator();
        while (enumerator.MoveNext())
        {
            var entry = enumerator.Current;
            if (!observed.TryGetValue(entry.Key, out var was) || !ReferenceEquals(was, entry.Value)) return false;
        }
        return true;
    }

    // Called after a real change: the snapshot is rebuilt, and the caller has already accounted for the change.
    void Capture()
    {
        observed.Clear();
        using (var enumerator = GetEnumerator())
            while (enumerator.MoveNext())
            {
                var entry = enumerator.Current;
                observed.Add(entry.Key, entry.Value);
            }
        ClearTouches();
    }
}
