using System.Collections;
using System.Reflection;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

internal static class ScarabTempestAssertions
{
    internal static async Task Verify()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        using var sources = GameEvents.PlayerStatSources.Add("Game", Game.PlayerDebuffStats);
        MapTempests.LoadGameData();
        Assert.Null(MapTempests.ForArea(fixture.Player));
        Assert.True(MapEnemyAuras.Enabled(MapMods.None.WithFragmentStat(Stat.MapPlayerBaseAuraSkillsAffectingAlliesAlsoAffectEnemies, 1)));
        Assert.False(MapEnemyAuras.Enabled(MapMods.None)); Assert.Null(MapEnemyAuras.ForArea(fixture.Player));
        static Task Tick(Player player) => Assert.IsType<Func<Player, double, Task>>(MapTempests.ForArea(player))(player, 0);
        var playerBuff = Assert.IsType<MapTempests.Definition>(MapTempests.PlayerBuff);
        var monsterBuff = Assert.IsType<MapTempests.Definition>(MapTempests.MonsterBuff);
        Assert.Equal(100, playerBuff.Stats[Stat.BaseItemFoundRarityPlusPct]);
        Assert.Equal(0, playerBuff.Stats[Stat.BaseItemFoundQuantityPlusPct]);
        Assert.Equal(10000, monsterBuff.Stats[Stat.FromLeagueItemQuantityPlusPctPermyriad]);
        Assert.Equal(1000, monsterBuff.Stats[Stat.MonsterDifficultyTankinessPlusPct]);
        var initial = MapTempests.Values(playerBuff, 0, true);
        Assert.Equal(.67, IncomingResourceDefences.FinalTakenFactor(key => initial.GetValueOrDefault(key)), 6);
        Assert.All(MapTempests.Values(monsterBuff, MapTempests.BuffSeconds, false), value => Assert.Equal(0, value.Value));
        var hash = AreaTransitionCatalog.HashOf("MapWorldsStrand")!.Value;
        uint seed = ServerLevels.PlayableSeed("MapWorldsStrand", 505, 83);
        Assert.IsType<ServerLevels.Level>(ServerLevels.For("MapWorldsStrand", seed, 83));
        var layout = AreaLayouts.For(hash, seed);
        Assert.NotNull(layout.Walkable);
        var mods = MapMods.None.WithFragmentStat(Stat.MapTempestUberRadiatingWeight, 1);
        var instance = new InstanceState();
        instance.OpenedWith(new("TempestOwner", new(hash, "MapWorldsStrand", "Strand", 16) { Level = 83 }, mods));
        await using var owner = await ScarabEncounterTests.Wire.Open(instance, layout, seed);
        await using var peer = await ScarabEncounterTests.Wire.Open(instance, layout, seed);
        owner.Player.Walk.Teleport(layout.SpawnX, layout.SpawnY, 0);
        peer.Player.Walk.Teleport(layout.SpawnX, layout.SpawnY, 0);
        var opening = new MapOpening(owner.Player, [], false, new(new(hash, layout.Id, "Strand", 16), mods), "");
        MapTempests.Opening(opening); Assert.Contains(MapTempests.Content, opening.HandledContent);
        Assert.Contains(opening.UnhandledContent, message => message.Contains("replica calibration", StringComparison.Ordinal));
        using var cleanup = MapTempests.CleanupOnUnload();
        await Tick(owner.Player);
        await Tick(peer.Player);
        object FieldFor(InstanceState target) => ((IEnumerable)typeof(MapTempests)
            .GetField("Fields", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Cast<object>()
            .Where(pair => ReferenceEquals(pair.GetType().GetProperty("Key")!.GetValue(pair), target))
            .Select(pair => pair.GetType().GetProperty("Value")!.GetValue(pair)!).Single();
        object field = FieldFor(instance);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        JsonElement Storms() => JsonSerializer.SerializeToElement(field.GetType().GetField("storms", flags)!.GetValue(field));
        async Task Step(double now) => await (Task)field.GetType().GetMethod("Step")!.Invoke(field, [owner.Player, now])!;
        void StopNewStorms() => field.GetType().GetField("next", flags)!.SetValue(field, double.PositiveInfinity);
        Assert.Empty(Storms().EnumerateArray()); // The wire fixture deliberately stops its clock, so public ticks are paused.
        await Step(0);
        var currentStorms = Storms();
        var storm = Assert.Single(currentStorms.EnumerateArray());
        int x = storm.GetProperty("X").GetInt32(), y = storm.GetProperty("Y").GetInt32();
        Assert.True(layout.WalkableFor(x, y, 1));
        owner.Player.Walk.Teleport(x, y, 0); peer.Player.Walk.Teleport(x, y, 0);
        var monster = new SpawnedMonster("Tempest target", new(x, y, 0), 100, 3, 10000) { Hostile = true };
        owner.Player.Area.Monsters[700] = monster;
        double baselineQuantity = Game.LootModifiersOf(owner.Player, monster).MonsterQuantityFactor;
        StopNewStorms();
        await Step(2.1);
        Assert.Empty(Storms().EnumerateArray());
        Assert.True(Game.HasPlayerDebuff(owner.Player, playerBuff.Row));
        Assert.True(Game.HasPlayerDebuff(peer.Player, playerBuff.Row));
        Assert.Equal(1000, monster.Effects[Stat.MonsterDifficultyTankinessPlusPct]);
        Assert.Equal(10000, monster.Effects[Stat.FromLeagueItemQuantityPlusPctPermyriad]);
        Assert.Equal(baselineQuantity * 2, Game.LootModifiersOf(owner.Player, monster).MonsterQuantityFactor, 6);
        Assert.Equal(100, Game.CharacterPlayerStats(owner.Player).GetValueOrDefault(Stat.BaseItemFoundRarityPlusPct));
        await Step(12.1);
        Assert.Equal(500, monster.Effects[Stat.MonsterDifficultyTankinessPlusPct]);
        Assert.Equal(50, Game.CharacterPlayerStats(peer.Player).GetValueOrDefault(Stat.BaseItemFoundRarityPlusPct));
        await MapTempests.Leaving(owner.Player);
        Assert.False(Game.HasPlayerDebuff(owner.Player, playerBuff.Row));
        peer.Player.PlayerLife = 0;
        await Step(12.4);
        Assert.False(Game.HasPlayerDebuff(peer.Player, playerBuff.Row));
        await Step(22.2);
        Assert.DoesNotContain(MapTempests.Content, monster.TemporaryStats.Keys);
        Assert.Equal(0, monster.Effects[Stat.MonsterDifficultyTankinessPlusPct]);
        Assert.False(owner.Player.Area.Buffs.HasRow(700, monsterBuff.Row));
        Assert.Equal("1", instance.ContentState[MapTempests.StateKey]);
        owner.Player.PlayerLife = peer.Player.PlayerLife = 1000;
        await Tick(owner.Player);
        field.GetType().GetField("next", flags)!.SetValue(field, 0d);
        await Step(24);
        var second = Assert.Single(Storms().EnumerateArray());
        x = second.GetProperty("X").GetInt32(); y = second.GetProperty("Y").GetInt32();
        owner.Player.Walk.Teleport(x, y, 0); peer.Player.Walk.Teleport(x, y, 0); monster.Walk.Teleport(x, y, 0);
        owner.Player.Area.Grid.Set(new(700), (x, y));
        StopNewStorms(); await Step(26.1);
        Assert.True(Game.HasPlayerDebuff(owner.Player, playerBuff.Row));
        Assert.Contains(MapTempests.Content, monster.TemporaryStats.Keys);
        var activeArea = owner.Player.Area;
        activeArea.Driven = true;
        try
        {
            cleanup.Dispose();
            // A reload on the host thread must leave active combat state to the owning frame.
            Assert.Contains(MapTempests.Content, monster.TemporaryStats.Keys);
            Assert.True(Game.HasPlayerDebuff(owner.Player, playerBuff.Row));
            activeArea.Step(1, 26.2);
        }
        finally { activeArea.Driven = false; }
        Assert.False(Game.HasPlayerDebuff(owner.Player, playerBuff.Row));
        Assert.False(Game.HasPlayerDebuff(peer.Player, playerBuff.Row));
        Assert.DoesNotContain(MapTempests.Content, monster.TemporaryStats.Keys);
        Assert.False(owner.Player.Area.Buffs.HasRow(700, monsterBuff.Row));

        var emptyInstance = new InstanceState();
        emptyInstance.OpenedWith(new("EmptyTempest", new(hash, layout.Id, "Strand", 16), mods));
        await using var departing = await ScarabEncounterTests.Wire.Open(emptyInstance, layout, seed);
        await Tick(departing.Player);
        var emptyField = FieldFor(emptyInstance);
        // This walkable cell on Strand seed 505 has no valid placement in batch 16, but batch 17 reaches ground.
        Assert.True(layout.WalkableFor(1744, 2136, 2));
        departing.Player.Walk.Teleport(1744, 2136, 0);
        emptyInstance.ContentState[MapTempests.StateKey] = "16";
        await (Task)emptyField.GetType().GetMethod("Step")!.Invoke(emptyField, [departing.Player, 0d])!;
        Assert.Empty(JsonSerializer.SerializeToElement(emptyField.GetType().GetField("storms", flags)!.GetValue(emptyField)).EnumerateArray());
        await (Task)emptyField.GetType().GetMethod("Step")!.Invoke(emptyField, [departing.Player, MapTempests.Interval])!;
        var pending = JsonSerializer.SerializeToElement(emptyField.GetType().GetField("storms", flags)!.GetValue(emptyField));
        uint pendingId = Assert.Single(pending.EnumerateArray()).GetProperty("Id").GetUInt32();
        Assert.True(departing.Player.Area.Objects.Has(pendingId));
        await MapTempests.Leaving(departing.Player);
        cleanup.Dispose();
        Assert.False(departing.Player.Area.Objects.Has(pendingId));

        var blockedInstance = new InstanceState();
        blockedInstance.OpenedWith(new("BlockedTempest", new(hash, layout.Id, "Strand", 16), mods));
        await using var blocked = await ScarabEncounterTests.Wire.Open(blockedInstance, layout, seed);
        await Tick(blocked.Player);
        var blockedField = FieldFor(blockedInstance);
        var sendGate = Program.SendGates.GetValue(blocked.Player.Connection.Session.Ciphers, _ => new(1, 1));
        Task pendingBirth = Task.CompletedTask;
        uint reservedId = 0;
        await sendGate.WaitAsync();
        try
        {
            pendingBirth = (Task)blockedField.GetType().GetMethod("Step")!.Invoke(blockedField, [blocked.Player, 0d])!;
            Assert.False(pendingBirth.IsCompleted);
            var reserved = JsonSerializer.SerializeToElement(blockedField.GetType().GetField("storms", flags)!.GetValue(blockedField));
            reservedId = Assert.Single(reserved.EnumerateArray()).GetProperty("Id").GetUInt32();
            cleanup.Dispose();
        }
        finally { sendGate.Release(); }
        await pendingBirth;
        Assert.False(blocked.Player.Area.Objects.Has(reservedId));
        Assert.Empty(JsonSerializer.SerializeToElement(blockedField.GetType().GetField("storms", flags)!.GetValue(blockedField)).EnumerateArray());
    }
}
