using System.Buffers.Binary;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class ModHooksAndImprintTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Mod_hooks_and_imprint_wire_serialization_work_end_to_end()
    {
        // 1. Imprint wire component serialization (empty and populated with OriginalItem).
        Assert.Contains("Imprint", Item.Supported);
        var emptyImprint = new Item(0x11223344u, ["Imprint"], 0);
        byte[] emptyPayload = emptyImprint.Payload();
        Assert.Equal(7, emptyPayload.Length);
        Assert.Equal(0, emptyPayload[6]);

        var original = new Item(0x55667788u, ["Stack"], 0) { StackSize = 3 };
        var populatedImprint = new Item(0x11223344u, ["Imprint"], 0) { OriginalItem = original };
        byte[] populatedPayload = populatedImprint.Payload();
        byte[] originalPayload = original.Payload();
        Assert.Equal(7 + originalPayload.Length, populatedPayload.Length);
        Assert.Equal(1, populatedPayload[6]);
        Assert.Equal(originalPayload, populatedPayload[7..]);

        // 2. GameHooks.SkillTypes, GameHooks.Supports, and GameHooks.SkillStats.
        using (var battle = new ArrowRainAndMirageTests.Battle("Fireball"))
        {
            var player = battle.Player;
            var items = Game.ItemsFor(player);
            var multistrike = items.Find("Multistrike Support")!;
            var fireball = items.Find("Fireball")!;
            var fireballGem = ItemCatalog.Create(fireball) with { GemExperience = 0 };
            var multistrikeGem = ItemCatalog.Create(multistrike) with { GemExperience = 0 };

            var robe = ItemCatalog.Create(items.Find("Simple Robe")!) with
            {
                Sockets =
                [
                    new ItemSocket(SocketColour.Blue, fireballGem),
                    new ItemSocket(SocketColour.Red, multistrikeGem),
                ],
                Links = [2],
            };
            var inv = Game.ItemsOf(player);
            foreach (var existing in inv.Items(PlayerInventories.BodyArmour).ToList())
                inv.Remove(PlayerInventories.BodyArmour, existing.Id);
            foreach (var existing in inv.Items(PlayerInventories.Weapon1).ToList())
                inv.Remove(PlayerInventories.Weapon1, existing.Id);
            var host = inv.Add(PlayerInventories.BodyArmour, 0, 0, robe);

            var skill = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
            var baseline = Game.SupportedSkill(player, skill.Id);
            Assert.DoesNotContain(baseline.Supports, s => s.Effect.Id.Contains("Multistrike", StringComparison.Ordinal));

            int multistrikeEffect = items.Gem(multistrike)!.Variant(0).Effect;
            var multistrikeDef = Game.Supports.Of(multistrikeEffect)!;
            int[] requiredTypes = [.. multistrikeDef.Allowed.Where(t => t > 0 && t != 71 && t != 72 && t != 73)];
            using var typesHook = GameHooks.SkillTypes.Add("Game", (_, gem) =>
                gem.TypeHash == fireballGem.TypeHash ? requiredTypes : null);

            var withTypes = Game.SupportedSkill(player, skill.Id);
            Assert.Contains(withTypes.Supports, s => s.Effect.Id.Contains("Multistrike", StringComparison.Ordinal));

            using var supportsHook = GameHooks.Supports.Add("Game", (_, item, resolved) =>
                item.TypeHash == host.Item.TypeHash
                    ? [.. resolved.Select(s => s with { Stats = [.. s.Stats, (Stat.FireDamagePlusPct, 37)] })]
                    : resolved);

            var withSupports = Game.SupportedSkill(player, skill.Id);
            Assert.True(withSupports.Stats.GetValueOrDefault(Stat.FireDamagePlusPct)
                >= withTypes.Stats.GetValueOrDefault(Stat.FireDamagePlusPct) + 37);

            using var statsHook = GameHooks.SkillStats.Add("Game", (_, id, _, _, _, _, _, own) =>
            {
                if (id == skill.Id) own[Stat.BaseCastSpeedPlusPct] = own.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + 25;
            });

            var withSkillStats = Game.SupportedSkill(player, skill.Id);
            Assert.Equal(withSupports.Stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + 25,
                withSkillStats.Stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct));

            // 2b. GameEvents.GemLevelStats, SpellRepeatCount, RequirementAttribute, and Item.LevelRequirementOf parity.
            var skills = Game.SkillsFor(player);
            int baseFire = skills.EffectStats(skill.Effect, 1).FirstOrDefault(kv => kv.Item1 == Stat.FireDamagePlusPct).Item2;
            using (GameEvents.GemLevelStats.Add("Game", (effectId, level, map) =>
            {
                if (effectId == "Fireball" && level == 1) map[Stat.FireDamagePlusPct] = map.GetValueOrDefault(Stat.FireDamagePlusPct) + 41;
            }))
            {
                int boostedFire = skills.EffectStats(skill.Effect, 1).FirstOrDefault(kv => kv.Item1 == Stat.FireDamagePlusPct).Item2;
                Assert.Equal(baseFire + 41, boostedFire);
            }
            Assert.Equal(baseFire, skills.EffectStats(skill.Effect, 1).FirstOrDefault(kv => kv.Item1 == Stat.FireDamagePlusPct).Item2);

            using (GameEvents.SpellRepeatCount.Add("Game", (_, id, effectId, _) => id == skill.Id && effectId == "Fireball" ? 3 : null))
                Assert.Equal(3, Game.SpellRepeats(player, skill.Id, skill.Effect));
            using (GameEvents.SpellRepeatCount.Add("Game", (_, id, _, _) => id == skill.Id ? -5 : null))
                Assert.Equal(0, Game.SpellRepeats(player, skill.Id, skill.Effect));

            Assert.Equal(14, Game.RequirementAttribute(player, Stat.Strength, 14));
            using (GameEvents.RequirementAttribute.Add("Game", (_, attr, _) => attr == Stat.Strength ? 999 : null))
                Assert.Equal(999, Game.RequirementAttribute(player, Stat.Strength, 14));

            var highBody = items.All.First(t => t.Class == "Body Armour" && t.DropLevel >= 40);
            var highBodyItem = ItemCatalog.Create(highBody);
            int savedLevel = player.Pools.Level;
            var prevReqOf = Item.LevelRequirementOf;
            try
            {
                player.Pools = player.Pools with { Level = 1 };
                Assert.NotNull(Game.LevelTooLow(player, PlayerInventories.BodyArmour, highBodyItem));
                Item.LevelRequirementOf = _ => 0;
                Assert.Null(Game.LevelTooLow(player, PlayerInventories.BodyArmour, highBodyItem));
            }
            finally
            {
                Item.LevelRequirementOf = prevReqOf;
                player.Pools = player.Pools with { Level = savedLevel };
            }
        }

        // 3. GameHooks.MapAtlas & GameEvents.AtlasExtraPointsSpent.
        TestEnvironment.OpenOwnSaves("modhooks_atlas");
        string account = "ModHooksAtlas" + Guid.NewGuid().ToString("N")[..10];
        string personalKey = AccountStash.Key(account, "Standard");
        var standard = LeagueCatalog.FromFolder("Leagues").Find("Standard")!;
        var mapArea = new MapDevice.MapArea(0x1234, "MapWorldsStrand", "Strand", 1) { UsesAtlas = true, IsMapArea = true };
        var run = new MapDevice.Run(account, mapArea, MapMods.None) { Atlas = true };
        var req = new AreaStatsRequest(account, "Standard", mapArea.Hash16, run) { Seed = 42 };

        IReadOnlyList<AtlasPassives.Node>? seenNodes = null;
        using var mapHook = GameHooks.MapAtlas.Add("Game", (_, map, nodes, atlas) =>
        {
            if (map.Owner != account) return;
            seenNodes = nodes;
            atlas[Stat.MapItemDropQuantityPlusPct] = atlas.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct) + 33;
        });

        var stats = Game.MapAreaStats(req);
        Assert.NotNull(seenNodes);
        Assert.NotNull(stats);
        Assert.True(stats!.GetValueOrDefault(Stat.MapItemDropQuantityPlusPct) >= 33);

        var playerObj = new Player(new(ushort.MaxValue, "AtlasExpTest", 128, 128, 32, 32, null, []), 0, 1)
        {
            Character = { Account = account, Name = account, League = "Standard", AtlasPassivePoints = 40 },
            LeagueModule = new LeagueRuntime(standard, ServerLeagues.ModulesOf(standard)),
        };

        using var atlasPointsHook = GameEvents.AtlasExtraPointsSpent.Add("Game", (_, preset) => preset switch
        {
            0 => 12,
            2 => 10,
            _ => 0,
        });
        try
        {
            static ushort PointsIn(byte[] slotsMsg) =>
                BinaryPrimitives.ReadUInt16BigEndian(slotsMsg.AsSpan(4, 2));

            Assert.Equal(28, PointsIn(Game.AtlasSlots(playerObj, 0)));
            Assert.Equal(40, PointsIn(Game.AtlasSlots(playerObj, 1)));
            Assert.Equal(30, PointsIn(Game.AtlasSlots(playerObj, 2)));

            // 4. MonsterName, ChestDrops, OwnedKillCountsAsYours, CorpseRaisable, OwnedCosmetics, and OwnedHideouts.
            using (GameEvents.MonsterName.Add("Game", (_, variety, _, _, _, _) => variety == "TestVariety" ? "Custom Boss" : null))
                Assert.Equal("Custom Boss", GameEvents.NameMonster(playerObj, "TestVariety", MonsterRarity.Rare, 70, false, null));
            Assert.Null(GameEvents.NameMonster(playerObj, "TestVariety", MonsterRarity.Rare, 70, false, null));

            var chestDrops = new List<ItemDrops.Drop>();
            string? seenChestKind = null;
            using (GameEvents.ChestDrops.Add("Game", (_, kind, id, list) =>
            {
                seenChestKind = $"{kind}:{id}";
                var baseType = Game.ItemsFor(playerObj).All.First(t => t.Class == "Ring");
                list.Add(new(ItemCatalog.Create(baseType), baseType));
            }))
                GameEvents.RunChestDrops(playerObj, "strongbox", "Metadata/Chests/StrongBoxes/Armourer", chestDrops);
            Assert.Equal("strongbox:Metadata/Chests/StrongBoxes/Armourer", seenChestKind);
            Assert.Single(chestDrops);

            var dummyMonster = new SpawnedMonster("TestBoss", playerObj.Walk, 30, 5, 100) { Rarity = MonsterRarity.Unique };
            Assert.False(GameEvents.RunOwnedKillCountsAsYours(playerObj, dummyMonster));
            using (GameEvents.OwnedKillCountsAsYours.Add("Game", (_, m) => ReferenceEquals(m, dummyMonster)))
                Assert.True(GameEvents.RunOwnedKillCountsAsYours(playerObj, dummyMonster));

            Assert.Null(GameEvents.RunCorpseRaisable(playerObj, dummyMonster, "Spectre"));
            using (GameEvents.CorpseRaisable.Add("Game", (_, m, family) => family == "Spectre" && ReferenceEquals(m, dummyMonster) ? true : null))
                Assert.True(GameEvents.RunCorpseRaisable(playerObj, dummyMonster, "Spectre"));

            var baseRecords = new[]
            {
                new InstanceMicrotransactions.Record(0x1111u, 1),
                new InstanceMicrotransactions.Record(0x2222u, 2),
            };
            using (GameEvents.OwnedCosmetics.Add("Game", (_, list) =>
                [.. list.Where(r => r.Id == 1), new InstanceMicrotransactions.Record(0x1111u, GameEvents.ModCosmeticIds)]))
            {
                var ownedCosmetics = GameEvents.CosmeticsOwnedBy(playerObj, baseRecords);
                Assert.Equal([1u, GameEvents.ModCosmeticIds], ownedCosmetics.Select(r => r.Id).ToArray());
            }
            Assert.Equal(2, GameEvents.CosmeticsOwnedBy(playerObj, baseRecords).Count);

            byte[] hideouts = [1, 2, 5, 9];
            using (GameEvents.OwnedHideouts.Add("Game", (_, rows) => [.. rows.Where(r => r is 1 or 5)]))
                Assert.Equal(new byte[] { 1, 5 }, GameEvents.HideoutsOwnedBy(playerObj, hideouts));
            Assert.Equal(hideouts, GameEvents.HideoutsOwnedBy(playerObj, hideouts));
        }
        finally
        {
            PlayerInventories.Forget(account);
            AccountStash.Forget(personalKey);
        }
    }
}
