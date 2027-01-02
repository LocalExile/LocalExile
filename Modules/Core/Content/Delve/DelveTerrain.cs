using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Delve;

/// <summary>Native terrain windows: the camp entrance is only the first trip, later trips join two mine checkpoints.</summary>
static class DelveTerrain
{
    static (byte Feature, int MinDepth, int Weight)[][] Destinations = [];

    public static void LoadFeatures()
    {
        var rooms = ClientTables.Table("DelveRooms").ToLookup(row => row.Int("DelveBiomesKey"),
            row => row.Int("DelveFeaturesKey"));
        // Feature 7 is the starting room. The route rolls Breach separately on intermediate cells.
        var features = ClientTables.Table("DelveFeatures")
            .Where(row => row.Index is > BreachFeature and <= byte.MaxValue)
            .Select(row => (Feature: (byte)row.Index, MinDepth: row.Ints("MinDepth").FirstOrDefault(),
                Weight: row.Ints("SpawnWeight").FirstOrDefault()))
            .Where(feature => feature.Weight > 0).ToArray();
        Destinations = [.. Enumerable.Range(0, 7).Select(biome =>
            features.Where(feature => rooms[biome].Contains(feature.Feature)).ToArray())];
    }

    static byte PickDestination(byte biome, int depth, byte previousFeature, Random random)
    {
        var eligible = Destinations[biome].Where(f => f.MinDepth <= depth && f.Feature != previousFeature).ToArray();
        int total = eligible.Sum(feature => feature.Weight);
        if (total == 0) throw new ArgumentException("The mine has no eligible destination at this depth");
        int roll = random.Next(total);
        foreach (var feature in eligible)
        {
            if (roll < feature.Weight) return feature.Feature;
            roll -= feature.Weight;
        }
        throw new InvalidOperationException("Invalid Delve destination weight");
    }

    public static DelveMine.Plan Procedural(DelveMine mine, DelveMine.Plan plan, Random random)
    {
        int minX = plan.Route.Min(p => p.X), minY = plan.Route.Min(p => p.Y);
        int w = checked(plan.Route.Max(p => p.X) - minX + 1), h = checked(plan.Route.Max(p => p.Y) - minY + 1);
        if (w > 15 || h > 15 || minX < short.MinValue || minX > short.MaxValue || minY < 0 || (long)minY + h > ushort.MaxValue)
            throw new ArgumentException("Choose a nearer destination within the mine terrain window");
        // The client draws its current-position arrow from this origin plus the room's native cell index.
        // Keep every selected corridor cell in chart coordinates; an unrelated serpentine window puts the arrow elsewhere.
        var path = plan.Route.Select(p => (X: p.X - minX, Y: p.Y - minY)).ToList();
        var cells = new byte[w * h * 5];
        byte previousFeature = mine.LastScene?.DestinationFeature ?? 7;
        byte destination = PickDestination(BiomeFor(mine.Seed, plan.Route[^1]), plan.Depth, previousFeature, random);
        bool breach = false;
        // Its own stream (from the trip's id), so the Breach roll leaves the shared draws, and the mines they made, as they were.
        var breachRandom = new Random(plan.Id.GetHashCode());
        for (int i = 0; i < path.Count; i++)
        {
            int at = (path[i].Y * w + path[i].X) * 5;
            byte biome = BiomeFor(mine.Seed, plan.Route[i]);
            // Only the endpoints are checkpoints. Feature zero lets the native generator place dark side rooms.
            byte feature = i == 0 ? previousFeature : i == path.Count - 1 ? destination : (byte)0;
            // Feature 7 (Azurite1_Q) only exists in Mines (biome 0); map it to Azurite1_1 in deeper biomes.
            if (biome != 0 && feature == 7) feature = 10;
            // 3.28.0: a Breach room (DelveFeatures 8) sits on the way, one per trip, never on the start or the destination.
            if (i > 0 && i < path.Count - 1 && !breach && BreachRoom(plan.Route[i].Depth, breachRandom)) { feature = BreachFeature; breach = true; }
            cells[at] = feature;
            cells[at + 1] = (byte)((cells[at + 1] & 0xf0) | biome);
            if (feature != 0) cells[at + 4] = 1;
            if (i == 0) continue;
            var a = path[i - 1]; var b = path[i];
            int side = b.X > a.X ? 1 : b.X < a.X ? 3 : b.Y > a.Y ? 0 : 2;
            int opposite = (side + 2) % 4, slot = random.Next(1, 3);
            int before = (a.Y * w + a.X) * 5;
            cells[before + 1] |= (byte)(1 << (side + 4));
            cells[at + 1] |= (byte)(1 << (opposite + 4));
            cells[before + 2] |= (byte)(slot << (side * 2));
            cells[at + 2] |= (byte)((3 - slot) << (opposite * 2));
        }
        uint seed;
        do seed = (uint)random.Next(2, int.MaxValue);
        while (seed is 12 or 13 or 14 or 15 || (mine.SceneSeeds ?? []).Contains(seed));
        var terrain = InstanceDelve.DelveTerrainData((short)minX, (ushort)minY, w, h, cells, mine.Seed,
            CompletedBlocks(mine), (plan.From.X, plan.From.Y), (plan.To.X, plan.To.Y));
        return plan with { SceneSeed = seed, Terrain = terrain, DestinationFeature = destination };
    }

    /// <summary>Completed-block masks for the 0x10 chart preview. The entrance (2,0) is implicitly open, like in
    /// <see cref="DelveMine.Chart"/>: marking it completed makes the native block disappear.</summary>
    static IReadOnlyList<InstanceDelve.TerrainChartBlock> CompletedBlocks(DelveMine mine)
    {
        var blocks = new Dictionary<(int X, int Y), ulong>();
        foreach (var p in mine.Opened)
        {
            if (p == new DelveMine.Point(2, 0)) continue;
            var wire = p.Wire;
            var key = (wire.BlockX, wire.BlockY);
            blocks[key] = blocks.GetValueOrDefault(key) | (1UL << (wire.CellY * 8 + wire.CellX));
        }
        var current = mine.Current.Wire;
        return [.. blocks
            .OrderBy(b => Math.Abs((long)b.Key.X - current.BlockX) + Math.Abs((long)b.Key.Y - current.BlockY))
            .Select(b => new InstanceDelve.TerrainChartBlock((short)b.Key.X, (short)b.Key.Y, b.Value))];
    }

    /// <summary>The forced initial 5x5 window: cell (2,0) MineEntrance and (2,1) Azurite1_Q connected south/north.</summary>
    public static byte[] InitialWindow(DelveMine mine)
    {
        const int w = 5, h = 5;
        var cells = new byte[w * h * 5];
        int At(int x, int y) => (y * w + x) * 5;
        int a = At(2, 0), b = At(2, 1);
        cells[a] = 1; cells[a + 1] = 0x10; cells[a + 2] = 0x01; cells[a + 4] = 1; // entrance, south connection/slot 1, IS_NODE
        cells[b] = 7; cells[b + 1] = 0x40; cells[b + 2] = 0x20; cells[b + 4] = 1; // Azurite1_Q, north reciprocal/slot 2, IS_NODE
        return InstanceDelve.DelveTerrainData(0, 0, w, h, cells, mine.Seed, CompletedBlocks(mine));
    }

    /// <summary>Ensures every cell with a non-zero feature has <c>flags &amp; 0x01</c> (<c>IS_NODE</c>) set so
    /// 2×2 encounter rooms cannot overlap non-feature connector nodes in <c>DelvePlugin::Prepare</c>.
    /// Returns <paramref name="terrain"/> unchanged when already normalized.</summary>
    static bool HasUnflaggedFeature(ReadOnlySpan<byte> cells)
    {
        for (int i = 0; i < cells.Length; i += 5)
            if (cells[i] != 0 && (cells[i + 4] & 1) == 0) return true;
        return false;
    }

    static void SetFeatureFlags(Span<byte> cells)
    {
        for (int i = 0; i < cells.Length; i += 5)
            if (cells[i] != 0) cells[i + 4] |= 1;
    }

    public static byte[] NormalizeFeatureFlags(byte[] terrain)
    {
        if (!DelveGeneration.TryParseHeader(terrain, out _, out _, out int w, out int h, out int cellsOffset))
            return terrain;
        int cellBytes = w * h * 5;
        if (!HasUnflaggedFeature(terrain.AsSpan(cellsOffset, cellBytes)))
            return terrain;
        byte[] copy = (byte[])terrain.Clone();
        SetFeatureFlags(copy.AsSpan(cellsOffset, cellBytes));
        return copy;
    }

    /// <summary>Rebuilds the 0x30 terrain header for <paramref name="mine"/> using the geometry cells from
    /// <paramref name="terrain"/> so shared cached terrain never replays another account's completed blocks or
    /// stale pending route endpoints.</summary>
    public static byte[] ForAccount(byte[] terrain, DelveMine mine, DelveMine.Plan? activePending)
    {
        if (!DelveGeneration.TryParseHeader(terrain, out short minX, out ushort minY, out int w, out int h, out int cellsOffset))
            return terrain;
        int cellBytes = w * h * 5;
        ReadOnlySpan<byte> cells = terrain.AsSpan(cellsOffset, cellBytes);
        byte[]? copy = null;
        if (HasUnflaggedFeature(cells))
        {
            copy = cells.ToArray();
            SetFeatureFlags(copy);
            cells = copy;
        }
        (int X, int Y)? routeFrom = activePending is { } p ? (p.From.X, p.From.Y) : null;
        (int X, int Y)? routeTo = activePending is { } p2 ? (p2.To.X, p2.To.Y) : null;
        return InstanceDelve.DelveTerrainData(minX, minY, w, h, cells, mine.Seed, CompletedBlocks(mine), routeFrom, routeTo);
    }

    /// <summary>The client's Breach room feature (<c>DelveFeatures</c> row 8, "Whispering Gallery"): the Breach module places
    /// its Unstable Breach in the room it brings.</summary>
    const byte BreachFeature = 8;

    /// <summary>Whether a mine cell at this depth becomes the Breach room: the feature's own minimum depth and spawn weight against
    /// the Azurite cells (features 10-20) that depth can roll, as the client's table lists them.</summary>
    static bool BreachRoom(int depth, Random random)
    {
        if (!ClientTables.Has("DelveFeatures")) return false;
        var table = ClientTables.Table("DelveFeatures");
        if (table.Row(BreachFeature) is not { } breach || breach.Text("Id") != "Breach") return false;
        int Weight(ClientRow row) => row.IsNull("SpawnWeight") ? 0 : row.Ints("SpawnWeight").FirstOrDefault();
        bool Reached(ClientRow row) => row.IsNull("MinDepth") || row.Ints("MinDepth") is not [var min, ..] || depth >= min;
        int weight = Weight(breach);
        if (weight <= 0 || !Reached(breach)) return false;
        int total = weight;
        for (int feature = 10; feature <= 20; feature++)
            if (table.Row(feature) is { } azurite && Reached(azurite)) total += Weight(azurite);
        return random.Next(total) < weight;
    }

    /// <summary>Picks a standard Delve biome (0..6) for a chart point from <c>DelveBiomes</c> depth weights,
    /// grouped into 4×4 chart patches so nearby nodes share a biome while deeper delves cross biome borders.</summary>
    static byte BiomeFor(uint mineSeed, DelveMine.Point point)
    {
        if (point.Depth <= 4 || !ClientTables.Has("DelveBiomes")) return 0;
        var table = ClientTables.Table("DelveBiomes");
        Span<int> weights = stackalloc int[7];
        weights.Clear(); // Missing and zero-weight biomes must never enter the draw.
        int total = 0;
        for (int b = 0; b < 7; b++)
        {
            if (table.Row(b) is not { } row) continue;
            int w = BiomeWeight(row.Ints("SpawnWeight_Depth"), row.Ints("SpawnWeight_Values"), point.Depth);
            if (w <= 0) continue;
            weights[b] = w;
            total += w;
        }
        if (total <= 0) return 0;
        // Deterministic patch hash over 4x4 chart regions so routes stay coherent inside a biome and transition cleanly.
        int rx = point.X >= 0 ? point.X / 4 : (point.X - 3) / 4;
        int ry = point.Y / 4;
        uint h = unchecked(mineSeed * 0x9e3779b1u ^ (uint)rx * 0x85ebca77u ^ (uint)ry * 0xc2b2ae3du);
        h ^= h >> 16; h = unchecked(h * 0x7feb352du); h ^= h >> 15;
        int roll = (int)(h % (uint)total);
        for (int b = 0; b < 7; b++)
        {
            if (roll < weights[b]) return (byte)b;
            roll -= weights[b];
        }
        return 0;
    }

    static int BiomeWeight(int[] depths, int[] values, int depth)
    {
        if (depths.Length == 0 || values.Length == 0) return 0;
        int n = Math.Min(depths.Length, values.Length);
        if (depth <= depths[0]) return values[0];
        for (int i = 1; i < n; i++)
            if (depth <= depths[i])
            {
                int span = depths[i] - depths[i - 1];
                return span <= 0 ? values[i] : values[i - 1] + (values[i] - values[i - 1]) * (depth - depths[i - 1]) / span;
            }
        return values[n - 1];
    }

    public static (int X, int Y)? Anchor(byte[] terrain, bool destination) => Anchor(terrain, destination, out _);

    public static (int X, int Y)? Anchor(byte[] terrain, bool destination, out byte biome)
    {
        biome = byte.MaxValue;
        if (!DelveGeneration.TryParseHeader(terrain, out _, out _, out int w, out int h, out int cellsOffset)) return null;
        byte packed = terrain[cellsOffset - (destination ? 3 : 4)];
        if (packed != 0xff)
        {
            int lx = packed & 0x0f, ly = packed >> 4;
            if (lx < w && ly < h)
            {
                int at = cellsOffset + (ly * w + lx) * 5;
                if ((terrain[at + 1] & 0xf0) != 0)
                {
                    biome = (byte)(terrain[at + 1] & 0x0f);
                    return ((4 + lx * 25) * 23, (4 + (h - ly - 1) * 25) * 23);
                }
            }
        }
        (int X, int Y, byte Biome)? entrance = null, first = null, last = null, other = null;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int at = cellsOffset + (y * w + x) * 5;
                if (System.Numerics.BitOperations.PopCount((uint)(terrain[at + 1] >> 4)) != 1) continue;
                var origin = ((4 + x * 25) * 23, (4 + (h - y - 1) * 25) * 23, (byte)(terrain[at + 1] & 0x0f));
                first ??= origin;
                last = origin;
                if (terrain[at] == 1) entrance ??= origin;
                else other ??= origin;
            }
        (int X, int Y, byte Biome)? chosen = entrance is not null
            ? (destination ? other : entrance) : (destination ? last : first);
        if (chosen is { } c)
        {
            biome = c.Biome;
            return (c.X, c.Y);
        }
        return null;
    }

    /// <summary>Grid cell origin of a chart <paramref name="point"/> inside an already-loaded <paramref name="terrain"/>
    /// window, or null when the point lies outside the window or has no open cell there.</summary>
    public static (int X, int Y)? CellOrigin(byte[] terrain, DelveMine.Point point)
    {
        if (!DelveGeneration.TryParseHeader(terrain, out short minX, out ushort minY, out int w, out int h, out int cellsOffset)) return null;
        int lx = point.X - minX, ly = point.Y - minY;
        if (lx < 0 || lx >= w || ly < 0 || ly >= h) return null;
        int at = cellsOffset + (ly * w + lx) * 5;
        if ((terrain[at + 1] & 0xf0) == 0) return null;
        return ((4 + lx * 25) * 23, (4 + (h - ly - 1) * 25) * 23);
    }

    /// <summary>The feature byte of the cell at chart <paramref name="point"/> in a terrain window, or 0 outside it.</summary>
    public static byte FeatureAt(byte[] terrain, DelveMine.Point point)
    {
        if (!DelveGeneration.TryParseHeader(terrain, out short minX, out ushort minY, out int w, out int h, out int cellsOffset)) return 0;
        int lx = point.X - minX, ly = point.Y - minY;
        if (lx < 0 || lx >= w || ly < 0 || ly >= h) return 0;
        return terrain[cellsOffset + (ly * w + lx) * 5];
    }

    /// <summary>True when every step of <paramref name="route"/> is already present and reciprocally connected inside
    /// <paramref name="terrain"/>, allowing a consecutive run without reloading the instance.</summary>
    public static bool ContainsConnectedRoute(byte[] terrain, IReadOnlyList<DelveMine.Point> route)
    {
        if (route.Count < 2 || !DelveGeneration.TryParseHeader(terrain, out short minX, out ushort minY, out int w, out int h, out int cellsOffset)) return false;
        for (int i = 1; i < route.Count; i++)
        {
            var a = route[i - 1]; var b = route[i];
            long dx = (long)b.X - a.X, dy = (long)b.Y - a.Y;
            if (Math.Abs(dx) + Math.Abs(dy) != 1) return false;
            int ax = a.X - minX, ay = a.Y - minY, bx = b.X - minX, by = b.Y - minY;
            if (ax < 0 || ax >= w || ay < 0 || ay >= h || bx < 0 || bx >= w || by < 0 || by >= h) return false;
            int side = b.X > a.X ? 1 : b.X < a.X ? 3 : b.Y > a.Y ? 0 : 2;
            int opposite = (side + 2) % 4;
            int atA = cellsOffset + (ay * w + ax) * 5, atB = cellsOffset + (by * w + bx) * 5;
            if ((terrain[atA + 1] & (1 << (side + 4))) == 0 || (terrain[atB + 1] & (1 << (opposite + 4))) == 0)
                return false;
        }
        return true;
    }
    public static uint Seed(DelveMine.Point from, DelveMine.Point to) =>
        from == new DelveMine.Point(2, 0) && to == new DelveMine.Point(2, 1) ? 1u :
        to.X > from.X ? 13u : to.X < from.X ? 15u : to.Y < from.Y ? 14u : 12u;

    public static byte[] Data(uint seed)
    {
        uint direction = seed % 10;
        if (direction is < 2 or > 5) return InstanceDelve.FirstMineTerrain();
        bool vertical = direction is 2 or 4, reverse = direction is 4 or 5;
        byte outward = direction switch { 2 => 0x10, 3 => 0x20, 4 => 0x40, _ => 0x80 };
        byte inward = direction switch { 2 => 0x40, 3 => 0x80, 4 => 0x10, _ => 0x20 };
        int w = vertical ? 1 : 2, h = vertical ? 2 : 1;
        byte[] cells = new byte[w * h * 5];
        int start = (reverse ? 1 : 0) * 5, end = (reverse ? 0 : 1) * 5;
        cells[start] = 7; cells[start + 1] = outward; cells[start + 4] = 1; // IS_NODE
        cells[end] = 7; cells[end + 1] = inward; cells[end + 4] = 1;        // IS_NODE
        // Each side's 2-bit portal slot is measured from its own corner. Opposite sides need complementary
        // slots (1 + 2 = 3); zero on both sides produces disconnected terrain despite reciprocal connection bits.
        cells[start + 2] = direction switch { 2 => 1, 3 => 4, 4 => 0x20, _ => 0x80 };
        cells[end + 2] = direction switch { 2 => 0x20, 3 => 0x80, 4 => 1, _ => 4 };
        (int X, int Y) from = direction switch { 4 => (0, 1), 5 => (1, 0), _ => (0, 0) };
        (int X, int Y) to = direction switch { 2 => (0, 1), 3 => (1, 0), _ => (0, 0) };
        return InstanceDelve.DelveTerrainData(0, 0, w, h, cells, seed, routeFrom: from, routeTo: to);
    }

    // Native terrain rows run towards -Y; columns run towards +X.
    public static int Progress(uint seed, (int X, int Y) at) => (seed % 10) switch
    { 3 => at.X, 4 => at.Y, 5 => -at.X, _ => -at.Y };
}
