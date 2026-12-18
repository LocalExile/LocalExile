using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>
/// Two client tables that tie a map stat to the area's monsters, for any map whose mods carry the stat:
/// <list type="bullet">
/// <item><c>MapInhabitants</c>: "Area is inhabited by …" (<c>map_packs_are_bone_husks</c>, <c>…_kitava_heralds</c>,
/// <c>…_porcupines</c>, <c>…_skeletons</c> …): every ordinary pack is replaced by one of the stat's packs, at its place
/// and rarity. With several such stats each pack draws from all their pools.</item>
/// <item><c>AdditionalMonstersFromMapStats</c>: "Area contains …" (<c>map_contains_the_twisted</c>, <c>…_the_feared</c>,
/// <c>…_evil_einhar</c>, <c>…_X_rogue_giants</c> …): unique monsters added where packs stand, away from the arrival.
/// <c>__col2</c> 0 adds every listed monster once; 1 adds the stat's value of them, distinct random picks when
/// <c>__col3</c> is 1, else in list order.</item>
/// </list>
/// </summary>
public static class MapStatMonsters
{
    const string InhabitantLabel = "Inhabitants/", ExtraLabel = "MapStatMonster/";
    sealed record Inhabitants(uint Stat, IReadOnlyList<PackCatalog.Pack> Packs);
    sealed record Additional(uint Stat, IReadOnlyList<int> Varieties, bool Counted, bool Random);

    static IReadOnlyList<Inhabitants> inhabitants = [];
    static IReadOnlyList<Additional> additional = [];
    static IReadOnlyList<Inhabitants> extraPacks = [];
    static IReadOnlyList<PackCatalog.Pack> t17Packs = [];
    static HashSet<int> revivingPackVarieties = [];
    internal static bool IsRevivingPackVariety(int row) => revivingPackVarieties.Contains(row);
    static IReadOnlyList<int> atlasBosses = [];
    internal const string TricksterSource = "MapStatMonster/Trickster";
    internal const string TricksterMod = "MonsterModFleeing";
    internal const string UnstableTentacleFiend = "Metadata/Monsters/LightningOrb/ElderTentacleFiendUberMaps";
    static readonly int[] StandaloneSynthesisGuardians = [7583, 7587, 7591, 7595];
    /// <summary>MonsterPacks 3146 <c>UberMapModLabyrinthTotems</c> (boss-only, no entries) names six pop-up totems; one totem per pack.</summary>
    static readonly string[] LabyrinthTotems =
    [
        "Metadata/Monsters/Totems/LabyrinthPopUpTotemIncreasedDamageTakenUberMap",
        "Metadata/Monsters/Totems/LabyrinthPopUpTotemDamageTakenOnMovementSkillUseUberMap",
        "Metadata/Monsters/Totems/LabyrinthPopUpTotemSlowUberMap",
        "Metadata/Monsters/Totems/LabyrinthPopUpTotemIncreasedDamageTakenProximityShieldUberMap_",
        "Metadata/Monsters/Totems/LabyrinthPopUpTotemDamageTakenOnMovementSkillUseProximityShieldUberMap",
        "Metadata/Monsters/Totems/LabyrinthPopUpTotemSlowProximityShieldUberMap_",
    ];
    public static readonly string LabyrinthLabel = ExtraLabel + "map_contains_x_labyrinth_hazards";

    /// <summary>"Area contains N additional packs of …" stats whose packs <c>AdditionalMonsterPacksFromStats</c> names
    /// and no other content adds (the Valdo modifiers'); each adds its value in packs.</summary>
    static readonly string[] PackStats =
    [
        "incursion_map_contains_additional_packs_of_fire_monsters",
        "incursion_map_contains_additional_packs_of_lightning_monsters",
        "incursion_map_contains_additional_packs_of_minion_monsters",
        "map_contains_additional_reviving_packs", "map_contains_frogs", "map_contains_x_additional_sulphite_golem_packs",
        "map_contains_X_additional_untainted_packs", "map_supporter_all_influence_packs",
        "map_contains_additional_packs_of_vaal_monsters",
    ];

    public static void LoadGameData()
    {
        var packs = ClientTables.TableOrEmpty("MonsterPacks").ToArray();
        inhabitants = [.. ClientTables.TableOrEmpty("MapInhabitants")
            .Where(r => r.IntOrNull("StatsKey") is not null)
            .Select(r => new Inhabitants((uint)r.Int("StatsKey") + 1,
                r.Ints("MonsterPacksKeys").Where(k => k >= 0 && k < packs.Length)
                    .Select(k => Game.Packs.Find(packs[k].Text("Id") ?? "")).OfType<PackCatalog.Pack>()
                    .Where(p => p.Entries.Count > 0).ToArray()))
            .Where(e => e.Packs.Count > 0)];
        var packStats = PackStats.Select(n => Program.Stats.Key(n)).OfType<uint>().ToHashSet();
        extraPacks = [.. ClientTables.TableOrEmpty("AdditionalMonsterPacksFromStats")
            .Where(r => r.IntOrNull("StatsKey") is int s && packStats.Contains((uint)s + 1) && r.IntOrNull("AdditionalMonsterPacksStatMode") == 0)
            .GroupBy(r => (uint)r.Int("StatsKey") + 1)
            .Select(g => new Inhabitants(g.Key, g.SelectMany(r => r.Ints("MonsterPacksKeys")).Distinct()
                .Where(k => k >= 0 && k < packs.Length).Select(k => Game.Packs.Find(packs[k].Text("Id") ?? ""))
                .OfType<PackCatalog.Pack>().Where(p => p.Entries.Count > 0).ToArray()))
            .Where(e => e.Packs.Count > 0)];
        revivingPackVarieties = extraPacks.Where(p => p.Stat == Stat.MapContainsAdditionalRevivingPacks)
            .SelectMany(p => p.Packs).SelectMany(p => p.Entries).Select(e => e.Variety).ToHashSet();
        t17Packs = [.. ClientTables.TableOrEmpty("AdditionalMonsterPacksFromStats")
            .Where(r => r.IntOrNull("StatsKey") is int s && (uint)s + 1 == Stat.MapTrePctWithT17Packs)
            .SelectMany(r => r.Ints("MonsterPacksKeys")).Distinct()
            .Where(k => k >= 0 && k < packs.Length)
            .Select(k => Game.Packs.Find(packs[k].Text("Id") ?? ""))
            .OfType<PackCatalog.Pack>().Where(p => p.Entries.Count > 0)];
        // map_contains_additional_atlas_bosses: the bosses of the Atlas maps' own areas.
        atlasBosses = [.. ClientTables.TableOrEmpty("WorldAreas")
            .Where(r => (r.Text("Id") ?? "").StartsWith("MapWorlds", StringComparison.Ordinal))
            .SelectMany(r => r.Ints("Bosses_MonsterVarietiesKeys")).Distinct()];
        additional = [.. ClientTables.TableOrEmpty("AdditionalMonstersFromMapStats")
            .Where(r => r.IntOrNull("Stat") is not null)
            .Select(r => new Additional((uint)r.Int("Stat") + 1, r.Ints("Monsters").ToArray(),
                r.IntOrNull("__col2") == 1, r.IntOrNull("__col3") == 1))];
    }

    /// <summary>The extra packs of <see cref="PackStats"/> for the population's <c>additionalPacks</c>.</summary>
    public static IReadOnlyList<AreaPopulation.AdditionalPacks> Requests(MapMods? mods)
    {
        if (mods is null) return [];
        var result = new List<AreaPopulation.AdditionalPacks>();
        foreach (var entry in extraPacks)
            if (mods.Get(entry.Stat) is int count and > 0 && entry.Packs.Where(PackSupported).ToArray() is { Length: > 0 } pool)
                result.Add(new(ExtraLabel + Program.Stats.Name(entry.Stat), pool, count, mods.PackSizeFactor));
        if (mods.Get(Stat.MapContainsXLabyrinthHazards) is int hazards and > 0 && LabyrinthPacks().ToArray() is { Length: > 0 } totems)
            result.Add(new(LabyrinthLabel, totems, hazards, 1));
        if (mods.Get(Stat.MapChanceToSpawnT17PackPct) is int chance and > 0
            && t17Packs.Where(PackSupported).ToArray() is { Length: > 0 } t17Pool)
            result.Add(new(ExtraLabel + Program.Stats.Name(Stat.MapChanceToSpawnT17PackPct), t17Pool, chance / 100, mods.PackSizeFactor)
            {
                PercentOfOrdinaryPacks = mods.Get(Stat.MapTrePctWithT17Packs),
            });
        return result;
    }

    static IEnumerable<PackCatalog.Pack> LabyrinthPacks() => LabyrinthTotems.Select(id => Monsters.Find(id))
        .OfType<MonsterCatalog.Variety>().Where(v => v.Supported).Select(v => new PackCatalog.Pack(-1,
            "MapStatMonster/LabyrinthTotem/" + v.Row, 1, 1, 0, 0, [], [(v.Row, 1)], new Dictionary<int, int>())
        { FixedEntries = [(v.Row, 1)] });

    static bool Supported(int row) => Game.Monsters.Find(row.ToString()) is { Supported: true };

    static bool PackSupported(PackCatalog.Pack pack) =>
        pack.Entries.Select(e => e.Variety).Concat(pack.BossVarieties).All(Supported);

    public static void AddUnstableTentacleFiends(List<AreaPopulation.Spawn> spawns, MapMods? mods,
        uint seed, Func<int, int, bool> walkable)
    {
        if (mods?.Get(Stat.MapPacksHaveUberTentacleFiends) is not > 0
            || Monsters.Find(UnstableTentacleFiend) is not { Supported: true } variety) return;

        var groups = spawns.Where(s => s.PackId > 0).GroupBy(s => s.PackId)
            .Where(g => g.All(s => s.Rarity != MonsterRarity.Unique
                && (!s.Pack.Contains('/') || s.Pack.StartsWith(InhabitantLabel, StringComparison.Ordinal))))
            .Select(g => g.First()).ToArray();
        var pack = new PackCatalog.Pack(-1, "MapStatMonster/UnstableTentacleFiend", 1, 1, 0, 0,
            [], [(variety.Row, 1)], new Dictionary<int, int>()) { FixedEntries = [(variety.Row, 1)] };
        var arrivals = AreaPopulation.AtPacks(groups.Select(s => (pack, s.X, s.Y, MonsterRarity.Normal)).ToArray(),
            walkable, row => row == variety.Row, unchecked((int)(seed ^ 0x54454e54)),
            occupied: spawns.Select(s => (s.X, s.Y)));
        spawns.AddRange(arrivals.Select(s => s with { PackId = groups[s.PackId - 1].PackId }));
    }

    /// <summary>The Grinning and Vaal Totems of "Area contains many Totems" (<c>map_packs_are_totems</c>: the map mod and
    /// Whakawairua Tuahu). No client table names its monsters, so these are the support totems of the
    /// <c>Metadata/Monsters/Totems/TotemMonster*</c> family.</summary>
    static readonly string[] MapTotems =
    [
        "Metadata/Monsters/Totems/TotemSlowPlayer", "Metadata/Monsters/Totems/TotemMonsterHealthRegen",
        "Metadata/Monsters/Totems/TotemMonsterDamage", "Metadata/Monsters/Totems/TotemMonsterSpeed",
    ];

    /// <summary>One or two totems in each of the area's ordinary packs.</summary>
    public static void AddTotems(List<AreaPopulation.Spawn> spawns, MapMods? mods, uint seed, Func<int, int, bool> walkable)
    {
        bool mechanical = mods?.Get(Stat.MapPacksAreMechanicalTotems) > 0;
        bool support = mechanical || mods?.Get(Stat.MapPacksAreTotems) > 0;
        bool detonate = mods?.Get(Stat.MapPacksHaveDetonateDeadTotems) > 0;
        if (!support && !detonate) return;
        // Workshop tiers I–III name the Incursion mechanical family. No count accompanies
        // the flag, so use the same one or two attendants per pack as the general totem mod.
        var totems = mechanical
            ? Monsters.All.Where(v => v.Supported && v.Id.StartsWith("Metadata/Monsters/Totems/IncursionMechanicalTotem", StringComparison.Ordinal)).ToArray()
            : MapTotems.Select(Monsters.Find).OfType<MonsterCatalog.Variety>().Where(v => v.Supported).ToArray();

        var groups = spawns.Where(s => s.PackId > 0).GroupBy(s => s.PackId)
            .Where(g => g.All(s => s.Rarity != MonsterRarity.Unique
                && (!s.Pack.Contains('/') || s.Pack.StartsWith(InhabitantLabel, StringComparison.Ordinal))))
            .Select(g => g.First()).ToArray();
        if (support)
            PlaceTotems(spawns, groups, totems, "MapStatMonster/Totems", seed ^ 0x544f544d, walkable);
        if (detonate && Monsters.Find("Metadata/Monsters/Totems/MapAffixTotemMonsterDetonateDead") is { Supported: true } totem)
            PlaceTotems(spawns, groups, [totem], "MapStatMonster/DetonationTotems", seed ^ 0x4445544f, walkable);
    }

    static void PlaceTotems(List<AreaPopulation.Spawn> spawns, AreaPopulation.Spawn[] groups,
        MonsterCatalog.Variety[] totems, string packId, uint seed, Func<int, int, bool> walkable)
    {
        if (totems.Length == 0) return;
        var rng = new Random(unchecked((int)seed));
        var rows = totems.Select(t => t.Row).ToHashSet();
        var requests = groups.Select(s =>
        {
            var picks = Enumerable.Range(0, 1 + rng.Next(2)).Select(_ => (totems[rng.Next(totems.Length)].Row, 1)).ToArray();
            var pack = new PackCatalog.Pack(-1, packId, picks.Length, picks.Length, 0, 0,
                [], picks, new Dictionary<int, int>()) { FixedEntries = picks };
            return (pack, s.X, s.Y, MonsterRarity.Normal);
        }).ToArray();
        var arrivals = AreaPopulation.AtPacks(requests, walkable, rows.Contains, rng.Next(),
            occupied: spawns.Select(s => (s.X, s.Y)));
        spawns.AddRange(arrivals.Select(s => s with { PackId = groups[s.PackId - 1].PackId }));
    }

    public static void AddTricksters(List<AreaPopulation.Spawn> spawns, MapMods? mods, uint seed,
        Func<int, int, bool> walkable)
    {
        if (mods?.Get(Stat.MapContainsXAdditionalTricksters) is not (> 0 and var count)) return;
        var groups = spawns.Where(s => s.PackId > 0 && s.Rarity != MonsterRarity.Unique
            && s.AdditionalSource is null && Supported(s.Variety)
            && Monsters.Find(s.Variety.ToString()) is { MovementSpeed: > 0 })
            .DistinctBy(s => s.PackId).ToArray();
        if (groups.Length == 0) return;
        var random = new Random(unchecked((int)seed ^ 0x54524943));
        random.Shuffle(groups);
        var requests = new (PackCatalog.Pack Pack, int X, int Y, MonsterRarity Rarity)[count];
        for (int i = 0; i < count; i++)
        {
            var anchor = groups[i % groups.Length];
            (int, int)[] entry = [(anchor.Variety, 1)];
            var pack = new PackCatalog.Pack(-1, TricksterSource, 1, 1, 0, 0, [], entry,
                new Dictionary<int, int>()) { FixedEntries = entry };
            requests[i] = (pack, anchor.X, anchor.Y, MonsterRarity.Rare);
        }
        int offset = spawns.Max(s => s.PackId);
        var arrivals = AreaPopulation.AtPacks(requests, walkable, Supported, random.Next(),
            occupied: spawns.Select(s => (s.X, s.Y)));
        spawns.AddRange(arrivals.Select(s => s with { PackId = offset + s.PackId, AdditionalSource = TricksterSource }));
    }

    public static void AddSynthesisBoss(List<AreaPopulation.Spawn> spawns, IReadOnlyList<int> areaBosses,
        MapMods? mods, uint seed, Func<int, int, int, bool> walkable)
    {
        if (mods?.Get(Stat.MapUberMapAdditionalSynthesisBoss) is not > 0) return;
        var anchor = areaBosses.Reverse().Select(row => spawns.FirstOrDefault(s =>
            s.Variety == row && s.Rarity == MonsterRarity.Unique)).OfType<AreaPopulation.Spawn>().FirstOrDefault();
        if (anchor is null) return;

        var bosses = StandaloneSynthesisGuardians.Select(row => Monsters.Find(row.ToString()))
            .OfType<MonsterCatalog.Variety>().Where(v => v.Supported).ToArray();
        if (bosses.Length == 0) return;
        var rng = new Random(unchecked((int)(seed ^ 0x53594e54)));
        var boss = bosses[rng.Next(bosses.Length)];
        var pack = new PackCatalog.Pack(-1, "MapStatMonster/SynthesisBoss", 1, 1, 0, 0,
            [], [(boss.Row, 1)], new Dictionary<int, int>()) { FixedEntries = [(boss.Row, 1)] };
        int clearance = Math.Clamp(boss.ObjectSize - 1, 0, 4);
        var arrivals = AreaPopulation.AtPacks([(pack, anchor.X, anchor.Y, MonsterRarity.Unique)],
            (x, y) => walkable(x, y, clearance), row => row == boss.Row, rng.Next(),
            occupied: spawns.Select(s => (s.X, s.Y)));
        int packId = spawns.Max(s => s.PackId) + 1;
        spawns.AddRange(arrivals.Select(s => s with { PackId = packId }));
    }

    public static List<AreaPopulation.Spawn> Apply(IReadOnlyList<AreaPopulation.Spawn> source, MapMods? mods, uint seed,
        (int X, int Y) arrival, Func<int, int, bool> floor, List<string>? notes = null)
    {
        if (mods is null) return source.ToList();
        var result = ReplaceInhabitants(source, mods, seed, floor, notes);
        // A pop-up totem is no pack monster: the area's rarity roll for its pack does not apply.
        for (int i = 0; i < result.Count; i++)
            if (result[i].AdditionalSource == LabyrinthLabel && result[i].Rarity != MonsterRarity.Normal)
                result[i] = result[i] with { Rarity = MonsterRarity.Normal };
        // A paired mode-4 stat requests extra packs at placement time, not replacements.
        if (mods.Get(Stat.MapTrePctWithT17Packs) <= 0 || mods.Get(Stat.MapChanceToSpawnT17PackPct) <= 0)
            result = ApplyT17NightmarePacks(result, mods, seed, arrival, floor, notes);
        AddMonsters(result, mods, seed, arrival, notes);
        return result;
    }

    static List<AreaPopulation.Spawn> ReplaceInhabitants(IReadOnlyList<AreaPopulation.Spawn> source, MapMods mods, uint seed,
        Func<int, int, bool> floor, List<string>? notes)
    {
        var pool = inhabitants.Where(e => mods.Get(e.Stat) > 0).SelectMany(e => e.Packs).Where(PackSupported).Distinct().ToArray();
        if (pool.Length == 0)
        {
            if (inhabitants.Any(e => mods.Get(e.Stat) > 0)) notes?.Add("map inhabitants: no supported pack in the stat's pool");
            return source.ToList();
        }
        var rng = new Random(unchecked((int)seed ^ 0x494e4842));
        var replacements = new Dictionary<int, List<AreaPopulation.Spawn>>();
        foreach (var group in source.Where(s => s.PackId > 0).GroupBy(s => s.PackId).OrderBy(g => g.Key))
        {
            var members = group.ToArray();
            // Bosses and encounters' own packs stay; only the area's ordinary packs change.
            if (members.Any(s => s.Rarity == MonsterRarity.Unique || s.AdditionalSource is not null || s.Pack.Contains('/'))) continue;
            var at = members[0];
            var made = AreaPopulation.AtPacks([(pool[rng.Next(pool.Length)], at.X, at.Y, members.Max(s => s.Rarity))], floor,
                Supported, rng.Next(), mods.PackSizeFactor);
            if (made.Count > 0) replacements[group.Key] = [.. made.Select(s => s with { PackId = group.Key, Pack = InhabitantLabel + s.Pack })];
        }
        notes?.Add($"map inhabitants: {replacements.Count} pack(s) replaced from {pool.Length} pack(s)");
        var result = new List<AreaPopulation.Spawn>();
        var emitted = new HashSet<int>();
        foreach (var spawn in source)
            if (!replacements.TryGetValue(spawn.PackId, out var replacement)) result.Add(spawn);
            else if (emitted.Add(spawn.PackId)) result.AddRange(replacement);
        return result;
    }

    static List<AreaPopulation.Spawn> ApplyT17NightmarePacks(List<AreaPopulation.Spawn> source, MapMods mods, uint seed,
        (int X, int Y) arrival, Func<int, int, bool> floor, List<string>? notes)
    {
        int replacePct = mods.Get(Stat.MapTrePctWithT17Packs);
        int extraRem = mods.Get(Stat.MapChanceToSpawnT17PackPct) % 100;
        if (replacePct <= 0 && extraRem <= 0) return source;
        var pool = t17Packs.Where(PackSupported).ToArray();
        if (pool.Length == 0) return source;
        var rng = new Random(unchecked((int)(seed ^ 0x54313750u)));
        var result = source;

        if (replacePct > 0)
        {
            var replacements = new Dictionary<int, List<AreaPopulation.Spawn>>();
            foreach (var group in source.Where(s => s.PackId > 0).GroupBy(s => s.PackId).OrderBy(g => g.Key))
            {
                var members = group.ToArray();
                if (members.Any(s => s.Rarity == MonsterRarity.Unique || s.AdditionalSource is not null || s.MirroredRare || s.Pack.Contains('/'))) continue;
                if (rng.Next(100) >= replacePct) continue;
                var at = members[0];
                var made = AreaPopulation.AtPacks([(pool[rng.Next(pool.Length)], at.X, at.Y, members.Max(s => s.Rarity))], floor,
                    Supported, rng.Next(), mods.PackSizeFactor);
                if (made.Count > 0) replacements[group.Key] = [.. made.Select(s => s with { PackId = group.Key, Pack = InhabitantLabel + "T17/" + s.Pack })];
            }
            if (replacements.Count > 0)
            {
                var next = new List<AreaPopulation.Spawn>(source.Count);
                var emitted = new HashSet<int>();
                foreach (var spawn in source)
                    if (!replacements.TryGetValue(spawn.PackId, out var replacement)) next.Add(spawn);
                    else if (emitted.Add(spawn.PackId)) next.AddRange(replacement);
                result = next;
                notes?.Add($"t17 nightmare packs: {replacements.Count} pack(s) upgraded");
            }
        }

        if (extraRem > 0 && rng.Next(100) < extraRem)
        {
            AreaPopulation.Spawn? place = null;
            long bestDistSq = -1;
            for (int i = 0; i < result.Count; i++)
            {
                var s = result[i];
                if (s.PackId <= 0 || s.Rarity == MonsterRarity.Unique) continue;
                long dx = s.X - arrival.X, dy = s.Y - arrival.Y;
                long distSq = dx * dx + dy * dy;
                if (distSq > bestDistSq) { bestDistSq = distSq; place = s; }
            }
            var anchor = place is not null ? (place.X, place.Y) : arrival;
            var made = AreaPopulation.AtPacks([(pool[rng.Next(pool.Length)], anchor.X, anchor.Y, MonsterRarity.Normal)], floor,
                Supported, rng.Next(), mods.PackSizeFactor);
            if (made.Count > 0)
            {
                int nextPack = 1;
                for (int i = 0; i < result.Count; i++)
                    if (result[i].PackId >= nextPack) nextPack = result[i].PackId + 1;
                for (int i = 0; i < made.Count; i++)
                    result.Add(made[i] with { PackId = nextPack, Pack = ExtraLabel + "T17/" + made[i].Pack });
            }
        }

        return result;
    }

    static void AddMonsters(List<AreaPopulation.Spawn> spawns, MapMods mods, uint seed, (int X, int Y) arrival, List<string>? notes)
    {
        var rng = new Random(unchecked((int)seed ^ 0x41444d53));
        var wanted = new List<(uint Stat, int Variety)>();
        foreach (var entry in additional)
        {
            int value = mods.Get(entry.Stat);
            if (value <= 0 || entry.Varieties.Count == 0) continue;
            if (!entry.Counted) wanted.AddRange(entry.Varieties.Select(v => (entry.Stat, v)));
            else if (entry.Random)
                wanted.AddRange(entry.Varieties.OrderBy(_ => rng.Next()).Take(value).Select(v => (entry.Stat, v)));
            else
                for (int i = 0; i < value; i++) wanted.Add((entry.Stat, entry.Varieties[i % entry.Varieties.Count]));
        }
        if (mods.Get(Stat.MapContainsAdditionalAtlasBosses) is int bosses and > 0)
            wanted.AddRange(atlasBosses.Where(Supported).OrderBy(_ => rng.Next()).Take(bosses)
                .Select(v => (Stat.MapContainsAdditionalAtlasBosses, v)));
        if (wanted.Count == 0) return;
        // Where the area's packs stand, the farthest from the arrival first, one monster per pack.
        var places = spawns.Where(s => s.PackId > 0 && s.Rarity != MonsterRarity.Unique)
            .GroupBy(s => s.PackId).Select(g => g.First())
            .OrderByDescending(s => (long)(s.X - arrival.X) * (s.X - arrival.X) + (long)(s.Y - arrival.Y) * (s.Y - arrival.Y))
            .ToList();
        int half = Math.Max(1, places.Count / 2);
        var far = places.Take(half).OrderBy(_ => rng.Next()).ToList();
        int nextPack = spawns.Count == 0 ? 1 : spawns.Max(s => s.PackId) + 1, placed = 0, skipped = 0;
        foreach (var (stat, variety) in wanted)
        {
            if (!Supported(variety) || far.Count == 0) { skipped++; continue; }
            var at = far[placed % far.Count];
            spawns.Add(new AreaPopulation.Spawn(variety, at.X, at.Y, MonsterRarity.Unique, ExtraLabel + Program.Stats.Name(stat))
            {
                PackId = nextPack++,
            });
            placed++;
        }
        notes?.Add($"map stat monsters: {placed} added, {skipped} not supported or without a place");
    }
}
