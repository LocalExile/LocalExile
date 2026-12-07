using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

// Bino's Kitchen Knife (Modules/Core/Game/Combat/PoisonSpreadOnKill.cs): its definition has the spread mod, and a kill of
// a poisoned enemy with it worn spreads the strongest stack within 3 metres and starts the wielder's regeneration.
public sealed class BinosKitchenKnifeTests
{
    [Fact]
    public void Spread_preserves_the_lethal_poison_and_does_not_apply_faster_damage_twice()
    {
        var global = new Dictionary<uint, int>
        {
            [Stat.PoisonDurationPlusPct] = 50, [Stat.BaseAllAilmentDurationPlusPct] = 25,
            [Stat.FasterPoisonPct] = 100, [Stat.DamagingAilmentsDealDamagePlusPctFaster] = 50,
        };
        Assert.Equal(3.5, Game.SpreadPoisonSeconds(global.GetValueOrDefault));
        var poison = new MonsterPoisons();
        poison.Add(0, 200, .2);
        poison.Add(0, 10, 4);
        // The stronger stack delivers the fatal damage before expiring inside this tick. The kill callback may
        // run after the tick or a network await; the surviving weak stack must not replace the lethal snapshot.
        Assert.Equal(47, poison.Advance(.75, 1, lifeAtStart: 30));
        poison.ClearAtDeath(.75, poisonDeath: true);
        Assert.True(poison.DiedPoisoned);
        Assert.Equal(200, poison.Strongest(10)!.Value.DamagePerSecond);
        poison.Clear();
        Assert.Null(poison.Strongest(10));
        poison.Add(10, 50, 1);
        poison.RememberDeath(10);
        poison.Add(11, 25, 1);
        Assert.Equal(25, poison.Strongest(11)!.Value.DamagePerSecond);
        poison.RememberDeath(15);
        Assert.Null(poison.Strongest(15));
        var expired = new MonsterPoisons();
        expired.Add(0, 200, .2);
        expired.Advance(.7, 1);
        expired.Clear();
        Assert.Null(expired.Strongest(.7));

        var regen = new SpreadPoisonRegeneration();
        ushort next = 1;
        regen.Grant(0, 2, trackRecovery: true);
        Assert.NotNull(regen.Present(0, true, () => next++));
        regen.Grant(.5, 2, trackRecovery: true);
        Assert.Null(regen.Present(.5, true, () => next++));
        // A small extension is republished at the previous visible deadline instead of allowing an early icon expiry.
        Assert.NotNull(regen.Present(2, true, () => next++));
        Assert.Equal(1000, regen.Recover(3));
        Assert.Equal(0, regen.Recover(3));
        regen.Grant(4, 2, trackRecovery: true);
        Assert.Equal(400, regen.Recover(5));
        Assert.NotNull(regen.Present(5, false, () => next++));
        Assert.Equal(0, regen.Recover(6));
    }

    [Fact]
    public async Task Equipping_binos_spreads_poison_and_grants_player_and_ally_regeneration_on_hit_and_dot_kills()
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var killSub = GameEvents.Kill.Add("Game", Game.SpreadPoisonOnKill);
        fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        try
        {
            var items = Game.ItemsOf(player);
            uint weaponId = items.Items(PlayerInventories.Weapon1).Single().Id;
            var bino = Assert.IsType<Item>(new UniqueCatalog(Program.Items).Create("Bino's Kitchen Knife", new Random(1)));
            items.Change(PlayerInventories.Weapon1, weaponId, _ => bino);

            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Game.RecomputePoolsAndSpeed(player);
            var sources = Game.StatSourceValues(player);
            Assert.Equal(1, sources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyEnemiesOnKill));
            Assert.Equal(1, sources.GetValueOrDefault(Stat.UniqueSpreadPoisonToNearbyAlliesAs200LifeRegenerationPerSecondOnKill));

            var zombie = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!;
            var dyingByHit = new SpawnedMonster("hit victim", new(110, 100, 0), 0, 0, 1000)
                { ObjectId = 901, Hostile = true, NoRewards = true, Variety = zombie, Level = 60, Life = 0, Dead = true };
            dyingByHit.Poisons.Add(clock.At, 150, 4);
            dyingByHit.Poisons.RememberDeath(clock.At);
            player.Area.Monsters[901] = dyingByHit;

            var nearbyEnemy = new SpawnedMonster("nearby enemy", new(120, 100, 0), 0, 0, 5000)
                { ObjectId = 902, Hostile = true, NoRewards = true, Variety = zombie, Level = 60 };
            player.Area.Monsters[902] = nearbyEnemy;

            var farEnemy = new SpawnedMonster("far enemy", new(160, 100, 0), 0, 0, 5000)
                { ObjectId = 903, Hostile = true, NoRewards = true, Variety = zombie, Level = 60 };
            player.Area.Monsters[903] = farEnemy;

            var ally = new SpawnedMonster("nearby ally", new(115, 100, 0), 0, 0, 10000)
                { ObjectId = 904, Hostile = false, NoRewards = true, Variety = zombie, Level = 60, Life = 100 };
            player.Area.Monsters[904] = ally;

            // Hit kill path: poison spreads immediately with buff icon, and player + ally regen are granted before presentation.
            await Game.MonsterKilled(player, 901, dyingByHit, byHit: true);

            Assert.True(nearbyEnemy.Poisons.Poisoned);
            Assert.Equal(150, nearbyEnemy.Poisons.Strongest(clock.At)!.Value.DamagePerSecond);
            Assert.NotNull(nearbyEnemy.Poisons.Buff);
            Assert.Contains(902u, player.Area.ActivePoisonMonsters);
            Assert.False(farEnemy.Poisons.Poisoned);

            Assert.NotNull(Game.SpreadPoisonRegenerationPresentation(player));
            Assert.True(Game.SpreadPoisonRegenerationOf(player).Applied);
            Assert.True(player.Area.Buffs.HasRow(player.Id, SpreadPoisonRegeneration.BuffRow));
            Assert.True(player.Area.Buffs.HasRow(904, SpreadPoisonRegeneration.BuffRow));
            Assert.True(Game.PlayerStatValues(player).GetValueOrDefault(Stat.LifeRecoveryPerMinute) >= SpreadPoisonRegeneration.PerMinute);

            // Poison DoT kill path: TickPoisons -> DotKilled -> MonsterKilled(byHit: false) -> SpreadPoisonOnKill.
            var dotVictim = new SpawnedMonster("dot victim", new(110, 100, 0), 0, 0, 100)
                { ObjectId = 905, Hostile = true, NoRewards = true, Variety = zombie, Level = 60 };
            var peer = new Player(player.Layout, 2, 2) { Instance = player.Instance, PlayerLife = 1000 };
            var proxyStats = new Dictionary<uint, int> { [Stat.BaseChanceToPoisonOnHitPct] = 100 };
            Assert.True(Game.TryPoisonOnHitLocked(player, dotVictim, DamagePacket.Of(DamageType.Physical, 10, 10),
                false, false, proxyStats, null, new(100, 10, 10, 10, 10, 2), clock.At, new Random(1), default,
                out _, out _, playerOwned: false));
            dotVictim.Poisons.Add(clock.At + .1, 250, 2, default, peer);
            dotVictim.LastHitBy = peer;
            player.Area.Monsters[905] = dotVictim;
            player.Area.ActivePoisonMonsters.Add(905);

            var dotSpreadTarget = new SpawnedMonster("dot spread target", new(115, 100, 0), 0, 0, 5000)
                { ObjectId = 906, Hostile = true, NoRewards = true, Variety = zombie, Level = 60 };
            player.Area.Monsters[906] = dotSpreadTarget;

            clock.At += 1.0;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.TickPoisons(player);

            Assert.True(dotVictim.Dead);
            Assert.Equal(0u, dotVictim.Life);
            Assert.Same(player, dotVictim.LastHitBy); // The earlier proxy poison gives its owner the kill.
            Assert.True(dotSpreadTarget.Poisons.Poisoned);
            Assert.Equal(250, dotSpreadTarget.Poisons.Strongest(clock.At)!.Value.DamagePerSecond);
            Assert.NotNull(dotSpreadTarget.Poisons.Buff);

            // Expiry presentation clears both player and ally regeneration buffs cleanly.
            clock.At += 3.0;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.NotNull(Game.SpreadPoisonRegenerationPresentation(player));
            Assert.False(Game.SpreadPoisonRegenerationOf(player).Applied);
            Assert.False(player.Area.Buffs.HasRow(player.Id, SpreadPoisonRegeneration.BuffRow));
            Assert.False(player.Area.Buffs.HasRow(904, SpreadPoisonRegeneration.BuffRow));

            // A departed poisoner still kills the monster, without triggering the runner's Bino's.
            var abandoned = new SpawnedMonster("departed poisoner", new(115, 100, 0), 0, 0, 100)
                { ObjectId = 907, Hostile = true, NoRewards = true, Variety = zombie, Level = 60, LastHitBy = player };
            abandoned.Poisons.Add(clock.At, 250, 2, default, peer);
            player.Area.Monsters[907] = abandoned;
            player.Area.ActivePoisonMonsters.Add(907);
            peer.LeavingArea = true;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.TickPoisons(player);
            Assert.True(abandoned.Dead);
            Assert.Null(abandoned.LastHitBy);
            Assert.False(dotSpreadTarget.Poisons.Poisoned);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}
