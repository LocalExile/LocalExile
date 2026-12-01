using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class CastOnWardBreakTests
{
    internal static void Cast_on_ward_break_is_trigger_only_triggers_on_break_applies_damage_modifier_and_ignores_lethal_break()
    {
        var clock = new TestClock();
        using var f = new TriggeredSummonTests.Fixture(clock);
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        var overrides = new Dictionary<uint, int> { [Stat.BaseWard] = 200 };
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, f.Player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        try
        {
            ushort unlinkedFireball = f.Equip(("Fireball", 1)).Single();
            var baselineShot = Assert.IsType<ProjectileOffense>(Game.CaptureGemProjectile(
                f.Player, f.Session, unlinkedFireball, Game.GemSkillEffects(f.Player).Single(),
                (120, 100), new(0), from: (100, 100)).Payload);
            double baselineAvg = baselineShot.Hit[DamageType.Fire].Average;

            ushort fireball = f.Equip(("Fireball", 1), ("Cast on Ward Break Support", 1))[0];
            var gem = Game.SupportedSkill(f.Player, fireball);
            Assert.Contains("Ward breaks", Game.TriggerOnlyReason(gem)!);
            Assert.Contains("Ward breaks", Game.GemSkillInstanceDisabled(f.Player, gem.Effect, fireball)!);
            Assert.Null(Game.GemSkillInstanceDisabled(f.Player, gem.Effect, fireball, triggered: true));
            Assert.Equal(-30, gem.Stats[Stat.CastOnWardBreakDamagePlusPctFinal]);
            Assert.Equal(0.7, GemSupportDamage.Multipliers(DamageTypeHistory.Fire, gem.Stats.Select(kv => (kv.Key, kv.Value)), new HashSet<int> { 1 }).GeneralOrPhysical, 9);

            Game.RecomputePoolsAndSpeed(f.Player);
            Assert.Equal(200u, f.Player.Pools.Ward);
            Assert.Equal(200u, f.Player.Ward.Current);
            Assert.False(f.Player.Ward.Broken);

            f.Player.IncomingHitRandom = new FixedZeroRandom();
            Game.DamagePlayerHit(f.Player, 200, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 200, 200));
            Assert.True(f.Player.Ward.Broken);
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);

            var proj = Assert.Single(f.Session.Runtime.Projectiles);
            var triggeredShot = Assert.IsType<ProjectileOffense>(proj.Use.Payload);
            Assert.Equal(fireball, triggeredShot.SourceSkill);
            Assert.False(triggeredShot.ClientPredicted);
            Assert.InRange(triggeredShot.Hit[DamageType.Fire].Average, baselineAvg * 0.69, baselineAvg * 0.71);

            // Second hit while Ward is already broken does not trigger again.
            clock.At += 1.2;
            Game.DamagePlayerHit(f.Player, 50, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 50, 50));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Single(f.Session.Runtime.Projectiles);

            // After Ward restores (2s), a lethal hit breaking Ward must not release a trigger.
            clock.At += 2.5;
            Assert.True(Game.TrySyntheticEnemyHit(f.Player, DamageType.Physical, 50000,
                block: false, spell: false, suppress: false, out _));
            Assert.Equal(0u, f.Player.PlayerLife);
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Single(f.Session.Runtime.Projectiles);
        }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }
    }

    internal static void Cast_on_ward_break_scales_cooldown_recovery_with_maximum_ward()
    {
        var clock = new TestClock();
        using var f = new TriggeredSummonTests.Fixture(clock);
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        var overrides = new Dictionary<uint, int> { [Stat.BaseWard] = 50 };
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, f.Player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        try
        {
            f.Equip(("Fireball", 1), ("Cast on Ward Break Support", 1));
            f.Player.IncomingHitRandom = new FixedZeroRandom();
            Game.RecomputePoolsAndSpeed(f.Player);
            Assert.Equal(50u, f.Player.Ward.Maximum);

            // 50 max Ward -> +0% cooldown recovery -> 1.00s cooldown.
            Game.DamagePlayerHit(f.Player, 50, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 50, 50));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Single(f.Session.Runtime.Projectiles);

            f.Player.Ward.Restore();
            clock.At += 0.80;
            Game.DamagePlayerHit(f.Player, 50, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 50, 50));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Single(f.Session.Runtime.Projectiles);

            f.Player.Ward.Restore();
            clock.At += 0.25;
            Game.DamagePlayerHit(f.Player, 50, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 50, 50));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Equal(2, f.Session.Runtime.Projectiles.Count);

            // 2000 max Ward -> +100% cooldown recovery (5% per 100 Ward) -> 0.50s effective cooldown.
            overrides[Stat.BaseWard] = 2000;
            Game.RecomputePoolsAndSpeed(f.Player);
            Assert.Equal(2000u, f.Player.Ward.Maximum);

            clock.At += 2.0;
            Game.DamagePlayerHit(f.Player, 2000, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 2000, 2000));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Equal(3, f.Session.Runtime.Projectiles.Count);

            f.Player.Ward.Restore();
            clock.At += 0.40;
            Game.DamagePlayerHit(f.Player, 2000, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 2000, 2000));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Equal(3, f.Session.Runtime.Projectiles.Count);

            f.Player.Ward.Restore();
            clock.At += 0.15;
            Game.DamagePlayerHit(f.Player, 2000, 0, clock.At, Game.PlayerStatValues(f.Player),
                DamagePacket.Of(DamageType.Physical, 2000, 2000));
            using (Game.ProjectileMutation(f.Player, advance: false))
                Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            f.Session.AdvanceTo(0);
            Assert.Equal(4, f.Session.Runtime.Projectiles.Count);
        }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }
    }

    sealed class FixedZeroRandom : Random
    {
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue) => minValue;
        public override double NextDouble() => 0;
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
