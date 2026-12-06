using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

internal static class ScarabEmpowermentAssertions
{
    sealed class SuccessfulRolls : Random { public override int Next(int maxValue) => 0; }

    internal static async Task Verify()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        MapWisps.LoadGameData(); Assert.Equal(3, MapWisps.Kinds.Count);
        var hash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        uint seed = ServerLevels.PlayableSeed("MapWorldsStrand", 505, 83);
        Assert.IsType<ServerLevels.Level>(ServerLevels.For("MapWorldsStrand", seed, 83));
        var layout = AreaLayouts.For(hash, seed);
        var mods = MapMods.None.WithFragmentStat(MapWisps.CountStat, 4000);
        var instance = new InstanceState();
        instance.OpenedWith(new("WispOwner", new(hash, layout.Id, "Strand", 16) { Level = 83 }, mods));
        await using var wire = await ScarabEncounterTests.Wire.Open(instance, layout, seed);
        var player = wire.Player;
        var opening = new MapOpening(player, [], false, new(new(hash, layout.Id, "Strand", 16), mods), "");
        MapWisps.Opening(opening); Assert.Contains(MapWisps.Content, opening.HandledContent);
        Assert.Contains(opening.UnhandledContent, message => message.Contains("replica balance", StringComparison.Ordinal));
        var variety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!;
        var original = Game.MonsterModRolls.Roll(variety, 83, MonsterRarity.Rare, new Random(505));
        Assert.Equal(new[] { 2000, 2000, 2000 }, MapWisps.Amounts(2000, new SuccessfulRolls()));
        Assert.Equal(new[] { 4000, 4000, 4000 }, MapWisps.Amounts(4000, new SuccessfulRolls()));
        var samples = Enumerable.Range(1, 200).Select(pack =>
            (Pack: pack, Mods: MapWisps.Apply(player, variety, original, pack, layout.SpawnX, layout.SpawnY))).ToArray();
        Assert.Contains(samples, s => s.Mods.Effects[Stat.NumberOfWispTypesOnMonster] == 0);
        Assert.Contains(samples, s => s.Mods.Effects[Stat.NumberOfWispTypesOnMonster] > 1);
        foreach (var sample in samples)
        {
            Assert.Contains(MapWisps.Content, sample.Mods.AppliedSources);
            int amount = MapWisps.Kinds.Sum(k => sample.Mods.Effects[k.Amount]);
            Assert.All(MapWisps.Kinds, k => Assert.InRange(sample.Mods.Effects[k.Amount], 0, 4000));
            Assert.Equal(original.Effects[Stat.MonsterDifficultyTankinessPlusPct] + amount / 25,
                sample.Mods.Effects[Stat.MonsterDifficultyTankinessPlusPct]);
            Assert.Equal(original.Effects.MaxLife(1000, 83), sample.Mods.Effects.MaxLife(1000, 83));
            Assert.Same(sample.Mods, MapWisps.Apply(player, variety, sample.Mods, 0, 50, 700));
            var restored = JsonSerializer.Deserialize<MonsterModSet>(JsonSerializer.Serialize(sample.Mods))!;
            Assert.Same(restored, MapWisps.Apply(player, variety, restored, 0, 900, 800));
            Assert.Equal(JsonSerializer.Serialize(sample.Mods.Mods), JsonSerializer.Serialize(
                MapWisps.Apply(player, variety, original, sample.Pack, 500, 600).Mods));
        }
        foreach (var (kind, index) in MapWisps.Kinds.Select((kind, index) => (kind, index)))
        {
            var selected = samples.First(s => s.Mods.Effects[kind.Amount] > 0);
            uint id = await Game.SpawnMonster(player, variety, 83, MonsterRarity.Rare,
                layout.SpawnX + 10 + index * 5, layout.SpawnY, mods: selected.Mods, unrisen: false, alone: false);
            Assert.NotEqual(0u, id);
            var body = player.Area.Monsters[id];
            Assert.Equal(selected.Mods.Effects[kind.Amount], body.Effects[kind.Amount]);
            var visual = player.Area.Buffs.Get(id, kind.Row, id, tag: (ushort)(618 + index));
            Assert.NotNull(visual); Assert.Equal(kind.Visual, visual.Visual);
            if (index == 0)
            {
                Assert.True(body.Mods.Effects.MovementSpeed(100) > original.Effects.MovementSpeed(100));
                Assert.True(Game.LootModifiersOf(player, body).MonsterQuantityFactor > Game.LootModifiersOf(player).MonsterQuantityFactor);
            }
            else if (index == 1)
            {
                Assert.True(body.Effects.AdditionalProjectiles > original.Effects.AdditionalProjectiles);
                Assert.True(body.Effects.AreaScaleFactor > original.Effects.AreaScaleFactor);
                Assert.True(Game.LootModifiersOf(player, body).MonsterIncreasedRarityPct > Game.LootModifiersOf(player).MonsterIncreasedRarityPct);
            }
            else
            {
                Assert.True(body.Effects.CriticalChanceWith(500, 0) > original.Effects.CriticalChanceWith(500, 0));
                body.SetTemporaryStats("forced currency contact", new Dictionary<uint, int>
                    { [Stat.ChanceToDropCurrencyPerItemPermyriadFromAzmeriDust] = 10000 });
                var roll = new DropRoll(player, new(variety.Id, variety.Name, 83, MonsterRarity.Rare, 100, 100) { ObjectId = id });
                MapWisps.Drops(roll);
                var scroll = Program.Items.Find("Metadata/Items/Currency/CurrencyIdentification")!;
                var source = new ItemDrops.Drop(ItemCatalog.Create(scroll), scroll);
                var currency = roll.Changed([source], new Random(505)).ToArray();
                Assert.Equal(2, currency.Length); Assert.Equal(source, currency[0]);
                Assert.Equal("StackableCurrency", currency[1].Type.Class);
            }
            var saved = Assert.Single(SavedMonster.Save([body], Game.AreaTime(player)));
            var at = body.Walk.Position(Game.AreaTime(player));
            player.Area.Monsters.Remove(id);
            uint restoredId = await Game.RestoreMonster(player, variety, saved);
            var restoredBody = player.Area.Monsters[restoredId];
            Assert.Equal(selected.Mods.Effects[kind.Amount], restoredBody.Effects[kind.Amount]);
            Assert.Equal(at, restoredBody.Walk.Position(Game.AreaTime(player)));
            uint revived = await Game.ReviveMonster(player, variety, 83, MonsterRarity.Rare, at, body.Mods, MonsterModSet.None);
            var revivedMods = player.Area.Monsters[revived].Mods;
            Assert.Equal(body.Mods.Mods.Select(m => m.Hash), revivedMods.Mods.Select(m => m.Hash));
            foreach (uint key in new[] { kind.Amount, Stat.NumberOfWispTypesOnMonster, Stat.MonsterDifficultyTankinessPlusPct,
                Stat.BaseMovementVelocityPlusPct, Stat.AttackAndCastSpeedPlusPct, Stat.BaseSkillAreaOfEffectPlusPct, Stat.CriticalStrikeChancePlusPct })
                Assert.Equal(body.Mods.Effects[key], revivedMods.Effects[key]);
        }
        var unempowered = samples.First(s => s.Mods.Effects[Stat.NumberOfWispTypesOnMonster] == 0).Mods;
        uint risen = await Game.ReviveMonster(player, variety, 83, MonsterRarity.Rare,
            (layout.SpawnX, layout.SpawnY), unempowered, MonsterModSet.None);
        Assert.Equal(0, player.Area.Monsters[risen].Effects[Stat.NumberOfWispTypesOnMonster]);

        var buried = Game.Monsters.Find("Metadata/Monsters/SandSpitterEmerge/SandSpitterEmergeStandard")!;
        Assert.Equal(EmergeKind.Buried, Game.Emerges.Kind(buried));
        var vivid = MapWisps.Kinds[0];
        var vividRoll = samples.First(s => s.Mods.Effects[vivid.Amount] > 0).Mods;
        var now = Game.AreaTime(player);
        uint buriedId = await Game.SpawnMonster(player, buried, 83, MonsterRarity.Rare,
            layout.SpawnX + 40, layout.SpawnY, mods: vividRoll, unrisen: true);
        var dormant = player.Area.DormantMonsters[buriedId];
        Game.Emerges.RiseLocked(player, dormant.Walk.Position(now), now, out _);
        Assert.Same(dormant, player.Area.Monsters[buriedId]);
        Assert.Equal(vivid.Visual, player.Area.Buffs.Get(buriedId, vivid.Row, buriedId, tag: 618)?.Visual);

        var immune = original with { Effects = original.Effects.Combine(new Dictionary<uint, int> { [Stat.CannotHaveAzmeriDust] = 1 }) };
        Assert.Same(immune, MapWisps.Apply(player, variety, immune, 505, 100, 100));
    }
}
