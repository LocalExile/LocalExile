using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GameServer.Data.Terrain;

/// <summary>
/// 1:1 port of Path of Exile's native world spatial grid (<c>World + 0x180</c>, <c>0x141d7fb50</c>, <c>0x141e320e0</c>,
/// <c>0x141e4b3a0</c>). Divides the area into 23×23 world-cell tiles (<see cref="TileSize"/> = <c>0x17</c>).
/// Each tile stores a contiguous rank-sorted array of <see cref="SpatialEntry"/> records.
/// <para>
/// Positioned entities (<see cref="PositionedComponent"/>) carry an intrusive grid token
/// (<c>GridTileX, GridTileY, GridSlot</c>, with <see cref="UnlinkedTile"/> = <c>0x7fffffff</c>) matching
/// <c>Positioned + 0x2c4</c> (<c>0x141e320e0</c>), enabling O(1) zero-hash intra-tile updates and removals.
/// </para>
/// </summary>
public sealed class SpatialGrid
{
    public const int TileSize = TilePlacement.CellsPerTile; // 23 world cells (0x17)
    public const int UnlinkedTile = int.MaxValue;           // 0x7fffffff in Positioned::RemoveFromGrid (0x141e320e0)
    const int DefaultFlatDim = 64;                          // 1472×1472 cells
    const int MaxFlatDim = 256;                             // 5888×5888 cells

    public const byte RankBlockingActor = 0; // dynamic blocking actors (players, living monsters, totems)
    public const byte RankBarrier = 1;       // special colliders / walls / TriggerableBlockage
    public const byte RankNonBlocking = 2;   // non-blocking actors / GroundEffect / area objects
    public const byte RankStatic = 3;        // static world objects / WorldItem / chests / shrines / portals
    public const byte RankSector = 4;        // multi-tile sectors
    public const byte RankMask = 0x7f;
    public const byte HiddenFlag = 0x80;

    public struct SpatialEntry
    {
        public EntityId Id;
        public int X;
        public int Y;
        public int Body;
        public byte Rank;
        public object? Entity;
        internal PositionedComponent? Positioned;
    }

    public delegate bool SpatialVisitor<TState>(in SpatialEntry entry, ref TState state);

    struct TileBucket
    {
        public SpatialEntry[]? Entries;
        public int Count;
    }

    struct IndexEntry
    {
        public int Tx;
        public int Ty;
        public int Slot;
        public int Pass;
        public long ClientTileArrival;
    }

    TileBucket[] flatBuckets;
    int flatWidth;
    int flatHeight;
    Dictionary<long, TileBucket>? overflowBuckets;
    readonly Dictionary<EntityId, IndexEntry> entries = [];
    readonly List<EntityId> endPassGone = [];
    int pass;
    long clientTileArrival;

    public SpatialGrid()
    {
        flatWidth = DefaultFlatDim;
        flatHeight = DefaultFlatDim;
        flatBuckets = new TileBucket[flatWidth * flatHeight];
    }

    public int Count => entries.Count;
    internal long Revision { get; private set; }

    /// <summary>The largest body radius registered so far: spatial queries expand their tile bounds by this much.</summary>
    public int MaxBody { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TileCoord(int cell) => cell >= 0 ? cell / TileSize : -(((-cell - 1) / TileSize) + 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long OverflowKey(int tx, int ty) => ((long)tx << 32) | (uint)ty;

    void EnsureFlatCapacity(int tx, int ty)
    {
        if (tx < 0 || ty < 0 || tx >= MaxFlatDim || ty >= MaxFlatDim) return;
        if (tx < flatWidth && ty < flatHeight) return;
        int newW = flatWidth;
        int newH = flatHeight;
        while (newW <= tx && newW < MaxFlatDim) newW = Math.Min(MaxFlatDim, newW * 2);
        while (newH <= ty && newH < MaxFlatDim) newH = Math.Min(MaxFlatDim, newH * 2);
        var grown = new TileBucket[newW * newH];
        for (int y = 0; y < flatHeight; y++)
            Array.Copy(flatBuckets, y * flatWidth, grown, y * newW, flatWidth);
        flatBuckets = grown;
        flatWidth = newW;
        flatHeight = newH;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool IsFlat(int tx, int ty) => (uint)tx < (uint)flatWidth && (uint)ty < (uint)flatHeight;

    // ---- Intrusive PositionedComponent fast path (0x141e320e0 / 0x141e35a50 — zero dictionary hashing) ----

    /// <summary>
    /// Inserts or updates a <see cref="PositionedComponent"/> using its intrusive tile/slot token
    /// (O(1) with zero dictionary lookups when moving inside the same 23×23 tile).
    /// </summary>
    public bool UpdatePositioned(PositionedComponent pos)
    {
        int x = pos.GridX;
        int y = pos.GridY;
        int body = pos.Size;
        byte rank = pos.Rank;
        if (body > MaxBody) MaxBody = body;

        var entityId = pos.Owner.EntityId;
        int tx = TileCoord(x), ty = TileCoord(y);
        if (pos.GridTileX != UnlinkedTile)
        {
            if (pos.GridTileX == tx && pos.GridTileY == ty)
            {
                ref var bucket = ref GetExistingBucketRef(tx, ty);
                int slotIdx = pos.GridSlot;
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref bucket)
                    && bucket.Entries is { } arr && (uint)slotIdx < (uint)bucket.Count
                    && arr[slotIdx].Id == entityId)
                {
                    ref var slot = ref arr[slotIdx];
                    bool moved = slot.X != x || slot.Y != y;
                    bool rankChanged = slot.Rank != rank;
                    if (moved || slot.Body != body || rankChanged) Revision++;
                    slot.X = x;
                    slot.Y = y;
                    slot.Body = body;
                    slot.Entity = pos.SpatialPayload ?? pos.Owner;
                    slot.Positioned = pos;
                    if (rankChanged)
                    {
                        slot.Rank = rank;
                        int newSlot = ReorderSlotInBucket(ref bucket, slotIdx);
                        pos.GridSlot = newSlot;
                        if (entries.TryGetValue(entityId, out var ie))
                        {
                            ie.Slot = newSlot;
                            ie.Pass = pass;
                            entries[entityId] = ie;
                        }
                    }
                    pos.GridPass = pass;
                    return moved;
                }
                // Intrusive token fell out of sync with bucket: reconcile cleanly via index.
                Remove(entityId);
                pos.GridTileX = UnlinkedTile;
                pos.GridTileY = UnlinkedTile;
                pos.GridSlot = -1;
            }
            else
            {
                // Crossed tile boundary: O(1) remove from old tile using intrusive token (with safe fallback).
                if (!TryRemoveSlotForEntity(pos.GridTileX, pos.GridTileY, pos.GridSlot, entityId))
                    Remove(entityId);
                int inserted = InsertIntoBucket(tx, ty, new SpatialEntry
                {
                    Id = entityId,
                    X = x,
                    Y = y,
                    Body = body,
                    Rank = rank,
                    Entity = pos.SpatialPayload ?? pos.Owner,
                    Positioned = pos,
                });
                pos.GridTileX = tx;
                pos.GridTileY = ty;
                pos.GridSlot = inserted;
                pos.GridPass = pass;
                entries[entityId] = new IndexEntry
                {
                    Tx = tx,
                    Ty = ty,
                    Slot = inserted,
                    Pass = pass,
                    ClientTileArrival = ++clientTileArrival,
                };
                Revision++;
                return true;
            }
        }

        // First insertion via PositionedComponent: if MarkTileEntry/Set already registered this EntityId,
        // reconcile/link that entry instead of inserting a duplicate into the bucket.
        if (entries.TryGetValue(entityId, out var existingIdx))
        {
            if (existingIdx.Tx == tx && existingIdx.Ty == ty)
            {
                ref var bucket = ref GetExistingBucketRef(tx, ty);
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref bucket)
                    && bucket.Entries is { } arr && (uint)existingIdx.Slot < (uint)bucket.Count
                    && arr[existingIdx.Slot].Id == entityId)
                {
                    ref var slot = ref arr[existingIdx.Slot];
                    bool moved = slot.X != x || slot.Y != y;
                    bool rankChanged = slot.Rank != rank;
                    slot.X = x;
                    slot.Y = y;
                    slot.Body = body;
                    slot.Entity = pos.SpatialPayload ?? pos.Owner;
                    slot.Positioned = pos;
                    int finalSlot = existingIdx.Slot;
                    if (rankChanged)
                    {
                        slot.Rank = rank;
                        finalSlot = ReorderSlotInBucket(ref bucket, existingIdx.Slot);
                    }
                    pos.GridTileX = tx;
                    pos.GridTileY = ty;
                    pos.GridSlot = finalSlot;
                    pos.GridPass = pass;
                    existingIdx.Slot = finalSlot;
                    existingIdx.Pass = pass;
                    entries[entityId] = existingIdx;
                    Revision++;
                    return moved;
                }
            }
            Remove(entityId);
        }

        // Fresh insertion into grid.
        int newIdx = InsertIntoBucket(tx, ty, new SpatialEntry
        {
            Id = entityId,
            X = x,
            Y = y,
            Body = body,
            Rank = rank,
            Entity = pos.SpatialPayload ?? pos.Owner,
            Positioned = pos,
        });
        pos.GridTileX = tx;
        pos.GridTileY = ty;
        pos.GridSlot = newIdx;
        pos.GridPass = pass;
        entries[entityId] = new IndexEntry
        {
            Tx = tx,
            Ty = ty,
            Slot = newIdx,
            Pass = pass,
            ClientTileArrival = ++clientTileArrival,
        };
        Revision++;
        return true;
    }

    /// <summary>
    /// Removes a <see cref="PositionedComponent"/> from the spatial grid in O(1) using its stored tile token
    /// (1:1 port of <c>Positioned::RemoveFromGrid</c>, <c>0x141e320e0</c>).
    /// </summary>
    public bool RemovePositioned(PositionedComponent pos)
    {
        if (pos.GridTileX == UnlinkedTile) return false;
        var entityId = pos.Owner.EntityId;
        int oldTx = pos.GridTileX, oldTy = pos.GridTileY, oldSlot = pos.GridSlot;
        pos.GridTileX = UnlinkedTile;
        pos.GridTileY = UnlinkedTile;
        pos.GridSlot = -1;
        if (!TryRemoveSlotForEntity(oldTx, oldTy, oldSlot, entityId))
            return Remove(entityId);
        entries.Remove(entityId);
        Revision++;
        return true;
    }

    // ---- General entity-ID spatial API (for non-Positioned legacy callers / multi-tile ground patches) ----

    public bool Set(EntityId id, (int X, int Y) at, int body = 0) =>
        Set(id, at, body, entity: null, rank: RankBlockingActor);

    public bool Set(EntityId id, (int X, int Y) at, int body, object? entity, byte rank = RankBlockingActor)
    {
        if (body > MaxBody) MaxBody = body;
        int tx = TileCoord(at.X), ty = TileCoord(at.Y);
        if (entries.TryGetValue(id, out var index))
        {
            if (index.Tx == tx && index.Ty == ty)
            {
                ref var bucket = ref GetExistingBucketRef(tx, ty);
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref bucket)
                    && bucket.Entries is { } arr && (uint)index.Slot < (uint)bucket.Count
                    && arr[index.Slot].Id == id)
                {
                    ref var slot = ref arr[index.Slot];
                    bool moved = slot.X != at.X || slot.Y != at.Y;
                    bool rankChanged = slot.Rank != rank;
                    if (moved || slot.Body != body || rankChanged) Revision++;
                    slot.X = at.X;
                    slot.Y = at.Y;
                    slot.Body = body;
                    if (entity is not null) slot.Entity = entity;
                    var existingPos = slot.Positioned;
                    if (rankChanged)
                    {
                        slot.Rank = rank;
                        int newSlot = ReorderSlotInBucket(ref bucket, index.Slot);
                        index.Slot = newSlot;
                        if (existingPos is not null) existingPos.GridSlot = newSlot;
                    }
                    index.Pass = pass;
                    entries[id] = index;
                    return moved;
                }
                Remove(id);
            }
            else
            {
                object? existingEntity = entity;
                PositionedComponent? existingPos = null;
                ref var oldBucket = ref GetExistingBucketRef(index.Tx, index.Ty);
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref oldBucket)
                    && oldBucket.Entries is { } oldArr && (uint)index.Slot < (uint)oldBucket.Count
                    && oldArr[index.Slot].Id == id)
                {
                    existingEntity ??= oldArr[index.Slot].Entity;
                    existingPos = oldArr[index.Slot].Positioned;
                    RemoveFromBucket(index.Tx, index.Ty, index.Slot);
                }
                else
                {
                    Remove(id);
                }
                int newSlotIdx = InsertIntoBucket(tx, ty, new SpatialEntry
                {
                    Id = id,
                    X = at.X,
                    Y = at.Y,
                    Body = body,
                    Rank = rank,
                    Entity = existingEntity,
                    Positioned = existingPos,
                });
                entries[id] = new IndexEntry
                {
                    Tx = tx,
                    Ty = ty,
                    Slot = newSlotIdx,
                    Pass = pass,
                    ClientTileArrival = ++clientTileArrival,
                };
                if (existingPos is not null)
                {
                    existingPos.GridTileX = tx;
                    existingPos.GridTileY = ty;
                    existingPos.GridSlot = newSlotIdx;
                }
                Revision++;
                return true;
            }
        }

        int insertedSlot = InsertIntoBucket(tx, ty, new SpatialEntry
        {
            Id = id,
            X = at.X,
            Y = at.Y,
            Body = body,
            Rank = rank,
            Entity = entity,
            Positioned = entity as PositionedComponent,
        });
        entries[id] = new IndexEntry
        {
            Tx = tx,
            Ty = ty,
            Slot = insertedSlot,
            Pass = pass,
            ClientTileArrival = ++clientTileArrival,
        };
        Revision++;
        return true;
    }

    public bool Remove(EntityId id)
    {
        if (!entries.Remove(id, out var index)) return false;
        ref var bucket = ref GetExistingBucketRef(index.Tx, index.Ty);
        if (!Unsafe.IsNullRef(ref bucket) && bucket.Entries is { } arr && (uint)index.Slot < (uint)bucket.Count)
        {
            var pos = arr[index.Slot].Positioned;
            if (pos is not null)
            {
                pos.GridTileX = UnlinkedTile;
                pos.GridTileY = UnlinkedTile;
                pos.GridSlot = -1;
            }
            RemoveFromBucket(index.Tx, index.Ty, index.Slot);
        }
        Revision++;
        return true;
    }

    public void BeginPass() => pass++;
    internal int CurrentPass => pass;

    public bool EndPass()
    {
        endPassGone.Clear();
        foreach (var (id, index) in entries)
        {
            if (index.Pass == pass) continue;
            ref var bucket = ref GetExistingBucketRef(index.Tx, index.Ty);
            if (Unsafe.IsNullRef(ref bucket) || bucket.Entries is not { } arr || (uint)index.Slot >= (uint)bucket.Count)
            {
                endPassGone.Add(id);
                continue;
            }
            ref readonly var entry = ref arr[index.Slot];
            if (entry.Positioned is { } pos && pos.GridPass == pass) continue;
            if ((entry.Rank & RankMask) > RankBarrier) continue;
            endPassGone.Add(id);
        }
        for (int i = 0; i < endPassGone.Count; i++) Remove(endPassGone[i]);
        return endPassGone.Count > 0;
    }

    public bool Contains(EntityId id) => entries.ContainsKey(id);

    /// <summary>Records when an entity entered its current 23×23 tile (matching native PoE tile-bucket arrival order).</summary>
    public void MarkTileEntry(EntityId id, (int X, int Y) at)
    {
        int tx = TileCoord(at.X), ty = TileCoord(at.Y);
        if (entries.TryGetValue(id, out var index))
        {
            if (index.Tx != tx || index.Ty != ty)
            {
                SpatialEntry existing;
                ref var oldBucket = ref GetExistingBucketRef(index.Tx, index.Ty);
                if (!Unsafe.IsNullRef(ref oldBucket) && oldBucket.Entries is { } oldArr
                    && (uint)index.Slot < (uint)oldBucket.Count && oldArr[index.Slot].Id == id)
                {
                    existing = oldArr[index.Slot];
                    RemoveFromBucket(index.Tx, index.Ty, index.Slot);
                }
                else
                {
                    existing = new SpatialEntry { Id = id, Rank = RankBlockingActor };
                    Remove(id);
                }
                existing.X = at.X;
                existing.Y = at.Y;
                int newSlot = InsertIntoBucket(tx, ty, existing);
                index.Tx = tx;
                index.Ty = ty;
                index.Slot = newSlot;
                index.ClientTileArrival = ++clientTileArrival;
                entries[id] = index;
                if (existing.Positioned is { } p)
                {
                    p.GridTileX = tx;
                    p.GridTileY = ty;
                    p.GridSlot = newSlot;
                }
                Revision++;
            }
            return;
        }
        int slot = InsertIntoBucket(tx, ty, new SpatialEntry { Id = id, X = at.X, Y = at.Y, Rank = RankBlockingActor });
        entries[id] = new IndexEntry { Tx = tx, Ty = ty, Slot = slot, Pass = pass, ClientTileArrival = ++clientTileArrival };
        Revision++;
    }

    /// <summary>Returns PoE's native 23×23 tile scan sort key (row-major tile Y, tile X, then arrival order).</summary>
    public (int TileY, int TileX, long Arrival, uint Id) ClientTileScanOrder(EntityId id, (int X, int Y) at)
    {
        if (TryGetClientTileOrder(id, out int tx, out int ty, out long arrival))
            return (ty, tx, arrival, id.Value);
        return (TileCoord(at.Y), TileCoord(at.X), long.MaxValue, id.Value);
    }

    public List<T> OrderInClientTileScan<T>(IEnumerable<T> items, Func<T, EntityId> idOf, Func<T, (int X, int Y)> atOf)
    {
        var list = items is List<T> existing ? new List<T>(existing) : [.. items];
        if (list.Count > 1)
            list.Sort((a, b) => ClientTileScanOrder(idOf(a), atOf(a)).CompareTo(ClientTileScanOrder(idOf(b), atOf(b))));
        return list;
    }

    /// <summary>Registers a multi-tile non-blocking area object across explicit 23×23 tile bounds.</summary>
    public void AddAreaObject(EntityId id, int minTx, int maxTx, int minTy, int maxTy, int centerX, int centerY, int radius, object payload, byte rank = RankNonBlocking)
    {
        var entry = new SpatialEntry { Id = id, X = centerX, Y = centerY, Body = radius, Rank = rank, Entity = payload };
        for (int ty = minTy; ty <= maxTy; ty++)
            for (int tx = minTx; tx <= maxTx; tx++)
                InsertIntoBucket(tx, ty, entry, updateIndex: false);
        Revision++;
    }

    /// <summary>Removes a multi-tile area object previously registered with <see cref="AddAreaObject"/>.</summary>
    public void RemoveAreaObject(int minTx, int maxTx, int minTy, int maxTy, object payload)
    {
        for (int ty = minTy; ty <= maxTy; ty++)
        {
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                if (!TryGetBucket(tx, ty, out var arr, out int count) || count == 0) continue;
                for (int i = count - 1; i >= 0; i--)
                    if (ReferenceEquals(arr![i].Entity, payload))
                        RemoveFromBucket(tx, ty, i, updateIndex: false);
            }
        }
        Revision++;
    }

    public bool TryGet(EntityId id, out (int X, int Y) at, out int body)
    {
        if (entries.TryGetValue(id, out var index))
        {
            ref var bucket = ref GetExistingBucketRef(index.Tx, index.Ty);
            ref var slot = ref bucket.Entries![index.Slot];
            at = (slot.X, slot.Y);
            body = slot.Body;
            return true;
        }
        at = default;
        body = 0;
        return false;
    }

    public bool TryGetClientTileOrder(EntityId id, out int tileX, out int tileY, out long arrival)
    {
        if (entries.TryGetValue(id, out var index))
        {
            tileX = index.Tx;
            tileY = index.Ty;
            arrival = index.ClientTileArrival;
            return true;
        }
        tileX = tileY = 0;
        arrival = 0;
        return false;
    }

    /// <summary>Zero-allocation spatial visitor over every entry in 23×23 tiles overlapping <paramref name="center"/> ± (<paramref name="radius"/> + <see cref="MaxBody"/>).</summary>
    public void ForEachNear<TState>((int X, int Y) center, int radius, byte maxRank, ref TState state, SpatialVisitor<TState> visit)
    {
        int reach = Math.Max(0, radius) + MaxBody;
        int minTx = TileCoord(center.X - reach), maxTx = TileCoord(center.X + reach);
        int minTy = TileCoord(center.Y - reach), maxTy = TileCoord(center.Y + reach);
        for (int ty = minTy; ty <= maxTy; ty++)
        {
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                if (!TryGetBucket(tx, ty, out var arr, out int count) || count == 0) continue;
                for (int i = 0; i < count; i++)
                {
                    ref readonly var e = ref arr![i];
                    byte r = (byte)(e.Rank & RankMask);
                    if (r > maxRank) break;
                    if ((e.Rank & HiddenFlag) != 0) continue;
                    if (!visit(in e, ref state)) return;
                }
            }
        }
    }

    /// <summary>Zero-allocation spatial visitor over entries in one 23×23 tile matching <paramref name="minRank"/>..=<paramref name="maxRank"/>.</summary>
    public void ForEachInTile<TState>(int tx, int ty, byte minRank, byte maxRank, ref TState state, SpatialVisitor<TState> visit)
    {
        if (!TryGetBucket(tx, ty, out var arr, out int count) || count == 0) return;
        for (int i = 0; i < count; i++)
        {
            ref readonly var e = ref arr![i];
            byte r = (byte)(e.Rank & RankMask);
            if (r > maxRank) break;
            if (r < minRank || (e.Rank & HiddenFlag) != 0) continue;
            if (!visit(in e, ref state)) return;
        }
    }

    /// <summary>Zero-allocation spatial visitor over an axis-aligned cell box.</summary>
    public void ForEachInBox<TState>(int minX, int minY, int maxX, int maxY, byte maxRank, ref TState state, SpatialVisitor<TState> visit)
    {
        int minTx = TileCoord(minX - MaxBody), maxTx = TileCoord(maxX + MaxBody);
        int minTy = TileCoord(minY - MaxBody), maxTy = TileCoord(maxY + MaxBody);
        for (int ty = minTy; ty <= maxTy; ty++)
        {
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                if (!TryGetBucket(tx, ty, out var arr, out int count) || count == 0) continue;
                for (int i = 0; i < count; i++)
                {
                    ref readonly var e = ref arr![i];
                    byte r = (byte)(e.Rank & RankMask);
                    if (r > maxRank) break;
                    if ((e.Rank & HiddenFlag) != 0) continue;
                    if (!visit(in e, ref state)) return;
                }
            }
        }
    }

    public void InRectangle(int minX, int minY, int maxX, int maxY, List<EntityId> into, byte maxRank = RankBlockingActor)
    {
        if (minX > maxX || minY > maxY) return;
        int minTx = TileCoord(minX), maxTx = TileCoord(maxX);
        int minTy = TileCoord(minY), maxTy = TileCoord(maxY);
        for (int ty = minTy; ty <= maxTy; ty++)
        {
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                if (!TryGetBucket(tx, ty, out var arr, out int count) || count == 0) continue;
                for (int i = 0; i < count; i++)
                {
                    ref readonly var e = ref arr![i];
                    byte r = (byte)(e.Rank & RankMask);
                    if (r > maxRank) break;
                    if ((e.Rank & HiddenFlag) != 0) continue;
                    if (e.X >= minX && e.X <= maxX && e.Y >= minY && e.Y <= maxY)
                        into.Add(e.Id);
                }
            }
        }
    }

    public void Near((int X, int Y) center, int radius, List<EntityId> into, byte maxRank = RankBlockingActor)
    {
        ForEachNear(center, radius, maxRank, ref into, static (in SpatialEntry e, ref List<EntityId> dst) =>
        {
            dst.Add(e.Id);
            return true;
        });
    }

    public List<EntityId> Near((int X, int Y) center, int radius, byte maxRank = RankBlockingActor)
    {
        var result = new List<EntityId>();
        Near(center, radius, result, maxRank);
        return result;
    }

    /// <summary>Registers a multi-tile non-blocking object (e.g. a ground effect) across every 23×23 tile its radius covers.</summary>
    public void AddMultiTile(EntityId id, int centerX, int centerY, int radius, object payload, byte rank = RankNonBlocking)
    {
        int r = Math.Max(0, radius);
        int minTx = TileCoord(centerX - r), maxTx = TileCoord(centerX + r);
        int minTy = TileCoord(centerY - r), maxTy = TileCoord(centerY + r);
        var entry = new SpatialEntry { Id = id, X = centerX, Y = centerY, Body = r, Rank = rank, Entity = payload };
        for (int ty = minTy; ty <= maxTy; ty++)
            for (int tx = minTx; tx <= maxTx; tx++)
                InsertIntoBucket(tx, ty, entry, updateIndex: false);
        Revision++;
    }

    /// <summary>Removes a multi-tile object previously registered with <see cref="AddMultiTile"/>.</summary>
    public void RemoveMultiTile(EntityId id, int centerX, int centerY, int radius, object? payload = null)
    {
        int r = Math.Max(0, radius);
        int minTx = TileCoord(centerX - r), maxTx = TileCoord(centerX + r);
        int minTy = TileCoord(centerY - r), maxTy = TileCoord(centerY + r);
        for (int ty = minTy; ty <= maxTy; ty++)
        {
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                if (!TryGetBucket(tx, ty, out var arr, out int count) || count == 0) continue;
                for (int i = count - 1; i >= 0; i--)
                {
                    if (arr![i].Id == id && (payload is null || ReferenceEquals(arr[i].Entity, payload)))
                        RemoveFromBucket(tx, ty, i, updateIndex: false);
                }
            }
        }
        Revision++;
    }

    public void Clear()
    {
        Array.Clear(flatBuckets, 0, flatBuckets.Length);
        overflowBuckets?.Clear();
        entries.Clear();
        MaxBody = 0;
        Revision++;
    }

    // ---- Bucket internals ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool TryGetBucket(int tx, int ty, out SpatialEntry[]? arr, out int count)
    {
        if (IsFlat(tx, ty))
        {
            ref var b = ref flatBuckets[ty * flatWidth + tx];
            arr = b.Entries;
            count = b.Count;
            return count > 0;
        }
        if (overflowBuckets is not null && overflowBuckets.TryGetValue(OverflowKey(tx, ty), out var ob))
        {
            arr = ob.Entries;
            count = ob.Count;
            return count > 0;
        }
        arr = null;
        count = 0;
        return false;
    }

    ref TileBucket GetExistingBucketRef(int tx, int ty)
    {
        if (IsFlat(tx, ty))
            return ref flatBuckets[ty * flatWidth + tx];
        if (overflowBuckets is null)
            return ref Unsafe.NullRef<TileBucket>();
        return ref CollectionsMarshal.GetValueRefOrNullRef(overflowBuckets, OverflowKey(tx, ty));
    }

    bool TryRemoveSlotForEntity(int tx, int ty, int slotIndex, EntityId entityId)
    {
        ref var bucket = ref GetExistingBucketRef(tx, ty);
        if (Unsafe.IsNullRef(ref bucket) || bucket.Entries is not { } arr || bucket.Count == 0)
            return false;
        if ((uint)slotIndex < (uint)bucket.Count && arr[slotIndex].Id == entityId)
        {
            RemoveFromBucket(tx, ty, slotIndex);
            return true;
        }
        for (int i = 0; i < bucket.Count; i++)
        {
            if (arr[i].Id == entityId)
            {
                RemoveFromBucket(tx, ty, i);
                return true;
            }
        }
        return false;
    }

    ref TileBucket GetOrAddBucketRef(int tx, int ty)
    {
        EnsureFlatCapacity(tx, ty);
        if (IsFlat(tx, ty))
            return ref flatBuckets[ty * flatWidth + tx];
        overflowBuckets ??= [];
        return ref CollectionsMarshal.GetValueRefOrAddDefault(overflowBuckets, OverflowKey(tx, ty), out _);
    }

    int InsertIntoBucket(int tx, int ty, in SpatialEntry entry, bool updateIndex = true)
    {
        ref var bucket = ref GetOrAddBucketRef(tx, ty);
        var arr = bucket.Entries;
        int count = bucket.Count;
        if (arr is null)
            bucket.Entries = arr = new SpatialEntry[4];
        else if (count == arr.Length)
        {
            Array.Resize(ref arr, arr.Length * 2);
            bucket.Entries = arr;
        }

        byte rank = (byte)(entry.Rank & RankMask);
        int insertAt = count;
        while (insertAt > 0 && (arr[insertAt - 1].Rank & RankMask) > rank)
            insertAt--;

        if (insertAt < count)
        {
            Array.Copy(arr, insertAt, arr, insertAt + 1, count - insertAt);
            for (int i = insertAt + 1; i <= count; i++)
                SyncSlotAfterShift(in arr[i], i, updateIndex);
        }

        arr[insertAt] = entry;
        bucket.Count = count + 1;
        return insertAt;
    }

    void RemoveFromBucket(int tx, int ty, int slotIndex, bool updateIndex = true)
    {
        ref var bucket = ref GetExistingBucketRef(tx, ty);
        if (Unsafe.IsNullRef(ref bucket) || bucket.Entries is not { } arr || (uint)slotIndex >= (uint)bucket.Count)
            return;
        int last = bucket.Count - 1;
        if (slotIndex < last)
        {
            Array.Copy(arr, slotIndex + 1, arr, slotIndex, last - slotIndex);
            for (int i = slotIndex; i < last; i++)
                SyncSlotAfterShift(in arr[i], i, updateIndex);
        }
        arr[last] = default;
        bucket.Count = last;
    }

    int ReorderSlotInBucket(ref TileBucket bucket, int slotIndex)
    {
        var arr = bucket.Entries!;
        int count = bucket.Count;
        var item = arr[slotIndex];
        byte rank = (byte)(item.Rank & RankMask);

        while (slotIndex > 0 && (arr[slotIndex - 1].Rank & RankMask) > rank)
        {
            arr[slotIndex] = arr[slotIndex - 1];
            SyncSlotAfterShift(in arr[slotIndex], slotIndex, updateIndex: true);
            slotIndex--;
        }
        while (slotIndex + 1 < count && (arr[slotIndex + 1].Rank & RankMask) < rank)
        {
            arr[slotIndex] = arr[slotIndex + 1];
            SyncSlotAfterShift(in arr[slotIndex], slotIndex, updateIndex: true);
            slotIndex++;
        }

        arr[slotIndex] = item;
        return slotIndex;
    }

    void SyncSlotAfterShift(in SpatialEntry shifted, int newSlot, bool updateIndex)
    {
        if (shifted.Positioned is { } pos) pos.GridSlot = newSlot;
        if (updateIndex && entries.TryGetValue(shifted.Id, out var ie))
        {
            ie.Slot = newSlot;
            entries[shifted.Id] = ie;
        }
    }
}
