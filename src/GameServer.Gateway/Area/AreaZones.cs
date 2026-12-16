/// <summary>
/// A radius around an entity (it follows its walk) or a fixed point, and the entities inside it: an aura, a ground, a
/// burning radius, a sight range. Who it reaches, and with what body size, is the owner's rule (<see cref="Reach"/>); the
/// area keeps the membership and tells the owner who entered and who left.
/// </summary>
public sealed class Zone
{
    EntityId? follows;
    Func<EntityId, int?> reach = null!;
    Action<EntityId>? entered;
    Action<EntityId>? left;

    /// <summary>The entity that owns the zone (for automatic cleanup when that entity leaves the area).</summary>
    public EntityId? Owner { get; init; }
    /// <summary>The entity the zone is centred on; null for a zone at <see cref="At"/>. Stays init-only for compiled mods;
    /// use <see cref="SetRules"/> to retarget a live zone.</summary>
    public EntityId? Follows { get => follows; init => follows = value; }
    /// <summary>The zone's centre when it follows no entity, or when that entity has no position this frame.</summary>
    public (int X, int Y) At { get; set; }
    /// <summary>The radius in cells, read on each membership update (it may change with stats).</summary>
    public required Func<int> Radius { get; init; }
    /// <summary>Whether the zone reaches an entity, and how far its body adds to the radius: null for one it never
    /// reaches (a friend of a hostile aura, a corpse).</summary>
    public required Func<EntityId, int?> Reach { get => reach; init => reach = value; }
    /// <summary>An entity came inside (in the area's frame, under the area's lock).</summary>
    public Action<EntityId>? Entered { get => entered; init => entered = value; }
    /// <summary>An entity left, died or was removed.</summary>
    public Action<EntityId>? Left { get => left; init => left = value; }

    /// <summary>Updates a retained zone's targeting and callbacks while keeping its init-only setters binary-compatible.</summary>
    public void SetRules(EntityId? follows, Func<EntityId, int?> reach, Action<EntityId>? entered, Action<EntityId>? left)
    {
        this.follows = follows;
        if (this.reach != reach) center = null;
        this.reach = reach;
        this.entered = entered;
        this.left = left;
    }

    internal readonly HashSet<EntityId> inside = [];
    internal (int X, int Y)? center;
    internal int radius = -1;
    internal object? source;
    internal AreaZones? registered;
    internal long registration;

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
    readonly List<EntityId> insideSnapshot = [];
    public AreaGrid Grid => grid;
    bool added, updating;
    long nextRegistration;
    long gridRevision;

    /// <summary>Recheck membership after a change of team or another eligibility change without movement.</summary>
    public void Invalidate() => added = true;

    public int Count => zones.Count;
    public bool Contains(Zone zone) => ReferenceEquals(zone.registered, this);

    /// <summary>Adds a zone; its first members come at the next movement update.</summary>
    public Zone Add(Zone zone, object? source = null)
    {
        if (Contains(zone)) return zone;
        zone.registered?.Remove(zone);
        zone.registered = this;
        zone.registration = nextRegistration++;
        zone.source = source;
        zones.Add(zone);
        added = true;
        return zone;
    }

    /// <summary>Removes a zone without telling its owner who left: the owner ends what it gave them itself.</summary>
    public void Remove(Zone zone)
    {
        if (zones.Remove(zone)) Detach(zone);
    }

    static void Detach(Zone zone)
    {
        zone.registered = null;
        zone.source = null;
        zone.center = null;
        zone.radius = -1;
        zone.inside.Clear();
    }

    internal void Drop(object source)
    {
        for (int i = zones.Count - 1; i >= 0; i--)
            if (ReferenceEquals(zones[i].source, source))
            {
                Detach(zones[i]);
                zones.RemoveAt(i);
            }
    }

    /// <summary>Removes every zone owned by or following <paramref name="owner"/> (e.g. a departed player).</summary>
    internal void DropOwner(EntityId owner)
    {
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            var zone = zones[i];
            if (zone.Owner != owner && zone.Follows != owner) continue;
            Detach(zone);
            zones.RemoveAt(i);
        }
    }

    /// <summary>Updates membership after movement, changes already made to the grid, or changes to a zone.
    /// Entrants come in id order.</summary>
    public void Update(bool moved)
    {
        if (updating) { added = true; return; }
        updating = true;
        try { Refresh(moved); }
        finally { updating = false; }
    }

    void Refresh(bool moved)
    {
        // A callback can remove this zone or another one in the snapshot, even re-registering the same object.
        long limit = nextRegistration;
        bool Current(Zone zone) => Contains(zone) && zone.registration < limit;
        // A spawn or removal can update the grid before the movement pass reports any changes.
        long revision = grid.Revision;
        bool any = added || moved || revision != gridRevision;
        gridRevision = revision;
        added = false;
        foreach (var zone in zones.ToArray())
        {
            if (!Current(zone)) continue;
            var center = zone.Follows is { } follows && grid.TryGet(follows, out var at, out _) ? at : zone.At;
            int radius = zone.Radius();
            if (!Current(zone)) continue;
            if (!any && center == zone.center && radius == zone.radius) continue;
            zone.center = center;
            zone.radius = radius;
            List<EntityId>? left = null;
            if (zone.inside.Count > 0)
            {
                insideSnapshot.Clear();
                foreach (var id in zone.inside) insideSnapshot.Add(id);
                for (int i = 0; i < insideSnapshot.Count; i++)
                {
                    if (!Current(zone)) break;
                    var id = insideSnapshot[i];
                    if (!Reaches(zone, id, center, radius)) (left ??= []).Add(id);
                }
            }
            if (left is not null)
                foreach (var id in left)
                {
                    if (!Current(zone)) break;
                    zone.inside.Remove(id);
                    zone.Left?.Invoke(id);
                }
            if (!Current(zone)) continue;
            near.Clear();
            grid.Near(center, radius, near);
            near.Sort();
            foreach (var id in near)
            {
                if (!Current(zone)) break;
                if (!zone.inside.Contains(id) && Reaches(zone, id, center, radius) && Current(zone))
                {
                    zone.inside.Add(id);
                    zone.Entered?.Invoke(id);
                }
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
