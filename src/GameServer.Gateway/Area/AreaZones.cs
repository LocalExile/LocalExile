/// <summary>
/// A radius around an entity (it follows its walk) or a fixed point, and the entities inside it: an aura, a ground, a
/// burning radius, a sight range. Who it reaches, and with what body size, is the owner's rule (<see cref="Reach"/>); the
/// area keeps the membership and tells the owner who entered and who left.
/// </summary>
public sealed class Zone
{
    /// <summary>The entity that owns the zone (for automatic cleanup when that entity leaves the area).</summary>
    public EntityId? Owner { get; init; }
    /// <summary>The entity the zone is centred on; null for a zone at <see cref="At"/>.</summary>
    public EntityId? Follows { get; init; }
    /// <summary>The zone's centre when it follows no entity, or when that entity has no position this frame.</summary>
    public (int X, int Y) At { get; set; }
    /// <summary>The radius in cells, read on each membership update (it may change with stats).</summary>
    public required Func<int> Radius { get; init; }
    /// <summary>Whether the zone reaches an entity, and how far its body adds to the radius: null for one it never
    /// reaches (a friend of a hostile aura, a corpse).</summary>
    public required Func<EntityId, int?> Reach { get; init; }
    /// <summary>An entity came inside (in the area's frame, under the area's lock).</summary>
    public Action<EntityId>? Entered { get; init; }
    /// <summary>An entity left, died or was removed.</summary>
    public Action<EntityId>? Left { get; init; }

    internal readonly HashSet<EntityId> inside = [];
    internal (int X, int Y)? center;
    internal int radius = -1;
    internal object? source;

    /// <summary>The entities inside since the last membership update.</summary>
    public IReadOnlyCollection<EntityId> Inside => inside;
    public bool Contains(EntityId id) => inside.Contains(id);
}

/// <summary>
/// The area's zones. Their membership is updated in the movement phase from the area's grid (AreaGrid): a zone is checked
/// again when a walker was added, moved or removed, the zone moved or its radius changed, and only the
/// grid cells its radius overlaps are looked at. Owned by the area's frame, which the movement phase holds
/// while it updates them.
/// </summary>
public sealed class AreaZones(AreaGrid grid)
{
    readonly List<Zone> zones = [];
    readonly List<EntityId> near = [];
    public AreaGrid Grid => grid;
    bool added;
    long gridRevision;

    public int Count => zones.Count;

    /// <summary>Adds a zone; its first members come at the next movement update.</summary>
    public Zone Add(Zone zone, object? source = null)
    {
        zone.source = source;
        zones.Add(zone);
        added = true;
        return zone;
    }

    /// <summary>Removes a zone without telling its owner who left: the owner ends what it gave them itself.</summary>
    public void Remove(Zone zone)
    {
        zones.Remove(zone);
        zone.inside.Clear();
    }

    internal void Drop(object source) => zones.RemoveAll(z => ReferenceEquals(z.source, source));

    /// <summary>Removes every zone owned by or following <paramref name="owner"/> (e.g. a departed player).</summary>
    internal void DropOwner(EntityId owner)
    {
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            var zone = zones[i];
            if (zone.Owner != owner && zone.Follows != owner) continue;
            zone.inside.Clear();
            zones.RemoveAt(i);
        }
    }

    /// <summary>Updates membership after movement, changes already made to the grid, or changes to a zone.
    /// Entrants come in id order.</summary>
    public void Update(bool moved)
    {
        // A spawn or removal can update the grid before the movement pass reports any changes.
        long revision = grid.Revision;
        bool any = added || moved || revision != gridRevision;
        gridRevision = revision;
        added = false;
        foreach (var zone in zones.ToArray())
        {
            var center = zone.Follows is { } follows && grid.TryGet(follows, out var at, out _) ? at : zone.At;
            int radius = zone.Radius();
            if (!any && center == zone.center && radius == zone.radius) continue;
            zone.center = center;
            zone.radius = radius;
            List<EntityId>? left = null;
            foreach (var id in zone.inside)
                if (!Reaches(zone, id, center, radius)) (left ??= []).Add(id);
            if (left is not null)
                foreach (var id in left) { zone.inside.Remove(id); zone.Left?.Invoke(id); }
            near.Clear();
            grid.Near(center, radius, near);
            near.Sort();
            foreach (var id in near)
                if (!zone.inside.Contains(id) && Reaches(zone, id, center, radius))
                {
                    zone.inside.Add(id);
                    zone.Entered?.Invoke(id);
                }
        }
    }

    bool Reaches(Zone zone, EntityId id, (int X, int Y) center, int radius)
    {
        if (!grid.TryGet(id, out var at, out _) || zone.Reach(id) is not int body) return false;
        long dx = at.X - center.X, dy = at.Y - center.Y, reach = radius + body;
        return dx * dx + dy * dy <= reach * reach;
    }
}
