using GameServer.Core;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    const string AzuriteSpawner = "Metadata/Terrain/Leagues/Delve/Objects/EncounterSpawners/AzuriteEncounters/";

    sealed record AzuriteSpawn(PlacedTileObject Site, MonsterCatalog.Variety Variety, bool Boss);

    static AzuriteSpawn[][] AzuriteWaves(ServerLevels.Level? scene, PlacedArmRoom? room, int depth)
    {
        if (scene is null || room is null || !ClientTables.Has("DelveMonsterSpawners")) return [];
        var rows = ClientTables.Table("DelveMonsterSpawners")
            .Where(r => r.Int("__col1") <= depth)
            .ToLookup(r => r.Text("BaseMetadata"), StringComparer.OrdinalIgnoreCase);
        var sites = scene.RoomObjects.Where(site => site.Type.StartsWith(AzuriteSpawner, StringComparison.OrdinalIgnoreCase)
            && site.SourceRoom is { } owner && owner.X * 23 == room.X && owner.Y * 23 == room.Y
            && owner.Orientation == room.Code && owner.Room.Path.Equals(room.Path, StringComparison.OrdinalIgnoreCase));
        var spawns = new List<AzuriteSpawn>();
        // Each family has alternative placements. Retain a small fixed selection while giving room-specific
        // guardians priority over overlapping swarm markers. The room controller's wave timing is approximated.
        var claimed = new HashSet<(int X, int Y)>();
        foreach (var family in sites.GroupBy(site => site.Type, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Key.EndsWith("Boss", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(g => g.Key.EndsWith("_DefenceCrystal", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(g => g.Key.EndsWith("_CaveDweller1", StringComparison.OrdinalIgnoreCase)))
        {
            var row = rows[family.Key].OrderByDescending(r => r.Int("__col1")).Select(r => (ClientRow?)r).FirstOrDefault();
            if (row is null) continue;
            var variety = row.Value.Ints("Monster").Select(i => Monsters.Find(i.ToString())).FirstOrDefault(v => v is { Supported: true });
            if (variety is null) continue;
            bool boss = family.Key.EndsWith("Boss", StringComparison.OrdinalIgnoreCase);
            foreach (var site in family.Where(p => claimed.Add((p.X, p.Y))).Take(boss ? 1 : 2))
                spawns.Add(new(site, variety, boss));
        }

        var waves = Enumerable.Range(0, DelveJourney.FinaleWaveCount).Select(_ => new List<AzuriteSpawn>()).ToArray();
        int next = 0;
        foreach (var spawn in spawns)
        {
            int wave = spawn.Boss ? waves.Length - 1 : next++ % waves.Length;
            waves[wave].Add(spawn);
        }
        return waves.Any(w => w.Count == 0) ? [] : waves.Select(w => w.ToArray()).ToArray();
    }
}
