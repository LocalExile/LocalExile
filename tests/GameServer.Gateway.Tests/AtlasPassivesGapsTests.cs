using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Modules.Atlas;
using GameServer.Modules.Delirium;
using GameServer.Modules.Ritual;
using AccountLeague = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class AtlasPassivesGapsTests
{
    sealed class FixedRollRandom(double unit = 0.0, int intRoll = 0) : Random(467)
    {
        public override double NextDouble() => unit;
        public override int Next(int minValue, int maxValue) => minValue >= maxValue ? minValue : minValue + Math.Abs(intRoll) % (maxValue - minValue);
        public override int Next(int maxValue) => maxValue <= 0 ? 0 : Math.Abs(intRoll) % maxValue;
    }

    static AtlasPassives.Node ActiveNodeByName(AtlasPassives atlas, string name) =>
        atlas.Nodes.First(n => n.Name == name);

    static Player MakeMapPlayer(AreaLayout layout, Dictionary<uint, int> mapStats, string charName = "atlas-gaps", uint seed = 777, byte bossOption = 0, int tier = 16)
    {
        var instance = new InstanceState();
        instance.AreaStats(() => mapStats);
        var mapArea = new MapDevice.MapArea(layout.Hash, layout.Id, layout.Id, tier) { Level = MapDevice.MapLevel(tier), UsesAtlas = true, IsMapArea = true };
        var player = new Player(layout, 1, seed)
        {
            Instance = instance,
            PlayerLife = 1000,
            Character = { Name = charName },
            Connection = { PlayerSent = true, Outbox = (_, _) => Task.CompletedTask },
        };
        instance.OpenedWith(new MapDevice.Run(charName, mapArea, new MapMods(mapStats)) { BossOption = bossOption });
        return player;
    }

    [Fact]
    public void Atlas_329_keystones_map_opening_scaling_and_league_mechanics_work()
    {
        Active_329_atlas_graph_contains_supported_keystones_and_excludes_legacy_removed_nodes();
        Wellspring_of_Creation_and_Dance_of_Destruction_scale_monster_life_and_damage();
        Unwavering_Vision_blocks_fragments_and_Twist_of_Fate_replaces_corrupted_rare_maps();
        The_Paths_Not_Taken_redirects_divination_cards_to_two_other_Atlas_areas();
        Thorough_Exploration_empowers_boss_with_Azmeri_dust_when_remaining_monsters_below_threshold();
        Arbitrary_Tenets_and_Immutable_Dogma_configure_Ritual_options();
        Unending_Nightmare_persists_fog_and_suppresses_orbs_and_splinters_while_Delirium_notables_scale();
        Boss_map_scarab_drops_T17_packs_Conqueror_pack_size_and_Delve_nodes_work();
    }

    [Fact]
    public async Task Atlas_329_maven_witnessing_and_synthesised_stability_work()
    {
        await Destructive_Play_and_The_Most_Toys_spawn_extra_bosses_and_witness_extra_map();
        await Synthesised_Stability_collapses_other_region_map_and_ignores_unrelated_maps();
        await Sulphite_Infusion_grants_sulphite_on_map_completion();
        await Unending_Nightmare_does_not_timeout_out_of_fog_and_Memory_Tear_uses_owner_stats();
    }

    static void Active_329_atlas_graph_contains_supported_keystones_and_excludes_legacy_removed_nodes()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var atlas = new AtlasPassives("data");
        Assert.Equal(29045, AtlasPassives.StartGraphId);

        // BFS from root 29045 in the active 3.29 Atlas graph.
        var reachable = new HashSet<ushort> { AtlasPassives.StartGraphId };
        var queue = new Queue<ushort>();
        queue.Enqueue(AtlasPassives.StartGraphId);
        while (queue.TryDequeue(out ushort cur))
            if (atlas.Links.TryGetValue(cur, out var next))
                foreach (ushort n in next)
                    if (reachable.Add(n)) queue.Enqueue(n);

        var byId = atlas.Nodes.ToDictionary(n => n.GraphId);
        var reachableNames = reachable.Where(byId.ContainsKey).Select(id => byId[id].Name).ToHashSet(StringComparer.Ordinal);
        foreach (string active in new[]
        {
            "Wellspring of Creation", "Dance of Destruction", "Unwavering Vision", "Destructive Play",
            "Twist of Fate", "Arbitrary Tenets", "Immutable Dogma", "Unending Nightmare",
            "Thorough Exploration", "The Paths Not Taken", "Synthesised Stability", "Wrath of the Cosmos"
        })
            Assert.Contains(active, reachableNames);

        foreach (string legacy in new[]
        {
            "Captivated Interest", "Height of Hubris", "Unfettered Concentration",
            "Bold Undertakings", "All Hands", "Cosmic Wounds"
        })
            Assert.DoesNotContain(legacy, reachableNames);
    }

    static void Wellspring_of_Creation_and_Dance_of_Destruction_scale_monster_life_and_damage()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game"]) };
        host.Start(watch: false);

        var layout = f.Player.Layout with { Id = "MapWorldsStrand", Hash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value };
        var wellspringPlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapMonsterLifePlusPctFinalFromVitalAtlas] = 25,
            [Stat.MapMonsterDamagePlusPctFinalFromVitalAtlas] = -25,
        });
        var dancePlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapMonsterDamagePlusPctFinalFromDeadlyAtlas] = 25,
            [Stat.MapMonsterLifePlusPctFinalFromDeadlyAtlas] = -25,
        });

        var wellspringEffects = new MonsterModEffects(Game.MapMonsterEffects(Game.MapModsOf(wellspringPlayer)!));
        var danceEffects = new MonsterModEffects(Game.MapMonsterEffects(Game.MapModsOf(dancePlayer)!));

        var baseHit = DamagePacket.Of(DamageType.Physical, 1000, 1000);
        Assert.Equal(1250, wellspringEffects.MaxLife(1000));
        Assert.Equal(750.0, wellspringEffects.Hit(baseHit).MinTotal, 3);
        Assert.Equal(750, danceEffects.MaxLife(1000));
        Assert.Equal(1250.0, danceEffects.Hit(baseHit).MinTotal, 3);
    }

    static void Unwavering_Vision_blocks_fragments_and_Twist_of_Fate_replaces_corrupted_rare_maps()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Atlas"]) };
        host.Start(watch: false);
        f.Player.LeagueModule = new(new AccountLeague("atlas-open", "Standard", false, false), new HashSet<string>(["Game", "Atlas"]));

        var atlas = new AtlasPassives("data");
        var strand = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        var mapArea = new MapDevice.MapArea(strand, "MapWorldsStrand", "Strand", 16) { Level = 83, UsesAtlas = true, IsMapArea = true };
        var mapType = Program.Items.Find("Metadata/Items/Maps/MapKeyTier16")!;
        var fragType = Program.Items.Find("Metadata/Items/MapFragments/CurrencyVaalFragment1_2")!;
        var vesselType = Program.Items.All.First(t => PantheonCatalog.IsDivineVessel(t.Id));
        var mapSlot = new MapDevice.Slot(mapType.Hash, mapType.Class, mapType.Name, mapType.Row, [], 0)
        {
            Rarity = ItemRarity.Rare,
            Corrupted = true,
            BaseId = mapType.Id,
        };
        var fragSlot = new MapDevice.Slot(fragType.Hash, fragType.Class, fragType.Name, fragType.Row, [], 0)
        {
            BaseId = fragType.Id,
        };
        var vesselSlot = new MapDevice.Slot(vesselType.Hash, vesselType.Class, vesselType.Name, vesselType.Row, [], 0)
        {
            BaseId = vesselType.Id,
        };

        // 1. Unwavering Vision rejects Map + Fragment, allows Map alone and Map + Divine Vessel.
        var unwavering = ActiveNodeByName(atlas, "Unwavering Vision");
        f.Player.Character.AtlasPassives[0].Clear();
        f.Player.Character.AtlasPassives[0].Add(unwavering.GraphId);
        var blocked = new MapOpening(f.Player, [mapSlot, fragSlot], false, new(mapArea, MapMods.None), "");
        GameEvents.ResolveMapOpening(blocked);
        Assert.Null(blocked.Opening);
        Assert.Contains("Unwavering Vision", blocked.Reason);

        var alone = new MapOpening(f.Player, [mapSlot], false, new(mapArea, MapMods.None), "");
        GameEvents.ResolveMapOpening(alone);
        Assert.NotNull(alone.Opening);

        var withVessel = new MapOpening(f.Player, [mapSlot, vesselSlot], false, new(mapArea, MapMods.None), "");
        GameEvents.ResolveMapOpening(withVessel);
        Assert.NotNull(withVessel.Opening);

        // 2. Twist of Fate replaces corrupted rare map with another Atlas area, rerolls mods + quality,
        // and rechecks which Pantheon soul the replacement boss can award when a Divine Vessel is present.
        var twist = ActiveNodeByName(atlas, "Twist of Fate");
        f.Player.Character.AtlasPassives[0].Clear();
        f.Player.Character.AtlasPassives[0].Add(twist.GraphId);
        var twistMods = new MapMods(new Dictionary<uint, int> { [Stat.MapItemDropQuantityPlusPct] = 10 })
        {
            Corrupted = true,
            MapRarity = ItemRarity.Rare,
        };
        var soulEntry = ClientTables.Table("WorldAreas")
            .Select(r => r.Text("Id") ?? "")
            .Select(id => (AreaId: id, Soul: PantheonCatalog.Default?.SoulForArea(id)))
            .First(e => e.Soul is not null && AreaTransitionCatalog.HashOf(e.AreaId) is not null);
        var soulHash = AreaTransitionCatalog.HashOf(soulEntry.AreaId)!.Value;
        var soulMapArea = new MapDevice.MapArea(soulHash, soulEntry.AreaId, soulEntry.AreaId, 16) { Level = 83, UsesAtlas = true, IsMapArea = true };
        var twistReq = new MapOpening(f.Player, [mapSlot, vesselSlot], false, new(soulMapArea, twistMods) { PantheonSoul = soulEntry.Soul }, "");
        GameEvents.ResolveMapOpening(twistReq);
        Assert.NotNull(twistReq.Opening);
        Assert.NotEqual(soulEntry.AreaId, twistReq.Opening!.Area.Id);
        Assert.True(twistReq.Opening.Mods.Corrupted);
        Assert.True(twistReq.Opening.Mods.Stats.Count > 0);
        Assert.Equal(PantheonCatalog.Default?.SoulForArea(twistReq.Opening.Area.Id), twistReq.Opening.PantheonSoul);
    }

    static void The_Paths_Not_Taken_redirects_divination_cards_to_two_other_Atlas_areas()
    {
        using var f = new TriggeredSummonTests.Fixture();
        AtlasKeystoneMechanics.LoadGameData();
        var strandHash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        var layout = f.Player.Layout with { Id = "MapWorldsStrand", Hash = strandHash };
        var player = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapDivinationCardsInAreaAreFromTwoDifferentAreas] = 1,
        });
        var run = Game.MapRunOf(player);
        var mods = Game.MapModsOf(player);

        string a = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, run, mods, new FixedRollRandom(intRoll: 0));
        string b = AtlasKeystoneMechanics.ResolveDivinationCardArea(player, run, mods, new FixedRollRandom(intRoll: 1));
        Assert.NotEqual("MapWorldsStrand", a);
        Assert.NotEqual("MapWorldsStrand", b);
        Assert.NotEqual(a, b);

        // Scarab card-dropping magic packs (PacksDropCards) and bonus area-card rolls (ExtraDropsFromMap) also redirect.
        var scarabCardPlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapDivinationCardsInAreaAreFromTwoDifferentAreas] = 1,
            [Stat.MapXMagicPacksDropCardsFromArea] = 1,
            [Stat.MapDivinationCardDropChancePlusPct] = 10_000,
        });
        var extraDrops = Game.ExtraDropsFromMap(scarabCardPlayer, 83, MonsterRarity.Magic, new FixedRollRandom(unit: 0.0, intRoll: 0)).ToList();
        Assert.Contains(extraDrops, d => d.Type.Class == "DivinationCard");
    }

    static void Thorough_Exploration_empowers_boss_with_Azmeri_dust_when_remaining_monsters_below_threshold()
    {
        using var f = new TriggeredSummonTests.Fixture();
        MapWisps.LoadGameData();
        AtlasKeystoneMechanics.LoadGameData();
        var strandHash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        var layout = f.Player.Layout with { Id = "MapWorldsStrand", Hash = strandHash };
        var player = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapBossesHaveAzmeriDustIfFewerThanXMonstersRemain] = 50,
        });
        string bossId = ClientTables.Table("WorldAreas").First(r => r.Text("Id") == "MapWorldsStrand")
            .Ints("Bosses_MonsterVarietiesKeys")
            .Select(k => ClientTables.Table("MonsterVarieties")[k].Text("Id")!)
            .First();
        var bossVariety = Game.Monsters.Find(bossId)!;
        var mobVariety = Game.Monsters.Find("Metadata/Monsters/Goatman/GoatmanLeapSlam") ?? bossVariety;

        var boss = new SpawnedMonster("boss", new(100, 100, 1), 40, 60, 1000)
        {
            ObjectId = 1,
            Rarity = MonsterRarity.Unique,
            Variety = bossVariety,
        };
        player.Area.Monsters[1] = boss;
        for (uint id = 2; id <= 21; id++)
        {
            player.Area.Monsters[id] = new SpawnedMonster("mob", new(110, 110, 1), 40, 60, 100)
            {
                ObjectId = id,
                Rarity = MonsterRarity.Normal,
                Variety = mobVariety,
            };
        }
        // Include dormant monsters in the existing remaining-monster count (1 boss + 20 active + 29 dormant = 50).
        for (uint id = 22; id <= 50; id++)
        {
            player.Area.DormantMonsters[id] = new SpawnedMonster("dormant", new(120, 120, 1), 40, 60, 100)
            {
                ObjectId = id,
                Rarity = MonsterRarity.Normal,
                Variety = mobVariety,
            };
        }

        // Simulate a Wildwood Wisp scarab rolling zero wisps on the boss (AppliedSources has WildwoodWisps, 0 wisp types).
        boss.Mods = MapWisps.ApplyAmounts(boss.Mods, [0, 0, 0], MapWisps.Content);
        Assert.Contains(MapWisps.Content, boss.Mods.AppliedSources);
        Assert.Equal(0, boss.Effects[Stat.NumberOfWispTypesOnMonster]);

        // Exactly 50 remaining (not below 50) => must NOT empower yet.
        Assert.Equal(50, AtlasKeystoneMechanics.CountRemainingMonsters(player));
        AtlasKeystoneMechanics.OnRemainingMonstersUpdated(player, 50);
        Assert.Equal(0, boss.Effects[Stat.NumberOfWispTypesOnMonster]);

        // Remove 1 dormant monster -> 49 remaining (< 50) via remaining-monster update => empowers boss via shared MapWisps handling.
        player.Area.DormantMonsters.Remove(50);
        Assert.Equal(49, AtlasKeystoneMechanics.CountRemainingMonsters(player));
        AtlasKeystoneMechanics.OnRemainingMonstersUpdated(player, 49);
        Assert.Contains("ThoroughExploration", boss.Mods.AppliedSources);
        Assert.True(boss.Effects[Stat.NumberOfWispTypesOnMonster] > 0);
        Assert.Contains(MapWisps.Kinds, k => player.Area.Buffs.HasRow(boss.ObjectId, k.Row));
    }

    static async Task Destructive_Play_and_The_Most_Toys_spawn_extra_bosses_and_witness_extra_map()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
            AtlasModule.LoadData();
            MapWisps.LoadGameData();
            AtlasKeystoneMechanics.LoadGameData();
            MapScarabBosses.LoadGameData();

            var strand = AtlasProgress.Find("Strand")!;
            var layout = f.Player.Layout with
            {
                Id = strand.Areas.First(),
                Hash = strand.AreaHashes.First(),
                GridW = 200,
                GridH = 200,
                SpawnX = 100,
                SpawnY = 100,
                Walkable = (x, y) => x >= 2 && y >= 2 && x < 198 && y < 198,
            };
            var stats = new Dictionary<uint, int>
            {
                [Stat.AtlasKeystoneMavenSpawnsExtraMapBossesWhileWitnessingChancePct] = 100,
                [Stat.MapMavenCollectsAdditionalRandomMapChancePct] = 100,
                [Stat.MapBossesHaveAzmeriDustIfFewerThanXMonstersRemain] = 50,
            };
            var instance = new InstanceState();
            instance.AreaStats(() => stats);
            var mapArea = new MapDevice.MapArea(layout.Hash, layout.Id, layout.Id, 16) { Level = 83, UsesAtlas = true, IsMapArea = true };
            await using var wire = await ScarabEncounterTests.Wire.Open(instance, layout, 777);
            var player = wire.Player;
            instance.World.Runner = player;
            player.Character.Name = f.Player.Character.Name;
            instance.OpenedWith(new MapDevice.Run(f.Player.Character.Name!, mapArea, new MapMods(stats)) { BossOption = 1 });
            player.LeagueModule = new(new AccountLeague("atlas-dp", "Standard", false, false), new HashSet<string>(["Game", "Atlas"]));
            player.Character.LeagueQuestFlags.Add(EnvoyEncounters.LqfMavenBeacon);

            string primaryBossId = strand.FinalBosses.First();
            var primaryVariety = Game.Monsters.Find(primaryBossId)!;
            var primaryBoss = new SpawnedMonster("StrandBoss", new(layout.SpawnX, layout.SpawnY, 1), 40, 60, 1000)
            {
                ObjectId = player.TakeObjectId(),
                Rarity = MonsterRarity.Unique,
                Variety = primaryVariety,
                Life = 900,
            };
            player.Area.Monsters[primaryBoss.ObjectId] = primaryBoss;

            // Destructive Play scales summoned boss count inversely with remaining monsters (including dormant).
            Assert.Equal(1, MavenWitnessing.DestructivePlayBossCount(150));
            Assert.Equal(2, MavenWitnessing.DestructivePlayBossCount(80));
            Assert.Equal(3, MavenWitnessing.DestructivePlayBossCount(49));

            await MavenWitnessing.CheckEnterWitnessedMap(player);
            var tick = MavenWitnessing.TickBinding(player);
            Assert.NotNull(tick);
            await tick!(player, 0.1);

            // Only 1 monster remaining (< 50) => Destructive Play summons 3 extra bosses (never duplicating the map's own boss)
            // and marks them before SendRemainingMonsters so Thorough Exploration empowers them immediately.
            var spawnedExtras = player.Area.Monsters.Values
                .Where(m => m.ObjectId != primaryBoss.ObjectId && m.Rarity == MonsterRarity.Unique)
                .ToList();
            Assert.Equal(3, spawnedExtras.Count);
            Assert.All(spawnedExtras, extra =>
            {
                Assert.DoesNotContain(extra.Variety!.Id, strand.FinalBosses);
                Assert.True(AtlasKeystoneMechanics.IsMapBoss(player, new MonsterInfo(extra.Variety!.Id, "Extra", 83, MonsterRarity.Unique, 0, 0) { ObjectId = extra.ObjectId }));
                Assert.True(extra.Effects[Stat.NumberOfWispTypesOnMonster] > 0);
            });

            // Second instance with 140 dormant monsters remaining (>= 120) => Destructive Play summons only 1 extra boss.
            var crowdedInstance = new InstanceState();
            crowdedInstance.AreaStats(() => stats);
            await using var crowdedWire = await ScarabEncounterTests.Wire.Open(crowdedInstance, layout, 778);
            var crowdedPlayer = crowdedWire.Player;
            crowdedInstance.World.Runner = crowdedPlayer;
            crowdedPlayer.Character.Name = f.Player.Character.Name;
            crowdedInstance.OpenedWith(new MapDevice.Run(f.Player.Character.Name!, mapArea, new MapMods(stats)) { BossOption = 1 });
            crowdedPlayer.LeagueModule = new(new AccountLeague("atlas-dp-crowded", "Standard", false, false), new HashSet<string>(["Game", "Atlas"]));
            crowdedPlayer.Character.LeagueQuestFlags.Add(EnvoyEncounters.LqfMavenBeacon);
            var crowdedBoss = new SpawnedMonster("StrandBoss", new(layout.SpawnX, layout.SpawnY, 1), 40, 60, 1000)
            {
                ObjectId = crowdedPlayer.TakeObjectId(),
                Rarity = MonsterRarity.Unique,
                Variety = primaryVariety,
                Life = 900,
            };
            crowdedPlayer.Area.Monsters[crowdedBoss.ObjectId] = crowdedBoss;
            for (int d = 0; d < 140; d++)
            {
                uint did = crowdedPlayer.TakeObjectId();
                crowdedPlayer.Area.DormantMonsters[did] = new SpawnedMonster("Dormant", new(layout.SpawnX + 10, layout.SpawnY + 10, 1), 40, 60, 100)
                {
                    ObjectId = did,
                    Rarity = MonsterRarity.Normal,
                    Variety = primaryVariety,
                };
            }
            await MavenWitnessing.CheckEnterWitnessedMap(crowdedPlayer);
            var crowdedTick = MavenWitnessing.TickBinding(crowdedPlayer);
            Assert.NotNull(crowdedTick);
            await crowdedTick!(crowdedPlayer, 0.1);
            var crowdedExtras = crowdedPlayer.Area.Monsters.Values
                .Where(m => m.ObjectId != crowdedBoss.ObjectId && m.Rarity == MonsterRarity.Unique)
                .ToList();
            Assert.Single(crowdedExtras);

            // Killing the primary boss witnesses Strand + 1 additional witnessable unwitnessed map from The Most Toys.
            var data = Program.WorldOf(Program.PlayerOf(player)).AccountData;
            var kill = new MonsterInfo(primaryBossId, "StrandBoss", 83, MonsterRarity.Unique, layout.SpawnX, layout.SpawnY) { ObjectId = primaryBoss.ObjectId };
            Assert.True(await MavenWitnessing.OnMapBossKilled(player, player, kill, strand));
            var witnessed = MavenWitnessing.WitnessedAreas(data);
            Assert.Equal(2, witnessed.Count);
            Assert.All(witnessed, h => Assert.Contains(AtlasProgress.Maps, n => n.IsWitnessable && n.AreaHashes.Contains(h)));
        }
        finally
        {
            lifetime.Stop(_ => { });
            Game.CombatLifetime = previousLifetime;
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
        }
    }

    static void Arbitrary_Tenets_and_Immutable_Dogma_configure_Ritual_options()
    {
        using var f = new TriggeredSummonTests.Fixture();
        RitualModule.LoadData();
        var layout = f.Player.Layout with
        {
            Id = "MapWorldsStrand",
            Hash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value,
            GridW = 200,
            GridH = 200,
            SpawnX = 100,
            SpawnY = 100,
            Walkable = (x, y) => x >= 2 && y >= 2 && x < 198 && y < 198,
        };

        string? previousChances = Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES");
        Environment.SetEnvironmentVariable("Game_LEAGUE_CHANCES", "Ritual=100");
        try
        {
            var tenetsPlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
            {
                [Stat.AtlasKeystoneArbitraryTenets] = 1,
                [Stat.MapAreaRitualAdditionalChancePct] = 100,
            }, charName: "ritual-tenets");
            var tenetsEncounter = new RitualEncounter();
            Assert.Null(tenetsEncounter.Populate(new AreaPopulated(tenetsPlayer, 83, 1234, [])));
            var tenetsState = tenetsEncounter.Of(tenetsPlayer)!;
            Assert.True(tenetsState.VariableCosts);
            Assert.Equal(0, tenetsState.AdditionalRerolls);
            Assert.False(tenetsState.CannotReroll);

            var dogmaPlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
            {
                [Stat.AtlasKeystoneImmutableDogma] = 1,
                [Stat.MapAreaRitualAdditionalChancePct] = 100,
            }, charName: "ritual-dogma");
            var dogmaEncounter = new RitualEncounter();
            Assert.Null(dogmaEncounter.Populate(new AreaPopulated(dogmaPlayer, 83, 5678, [])));
            var dogmaState = dogmaEncounter.Of(dogmaPlayer)!;
            Assert.Equal(100, dogmaState.TributeMorePct);
            Assert.True(dogmaState.CannotReroll);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Game_LEAGUE_CHANCES", previousChances);
        }
    }

    static void Unending_Nightmare_persists_fog_and_suppresses_orbs_and_splinters_while_Delirium_notables_scale()
    {
        using var f = new TriggeredSummonTests.Fixture();
        DeliriumModule.LoadData();
        var layout = f.Player.Layout with { Id = "MapWorldsStrand", Hash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value };

        // 1. Unending Nightmare sets NeverDissipates and blocks Splinters & Delirium Orbs.
        var nightmareStats = new Dictionary<uint, int>
        {
            [Stat.AtlasKeystoneUnendingNightmare] = 1,
            [Stat.MapAfflictionRewardsPlusPctChanceToDropDeliriumOrbs] = 1000,
        };
        var wave = MirrorFogWave.For(83, nightmareStats);
        Assert.True(wave.NeverDissipates);

        var nightmarePlayer = MakeMapPlayer(layout, nightmareStats, charName: "unending");
        var rewards = DeliriumModule.RollMirrorRewards(nightmarePlayer, 83, [25], [10], splinters: 40);
        Assert.NotEmpty(rewards);
        Assert.DoesNotContain(rewards, item => Program.Items.ByHash(item.TypeHash)?.Id == "Metadata/Items/Currency/CurrencyAfflictionShard");
        Assert.DoesNotContain(rewards, item => (Program.Items.ByHash(item.TypeHash)?.Id ?? "").Contains("/CurrencyAfflictionOrb", StringComparison.Ordinal));
        Assert.All(rewards, item => Assert.NotNull(Program.Items.ByHash(item.TypeHash)?.Cluster));

        // 2. Without Unending Nightmare, orb chance + splinter scaling apply, and a guest with Unending Nightmare
        // does not wipe the map owner's earned splinters.
        var normalStats = new Dictionary<uint, int>
        {
            [Stat.MapAfflictionRewardsPlusPctChanceToDropDeliriumOrbs] = 100,
        };
        var normalPlayer = MakeMapPlayer(layout, normalStats, charName: "normal-delirium");
        var normalRewards = DeliriumModule.RollMirrorRewards(normalPlayer, 83, [25], [5], splinters: 12);
        Assert.Contains(normalRewards, item => Program.Items.ByHash(item.TypeHash)?.Id == "Metadata/Items/Currency/CurrencyAfflictionShard" && item.StackSize == 12);
        Assert.Contains(normalRewards, item => (Program.Items.ByHash(item.TypeHash)?.Id ?? "").Contains("/CurrencyAfflictionOrb", StringComparison.Ordinal));

        var atlas = new AtlasPassives("data");
        var unendingNode = ActiveNodeByName(atlas, "Unending Nightmare");
        var guest = new Player(layout, 2, 777)
        {
            Instance = normalPlayer.Instance,
            PlayerLife = 1000,
            Character = { Name = "guest-unending" },
            Connection = { PlayerSent = true, Outbox = (_, _) => Task.CompletedTask },
        };
        guest.Character.AtlasPassives[0].Add(unendingNode.GraphId);
        var guestRewards = DeliriumModule.RollMirrorRewards(guest, 83, [25], [5], splinters: 12);
        Assert.Contains(guestRewards, item => Program.Items.ByHash(item.TypeHash)?.Id == "Metadata/Items/Currency/CurrencyAfflictionShard" && item.StackSize == 12);

        // 3. Unending Nightmare doubles difficulty scaling with distance from the Mirror.
        var encounter = new DeliriumMirrorEncounter();
        var normalMirror = encounter.For(normalPlayer);
        normalMirror.Stage = DeliriumMirrorEncounter.MirrorStage.Active;
        normalMirror.MirrorX = 0;
        normalMirror.MirrorY = 0;
        normalMirror.OuterElapsed = 0f;
        var nightmareMirror = encounter.For(nightmarePlayer);
        nightmareMirror.Stage = DeliriumMirrorEncounter.MirrorStage.Active;
        nightmareMirror.MirrorX = 0;
        nightmareMirror.MirrorY = 0;
        nightmareMirror.OuterElapsed = 0f;
        Assert.False(normalMirror.DoubleDistanceScaling);
        Assert.True(nightmareMirror.DoubleDistanceScaling);
        Assert.Equal(20, normalMirror.DepthAt(64, 0));
        Assert.Equal(40, nightmareMirror.DepthAt(64, 0));

        // 4. Cluster Jewel increased chance is multiplicative (10% increase takes 0.4% -> 0.44%, not 10.4%)
        // and Delusions of Persecution scales Unique Cluster Jewel drops from Delirium bosses.
        if (AfflictionRuleset.TerrainPlugin is { } plugin)
        {
            var clusterStats = new Dictionary<uint, int>
            {
                [Stat.MapDeliriumMonsterClusterJewelDropChancePermyriad] = 1000,
                [Stat.MapDeliriumBossUniqueClusterJewelDropChancePlusPct] = 100,
            };
            var clusterLayout = layout with { Walkable = (_, _) => true };
            var clusterPlayer = MakeMapPlayer(clusterLayout, clusterStats, charName: "delirium-cluster");
            clusterPlayer.Instance.TerrainPluginStates(() => [(plugin, [0])]);
            var clusterState = encounter.For(clusterPlayer);
            clusterState.Stage = DeliriumMirrorEncounter.MirrorStage.Active;
            clusterState.DepthPercent = 0;

            var normalHit = new DropRoll(clusterPlayer, new MonsterInfo("Metadata/Monsters/LeagueAffliction/AfflictionMinion1", "Mob", 83, MonsterRarity.Normal, 0, 0));
            encounter.OnDrop(normalHit, new FixedRollRandom(unit: 0.0043));
            Assert.Single(normalHit.RolledItems);

            var normalMiss = new DropRoll(clusterPlayer, new MonsterInfo("Metadata/Monsters/LeagueAffliction/AfflictionMinion1", "Mob", 83, MonsterRarity.Normal, 0, 0));
            encounter.OnDrop(normalMiss, new FixedRollRandom(unit: 0.0045));
            Assert.Empty(normalMiss.RolledItems);

            var bossUniqueHit = new DropRoll(clusterPlayer, new MonsterInfo(SimulacrumRules.Omniphobia, "Omniphobia", 83, MonsterRarity.Unique, 0, 0));
            encounter.OnDrop(bossUniqueHit, new FixedRollRandom(unit: 0.15));
            Assert.Contains(bossUniqueHit.Made, item => item.Rarity == ItemRarity.Unique && Program.Items.ByHash(item.TypeHash)?.Cluster is not null);

            // Paranoid Fixation grants non-boss Unique Delirium monsters an additional cluster jewel and orb roll.
            var paranoidStats = new Dictionary<uint, int>
            {
                [Stat.MapAfflictionUniqueMonstersHavePctChanceToDropClusters] = 100,
                [Stat.MapAfflictionUniqueMonstersHavePctChanceToDropDeliriumOrbs] = 100,
            };
            var paranoidPlayer = MakeMapPlayer(clusterLayout, paranoidStats, charName: "delirium-paranoid");
            paranoidPlayer.Instance.TerrainPluginStates(() => [(plugin, [0])]);
            var paranoidState = encounter.For(paranoidPlayer);
            paranoidState.Stage = DeliriumMirrorEncounter.MirrorStage.Active;
            paranoidState.DepthPercent = 0;
            var uniqRoll = new DropRoll(paranoidPlayer, new MonsterInfo("Metadata/Monsters/LeagueAffliction/AfflictionMinion1", "UniqueMob", 83, MonsterRarity.Unique, 0, 0));
            encounter.OnDrop(uniqRoll, new FixedRollRandom(unit: 0.5, intRoll: 0));
            Assert.Contains(uniqRoll.RolledItems, id => Program.Items.Find(id)?.Cluster is not null);
            Assert.Contains(uniqRoll.RolledItems, id => id.Contains("/CurrencyAfflictionOrb", StringComparison.Ordinal));
        }
    }

    static async Task Synthesised_Stability_collapses_other_region_map_and_ignores_unrelated_maps()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Atlas"]) };
        host.Start(watch: false);

        var strand = AtlasProgress.Find("Strand")!;
        var beach = AtlasProgress.Find("Beach")!;
        var chateau = AtlasProgress.Find("Chateau")!;
        var layout = f.Player.Layout with { Id = strand.Areas.First(), Hash = strand.AreaHashes.First() };
        var player = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapShapedRegionCollapsesFromDifferentMap] = 1,
        }, charName: f.Player.Character.Name!);
        player.LeagueModule = new(new AccountLeague("atlas-synth", "Standard", false, false), new HashSet<string>(["Game", "Atlas"]));

        var data = Program.WorldOf(Program.PlayerOf(player)).AccountData;
        var region = new AstrolabesAndVaults.SavedShapedRegion(0, 1, [strand.Id, beach.Id], 0, []);
        AstrolabesAndVaults.SaveShapedRegions(data, [region]);

        // Completing an unrelated map (Chateau) must leave both Strand and Beach untouched.
        await AstrolabesAndVaults.OnMapCompleted(player, chateau);
        var afterUnrelated = AstrolabesAndVaults.LoadShapedRegions(data);
        Assert.Equal(2, Assert.Single(afterUnrelated).RemainingNodeIds.Count);
        Assert.Contains(strand.Id, afterUnrelated[0].RemainingNodeIds);
        Assert.Contains(beach.Id, afterUnrelated[0].RemainingNodeIds);

        // Completing Strand in the shaped [Strand, Beach] region collapses Beach and keeps Strand.
        await AstrolabesAndVaults.OnMapCompleted(player, strand);
        var afterStrand = AstrolabesAndVaults.LoadShapedRegions(data);
        Assert.Equal([strand.Id], Assert.Single(afterStrand).RemainingNodeIds);
    }

    static async Task Sulphite_Infusion_grants_sulphite_on_map_completion()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Delve"]) };
        host.Start(watch: false);

        var strandHash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        var layout = f.Player.Layout with { Id = "MapWorldsStrand", Hash = strandHash };
        var stats = new Dictionary<uint, int>
        {
            [Stat.MapSulphitePlusOnDefeatingMapBossRed] = 450,
        };
        var player = MakeMapPlayer(layout, stats, charName: f.Player.Character.Name!, tier: 16);
        player.LeagueModule = new(new AccountLeague("atlas-sulphite-complete", "Standard", false, false), new HashSet<string>(["Game", "Delve"]));
        var data = Program.WorldOf(Program.PlayerOf(player)).AccountData;
        int ReadSulphite() => int.TryParse(data.Get("delve.sulphite"), out int n) ? n : 0;

        int before = ReadSulphite();
        await GameEvents.RunMapCompleted(player);
        Assert.Equal(before + 450, ReadSulphite());

        // Repeat completion callback in the same map instance must not double-grant.
        await GameEvents.RunMapCompleted(player);
        Assert.Equal(before + 450, ReadSulphite());
    }

    static async Task Unending_Nightmare_does_not_timeout_out_of_fog_and_Memory_Tear_uses_owner_stats()
    {
        using var f = new TriggeredSummonTests.Fixture();
        DeliriumModule.LoadData();
        AtlasModule.LoadData();
        var strand = AtlasProgress.Find("Strand")!;
        var layout = f.Player.Layout with
        {
            Id = strand.Areas.First(),
            Hash = strand.AreaHashes.First(),
            Walkable = (_, _) => true,
        };

        // 1. Unending Nightmare mirror must never time out when standing outside the expanding outer fog.
        if (AfflictionRuleset.TerrainPlugin is { } plugin)
        {
            var nightmarePlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
            {
                [Stat.AtlasKeystoneUnendingNightmare] = 1,
            }, charName: "nightmare-timeout");
            nightmarePlayer.Instance.TerrainPluginStates(() => [(plugin, [0])]);
            nightmarePlayer.Walk.Teleport(500, 500, 0);
            var encounter = new DeliriumMirrorEncounter();
            var state = encounter.For(nightmarePlayer);
            state.Stage = DeliriumMirrorEncounter.MirrorStage.Active;
            state.MirrorX = 0;
            state.MirrorY = 0;
            state.OuterElapsed = 1.0f;
            for (int i = 0; i < 16; i++)
                await encounter.OnTick(nightmarePlayer, 0.5);
            Assert.Equal(DeliriumMirrorEncounter.MirrorStage.Active, state.Stage);
            Assert.Equal(0f, state.OutOfFogSeconds);
        }

        // 2. Guest activating a Memory Tear uses the map owner's saved instance stats, not the guest's Atlas passives.
        var ownerStats = new Dictionary<uint, int>
        {
            [Stat.MapAtlasMemoryAngerBossChancePlusPct] = 100_000,
            [Stat.MapAtlasMemoryIgnoranceBossChancePlusPct] = -100,
            [Stat.MapAtlasMemoryBenevolenceBossChancePlusPct] = -100,
        };
        var ownerPlayer = MakeMapPlayer(layout, ownerStats, charName: f.Player.Character.Name!);
        await using var guestWire = await ScarabEncounterTests.Wire.Open(ownerPlayer.Instance, layout, 777);
        var guest = guestWire.Player;
        guest.Character.Name = f.Player.Character.Name!;
        var atlas = new AtlasPassives("data");
        foreach (var node in atlas.Nodes.Where(n => n.Stats.Any(s => s.Key == Stat.MapAtlasMemoryBenevolenceBossChancePlusPct)))
            guest.Character.AtlasPassives[0].Add(node.GraphId);
        var line = await MemoryTears.ActivateMemoryTearChain(guest, stage: 4);
        Assert.NotNull(line);
        Assert.Equal("MemoryLineZana2", line!.TypeId);
    }

    static void Boss_map_scarab_drops_T17_packs_Conqueror_pack_size_and_Delve_nodes_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var host = new ModHost("Modules", _ => { }, modules: true) { Wanted = () => new HashSet<string>(["Game", "Delve"]) };
        host.Start(watch: false);

        var strandHash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        var layout = f.Player.Layout with { Id = "MapWorldsStrand", Hash = strandHash };
        var stats = new Dictionary<uint, int>
        {
            [Stat.MapConquerorInfluencePackSizePlusPct] = 30,
            [Stat.MapContainsCitadel] = 1,
            [Stat.MapChanceToSpawnT17PackPct] = 100,
            [Stat.MapTrePctWithT17Packs] = 100,
            [Stat.MapBossChanceToDropAdditionalScarabPermillage] = 1000,
            [Stat.MapBossAdditionalChanceToDropAdjacentMapPermyriad] = 10_000,
            [Stat.MapBossChanceToDropAdditionalShaperGuardianMapPermyriad] = 10_000,
            [Stat.MapBossChanceToDropAdditionalElderGuardianMapPermyriad] = 10_000,
            [Stat.MapBossAtlasExileMapDropChancePlusPct] = 3900,
            [Stat.MapBossSynthesisMapDropAdditionalChancePermyriad] = 10_000,
            [Stat.MapSulphitePlusOnDefeatingMapBossRed] = 450,
            [Stat.MapAdditionalMaximumAllElementalResistancesPctPerSulphiteVeinMined] = 1,
            [Stat.MapDamagePlusPctPerSulphiteVeinMined] = 35,
            [Stat.MapMovementVelocityPlusPctPerSulphiteVeinMined] = 15,
        };
        var mods = new MapMods(stats);

        // 1. Conqueror influence pack size scales ONLY Conqueror-influenced packs (not ordinary packs).
        MapInfluence.LoadGameData();
        var conqRequests = MapInfluence.Requests(mods);
        var conqPackReq = Assert.Single(conqRequests, r => r.Source == "Influence.Conqueror1");
        Assert.Equal(mods.PackSizeFactor * 1.3, conqPackReq.Size, 6);
        Assert.Equal(1.0, mods.PackSizeFactor, 6);

        // 2. Invasive Adversaries T17 pack requests & replacement: skips when inactive, preserves scarab packs & mirrored rares.
        Assert.NotEmpty(MapStatMonsters.Requests(mods));
        Assert.Equal(24, Assert.Single(MapStatMonsters.Requests(mods.WithFragmentStat(Stat.MapContainsXLabyrinthHazards, 24)),
            r => r.Source == "MapStatMonster/map_contains_x_labyrinth_hazards").Count);
        var scarabSpawn = new AreaPopulation.Spawn(1, 30, 30, MonsterRarity.Rare, "scarab_pack")
        {
            PackId = 1,
            AdditionalSource = "map_contains_x_additional_packs_with_mirrored_rare_monsters",
            MirroredRare = true,
        };
        var ordinarySpawn = new AreaPopulation.Spawn(1, 50, 50, MonsterRarity.Normal, "base") { PackId = 2 };
        var baseSpawns = new List<AreaPopulation.Spawn> { scarabSpawn, ordinarySpawn };
        var untouched = MapStatMonsters.Apply(baseSpawns, MapMods.None, 99u, (10, 10), (_, _) => true);
        Assert.Equal(2, untouched.Count);
        Assert.DoesNotContain(untouched, s => s.Pack.Contains("T17/", StringComparison.Ordinal));

        var upgraded = MapStatMonsters.Apply(baseSpawns, mods, 99u, (10, 10), (_, _) => true);
        Assert.Contains(upgraded, s => s.PackId == 1 && s.MirroredRare && s.Pack == "scarab_pack");
        Assert.Contains(upgraded, s => s.PackId == 2 && s.Pack.Contains("T17/", StringComparison.Ordinal));

        // 3. Boss map & scarab drops: final-boss check on dual-boss Strand, Destructive Play boss eligibility,
        // Shaping the World T14 -> T15, T13 gating, and all 5 Synthesis UniqueMaps.
        var strandBossIds = ClientTables.Table("WorldAreas").First(r => r.Text("Id") == "MapWorldsStrand")
            .Ints("Bosses_MonsterVarietiesKeys")
            .Select(k => ClientTables.Table("MonsterVarieties")[k].Text("Id")!)
            .ToArray();
        string bossId = strandBossIds[0];
        string secondBossId = strandBossIds.Length > 1 ? strandBossIds[1] : strandBossIds[0];

        var t13Stats = new Dictionary<uint, int>
        {
            [Stat.MapBossChanceToDropAdditionalShaperGuardianMapPermyriad] = 10_000,
            [Stat.MapBossChanceToDropAdditionalElderGuardianMapPermyriad] = 10_000,
            [Stat.MapBossAtlasExileMapDropChancePlusPct] = 3900,
            [Stat.MapBossSynthesisMapDropAdditionalChancePermyriad] = 10_000,
        };
        var t13Player = MakeMapPlayer(layout, t13Stats, charName: f.Player.Character.Name!, tier: 13);
        var t13Drop = new DropRoll(t13Player, new MonsterInfo(bossId, "Boss", 80, MonsterRarity.Unique, 50, 50));
        AtlasKeystoneMechanics.ApplyDrops(t13Drop, new FixedRollRandom(unit: 0.0));
        Assert.Empty(t13Drop.Made);

        // Shaping the World on T14 Strand awards T15 (not T2).
        var t14Player = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapBossAdditionalChanceToDropAdjacentMapPermyriad] = 10_000,
        }, charName: f.Player.Character.Name!, tier: 14);
        var t14Drop = new DropRoll(t14Player, new MonsterInfo(bossId, "Boss", 81, MonsterRarity.Unique, 50, 50));
        AtlasKeystoneMechanics.ApplyDrops(t14Drop, new FixedRollRandom(unit: 0.0));
        var adjMap = Assert.Single(t14Drop.Made);
        Assert.Equal("Metadata/Items/Maps/MapKeyTier15", Program.Items.ByHash(adjMap.TypeHash)?.Id);

        // Dual-boss Strand: killing boss 1 while boss 2 is still alive rolls 0 rewards; killing boss 2 (final) rolls rewards;
        // Maven's Destructive Play summoned boss remains eligible even while boss 2 is alive.
        var player = MakeMapPlayer(layout, stats, charName: f.Player.Character.Name!, tier: 16);
        player.LeagueModule = new(new AccountLeague("atlas-drops", "Standard", false, false), new HashSet<string>(["Game", "Delve"]));
        var boss1 = new SpawnedMonster("Boss1", new(50, 50, 1), 40, 60, 1000) { ObjectId = 101, Rarity = MonsterRarity.Unique, Variety = Game.Monsters.Find(bossId)! };
        var boss2 = new SpawnedMonster("Boss2", new(55, 55, 1), 40, 60, 1000) { ObjectId = 102, Rarity = MonsterRarity.Unique, Variety = Game.Monsters.Find(secondBossId)! };
        player.Area.Monsters[101] = boss1;
        player.Area.Monsters[102] = boss2;

        boss1.Life = 0;
        var firstBossDrop = new DropRoll(player, new MonsterInfo(bossId, "Boss1", 83, MonsterRarity.Unique, 50, 50) { ObjectId = 101 });
        AtlasKeystoneMechanics.ApplyDrops(firstBossDrop, new FixedRollRandom(unit: 0.0));
        Assert.Empty(firstBossDrop.Made);

        AtlasKeystoneMechanics.MarkDestructivePlayBoss(player.Instance, 201);
        var dpBossDrop = new DropRoll(player, new MonsterInfo("Metadata/Monsters/MapBosses/StrandBoss", "DPBoss", 83, MonsterRarity.Unique, 50, 50) { ObjectId = 201 });
        AtlasKeystoneMechanics.ApplyDrops(dpBossDrop, new FixedRollRandom(unit: 0.0));
        Assert.True(dpBossDrop.Made.Count >= 5);

        boss2.Life = 0;
        var drop = new DropRoll(player, new MonsterInfo(secondBossId, "Boss2", 83, MonsterRarity.Unique, 55, 55) { ObjectId = 102 });
        AtlasKeystoneMechanics.ApplyDrops(drop, new FixedRollRandom(unit: 0.0));
        Assert.True(drop.Made.Count >= 5);
        Assert.Contains(drop.Made, item => Program.Items.ByHash(item.TypeHash)?.Id == "Metadata/Items/Maps/MapKeyShaperGuardian");

        // All four Distant Memory outcomes + Cortex must award their unique maps on T14+.
        var synthOnlyPlayer = MakeMapPlayer(layout, new Dictionary<uint, int>
        {
            [Stat.MapBossSynthesisMapDropAdditionalChancePermyriad] = 10_000,
        }, charName: f.Player.Character.Name!, tier: 16);
        for (int idx = 0; idx < 5; idx++)
        {
            var synthDrop = new DropRoll(synthOnlyPlayer, new MonsterInfo(bossId, "Boss", 83, MonsterRarity.Unique, 50, 50));
            AtlasKeystoneMechanics.ApplyDrops(synthDrop, new FixedRollRandom(unit: 0.0, intRoll: idx));
            var synthMap = Assert.Single(synthDrop.Made);
            Assert.Equal(ItemRarity.Unique, synthMap.Rarity);
            Assert.NotNull(Game.MapDevices.UniqueAreaOf(synthMap.NameWords));
        }

        // Eldritch armour drop uses normal equipment eligibility, sockets, and links.
        var eldritchArmour = Game.DropsFor(player).RollRareArmour(83, MonsterRarity.Rare, new Random(1234), inMap: true);
        Assert.NotNull(eldritchArmour);
        Assert.True(eldritchArmour!.Type.DropLevel <= 83);
        Assert.Equal(ItemRarity.Rare, eldritchArmour.Item.Rarity);
        Assert.NotEmpty(eldritchArmour.Item.Sockets);
        Assert.NotNull(Program.Rolls.EldritchIchor(eldritchArmour.Item, eldritchArmour.Type, 1, new Random(1234)));

        // 4. Delve Packed with Energy updates active character's resistance caps 75% -> 76% -> 77% -> 78% -> 78%
        // without forcing a manual rebuild or wiping active combat state (recent hits/events, ailments, monster swings).
        Assert.Equal(450, AtlasKeystoneMechanics.SulphiteInfusionYield(16, stats));
        using var packedHook = GameEvents.PlayerStatSources.Add("Game", AtlasKeystoneMechanics.ApplyPackedWithEnergyPlayerStats);
        player.Pools = Game.PoolsFor(player, 90);
        Assert.Equal(75, Game.MaxResistance(player, DamageType.Fire));
        Assert.Equal(75, Game.MaxResistance(player, DamageType.Cold));
        Assert.Equal(75, Game.MaxResistance(player, DamageType.Lightning));

        double combatNow = Game.AreaTime(player);
        player.RecentEnemyHits.Record(combatNow);
        player.RecentEvents.Record(StatConditions.UsedAttack, combatNow);
        var activeMob = new SpawnedMonster("Mob", new(60, 60, 1), 40, 60, 500)
        {
            ObjectId = 301,
            Rarity = MonsterRarity.Normal,
            Variety = Game.Monsters.Find(bossId)!,
            ActionGeneration = 5,
            SwingGeneration = 5,
        };
        player.Area.Monsters[301] = activeMob;

        for (int expectedCap = 76; expectedCap <= 78; expectedCap++)
        {
            AtlasKeystoneMechanics.RecordSulphiteVeinMined(player);
            Assert.Equal(expectedCap, Game.MaxResistance(player, DamageType.Fire));
            Assert.Equal(expectedCap, Game.MaxResistance(player, DamageType.Cold));
            Assert.Equal(expectedCap, Game.MaxResistance(player, DamageType.Lightning));
            Assert.Equal(1000 - expectedCap * 10, DamageModel.Mitigate(1000, 100, Game.MaxResistance(player, DamageType.Fire)));
            Assert.Equal(1, player.RecentEnemyHits.Count(combatNow));
            Assert.True(player.RecentEvents.Happened(StatConditions.UsedAttack, combatNow));
            Assert.Equal(5, activeMob.ActionGeneration);
            Assert.Equal(5, activeMob.SwingGeneration);
        }
        // 4th vein stays capped at 78%.
        AtlasKeystoneMechanics.RecordSulphiteVeinMined(player);
        Assert.Equal(78, Game.MaxResistance(player, DamageType.Fire));
        var playerSources = AtlasKeystoneMechanics.ApplyPackedWithEnergyPlayerStats(player, []);
        Assert.Equal(3, playerSources[Stat.BaseMaximumFireDamageResistancePct]);
        Assert.Equal(105, playerSources[Stat.DamagePlusPct]);
        Assert.Equal(45, playerSources[Stat.BaseMovementVelocityPlusPct]);

        // Without Packed with Energy, mining a Sulphite vein must not rebuild pools or clear combat state.
        var plainMapPlayer = MakeMapPlayer(layout, new Dictionary<uint, int>(), charName: f.Player.Character.Name!, tier: 16);
        plainMapPlayer.Pools = Game.PoolsFor(plainMapPlayer, 90);
        double plainNow = Game.AreaTime(plainMapPlayer);
        plainMapPlayer.RecentEnemyHits.Record(plainNow);
        plainMapPlayer.RecentEvents.Record(StatConditions.UsedAttack, plainNow);
        AtlasKeystoneMechanics.RecordSulphiteVeinMined(plainMapPlayer);
        Assert.Equal(75, Game.MaxResistance(plainMapPlayer, DamageType.Fire));
        Assert.Equal(1, plainMapPlayer.RecentEnemyHits.Count(plainNow));
        Assert.True(plainMapPlayer.RecentEvents.Happened(StatConditions.UsedAttack, plainNow));
    }
}
