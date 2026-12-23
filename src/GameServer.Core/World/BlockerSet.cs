using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GameServer.Core.World;

internal interface IBlockerQuery
{
    bool Blocks(int x, int y, int threshold, int radius);
}

/// <summary>A cell index for a simulation snapshot. Frame-local updates and exclusion views avoid rebuilding it per mover.</summary>
public sealed class BlockerSet : IReadOnlyList<ClientPathfinder.Blocker>, IBlockerQuery
{
    const int Shift = 4;

    struct Bucket
    {
        public int Gen;
        public long Key;
        public int Head;
    }

    readonly List<ClientPathfinder.Blocker> all = [];
    // Hollow arena-ring blockers (e.g., radius ~87 cells): kept outside the 2D bucket table so a large ring does not
    // widen bucket-scan reach for every other query. Checked only when non-empty and !footprintOnly.
    readonly List<int> rings = [];
    // Flat power-of-2 open-addressed bucket table with generation-stamped O(1) Reset and intrusive doubly-linked
    // per-bucket chains. Eliminates all per-bucket List<int> and jagged row allocations and handles arbitrary
    // coordinates (including negative and x >= 2048 maps like Dunes) uniformly without overflow.
    Bucket[] buckets = [];
    int[] next = [];
    int[] prev = [];
    int[] slotOf = [];
    int bucketGen = 1;
    int occupiedBuckets;
    int nonEmptyBuckets;
    int reach;
    int activeCount;
    int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;

    public BlockerSet() { }

    public BlockerSet(IEnumerable<ClientPathfinder.Blocker> blockers)
    {
        foreach (var blocker in blockers) Add(blocker);
    }

    public void Reset(IReadOnlyList<ClientPathfinder.Blocker> blockers)
    {
        all.Clear();
        rings.Clear();
        if (buckets.Length > 0 && ++bucketGen == int.MaxValue)
        {
            Array.Clear(buckets);
            bucketGen = 1;
        }
        occupiedBuckets = 0;
        nonEmptyBuckets = 0;
        reach = 0;
        activeCount = 0;
        minX = int.MaxValue; maxX = int.MinValue; minY = int.MaxValue; maxY = int.MinValue;
        int count = blockers.Count;
        if (count == 0) return;
        EnsureNodeCapacity(count);
        if (buckets.Length < 64)
            buckets = new Bucket[Math.Max(64, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Min(count * 2, 16384)))];
        if (blockers is List<ClientPathfinder.Blocker> list)
        {
            var span = CollectionsMarshal.AsSpan(list);
            for (int i = 0; i < span.Length; i++) Add(span[i]);
        }
        else if (blockers is BlockerSet other)
        {
            var span = CollectionsMarshal.AsSpan(other.all);
            for (int i = 0; i < span.Length; i++) Add(span[i]);
        }
        else if (blockers is ClientPathfinder.Blocker[] array)
        {
            for (int i = 0; i < array.Length; i++) Add(array[i]);
        }
        else
        {
            for (int i = 0; i < count; i++) Add(blockers[i]);
        }
    }

    public int Add(ClientPathfinder.Blocker blocker)
    {
        int index = all.Count;
        all.Add(blocker);
        EnsureNodeCapacity(index + 1);
        next[index] = -1;
        prev[index] = -1;
        slotOf[index] = -1;
        if (blocker == Gone) return index;
        activeCount++;
        Index(index, blocker);
        return index;
    }

    void EnsureNodeCapacity(int needed)
    {
        if (needed <= next.Length) return;
        int cap = Math.Max(16, next.Length);
        while (cap < needed) cap *= 2;
        Array.Resize(ref next, cap);
        Array.Resize(ref prev, cap);
        Array.Resize(ref slotOf, cap);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void TrackBounds(ClientPathfinder.Blocker blocker)
    {
        int r = Math.Max(Math.Max(0, blocker.Size),
            blocker.Hull?.MaxExtent ?? (blocker.CollisionRadius is double cr ? (int)Math.Ceiling(cr) : 0));
        if (r > reach) reach = r;
        if (blocker.X < minX) minX = blocker.X;
        if (blocker.X > maxX) maxX = blocker.X;
        if (blocker.Y < minY) minY = blocker.Y;
        if (blocker.Y > maxY) maxY = blocker.Y;
    }

    void Index(int index, ClientPathfinder.Blocker blocker)
    {
        if (blocker.RingRadius is not null)
        {
            rings.Add(index);
            return;
        }
        TrackBounds(blocker);
        InsertIntoBucket(index, Floor(blocker.X), Floor(blocker.Y));
    }

    void InsertIntoBucket(int index, int bx, int by)
    {
        if (buckets.Length == 0) buckets = new Bucket[64];
        else if ((occupiedBuckets + 1) * 4 >= buckets.Length * 3) Rehash();
        var table = buckets;
        int mask = table.Length - 1;
        int gen = bucketGen;
        long key = Key(bx, by);
        int slot = Hash(bx, by) & mask;
        while (true)
        {
            ref var bkt = ref table[slot];
            if (bkt.Gen != gen)
            {
                bkt.Gen = gen;
                bkt.Key = key;
                bkt.Head = index;
                occupiedBuckets++;
                nonEmptyBuckets++;
                prev[index] = -1;
                next[index] = -1;
                slotOf[index] = slot;
                return;
            }
            if (bkt.Key == key)
            {
                int oldHead = bkt.Head;
                if (oldHead < 0) nonEmptyBuckets++;
                bkt.Head = index;
                prev[index] = -1;
                next[index] = oldHead;
                if (oldHead >= 0) prev[oldHead] = index;
                slotOf[index] = slot;
                return;
            }
            slot = (slot + 1) & mask;
        }
    }

    void Rehash()
    {
        var oldTable = buckets;
        int oldGen = bucketGen;
        int newSize = nonEmptyBuckets * 2 >= oldTable.Length ? Math.Max(64, oldTable.Length * 2) : oldTable.Length;
        var newTable = new Bucket[newSize];
        int mask = newSize - 1;
        int newGen = 1;
        int occ = 0;
        for (int s = 0; s < oldTable.Length; s++)
        {
            ref readonly var old = ref oldTable[s];
            if (old.Gen != oldGen || old.Head < 0) continue;
            long key = old.Key;
            int bx = (int)(key >> 32), by = (int)key;
            int ns = Hash(bx, by) & mask;
            while (newTable[ns].Gen == newGen) ns = (ns + 1) & mask;
            newTable[ns] = new Bucket { Gen = newGen, Key = key, Head = old.Head };
            occ++;
            for (int i = old.Head; i >= 0; i = next[i]) slotOf[i] = ns;
        }
        buckets = newTable;
        bucketGen = newGen;
        occupiedBuckets = occ;
    }

    public void Replace(int index, ClientPathfinder.Blocker blocker)
    {
        var previous = all[index];
        if (blocker == Gone)
        {
            if (previous != Gone) Remove(index);
            return;
        }
        if (previous == Gone)
        {
            all[index] = blocker;
            activeCount++;
            Index(index, blocker);
            return;
        }
        if (previous.RingRadius is not null || blocker.RingRadius is not null)
        {
            if (previous.RingRadius is not null) rings.Remove(index);
            else RemoveFromBucket(index);
            all[index] = blocker;
            Index(index, blocker);
            return;
        }
        int oldBx = Floor(previous.X), oldBy = Floor(previous.Y);
        int newBx = Floor(blocker.X), newBy = Floor(blocker.Y);
        all[index] = blocker;
        // An overestimate after a smaller or inward replacement only visits extra buckets; it never loses a blocker.
        TrackBounds(blocker);
        if (oldBx != newBx || oldBy != newBy)
        {
            RemoveFromBucket(index);
            InsertIntoBucket(index, newBx, newBy);
        }
    }

    void RemoveFromBucket(int index)
    {
        int slot = slotOf[index];
        if (slot < 0) return;
        int p = prev[index];
        int n = next[index];
        if (p >= 0) next[p] = n;
        else
        {
            buckets[slot].Head = n;
            if (n < 0) nonEmptyBuckets--;
        }
        if (n >= 0) prev[n] = p;
        prev[index] = -1;
        next[index] = -1;
        slotOf[index] = -1;
    }

    /// <summary>Takes a blocker out of every query. Its slot stays, so the other indexes and the views hold; a list
    /// read finds a body off the map that blocks nothing.</summary>
    public void Remove(int index)
    {
        var previous = all[index];
        if (previous == Gone) return;
        if (previous.RingRadius is not null) rings.Remove(index);
        else RemoveFromBucket(index);
        all[index] = Gone;
        activeCount--;
    }

    static readonly ClientPathfinder.Blocker Gone = new(int.MinValue / 2, int.MinValue / 2, -1);

    public int Count => all.Count;
    public ClientPathfinder.Blocker this[int index] => all[index];
    public IEnumerator<ClientPathfinder.Blocker> GetEnumerator() => all.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IReadOnlyList<ClientPathfinder.Blocker> Without(int first, int second = -1)
    {
        if ((uint)first >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(first));
        if (second == first) second = -1;
        if (second < -1 || second >= Count) throw new ArgumentOutOfRangeException(nameof(second));
        if (second >= 0 && second < first) (first, second) = (second, first);
        return new Excluding(this, first, second);
    }

    sealed class Excluding(BlockerSet owner, int first, int second) : IReadOnlyList<ClientPathfinder.Blocker>, IBlockerQuery
    {
        public int Count => owner.Count - (second < 0 ? 1 : 2);
        public ClientPathfinder.Blocker this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                if (index >= first) index++;
                if (second >= 0 && index >= second) index++;
                return owner[index];
            }
        }
        public IEnumerator<ClientPathfinder.Blocker> GetEnumerator()
        {
            for (int i = 0; i < owner.Count; i++) if (i != first && i != second) yield return owner[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool Blocks(int x, int y, int threshold, int radius) => owner.Query(x, y, threshold, radius, first, second, false);
    }

    bool IBlockerQuery.Blocks(int x, int y, int threshold, int radius) => Query(x, y, threshold, radius, -1, -1, false);

    /// <summary>Square-footprint occupancy without native tile pruning or circular hulls (surround reservations).</summary>
    public bool OverlapsFootprint(int x, int y, int threshold) => Query(x, y, threshold, 0, -1, -1, true);

    bool Query(int x, int y, int threshold, int radius, int first, int second, bool footprintOnly)
    {
        if (activeCount == 0) return false;
        var allSpan = CollectionsMarshal.AsSpan(all);
        if (!footprintOnly && rings.Count > 0)
        {
            var ringSpan = CollectionsMarshal.AsSpan(rings);
            for (int i = 0; i < ringSpan.Length; i++)
            {
                int index = ringSpan[i];
                if (index == first || index == second) continue;
                if (ClientPathfinder.BlockerBlocks(allSpan[index], x, y, threshold, radius, 0, 0, 0, 0)) return true;
            }
        }
        if (nonEmptyBuckets == 0) return false;
        int range = reach + threshold;
        if (x + range < minX || x - range > maxX || y + range < minY || y - range > maxY) return false;
        int tx0 = Math.Max(0, (x - radius) / 23), tx1 = (x + radius) / 23 + 1;
        int ty0 = Math.Max(0, (y - radius) / 23), ty1 = (y + radius) / 23 + 1;
        if (allSpan.Length <= 6 && rings.Count == 0)
        {
            var slotArr = slotOf;
            for (int index = 0; index < allSpan.Length; index++)
            {
                if (index == first || index == second || slotArr[index] < 0) continue;
                ref readonly var b = ref allSpan[index];
                if (footprintOnly)
                {
                    if (b.Size < 0) continue;
                    int dx = b.X - x; if (dx < 0) dx = -dx;
                    int dy = b.Y - y; if (dy < 0) dy = -dy;
                    if ((dx > dy ? dx : dy) - b.Size < threshold) return true;
                }
                else if (ClientPathfinder.BlockerBlocks(b, x, y, threshold, radius, tx0, tx1, ty0, ty1)) return true;
            }
            return false;
        }
        int bx0 = Floor(x - range), bx1 = Floor(x + range);
        int by0 = Floor(y - range), by1 = Floor(y + range);
        var table = buckets;
        int mask = table.Length - 1;
        int gen = bucketGen;
        var nextArr = next;
        for (int bx = bx0; bx <= bx1; bx++)
        {
            int hx = unchecked(bx * 73856093);
            long keyHi = (long)bx << 32;
            for (int by = by0; by <= by1; by++)
            {
                long key = keyHi | (uint)by;
                int slot = unchecked(hx ^ (by * 19349663)) & mask;
                while (true)
                {
                    ref readonly var bkt = ref table[slot];
                    if (bkt.Gen != gen) break;
                    if (bkt.Key == key)
                    {
                        for (int index = bkt.Head; index >= 0; index = nextArr[index])
                        {
                            if (index == first || index == second) continue;
                            ref readonly var b = ref allSpan[index];
                            if (footprintOnly)
                            {
                                if (b.Size < 0) continue;
                                int dx = b.X - x; if (dx < 0) dx = -dx;
                                int dy = b.Y - y; if (dy < 0) dy = -dy;
                                if ((dx > dy ? dx : dy) - b.Size < threshold) return true;
                            }
                            else if (ClientPathfinder.BlockerBlocks(b, x, y, threshold, radius, tx0, tx1, ty0, ty1)) return true;
                        }
                        break;
                    }
                    slot = (slot + 1) & mask;
                }
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Floor(int v) => v >> Shift;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long Key(int bx, int by) => (long)bx << 32 | (uint)by;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Hash(int bx, int by) => unchecked((bx * 73856093) ^ (by * 19349663));
}
