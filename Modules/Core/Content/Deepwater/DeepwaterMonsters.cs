using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The league's monsters of a run: planned per cell at the run's start from its biome's MonsterPacks (3149-3167),
/// and spawned only when a lantern's light first covers a pack's centre. The monsters then behave as any other.
/// The real server's mechanism is not known (stat <c>deepwater_hidden_monster_while_not_lantern_touched</c> suggests it
/// placed them hidden); spawning on the light is our guess, as are the counts and spacing below.</summary>
internal static class DeepwaterMonsters
{
    /// <summary>A module-defined monster stat for DeepwaterLifeScalingPerLevel's more life (the .ot's AdditionalLifeScaling
    /// index 26, DeepwaterBase.ot), handed over to MonsterModEffects in DeepwaterModule.Load.</summary>
    public static readonly uint LevelMoreLife = Stat.Of("deepwater_level_scaling_life_+%_final");

    /// <summary>A planned pack: its kind, its centre and rarity, and its members (from AreaPopulation.AtPacks).</summary>
    public sealed record Pack(int Cell, PackCatalog.Pack Kind, int X, int Y, MonsterRarity Rarity, IReadOnlyList<AreaPopulation.Spawn> Members);

    // G: the spacing between planned centres, their clearance, and the safe ring around the start (the .ot's killzone 3).
    const int Apart = 25, Clearance = 3, StartClear = 36, Tries = 60;
    const string FriendlyJellyfish = "Metadata/Monsters/DeepwaterLeague/FriendlyJellyfish";
    /// <summary>The highest run level (G: as a map's).</summary>
    public const int MaxLevel = 84;

    static Dictionary<int, int> PacksPerRoom = [];
    static Dictionary<int, int> MinLevels = [];
    static Dictionary<int, int> MoreLife = [];
    static HashSet<int> BrineKingRooms = [];

    public static void LoadGameData()
    {
        var rooms = ClientTables.TableOrEmpty("DeepwaterRooms");
        PacksPerRoom = rooms.ToDictionary(r => r.Index, r => r.IntOrNull("__col8") ?? 0);
        BrineKingRooms = rooms.Where(r => r.Ints("Stats").Zip(r.Ints("StatValues")).Any(pair =>
            pair.First + 1 == Stat.MapRareMonstersAreBrineKingTouched && pair.Second > 0)).Select(r => r.Index).ToHashSet();
        MinLevels = ClientTables.TableOrEmpty("MonsterPacks")
            .ToDictionary(r => r.Index, r => r.IntOrNull("MinLevel") ?? 0);
        MoreLife = ClientTables.TableOrEmpty("DeepwaterLifeScalingPerLevel")
            .Where(r => r.IntOrNull("Level") is not null).ToDictionary(r => r.Int("Level"), r => r.IntOrNull("Life") ?? 0);
        DeepwaterSpawners.LoadGameData();
    }

    /// <summary>DeepwaterLifeScalingPerLevel's Life (percent more life) at a level, clamped to the table.</summary>
    public static int LifeAt(int level)
    {
        var table = MoreLife;
        if (table.Count == 0) return 0;
        return table.TryGetValue(Math.Clamp(level, table.Keys.Min(), table.Keys.Max()), out int life) ? life : 0;
    }

    static bool Spawnable(int variety) => Monsters.Find(variety.ToString()) is { Supported: true };

    /// <summary>The run's packs: per cell DeepwaterRooms <c>__col8</c> packs (8 in every room, 0 in Kishara's Rest; G that
    /// the column is the pack count), each a weighted pick from the cell's biome's scattered packs whose MinLevel is at
    /// most the run's level, centred on a walkable cell with clearance 3, 25 cells from the others and 36 from the start.
    /// The area-0 packs (crab buff, octopus, starfish, coral crab, quill crab) belong to special rooms and are not placed.</summary>
    /// <remarks>A planned run's cell (its own stats and the Voyage-wide ones, DeepwaterPlan.Effective) changes its packs:
    /// <c>map_number_of_magic/rare_packs_+%</c> scale the magic and rare chances, and each
    /// <c>chart_contains_x_additional_*_packs</c> adds that many packs of its kind
    /// (all G: the counts and the kinds' packs are not in the client data).</remarks>
    public static List<Pack> Plan(AreaLayout layout, uint seed, DeepwaterRun run, Action<string> log)
    {
        var random = new Random(AreaPopulation.PopulationSeed(layout.Hash, seed) ^ 0x44575052);
        var start = run.Board.Cells[0].Point("default") ?? (layout.SpawnX, layout.SpawnY);
        var centres = new List<(int X, int Y)>();
        var taken = new List<(int X, int Y)>();
        var plan = new List<Pack>();
        var notes = new List<string>();
        var jellyfish = run.Plan?.Global.GetValueOrDefault(Stat.ChartPacksHaveFriendlyJellyfish) > 0
            ? Monsters.Find(FriendlyJellyfish) : null;
        foreach (var cell in run.Board.Cells)
        {
            int count = PacksPerRoom.GetValueOrDefault(cell.Room);
            if (count <= 0 || cell.BiomeArea is not { } biome) continue;
            var pool = Pool(biome, run.Level);
            if (pool.Count == 0) { notes.Add($"cell {cell.Index} {biome}: no packs"); continue; }
            var stats = run.Plan?.Effective(cell.Index);
            var extra = stats is null ? [] : Additional(stats, pool);
            int magic = stats is null ? 100 : Math.Max(0, 100 + stats.GetValueOrDefault(Stat.MapNumberOfMagicPacksPlusPct));
            int rare = stats is null ? 100 : Math.Max(0, 100 + stats.GetValueOrDefault(Stat.MapNumberOfRarePacksPlusPct));
            double packSize = stats is null ? 1.0 : Math.Max(0.1, (100 + stats.GetValueOrDefault(Stat.MapPackSizePlusPct)) / 100.0);
            var kinds = new List<string>();
            int pieces = AddSetPieces(cell, plan, taken, layout);
            if (pieces > 0) kinds.Add($"{pieces} set-piece monsters");
            for (int i = 0; i < count + extra.Count; i++)
            {
                if (Centre(layout, cell, start, centres, random) is not { } at) break;
                centres.Add(at);
                var kind = i < count ? Pick(pool, random) : extra[i - count];
                var rarity = Rarity(random, magic, rare);
                var members = AreaPopulation.AtPacks([(kind, at.X, at.Y, rarity)], (x, y) => layout.WalkableFor(x, y, 1),
                    Spawnable, random.Next(), size: packSize, occupied: taken);
                if (members.Count == 0) continue;
                taken.AddRange(members.Select(m => (m.X, m.Y)));
                if (jellyfish is { Supported: true })
                    members.Add(new AreaPopulation.Spawn(jellyfish.Row, at.X, at.Y, MonsterRarity.Normal, kind.Id));
                plan.Add(new Pack(cell.Index, kind, at.X, at.Y, rarity, members));
                kinds.Add(kind.Id.Replace("Deepwater", "") + (rarity == MonsterRarity.Normal ? "" : $"({rarity})"));
            }
            bool wantOctopus = stats?.GetValueOrDefault(Stat.ChartContainsGiantOctopus) > 0;
            bool wantCrab = stats?.GetValueOrDefault(Stat.ChartContainsCrabMiniboss) > 0;
            void AddMiniboss(string varietyId)
            {
                if (Monsters.Find(varietyId) is not { Supported: true } boss
                    || Centre(layout, cell, start, centres, random) is not { } bossAt) return;
                centres.Add(bossAt);
                taken.Add(bossAt);
                var bossPack = new PackCatalog.Pack(-1, boss.Name, 1, 1, 0, 0, [], [(boss.Row, 1)], new Dictionary<int, int>());
                plan.Add(new Pack(cell.Index, bossPack, bossAt.X, bossAt.Y, MonsterRarity.Unique,
                    [new AreaPopulation.Spawn(boss.Row, bossAt.X, bossAt.Y, MonsterRarity.Unique, boss.Name)]));
                kinds.Add($"{boss.Name}(Unique)");
            }
            if (wantOctopus) AddMiniboss(DeepwaterCursedDucats.FilthscrabbleVariety);
            if (wantCrab) AddMiniboss(DeepwaterCursedDucats.CaptainsbaneVariety);
            // G: occasional Filthscrabble (Sandy) or Captainsbane (Coral) miniboss so their Cursed Ducats are organically obtainable.
            int minibossChance = DeepwaterLoot.Setting("deepwater_miniboss_chance");
            string? minibossId = biome switch
            {
                "DeepwaterSandy" when !wantOctopus => DeepwaterCursedDucats.FilthscrabbleVariety,
                "DeepwaterCoralForest" or "DeepwaterCoralReef" when !wantCrab => DeepwaterCursedDucats.CaptainsbaneVariety,
                _ => null,
            };
            if (minibossId is not null && minibossChance > 0 && random.Next(100) < minibossChance)
                AddMiniboss(minibossId);
            notes.Add($"cell {cell.Index} {biome}: {kinds.Count}/{count} [{string.Join(", ", kinds)}]");
        }
        log($"Allflame monsters: {plan.Count} packs, {plan.Sum(p => p.Members.Count)} monsters planned at level {run.Level} (life +{LifeAt(run.Level)}% more); "
            + string.Join("; ", notes));
        return plan;
    }

    const string LeagueMonsters = "Metadata/Monsters/DeepwaterLeague/";
    // Eldritch Depths' rooms (44/45) name it at their monster points.
    const string ConsumingPhantasm = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumePhantasmDeepwater";
    static readonly PackCatalog.Pack SetPiecePack = new(-2, "DeepwaterRoomSetPiece", 1, 1, 0, 0, [], [], new Dictionary<int, int>());

    /// <summary>A room's own monsters, at its points named after a variety (the .arm's monster points): the Sea Pillars'
    /// pillar starfish (DeepwaterRooms 46/47: 2 <c>GiantStarfishPillarShort</c>, 3 <c>GiantStarfishPillarTall_</c> on the
    /// starfish columns), the Infested Bathyspheres' octopuses (21/22: 5 <c>OctopusParasiteBathysphere</c>) and Eldritch
    /// Depths' Consuming Phantasms (44/45: 12 and 11 <c>ConsumePhantasmDeepwater</c>, Normal, G). Each is
    /// a one-member pack released by the light like the others. The pillar starfish and the bathysphere octopuses are
    /// then held in their waiting pose for their trigger (DeepwaterSpawners); the phantasms act at once. G: one
    /// bathysphere octopus per room is Rare (the upgrade's Alchemical Exchange drops from a rare Wriggling Horror
    /// there, DeepwaterUpgrades.Drops; the room's Sandy packs have no octopus); the rest are Normal. No random draw
    /// here, but these points join <paramref name="taken"/>, so packs placed afterwards around it
    /// (AtPacks, occupied: taken) can move. A phantasm point off the floor moves to the floor beside it (it walks; the
    /// pillar starfish stand on their columns).</summary>
    static int AddSetPieces(DeepwaterBoard.Cell cell, List<Pack> plan, List<(int X, int Y)> taken, AreaLayout layout)
    {
        int added = 0;
        bool rareGiven = false;
        foreach (var (name, x, y, angle) in cell.Points)
        {
            if (!(name.StartsWith(LeagueMonsters, StringComparison.Ordinal) || name == ConsumingPhantasm)
                || Monsters.Find(name) is not { Supported: true } variety) continue;
            var rarity = MonsterRarity.Normal;
            if (variety.Id == LeagueMonsters + "OctopusParasiteBathysphere" && !rareGiven) { rarity = MonsterRarity.Rare; rareGiven = true; }
            var at = name != ConsumingPhantasm || layout.WalkableFor(x, y, 1) ? (X: x, Y: y) : layout.Near((x, y));
            var spawn = new AreaPopulation.Spawn(variety.Row, at.X, at.Y, rarity, SetPiecePack.Id);
            Angles.AddOrUpdate(spawn, new(angle));
            plan.Add(new Pack(cell.Index, SetPiecePack, at.X, at.Y, rarity, [spawn]));
            taken.Add((at.X, at.Y));
            added++;
        }
        return added;
    }

    /// <summary>Picks a supported monster variety Id from <paramref name="biome"/>'s scattered packs (fallback
    /// <c>DeepwaterSandy</c>), for Essence monolith placement inside a Deepwater cell.</summary>
    internal static string? PickVariety(string? biome, int level, Random random)
    {
        var pool = biome is not null ? Pool(biome, level) : [];
        if (pool.Count == 0 && biome != "DeepwaterSandy") pool = Pool("DeepwaterSandy", level);
        if (pool.Count == 0) return null;
        var pack = Pick(pool, random);
        var entries = pack.Entries.Where(e => Spawnable(e.Variety)).ToArray();
        if (entries.Length == 0) return null;
        int roll = random.Next(Math.Max(1, entries.Sum(e => e.Weight)));
        int variety = entries[^1].Variety;
        foreach (var e in entries) if ((roll -= e.Weight) < 0) { variety = e.Variety; break; }
        return Monsters.Find(variety.ToString())?.Id;
    }

    /// <summary>A biome's scattered packs whose MinLevel is at most the run's level and that have a monster the server
    /// spawns, with their weights.</summary>
    static List<(PackCatalog.Pack Pack, int Weight)> Pool(string biome, int level) => [.. (Packs.For(biome)?.Scattered ?? [])
        .Where(p => MinLevels.GetValueOrDefault(p.Pack.Row) <= level && p.Pack.Entries.Any(e => Spawnable(e.Variety)))];

    internal static MonsterRarity Rarity(Random random) => Rarity(random, 100, 100);

    /// <summary>A pack's rarity with the magic and rare chances scaled by <paramref name="magic"/> and
    /// <paramref name="rare"/> percent (100: unchanged).</summary>
    static MonsterRarity Rarity(Random random, int magic, int rare)
    {
        int rareChance = AreaPopulation.RareChance * rare, magicChance = AreaPopulation.MagicChance * magic;
        int roll = random.Next(10000);
        return roll < rareChance ? MonsterRarity.Rare : roll < rareChance + magicChance ? MonsterRarity.Magic : MonsterRarity.Normal;
    }

    // The kinds of chart_contains_x_additional_<kind>_packs and the MonsterPacks they take, the cell's own pool first (G).
    static readonly (uint Stat, string[] Packs)[] AdditionalKinds =
    [
        (Stat.ChartContainsXAdditionalCrabPacks, ["DeepwaterSandyCrabPack", "DeepwaterCoralCrabPack"]),
        (Stat.ChartContainsXAdditionalStarfishPacks, ["DeepwaterStarfishStatPack"]),
        (Stat.ChartContainsXAdditionalOctopusPacks, ["DeepwaterOctopusStatPack"]),
        (Stat.ChartContainsXAdditionalDrownedPacks, ["DeepwaterDrownedPack", "DeepwaterDrownedPackSlam"]),
        (Stat.ChartContainsXAdditionalSeaBeastPacks, ["DeepwaterSandyBeastPackStarfish", "DeepwaterSandyBeastPackNoStarfish"]),
        (Stat.ChartContainsAnAdditionalPiratePack, ["atlas-ghostpirate1", "atlas-ghostpirate2", "Act6-GhostPirateGreen", "expedition-ghost-pirates"]),
    ];

    /// <summary>The extra packs a cell's stats ask for, in order.</summary>
    static List<PackCatalog.Pack> Additional(Dictionary<uint, int> stats, List<(PackCatalog.Pack Pack, int Weight)> pool)
    {
        var extra = new List<PackCatalog.Pack>();
        foreach (var (stat, ids) in AdditionalKinds)
        {
            int count = Math.Clamp(stats.GetValueOrDefault(stat), 0, 20);
            if (count == 0) continue;
            var kind = pool.Select(p => p.Pack).FirstOrDefault(p => ids.Contains(p.Id))
                ?? ids.Select(id => Packs.Find(id)).FirstOrDefault(p => p is not null && p.Entries.Any(e => Spawnable(e.Variety)));
            if (kind is null) continue;
            for (int i = 0; i < count; i++) extra.Add(kind);
        }
        return extra;
    }

    /// <summary>A run's monster mods at <paramref name="level"/>: its more life, Cursed Ducat monster stats, and a Voyage
    /// cell's map effects (null when there are none).</summary>
    public static MonsterModSet? ModsFor(int level, IReadOnlyDictionary<uint, int>? cell, IReadOnlyDictionary<uint, int>? cursed = null)
    {
        var merged = DeepwaterCursedDucats.MergeMonsterStats(cell, cursed);
        var stats = merged is null ? new Dictionary<uint, int>() : new Dictionary<uint, int>(merged);
        if (LifeAt(Math.Clamp(level, 1, MaxLevel)) is int life and not 0) stats[LevelMoreLife] = stats.GetValueOrDefault(LevelMoreLife) + life;
        return stats.Count == 0 ? null : new MonsterModSet([], [], new MonsterModEffects(stats));
    }

    static PackCatalog.Pack Pick(List<(PackCatalog.Pack Pack, int Weight)> pool, Random random)
    {
        int roll = random.Next(Math.Max(1, pool.Sum(p => p.Weight)));
        foreach (var (pack, weight) in pool) if ((roll -= weight) < 0) return pack;
        return pool[^1].Pack;
    }

    static (int X, int Y)? Centre(AreaLayout layout, DeepwaterBoard.Cell cell, (int X, int Y) start, List<(int X, int Y)> centres, Random random)
    {
        for (int t = 0; t < Tries; t++)
        {
            int x = random.Next(cell.X0, cell.X1), y = random.Next(cell.Y0, cell.Y1);
            if (!layout.WalkableFor(x, y, Clearance)) continue;
            if (Near((x, y), start, StartClear)) continue;
            if (centres.Any(c => Near((x, y), c, Apart))) continue;
            return (x, y);
        }
        return null;
    }

    static bool Near((int X, int Y) a, (int X, int Y) b, int distance)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy < (long)distance * distance;
    }

    // G: the packs of one lantern arrive as a wave out from it, over this many seconds across its light.
    const double WaveSeconds = 0.6;

    /// <summary>Spawns the planned packs whose centre is inside <paramref name="lantern"/>'s full light, and takes them off
    /// the plan. Called on each lantern placement (and for the first lantern), never per tick. The monsters belong to
    /// the instance (kept for a re-entry), carry <c>is_near_deepwater_lantern</c> and <c>deepwater_lantern_touched</c>
    /// (G that the real server set them so) and make their entrance (DeepwaterEntrances: the Emerge clip where their
    /// .act has one). They come in a wave out from the lantern (G), each pack staggered as a buried pack rises
    /// (MonsterEmerge.SchedulePackEmergeLocked), on the area's frames after this returns: one array per lantern, no
    /// per-monster task.</summary>
    public static Task Release(IModuleContext module, Player player, DeepwaterRun run, DeepwaterRun.Lantern lantern)
    {
        List<Pack> due;
        int radius = DeepwaterConstants.BaseLanternRadius;
        lock (run.Gate)
        {
            due = run.Planned.Where(p => DeepwaterRun.InFullLanternRadius((p.X, p.Y), lantern)).ToList();
            if (due.Count == 0) return Task.CompletedTask;
            run.Planned.RemoveAll(due.Contains);
            run.ReleasedPacks += due.Count;
        }
        var random = AreaRng(player);
        int total = 0;
        foreach (var p in due) total += p.Members.Count;
        var order = new (double At, Pack Pack, int Member)[total];
        int k = 0;
        foreach (var p in due)
        {
            double dx = p.X - lantern.X, dy = p.Y - lantern.Y;
            double start = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / Math.Max(1, radius)) * WaveSeconds;
            for (int i = 0; i < p.Members.Count; i++) order[k++] = (start + DeepwaterEntrances.Stagger(i, random), p, i);
        }
        Array.Sort(order, static (a, b) => a.At.CompareTo(b.At));
        global::Game.SendAfter(player, 0, () => Arrive(module, player, run, lantern, due, order));
        return Task.CompletedTask;
    }

    // The lantern's packs, member by member at their times; what a connection that leaves does not spawn goes back on the
    // plan (the next lantern over it, or whoever runs the instance next, brings it).
    static async Task Arrive(IModuleContext module, Player player, DeepwaterRun run, DeepwaterRun.Lantern lantern, List<Pack> due,
        (double At, Pack Pack, int Member)[] order)
    {
        int spawned = 0, next = 0;
        double start = AreaTime(player);
        try
        {
            for (; next < order.Length; next++)
            {
                if (player.Closed || player.LeavingArea) break;
                double wait = start + order[next].At - AreaTime(player);
                if (wait > 0.02) await AreaDelay(player, wait);
                if (player.Closed || player.LeavingArea) break;
                var (_, pack, member) = order[next];
                if (await SpawnOne(player, run, pack.Members[member], wave: false) != 0) spawned++;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection closed while sending.
        }
        finally
        {
            lock (run.Gate)
            {
                run.ReleasedMonsters += spawned;
                if (next < order.Length)
                    foreach (var group in order.Skip(next).GroupBy(o => o.Pack))
                        run.Planned.Add(group.Key with { Members = [.. group.Select(o => group.Key.Members[o.Member])] });
            }
        }
        module.Log($"{CharacterName(player)}: lantern {lantern.Order} at ({lantern.X}, {lantern.Y}) woke {due.Count} packs, {spawned} monsters"
            + (next < order.Length ? $" ({order.Length - next} put back: the connection left)" : "") + " ("
            + string.Join(", ", due.Select(p => $"{p.Kind.Id} cell {p.Cell} at ({p.X}, {p.Y})")) + ")");
    }

    static readonly (uint Key, int Value)[] LanternMonsterStats =
    [
        (Stat.IsNearDeepwaterLantern, 1),
        (Stat.DeepwaterLanternTouched, 1),
    ];

    // DeepwaterBaseWaveOnly.ot: wave_monster 1 in the creation (its on_spawned_alive reads it: the water-skin entrance);
    // size 1 for the large types (the .ot's own on_initial_position_set writes it; sent as well, harmless if the client
    // also does: its despawn picks water_skin_large.epk).
    static readonly Func<MonsterObject, MonsterObject> WaveShape = o => o with { StateMachine = o.StateMachine?.Set("wave_monster", 1) };
    static readonly Func<MonsterObject, MonsterObject> WaveLargeShape = o => o with { StateMachine = o.StateMachine?.Set("wave_monster", 1).Set("size", 1) };

    // The flag beside the stats SpawnOne gives the Consuming Phantasm, set on every creation: one saved on area leave
    // and restored keeps its stats but not the flag.
    internal static void ShieldPhantasm(Player player, uint id, SpawnedMonster monster)
    {
        if (monster.Variety?.Id == ConsumingPhantasm) monster.DamageImmune = true;
    }

    static bool Large(MonsterCatalog.Variety variety) => variety.StateMeta.TryGetValue("size", out var meta) && meta.HasClientWriter;

    /// <summary>The rotation of a room's set-piece monster (its point's angle), by its planned spawn.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AreaPopulation.Spawn, System.Runtime.CompilerServices.StrongBox<float>> Angles = new();

    // Spawns one monster at the run's level with its more life and the lantern stats (G that the real server set them
    // so), and plays its entrance: a swarm's wave_monster entrance, else DeepwaterEntrances' (a set piece with an entrance is held for
    // its trigger, DeepwaterSpawners). Returns its id, 0 when none was spawned. Also the seabed spawners' (DeepwaterSpawners),
    // which give their own rotation.
    internal static async Task<uint> SpawnOne(Player player, DeepwaterRun run, AreaPopulation.Spawn m, bool wave, float? rotation = null)
    {
        if (player.Closed || player.LeavingArea) return 0;
        if (Monsters.Find(m.Variety.ToString()) is not { Supported: true } variety) return 0;
        byte level = (byte)Math.Clamp(run.Level, 1, MaxLevel);
        if (variety.Id == FriendlyJellyfish)
            return await SpawnMonster(player, variety, level, MonsterRarity.Normal, m.X, m.Y,
                friendly: true, log: false, alone: false, instanceOwned: true, nonBlocking: true);
        var runMods = run.RunMods ?? ModsFor(level, null);
        int cell = run.CellIndex(m.X, m.Y);
        var extraMods = run.CellMods is { } cells && (uint)cell < (uint)cells.Length ? cells[cell] : runMods;
        var rarity = m.Rarity;
        bool minimumMagic = run.CellRules is { } rules && (uint)cell < (uint)rules.Length ? rules[cell].MinimumMagic
            : run.Plan?.Global.GetValueOrDefault(Stat.MapAllMonsterPacksMagicAndAllowRareChancePct) > 0;
        if (minimumMagic && rarity == MonsterRarity.Normal) rarity = MonsterRarity.Magic;
        // map_rare_monsters_trapped_in_essences: imprison rare monsters in Essence monoliths (respecting cell/upgrade mods).
        var touched = rarity == MonsterRarity.Rare ? PantheonTouchFor(player, run, cell) : null;
        if (!wave && rarity == MonsterRarity.Rare && run.CellRules is { } essenceRules
            && (uint)cell < (uint)essenceRules.Length && essenceRules[cell].RareTrappedInEssence)
        {
            var cellMods = run.Plan is not null ? new MapMods(run.Plan.Effective(cell)) : (MapModsOf(player) ?? MapMods.None);
            string source = $"{m.Pack}/{m.Variety}/{m.X}/{m.Y}";
            if (await MapEssences.ImprisonVariety(player, m.X, m.Y, variety.Id, source, level, cellMods,
                new Random(unchecked((int)player.Seed ^ m.X * 397 ^ m.Y)), extraMods?.Effects.Ids, extraMods?.SpawnAreaStats, touched?.Id))
                return 0;
        }
        MonsterModSet? rolledMods = null;
        if (rarity == MonsterRarity.Magic && run.CellRules is { } magicRules
            && (uint)cell < (uint)magicRules.Length && magicRules[cell].MagicExtraMods is int extraMagic and > 0)
        {
            rolledMods = MonsterModsFor(player, variety, level, rarity, null, alone: false, extraMagicMods: extraMagic);
        }
        if (touched is { } touch)
            rolledMods = RollRareWithForced(player, variety, level, AreaRng(player), touch);
        var entrance = DeepwaterEntrances.Of(variety);
        if (wave && entrance != DeepwaterEntrances.Entrance.Framework) entrance = DeepwaterEntrances.Entrance.None;
        var shape = wave ? (Large(variety) ? WaveLargeShape : WaveShape) : DeepwaterEntrances.Shape(entrance);
        // A room's set piece stands exactly at its point (a pillar starfish on its column, which is not walkable floor).
        bool setPiece = Angles.TryGetValue(m, out var angle);
        float facing = rotation ?? (setPiece ? angle!.Value : 0);
        // ConsumePhantasm.ot: it cannot be damaged, stunned, knocked back or cursed; its own burst still ends it.
        if (variety.Id == ConsumingPhantasm)
        {
            var set = extraMods ?? MonsterModSet.None;
            extraMods = set with
            {
                Effects = set.Effects.Plus(Stat.BaseCannotBeDamaged, 1).Plus(Stat.BaseCannotBeStunned, 1)
                    .Plus(Stat.CannotBeKnockedBack, 1).Plus(Stat.ImmuneToCurses, 1),
            };
        }
        uint id = await SpawnMonster(player, variety, level, rarity, m.X, m.Y, log: false,
            mods: rolledMods, alone: false, unrisen: DeepwaterEntrances.Unrisen(entrance), rotation: facing,
            extraStats: LanternMonsterStats, extraMods: extraMods,
            placement: setPiece ? MonsterPlacement.Established : MonsterPlacement.Proposed, instanceOwned: true, shape: shape);
        if (id == 0) return 0;
        if (DeepwaterEntrances.Waits(entrance))
        {
            DeepwaterEntrances.Hold(player, id);
            DeepwaterSpawners.HoldForTrigger(run, id, m.X, m.Y, entrance);
        }
        else await DeepwaterEntrances.Play(player, id, entrance);
        return id;
    }

    internal static ModCatalog.Mod? PantheonTouchFor(Player player, DeepwaterRun run, int cell, Random? random = null)
    {
        if ((uint)cell < (uint)run.Board.Cells.Count && BrineKingRooms.Contains(run.Board.Cells[cell].Room))
            return MonsterModRolls.Mods.ById("MonsterModBrineKingTouched");
        int pantheon = run.Plan is { } plan && (uint)cell < (uint)run.Board.Cells.Count
            ? plan.Effective(cell).GetValueOrDefault(Stat.ChartRareMonstersPantheonMods)
            : MapModsOf(player)?.Get(Stat.ChartRareMonstersPantheonMods) ?? 0;
        if (pantheon <= 0) return null;
        var pool = PantheonTouchPool();
        return pool.Length == 0 ? null : pool[(random ?? AreaRng(player)).Next(pool.Length)];
    }

    // G: the swarm's ring around the player.
    const int SwarmNear = 40, SwarmFar = 70;

    // G: how long a swarm monster's corpse lies before it is taken away (no dissolve), and how often the sweep looks.
    const double SwarmCorpseSeconds = 6, SwarmSweepSeconds = 2;
    // The dissolve: DeepwaterBaseWaveOnly.ot's shared timer despawn, started when the sweep finds the corpse (G: 4 s, so
    // the corpse goes about when it did before), plays corpse_removal/epk/water_skin(_large).epk at zero; the corpse is
    // removed once that has played (G: corpse_removal/wave.ao's combined_01 timeline is 1.87 s; the .epk is not extracted).
    const float DissolveDelaySeconds = 4;
    const double DissolveSeconds = 2;
    // G: a swarm pack's sweep ends after this long even if some of it is still alive (the run is long over by then).
    const double SwarmSweepLimit = 900;

    /// <summary>One swarm pack of the collapse (G: the wiki's "enemies swarm" with no numbers): a pack of the biome of the
    /// player's cell, 40-70 cells from the player on walkable ground, spawned as the lit packs are but marked
    /// <c>wave_monster</c> in the creation (DeepwaterBaseWaveOnly.ot: the client's water-skin entrance) instead of an
    /// Emerge, and its corpses taken away after 6 s (G). Returns the monsters spawned.</summary>
    public static async Task<int> Swarm(IModuleContext module, Player player, DeepwaterRun run)
    {
        var at = player.Walk.Position(AreaTime(player));
        if ((run.Board.CellAt(at) ?? run.Board.Cells[0]).BiomeArea is not { } biome) return 0;
        var pool = Pool(biome, run.Level);
        if (pool.Count == 0) return 0;
        var layout = player.Layout;
        var random = AreaRng(player);
        for (int t = 0; t < Tries; t++)
        {
            double angle = random.NextDouble() * Math.Tau, distance = random.Next(SwarmNear, SwarmFar + 1);
            int x = at.X + (int)Math.Round(Math.Cos(angle) * distance), y = at.Y + (int)Math.Round(Math.Sin(angle) * distance);
            if (!layout.WalkableFor(x, y, Clearance) || run.Board.OnDeck((x, y))) continue;
            var kind = Pick(pool, random);
            var members = AreaPopulation.AtPacks([(kind, x, y, Rarity(random))], (px, py) => layout.WalkableFor(px, py, 1), Spawnable, random.Next());
            if (members.Count == 0) continue;
            var ids = new uint[members.Count];
            int spawned = 0;
            foreach (var member in members)
                if (await SpawnOne(player, run, member, wave: true) is uint id and not 0) ids[spawned++] = id;
            if (spawned > 0) global::Game.SendAfter(player, SwarmSweepSeconds, () => SweepCorpses(player, run, ids, spawned));
            module.Log($"{CharacterName(player)}: Allflame swarm {kind.Id} ({spawned} monsters) at ({x}, {y}), {distance:0} cells from ({at.X}, {at.Y})");
            return spawned;
        }
        return 0;
    }

    /// <summary>Takes a swarm pack's corpses away. When the sweep (every 2 s, over the pack's few ids) first finds one
    /// dead, its <c>despawn</c> timer starts (DeepwaterBaseWaveOnly.ot <c>on_timer_despawn</c>: the water-skin dissolve) and
    /// the corpse is removed once the dissolve has played; a type without the timer is removed silently after
    /// <see cref="SwarmCorpseSeconds"/>.</summary>
    static async Task SweepCorpses(Player player, DeepwaterRun run, uint[] ids, int count)
    {
        var removeAt = new double[count];
        int left = count;
        double until = AreaTime(player) + SwarmSweepLimit;
        while (left > 0 && !player.Closed && !player.LeavingArea && AreaTime(player) < until)
        {
            double now = AreaTime(player);
            for (int i = 0; i < count; i++)
            {
                uint id = ids[i];
                if (id == 0) continue;
                if (!player.Area.Monsters.TryGetValue(id, out var m)) { ids[i] = 0; left--; continue; }
                if (!m.Dead) continue;
                if (removeAt[i] == 0)
                {
                    removeAt[i] = now + (await StartDissolve(player, id, m) ? DissolveDelaySeconds + DissolveSeconds : SwarmCorpseSeconds);
                    continue;
                }
                if (now < removeAt[i]) continue;
                ids[i] = 0;
                left--;
                await RemoveCorpse(player, id, m);
            }
            if (left > 0) await AreaDelay(player, SwarmSweepSeconds);
        }
    }

    /// <summary>Starts a swarm corpse's <c>despawn</c> timer with a 0x2bc of the states it has (wave_monster and size
    /// as they are), sent as the module's other monster-state updates are; the stored states keep the timer idle, so a
    /// client created later is not given a stale countdown. False (nothing sent) when its type has no such timer.</summary>
    static async Task<bool> StartDissolve(Player player, uint id, SpawnedMonster m)
    {
        if (m.CorpseConsumed || m.Variety is not { } variety || m.States is not { } states || variety.StateMachineComponentIndex < 0)
            return false;
        var timed = DeepwaterClientCalls.WithTimer(states, variety.BaseType, "despawn", DissolveDelaySeconds);
        if (timed.Timers is null) return false;
        await global::Game.SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)variety.StateMachineComponentIndex, timed),
            $"0x02bc Allflame swarm corpse 0x{id:x} despawn timer {DissolveDelaySeconds} s");
        return true;
    }

    // A dead swarm monster's corpse leaves the area (as a corpse destroyed on a hit kill does: Unhinged's), for every client
    // and for a later entry.
    static async Task RemoveCorpse(Player player, uint id, SpawnedMonster m)
    {
        bool removed = false;
        using (ProjectileMutation(player))
        {
            if (m.Dead && !m.CorpseConsumed && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m))
            {
                m.CorpseConsumed = true;
                player.Area.Monsters.Remove(id);
                foreach (var peer in player.Frames.Players()) peer.ReleaseCorpseBody(id, m);
                removed = true;
            }
        }
        if (!removed) return;
        player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
        await global::Game.SendWorldRemoval(player, id, $"0x02bd Allflame swarm corpse 0x{id:x} taken away");
    }
}
