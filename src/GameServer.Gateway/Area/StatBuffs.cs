/// <summary>
/// Area-scoped stat buffs attached directly to each entity's native <see cref="StatsComponent"/> (zero side-table
/// <c>Store&lt;T&gt;</c> hashing). If a caller sets a stat buff on an entity before it has been registered in
/// <see cref="World.EntityManager"/>, a lightweight world-side staging entry attaches automatically or resolves directly.
/// </summary>
public static class AreaStatBuffs
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<World, Dictionary<uint, Dictionary<object, Dictionary<uint, int>>>> Fallback = new();

    static StatsComponent? StatsOf(World world, EntityId entity) =>
        world.EntityManager.FindById(entity.Value)?.Stats;

    public static void ChangeStatBuff(this World world, EntityId entity, object owner, Action<Dictionary<uint, int>> change) =>
        world.Defer(w =>
        {
            if (StatsOf(w, entity) is { } stats)
            {
                if (stats.ChangeAreaStatBuff(owner, change))
                    w.Events.Raise(new StatBuffsChanged(entity));
                return;
            }
            var map = Fallback.GetOrCreateValue(w);
            if (!map.TryGetValue(entity.Value, out var layers))
            {
                var probe = new Dictionary<uint, int>();
                change(probe);
                if (probe.Count == 0) return;
                map[entity.Value] = new Dictionary<object, Dictionary<uint, int>>(ReferenceEqualityComparer.Instance) { [owner] = probe };
                w.Events.Raise(new StatBuffsChanged(entity));
                return;
            }
            var next = layers.TryGetValue(owner, out var had) ? new Dictionary<uint, int>(had) : [];
            change(next);
            if (next.Count == 0)
            {
                if (!layers.Remove(owner)) return;
                if (layers.Count == 0) map.Remove(entity.Value);
            }
            else layers[owner] = next;
            w.Events.Raise(new StatBuffsChanged(entity));
        });

    public static void SetStatBuff(this World world, EntityId entity, object owner, IReadOnlyDictionary<uint, int> stats)
    {
        var copy = new Dictionary<uint, int>(stats);
        world.ChangeStatBuff(entity, owner, s => { s.Clear(); foreach (var (id, value) in copy) s[id] = value; });
    }

    public static void RemoveStatBuff(this World world, EntityId entity, object owner) =>
        world.Defer(w =>
        {
            if (StatsOf(w, entity) is { } stats)
            {
                if (stats.RemoveAreaStatBuff(owner))
                    w.Events.Raise(new StatBuffsChanged(entity));
                return;
            }
            if (Fallback.TryGetValue(w, out var map) && map.TryGetValue(entity.Value, out var layers) && layers.Remove(owner))
            {
                if (layers.Count == 0) map.Remove(entity.Value);
                w.Events.Raise(new StatBuffsChanged(entity));
            }
        });

    public static bool HasStatBuffs(this World world, EntityId entity)
    {
        if (StatsOf(world, entity) is { } stats && stats.HasAreaStatBuffs) return true;
        return Fallback.TryGetValue(world, out var map) && map.TryGetValue(entity.Value, out var layers) && layers.Count > 0;
    }

    public static IReadOnlyDictionary<uint, int>? StatBuff(this World world, EntityId entity, object owner)
    {
        if (StatsOf(world, entity) is { } stats && stats.GetAreaStatBuff(owner) is { } found) return found;
        return Fallback.TryGetValue(world, out var map) && map.TryGetValue(entity.Value, out var layers)
            ? layers.GetValueOrDefault(owner) : null;
    }

    public static int StatBuffValue(this World world, EntityId entity, uint stat)
    {
        int total = StatsOf(world, entity)?.GetAreaStatBuffValue(stat) ?? 0;
        if (Fallback.TryGetValue(world, out var map) && map.TryGetValue(entity.Value, out var layers))
        {
            foreach (var layer in layers.Values)
                total = (int)Math.Clamp((long)total + layer.GetValueOrDefault(stat), int.MinValue, int.MaxValue);
        }
        return total;
    }

    public static IReadOnlyDictionary<uint, int>? CombinedStatBuffs(this World world, EntityId entity)
    {
        var fromComp = StatsOf(world, entity)?.CombinedAreaStatBuffs();
        Dictionary<object, Dictionary<uint, int>>? layers = null;
        bool hasFallback = Fallback.TryGetValue(world, out var map) && map.TryGetValue(entity.Value, out layers) && layers.Count > 0;
        if (!hasFallback) return fromComp;
        if (fromComp is null && layers!.Count == 1)
        {
            foreach (var only in layers.Values) return only;
        }
        var combined = new Dictionary<uint, int>();
        AddStatBuffs(world, entity, combined);
        return combined;
    }

    public static void AddStatBuffs(this World world, EntityId entity, IDictionary<uint, int> into)
    {
        StatsOf(world, entity)?.AddAreaStatBuffsInto(into);
        if (Fallback.TryGetValue(world, out var map) && map.TryGetValue(entity.Value, out var layers))
        {
            foreach (var layer in layers.Values)
                foreach (var (id, value) in layer)
                    into[id] = (int)Math.Clamp((into.TryGetValue(id, out int had) ? had : 0L) + value, int.MinValue, int.MaxValue);
        }
    }
}

/// <summary>An entity's stat buffs changed (<see cref="AreaStatBuffs"/>).</summary>
public readonly record struct StatBuffsChanged(EntityId Entity);
