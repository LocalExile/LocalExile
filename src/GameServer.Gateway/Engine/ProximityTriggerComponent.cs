/// <summary>
/// A spatial proximity volume backed directly by <see cref="SpatialGrid"/> (mirrors PoE's native
/// <c>ProximityTrigger</c> component <c>ComponentId.ProximityTrigger = 43</c>, <c>0x141e3c110</c>):
/// tracks which entities are inside a radius around either a followed entity or fixed cell, firing
/// <see cref="Entered"/> and <see cref="Left"/> only when spatial grid revision or center/radius changes.
/// </summary>
public sealed class ProximityZone
{
    public EntityId? Owner { get; init; }
    public EntityId? Follows { get; init; }
    public (int X, int Y) At { get; set; }
    public required Func<int> Radius { get; init; }
    public required Func<EntityId, int?> Reach { get; init; }
    public Action<EntityId>? Entered { get; init; }
    public Action<EntityId>? Left { get; init; }

    internal readonly HashSet<EntityId> inside = [];
    internal (int X, int Y)? center;
    internal int radius = -1;
    internal object? source;

    public IReadOnlyCollection<EntityId> Inside => inside;
    public bool Contains(EntityId id) => inside.Contains(id);
}

/// <summary>
/// Native <c>ProximityTrigger</c> component (<c>ComponentId.ProximityTrigger = 43</c>, <c>0x141e3c110</c>)
/// for entity-owned proximity triggers (auras, sight radii, shrines, banners, grounds).
/// </summary>
public sealed class ProximityTriggerComponent(ProximityZone zone) : Component
{
    public override ComponentId TypeId => ComponentId.ProximityTrigger;
    public ProximityZone Zone { get; } = zone;

    public override void OnInit() => World.Proximity.Add(Zone);
    public override void OnDestroy() => World.Proximity.Remove(Zone);
}

/// <summary>
/// World-level proximity tracker running directly over <see cref="SpatialGrid"/> with zero per-frame allocations
/// when no entity moved and no zone center/radius changed.
/// </summary>
public sealed class ProximityTracker(SpatialGrid grid)
{
    readonly List<ProximityZone> zones = [];
    readonly List<ProximityZone> updateScratch = [];
    readonly List<EntityId> leftScratch = [];
    readonly List<EntityId> nearScratch = [];
    bool added;
    long gridRevision;

    public SpatialGrid Grid => grid;
    public int Count => zones.Count;

    public ProximityZone Add(ProximityZone zone, object? source = null)
    {
        zone.source = source;
        zones.Add(zone);
        added = true;
        return zone;
    }

    public void Remove(ProximityZone zone)
    {
        zones.Remove(zone);
        zone.inside.Clear();
    }

    internal void Drop(object source) => zones.RemoveAll(z => ReferenceEquals(z.source, source));

    internal void DropOwner(EntityId owner)
    {
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            var z = zones[i];
            if (z.Owner != owner && z.Follows != owner) continue;
            z.inside.Clear();
            zones.RemoveAt(i);
        }
    }

    public void Update(bool moved)
    {
        long revision = grid.Revision;
        bool any = added || moved || revision != gridRevision;
        gridRevision = revision;
        added = false;
        if (zones.Count == 0) return;

        updateScratch.Clear();
        updateScratch.AddRange(zones);
        for (int zi = 0; zi < updateScratch.Count; zi++)
        {
            var zone = updateScratch[zi];
            var center = zone.Follows is { } follows && grid.TryGet(follows, out var at, out _) ? at : zone.At;
            int radius = zone.Radius();
            if (!any && center == zone.center && radius == zone.radius) continue;
            zone.center = center;
            zone.radius = radius;

            leftScratch.Clear();
            foreach (var id in zone.inside)
                if (!Reaches(zone, id, center, radius)) leftScratch.Add(id);
            for (int li = 0; li < leftScratch.Count; li++)
            {
                var id = leftScratch[li];
                zone.inside.Remove(id);
                zone.Left?.Invoke(id);
            }

            nearScratch.Clear();
            grid.Near(center, radius, nearScratch);
            if (nearScratch.Count > 1) nearScratch.Sort();
            for (int ni = 0; ni < nearScratch.Count; ni++)
            {
                var id = nearScratch[ni];
                if (!zone.inside.Contains(id) && Reaches(zone, id, center, radius))
                {
                    zone.inside.Add(id);
                    zone.Entered?.Invoke(id);
                }
            }
        }
    }

    bool Reaches(ProximityZone zone, EntityId id, (int X, int Y) center, int radius)
    {
        if (zone.Reach(id) is not { } body) return false;
        if (!grid.TryGet(id, out var at, out _)) return false;
        long dx = at.X - center.X, dy = at.Y - center.Y, limit = (long)radius + body;
        return dx * dx + dy * dy <= limit * limit;
    }
}
