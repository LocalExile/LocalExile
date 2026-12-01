using GameServer.Core.Projectiles;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class CastWhenStunnedTests
{
    [Fact]
    public async Task Cast_when_stunned_and_cast_on_ward_break_supports_work_end_to_end()
    {
        await Cast_when_stunned_triggers_linked_spell_via_monster_hit_and_blocked_stun_while_recovering();
        await Cast_when_stunned_respects_100ms_cooldown_across_rapid_stunning_hits();
        CastOnWardBreakTests.Cast_on_ward_break_is_trigger_only_triggers_on_break_applies_damage_modifier_and_ignores_lethal_break();
        CastOnWardBreakTests.Cast_on_ward_break_scales_cooldown_recovery_with_maximum_ward();
    }

    static async Task Cast_when_stunned_triggers_linked_spell_via_monster_hit_and_blocked_stun_while_recovering()
    {
        var clock = new TestClock();
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball", "Cast when Stunned Support");
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        var player = battle.Player;
        player.Clock.Start();
        player.IncomingHitRandom = new FixedZeroRandom();

        try
        {
            var fireballGem = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
            var supported = Game.SupportedSkill(player, fireballGem.Id);
            Assert.Contains("stunned", Game.TriggerOnlyReason(supported)!);
            Assert.Contains("stunned", Game.GemSkillInstanceDisabled(player, supported.Effect, fireballGem.Id)!);
            Assert.Null(Game.GemSkillInstanceDisabled(player, supported.Effect, fireballGem.Id, triggered: true));

            // Below 20% stun-chance threshold (50 damage vs 1000 max life = 10% -> 0%): does not stun or trigger.
            player.EvasionEntropy = 100;
            var weakAttack = new MonsterAttack(0, 1, 35, DamagePacket.Of(DamageType.Physical, 50, 50));
            Game.MonsterHitOutcome? weakOutcome;
            using (Game.ProjectileMutation(player, advance: false))
                weakOutcome = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, weakAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            Assert.NotNull(weakOutcome);
            await Game.PresentMonsterHit(player, 200, weakOutcome!);
            battle.Session.AdvanceTo(0);
            Assert.Empty(battle.Session.Runtime.Projectiles);

            // Hit above stun threshold (600 damage vs 1000 max life = 120% -> guaranteed stun): PresentMonsterHit drains trigger.
            clock.At += 1.0;
            player.EvasionEntropy = 100;
            var stunAttack = new MonsterAttack(0, 1, 35, DamagePacket.Of(DamageType.Physical, 600, 600));
            Game.MonsterHitOutcome? stunOutcome;
            using (Game.ProjectileMutation(player, advance: false))
                stunOutcome = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, stunAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            Assert.NotNull(stunOutcome);
            await Game.PresentMonsterHit(player, 200, stunOutcome!);
            battle.Session.AdvanceTo(0);

            Assert.True(player.HitRecovery.Active(clock.At));
            var first = Assert.IsType<ProjectileOffense>(Assert.Single(battle.Session.Runtime.Projectiles).Use.Payload);
            Assert.Equal(fireballGem.Id, first.SourceSkill);
            Assert.False(first.ClientPredicted);

            // Blocked stunning hit while still in stun recovery still triggers Cast when Stunned.
            clock.At += 0.15;
            Assert.True(player.HitRecovery.Active(clock.At));
            player.EvasionEntropy = 100;
            player.Pools = player.Pools with { BlockChance = 100 };
            Game.MonsterHitOutcome? blockedStunOutcome;
            using (Game.ProjectileMutation(player, advance: false))
                blockedStunOutcome = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, stunAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            Assert.True(blockedStunOutcome?.Blocked);
            await Game.PresentMonsterHit(player, 200, blockedStunOutcome!);
            battle.Session.AdvanceTo(0);

            Assert.Equal(2, battle.Session.Runtime.Projectiles.Count);
        }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }
    }

    static async Task Cast_when_stunned_respects_100ms_cooldown_across_rapid_stunning_hits()
    {
        var clock = new TestClock();
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball", "Cast when Stunned Support");
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        var player = battle.Player;
        player.Clock.Start();
        player.IncomingHitRandom = new FixedZeroRandom();

        try
        {
            var stunAttack = new MonsterAttack(0, 1, 35, DamagePacket.Of(DamageType.Physical, 600, 600));
            player.EvasionEntropy = 100;
            Game.MonsterHitOutcome? firstHit;
            using (Game.ProjectileMutation(player, advance: false))
                firstHit = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, stunAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            await Game.PresentMonsterHit(player, 200, firstHit!);
            battle.Session.AdvanceTo(0);
            Assert.Single(battle.Session.Runtime.Projectiles);

            // 50ms later (< 100ms cooldown): blocked stun does not trigger.
            clock.At += 0.05;
            player.EvasionEntropy = 100;
            player.Pools = player.Pools with { BlockChance = 100 };
            Game.MonsterHitOutcome? withinCooldownHit;
            using (Game.ProjectileMutation(player, advance: false))
                withinCooldownHit = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, stunAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            await Game.PresentMonsterHit(player, 200, withinCooldownHit!);
            battle.Session.AdvanceTo(0);
            Assert.Single(battle.Session.Runtime.Projectiles);

            // 60ms later (110ms total >= 100ms cooldown): blocked stun triggers again.
            clock.At += 0.06;
            player.EvasionEntropy = 100;
            Game.MonsterHitOutcome? afterCooldownHit;
            using (Game.ProjectileMutation(player, advance: false))
                afterCooldownHit = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, stunAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            await Game.PresentMonsterHit(player, 200, afterCooldownHit!);
            battle.Session.AdvanceTo(0);
            Assert.Equal(2, battle.Session.Runtime.Projectiles.Count);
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
