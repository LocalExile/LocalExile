using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Atlas;

namespace GameServer.Gateway.Tests;

/// <summary>The Atlas's completed maps (21-hideouts.md §4): the nodes from AtlasNode.dat and the S→C 0x1a3 / 0x1a4 messages.</summary>
public sealed class AtlasProgressTests
{
    static AtlasProgress.Node Chateau => AtlasProgress.Find("Chateau")!;

    static MapDevice.Run MapRun(int tier, ItemRarity rarity, bool corrupted = false) =>
        new("Tester", new MapDevice.MapArea(Chateau.Hash16, Chateau.Id, Chateau.Name, tier),
            new MapMods(new Dictionary<uint, int>()) { MapRarity = rarity, Corrupted = corrupted });

    [Fact]
    public void A_regular_completion_leaves_the_bonus_available_and_a_second_bonus_cannot_award_twice()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var data = Program.WorldOf(player).AccountData;

        // T1-5: Magic+, T6-10: Rare+, T11-16: Rare+Corrupted, Unique: always, Tier 0 / T17: false.
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(1, ItemRarity.Normal)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(1, ItemRarity.Magic)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(5, ItemRarity.Normal)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(5, ItemRarity.Magic)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(5, ItemRarity.Rare)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(6, ItemRarity.Magic)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(6, ItemRarity.Rare)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(10, ItemRarity.Magic)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(10, ItemRarity.Rare)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(11, ItemRarity.Rare)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(11, ItemRarity.Magic, corrupted: true)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(11, ItemRarity.Rare, corrupted: true)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(16, ItemRarity.Rare)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(16, ItemRarity.Rare, corrupted: true)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(1, ItemRarity.Unique)));
        Assert.True(AtlasProgress.MeetsBonusObjective(MapRun(16, ItemRarity.Unique)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(0, ItemRarity.Rare, corrupted: true)));
        Assert.False(AtlasProgress.MeetsBonusObjective(MapRun(17, ItemRarity.Rare, corrupted: true)));

        // A non-unique map below the node's natural tier earns no bonus; unique maps and maps at the tier do.
        var strand = AtlasProgress.Find("MapWorldsStrand")!;
        int natural = Game.MapDevices.Atlas!.ByHash16(strand.Hash16)!.Tier;
        Assert.True(strand.IsNormalMap && natural > 1);
        MapDevice.Run StrandRun(int tier, ItemRarity rarity) =>
            new("Tester", new MapDevice.MapArea(strand.Hash16, strand.Id, strand.Name, tier),
                new MapMods(new Dictionary<uint, int>()) { MapRarity = rarity, Corrupted = true });
        Assert.False(AtlasProgress.MeetsBonusObjective(StrandRun(natural - 1, ItemRarity.Rare), strand));
        Assert.True(AtlasProgress.MeetsBonusObjective(StrandRun(natural, ItemRarity.Rare), strand));
        Assert.True(AtlasProgress.MeetsBonusObjective(StrandRun(natural - 1, ItemRarity.Unique), strand));

        Assert.True(AtlasProgress.Complete(data, [Chateau]));
        Assert.Contains(Chateau.Id, AtlasProgress.Completed(data));
        Assert.Empty(AtlasProgress.BonusCompleted(data));

        Assert.True(AtlasProgress.CompleteBonus(data, [Chateau]));
        Assert.False(AtlasProgress.CompleteBonus(data, [Chateau]));
        Assert.Single(AtlasProgress.BonusCompleted(data));

        // Standard catch-up: only on a permanent league, and only once a Voidstone was acquired; completion only.
        Assert.True(StandardCatchUp.IsPermanent("Standard"));
        Assert.False(StandardCatchUp.IsPermanent("Allflame"));
        var atlas = Game.MapDevices.Atlas!;
        var lowest = AtlasProgress.Maps.First(n => n.IsNormalMap && !n.RequiresSpecificItem && atlas.ByHash16(n.Hash16) is { Tier: 1 });
        Assert.False(StandardCatchUp.Apply(player, data, strand));
        Assert.DoesNotContain(lowest.Id, AtlasProgress.Completed(data));
        StandardCatchUp.Latch(player);
        Assert.True(StandardCatchUp.Apply(player, data, strand));
        Assert.Contains(lowest.Id, AtlasProgress.Completed(data));
        var above = AtlasProgress.Maps.First(n => n.IsNormalMap && !n.RequiresSpecificItem && atlas.ByHash16(n.Hash16) is { } l && l.Tier > natural);
        Assert.DoesNotContain(above.Id, AtlasProgress.Completed(data));
        Assert.Single(AtlasProgress.BonusCompleted(data));
    }

    [Fact]
    public void Old_completion_credit_is_preserved_and_a_new_qualified_map_earns_the_next_point()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var data = Program.WorldOf(player).AccountData;
        var next = AtlasProgress.Find("Alleyways")!;
        data.Change("completed", _ => Chateau.Id);
        player.Character.AtlasPassivePoints = 1;

        Assert.Contains(Chateau.Id, AtlasProgress.BonusCompleted(data));
        Assert.True(AtlasProgress.Complete(data, [next]));
        Assert.Single(AtlasProgress.BonusCompleted(data));
        Assert.False(AtlasProgress.CompleteBonus(data, [Chateau]));
        Assert.True(AtlasProgress.CompleteBonus(data, [next]));
        Assert.Equal(2, AtlasProgress.BonusCompleted(data).Count);
    }

    [Fact]
    public void MessagesCarryTheNodesRowMasksAndHash()
    {
        var alleyways = AtlasProgress.Find("Alleyways")!;
        byte[] split = AtlasProgress.FullMessage(
            new HashSet<string> { Chateau.Id, alleyways.Id },
            new HashSet<string> { Chateau.Id });
        Assert.Equal(7 + 2 * 22, split.Length);
        Assert.Equal(new byte[] { 0x01, 0xa3, 0, 0, 0, 0x03, 0 }, split[..7]);
        // First mask (+0xd030) has both completed maps; second mask (+0xd070) has only bonus-completed Chateau.
        Assert.NotEqual(0, split[7 + Chateau.Row / 8] & (1 << (Chateau.Row & 7)));
        Assert.NotEqual(0, split[7 + alleyways.Row / 8] & (1 << (alleyways.Row & 7)));
        Assert.NotEqual(0, split[7 + 22 + Chateau.Row / 8] & (1 << (Chateau.Row & 7)));
        Assert.Equal(0, split[7 + 22 + alleyways.Row / 8] & (1 << (alleyways.Row & 7)));
        Assert.All(AtlasProgress.FullMessage(new HashSet<string>(), new HashSet<string>())[7..], b => Assert.Equal(0, b));
        Assert.Equal(new byte[] { 0x01, 0xa4, 0x9a, 0x23, 0, 0, 0x02 }, AtlasProgress.NodeMessage(Chateau));
        Assert.Equal(new byte[] { 0x01, 0xa4, 0x9a, 0x23, 0, 0, 0x00 }, AtlasProgress.NodeMessage(Chateau, bonus: false));
        byte[] empty = AtlasProgress.EmptyMessage();
        Assert.Equal(split.Length, empty.Length);
        Assert.Equal(split[..7], empty[..7]);
        Assert.All(empty[7..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void AnAdjacentCompletionOrSocketedVoidstoneRevealsTheCornerWithoutBonusCredit()
    {
        // Primordial Pool can be completed without its bonus (for example, on an uncorrupted red map).
        var approach = AtlasProgress.Find("MapWorldsPrimordialPool")!;
        byte[] packet = AtlasProgress.FullMessage(new HashSet<string> { approach.Id }, new HashSet<string>());
        static bool Revealed(byte[] message, int row) => (message[7 + row / 8] & (1 << (row % 8))) != 0;

        Assert.True(Revealed(packet, 137)); // Tangled Watchstone slot, the entrance to Eater and Exarch.
        Assert.False(Revealed(packet, 136));
        Assert.False(Revealed(packet, 138));
        Assert.False(Revealed(packet, 139));
        Assert.False(Revealed(packet, 151)); // The bosses have not been defeated.
        Assert.False(Revealed(packet, 152));
        Assert.All(packet[(7 + 22)..], b => Assert.Equal(0, b));

        // The Originator's Voidstone does not require completing either of its socket node's neighbours.
        var noCompletions = new HashSet<string>();
        byte[] socketed = AtlasProgress.FullMessage(noCompletions, noCompletions,
            AtlasProgress.VoidstoneMask(new HashSet<int> { 3 }));
        Assert.True(Revealed(socketed, 136));
        Assert.False(Revealed(socketed, 137));
        Assert.False(Revealed(socketed, 138));
        Assert.False(Revealed(socketed, 139));
        Assert.All(socketed[(7 + 22)..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void Multi_boss_maps_require_all_final_bosses_and_lookup_by_area()
    {
        AtlasProgress.LoadAtlasProgressData();

        var arcade = AtlasProgress.OfArea("MapWorldsArcade")!;
        Assert.Equal("Arcade", arcade.Name);
        Assert.Contains("Metadata/Monsters/Guardians/MapGuardianBossFire", arcade.FinalBosses);
        Assert.Contains("Metadata/Monsters/Guardians/MapGuardianBossLightning", arcade.FinalBosses);

        var desertSpring = AtlasProgress.OfArea("MapWorldsDesertSpring")!;
        Assert.DoesNotContain("Metadata/Monsters/Shakari/ShakariMap", desertSpring.FinalBosses);
        Assert.Contains("Metadata/Monsters/Shakari/Shakari2Map", desertSpring.FinalBosses);

        using var fixture = new TriggeredSummonTests.Fixture();
        var area = fixture.Player.Area;
        var fireVariety = Game.Monsters.Find("Metadata/Monsters/Guardians/MapGuardianBossFire")!;
        var lightVariety = Game.Monsters.Find("Metadata/Monsters/Guardians/MapGuardianBossLightning")!;
        var fireBoss = new SpawnedMonster(fireVariety.Name, new(50, 50, 1), 1000, 5, 100)
            { Variety = fireVariety, ObjectId = 0x8000010, Life = 0, Dead = true };
        var lightBoss = new SpawnedMonster(lightVariety.Name, new(50, 50, 1), 1000, 5, 100)
            { Variety = lightVariety, ObjectId = 0x8000011, Life = 100, Dead = false };
        area.Monsters[fireBoss.ObjectId] = fireBoss;
        area.Monsters[lightBoss.ObjectId] = lightBoss;

        Assert.False(AtlasProgress.CompletesMap(arcade, Game.ModMonster(fireBoss, (50, 50)), area));
        lightBoss.Life = 0;
        lightBoss.Dead = true;
        Assert.True(AtlasProgress.CompletesMap(arcade, Game.ModMonster(lightBoss, (50, 50)), area));
    }

    [Fact]
    public async Task Atlas_sharing_trade_revision_and_monster_kits_work()
    {
        await AssertAtlasSharingAndMigrationAsync();
        await CosmeticsSocialAndLoginTests.AssertOneSidedPlayerTradeAcceptsInitialRevisionOneAsync();
        AssertOrdinaryMonsterCorpseDetonationKits();
        AssertKamikazeMonsterDeathExplosionSpecs();
    }

    static async Task AssertAtlasSharingAndMigrationAsync()
    {
        TestEnvironment.OpenOwnSaves("atlas-account-share");
        try
        {
            using var runtime = new PartyFollowerTests.Runtime();
            var store = new GameServer.Storage.SqliteAccountStore(Saves.Db);
            var acc = new GameServer.Core.Accounts.Account(Guid.NewGuid(), "SharedAtlasAcc", "", "", DateTimeOffset.UtcNow);
            store.AddAccount(acc);
            var now = DateTimeOffset.UtcNow;
            store.AddCharacter(new(Guid.NewGuid(), acc.Id, "AtlasHeroA", GameServer.Core.Accounts.CharacterClass.Witch, 90, "Standard", "2_11_endgame_town", now, now));
            store.AddCharacter(new(Guid.NewGuid(), acc.Id, "AtlasHeroB", GameServer.Core.Accounts.CharacterClass.Ranger, 85, "Standard", "2_11_endgame_town", now, now));
            store.AddCharacter(new(Guid.NewGuid(), acc.Id, "AtlasHeroSsf", GameServer.Core.Accounts.CharacterClass.Shadow, 85, "SSF Standard", "2_11_endgame_town", now, now));

            var layout = new AreaLayout(0x235c, "1_1_town", 300, 300, 100, 100, null, []);
            Player MakePlayer(string name, string league, bool ssf = false)
            {
                var p = new Player(layout, 1, 1)
                {
                    Character = { Account = acc.Name, Name = name, League = league, Ssf = ssf },
                    PlayerLife = 1000,
                };
                p.Connection.PlayerSent = true;
                return p;
            }

            var heroA = MakePlayer("AtlasHeroA", "Standard");
            var heroB = MakePlayer("AtlasHeroB", "Standard");
            var heroSsf = MakePlayer("AtlasHeroSsf", "SSF Standard", ssf: true);

            // Hero A earns maps, allocates an Atlas passive node, renames preset 0, adds respec points, and selects a layout.
            var dataA = Program.WorldOf(heroA).AccountData;
            AtlasProgress.Complete(dataA, [Chateau]);
            AtlasProgress.CompleteBonus(dataA, [Chateau]);
            Assert.Equal(1, AtlasModule.ApplyBonusPoints(heroA, dataA));
            ushort firstNode = Game.AtlasPassiveNodes.Links[AtlasPassives.StartGraphId].First();
            await AtlasFeature.ChangeAtlasPassive(heroA, 0, firstNode, allocate: true);
            await AtlasFeature.RenameAtlasPreset(heroA, (0, "MappingTree"));
            Game.SetAtlasRespecPoints(heroA, 3);
            var chosenLayout = Game.MapDevices.Atlas!.Layouts.First(l => l.Id != Game.MapDevices.Atlas.Default?.Id);
            Game.SetSelectedAtlasLayout(heroA, chosenLayout.Id);

            // Hero B (same account & Standard league) sees the exact same Atlas maps, passives, name, respec points, and layout.
            Game.LoadProgress(heroB, 0);
            _ = AtlasFeature.Restore(heroB).ToList();
            var dataB = Program.WorldOf(heroB).AccountData;
            Assert.Contains(Chateau.Id, AtlasProgress.Completed(dataB));
            Assert.Contains(Chateau.Id, AtlasProgress.BonusCompleted(dataB));
            Assert.Equal((ushort)1, heroB.Character.AtlasPassivePoints);
            Assert.Contains(firstNode, heroB.Character.AtlasPassives[0]);
            Assert.Equal("MappingTree", Game.AtlasTreeNames(heroB)[0]);
            Assert.Equal((ushort)3, Game.AtlasRespecPoints(heroB));
            Assert.Equal(chosenLayout.Id, Game.SelectedAtlasLayout(heroB));

            // Offline owner map-device lookup resolves CharacterSaves.AccountOf -> shared account Atlas passives.
            var mapRun = new MapDevice.Run("AtlasHeroB", new MapDevice.MapArea(Chateau.Hash16, Chateau.Id, Chateau.Name, 5), MapMods.None);
            var mapStats = Game.MapAreaStats(new("AtlasHeroB", "Standard", Chateau.Hash16, mapRun))!;
            var nodeObj = Game.AtlasPassiveNodes.Find(firstNode)!;
            if (nodeObj.Stats.Count > 0)
                Assert.True(mapStats.GetValueOrDefault(nodeObj.Stats[0].Key) >= nodeObj.Stats[0].Value);

            // Same account in SSF Standard sees a completely isolated Atlas.
            Game.LoadProgress(heroSsf, 0);
            var dataSsf = Program.WorldOf(heroSsf).AccountData;
            Assert.Empty(AtlasProgress.Completed(dataSsf));
            Assert.Equal((ushort)0, heroSsf.Character.AtlasPassivePoints);
            Assert.Empty(heroSsf.Character.AtlasPassives[0]);
            Assert.Equal("", Game.AtlasTreeNames(heroSsf)[0]);
            Assert.Equal((ushort)0, Game.AtlasRespecPoints(heroSsf));

            // Legacy per-character save data migrates idempotently onto the shared account+league Atlas.
            var accMig = new GameServer.Core.Accounts.Account(Guid.NewGuid(), "LegacyAtlasAcc", "", "", DateTimeOffset.UtcNow);
            store.AddAccount(accMig);
            store.AddCharacter(new(Guid.NewGuid(), accMig.Id, "LegacyMain", GameServer.Core.Accounts.CharacterClass.Templar, 92, "Standard", "2_11_endgame_town", now, now));
            store.AddCharacter(new(Guid.NewGuid(), accMig.Id, "FreshAlt", GameServer.Core.Accounts.CharacterClass.Marauder, 70, "Standard", "2_11_endgame_town", now, now));

            var alleyways = AtlasProgress.Find("Alleyways")!;
            CharacterSaves.ChangeModuleData("LegacyMain", "completed", _ => alleyways.Id);
            CharacterSaves.SetAtlasPassives("LegacyMain", [[firstNode], [], []], 5);
            CharacterSaves.ChangeModuleData("LegacyMain", Game.AtlasRespecKey, _ => "4");
            CharacterSaves.ChangeModuleData("LegacyMain", Game.AtlasTreeNameKey(0), _ => "LegacyMainTree");

            var alt = new Player(layout, 1, 1) { Character = { Account = accMig.Name, Name = "FreshAlt", League = "Standard" }, PlayerLife = 1000 };
            Game.LoadProgress(alt, 0);
            Assert.Contains(alleyways.Id, AtlasProgress.Completed(Program.WorldOf(alt).AccountData));
            Assert.Contains(alleyways.Id, AtlasProgress.BonusCompleted(Program.WorldOf(alt).AccountData));
            Assert.Contains(firstNode, alt.Character.AtlasPassives[0]);
            Assert.Equal((ushort)5, alt.Character.AtlasPassivePoints);
            Assert.Equal((ushort)4, Game.AtlasRespecPoints(alt));
            Assert.Equal("LegacyMainTree", Game.AtlasTreeNames(alt)[0]);
            // Running migration again must not double-count legacy respec points.
            Game.EnsureAccountAtlasMigrated(alt);
            Assert.Equal((ushort)4, Game.AtlasRespecPoints(alt));
        }
        finally
        {
            AccountStash.Forget(AccountStash.Key("SharedAtlasAcc", "Standard"));
            AccountStash.Forget(AccountStash.Key("SharedAtlasAcc", "SSF Standard"));
            AccountStash.Forget(AccountStash.Key("LegacyAtlasAcc", "Standard"));
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    static void AssertOrdinaryMonsterCorpseDetonationKits()
    {
        using var f = new TriggeredSummonTests.Fixture();

        // Multi-skill caster with corpse detonation: AxisExperimenter
        var exp = Game.Monsters.Find("Metadata/Monsters/Axis/AxisExperimenter")!;
        Assert.True(exp.Supported);
        var (expKit, _, _) = MonsterKits.ForOrdinary(f.Player, exp, 75, exp.GrantedEffects![0], MonsterModEffects.None);
        var expDd = Assert.Single(expKit, k => k.Attack.Use is { Shape: MonsterSkillShape.Corpse, OnCorpse: true });
        Assert.True(expDd.CooldownSeconds >= 3.0);
        Assert.False(expDd.Attack.Damage.IsZero);

        // Single-effect corpse totem: MapAffixTotemMonsterDetonateDead
        var totem = Game.Monsters.Find("Metadata/Monsters/Totems/MapAffixTotemMonsterDetonateDead")!;
        Assert.True(totem.Supported);
        var (totemKit, _, _) = MonsterKits.ForOrdinary(f.Player, totem, 75, totem.GrantedEffects![0], MonsterModEffects.None);
        var totemDd = Assert.Single(totemKit);
        Assert.Equal(MonsterSkillShape.Corpse, totemDd.Attack.Use?.Shape);
        Assert.True(totemDd.Attack.Use?.OnCorpse);
        Assert.False(totemDd.Attack.Damage.IsZero);

        // Minion-raising corpse skills (NecromancerRaiseZombie / NecromancerReviveSkeleton) must NOT become Corpse-hit skills.
        var necro = Game.Monsters.Find("Metadata/Monsters/Necromancer/Necromancer")!;
        Assert.True(necro.Supported);
        var necroTemplate = MonsterKits.TemplateFor(f.Player, necro, 70);
        Assert.DoesNotContain(necroTemplate.BaseKit, k => k.Attack.Use?.Shape == MonsterSkillShape.Corpse);
    }

    static void AssertKamikazeMonsterDeathExplosionSpecs()
    {
        using var f = new TriggeredSummonTests.Fixture();

        foreach (string path in new[]
        {
            "Metadata/Monsters/Bandits/BanditMeleeKamikaze",
            "Metadata/Monsters/Spawn/SpawnKamikaze",
        })
        {
            var variety = Game.Monsters.Find(path)!;
            Assert.True(variety.Supported, path);
            var template = MonsterKits.TemplateFor(f.Player, variety, 70);
            var spec = Assert.Single(template.DeathSkills);
            Assert.Equal(100, spec.ChancePct);
            Assert.True(spec.AreaRadius >= 10, path);
            Assert.False(spec.BaseAttack.Damage.IsZero, path);
            Assert.True(spec.BaseAttack.Secondary, path);
            Assert.DoesNotContain(template.BaseKit, k =>
                (Game.SkillsFor(f.Player).EffectId(k.Effect) ?? "").Contains("SuicideExplosion", StringComparison.Ordinal));
        }
    }
}
