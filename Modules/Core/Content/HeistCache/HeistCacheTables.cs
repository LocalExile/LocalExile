using GameServer.Core;

namespace GameServer.Modules.HeistCache;

/// <summary>
/// A Smuggler's Cache's values, each with where it comes from. [measured] is one captured cache (a level 70 map
/// area); [data] is a client table. The placement spacing is the Strongboxes' own, reused, not re-measured: the
/// capture is one cache, so no placement distribution of caches is known.
/// </summary>
public static class HeistCacheTables
{
    /// <summary>The outdoor cache's metadata path [measured: the captured type]. Its murmur2 is 0x6858ece4, checked
    /// against <c>InstanceEntities.ObjectTypeHash</c> (MurmurHash2, seed 0).</summary>
    public const string Path = "Metadata/Chests/LeagueHeist/HeistSmugglersCoinCacheOutdoors";

    /// <summary>The indoor cache's metadata path [data: Chests row 2044, CoinCache_01.ao, inherits
    /// <see cref="ParentPath"/>].</summary>
    public const string IndoorPath = "Metadata/Chests/LeagueHeist/HeistSmugglersCoinCache";

    /// <summary>Act 8 Sarn Ramparts authored cache metadata path [data: Chests row 2046, secret_1.arm, inherits
    /// <see cref="RampartsParentPath"/>].</summary>
    public const string RampartsPath = "Metadata/Chests/LeagueHeist/HeistSmugglersCoinCacheRamparts";

    /// <summary>Shared parent object type in <c>object_types</c> for indoor and outdoor caches.</summary>
    public const string ParentPath = "Metadata/Chests/LeagueHeist/HeistSmugglersCache";

    /// <summary>Parent object type in <c>object_types</c> for the Act 8 Sarn Ramparts authored cache.</summary>
    public const string RampartsParentPath = "Metadata/Chests/LeagueHeist/HeistSmugglersCacheRamparts";

    /// <summary>The captured outdoor type hash: murmur2(<see cref="Path"/>) [measured].</summary>
    public const uint TypeHash = 0x6858ece4;

    sealed record IndoorAreasCache(ClientTable? Areas, ClientTable? Tags, HashSet<string> IndoorIds);
    static IndoorAreasCache? _indoorAreas;

    /// <summary>Whether <paramref name="areaId"/> carries the <c>indoors_area</c> tag in <c>WorldAreas.Tags</c>.</summary>
    public static bool IsIndoorArea(string? areaId)
    {
        if (string.IsNullOrEmpty(areaId)) return false;
        var areas = ClientTables.TableOrNull("WorldAreas");
        var tags = ClientTables.TableOrNull("Tags");
        var cached = Volatile.Read(ref _indoorAreas);
        if (cached is null || !ReferenceEquals(cached.Areas, areas) || !ReferenceEquals(cached.Tags, tags))
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (areas is not null && tags is not null)
            {
                int indoorTag = -1;
                foreach (var t in tags)
                    if (t.TextOrNull("Id") == "indoors_area") { indoorTag = t.Index; break; }
                if (indoorTag >= 0)
                {
                    foreach (var a in areas)
                        if (a.TextOrNull("Id") is { Length: > 0 } id && a.Has("Tags") && !a.IsNull("Tags")
                            && Array.IndexOf(a.Ints("Tags"), indoorTag) >= 0)
                            set.Add(id);
                }
            }
            cached = new(areas, tags, set);
            Volatile.Write(ref _indoorAreas, cached);
        }
        return cached.IndoorIds.Contains(areaId);
    }

    /// <summary>Smuggler's Cache metadata path for <paramref name="areaId"/>: <see cref="IndoorPath"/> in
    /// <c>indoors_area</c> zones, <see cref="Path"/> outdoors.</summary>
    public static string PathForArea(string? areaId) => IsIndoorArea(areaId) ? IndoorPath : Path;

    /// <summary>A cache's Positioned object size is 2 and it blocks [data: object_types, positioned_object_size 2,
    /// positioned_blocking true].</summary>
    public const int BoxSize = 2;

    /// <summary>When the loot drops after the cache opens: the drop_loot event of its model's "open" animation
    /// [data: CoinCache_01_Rusty.ao, 0.621 s].</summary>
    public const double DropSeconds = 0.621;

    /// <summary>The least distance in cells between two caches: the Strongboxes' own number, reused. The arrival and
    /// transition clearance are <c>AreaPopulation.EncounterSpot</c>'s own.</summary>
    public const int PlaceApart = 60;

    /// <summary>Area-content key reported through <see cref="GameEvents.AreaContentPresent"/> while this instance
    /// has at least one Smuggler's Cache placed.</summary>
    public const string ContentKey = "smugglers-cache";
}
