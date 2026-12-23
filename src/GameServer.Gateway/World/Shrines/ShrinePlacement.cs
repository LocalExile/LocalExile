using GameServer.Data.Terrain.Generation;

/// <summary>
/// Where a generated area's shrines stand and which type each one is. The level generator's shrine rooms place
/// <c>Metadata/Shrines/Shrine</c> lines in their .arm rooms (<see cref="AreaObjects.RoomObjects"/>); a line on walkable ground
/// is a shrine, and its type comes from the area seed and the cell, so the same layout and seed always roll the same shrines
/// (a re-entered instance keeps its shrines). Types may repeat, drawn from
/// <see cref="ShrineCatalog.Standard"/>: the basic shrines, so the apparition shrines (their scarab is not implemented)
/// and the lesser, greater, PVP, CTF, Royale and boss rows are not an area's random shrines.
/// <para>How many shrine rooms an area gets is the game's own roll, not this file's: the generator's extra terrain features
/// roll CoreLeagues row 1 "Shrine" against the area's WorldAreaLeagueChances chance and repeat chance, and the count it
/// gives is spent on the RoomSet's "shrine" rooms (Agents/docs/re/011-level-generation.md). A campaign zone and a map use
/// the same rule with their own values.</para>
/// </summary>
public static class ShrinePlacement
{
    /// <summary>A shrine to create: the room line's cell, angle and statue model, and the shrine type it rolls. The
    /// shrine's own .ot has no animated_object (object-types.json), so its statue is the room line's model: the
    /// tileset's <c>Metadata/Shrines/&lt;tileset&gt;_shrine.ao</c> (room-points.json, e.g. generic_shrine.ao).</summary>
    public sealed record Placed(int X, int Y, float Rotation, string Model, ShrineCatalog.ShrineDefinition Shrine);

    /// <summary>The shrine type's object type (the one the .arm rooms name), before and after its "lesser" variant.</summary>
    public const string Type = "Metadata/Shrines/Shrine", LesserType = "Metadata/Shrines/LesserShrine";

    /// <summary>The shrine type's object size (object-types.json): the walk-up range a click must be inside.</summary>
    public const int ObjectSize = 7;

    /// <summary>The shrine's own statue when a room line names none (a dev placement still has to draw).</summary>
    public const string DefaultModel = "Metadata/Shrines/generic_shrine.ao";

    /// <summary>Areas whose rooms' own shrine lines stand although random league content may not roll there
    /// (AllowsRandomLeagueEncounters): an Allflame encounter area, where the Brine King's Domain rooms place three each
    /// (coralreef_brinekingshrines_01/02.arm) and no other room places any.</summary>
    public static bool RoomShrinesOnly(ushort areaHash) => AreaTerrainPlugins.Of(areaHash)?.Name == "DeepwaterPlugin";

    /// <summary>The shrines of these room lines on this walk grid, at most <paramref name="limit"/>, in placement order.</summary>
    public static List<Placed> Plan(IReadOnlyList<PlacedTileObject> roomObjects, Func<int, int, bool> walkable, uint seed,
        int limit = int.MaxValue, int greedChancePct = 0)
    {
        var placed = new List<Placed>();
        if (limit <= 0 || ShrineCatalog.Standard.Count == 0) return placed;
        var seen = new HashSet<(int X, int Y)>();
        foreach (var o in roomObjects)
        {
            if (!string.Equals(o.Type, Type, StringComparison.Ordinal)) continue;
            if (o.X < 0 || o.Y < 0) continue;
            if (!walkable(o.X, o.Y) || !seen.Add((o.X, o.Y))) continue;
            var shrine = Roll(seed, o.X, o.Y, greedChancePct);
            placed.Add(new Placed(o.X, o.Y, o.Rotation, string.IsNullOrEmpty(o.Model) ? DefaultModel : o.Model, shrine));
            if (placed.Count >= limit) break;
        }
        return placed;
    }

    /// <summary>The deterministic type at this cell. Repeated types do not suppress later shrine rooms.</summary>
    static ShrineCatalog.ShrineDefinition Roll(uint seed, int x, int y, int greedChancePct = 0)
    {
        uint hash = unchecked(seed * 0x9e3779b1u ^ (uint)x * 0x85ebca77u ^ (uint)y * 0xc2b2ae3du);
        if (greedChancePct > 0 && ((hash >> 8) % 100) < (uint)Math.Clamp(greedChancePct, 0, 100)
            && ShrineCatalog.Find("Greed") is { } greed)
            return greed;
        var standard = ShrineCatalog.Standard;
        return standard[(int)(hash % (uint)standard.Count)];
    }
}
