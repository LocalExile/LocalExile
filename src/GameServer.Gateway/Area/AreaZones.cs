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
    /// <summary>Reapply per-occupant effects when an id changes hands without moving.</summary>
    public bool ReenterOnReplacement { get; init; }
    /// <summary>Notify the former members after their owner's zone is detached.</summary>
    public bool NotifyOnOwnerRemoval { get; init; }
    /// <summary>Releases effects held outside the zone when the area retires its owner.</summary>
    public Action? OwnerRemoved { get; init; }

    /// <summary>Updates a retained zone's targeting and callbacks while keeping its init-only setters binary-compatible.</summary>
    public void SetRules(EntityId? follows, Func<EntityId, int?> reach, Action<EntityId>? entered, Action<EntityId>? left)
    {
        var previous = this.follows;
        this.follows = follows;
        if (this.reach != reach) center = null;
        this.reach = reach;
        this.entered = entered;
        this.left = left;
        registered?.Renew(this);
        if (previous is { } id && previous != follows) registered?.Released?.Invoke(id);
    }

    internal readonly HashSet<EntityId> inside = [];
    internal (int X, int Y)? center;
    internal int radius = -1;
    internal object? source;
    internal AreaZones? registered;
    internal long registration, ownerRegistration;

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
    const int DirtyShift = 5;
    readonly List<Zone> zones = [];
    readonly List<Zone> zoneSnapshot = [];
    readonly List<EntityId> near = [];
    readonly List<EntityId> insideSnapshot = [];
    readonly List<EntityId> leftScratch = [];
    readonly HashSet<long> dirtyBuckets = [];
    public AreaGrid Grid => grid;
    bool added, updating;
    long nextRegistration;
    long gridRevision;
    long trackedGridRevision = -1;
    int dirtyMinBx = int.MaxValue, dirtyMaxBx = int.MinValue, dirtyMinBy = int.MaxValue, dirtyMaxBy = int.MinValue;
    int dirtyMaxBody;

    /// <summary>Recheck membership after a change of team or another eligibility change without movement.</summary>
    public void Invalidate() => added = true;

    /// <summary>Marks a walker's movement cell so stationary zones far away can skip rescanning the grid.</summary>
    public void NoteMoved(int x, int y, int body = 0)
    {
        if (body > dirtyMaxBody) dirtyMaxBody = body;
        int bx = x >> DirtyShift, by = y >> DirtyShift;
        if (dirtyBuckets.Add((long)bx << 32 | (uint)by))
        {
            if (bx < dirtyMinBx) dirtyMinBx = bx;
            if (bx > dirtyMaxBx) dirtyMaxBx = bx;
            if (by < dirtyMinBy) dirtyMinBy = by;
            if (by > dirtyMaxBy) dirtyMaxBy = by;
        }
    }

    /// <summary>Marks both endpoints of a walker transition so zones near either cell refresh.</summary>
    public void NoteMoved((int X, int Y) previous, (int X, int Y) current, int body = 0)
    {
        NoteMoved(previous.X, previous.Y, body);
        if (previous != current) NoteMoved(current.X, current.Y, body);
    }

    /// <summary>Records that all grid changes since <paramref name="revisionBefore"/> were reported via <see cref="NoteMoved"/>.</summary>
    public void TrackGridPass(long revisionBefore, bool hadRemovals)
    {
        if (hadRemovals || revisionBefore != gridRevision)
        {
            trackedGridRevision = -1;
            if (hadRemovals) added = true;
            return;
        }
        trackedGridRevision = grid.Revision;
    }

    bool IntersectsDirty((int X, int Y) center, int radius)
    {
        if (dirtyBuckets.Count == 0) return false;
        long expand = Math.Max(0L, radius) + Math.Max(dirtyMaxBody, 16);
        long bx0 = (center.X - expand) >> DirtyShift, bx1 = (center.X + expand) >> DirtyShift;
        if (bx1 < dirtyMinBx || bx0 > dirtyMaxBx) return false;
        long by0 = (center.Y - expand) >> DirtyShift, by1 = (center.Y + expand) >> DirtyShift;
        if (by1 < dirtyMinBy || by0 > dirtyMaxBy) return false;
        if (bx0 < dirtyMinBx) bx0 = dirtyMinBx;
        if (bx1 > dirtyMaxBx) bx1 = dirtyMaxBx;
        if (by0 < dirtyMinBy) by0 = dirtyMinBy;
        if (by1 > dirtyMaxBy) by1 = dirtyMaxBy;
        long spanX = bx1 - bx0 + 1, spanY = by1 - by0 + 1;
        if (spanX > dirtyBuckets.Count || spanY > dirtyBuckets.Count || spanX * spanY > dirtyBuckets.Count)
        {
            foreach (long key in dirtyBuckets)
            {
                int bx = (int)(key >> 32), by = (int)key;
                if (bx >= bx0 && bx <= bx1 && by >= by0 && by <= by1) return true;
            }
            return false;
        }
        for (int bx = (int)bx0; bx <= (int)bx1; bx++)
        {
            long hi = (long)bx << 32;
            for (int by = (int)by0; by <= (int)by1; by++)
                if (dirtyBuckets.Contains(hi | (uint)by)) return true;
        }
        return false;
    }

    void ClearDirty()
    {
        if (dirtyBuckets.Count > 0) dirtyBuckets.Clear();
        dirtyMinBx = int.MaxValue; dirtyMaxBx = int.MinValue;
        dirtyMinBy = int.MaxValue; dirtyMaxBy = int.MinValue;
        dirtyMaxBody = 0;
        trackedGridRevision = -1;
    }

    public int Count => zones.Count;
    internal volatile Action<EntityId>? Released;

    internal bool HasOwner(EntityId owner)
    {
        foreach (var zone in zones)
            if (Contains(zone) && (zone.Owner == owner || zone.Follows == owner)) return true;
        return false;
    }

    internal long RegistrationLimit => Volatile.Read(ref nextRegistration);
    // Retargeting a retained zone claims it for the new owner without interrupting
    // a membership update already in progress.
    internal void Renew(Zone zone) => zone.ownerRegistration = nextRegistration++;
    public bool Contains(Zone zone) => ReferenceEquals(zone.registered, this);

    /// <summary>Adds a zone; its first members come at the next movement update.</summary>
    public Zone Add(Zone zone, object? source = null)
    {
        if (Contains(zone)) return zone;
        zone.registered?.Remove(zone);
        zone.registered = this;
        Renew(zone);
        zone.registration = zone.ownerRegistration;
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

    void Detach(Zone zone)
    {
        zone.registered = null;
        zone.source = null;
        zone.center = null;
        zone.radius = -1;
        zone.inside.Clear();
        if (Released is { } released)
        {
            if (zone.Owner is { } owner) released(owner);
            if (zone.Follows is { } id && id != zone.Owner) released(id);
        }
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
    internal Action? DropOwner(EntityId owner, long before = long.MaxValue)
    {
        Action? released = null;
        for (int i = zones.Count - 1; i >= 0; i--)
        {
            var zone = zones[i];
            if (zone.ownerRegistration < before && (zone.Owner == owner || zone.Follows == owner))
            {
                released += zone.OwnerRemoved;
                if (zone.NotifyOnOwnerRemoval && zone.Left is { } changed && zone.inside.Count > 0)
                {
                    var members = zone.inside.ToArray();
                    released += () => { foreach (var id in members) AreaCleanup.Notify(changed, id); };
                }
                Detach(zone);
                zones.RemoveAt(i);
            }
            else if (zone.ReenterOnReplacement && zone.registration < before && zone.inside.Remove(owner))
            {
                // A replacement at the same point must enter surviving zones afresh.
                added = true;
                if (zone.Left is { } left) released += () => AreaCleanup.Notify(left, owner);
            }
        }
        return released;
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
        bool hasTrackedDirty = trackedGridRevision == revision;
        bool anyGlobal = added || (!hasTrackedDirty && (moved || revision != gridRevision));
        bool anyDirty = !anyGlobal && dirtyBuckets.Count > 0;
        gridRevision = revision;
        added = false;
        zoneSnapshot.Clear();
        zoneSnapshot.AddRange(zones);
        bool completed = false;
        try
        {
            for (int zi = 0; zi < zoneSnapshot.Count; zi++)
            {
                var zone = zoneSnapshot[zi];
                if (!Current(zone)) continue;
                var center = zone.Follows is { } follows && grid.TryGet(follows, out var at, out _) ? at : zone.At;
                int radius = zone.Radius();
                if (!Current(zone)) continue;
                bool zoneMovedOrResized = center != zone.center || radius != zone.radius;
                if (!zoneMovedOrResized && !anyGlobal && (!anyDirty || !IntersectsDirty(center, radius))) continue;
                zone.center = center;
                zone.radius = radius;
                leftScratch.Clear();
                if (zone.inside.Count > 0)
                {
                    insideSnapshot.Clear();
                    foreach (var id in zone.inside) insideSnapshot.Add(id);
                    for (int i = 0; i < insideSnapshot.Count; i++)
                    {
                        if (!Current(zone)) break;
                        var id = insideSnapshot[i];
                        if (!Reaches(zone, id, center, radius)) leftScratch.Add(id);
                    }
                }
                if (leftScratch.Count > 0)
                    for (int i = 0; i < leftScratch.Count; i++)
                    {
                        if (!Current(zone)) break;
                        var id = leftScratch[i];
                        if (zone.inside.Remove(id)) zone.Left?.Invoke(id);
                    }
                if (!Current(zone)) continue;
                near.Clear();
                grid.Near(center, radius, near);
                near.Sort();
                for (int i = 0; i < near.Count; i++)
                {
                    if (!Current(zone)) break;
                    var id = near[i];
                    if (!zone.inside.Contains(id) && Reaches(zone, id, center, radius) && Current(zone))
                    {
                        zone.inside.Add(id);
                        zone.Entered?.Invoke(id);
                    }
                }
            }
            completed = true;
        }
        finally
        {
            zoneSnapshot.Clear();
            ClearDirty();
            if (!completed) added = true;
        }
    }

    bool Reaches(Zone zone, EntityId id, (int X, int Y) center, int radius)
    {
        if (!grid.TryGet(id, out var at, out _) || zone.Reach(id) is not int body) return false;
        long dx = at.X - center.X, dy = at.Y - center.Y, reach = radius + body;
        return dx * dx + dy * dy <= reach * reach;
    }
}
