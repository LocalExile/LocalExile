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

    readonly Dictionary<uint, Dictionary<uint, int>> written = [];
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
    internal bool HasWrittenKey(uint id, uint key) => written.TryGetValue(id, out var values) && values.ContainsKey(key);

    /// <summary>The stats the entity's create carried: later changes are written against them.</summary>
    public void Created(uint id, StatList stats) => created[id] = new(stats, null);
    public void CreatedForPlayer(Player player, StatList stats) => Stage(created, player, stats);

    /// <summary>Whether the area has recorded baseline or published stats for <paramref name="id"/>.</summary>
    public bool HasWritten(uint id) => written.ContainsKey(id) || created.TryGetValue(id, out var entry) && entry.Current(area);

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
        return written.TryGetValue(id, out var values) ? values.GetValueOrDefault(key) : 0;
    }

    /// <summary>The entity's whole list of stats now; what its last list had and this one has not goes to 0.</summary>
    public void SetAll(uint id, StatList stats) => lists[id] = new(stats, null);
    public void SetAllForPlayer(Player player, StatList stats) => Stage(lists, player, stats);

    void Stage(ConcurrentDictionary<uint, Pending<StatList>> target, Player player, StatList stats)
    {
        var owner = player.Registration;
        lock (stageGate)
            if (owner.Current(area)) target[player.Id] = new(stats, owner);
    }

    public void Set(uint id, uint key, int value) => Set(id, key, value, null);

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
        written.Remove(id); listed.Remove(id); lists.TryRemove(id, out _); created.TryRemove(id, out _);
        lock (stageGate)
        {
            if (single.Remove(id)) Volatile.Write(ref singleCount, single.Count);
        }
    }

    /// <summary>A client that joins the area is written the stats the area wrote of its entities since their creates.</summary>
    public void Join(Player player)
    {
        area.AssertOwner();
        foreach (var (id, values) in written)
            if (values.Count > 0 && area.Delta.CanReplay(id, player))
                area.Delta.Add(id, InstanceEntities.StatsUpdate(id, [.. values.Select(v => (v.Key, v.Value))]), null, only: player);
    }

    public void Publish()
    {
        area.AssertOwner();
        if (created.IsEmpty && lists.IsEmpty && Volatile.Read(ref singleCount) == 0) return;
        if (!created.IsEmpty)
        {
            foreach (var id in created.Keys)
            {
                if (!created.TryRemove(id, out var entry) || !entry.Current(area)) continue;
                var values = written[id] = [];
                foreach (var (key, value) in entry.Value) values[key] = value;
                listed[id] = [.. values.Keys];
            }
        }
        Dictionary<uint, Dictionary<uint, Pending<int>>>? pendingSingle = null;
        if (Volatile.Read(ref singleCount) != 0)
        {
            lock (stageGate)
            {
                if (single.Count > 0)
                {
                    pendingSingle = single;
                    single = [];
                    Volatile.Write(ref singleCount, 0);
                }
            }
        }
        Dictionary<uint, List<(uint Key, int Value)>>? changes = null;
        if (!lists.IsEmpty)
        {
            foreach (var id in lists.Keys)
            {
                if (!lists.TryRemove(id, out var entry) || !entry.Current(area)) continue;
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
                    if (update.Current(area)) Change(ref changes, id, key, update.Value);
        }
        if (changes is null || changes.Count == 0) return;
        publishing = true;
        try
        {
            foreach (var (id, stats) in changes)
            {
                area.Delta.Add(id, InstanceEntities.StatsUpdate(id, stats));
                Written?.Invoke(area, id, stats);
            }
        }
        finally
        {
            publishing = false;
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
