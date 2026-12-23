using System.Runtime.InteropServices;
using GameServer.Data.Terrain;

/// <summary>
/// Where the area's walkers stand, by grid cell: what is near a point is the entities of the few cells its radius
/// overlaps, not a pass over all of them. The movement phase sets every living walker each frame (Set, then
/// <see cref="EndPass"/>); an entity changes bucket only when it crosses into another cell. A walker's body (its
/// radius) is kept with it, and queries widen by the largest body so a big monster's edge is found from its centre.
/// Owned by the area's frame. The ground's items (InstanceGround) have one too: they never move.
/// </summary>
public sealed class AreaGrid
{
    // 16 world cells a side: a few buckets for a skill's radius (18-40), few entities per bucket in a crowd.
    const int Shift = 4;

    readonly Dictionary<long, List<EntityId>> buckets = [];
    readonly Dictionary<EntityId, Entry> entries = [];
    readonly Dictionary<EntityId, GameServer.Core.World.PlayerWalk> paths = [];
    bool relocated;
    int pass;
    long clientTileArrival;

    struct Entry
    {
        public (int X, int Y) At;
        public int Body;
        public int Pass;
        public (int Y, int X) ClientTile;
        public long ClientTileArrival;
    }

    public int Count => entries.Count;
    public long Revision { get; private set; }
    /// <summary>The largest body set so far: queries reach this much past their radius.</summary>
    public int MaxBody { get; private set; }

    static long BucketOf((int X, int Y) at) => (long)(at.X >> Shift) << 32 | (uint)(at.Y >> Shift);
    static (int Y, int X) ClientTileOf((int X, int Y) at) =>
        (at.Y / TilePlacement.CellsPerTile, at.X / TilePlacement.CellsPerTile);

    /// <summary>Where the entity stands; true when it is new or changed position.</summary>
    public bool Set(EntityId id, (int X, int Y) at, int body = 0) => Set(id, at, body, arrive: true);

    // Contacts see a teleport immediately. The client's tile order changes only at placement.
    internal void Relocate(EntityId id, (int X, int Y) at, int body)
    {
        if (entries.TryGetValue(id, out var current) && current.At == at && current.Body == body) return;
        if (Set(id, at, body, arrive: false)) relocated = true;
    }

    bool Set(EntityId id, (int X, int Y) at, int body, bool arrive)
    {
        if (body > MaxBody) MaxBody = body;
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(entries, id, out bool exists);
        if (exists)
        {
            bool moved = entry.At != at;
            if (moved || entry.Body != body) Revision++;
            if (moved)
            {
                long oldBucket = BucketOf(entry.At), bucket = BucketOf(at);
                if (oldBucket != bucket)
                {
                    Unlist(id, oldBucket);
                    List(id, bucket);
                }
                entry.At = at;
            }
            if (arrive && (entry.ClientTileArrival == 0 || entry.ClientTile != ClientTileOf(at)))
            {
                entry.ClientTile = ClientTileOf(at);
                entry.ClientTileArrival = ++clientTileArrival;
            }
            entry.Body = body;
            entry.Pass = pass;
            return moved;
        }
        List(id, BucketOf(at));
        entry = new Entry { At = at, Body = body, Pass = pass, ClientTile = ClientTileOf(at), ClientTileArrival = arrive ? ++clientTileArrival : 0 };
        Revision++;
        return true;
    }

    /// <summary>Ends a pass of <see cref="Set"/>: whoever was not set in it (died, left, removed) goes. True when one went.</summary>
    public bool EndPass() => EndPass(double.NegativeInfinity);

    public double HistoryStart { get; private set; } = double.NegativeInfinity;

    public bool EndPass(double historyStart)
    {
        bool moved = relocated;
        relocated = false;
        if (double.IsFinite(historyStart))
        {
            HistoryStart = historyStart;
            foreach (var (id, walk) in paths)
                if (walk.SettledSince(historyStart)) paths.Remove(id);
        }
        List<EntityId>? gone = null;
        foreach (var (id, entry) in entries)
            if (entry.Pass != pass) (gone ??= []).Add(id);
        pass++;
        if (gone is null) return moved;
        foreach (var id in gone) Remove(id);
        return true;
    }

    public bool Remove(EntityId id)
    {
        paths.Remove(id);
        if (!entries.Remove(id, out var entry)) return false;
        Unlist(id, BucketOf(entry.At));
        Revision++;
        return true;
    }

    /// <summary>The client's tile scan order: row, column, then order of entry to that tile. A position ahead of
    /// the last grid pass ranks after walkers that have already arrived there.</summary>
    public (int Y, int X, long Arrival, EntityId Id) ClientTileScanOrder(EntityId id, (int X, int Y) at)
    {
        var tile = ClientTileOf(at);
        long arrival = entries.TryGetValue(id, out var entry) && entry.ClientTileArrival != 0 && entry.ClientTile == tile
            ? entry.ClientTileArrival : long.MaxValue;
        return (tile.Y, tile.X, arrival, id);
    }

    public bool TryGet(EntityId id, out (int X, int Y) at, out int body)
    {
        if (entries.TryGetValue(id, out var entry)) { (at, body) = (entry.At, entry.Body); return true; }
        (at, body) = (default, 0);
        return false;
    }

    static bool WithinReach((int X, int Y) at, (int X, int Y) center, int radius, int body)
    {
        long r = (long)radius + body;
        if (r < 0) return false;
        long dx = (long)at.X - center.X, dy = (long)at.Y - center.Y;
        long ax = Math.Abs(dx), ay = Math.Abs(dy);
        if (ax > r || ay > r) return false;
        if (r <= int.MaxValue) return dx * dx + dy * dy <= r * r;
        return (UInt128)(ulong)ax * (ulong)ax + (UInt128)(ulong)ay * (ulong)ay <= (UInt128)(ulong)r * (ulong)r;
    }

    /// <summary>Adds to <paramref name="into"/> every entity whose body reaches within <paramref name="radius"/> of
    /// <paramref name="center"/> (centre distance at most radius plus its body).</summary>
    public void Near((int X, int Y) center, int radius, List<EntityId> into)
    {
        if (entries.Count == 0) return;
        long reach = Math.Max(0L, radius) + MaxBody;
        long x0 = ((long)center.X - reach) >> Shift, x1 = ((long)center.X + reach) >> Shift;
        long y0 = ((long)center.Y - reach) >> Shift, y1 = ((long)center.Y + reach) >> Shift;
        long spanX = x1 - x0 + 1, spanY = y1 - y0 + 1;
        if (spanX > entries.Count || spanY > entries.Count || spanX * spanY > entries.Count)
        {
            foreach (var (id, entry) in entries)
                if (WithinReach(entry.At, center, radius, entry.Body)) into.Add(id);
            return;
        }
        for (long x = x0; x <= x1; x++)
            for (long y = y0; y <= y1; y++)
            {
                if (!buckets.TryGetValue((long)(int)x << 32 | (uint)(int)y, out var list)) continue;
                foreach (var id in list)
                {
                    var entry = entries[id];
                    if (WithinReach(entry.At, center, radius, entry.Body)) into.Add(id);
                }
            }
    }

    internal void TrackPath(EntityId id, GameServer.Core.World.PlayerWalk walk) => paths[id] = walk;

    // Neither a slide nor a re-timed walk has a speed limit. Until the entire sweep interval
    // is at rest, include its owner even outside the usual margin. Exact tests stay with callers.
    public void NearWalkers((int X, int Y) center, int radius, List<EntityId> into)
    {
        Near(center, radius, into);
        foreach (var id in paths.Keys)
        {
            if (!entries.TryGetValue(id, out var entry)) continue;
            if (!WithinReach(entry.At, center, radius, entry.Body)) into.Add(id);
        }
    }

    // Entity centres in the inclusive rectangle. Adjacent strips can share a bucket, but never an entity.
    internal void InRectangle(int left, int top, int right, int bottom, List<EntityId> into)
    {
        if (left > right || top > bottom) return;
        // A huge rectangle has more buckets than there are entities.
        if (((long)(right >> Shift) - (left >> Shift) + 1) * ((long)(bottom >> Shift) - (top >> Shift) + 1) > entries.Count)
        {
            foreach (var (id, entry) in entries)
                if (entry.At.X >= left && entry.At.X <= right && entry.At.Y >= top && entry.At.Y <= bottom) into.Add(id);
            return;
        }
        for (int x = left >> Shift; x <= right >> Shift; x++)
            for (int y = top >> Shift; y <= bottom >> Shift; y++)
            {
                if (!buckets.TryGetValue((long)x << 32 | (uint)y, out var list)) continue;
                foreach (var id in list)
                {
                    var at = entries[id].At;
                    if (at.X >= left && at.X <= right && at.Y >= top && at.Y <= bottom) into.Add(id);
                }
            }
    }

    void List(EntityId id, long bucket)
    {
        if (!buckets.TryGetValue(bucket, out var list)) buckets[bucket] = list = [];
        list.Add(id);
    }

    void Unlist(EntityId id, long bucket)
    {
        var list = buckets[bucket];
        int at = list.IndexOf(id);
        list[at] = list[^1];
        list.RemoveAt(list.Count - 1);
        if (list.Count == 0) buckets.Remove(bucket);
    }
}
