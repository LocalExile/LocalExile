using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class CastOnDeathTests
{
    [Fact]
    public async Task Cast_on_death_triggers_spells_and_portal_with_dead_modifiers()
    {
        await Cast_on_death_is_trigger_only_fires_on_death_with_dead_multiplier_zero_cost_and_clean_resurrect();
        await Cast_on_death_triggers_portal_and_applies_dead_aoe_to_area_spell();
    }

    static async Task Cast_on_death_is_trigger_only_fires_on_death_with_dead_multiplier_zero_cost_and_clean_resurrect()
    {
        var clock = new TestClock();
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        var player = battle.Player;
        player.Clock.Start();
        player.IncomingHitRandom = new FixedZeroRandom();

        try
        {
            var unlinkedFireball = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
            var baselineShot = Assert.IsType<ProjectileOffense>(Game.CaptureGemProjectile(
                player, battle.Session, unlinkedFireball.Id, unlinkedFireball,
                (120, 100), new(0), from: (100, 100)).Payload);
            double baselineAvg = baselineShot.Hit[DamageType.Fire].Average;

            var items = Game.ItemsOf(player);
            var weapon = Assert.Single(items.Items(PlayerInventories.Weapon1));
            items.Change(PlayerInventories.Weapon1, weapon.Id, w => w with
            {
                Sockets = [GemSocket("Fireball"), GemSocket("Cast on Death Support", level: 20)],
                Links = [2],
            });

            var fireball = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
            var supported = Game.SupportedSkill(player, fireball.Id);
            Assert.Contains("when you die", Game.TriggerOnlyReason(supported)!);
            Assert.Contains("when you die", Game.GemSkillInstanceDisabled(player, supported.Effect, fireball.Id)!);
            Assert.Null(Game.GemSkillInstanceDisabled(player, supported.Effect, fireball.Id, triggered: true));
            Assert.Equal(152, supported.Stats[Stat.CastOnDeathDamagePlusPctFinalWhileDead]);

            // While alive, Cast on Death's "while Dead" damage multiplier does not apply.
            var aliveShot = Assert.IsType<ProjectileOffense>(Game.CaptureGemProjectile(
                player, battle.Session, fireball.Id, fireball,
                (120, 100), new(0), from: (100, 100)).Payload);
            Assert.Equal(baselineAvg, aliveShot.Hit[DamageType.Fire].Average, 6);

            // Lethal monster hit with 0 Mana still triggers Fireball at 0 cost with 152% more damage while dead.
            player.PlayerMana = 0;
            player.EvasionEntropy = 100;
            var lethalAttack = new MonsterAttack(0, 1, 35, DamagePacket.Of(DamageType.Physical, 5000, 5000));
            Game.MonsterHitOutcome? lethalOutcome;
            using (Game.ProjectileMutation(player, advance: false))
                lethalOutcome = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, lethalAttack, clock.At,
                    (100, 100), (120, 100), checkRange: false);
            Assert.NotNull(lethalOutcome);
            Assert.Equal(0u, lethalOutcome!.Life);
            await Game.PresentMonsterHit(player, 200, lethalOutcome);
            battle.Session.AdvanceTo(0);

            Assert.Equal(0u, player.PlayerLife);
            var proj = Assert.Single(battle.Session.Runtime.Projectiles);
            var deathShot = Assert.IsType<ProjectileOffense>(proj.Use.Payload);
            Assert.Equal(fireball.Id, deathShot.SourceSkill);
            Assert.False(deathShot.ClientPredicted);
            Assert.InRange(deathShot.Hit[DamageType.Fire].Average, baselineAvg * 2.50, baselineAvg * 2.54);

            // Re-notifying the same death epoch must not re-trigger, and Resurrect restores alive state cleanly.
            await Game.PlayerDied(player, "duplicate death notification");
            battle.Session.AdvanceTo(0);
            Assert.Single(battle.Session.Runtime.Projectiles);

            await Game.Resurrect(player, inTown: false);
            Assert.True(player.PlayerLife > 0);
        }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }
    }

    static async Task Cast_on_death_triggers_portal_and_applies_dead_aoe_to_area_spell()
    {
        var clock = new TestClock();
        using var battle = new ArrowRainAndMirageTests.Battle("Portal");
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        var player = battle.Player;
        player.Clock.Start();
        player.IncomingHitRandom = new FixedZeroRandom();

        int portalRequests = 0;
        (int X, int Y) portalAt = default;
        using var portalSub = GameEvents.PortalRequested.Add("Game", (p, x, y, _) =>
        {
            if (ReferenceEquals(p, player))
            {
                portalRequests++;
                portalAt = (x, y);
            }
            return Task.FromResult(true);
        });

        try
        {
            var items = Game.ItemsOf(player);
            var weapon = Assert.Single(items.Items(PlayerInventories.Weapon1));
            items.Change(PlayerInventories.Weapon1, weapon.Id, w => w with
            {
                Sockets = [GemSocket("Portal"), GemSocket("Shock Nova"), GemSocket("Cast on Death Support", level: 20, quality: 20)],
                Links = [3],
            });

            var portal = Game.GemSkillEffects(player).Single(g => g.Name == "Portal");
            var nova = Game.GemSkillEffects(player).Single(g => g.Name == "Shock Nova");
            var portalGem = Game.SupportedSkill(player, portal.Id);
            var novaGem = Game.SupportedSkill(player, nova.Id);
            Assert.Contains("when you die", Game.TriggerOnlyReason(portalGem)!);
            Assert.Null(Game.GemSkillInstanceDisabled(player, portalGem.Effect, portal.Id, triggered: true));

            int aliveAreaInc = Game.SkillAreaStats(player, novaGem.Stats, novaGem.Effect).GetValueOrDefault(SkillArea.Increase);
            var closeTarget = new SpawnedMonster("target", new(105, 100, 0), 0, 0, 100000) { Hostile = true };
            player.Area.Monsters[202] = closeTarget;

            player.PlayerLife = 0;
            player.PlayerMana = 0;
            int deadAreaInc = Game.SkillAreaStats(player, novaGem.Stats, novaGem.Effect).GetValueOrDefault(SkillArea.Increase);
            Assert.Equal(aliveAreaInc + 60, deadAreaInc);

            await Game.PlayerDied(player, "cast on death portal and shock nova");
            await Drain(battle.Session);
            battle.Session.AdvanceTo(ProjectileRuntime.Time(clock.At + 0.25));
            await Drain(battle.Session);

            Assert.Equal(1, portalRequests);
            Assert.Equal((100, 100), portalAt);
            Assert.True(closeTarget.Life < 100000);
        }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }
    }

    static ItemSocket GemSocket(string name, int level = 1, byte quality = 0)
    {
        var gem = Program.Items.FindGem(name)!.Value;
        return new(SocketColour.White, ItemCatalog.Create(gem.Type) with
        {
            GemVariant = gem.Variant.Index,
            GemExperience = level <= 1 ? 0 : Program.Items.Gem(gem.Type)!.ExperienceFor(level),
            Quality = quality,
        });
    }

    static async Task Drain(Game.ProjectileSession session)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
        await done.Task;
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
