/// <summary>
/// Buffs on an area's entity that add stats while it is in that area, for as long as their owner keeps them (no
/// duration); a new area starts without them. Each owner (any object: a module's, a mod's) holds one set of stats per
/// entity. A change is made in the area's next frame (GameArea.Defer), from any thread, and raises
/// <see cref="StatBuffsChanged"/> for the entity, whose stats are built again in that frame's Stats phase. No client buff
/// is shown: the stats themselves are.
/// </summary>
public static class AreaStatBuffs
{
    static readonly object Key = new();

    static Store<Dictionary<object, IReadOnlyDictionary<uint, int>>> Buffs(GameArea area) =>
        area.Store<Dictionary<object, IReadOnlyDictionary<uint, int>>>(Key);

    /// <summary>Changes the owner's stats on the entity (by stat id) in the area's next frame; left empty, they are removed.</summary>
    public static void ChangeStatBuff(this GameArea area, EntityId entity, object owner, Action<Dictionary<uint, int>> change)
    {
        var recipient = area.PlayerEntity(entity);
        area.Defer(a =>
        {
            if (a.PlayerEntity(entity) != recipient) return;
            var store = Buffs(a);
            var buffs = store.Get(entity);
            var stats = buffs is not null && buffs.TryGetValue(owner, out var had) ? new Dictionary<uint, int>(had) : [];
            // A mod callback may itself replace the recipient. Run it outside the lock,
            // then commit only to the same occupant that requested the change.
            change(stats);
            lock (a.PlayerEntityGate)
            {
                if (a.PlayerEntity(entity) != recipient) return;
                if (stats.Count == 0)
                {
                    if (buffs is null || !buffs.Remove(owner)) return;
                    if (buffs.Count == 0) store.Remove(entity);
                }
                else if (buffs is null)
                    store.Set(entity, new(ReferenceEqualityComparer.Instance) { [owner] = stats });
                else buffs[owner] = stats;
            }
            a.Events.Raise(new StatBuffsChanged(entity));
        });
    }

    /// <summary>The owner's stats on the entity, replacing what it had (in the area's next frame); empty removes them.</summary>
    public static void SetStatBuff(this GameArea area, EntityId entity, object owner, IReadOnlyDictionary<uint, int> stats)
    {
        var copy = new Dictionary<uint, int>(stats);
        area.ChangeStatBuff(entity, owner, s => { s.Clear(); foreach (var (id, value) in copy) s[id] = value; });
    }

    /// <summary>Takes the owner's stats off the entity (in the area's next frame).</summary>
    public static void RemoveStatBuff(this GameArea area, EntityId entity, object owner)
    {
        var recipient = area.PlayerEntity(entity);
        area.Defer(a =>
        {
            var store = Buffs(a);
            lock (a.PlayerEntityGate)
            {
                if (a.PlayerEntity(entity) != recipient || !store.TryGet(entity, out var buffs) || !buffs.Remove(owner)) return;
                if (buffs.Count == 0) store.Remove(entity);
            }
            a.Events.Raise(new StatBuffsChanged(entity));
        });
    }

    /// <summary>True when the entity currently holds at least one stat buff in this area (zero allocation).</summary>
    public static bool HasStatBuffs(this GameArea area, EntityId entity) =>
        Buffs(area).TryGet(entity, out var buffs) && buffs.Count > 0;

    /// <summary>The owner's stats on the entity as of the last frame, null when none.</summary>
    public static IReadOnlyDictionary<uint, int>? StatBuff(this GameArea area, EntityId entity, object owner) =>
        Buffs(area).TryGet(entity, out var buffs) ? buffs.GetValueOrDefault(owner) : null;

    /// <summary>Combined value of one area-buff stat without building the full combined dictionary.</summary>
    public static int StatBuffValue(this GameArea area, EntityId entity, uint stat)
    {
        if (!Buffs(area).TryGet(entity, out var buffs)) return 0;
        int value = 0;
        foreach (var stats in buffs.Values)
            value = (int)Math.Clamp((long)value + stats.GetValueOrDefault(stat), int.MinValue, int.MaxValue);
        return value;
    }

    /// <summary>Returns the entity's combined stat buffs, or null when none are active (zero allocation when 0 or 1 buff is active).</summary>
    public static IReadOnlyDictionary<uint, int>? CombinedStatBuffs(this GameArea area, EntityId entity)
    {
        if (!Buffs(area).TryGet(entity, out var buffs) || buffs.Count == 0) return null;
        if (buffs.Count == 1)
        {
            foreach (var only in buffs.Values) return only;
        }
        var combined = new Dictionary<uint, int>();
        AddStatBuffs(area, entity, combined);
        return combined;
    }

    /// <summary>Adds every stat buff on the entity into <paramref name="into"/>.</summary>
    public static void AddStatBuffs(this GameArea area, EntityId entity, IDictionary<uint, int> into)
    {
        if (!Buffs(area).TryGet(entity, out var buffs)) return;
        foreach (var stats in buffs.Values)
            foreach (var (id, value) in stats)
                into[id] = (int)Math.Clamp((into.TryGetValue(id, out int had) ? had : 0L) + value, int.MinValue, int.MaxValue);
    }
}

/// <summary>An entity's stat buffs changed (AreaStatBuffs).</summary>
public readonly record struct StatBuffsChanged(EntityId Entity);
