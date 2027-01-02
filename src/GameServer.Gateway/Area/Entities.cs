/// <summary>An object of an area: the id the client knows it by (players 0x20000000 on, the instance's monsters 0x08000000
/// on, server objects 0x04000000 on).</summary>
public readonly record struct EntityId(uint Value) : IComparable<EntityId>
{
    public int CompareTo(EntityId other) => Value.CompareTo(other.Value);
    public override string ToString() => $"0x{Value:x}";
}

public enum EntityKind : byte { Player, Monster, Minion, Projectile, Object }

/// <summary>The entities an area has. Removing one empties every store of it (Store&lt;T&gt;) and lets its timers lapse
/// (AreaTimers): what belonged to it goes with it.</summary>
public sealed class Entities
{
    readonly Dictionary<EntityId, EntityKind> kinds = [];
    IEntityStore[] stores = [];
    readonly object storesLock = new();

    public int Count => kinds.Count;
    internal event Action<EntityId>? Removed;
    public bool Exists(EntityId id) => kinds.ContainsKey(id);
    public EntityKind? KindOf(EntityId id) => kinds.TryGetValue(id, out var kind) ? kind : null;

    public void Add(EntityId id, EntityKind kind) => kinds[id] = kind;

    public bool Remove(EntityId id)
    {
        if (!kinds.Remove(id)) return false;
        ClearComponents(id);
        Removed?.Invoke(id);
        return true;
    }

    internal bool HasComponents(EntityId id)
    {
        foreach (var store in Volatile.Read(ref stores))
            if (store.Has(id)) return true;
        return false;
    }

    // The frame detaches player timers separately to run cancellation outside its locks.
    internal void ClearComponents(EntityId id, bool removePlayer = false)
    {
        if (removePlayer) kinds.Remove(id);
        foreach (var store in Volatile.Read(ref stores)) store.Remove(id);
    }

    /// <summary>The ids of one kind (or all), in id order: the order every system walks them in.</summary>
    public EntityId[] Ids(EntityKind? kind = null)
    {
        var ids = kind is { } k ? kinds.Where(p => p.Value == k).Select(p => p.Key).ToArray() : [.. kinds.Keys];
        Array.Sort(ids);
        return ids;
    }

    internal void Track(IEntityStore store)
    {
        lock (storesLock)
        {
            var next = new IEntityStore[stores.Length + 1];
            stores.CopyTo(next, 0);
            next[^1] = store;
            Volatile.Write(ref stores, next);
        }
    }

    internal void Untrack(IEntityStore store)
    {
        lock (storesLock)
        {
            int index = Array.IndexOf(stores, store);
            if (index < 0) return;
            if (stores.Length == 1) { Volatile.Write(ref stores, []); return; }
            var next = new IEntityStore[stores.Length - 1];
            if (index > 0) Array.Copy(stores, 0, next, 0, index);
            if (index < next.Length) Array.Copy(stores, index + 1, next, index, next.Length - index);
            Volatile.Write(ref stores, next);
        }
    }
}

interface IEntityStore
{
    bool Has(EntityId id);
    bool Remove(EntityId id);
}

/// <summary>One kind of data per entity (its life pool, its buffs, its walk): a component store of the area. A module's
/// store is dropped with the module (Area.Drop).</summary>
public sealed class Store<T> : IEntityStore
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<EntityId, T> values = new();
    readonly object addLock = new();

    public int Count => values.Count;
    public bool Has(EntityId id) => values.ContainsKey(id);
    public T? Get(EntityId id) => values.TryGetValue(id, out var value) ? value : default;
    public bool TryGet(EntityId id, out T value) => values.TryGetValue(id, out value!);
    public void Set(EntityId id, T value) => values[id] = value;
    internal Action<EntityId>? Removed { get; init; }
    public bool Remove(EntityId id)
    {
        if (!values.TryRemove(id, out _)) return false;
        Removed?.Invoke(id);
        return true;
    }

    /// <summary>The value, made by <paramref name="create"/> the first time.</summary>
    public T GetOrAdd(EntityId id, Func<EntityId, T> create)
    {
        if (values.TryGetValue(id, out var existing)) return existing;
        lock (addLock)
        {
            if (values.TryGetValue(id, out existing)) return existing;
            var created = create(id);
            return values.GetOrAdd(id, created);
        }
    }

    /// <summary>The ids that have a value, in id order.</summary>
    public EntityId[] Ids()
    {
        var ids = values.Keys.ToArray();
        Array.Sort(ids);
        return ids;
    }

    public IEnumerable<KeyValuePair<EntityId, T>> All => values;
}
