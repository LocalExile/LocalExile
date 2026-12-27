using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Stats component of the area's entities (S→C 0x1b3: the stats the client keeps of an object). Systems set an
/// entity's stats: its whole list (a player's final stats from its stats step) or single stats (a monster's
/// hide_mini_life_bar, a curse's stats). The frame's end writes one 0x1b3 per entity with only the stats that differ from
/// what the area wrote the frame before, a stat that left the whole list as 0, in the frame's first phase: an action
/// started in the frame reads them (the client reads attack and cast speed at the action's start, 0x141b58740).
/// </summary>
public sealed class AreaStats(GameArea area)
{
    /// <summary>A stats record was written for an entity (the game relays a lockstep walk on its movement stats).</summary>
    public static Action<GameArea, uint, IReadOnlyList<(uint Key, int Value)>>? Written;

    readonly Dictionary<uint, Dictionary<uint, int>> written = [];
    // The keys of each entity's last whole list: a key missing from the next one is cleared.
    readonly Dictionary<uint, HashSet<uint>> listed = [];
    readonly ConcurrentDictionary<uint, IReadOnlyList<(uint Key, int Value)>> lists = new();
    readonly Lock singleGate = new();
    Dictionary<uint, Dictionary<uint, int>> single = [];
    int singleCount;
    readonly ConcurrentDictionary<uint, IReadOnlyList<(uint Key, int Value)>> created = new();
    volatile bool publishing;

    /// <summary>True while <see cref="Publish"/> is emitting area-managed stat updates into <see cref="GameArea.Delta"/>.</summary>
    internal bool IsPublishing => publishing;

    /// <summary>Whether the area has published a value for <paramref name="key"/> on <paramref name="id"/>.</summary>
    internal bool HasWrittenKey(uint id, uint key) => written.TryGetValue(id, out var values) && values.ContainsKey(key);

    /// <summary>The stats the entity's create carried: later changes are written against them.</summary>
    public void Created(uint id, IReadOnlyList<(uint Key, int Value)> stats) => created[id] = stats;

    /// <summary>Whether the area has recorded baseline or published stats for <paramref name="id"/>.</summary>
    public bool HasWritten(uint id) => written.ContainsKey(id) || created.ContainsKey(id);

    /// <summary>The last published (or creation-baseline) value of <paramref name="key"/> for <paramref name="id"/>, or 0.</summary>
    public int WrittenValue(uint id, uint key)
    {
        if (created.TryGetValue(id, out var initial))
        {
            int found = 0;
            for (int i = 0; i < initial.Count; i++)
                if (initial[i].Key == key) found = initial[i].Value;
            return found;
        }
        return written.TryGetValue(id, out var values) ? values.GetValueOrDefault(key) : 0;
    }

    /// <summary>The entity's whole list of stats now; what its last list had and this one has not goes to 0.</summary>
    public void SetAll(uint id, IReadOnlyList<(uint Key, int Value)> stats) => lists[id] = stats;

    public void Set(uint id, uint key, int value)
    {
        lock (singleGate)
        {
            if (!single.TryGetValue(id, out var stats)) single[id] = stats = [];
            stats[key] = value;
            Volatile.Write(ref singleCount, single.Count);
        }
    }

    /// <summary>An entity left the area: a later object with its id starts from nothing.</summary>
    public void Removed(uint id)
    {
        area.AssertOwner();
        RemoveWritten(id);
        RemovePending(id);
    }

    internal void RemoveWritten(uint id)
    {
        written.Remove(id);
        listed.Remove(id);
    }

    internal void RemovePending(uint id)
    {
        lists.TryRemove(id, out _);
        created.TryRemove(id, out _);
        lock (singleGate)
        {
            if (single.Remove(id)) Volatile.Write(ref singleCount, single.Count);
        }
    }

    /// <summary>A client that joins the area is written the stats the area wrote of its entities since their creates.</summary>
    public void Join(Player player)
    {
        area.AssertOwner();
        foreach (var (id, values) in written)
            if (values.Count > 0 && area.Delta.CanReplay(id, player, out long sequence))
            {
                var bytes = InstanceEntities.StatsUpdate(id, [.. values.Select(v => (v.Key, v.Value))]);
                area.Delta.Add(new(id, bytes, null, WorldOrder.First, AreaDelta.Kind.World, Only: player)
                {
                    CreateSequence = sequence,
                    Extra = AreaObjectRecords.CatchupFor(player, id, bytes),
                });
            }
    }

    public void Publish()
    {
        area.AssertOwner();
        area.Delta.DrainRetiredComponents();
        if (created.IsEmpty && lists.IsEmpty && Volatile.Read(ref singleCount) == 0) return;
        Dictionary<uint, Dictionary<uint, int>>? pendingSingle = null;
        while (Volatile.Read(ref singleCount) != 0)
        {
            lock (singleGate)
            {
                if (!area.Delta.RetirementPending)
                {
                    pendingSingle = single;
                    single = [];
                    Volatile.Write(ref singleCount, 0);
                    break;
                }
            }
            // Retirement takes the pending gate. Drain only after releasing it.
            area.Delta.DrainRetiredComponents();
        }
        if (!created.IsEmpty)
        {
            foreach (var id in created.Keys)
            {
                if (!area.Delta.TryTakeComponent(created, id, out var stats)) continue;
                var values = written[id] = [];
                foreach (var (key, value) in stats) values[key] = value;
                listed[id] = [.. values.Keys];
            }
        }
        Dictionary<uint, List<(uint Key, int Value)>>? changes = null;
        if (!lists.IsEmpty)
        {
            foreach (var id in lists.Keys)
            {
                if (!area.Delta.TryTakeComponent(lists, id, out var stats)) continue;
                // A single-key override wins over the list, including an implicit removal. Compare only
                // the last value for each key with the previous frame, so observers see no transient changes.
                var overrides = pendingSingle?.GetValueOrDefault(id);
                var keys = new HashSet<uint>(stats.Count);
                for (int i = stats.Count - 1; i >= 0; i--)
                {
                    var (key, value) = stats[i];
                    if (keys.Add(key) && overrides?.ContainsKey(key) != true) Change(ref changes, id, key, value);
                }
                if (changes is not null && changes.TryGetValue(id, out var ordered)) ordered.Reverse();
                if (listed.TryGetValue(id, out var before))
                    foreach (var key in before)
                        if (!keys.Contains(key) && overrides?.ContainsKey(key) != true) Change(ref changes, id, key, 0);
                listed[id] = keys;
            }
        }
        if (pendingSingle is not null)
        {
            foreach (var (id, stats) in pendingSingle)
                foreach (var (key, value) in stats)
                    Change(ref changes, id, key, value);
        }
        if (changes is null || changes.Count == 0)
        {
            area.Delta.DrainRetiredComponents();
            return;
        }
        publishing = true;
        try
        {
            foreach (var (id, stats) in changes)
            {
                if (area.Delta.AddComponent(id, InstanceEntities.StatsUpdate(id, stats)))
                    Written?.Invoke(area, id, stats);
            }
        }
        finally
        {
            publishing = false;
            area.Delta.DrainRetiredComponents();
        }
    }

    void Change(ref Dictionary<uint, List<(uint Key, int Value)>>? changes, uint id, uint key, int value)
    {
        if (!written.TryGetValue(id, out var values)) written[id] = values = [];
        if (values.TryGetValue(key, out int was) ? was == value : value == 0 && listed.ContainsKey(id)) return;
        values[key] = value;
        changes ??= [];
        if (!changes.TryGetValue(id, out var list)) changes[id] = list = [];
        list.Add((key, value));
    }
}
