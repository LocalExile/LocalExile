using System.Runtime.CompilerServices;
using GameServer.Core.World;


/// <summary>
/// Where chasers that walk on Move orders (ranged monsters, the player's minions) stand around the player; a melee monster
/// chases with its attack instead (Monsters.PlanMonsterAi). Each monster used to aim at the cell its stop range away on the line
/// from the player toward itself, so a pack coming from one side aimed at nearly one cell: the bodies queued behind each
/// other in a wedge and only the front ones reached the player. Here the nearest monsters choose first and each takes the
/// free cell on the innermost ring around the player closest to its own bearing (or to its previous slot, so slots stay
/// put while the player stands); a full ring sends the rest to the next ring out, where they wait for a gap.
/// </summary>
public static class MonsterSurround
{
    /// <summary>A monster asking for a cell: its id, its cell, its Positioned size (object_size − 1), its last slot, its
    /// attack's reach (MonsterVarieties MaximumAttackDistance) and whether that attack is ranged, in which case it stands
    /// off at its reach instead of coming to the contact ring.</summary>
    public readonly record struct Asker(uint Id, int X, int Y, int Size, (int X, int Y)? Last,
        double Reach = double.PositiveInfinity, bool Ranged = false);

    // 128×128 generation-stamped local occupancy & refused grid centered on the player ([-64, 63] on both axes).
    // Replaces per-probe BlockerSet bucket hashing and HashSet<(int,int,int)> lookups with single O(1) array lookups,
    // falling back to BlockerSet/HashSet only for out-of-window cells or unusual sizes >= 16.
    const int GridSide = 128;
    const int GridHalf = 64;
    const int GridCells = GridSide * GridSide;
    [ThreadStatic] static int[]? t_occGen;
    [ThreadStatic] static byte[]? t_minBlockedSize;
    [ThreadStatic] static int[]? t_refGen;
    [ThreadStatic] static ushort[]? t_refMask;
    [ThreadStatic] static int t_gen;
    [ThreadStatic] static HashSet<(int X, int Y, int Size)>? t_refused;
    [ThreadStatic] static BlockerSet? t_taken;
    [ThreadStatic] static List<ClientPathfinder.Blocker>? t_occupied;
    [ThreadStatic] static List<Asker>? t_ordered;

    /// <summary>How many rings out a monster may be placed before it simply aims at the player.</summary>
    const int Rings = 6;
    // Radii come from catalog body sizes/reaches. Reuse the trigonometry across chasers and decisions.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<double, (double Cos, double Sin)[]> RingSamples = new();

    /// <summary>
    /// The innermost ring's nominal radius. Its rounded cells must also clear the player's square footprint:
    /// ClientPathfinder.ObjectBlocks uses Chebyshev distance, so a circular ring alone cannot guarantee clearance.
    /// </summary>
    public static int ContactRadius(int size, int playerSize = LivingCollision.PlayerSize) => size + playerSize + 2;

    /// <param name="askers">The monsters to place, any order (the nearest are placed first).</param>
    /// <param name="occupied">Bodies that are not asking (they stand, swing or are not chasing): no slot overlaps them.</param>
    /// <param name="walkable">Whether a body of the given size may stand on a cell.</param>
    /// <param name="centreSize">The Positioned size of the body at the centre: the player's, or a Decoy Totem's.</param>
    public static Dictionary<uint, (int X, int Y)> Assign(IEnumerable<Asker> askers, (int X, int Y) player,
        IEnumerable<(int X, int Y, int Size)> occupied, Func<int, int, int, bool> walkable,
        int centreSize = LivingCollision.PlayerSize)
    {
        var orderedList = t_ordered ??= [];
        orderedList.Clear();
        if (askers is List<Asker> askerList)
        {
            for (int i = 0; i < askerList.Count; i++) orderedList.Add(askerList[i]);
        }
        else
        {
            foreach (var a in askers) orderedList.Add(a);
        }
        if (orderedList.Count == 0) return [];
        int px = player.X, py = player.Y;
        orderedList.Sort((a, b) =>
        {
            int distance = Distance2(a.X - px, a.Y - py).CompareTo(Distance2(b.X - px, b.Y - py));
            return distance != 0 ? distance : a.Id.CompareTo(b.Id);
        });

        int maxAskerSize = 0;
        bool hasLargeAsker = false;
        for (int i = 0; i < orderedList.Count; i++)
        {
            int sz = orderedList[i].Size;
            if (sz > maxAskerSize) maxAskerSize = sz;
            if (sz < 0 || sz >= 16) hasLargeAsker = true;
        }
        if (maxAskerSize > 250) { maxAskerSize = 250; hasLargeAsker = true; }

        // Inflate reservations by one: threshold size+1 then preserves the existing size+size+2 separation.
        var occupiedList = t_occupied ??= [];
        occupiedList.Clear();
        if (occupied is List<(int X, int Y, int Size)> occList)
        {
            for (int i = 0; i < occList.Count; i++)
            {
                var p = occList[i];
                occupiedList.Add(new ClientPathfinder.Blocker(p.X, p.Y, p.Size + 1));
            }
        }
        else
        {
            foreach (var p in occupied) occupiedList.Add(new ClientPathfinder.Blocker(p.X, p.Y, p.Size + 1));
        }

        var occGen = t_occGen ??= new int[GridCells];
        var minBlocked = t_minBlockedSize ??= new byte[GridCells];
        var refGen = t_refGen ??= new int[GridCells];
        var refMask = t_refMask ??= new ushort[GridCells];
        int gen = ++t_gen;
        if (gen == int.MaxValue)
        {
            Array.Clear(occGen);
            Array.Clear(refGen);
            gen = t_gen = 1;
        }

        int gridMinX = px - GridHalf, gridMaxX = px + GridHalf - 1;
        int gridMinY = py - GridHalf, gridMaxY = py + GridHalf - 1;

        for (int i = 0; i < occupiedList.Count; i++)
        {
            var b = occupiedList[i];
            StampBlocker(b.X, b.Y, b.Size, maxAskerSize, px, py, gridMinX, gridMaxX, gridMinY, gridMaxY, gen, occGen, minBlocked);
        }

        BlockerSet? fallbackTaken = null;
        HashSet<(int X, int Y, int Size)>? fallbackRefused = null;
        int fallbackSyncedCount = 0;

        if (hasLargeAsker)
        {
            fallbackTaken = t_taken ??= new BlockerSet();
            fallbackTaken.Reset(occupiedList);
            fallbackSyncedCount = occupiedList.Count;
            fallbackRefused = t_refused ??= [];
            fallbackRefused.Clear();
        }

        var result = new Dictionary<uint, (int X, int Y)>(orderedList.Count);
        var state = new GridState(px, py, gridMinX, gridMaxX, gridMinY, gridMaxY, gen,
            occGen, minBlocked, refGen, refMask, occupiedList, fallbackTaken, fallbackRefused, fallbackSyncedCount);

        for (int i = 0; i < orderedList.Count; i++)
        {
            var a = orderedList[i];
            // Keep the last slot while it is still free and still on the innermost ring around the player; a waiting slot
            // farther out is chosen again every time, so it moves in when a gap opens.
            (int X, int Y)? slot = a.Last is { } last && OnRing(last, player, a, centreSize)
                && state.Free(last, a.Size, centreSize, walkable) ? last : null;
            if (slot is null)
            {
                // A last slot still on its ring but taken: look beside it. Once the player has moved, from the monster.
                double bearing = a.Last is { } l && (l.X, l.Y) != player && OnRing(l, player, a, centreSize)
                    ? Math.Atan2(l.Y - py, l.X - px)
                    : Math.Atan2(a.Y - py, a.X - px);
                slot = Find(player, a, centreSize, bearing, ref state, walkable);
            }
            if (slot is not { } s) continue;
            result[a.Id] = s;
            int inflatedSize = a.Size + 1;
            var blocker = new ClientPathfinder.Blocker(s.X, s.Y, inflatedSize);
            occupiedList.Add(blocker);
            StampBlocker(s.X, s.Y, inflatedSize, maxAskerSize, px, py, gridMinX, gridMaxX, gridMinY, gridMaxY, gen, occGen, minBlocked);
            if (state.FallbackTaken is not null)
            {
                state.FallbackTaken.Add(blocker);
                state.FallbackSyncedCount = occupiedList.Count;
            }
        }
        return result;
    }

    static void StampBlocker(int bx, int by, int bSize, int maxAskerSize, int px, int py,
        int gridMinX, int gridMaxX, int gridMinY, int gridMaxY, int gen, int[] occGen, byte[] minBlocked)
    {
        int reach = bSize + maxAskerSize;
        if (reach < 0) return;
        int x0 = bx - reach; if (x0 < gridMinX) x0 = gridMinX;
        int x1 = bx + reach; if (x1 > gridMaxX) x1 = gridMaxX;
        if (x0 > x1) return;
        int y0 = by - reach; if (y0 < gridMinY) y0 = gridMinY;
        int y1 = by + reach; if (y1 > gridMaxY) y1 = gridMaxY;
        if (y0 > y1) return;
        for (int y = y0; y <= y1; y++)
        {
            int dy = y - by; if (dy < 0) dy = -dy;
            int rowBase = (y - py + GridHalf) * GridSide - px + GridHalf;
            for (int x = x0; x <= x1; x++)
            {
                int dx = x - bx; if (dx < 0) dx = -dx;
                int d = dx > dy ? dx : dy;
                int need = d - bSize;
                byte minSz = need <= 0 ? (byte)0 : (byte)need;
                int idx = rowBase + x;
                if (occGen[idx] != gen || minSz < minBlocked[idx])
                {
                    occGen[idx] = gen;
                    minBlocked[idx] = minSz;
                }
            }
        }
    }

    struct GridState(int px, int py, int gridMinX, int gridMaxX, int gridMinY, int gridMaxY, int gen,
        int[] occGen, byte[] minBlocked, int[] refGen, ushort[] refMask,
        List<ClientPathfinder.Blocker> allBlockers, BlockerSet? fallbackTaken,
        HashSet<(int X, int Y, int Size)>? fallbackRefused, int fallbackSyncedCount)
    {
        public BlockerSet? FallbackTaken = fallbackTaken;
        public HashSet<(int X, int Y, int Size)>? FallbackRefused = fallbackRefused;
        public int FallbackSyncedCount = fallbackSyncedCount;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Free((int X, int Y) cell, int size, int centreSize, Func<int, int, int, bool> walkable)
        {
            int cx = cell.X, cy = cell.Y;
            if ((uint)size < 16u && cx >= gridMinX && cx <= gridMaxX && cy >= gridMinY && cy <= gridMaxY)
            {
                int idx = (cy - py + GridHalf) * GridSide + (cx - px + GridHalf);
                ushort bit = (ushort)(1 << size);
                if (refGen[idx] == gen && (refMask[idx] & bit) != 0) return false;
                int dx = cx - px; if (dx < 0) dx = -dx;
                int dy = cy - py; if (dy < 0) dy = -dy;
                if ((dx > dy ? dx : dy) < size + centreSize + 1
                    || (occGen[idx] == gen && size >= minBlocked[idx])
                    || !walkable(cx, cy, size))
                {
                    if (refGen[idx] != gen) { refGen[idx] = gen; refMask[idx] = bit; }
                    else refMask[idx] |= bit;
                    return false;
                }
                return true;
            }
            return FreeFallback(cell, size, centreSize, walkable);
        }

        bool FreeFallback((int X, int Y) cell, int size, int centreSize, Func<int, int, int, bool> walkable)
        {
            if (FallbackRefused is null)
            {
                FallbackRefused = t_refused ??= [];
                FallbackRefused.Clear();
            }
            if (FallbackRefused.Contains((cell.X, cell.Y, size))) return false;
            if (FallbackTaken is null)
            {
                FallbackTaken = t_taken ??= new BlockerSet();
                FallbackTaken.Reset(allBlockers);
                FallbackSyncedCount = allBlockers.Count;
            }
            else if (FallbackSyncedCount < allBlockers.Count)
            {
                for (int i = FallbackSyncedCount; i < allBlockers.Count; i++) FallbackTaken.Add(allBlockers[i]);
                FallbackSyncedCount = allBlockers.Count;
            }
            bool free = Math.Max(Math.Abs(cell.X - px), Math.Abs(cell.Y - py)) >= size + centreSize + 1
                && !FallbackTaken.OverlapsFootprint(cell.X, cell.Y, size + 1) && walkable(cell.X, cell.Y, size);
            if (!free) FallbackRefused.Add((cell.X, cell.Y, size));
            return free;
        }
    }

    static double InnerRadius(Asker a, int centreSize) => Math.Max(a.Size + centreSize + 1,
        Math.Min(ContactRadius(a.Size, centreSize), a.Reach));

    /// <summary>A ranged chaser whose reach lies beyond the contact ring stands off: its first ring is just inside its
    /// reach (the farthest cell its attack covers: the Sand Spitter's 30), and a full ring sends it inward rather than
    /// out of range. Melee chasers (and a ranged one whose reach is the contact ring anyway) ring outward as before.</summary>
    static bool StandsOff(Asker a, int centreSize) =>
        a.Ranged && !double.IsInfinity(a.Reach) && a.Reach - 1 > InnerRadius(a, centreSize);

    static double RingRadius(Asker a, int ring, int centreSize)
    {
        int spacing = 2 * a.Size + 2;
        return StandsOff(a, centreSize) ? Math.Max(InnerRadius(a, centreSize), a.Reach - 1 - ring * spacing)
            : InnerRadius(a, centreSize) + ring * spacing;
    }

    static (int X, int Y)? Find((int X, int Y) player, Asker a, int centreSize, double bearing, ref GridState state,
        Func<int, int, int, bool> walkable)
    {
        var (bearingSin, bearingCos) = Math.SinCos(bearing);
        double reachSq = a.Reach * a.Reach;
        for (int ring = 0; ring < Rings; ring++)
        {
            double radius = RingRadius(a, ring, centreSize);
            // A stand-off's inward rings end at the contact ring; the same ring again finds nothing new.
            if (ring > 0 && radius == RingRadius(a, ring - 1, centreSize)) break;
            // One cell along the ring per step, both sides of the bearing alternately, nearest first: the first free cell
            // packs the bodies as tightly as they may stand.
            var samples = RingSamples.GetOrAdd(radius, static r =>
            {
                double step = 1.0 / r;
                var result = new (double Cos, double Sin)[(int)Math.Ceiling(Math.PI / step) + 1];
                for (int i = 0; i < result.Length; i++)
                {
                    var (sin, cos) = Math.SinCos(i * step);
                    result[i] = (cos, sin);
                }
                return result;
            });
            for (int k = 0; k < samples.Length; k++)
            {
                double cos = samples[k].Cos;
                double s0 = samples[k].Sin;
                int sides = k == 0 ? 1 : 2;
                for (int side = 0; side < sides; side++)
                {
                    double sin = side == 0 ? s0 : -s0;
                    int cx = (int)Math.Round(player.X + radius * (bearingCos * cos - bearingSin * sin));
                    int cy = (int)Math.Round(player.Y + radius * (bearingSin * cos + bearingCos * sin));
                    if (ring == 0 && Distance2(cx - player.X, cy - player.Y) > reachSq) continue;
                    var cell = (cx, cy);
                    if (state.Free(cell, a.Size, centreSize, walkable)) return cell;
                }
            }
        }
        return null;
    }

    static bool OnRing((int X, int Y) cell, (int X, int Y) player, Asker a, int centreSize)
    {
        double d = Math.Sqrt(Distance2(cell.X - player.X, cell.Y - player.Y)), r0 = RingRadius(a, 0, centreSize);
        if (d > a.Reach) return false;
        int spacing = 2 * a.Size + 2;
        // Rings count outward from the contact ring, inward from a stand-off's first ring.
        double offset = StandsOff(a, centreSize) ? r0 - d : d - r0;
        if (offset < -1) return false;
        double ring = offset / spacing;
        return Math.Round(ring) <= 0 && Math.Abs(ring - Math.Round(ring)) * spacing <= 1.5;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long Distance2(int dx, int dy) => (long)dx * dx + (long)dy * dy;
}
