using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;

/// <summary>Atlas boss guards of the generated shrine rooms; ordinary instance population owns their lifetime.</summary>
public static class MapScarabBosses
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Pool = LoadPool();
        AwakeningGroups = [.. AwakeningVarietyRows
            .Select(group => group.Select(row => Monsters.Find(row.ToString())).OfType<MonsterCatalog.Variety>().ToArray())
            .Where((group, i) => group.Length == AwakeningVarietyRows[i].Length && group.All(v => v.Supported))];
    }

    public const string Terrors = "Shrines.Terrors", PackId = "Scarab/ShrineAtlasBoss";
    public const string AtlasPacks = "AtlasBossPacks", AtlasPackId = "Scarab/AtlasBossPack";
    static IReadOnlyList<MonsterCatalog.Variety> Pool = default!;
    static MonsterCatalog.Variety[][] AwakeningGroups = [];

    // MavenFights[0–5], using the 3.29.3c standalone encounters that can fight outside the Crucible.
    static readonly int[][] AwakeningVarietyRows =
    [
        [5178, 5184, 5171, 5189],
        [6377, 6373, 6367, 6370],
        [7596, 7588, 7584, 7592],
        [10410, 10392, 10381],
        [7604, 8385, 10387, 5277, 6379],
        [8235, 8261, 8287, 8317],
    ];

    public static void AddAwakeningGroup(List<AreaPopulation.Spawn> spawns, MapMods? mods, int tier,
        uint seed, Func<int, int, int, bool> walkable, List<string> notes)
    {
        if (tier < 16 || mods?.Get(Stat.MapRandomMavenInvitationFromScarab) is not > 0
            || AwakeningGroups.Length == 0 || spawns.Count == 0) return;

        var random = new Random(unchecked((int)(seed ^ 0x4157414b)));
        var group = AwakeningGroups[random.Next(AwakeningGroups.Length)];
        (int, int)[] entries = [.. group.Select(boss => (boss.Row, 1))];
        var pack = new PackCatalog.Pack(-1, "Scarab/Awakening", 0, 0, 0, 0, [], [], new Dictionary<int, int>())
            { FixedEntries = entries };
        int clearance = Math.Clamp(group.Max(boss => boss.ObjectSize) - 1, 0, 4);
        int packId = spawns.Max(spawn => spawn.PackId) + 1;
        var occupied = spawns.Select(spawn => (spawn.X, spawn.Y)).ToArray();
        var anchors = spawns.OrderBy(spawn => spawn.Rarity == MonsterRarity.Unique).ThenBy(_ => random.Next()).ToArray();
        foreach (var anchor in anchors)
        {
            var placed = AreaPopulation.AtPacks([(pack, anchor.X, anchor.Y, MonsterRarity.Unique)],
                (x, y) => walkable(x, y, clearance), row => entries.Any(entry => entry.Item1 == row),
                random.Next(), occupied: occupied);
            if (placed.Count != group.Length) continue;
            spawns.AddRange(placed.Select(spawn => spawn with { PackId = packId }));
            notes.Add($"Awakening Scarab: {string.Join(", ", group.Select(boss => boss.Name))}");
            return;
        }
    }

    static IReadOnlyList<MonsterCatalog.Variety> LoadPool()
    {
        var result = new List<MonsterCatalog.Variety>();
        foreach (string id in MapBossFights.Current.AtlasBosses.Distinct())
        {
            if (Monsters.Find(id) is not { } source) continue;
            // The standalone varieties omit their arena scripts. Do not transplant a campaign phase controller.
            var standalone = Monsters.All.Where(v => v.Supported && v.Name == source.Name
                && v.Id.Contains("Standalone", StringComparison.Ordinal) && !v.Id.Contains("AtlasUber", StringComparison.Ordinal))
                .OrderByDescending(v => v.Id == id + "Standalone").ThenBy(v => v.Id.Length).ThenBy(v => v.Id, StringComparer.Ordinal).FirstOrDefault();
            if (standalone is not null && result.All(v => v.Row != standalone.Row)) result.Add(standalone);
        }
        return result;
    }
    public static IReadOnlyList<MonsterCatalog.Variety> Bosses => Pool;
    public static bool IsBoss(MonsterCatalog.Variety variety) => Bosses.Any(v => v.Row == variety.Row);

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening || Bosses.Count == 0) return;
        request.HandledContent.Add(Terrors);
        if (MapDevices.IsMapArea(opening.Area.Hash16))
            request.HandledContent.Add(AtlasPacks);
    }

    /// <summary>Pandemonium replaces a whole population pack with one standalone Atlas boss. The population plan owns
    /// its objects and restoration; existing unique packs and later encounter waves are left to their owners.</summary>
    public static List<AreaPopulation.Spawn> ReplacePacks(IReadOnlyList<AreaPopulation.Spawn> source, MapMods? mods,
        uint seed, Func<int, int, int, bool> walkable, List<string>? notes = null)
    {
        int chance = Math.Clamp(mods?.Get(Stat.MapAtlasBossPackReplacementChancePct) ?? 0, 0, 100);
        if (chance == 0 || Bosses.Count == 0) return source.ToList();
        var replacements = new Dictionary<int, AreaPopulation.Spawn>();
        foreach (var group in source.Where(s => s.PackId > 0).GroupBy(s => s.PackId))
        {
            var members = group.ToArray();
            if (members.Any(s => s.Rarity == MonsterRarity.Unique || s.AdditionalSource == MapStatMonsters.LabyrinthLabel)) continue;
            // Each group has its own stable draw: skipping an already replaced group cannot shift another's result.
            var random = new Random(unchecked((int)(seed ^ 0x50414e44u ^ (uint)group.Key * 0x9e3779b9u)));
            if (random.Next(100) >= chance) continue;
            int start = random.Next(Bosses.Count);
            for (int offset = 0; offset < Bosses.Count; offset++)
            {
                var boss = Bosses[(start + offset) % Bosses.Count];
                int clearance = Math.Clamp(boss.ObjectSize - 1, 0, 4);
                var cell = members.FirstOrDefault(s => walkable(s.X, s.Y, clearance));
                if (cell is null) continue;
                replacements[group.Key] = new(boss.Row, cell.X, cell.Y, MonsterRarity.Unique, AtlasPackId) { PackId = group.Key };
                break;
            }
        }
        var emitted = new HashSet<int>();
        var result = new List<AreaPopulation.Spawn>(source.Count);
        foreach (var spawn in source)
            if (replacements.TryGetValue(spawn.PackId, out var boss))
            {
                if (emitted.Add(spawn.PackId)) result.Add(boss);
            }
            else result.Add(spawn);
        notes?.Add($"atlas boss pack replacements: {replacements.Count} ({chance}% per eligible pack)");
        return result;
    }

    public static IReadOnlyList<AreaPopulation.Spawn> Guards(Player player, IReadOnlyList<(int X, int Y)> shrines,
        IReadOnlyList<AreaPopulation.Spawn> existing, AreaLayout? layout = null)
    {
        // The population is planned ahead of the area's entry, before conn.Layout is the area's: it hands its layout.
        layout ??= player.Layout;
        if (MapModsOf(player)?.Get(Stat.MapShrinesHaveStandaloneMapBoss) is not > 0 || Bosses.Count == 0) return [];
        var random = new Random(unchecked((int)(player.Seed ^ 0x54455252)));
        var result = new List<AreaPopulation.Spawn>();
        foreach (var at in shrines.Distinct())
        {
            var boss = Bosses[random.Next(Bosses.Count)];
            var pack = new PackCatalog.Pack(-1, PackId, 1, 1, 0, 0, [], [(boss.Row, 1)], new Dictionary<int, int>());
            var guards = AreaPopulation.AtPacks([(pack, at.X + ShrinePlacement.ObjectSize + 4, at.Y, MonsterRarity.Unique)],
                (x, y) => layout.WalkableFor(x, y, Math.Clamp(boss.ObjectSize - 1, 0, 4)) && !layout.InFeatureArea(x, y),
                row => row == boss.Row, random.Next(), occupied: existing.Concat(result).Select(s => (s.X, s.Y)).Append(at));
            result.AddRange(guards);
        }
        Console.WriteLine($"[map-content] shrine atlas bosses area={layout.Id}: placed {result.Count}/{shrines.Distinct().Count()}");
        return result;
    }
}
