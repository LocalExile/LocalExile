using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modules.Atlas;
using GameServer.Modules.Harvest;

namespace GameServer.Gateway.Tests;

public sealed class BatchAAtlasAndAreaTests
{
    [Fact]
    public async Task Maven_crucible_staggers_void5_waves_and_allows_Sirus_in_MavenHub()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;

        // 1. Void5 (The Feared) resolves all 5 bosses including Sirus with Supported varieties.
        var void5 = Assert.IsType<MapBossFights.Invitation>(MapBossFights.Current.InvitationById("Void5"));
        ushort mavenHubHash = Assert.IsType<ushort>(AreaTransitionCatalog.HashOf(MavenWitnessing.MavenHubAreaId));
        var hubLayout = new AreaLayout(mavenHubHash, MavenWitnessing.MavenHubAreaId, 200, 200, 100, 100, (_, _) => true, []);
        player.Use(hubLayout);

        var (bosses, _) = MavenWitnessing.ResolveCrucibleBosses(player, void5);
        Assert.Equal(5, bosses.Count);
        foreach (string bossId in bosses)
        {
            var variety = Game.Monsters.Find(bossId);
            Assert.True(variety is { Supported: true } && variety.Id == bossId,
                $"Void5 Crucible boss not supported or mismatched: {bossId}");
        }

        // 2. Entering MavenHub via Void5 Opening initializes CrucibleState; starting spawns 1st wave (< 5).
        player.Instance!.OpenedWith(new MapDevice.Run("Owner",
            new MapDevice.MapArea(mavenHubHash, MavenWitnessing.MavenHubAreaId, "The Maven's Crucible", 83),
            MapMods.None, void5.ItemRow));
        await MavenWitnessing.OnPlayerEntered(player);
        var state = Assert.IsType<MavenWitnessing.CrucibleState>(MavenWitnessing.CrucibleStateOf(player));
        Assert.Same(void5, state.Fight);

        int pointsBefore = player.Character.AtlasPassivePoints;
        ushort respecBefore = Game.AtlasRespecPoints(player);
        await MavenWitnessing.StartCrucibleFight(player, state);
        Assert.True(state.Started);
        Assert.False(state.Completed);
        Assert.Equal(5, state.PendingBosses.Count);
        Assert.InRange(state.NextBossIndex, 1, 2);
        Assert.Equal(state.NextBossIndex, state.BossIds.Count);

        // 3. Sequentially kill every spawned Void5 boss (including Sirus) through OnMonsterKilled -> releases all 5 -> state=2 -> claim state=3.
        var defeatedVarieties = new List<string>();
        for (int guard = 0; guard < 10 && !state.Completed; guard++)
        {
            uint nextId = state.BossIds.FirstOrDefault(id => player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
            Assert.NotEqual(0u, nextId);
            var m = player.Area.Monsters[nextId];
            m.Dead = true;
            m.Life = 0;
            defeatedVarieties.Add(m.Variety!.Id);
            var at = m.Walk.Position(0);
            await MavenWitnessing.OnMonsterKilled(player,
                new MonsterInfo(m.Variety.Id, m.Variety.Name ?? m.Variety.Id, m.Level, m.Rarity, at.X, at.Y) { ObjectId = nextId });
        }
        Assert.True(state.Completed);
        Assert.Equal(5, state.NextBossIndex);
        Assert.Contains("Metadata/Monsters/AtlasExiles/AtlasExile5", defeatedVarieties);
        Assert.False(state.RewardClaimed);
        Assert.DoesNotContain(void5.CompleteLeagueFlag, player.Character.LeagueQuestFlags);
        Assert.Equal(pointsBefore, player.Character.AtlasPassivePoints);

        await MavenWitnessing.ClaimCrucibleReward(player, state);
        Assert.True(state.RewardClaimed);
        Assert.Contains(void5.CompleteLeagueFlag, player.Character.LeagueQuestFlags);
        Assert.Equal(pointsBefore + 1, player.Character.AtlasPassivePoints);
        Assert.Equal(respecBefore + 2, Game.AtlasRespecPoints(player));

        // Sirus spawned inside MavenHub must be hostile, alive, and NOT carry Act 11 Oriath EntranceGrace immunity.
        var sirusVariety = Assert.IsType<MonsterCatalog.Variety>(Game.Monsters.Find("Metadata/Monsters/AtlasExiles/AtlasExile5"));
        uint hubSirusId = await Game.SpawnMonster(player, sirusVariety, 83, MonsterRarity.Unique, 105, 105, log: false, alone: false);
        Assert.NotEqual(0u, hubSirusId);
        var spawnedSirus = player.Area.Monsters[hubSirusId];
        Assert.True(spawnedSirus.Hostile);
        Assert.True(spawnedSirus.Life > 0 && !spawnedSirus.Dead);
        Assert.False(spawnedSirus.EntranceGrace);

        // Contrast with Oriath Sirus arena where EntranceGrace IS enabled on spawn.
        ushort oriathHash = AreaTransitionCatalog.HashOf("AtlasExilesBoss5")!.Value;
        player.Use(new AreaLayout(oriathHash, "AtlasExilesBoss5", 200, 200, 100, 100, (_, _) => true, []));
        uint oriathSirusId = await Game.SpawnMonster(player, sirusVariety, 83, MonsterRarity.Unique, 105, 105, log: false, alone: false);
        Assert.True(player.Area.Monsters[oriathSirusId].EntranceGrace);
    }

    [Fact]
    public void Non_Atlas_boss_arenas_exclude_random_leagues_and_Primordial_ruleset_enters_in_header()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;

        // 1. Recipe/boss/unique areas report IsMapArea but NOT IsRandomLeagueMapArea; standard Atlas maps report both.
        var strand = Game.MapDevices.Atlas?.Layouts.FirstOrDefault(l => l.Id == "MapWorldsStrand");
        Assert.NotNull(strand);
        Assert.True(Game.MapDevices.IsMapArea(strand.Hash16));
        Assert.True(Game.MapDevices.IsRandomLeagueMapArea(strand.Hash16));
        Assert.True(Game.AllowsRandomLeagueEncounters(strand.Hash16, strand.Id, null));
        Assert.False(Game.AllowsRandomLeagueEncounters(strand.Hash16, strand.Id,
            new MapDevice.Run("Test", new MapDevice.MapArea(strand.Hash16, strand.Id, strand.Name, 1) { UsesAtlas = false, IsMapArea = true },
                MapMods.None) { Atlas = false }));

        foreach (string blockedArea in new[]
        {
            MavenWitnessing.MavenHubAreaId,
            "MavenBoss",
            "AtlasExilesBoss1",
            "AtlasExilesBoss5",
            "AtlasExilesZana",
            "MapWorldsPrimordialBoss1",
            "MapWorldsPrimordialBoss3",
            "MapWorldsShapersRealm",
            "MapAtziri1",
            "KaruiShores",
            "BetrayalSafeHouseAssassins",
            "2_7_5_map",
        })
        {
            ushort hash = AreaTransitionCatalog.HashOf(blockedArea) ?? 0;
            Assert.False(Game.AllowsRandomLeagueEncounters(hash, blockedArea, null),
                $"Expected random league encounters blocked in {blockedArea}");
            if (hash != 0)
                Assert.False(Game.MapDevices.IsRandomLeagueMapArea(hash),
                    $"Expected IsRandomLeagueMapArea=false for {blockedArea}");
        }
        Assert.True(Game.AllowsRandomLeagueEncounters(AreaTransitionCatalog.HashOf("1_1_2")!.Value, "1_1_2", null));

        // 2. AtlasStats must NOT leak into AreaLeagueStats when entering MavenHub even with allocated Atlas nodes.
        var sampleNode = Game.AtlasPassiveNodes.Nodes.FirstOrDefault(n => n.Stats.Count > 0);
        Assert.NotNull(sampleNode);
        player.Character.AtlasPassives[0].Add(sampleNode.GraphId);
        ushort hubHash = AreaTransitionCatalog.HashOf(MavenWitnessing.MavenHubAreaId)!.Value;
        player.Use(new AreaLayout(hubHash, MavenWitnessing.MavenHubAreaId, 200, 200, 100, 100, (_, _) => true, []));
        Assert.Empty(Game.AreaLeagueStats(player));

        var strandLayout = new AreaLayout(strand.Hash16, strand.Id, 200, 200, 100, 100, (_, _) => true, []);
        player.Use(strandLayout);
        Assert.NotEmpty(Game.AreaLeagueStats(player));

        // 3. Primordial Influence attaches Ruleset 99 in 0x001d header (not 0x001f EnterMessages) for both Eater & Exarch.
        Assert.Null(AtlasFeature.PrimordialAreaRuleset(player));
        Assert.Empty(AtlasFeature.PrimordialEnterMessages(player));

        var strandMapArea = new MapDevice.MapArea(strand.Hash16, strand.Id, strand.Name, 16) { UsesAtlas = true, IsMapArea = true };
        using var eaterFixture = new TriggeredSummonTests.Fixture();
        eaterFixture.Player.Use(strandLayout);
        eaterFixture.Player.Instance!.OpenedWith(new MapDevice.Run("Owner", strandMapArea, MapMods.None) { BossOption = 2 });
        eaterFixture.Player.Instance.AreaStats(() => new Dictionary<uint, int> { [Stat.MapAtlasPrimordialBossInfluence] = 1 });
        Assert.Equal((InstanceRulesets.PrimordialInfluenceRulesetRow, (byte?)null), AtlasFeature.PrimordialAreaRuleset(eaterFixture.Player));

        var enterMsgs = AtlasFeature.PrimordialEnterMessages(eaterFixture.Player);
        var hudMsg = Assert.Single(enterMsgs);
        Assert.Equal(InstanceRulesets.DataId, BinaryPrimitives.ReadUInt16BigEndian(hudMsg.Message));
        Assert.Equal(InstanceRulesets.PrimordialInfluenceRulesetRow, hudMsg.Message[2]);

        using var exarchFixture = new TriggeredSummonTests.Fixture();
        exarchFixture.Player.Use(strandLayout);
        exarchFixture.Player.Instance!.OpenedWith(new MapDevice.Run("Owner", strandMapArea, MapMods.None) { BossOption = 3 });
        exarchFixture.Player.Instance.AreaStats(() => new Dictionary<uint, int> { [Stat.MapAtlasPrimordialBossInfluence] = 2 });
        Assert.Equal((InstanceRulesets.PrimordialInfluenceRulesetRow, (byte?)null),
            AtlasFeature.PrimordialAreaRuleset(exarchFixture.Player));

        // 4. Both Tangle and CleansingFire Eldritch packs must have Supported MonsterVarieties for spawning.
        foreach (var boss in new[] { PrimordialBoss.Tangle, PrimordialBoss.CleansingFire })
        {
            var packs = EldritchInfluence.Packs[boss];
            Assert.NotEmpty(packs);
            Assert.All(packs, pack =>
                Assert.Contains(pack.Entries, entry =>
                    Game.Monsters.Find(entry.VarietyRow.ToString()) is { Supported: true }));
        }

        // 5. Dedicated unique/memory-line and explicit-mod encounters still activate even though random league spawns are blocked.
        ushort memoryGroveHash = AreaTransitionCatalog.HashOf("HarvestLeagueMemoryLine")!.Value;
        using var groveFixture = new TriggeredSummonTests.Fixture();
        groveFixture.Player.Use(new AreaLayout(memoryGroveHash, "HarvestLeagueMemoryLine", 200, 200, 100, 100, (_, _) => true, [])
        {
            Level = new ServerLevels.Level(200, 200, [], [], [], [], [], [], []),
        });
        groveFixture.Player.Instance!.OpenedWith(new MapDevice.Run("Owner",
            new MapDevice.MapArea(memoryGroveHash, "HarvestLeagueMemoryLine", "The Overgrown Grove", 83) { IsMapArea = true },
            MapMods.None));
        var groveHeader = SacredGrove.HeaderRuleset(groveFixture.Player);
        Assert.NotNull(groveHeader);
        Assert.Equal((byte)105, groveHeader!.Value.Row);

        ushort beachheadHash = AreaTransitionCatalog.HashOf("MapWorldsHarbingerLow")!.Value;
        using var beachheadFixture = new TriggeredSummonTests.Fixture();
        beachheadFixture.Player.Use(new AreaLayout(beachheadHash, "MapWorldsHarbingerLow", 200, 200, 100, 100, (_, _) => true, []));
        beachheadFixture.Player.Instance!.OpenedWith(new MapDevice.Run("Owner",
            new MapDevice.MapArea(beachheadHash, "MapWorldsHarbingerLow", "The Beachhead", 72) { IsMapArea = true },
            new MapMods(new Dictionary<uint, int> { [Stat.MapNumExtraHarbingers] = 5 })));
        Assert.Equal((5, 0), MapHarbinger.Count(beachheadFixture.Player, 72));

        beachheadFixture.Player.Use(new AreaLayout(hubHash, MavenWitnessing.MavenHubAreaId, 200, 200, 100, 100, (_, _) => true, []));
        beachheadFixture.Player.Instance.OpenedWith(new MapDevice.Run("Owner",
            new MapDevice.MapArea(hubHash, MavenWitnessing.MavenHubAreaId, "The Maven's Crucible", 83),
            MapMods.None));
        Assert.Equal((0, 0), MapHarbinger.Count(beachheadFixture.Player, 83));
    }
}
