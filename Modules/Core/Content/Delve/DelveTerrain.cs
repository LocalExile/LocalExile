using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Delve;

/// <summary>Native terrain windows: the camp entrance is only the first trip, later trips join two mine checkpoints.</summary>
static class DelveTerrain
{
    public static DelveMine.Plan Procedural(DelveMine mine, DelveMine.Plan plan, Random random)
    {
        int minX = plan.Route.Min(p => p.X), minY = plan.Route.Min(p => p.Y);
        int w = checked(plan.Route.Max(p => p.X) - minX + 1), h = checked(plan.Route.Max(p => p.Y) - minY + 1);
        if (w > 15 || h > 15 || minX < short.MinValue || minX > short.MaxValue || minY < 0 || (long)minY + h > ushort.MaxValue)
            throw new ArgumentException("Choose a nearer destination within the mine terrain window");
        // The client draws its current-position arrow from this origin plus the room's native cell index.
        // Keep every selected corridor cell in chart coordinates; an unrelated serpentine window puts the arrow elsewhere.
        var path = plan.Route.Select(p => (X: p.X - minX, Y: p.Y - minY)).ToList();
        var terrain = new byte[10 + w * h * 5];
        terrain[0] = 0x20; terrain[8] = (byte)(w | h << 4);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(terrain.AsSpan(2), (short)minX);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(terrain.AsSpan(4), (ushort)minY);
        byte previousFeature = mine.LastScene?.DestinationFeature ?? 7;
        byte destination = (byte)random.Next(10, 21);
        while (destination == previousFeature) destination = (byte)random.Next(10, 21);
        bool breach = false;
        // Its own stream (from the trip's id), so the Breach roll leaves the shared draws, and the mines they made, as they were.
        var breachRandom = new Random(plan.Id.GetHashCode());
        for (int i = 0; i < path.Count; i++)
        {
            int at = 10 + (path[i].Y * w + path[i].X) * 5;
            byte feature = i == 0 ? previousFeature : i == path.Count - 1 ? destination : (byte)random.Next(10, 21);
            // 3.28.0: a Breach room (DelveFeatures 8) sits on the way, one per trip, never on the start or the destination.
            if (i > 0 && i < path.Count - 1 && !breach && BreachRoom(plan.Route[i].Depth, breachRandom)) { feature = BreachFeature; breach = true; }
            terrain[at] = feature;
            if (i == 0) terrain[at + 4] = 1;
            if (i == 0) continue;
            var a = path[i - 1]; var b = path[i];
            int side = b.X > a.X ? 1 : b.X < a.X ? 3 : b.Y > a.Y ? 0 : 2;
            int opposite = (side + 2) % 4, slot = random.Next(1, 3);
            int before = 10 + (a.Y * w + a.X) * 5;
            terrain[before + 1] |= (byte)(1 << (side + 4));
            terrain[at + 1] |= (byte)(1 << (opposite + 4));
            terrain[before + 2] |= (byte)(slot << (side * 2));
            terrain[at + 2] |= (byte)((3 - slot) << (opposite * 2));
        }
        uint seed;
        do seed = (uint)random.Next(2, int.MaxValue);
        while (seed is 12 or 13 or 14 or 15 || (mine.SceneSeeds ?? []).Contains(seed));
        return plan with { SceneSeed = seed, Terrain = terrain, DestinationFeature = destination };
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

    public static (int X, int Y)? Anchor(byte[] terrain, bool destination)
    {
        int w = terrain[8] & 15, h = terrain[8] >> 4;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int at = 10 + (y * w + x) * 5;
                bool start = (terrain[at + 4] & 1) != 0;
                if (System.Numerics.BitOperations.PopCount((uint)(terrain[at + 1] >> 4)) == 1 && start != destination)
                    return ((4 + x * 25) * 23, (4 + (h - y - 1) * 25) * 23);
            }
        return null;
    }

    /// <summary>Grid cell origin of a chart <paramref name="point"/> inside an already-loaded <paramref name="terrain"/>
    /// window, or null when the point lies outside the window or has no open cell there.</summary>
    public static (int X, int Y)? CellOrigin(byte[] terrain, DelveMine.Point point)
    {
        if (terrain.Length < 10 || terrain[0] != 0x20) return null;
        int w = terrain[8] & 15, h = terrain[8] >> 4;
        if (w <= 0 || h <= 0 || terrain.Length < 10 + w * h * 5) return null;
        int minX = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(terrain.AsSpan(2));
        int minY = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(terrain.AsSpan(4));
        int lx = point.X - minX, ly = point.Y - minY;
        if (lx < 0 || lx >= w || ly < 0 || ly >= h) return null;
        int at = 10 + (ly * w + lx) * 5;
        if ((terrain[at + 1] & 0xf0) == 0) return null;
        return ((4 + lx * 25) * 23, (4 + (h - ly - 1) * 25) * 23);
    }

    /// <summary>True when every step of <paramref name="route"/> is already present and reciprocally connected inside
    /// <paramref name="terrain"/>, allowing a consecutive run without reloading the instance.</summary>
    public static bool ContainsConnectedRoute(byte[] terrain, IReadOnlyList<DelveMine.Point> route)
    {
        if (route.Count < 2 || terrain.Length < 10 || terrain[0] != 0x20) return false;
        int w = terrain[8] & 15, h = terrain[8] >> 4;
        if (w <= 0 || h <= 0 || terrain.Length < 10 + w * h * 5) return false;
        int minX = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(terrain.AsSpan(2));
        int minY = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(terrain.AsSpan(4));
        for (int i = 1; i < route.Count; i++)
        {
            var a = route[i - 1]; var b = route[i];
            int ax = a.X - minX, ay = a.Y - minY, bx = b.X - minX, by = b.Y - minY;
            if (ax < 0 || ax >= w || ay < 0 || ay >= h || bx < 0 || bx >= w || by < 0 || by >= h) return false;
            int side = b.X > a.X ? 1 : b.X < a.X ? 3 : b.Y > a.Y ? 0 : 2;
            int opposite = (side + 2) % 4;
            int atA = 10 + (ay * w + ax) * 5, atB = 10 + (by * w + bx) * 5;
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
        byte[] terrain = [0x20, 0, 0, 0, 0, 0, 0, 0, vertical ? (byte)0x21 : (byte)0x12, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        int start = reverse ? 15 : 10, end = reverse ? 10 : 15;
        terrain[start] = 7; terrain[start + 1] = outward; terrain[start + 4] = 1; // completed checkpoint
        terrain[end] = 7; terrain[end + 1] = inward;
        // Each side's 2-bit portal slot is measured from its own corner. Opposite sides need complementary
        // slots (1 + 2 = 3); zero on both sides produces disconnected terrain despite reciprocal connection bits.
        terrain[start + 2] = direction switch { 2 => 1, 3 => 4, 4 => 0x20, _ => 0x80 };
        terrain[end + 2] = direction switch { 2 => 0x20, 3 => 0x80, 4 => 1, _ => 4 };
        return terrain;
    }

    // Native terrain rows run towards -Y; columns run towards +X.
    public static int Progress(uint seed, (int X, int Y) at) => (seed % 10) switch
    { 3 => at.X, 4 => at.Y, 5 => -at.X, _ => -at.Y };
}
