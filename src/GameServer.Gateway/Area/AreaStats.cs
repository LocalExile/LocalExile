using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using StatList = System.Collections.Generic.IReadOnlyList<(uint Key, int Value)>;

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

    readonly Dictionary<uint, Pending<Dictionary<uint, int>>> written = [];
    // The keys of each entity's last whole list: a key missing from the next one is cleared.
    readonly Dictionary<uint, HashSet<uint>> listed = [];
    readonly record struct Pending<T>(T Value, Player.AreaRegistration? Owner)
    {
        public bool Current(GameArea area) => Owner is null || Owner.Current(area);
    }

    readonly ConcurrentDictionary<uint, Pending<StatList>> lists = new(), created = new();
    readonly Lock stageGate = new();
    Dictionary<uint, Dictionary<uint, Pending<int>>> single = [];
    int singleCount;
    volatile bool publishing;

    /// <summary>True while <see cref="Publish"/> is emitting area-managed stat updates into <see cref="GameArea.Delta"/>.</summary>
    internal bool IsPublishing => publishing;

    /// <summary>Whether the area has published a value for <paramref name="key"/> on <paramref name="id"/>.</summary>
    internal bool HasWrittenKey(uint id, uint key) =>
        written.TryGetValue(id, out var entry) && entry.Current(area) && entry.Value.ContainsKey(key);

    /// <summary>The stats the entity's create carried: later changes are written against them.</summary>
    public void Created(uint id, StatList stats) => created[id] = new(stats, null);
    public void CreatedForPlayer(Player player, StatList stats) => Stage(created, player.Id, stats, player.Registration);

    /// <summary>Whether the area has recorded baseline or published stats for <paramref name="id"/>.</summary>
    public bool HasWritten(uint id) => written.TryGetValue(id, out var baseline) && baseline.Current(area)
        || created.TryGetValue(id, out var entry) && entry.Current(area);

    /// <summary>The last published (or creation-baseline) value of <paramref name="key"/> for <paramref name="id"/>, or 0.</summary>
    public int WrittenValue(uint id, uint key)
    {
        if (created.TryGetValue(id, out var entry) && entry.Current(area))
        {
            var initial = entry.Value;
            int found = 0;
            for (int i = 0; i < initial.Count; i++)
                if (initial[i].Key == key) found = initial[i].Value;
            return found;
        }
        return written.TryGetValue(id, out var baseline) && baseline.Current(area) ? baseline.Value.GetValueOrDefault(key) : 0;
    }

    /// <summary>The entity's whole list of stats now; what its last list had and this one has not goes to 0.</summary>
    public void SetAll(uint id, StatList stats) => Stage(lists, id, stats, area.PlayerEntity(new(id))?.CurrentStay);
    public void SetAllForPlayer(Player player, StatList stats) => Stage(lists, player.Id, stats, player.Registration);

    void Stage(ConcurrentDictionary<uint, Pending<StatList>> target, uint id, StatList stats, Player.AreaRegistration? owner)
    {
        if (owner is null) { target[id] = new(stats, null); return; }
        lock (stageGate)
            if (owner.Current(area)) target[id] = new(stats, owner);
    }

    public void Set(uint id, uint key, int value) =>
        Set(id, key, value, area.PlayerEntity(new(id))?.CurrentStay);

    /// <summary>A delayed override must not mask the new owner's full stat list.</summary>
    public void SetForPlayer(Player player, uint key, int value) => Set(player.Id, key, value, player.Registration);

    void Set(uint id, uint key, int value, Player.AreaRegistration? owner)
    {
        lock (stageGate)
        {
            if (owner is not null && !owner.Current(area)) return;
            if (!single.TryGetValue(id, out var stats)) single[id] = stats = [];
            stats[key] = new(value, owner);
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
        lock (stageGate)
        {
            if (single.Remove(id)) Volatile.Write(ref singleCount, single.Count);
        }
    }

    /// <summary>A client that joins the area is written the stats the area wrote of its entities since their creates.</summary>
    public void Join(Player player)
    {
        area.AssertOwner();
        foreach (var (id, baseline) in written)
            if (baseline.Value.Count > 0 && baseline.Owner?.CurrentEntity(area) != false && area.Delta.CanReplay(id, player, out long sequence)
                && !(created.TryGetValue(id, out var next) && next.Owner is not null && next.Current(area)))
            {
                var bytes = InstanceEntities.StatsUpdate(id, [.. baseline.Value.Select(v => (v.Key, v.Value))]);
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
        Dictionary<uint, Dictionary<uint, Pending<int>>>? pendingSingle = null;
        while (Volatile.Read(ref singleCount) != 0)
        {
            lock (stageGate)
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
                if (!area.Delta.TryTakeComponent(created, id, out var entry) || !entry.Current(area)) continue;
                Dictionary<uint, int> values = [];
                written[id] = new(values, entry.Owner);
                foreach (var (key, value) in entry.Value) values[key] = value;
                listed[id] = [.. values.Keys];
            }
        }
        Dictionary<uint, List<(uint Key, int Value)>>? changes = null;
        if (!lists.IsEmpty)
        {
            foreach (var id in lists.Keys)
            {
                if (!area.Delta.TryTakeComponent(lists, id, out var entry) || !entry.Current(area)) continue;
                BeginBaseline(id, entry.Owner);
                var stats = entry.Value;
                // A single-key override wins over the list, including an implicit removal. Compare only
                // the last value for each key with the previous frame, so observers see no transient changes.
                // Validate after taking the list: registration can change after the overrides
                // were detached from the producer queue but before the list was staged.
                var overrides = pendingSingle?.GetValueOrDefault(id);
                if (overrides is not null)
                    foreach (var (key, update) in overrides)
                        if (!update.Current(area)) overrides.Remove(key);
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
                foreach (var (key, update) in stats)
                    if (update.Current(area))
                    {
                        BeginBaseline(id, update.Owner);
                        Change(ref changes, id, key, update.Value);
                    }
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

    // A successor can publish without a create. Compare against its own baseline only,
    // retaining the listed keys of a returning player so expired stats still go to zero.
    void BeginBaseline(uint id, Player.AreaRegistration? owner)
    {
        if (owner is null) return;
        if (written.TryGetValue(id, out var previous))
        {
            if (previous.Owner == owner) return;
            if (previous.Owner is null || previous.Owner.Entity == owner.Entity)
            {
                written[id] = new(previous.Value, owner);
                return;
            }
            listed.Remove(id);
        }
        written[id] = new([], owner);
    }

    void Change(ref Dictionary<uint, List<(uint Key, int Value)>>? changes, uint id, uint key, int value)
    {
        if (!written.TryGetValue(id, out var baseline)) written[id] = baseline = new([], null);
        var values = baseline.Value;
        if (values.TryGetValue(key, out int was) ? was == value : value == 0 && listed.ContainsKey(id)) return;
        values[key] = value;
        changes ??= [];
        if (!changes.TryGetValue(id, out var list)) changes[id] = list = [];
        list.Add((key, value));
    }
}
