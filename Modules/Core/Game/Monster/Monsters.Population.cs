using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>What a new instance's packs are and where they stand, decided before any is created
    /// (<see cref="PopulateArea"/> creates them). Made for one arrival layout and the character's quest flags of then.</summary>
    sealed record PopulationPlan(AreaLayout Layout, HashSet<string> QuestFlags, PackCatalog.AreaPacks Area,
        List<AreaPopulation.Spawn> Spawns, List<string> Notes, Dictionary<int, (int X, int Y)> LaterForms, double Milliseconds);

    /// <summary>The packs of the instance this player plays: the area's own packs (<see cref="PackCatalog.For"/>) with
    /// this instance's draw from the shared map pool joined to their scattered ones
    /// (<see cref="AreaPopulation.ForInstance"/>). Everything that picks a monster out of "the area's packs" asks here
    /// rather than reading <c>Packs.For(...).Scattered</c>, so the scattered monsters, a strongbox's guards and summons,
    /// an Essence's monster and the like draw from the one set: on a map whose signature list is one single-entry pack
    /// (Forbidden Woods: Vendigo) they were otherwise all that one variety. The first player to request a draw
    /// supplies the league's input for the whole instance. Null for an area the pack catalog does not know.</summary>
    public static PackCatalog.AreaPacks? InstancePacks(Player player)
    {
        var layout = player.Layout;
        int extra = ExtraPackKinds(player);
        if (player.Instance is null) return InstancePacks(layout.Id, layout.Hash, player.Seed, extra);
        var slot = InstancePackCache.GetOrCreateValue(player.Instance);
        Lazy<PackCatalog.AreaPacks?> draw;
        lock (slot)
        {
            var key = (layout.Id, layout.Hash, player.Seed, extra, GameEvents.InstancePacks.Revision);
            if (slot.Draw is null || slot.Key != key)
            {
                slot.Key = key;
                slot.Draw = new(() =>
                {
                    if (!HasPackHook(player)) return InstancePacks(layout.Id, layout.Hash, player.Seed, extra);
                    if (Packs.For(layout.Id) is not { } raw) return null;
                    var area = GameEvents.RunInstancePacks(player, PopulationSource(player, raw));
                    return AreaPopulation.ForInstance(area, AreaPopulation.PopulationSeed(layout.Hash, player.Seed),
                        PoolSpawnable, null, extra);
                });
            }
            draw = slot.Draw;
        }
        // Co-op arrivals share one evaluation. A handler that recursively asks for this draw fails inside its guard.
        return draw.Value;
    }

    // Do not let a handler for empty combat areas populate a town or an owned hideout.
    static bool HasPackHook(Player player) => GameEvents.InstancePacks.Any && !InTown(player)
        && HideoutCatalog.ByArea(player.Layout.Hash) is null && GameEvents.InstancePacks.For(player).Any();

    // Both arrival paths use the same draw as guards and summons when a hook applies. Without one the planner
    // still draws on its worker thread and records the pool in its notes.
    static PackCatalog.AreaPacks? PopulationPacks(Player player)
    {
        bool hooked = HasPackHook(player);
        var area = hooked ? InstancePacks(player) : Packs.For(player.Layout.Id);
        if (area is null || (area.Scattered.Count == 0 && area.Pool.Count == 0 && area.Bosses.Count == 0)) return null;
        return hooked ? area : PopulationSource(player, area);
    }

    static PackCatalog.AreaPacks PopulationSource(Player player, PackCatalog.AreaPacks area)
    {
        // The Crux of Nothingness has the boss arena only. Its scattered packs belong to the separate maze.
        if (area.AreaId == "AzmeriLeagueBoss") return area with { Scattered = [], Pool = [] };
        // A Vaal side area uses its parent's monsters. The hook can replace those too.
        if (AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)
            && MapRunOf(player)?.ReturnTo is { } vaalOrigin
            && AreaTransitionCatalog.IdOf(vaalOrigin.Area) is { Length: > 0 } vaalOriginId
            && Packs.For(vaalOriginId) is { } originPacks
            && (originPacks.Scattered.Count > 0 || originPacks.Pool.Count > 0))
            return area with { Scattered = originPacks.Scattered, Pool = originPacks.Pool };
        return area;
    }

    // Kept with its earlier signature for compiled mods.
    public static PackCatalog.AreaPacks? InstancePacks(string areaId, ushort areaHash, uint areaSeed) =>
        InstancePacks(areaId, areaHash, areaSeed, 0);

    /// <summary>The packs of an instance by its area, hash and seed (<see cref="InstancePacks(Player)"/>, uncached).</summary>
    public static PackCatalog.AreaPacks? InstancePacks(string areaId, ushort areaHash, uint areaSeed, int extraPackKinds) =>
        Packs.For(areaId) is not { } area ? null
            : AreaPopulation.ForInstance(area, AreaPopulation.PopulationSeed(areaHash, areaSeed), PoolSpawnable, null,
                extraPackKinds);

    /// <summary>How many more pack kinds than usual this map's area draws: <c>map_additional_number_of_packs_to_choose</c>
    /// (Multifarious, "Area has increased monster variety", +3). Part of the instance pack cache key.</summary>
    static int ExtraPackKinds(Player player) =>
        Math.Max(0, MapModsOf(player)?.Get(Stat.MapAdditionalNumberOfPacksToChoose) ?? 0);

    sealed class InstancePackEntry
    {
        public (string AreaId, ushort Hash, uint Seed, int Extra, long Revision) Key;
        public Lazy<PackCatalog.AreaPacks?>? Draw;
    }

    static readonly ConditionalWeakTable<InstanceState, InstancePackEntry> InstancePackCache = new();

    internal static void ClearInstancePackCache()
    {
        InstancePackCache.Clear();
        PopulationsAhead.Clear();
    }

    /// <summary>Whether a pool pack has one variety this server can write. The draw asks no more than that, so every
    /// caller of <see cref="InstancePacks(Player)"/> draws the same packs; a pack's members are filtered again where
    /// they are placed.</summary>
    static bool PoolSpawnable(int row) => Monsters.Find(row.ToString()) is { Supported: true };

    // Plans begun when the area's 0x1d went out (PlanPopulationAhead), one per connection until its 0x7d takes it. A
    // reloaded module starts with none, and its 0x7d plans there.
    static long PopulationRevision => GameEvents.InstancePacks.Revision + GameHooks.AreaPackScale.Revision + GameHooks.AreaPackDensity.Revision;

    sealed record PendingPopulation(long Revision, Task<PopulationPlan?> Plan);
    static readonly ConditionalWeakTable<Player, PendingPopulation> PopulationsAhead = new();

    /// <summary>Plans the area's packs while the client generates the area (from S→C 0x1d to C→S 0x7d, about as long as
    /// the plan takes), so its 0x7d only creates them. Nothing when the area would get no plan there either.</summary>
    public static void PlanPopulationAhead(Player player)
    {
        if (Environment.GetEnvironmentVariable("Game_MONSTERS") == "0" || player.Instance.Monsters is not null
            || CaptureTour.Active(CharacterName(player)) || Monsters.Error is not null
            || MapModsOf(player)?.Get(Stat.MapNukeEverything) > 0) return;
        var layout = ArrivalLayout(player).Layout;
        long revision = PopulationRevision;
        if (layout.Walkable is null || layout.Id == Sirus.Area || PopulationPacks(player) is not { } area) return;
        PopulationsAhead.AddOrUpdate(player, new(revision, Task.Run(() =>
        {
            try { return PlanPopulation(player, layout, area); }
            catch (Exception ex)
            {
                Console.WriteLine($"[gateway] area {layout.Id} monsters: the plan ahead failed, planned on arrival instead: {ex}");
                return null;
            }
        })));
    }

    // The plan made ahead, when it was made for what the area is now: the arrival that 0x7d settled on and the quest
    // flags (a quest the entry advanced can bring or hold a boss).
    static async Task<PopulationPlan?> PlannedPopulation(Player player, AreaLayout layout)
    {
        if (!PopulationsAhead.TryGetValue(player, out var ahead)) return null;
        PopulationsAhead.Remove(player);
        if (await ahead.Plan is not { } plan || ahead.Revision != PopulationRevision) return null;
        if (plan.Layout == layout && plan.QuestFlags.SetEquals(player.Character.QuestFlagsSnapshot())) return plan;
        Console.WriteLine($"[gateway] {player.Connection.Remote} area {layout.Id} monsters: planned again on arrival ({(plan.Layout == layout ? "quest flags" : "arrival")} changed)");
        return null;
    }

    // Pure: reads the layout, the catalogs and the connection's quest flags, map and seed, and changes nothing, so it may
    // run on another thread while the client generates the area.
    static PopulationPlan PlanPopulation(Player player, AreaLayout layout, PackCatalog.AreaPacks area)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var questFlags = player.Character.QuestFlagsSnapshot();
        var walkable = layout.Walkable!;
        // Emerge monsters (Gravel Eater, Tide Strider …) are placed waiting and rise near the player (MonsterEmerge.cs).
        bool taxEncounter = layout.Id == DeathAndTaxes.Area && DeathAndTaxes.Markers(layout.Level?.RoomObjects) is not null;
        bool maoKunEncounter = layout.Id == MaoKun.Area && MaoKun.FindRoom(layout.Level?.RoomObjects) is not null;
        bool twilightTemple = layout.Id == TwilightTemple.Area && TwilightTemple.Plan(layout.Level?.RoomObjects).Length > 0;
        var quests = QuestsOf(player);
        bool useWetlandsFallback = false;
        // A boss a quest brings (an NPC that turns into it, a second form, an object's use: Quests.QuestSpawned) is not
        // placed with the area.
        var vinktar = layout.Id == VinktarSquare.Area ? VinktarSquare.Plan(layout.Level) : null;
        bool olmec = layout.Id == OlmecsSanctum.Area && OlmecsSanctum.BossPoint(layout.Level?.RoomObjects) is not null;
        bool cowardsTrial = layout.Id == UniqueMapFloors.CowardsTrial
            && UniqueMapFloors.BossPoint(layout.Level?.RoomObjects) is not null;
        bool Spawnable(int row) => Monsters.Find(row.ToString()) is { Supported: true } v && Emerges.CanPlace(v)
            && !(vinktar is not null && (v.Row == VinktarSquare.AvatarRow || VinktarSquare.IsGuardian(v.Row)))
            && !(layout.Id == BossForms.MaelstromArea && v.Id == BossForms.MaelstromSecond)
            // The Apex Assembly rises once its three arms are augmented (Machinarium.cs).
            && !Machinarium.HoldsBoss(layout.Id, v.Id)
            && !(olmec && v.Id == OlmecsSanctum.CentralBoss)
            && !(cowardsTrial && v.Id == UniqueMapFloors.TrialBoss)
            && !(taxEncounter && DeathAndTaxes.IsAvatar(v.Id))
            && !(maoKunEncounter && v.Id == MaoKun.Boss)
            && !(twilightTemple && TwilightTemple.IsBoss(v.Row))
            && (!quests.QuestSpawned(layout.Id, v.Id) || useWetlandsFallback && v.Id == RyslathaEncounter.Boss);
        // A boss's later form (Abberath2, Shakari2, Malachai's second form, The Depraved Trinity) comes with its fight.
        area = AreaPopulation.LaterForms(area, row => Monsters.Find(row.ToString()) is { } v ? (v.Id, v.Name) : null);
        // Device-recipe phases hold the last WorldAreas boss (Maven's Nucleus, Sirus, Atziri) until the first wave is dead.
        area = MapBossFights.Current.HoldFinal(area, row => Monsters.Find(row.ToString())?.Id);
        // The Ashen Fields' boss depends on the character's Act 2 bandit choice (MapBossOverride).
        area = MapBossOverride.Apply(area, Quests.Names(PlayerQuestFlags(player)), row => Monsters.Find(row.ToString())?.Id);
        var notes = new List<string>();
        // A hooked instance has already drawn its pool. ForInstance leaves that draw alone.
        area = AreaPopulation.ForInstance(area, AreaPopulation.PopulationSeed(layout.Hash, player.Seed), PoolSpawnable, notes,
            ExtraPackKinds(player));
        var placedRooms = new List<AreaPopulation.PlacedRoom>();
        var (points, objects, capturedRooms) = AreaPopulation.FitRooms(layout.Id, player.Seed, notes, "data", placedRooms: placedRooms);
        // A boss whose room or tile has a spawner object for it (The Quay's Tolman, The Marketplace's Marceus) stands at the spawner.
        points.AddRange(AreaPopulation.SpawnerPoints(area, objects, row => Monsters.Find(row.ToString())?.Id));
        if (layout.Level?.TileBossSpawners is { Count: > 0 } tileSpawners)
            points.AddRange(AreaPopulation.SpawnerPoints(area, tileSpawners, row => Monsters.Find(row.ToString())?.Id));
        // Feature sub-areas (the Sacred Grove, an Incursion past room, a Breach Hive) are filled by their own module.
        points.RemoveAll(p => layout.InFeatureArea(p.X, p.Y));
        // Whakawairua Tuahu has a ring of spawners in the arena, not a named mapboss point.
        if (layout.Id == "MapWorldsStrandUnique" && layout.Level is { } strand)
            foreach (var obj in strand.RoomObjects)
                if (obj.Type == "Metadata/Terrain/EndGame/MapShipGraveyardCagan/Objects/BossSpawner")
                    points.Add(new("mapboss", obj.X, obj.Y, obj.Rotation));
        // A shrine the level generator placed is guarded (ShrineGuards): its own pack rows when the Shrines row names
        // them, else one of the area's packs at that pack's own count. A shrine too close to an entrance or waypoint is not
        // guarded (the 1.0.0d note). The guards are planned with the area's monsters, so an instance keeps them and a
        // re-entry or an activation never spawns them again.
        var safePoints = layout.AreaTransitions.Select(t => (t.Transition.GridX, t.Transition.GridY)).ToList();
        if (layout.Waypoint is { } wp) safePoints.Add((wp.GridX, wp.GridY));
        var earlyMapMods = MapModsOf(player);
        bool isMapArea = MapDevices.IsMapArea(layout.Hash);
        bool allowRandomLeagues = AllowsRandomLeagueEncounters(player);
        bool magicShrineGuards = earlyMapMods?.Get(Stat.MapShrinesHaveGuaranteedMagicPack) > 0;
        int extraShrinePackChance = earlyMapMods?.Get(Stat.MapShrinesAdditionalPackChancePct) ?? 0;
        var shrineGuards = allowRandomLeagues && ServerLevels.For(layout.Id, player.Seed) is { } shrineLevel
            ? MapShrines.Plan(shrineLevel.RoomObjects, walkable, player.Seed, earlyMapMods)
                .Where(p => !layout.InFeatureArea(p.X, p.Y) && !ShrineGuards.TooNearEntrance((p.X, p.Y), (layout.SpawnX, layout.SpawnY),
                    safePoints, AreaPopulation.TransitionClearance))
                .SelectMany(p =>
                {
                    var (rule, packs) = ShrineGuards.Resolve(p.Shrine, isMapArea, Packs.Find, magic: magicShrineGuards);
                    var entry = (Shrine: p.Shrine.Id, Rule: rule, Packs: packs, X: p.X, Y: p.Y);
                    if (isMapArea && extraShrinePackChance > 0
                        && GameServer.Core.World.RandomRolls.Chance(extraShrinePackChance, 100,
                            new Random(HashCode.Combine(player.Seed, p.X, p.Y, 0x53485249))))
                        return new[] { entry, entry };
                    return [entry];
                }).ToList()
            : [];
        // A Trial of Ascendancy's rooms (live 2026-10-31, the original): no monsters among the traps, so the area's
        // scattered packs keep away from them (LabyrinthTrials.TrapClearance); what the room file places stands there:
        // its normal / magic / rare pack points (the Lower Prison trial's plaque platform), its monsters (the Imperial
        // Gardens trial's four Devourers) and its spawners' monsters (LabyrinthTrials.Spawners), rare.
        var trialRooms = placedRooms.Where(r => r.Objects.Any(o => LabyrinthTrials.IsPlaque(o.Type) || o.Type == LabyrinthTrials.IntroDoor)).ToList();
        // Any other room of a generated layout places its pack points the same way: the rooms the layout gives a magic
        // or rare pack of their own (The Chamber of Innocence: twelve magic packs).
        var layoutPacks = (layout.Level?.PackRooms ?? [])
            .Where(r => !trialRooms.Any(t => t.Path.Equals(r.Path, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(r => r.Points).Where(p => !layout.InFeatureArea(p.X, p.Y));
        // Rooms placed by the generated level that room_point_areas did not index (e.g. Imperial Gardens open_*_boss.arm
        // for Thistlesage's mapboss + %area%-bosspack, and campaign rooms with pre-placed Metadata/Monsters/* guards).
        var capturedSet = new HashSet<string>(capturedRooms, StringComparer.OrdinalIgnoreCase);
        var trialSet = new HashSet<string>(trialRooms.Select(t => t.Path), StringComparer.OrdinalIgnoreCase);
        var layoutDirectMonsters = new List<(string Room, AreaPopulation.RoomPoint Point)>();
        if (layout.Level?.Records is { Count: > 0 } records)
        {
            var directPacks = area.Direct();
            // The Precinct's seven exiles share a single named pack marker in the generated boss room.
            bool precinct = layout.Id == "MapWorldsPrecinct";
            bool NamedPack(string name) => directPacks.ContainsKey(name) || precinct && name == "mapbossexilepack";
            var (extraPoints, directMonsters) = AreaPopulation.LayoutRoomPoints(records,
                precinct ? NamedPack : directPacks.ContainsKey);
            foreach (var ep in extraPoints)
            {
                // The captured room index has no directly named pack points, so a captured room still gives those.
                bool captured = ep.Room is { } cr && capturedSet.Contains(cr) && !NamedPack(ep.Name);
                if (layout.InFeatureArea(ep.X, ep.Y) || captured || ep.Room is { } r && trialSet.Contains(r)) continue;
                if (!points.Any(existing => existing.Name == ep.Name && Math.Abs(existing.X - ep.X) <= 3 && Math.Abs(existing.Y - ep.Y) <= 3))
                    points.Add(precinct && ep.Name == "mapbossexilepack" ? ep with { Name = "mapboss" } : ep);
            }
            layoutDirectMonsters = directMonsters;
        }
        var trapClear = new HashSet<(int X, int Y)>();
        // The Labyrinth's own rooms keep their packs off their traps too: the generated rooms' and tiles' trap lines.
        var labyrinthTraps = LabyrinthTrials.InLabyrinth(layout.Id) && ServerLevels.For(layout.Id, player.Seed) is { } labyrinthLevel
            ? labyrinthLevel.RoomObjects.Concat(labyrinthLevel.TileLabyrinthObjects).Select(o => (o.Type, o.X, o.Y))
            : [];
        foreach (var trap in trialRooms.SelectMany(r => r.Objects).Select(o => (o.Type, o.X, o.Y)).Concat(labyrinthTraps)
                     .Where(o => o.Type.StartsWith("Metadata/Terrain/Labyrinth/Traps/", StringComparison.Ordinal)))
            for (int dy = -LabyrinthTrials.TrapClearance; dy <= LabyrinthTrials.TrapClearance; dy++)
                for (int dx = -LabyrinthTrials.TrapClearance; dx <= LabyrinthTrials.TrapClearance; dx++)
                    trapClear.Add((trap.X + dx, trap.Y + dy));
        // Where the later forms the area leaves out would stand, for a quest that forms one (Quests.FormsRule).
        var laterForms = AreaPopulation.LaterFormPoints(area, points, walkable);
        foreach (var form in quests.FormPlacements(layout.Id))
            if (points.FirstOrDefault(p => p.Name.Equals(form.BossPoint, StringComparison.OrdinalIgnoreCase)) is { } point
                && AreaPopulation.BossCell(point, walkable) is { } cell
                && Monsters.Find(form.Next) is { } formVariety)
                laterForms[formVariety.Row] = cell;
        var nests = new List<AreaPopulation.Spawn>();
        if (layout.Id == RyslathaEncounter.Area && quests.FormsAfter(layout.Id, RyslathaEncounter.Nest).Count > 0)
        {
            if (RyslathaEncounter.Place(points, walkable, nests) is { } arena)
                laterForms[Monsters.Find(RyslathaEncounter.Boss)!.Row] = arena;
            else
                useWetlandsFallback = true;
        }
        var mapMods = MapModsOf(player);
        var scale = mapMods?.Packs ?? new AreaPopulation.PackScale(Size: 1);
        // Alluring side areas promote normal packs without demoting rare packs or the boss.
        if (AreaTransitionCatalog.IsVaalSideArea(layout.Hash)
            && mapMods?.Get(Stat.MapAllMonsterPacksMagicAndAllowRareChancePct) is int chance and > 0
            && (chance >= 100 || new Random(unchecked((int)player.Seed)).Next(100) < chance))
            scale = scale with { UpgradeToMagic = int.MaxValue };
        int synthesisSize = mapMods?.Get(Stat.MapSynthesisedMonsterPackSizePlusPct) ?? 0;
        if (synthesisSize != 0)
            scale = scale with
            {
                AdditionalSize = pack => pack.Entries.Count > 0
                    && pack.Entries.All(member => MonsterModRolls.HasVarietyTag(member.Variety, "synthesised_monster"))
                    ? synthesisSize / 100d : 0,
            };
        // A mod's change to the pack size and the number of magic and rare packs, in a map or outside one.
        scale = GameHooks.ResolveAreaPackScale(player, scale);
        var localTransitions = layout.AreaTransitions
            .Where(t => t.Transition.TeleportTo is { } target
                && t.Transition.Feature is null
                && !layout.InFeatureArea(target.X, target.Y))
            .Select(t => (From: layout.Near((t.Transition.GridX, t.Transition.GridY)),
                To: layout.Near(t.Transition.TeleportTo!.Value)))
            .Where(t => !layout.InFeatureArea(t.To.X, t.To.Y))
            .ToList();
        // Dedicated boss subgraphs reached only across a local teleport transition (e.g. Act 1 Warden's Quarters in
        // 1_1_7_2, Merveil's Lair, Vaal Apex, Dominus rooftop): they hold a boss spawn point and zero generic pack
        // points of their own, so scattered packs from the parent floor must not flood into them.
        // Multi-room / gauntlet wings that host ordinary ground-matched packs (e.g. Act 9 The Rotting Core's
        // Doedre/Maligaro/Shavronne wings in 2_9_10_2) remain scatterable so their ground-filtered packs spawn.
        var packRoomPoints = (layout.Level?.PackRooms ?? [])
            .SelectMany(r => r.Points)
            .ToList();
        var requiredPackGrounds = area.Scattered
            .SelectMany(p => p.Pack.RequiredGrounds)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tileGrounds = layout.Level?.Grounds;
        var bossOnlySubgraphs = new List<(int X0, int Y0, int X1, int Y1)>();
        if (localTransitions.Count > 0 && layout.Level?.Records is { Count: > 1 } areaRecords)
        {
            foreach (var rec in areaRecords)
            {
                if (rec.FeatureWorldArea >= 0 || rec.SubAreaWorldArea >= 0 || rec.Rooms.Count == 0) continue;
                int x0 = rec.X * 23, y0 = rec.Y * 23, x1 = (rec.X + rec.W) * 23, y1 = (rec.Y + rec.H) * 23;
                if (layout.SpawnX >= x0 && layout.SpawnY >= y0 && layout.SpawnX < x1 && layout.SpawnY < y1) continue;
                bool hasLocalArrival = localTransitions.Any(t => t.To.X >= x0 && t.To.Y >= y0 && t.To.X < x1 && t.To.Y < y1);
                if (!hasLocalArrival) continue;
                bool hasBossPoint = points.Any(p => p.X >= x0 && p.Y >= y0 && p.X < x1 && p.Y < y1
                    && AreaPopulation.BossPoint(p.Name) is not null);
                if (!hasBossPoint) continue;
                bool hasGenericPackPoint = packRoomPoints.Any(p => p.X >= x0 && p.Y >= y0 && p.X < x1 && p.Y < y1);
                if (hasGenericPackPoint) continue;
                bool isMultiRoomGauntlet = rec.Rooms.Count > 1 || Math.Max(rec.W, rec.H) >= 5;
                if (isMultiRoomGauntlet && requiredPackGrounds.Count > 0 && tileGrounds is not null
                    && SubgraphHasWalkableGround(
                        tileGrounds, walkable, x0, y0, x1, y1, layout.GridW, layout.GridH, requiredPackGrounds))
                    continue;
                bossOnlySubgraphs.Add((x0, y0, x1, y1));
            }
        }
        bool InBossOnlySubgraph(int x, int y)
        {
            for (int i = 0; i < bossOnlySubgraphs.Count; i++)
            {
                var b = bossOnlySubgraphs[i];
                if (x >= b.X0 && y >= b.Y0 && x < b.X1 && y < b.Y1) return true;
            }
            return false;
        }
        Func<int, int, bool>? scatterable = trapClear.Count == 0 && (layout.Level?.FeatureAreas.Count ?? 0) == 0 && bossOnlySubgraphs.Count == 0 ? null
            : (x, y) => !trapClear.Contains((x, y)) && !layout.InFeatureArea(x, y) && !InBossOnlySubgraph(x, y);
        // Sub-area records embedded inside a parent zone (e.g. HideoutForest_Claim inside 1_2_13): reserve any
        // mapboss* points inside their bounds for the sub-area's own WorldAreas.Bosses (Nadia & Aidan) rather than
        // letting the parent zone's boss planner claim them.
        var subAreaRecords = (layout.Level?.Records ?? [])
            .Where(r => r.FeatureWorldArea < 0 && r.SubAreaWorldArea >= 0)
            .ToList();
        var subAreaBossPoints = new List<AreaPopulation.RoomPoint>();
        if (subAreaRecords.Count > 0)
        {
            bool InSubArea(int x, int y) => subAreaRecords.Any(rec =>
                x >= rec.X * 23 && y >= rec.Y * 23 && x < (rec.X + rec.W) * 23 && y < (rec.Y + rec.H) * 23);
            for (int i = points.Count - 1; i >= 0; i--)
            {
                var pt = points[i];
                if (InSubArea(pt.X, pt.Y) && pt.Name.StartsWith("mapboss", StringComparison.OrdinalIgnoreCase))
                {
                    subAreaBossPoints.Add(pt);
                    points.RemoveAt(i);
                }
            }
        }
        bool isSingleRoomRecipeArena = MapDevices.IsRecipeArea(layout.Hash)
            && !MultiRoomRecipeAreas.Contains(layout.Id)
            && localTransitions.Count == 0;
        var spawns = AreaPopulation.Plan(GameHooks.ResolveAreaPackDensity(player, area), layout.GridW, layout.GridH, walkable, (layout.SpawnX, layout.SpawnY),
            safePoints, points,
            AreaPopulation.PopulationSeed(layout.Hash, player.Seed), Spawnable, notes, scale,
            unassignedAtArrival: isSingleRoomRecipeArena, roomPacks: [.. trialRooms.SelectMany(r => r.Points), .. layoutPacks], shrineGuards: shrineGuards,
            // A shrine's guards must be seen standing: not an emerge variety, which lies buried until the player is near.
            guardSpawnable: row => Spawnable(row) && Monsters.Find(row.ToString()) is { } guardVariety && Emerges.Kind(guardVariety) == EmergeKind.None,
            scatterable: scatterable,
            localTransitions: localTransitions,
            additionalPacks: [.. MapScarabPacks.Requests(mapMods, area), .. MapInfluence.Requests(mapMods), .. MapStatMonsters.Requests(mapMods)],
            // "Area contains no monsters" (Monstrous Treasure; Vaults of Atziri's display_map_no_monsters).
            ordinaryPacks: mapMods?.Get(Stat.MapMonstrousTreasureNoMonsters) is not > 0 && mapMods?.Get(Stat.DisplayMapNoMonsters) is not > 0,
            grounds: layout.Level?.Grounds);
        // Scatterable only tests pack centres. Filter individual placements before the room adds its
        // normal guards, preserving the population rolls and positions everywhere outside the camp.
        if (layout.Id == EarlyActBossPolish.BrokenBridge)
            EarlyActBossPolish.ReserveKraitynCamp(layout, spawns);
        if (subAreaRecords.Count > 0 && ClientTables.Has("WorldAreas"))
        {
            var worldAreas = ClientTables.Table("WorldAreas");
            int subBossPackId = spawns.Count == 0 ? 1 : spawns.Max(s => s.PackId) + 1;
            var usedSubBossCells = new HashSet<(int X, int Y)>(spawns.Select(s => (s.X, s.Y)));
            foreach (var rec in subAreaRecords)
            {
                if ((uint)rec.SubAreaWorldArea >= (uint)worldAreas.Count) continue;
                string subId = worldAreas[rec.SubAreaWorldArea].Text("Id") ?? "";
                if (string.IsNullOrEmpty(subId) || Packs.For(subId) is not { Bosses.Count: > 0 } subPacks) continue;
                int x0 = rec.X * 23, y0 = rec.Y * 23, x1 = (rec.X + rec.W) * 23, y1 = (rec.Y + rec.H) * 23;
                var recPoints = subAreaBossPoints
                    .Where(p => p.X >= x0 && p.Y >= y0 && p.X < x1 && p.Y < y1)
                    .ToList();
                var fallbackCentre = ((x0 + x1) / 2, (y0 + y1) / 2);
                for (int bi = 0; bi < subPacks.Bosses.Count; bi++)
                {
                    int bossRow = subPacks.Bosses[bi];
                    if (!Spawnable(bossRow)) continue;
                    string specific = $"mapboss{bi + 1}";
                    var pt = recPoints.FirstOrDefault(p => p.Name.Equals(specific, StringComparison.OrdinalIgnoreCase))
                        ?? recPoints.FirstOrDefault(p => p.Name.Equals("mapboss", StringComparison.OrdinalIgnoreCase))
                        ?? recPoints.FirstOrDefault();
                    (int X, int Y) anchor = pt is not null
                        ? (AreaPopulation.BossCell(pt, walkable) ?? layout.Near((pt.X, pt.Y)))
                        : layout.Near(fallbackCentre);
                    var cell = anchor;
                    if (!walkable(cell.X, cell.Y) || usedSubBossCells.Contains(cell))
                    {
                        for (int r = 1; r <= 12; r++)
                        {
                            bool found = false;
                            for (int dy = -r; dy <= r && !found; dy++)
                                for (int dx = -r; dx <= r && !found; dx++)
                                {
                                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                                    int cx = anchor.X + dx, cy = anchor.Y + dy;
                                    if (cx >= x0 && cy >= y0 && cx < x1 && cy < y1
                                        && cx >= 0 && cy >= 0 && cx < layout.GridW && cy < layout.GridH
                                        && walkable(cx, cy) && !usedSubBossCells.Contains((cx, cy)))
                                    {
                                        cell = (cx, cy);
                                        found = true;
                                    }
                                }
                            if (found) break;
                        }
                    }
                    if (!walkable(cell.X, cell.Y)) continue;
                    usedSubBossCells.Add(cell);
                    spawns.Add(new AreaPopulation.Spawn(bossRow, cell.X, cell.Y, MonsterRarity.Unique, subId + "-boss")
                    {
                        PackId = subBossPackId++,
                    });
                }
            }
        }
        // The area's own bosses, taken before the map mod passes below. Uniques that map mods add are not twinned,
        // whether a mod's extra pack brought them (AdditionalSource) or MapStatMonsters.Apply adds them later.
        List<AreaPopulation.Spawn> ownBosses = mapMods?.Get(Stat.MapSpawnTwoBosses) > 0
            ? spawns.Where(s => s.Rarity == MonsterRarity.Unique && s.AdditionalSource is null).ToList() : [];
        if (isMapArea) spawns = MapAllflame.ReplacePacks(spawns, mapMods, player.Seed,
            (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 0) && !layout.InFeatureArea(x, y), notes);
        // "Area is inhabited by …" and "Area contains …" map stats (MapInhabitants, AdditionalMonstersFromMapStats).
        if (isMapArea) spawns = MapStatMonsters.Apply(spawns, mapMods, player.Seed, (layout.SpawnX, layout.SpawnY),
            (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 0) && !layout.InFeatureArea(x, y), notes);
        // The Synthesis mods' pack upgrades and duplicated rares (MapModExtras.cs).
        if (isMapArea) spawns = MapSynthesisPacks(spawns, mapMods, player.Seed,
            (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 0) && !layout.InFeatureArea(x, y));
        // Twinned doubles the area's own bosses, not the shrines' Atlas guards.
        spawns = WithTwinBosses(spawns, mapMods, ownBosses).ToList();
        if (AreaTransitionCatalog.IsVaalSideArea(layout.Hash) && mapMods != null)
            global::VaalSideAreas.Populate(spawns, mapMods, area.Bosses, MapRunOf(player)?.Area.Level ?? 1,
                player.Seed, layout);
        if (isMapArea)
        {
            spawns = MapScarabBosses.ReplacePacks(spawns, mapMods, player.Seed,
                (x, y, clearance) => layout.WalkableFor(x, y, clearance) && !layout.InFeatureArea(x, y), notes);
            MapScarabBosses.AddAwakeningGroup(spawns, mapMods, MapRunOf(player)?.Area.Tier ?? 0,
                player.Seed, layout.WalkableFor, notes);
            MapStatMonsters.AddUnstableTentacleFiends(spawns, mapMods, player.Seed,
                (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
                    && layout.WalkableFor(x, y, 0) && (scatterable is null || scatterable(x, y)));
            MapStatMonsters.AddTotems(spawns, mapMods, player.Seed,
                (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
                    && layout.WalkableFor(x, y, 0) && (scatterable is null || scatterable(x, y)));
            MapStatMonsters.AddTricksters(spawns, mapMods, player.Seed,
                (x, y) => layout.WalkableFor(x, y, 0) && (scatterable is null || scatterable(x, y)));
            MapStatMonsters.AddSynthesisBoss(spawns, area.Bosses, mapMods, player.Seed,
                (x, y, clearance) => layout.WalkableFor(x, y, clearance) && !layout.InFeatureArea(x, y));
        }
        else if (mapMods?.Get(Stat.MapPacksAreMechanicalTotems) > 0)
            MapStatMonsters.AddTotems(spawns, mapMods, player.Seed,
                (x, y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
                    && layout.WalkableFor(x, y, 0) && (scatterable is null || scatterable(x, y)));
        spawns.AddRange(MapInfluence.Accompany(player, layout, spawns));
        if (allowRandomLeagues && mapMods?.Get(Stat.MapShrinesHaveStandaloneMapBoss) > 0 && ServerLevels.For(layout.Id, player.Seed) is { } shrineRooms)
            spawns.AddRange(MapScarabBosses.Guards(player,
                [.. MapShrines.Plan(shrineRooms.RoomObjects, walkable, player.Seed, mapMods)
                    .Where(p => !layout.InFeatureArea(p.X, p.Y)).Select(p => (p.X, p.Y))], spawns, layout));
        spawns.AddRange(nests);
        if (vinktar is not null)
        {
            int packId = spawns.Count == 0 ? 1 : spawns.Max(s => s.PackId) + 1;
            foreach (var guard in vinktar.Guards)
            {
                var at = layout.Near((guard.Point.X, guard.Point.Y));
                spawns.Add(new AreaPopulation.Spawn(guard.Row, at.X, at.Y, MonsterRarity.Unique, "Vinktar guardian")
                    { PackId = packId++ });
            }
        }
        var directPlaced = new HashSet<(int Variety, int X, int Y)>();
        foreach (var chest in QuestsOf(player).Chests(layout.Id).Where(r => r.Guards is not null))
            foreach (var room in placedRooms.Where(r => !trialRooms.Contains(r) && r.Objects.Any(o => o.Type == chest.ChestType)))
                foreach (var point in room.Points.Where(p => chest.Guards!.Contains(p.Name)))
                    if (Monsters.Find(point.Name) is { } guard && guard.Id == point.Name && Spawnable(guard.Row)
                        && directPlaced.Add((guard.Row, point.X, point.Y)))
                        spawns.Add(new AreaPopulation.Spawn(guard.Row, point.X, point.Y, MonsterRarity.Normal, "quest chest guard"));
        bool campaignRoom = area.Act is >= 1 and <= 10 && !InTown(player) && HideoutCatalog.ByArea(layout.Hash) is null
            && !isMapArea && !LabyrinthTrials.InLabyrinth(layout.Id);
        bool specialMapRoom = PreplacedMapMonsters.TryGetValue(layout.Id, out var mapRoomMonsters);
        // Native room placements are kept separate from the area's random pack and WorldAreas boss selection.
        if ((campaignRoom || specialMapRoom) && mapMods?.Get(Stat.MapMonstrousTreasureNoMonsters) is not > 0)
        {
            // Broken Bridge guards wait in the room under entrance grace, including on a return visit.
            bool omitBanditGuards = BanditChoices.In(player) is { } bandit && bandit != BanditChoices.Kraityn
                && BanditChoices.Held(player, bandit);
            var preplacedCandidates = placedRooms.Where(r => !trialRooms.Contains(r))
                .SelectMany(r => r.Points.Where(p => p.Name.StartsWith("Metadata/Monsters/", StringComparison.Ordinal)).Select(p => (Room: r.Path, Point: p)))
                .Concat(layoutDirectMonsters.Where(d => !trialSet.Contains(d.Room) && !capturedSet.Contains(d.Room)));
            // The Augmented Memory arena has captured monster points but no quest objects, so FitRooms
            // returns its points without a PlacedRoom. Keep the same room guard allowlist and cell deduplication.
            if (layout.Id == SyntheteMark.Area)
                preplacedCandidates = preplacedCandidates.Concat(points
                    .Where(p => p.Room is not null && capturedSet.Contains(p.Room) && mapRoomMonsters!.ContainsKey(p.Name))
                    .Select(p => (Room: p.Room!, Point: p)));
            int directPackId = spawns.Count == 0 ? 1 : spawns.Max(s => s.PackId) + 1;
            var roomDirectPackIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (roomPath, p) in preplacedCandidates)
            {
                if (layout.InFeatureArea(p.X, p.Y)) continue;
                MonsterRarity rarity;
                if (mapRoomMonsters is not null)
                {
                    if (!mapRoomMonsters.TryGetValue(p.Name, out rarity)) continue;
                }
                else
                {
                    if (!IsAllowedCampaignPreplacedMonster(p.Name, omitBanditGuards)) continue;
                    rarity = MonsterRarity.Normal;
                }
                if (Monsters.Find(p.Name) is not { } v || !v.Id.Equals(p.Name, StringComparison.OrdinalIgnoreCase) || !Spawnable(v.Row)) continue;
                var cell = walkable(p.X, p.Y) ? (X: p.X, Y: p.Y) : layout.Near((p.X, p.Y));
                if (!walkable(cell.X, cell.Y) || !directPlaced.Add((v.Row, cell.X, cell.Y))) continue;
                if (!roomDirectPackIds.TryGetValue(roomPath, out int pid)) roomDirectPackIds[roomPath] = pid = directPackId++;
                spawns.Add(new AreaPopulation.Spawn(v.Row, cell.X, cell.Y, rarity, "room guard") { PackId = pid });
            }
        }
        foreach (var room in trialRooms)
            foreach (var p in room.Points)
            {
                bool spawner = LabyrinthTrials.Spawners.TryGetValue(p.Name, out var spawned);
                string? id = spawner ? spawned : p.Name.StartsWith("Metadata/Monsters/", StringComparison.Ordinal) ? p.Name : null;
                if (id is null) continue;
                if (Monsters.Find(id) is { } v && v.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && Spawnable(v.Row))
                    spawns.Add(new AreaPopulation.Spawn(v.Row, p.X, p.Y, spawner ? MonsterRarity.Rare : MonsterRarity.Normal, "trial room"));
                else notes.Add($"trial room {room.Path.Split('/')[^1]}: {p.Name} at ({p.X}, {p.Y}) cannot be created");
            }
        // The Lightless Hollow holds its WorldAreas boss until the four eyes are socketed in Zorath's skull.
        if (layout.Id == "AbyssLeagueBoss3" && Monsters.Find("Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss") is { } zorath)
        {
            if (spawns.FirstOrDefault(s => s.Variety == zorath.Row) is { } dormant)
                laterForms[zorath.Row] = (dormant.X, dormant.Y);
            spawns.RemoveAll(s => s.Variety == zorath.Row);
        }
        return new(layout, questFlags, area, spawns, notes, laterForms, watch.Elapsed.TotalMilliseconds);
    }

    static readonly HashSet<string> AllowedCampaignRoomGuards = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Monsters/Axis/AxisCasterGuardGravicius",
        "Metadata/Monsters/Axis/AxisEliteSoldierGuardShieldGravicius",
        "Metadata/Monsters/CrabMonsters/CrabCoconutEmerge",
        "Metadata/Monsters/RootSpiders/RootSpiderHidden",
        "Metadata/Monsters/Totems/TotemMonsterHealthRegen",
        "Metadata/Monsters/Totems/TotemMonsterSpeed",
        "Metadata/Monsters/Totems/TotemSlowPlayer",
        "Metadata/Monsters/CorpseWheel/CorpseWheelAggroCharge",
        "Metadata/Monsters/Bandits/BanditRangedBarragePetrified",
        "Metadata/Monsters/Bandits/BanditRangedTornadoShotPetrified",
        "Metadata/Monsters/Bandits/BanditSwordShieldPetrified",
        "Metadata/Monsters/LeagueHeist/Robot/RobotMannequinRefinery",
        "Metadata/Monsters/EyeSpawner/EyeSpawnerEmergePiety",
        "Metadata/Monsters/Malachai/BeastHeartSubArea",
    };

    // The road runs through the hold radius at the Broken Bridge. Only the room's guards
    // should wait for Kraityn, even when an ordinary pack stands right outside the gate.
    internal static bool IsBanditCampGuard(BanditChoices.Bandit bandit, SpawnedMonster monster,
        (int X, int Y) anchor) =>
        bandit == BanditChoices.Kraityn
            ? monster.Variety is { } variety && AllowedBanditCampGuards.Contains(variety.Id)
            : Dist(monster.SpawnAnchor, anchor) <= BanditChoices.CampHoldRadius;

    static readonly HashSet<string> AllowedBanditCampGuards = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Monsters/Bandits/BanditGuardBow",
        "Metadata/Monsters/Bandits/BanditGuardBowBurningArrow",
        "Metadata/Monsters/Bandits/BanditGuardBowExplosiveArrow",
        "Metadata/Monsters/Bandits/BanditGuardBowPoison",
        "Metadata/Monsters/Bandits/BanditGuardMeleeChaos",
        "Metadata/Monsters/Bandits/BanditGuardMeleePuncture",
        "Metadata/Monsters/Bandits/BanditGuardMeleeWarlordsMark",
    };

    static readonly Dictionary<string, Dictionary<string, MonsterRarity>> PreplacedMapMonsters = new(StringComparer.Ordinal)
    {
        ["MapWorldsBoneCryptUnique"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Metadata/Monsters/Totems/olmec_totem/MapTotemBossLegends1"] = MonsterRarity.Unique,
            ["Metadata/Monsters/Totems/olmec_totem/MapTotemBossLegends2"] = MonsterRarity.Unique,
            ["Metadata/Monsters/Totems/olmec_totem/MapTotemBossLegends3"] = MonsterRarity.Unique,
            ["Metadata/Monsters/Totems/olmec_totem/MapTotemBossLegends4"] = MonsterRarity.Unique,
        },
        ["MapWorldsUndergroundRiverUnique"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Metadata/Monsters/Lion/LionMapWolfColdBoss"] = MonsterRarity.Unique,
            ["Metadata/Monsters/Lion/LionMapWolfLightningBoss"] = MonsterRarity.Unique,
        },
        // Ulaman's Depths: the pit chamber's Rooms_Boss1/feature_0*.arm places the Consort of the Depths (poewiki: unique).
        ["AbyssLeagueBoss"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Metadata/Monsters/AbyssTwoLeague/MonolithicSlugDepths"] = MonsterRarity.Unique,
        },
        ["Synthesis_MapGuardian2"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Metadata/Monsters/LeagueSynthesis/SynthesisDroneBossTurret2"] = MonsterRarity.Normal,
        },
    };

    static bool IsAllowedCampaignPreplacedMonster(string id, bool omitBanditGuards) =>
        AllowedCampaignRoomGuards.Contains(id)
        || (!omitBanditGuards && AllowedBanditCampGuards.Contains(id));

    // Multi-room recipe dungeons without same-area TeleportTo transitions: keep unassigned bosses deep, never at arrival.
    static readonly HashSet<string> MultiRoomRecipeAreas = new(StringComparer.OrdinalIgnoreCase)
    {
        "Incursion_Temple1",
        "MapAtziri1",
        "MapAtziri2",
    };

    static bool SubgraphHasWalkableGround(
        GameServer.Data.Terrain.Generation.TileGrounds grounds,
        Func<int, int, bool> walkable,
        int x0, int y0, int x1, int y1,
        int gridW, int gridH,
        HashSet<string> requiredGrounds)
    {
        if (grounds.TileWidth <= 0 || grounds.TileHeight <= 0
            || grounds.Palette.Length == 0 || gridW <= 0 || gridH <= 0)
            return false;
        int cx0 = Math.Clamp(x0, 0, gridW - 1);
        int cy0 = Math.Clamp(y0, 0, gridH - 1);
        int cx1 = Math.Clamp(x1 - 1, cx0, gridW - 1);
        int cy1 = Math.Clamp(y1 - 1, cy0, gridH - 1);
        int tx0 = Math.Clamp(cx0 / 23, 0, grounds.TileWidth - 1);
        int ty0 = Math.Clamp(cy0 / 23, 0, grounds.TileHeight - 1);
        int tx1 = Math.Clamp(cx1 / 23, tx0, grounds.TileWidth - 1);
        int ty1 = Math.Clamp(cy1 / 23, ty0, grounds.TileHeight - 1);
        int stride = grounds.TileWidth + 1;
        for (int ty = ty0; ty <= ty1; ty++)
            for (int tx = tx0; tx <= tx1; tx++)
            {
                bool matches = false;
                for (int dy = 0; dy <= 1 && !matches; dy++)
                    for (int dx = 0; dx <= 1 && !matches; dx++)
                    {
                        byte idx = grounds.Corners[(ty + dy) * stride + (tx + dx)];
                        if (idx < grounds.Palette.Length && requiredGrounds.Contains(grounds.Palette[idx]))
                            matches = true;
                    }
                if (!matches) continue;
                int sx = Math.Clamp(tx * 23 + 11, cx0, cx1);
                int sy = Math.Clamp(ty * 23 + 11, cy0, cy1);
                if (walkable(sx, sy)) return true;
                int px0 = Math.Clamp(tx * 23 + 4, cx0, cx1), px1 = Math.Clamp(tx * 23 + 19, cx0, cx1);
                int py0 = Math.Clamp(ty * 23 + 4, cy0, cy1), py1 = Math.Clamp(ty * 23 + 19, cy0, cy1);
                if (walkable(px0, py0) || walkable(px1, py0) || walkable(px0, py1) || walkable(px1, py1))
                    return true;
            }
        return false;
    }
}
