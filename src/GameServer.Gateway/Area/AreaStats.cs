using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Stats component of the area's entities (S→C 0x1b3: the stats the client keeps of an object). Systems set an
/// entity's stats: its whole list (a player's final stats from its stats step) or single stats (a monster's
/// hide_mini_life_bar, a curse's stats). The frame's end writes one 0x1b3 per entity with only the stats that differ from
/// what the area wrote the frame before, a stat that left the whole list as 0, in the frame's first phase: an action
/// started in the frame reads them (the client reads attack and cast speed at the action's start, 0x141b58740).
/// </summary>
public sealed class AreaStats(World area)
{
    /// <summary>A stats record was written for an entity (the game relays a lockstep walk on its movement stats).</summary>
    public static Action<World, uint, IReadOnlyList<(uint Key, int Value)>>? Written;

    // Fallback wire baselines only for non-entity IDs (objects without a StatsComponent in World.EntityManager).
    readonly Dictionary<uint, Dictionary<uint, int>> externalWritten = [];
    readonly Dictionary<uint, HashSet<uint>> externalListed = [];
    readonly ConcurrentDictionary<uint, IReadOnlyList<(uint Key, int Value)>> lists = new();
    readonly Lock singleGate = new();
    Dictionary<uint, Dictionary<uint, int>> single = [];
    readonly ConcurrentDictionary<uint, IReadOnlyList<(uint Key, int Value)>> created = new();
    readonly Dictionary<uint, List<(uint Key, int Value)>> changesBuffer = [];
    readonly Stack<List<(uint Key, int Value)>> changeListPool = [];
    volatile bool publishing;

    Dictionary<uint, int>? TryGetWritten(uint id) =>
        area.EntityManager.FindById(id)?.Stats is { } comp ? comp.WireWritten : externalWritten.GetValueOrDefault(id);

    Dictionary<uint, int> GetOrCreateWritten(uint id, int capacity = 0)
    {
        if (area.EntityManager.FindById(id)?.Stats is { } comp)
            return comp.WireWritten ??= capacity > 0 ? new Dictionary<uint, int>(capacity) : [];
        if (!externalWritten.TryGetValue(id, out var map))
            externalWritten[id] = map = capacity > 0 ? new Dictionary<uint, int>(capacity) : [];
        return map;
    }

    HashSet<uint>? TryGetListed(uint id) =>
        area.EntityManager.FindById(id)?.Stats is { } comp ? comp.WireListed : externalListed.GetValueOrDefault(id);

    void SetListed(uint id, HashSet<uint> keys)
    {
        if (area.EntityManager.FindById(id)?.Stats is { } comp) comp.WireListed = keys;
        else externalListed[id] = keys;
    }

    /// <summary>True while <see cref="Publish"/> is emitting area-managed stat updates into <see cref="World.Delta"/>.</summary>
    internal bool IsPublishing => publishing;

    /// <summary>Whether the area has published a value for <paramref name="key"/> on <paramref name="id"/>.</summary>
    internal bool HasWrittenKey(uint id, uint key) => TryGetWritten(id)?.ContainsKey(key) == true;

    /// <summary>The stats the entity's create carried: later changes are written against them.</summary>
    public void Created(uint id, IReadOnlyList<(uint Key, int Value)> stats) => created[id] = stats;

    /// <summary>Whether the area has recorded baseline or published stats for <paramref name="id"/>.</summary>
    public bool HasWritten(uint id) => TryGetWritten(id) is not null || created.ContainsKey(id);

    /// <summary>The last published (or creation-baseline) value of <paramref name="key"/> for <paramref name="id"/>, or 0.</summary>
    public int WrittenValue(uint id, uint key)
    {
        if (TryGetWritten(id) is { } values) return values.GetValueOrDefault(key);
        if (created.TryGetValue(id, out var initial))
        {
            int found = 0;
            for (int i = 0; i < initial.Count; i++)
                if (initial[i].Key == key) found = initial[i].Value;
            return found;
        }
        return 0;
    }

    /// <summary>The entity's whole list of stats now; what its last list had and this one has not goes to 0.</summary>
    public void SetAll(uint id, IReadOnlyList<(uint Key, int Value)> stats) => lists[id] = stats;

    public void Set(uint id, uint key, int value)
    {
        lock (singleGate)
        {
            if (!single.TryGetValue(id, out var stats)) single[id] = stats = [];
            stats[key] = value;
        }
    }

    /// <summary>An entity left the area: a later object with its id starts from nothing.</summary>
    public void Removed(uint id)
    {
        area.AssertOwner();
        area.EntityManager.FindById(id)?.Stats?.ResetWireBaseline();
        externalWritten.Remove(id); externalListed.Remove(id); lists.TryRemove(id, out _); created.TryRemove(id, out _);
        lock (singleGate) single.Remove(id);
    }

    /// <summary>A client that joins the area is written the stats the area wrote of its entities since their creates.</summary>
    public void Join(Player player)
    {
        area.AssertOwner();
        foreach (var e in area.EntityManager.AllEntities)
        {
            if (e.Stats?.WireWritten is { Count: > 0 } values)
                area.Delta.Add(e.Id, InstanceEntities.StatsUpdate(e.Id, [.. values.Select(v => (v.Key, v.Value))]), null, only: player);
        }
        foreach (var (id, values) in externalWritten)
            if (values.Count > 0) area.Delta.Add(id, InstanceEntities.StatsUpdate(id, [.. values.Select(v => (v.Key, v.Value))]), null, only: player);
    }

    public void Publish()
    {
        area.AssertOwner();
        if (!created.IsEmpty)
        {
            foreach (var kv in created)
            {
                if (!created.TryRemove(kv.Key, out var stats)) continue;
                var values = GetOrCreateWritten(kv.Key, stats.Count);
                values.Clear();
                for (int i = 0; i < stats.Count; i++)
                {
                    var (key, value) = stats[i];
                    values[key] = value;
                }
                SetListed(kv.Key, [.. values.Keys]);
            }
        }
        bool hasLists = !lists.IsEmpty;
        Dictionary<uint, Dictionary<uint, int>>? pendingSingle = null;
        lock (singleGate)
        {
            if (single.Count > 0)
            {
                pendingSingle = single;
                single = [];
            }
        }
        if (!hasLists && pendingSingle is null) return;

        changesBuffer.Clear();
        if (hasLists)
        {
            foreach (var kv in lists)
            {
                uint id = kv.Key;
                if (!lists.TryRemove(id, out var stats)) continue;
                var keys = new HashSet<uint>(stats.Count);
                for (int i = 0; i < stats.Count; i++)
                {
                    var (key, value) = stats[i];
                    keys.Add(key);
                    Change(changesBuffer, id, key, value);
                }
                if (TryGetListed(id) is { } before)
                    foreach (var key in before)
                        if (!keys.Contains(key)) Change(changesBuffer, id, key, 0);
                SetListed(id, keys);
            }
        }
        if (pendingSingle is not null)
        {
            foreach (var (id, stats) in pendingSingle)
                foreach (var (key, value) in stats)
                    Change(changesBuffer, id, key, value);
        }
        if (changesBuffer.Count == 0) return;
        publishing = true;
        try
        {
            foreach (var (id, stats) in changesBuffer)
            {
                area.Delta.Add(id, InstanceEntities.StatsUpdate(id, stats));
                Written?.Invoke(area, id, stats);
            }
        }
        finally
        {
            publishing = false;
            foreach (var list in changesBuffer.Values)
            {
                list.Clear();
                if (changeListPool.Count < 32) changeListPool.Push(list);
            }
            changesBuffer.Clear();
        }
    }

    void Change(Dictionary<uint, List<(uint, int)>> changes, uint id, uint key, int value)
    {
        var values = GetOrCreateWritten(id);
        if (values.TryGetValue(key, out int was) ? was == value : value == 0 && TryGetListed(id) is not null) return;
        values[key] = value;
        if (!changes.TryGetValue(id, out var list))
            changes[id] = list = changeListPool.Count > 0 ? changeListPool.Pop() : [];
        list.Add((key, value));
    }
}
