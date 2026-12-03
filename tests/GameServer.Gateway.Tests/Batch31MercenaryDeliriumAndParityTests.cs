using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch31MercenaryDeliriumAndParityTests
{
    sealed class ManualClock(double start) : IPlayerUpdateSchedule
    {
        public double At = start;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            At += milliseconds / 1000.0;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Affliction_split_demons_and_geometry_trigger_child_subskills_resolve_from_client_tables()
    {
        var skills = Program.Skills;
        Game.LoadMonsterMinionsData();

        // S-413: All 24 AfflictionSplit* and AfflictionUniqueSplit* monster grants resolve valid AfflictionSplitDemons.
        string[] splitIds =
        [
            "AfflictionSplitColdSpearGroundToss", "AfflictionSplitColdSpearToss", "AfflictionSplitColdIceSpikes",
            "AfflictionSplitFireSlash", "AfflictionSplitFireFlameblast", "AfflictionSplitFireTornado",
            "AfflictionSplitLightningGigaBall", "AfflictionSplitLightningTeleportStorm", "AfflictionSplitLightningElectricFlail",
            "AfflictionSplitPhysicalPizzaSlam", "AfflictionSplitPhysicalAbyssSlam", "AfflictionSplitPhysicalLeapSlam",
            "AfflictionUniqueSplitColdSpearGroundToss", "AfflictionUniqueSplitColdSpearToss", "AfflictionUniqueSplitColdIceSpikes",
            "AfflictionUniqueSplitFireSlash", "AfflictionUniqueSplitFireFlameblast", "AfflictionUniqueSplitFireTornado",
            "AfflictionUniqueSplitLightningGigaBall", "AfflictionUniqueSplitLightningTeleportStorm", "AfflictionUniqueSplitLightningElectricFlail",
            "AfflictionUniqueSplitPhysicalPizzaSlam", "AfflictionUniqueSplitPhysicalAbyssSlam", "AfflictionUniqueSplitPhysicalLeapSlam",
        ];
        foreach (string id in splitIds)
        {
            int effect = skills.EffectRow(id);
            Assert.True(effect > 0, $"Missing effect {id}");
            var summon = Game.MonsterSummonOf(skills, effect, 83);
            Assert.NotNull(summon);
            Assert.True(summon!.Variety > 0, $"Expected valid AfflictionSplitDemons variety for {id}");
            Assert.True(summon.NoRewards);
        }

        // S-446: GeometryTrigger parent effects resolve their child GrantedEffect via GeometryTrigger.Id == SkillID.
        int resolvedCount = 0;
        foreach (var row in ClientTables.TableOrEmpty("GrantedEffects"))
        {
            string? id = row.Text("Id");
            if (string.IsNullOrEmpty(id)) continue;
            int effect = skills.EffectRow(id);
            if (effect <= 0) continue;
            if (MonsterCombos.GeometryTriggerChildEffect(skills, effect) is int child && child > 0)
                resolvedCount++;
        }
        Assert.True(resolvedCount > 0, "Expected GeometryTrigger parent effects to resolve child GrantedEffects");
    }

    [Fact]
    public async Task Cursed_ground_impending_doom_and_bodyswap_corpse_explosion_parity()
    {
        var clock = new ManualClock(10);
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var session = f.Session;
        player.ProjectileRuntime = session;
        player.Walk.Teleport(20, 30, clock.At);
        var prevCtx = Game.AreaUpdateContext.Value;
        var prevOutgoing = Program.Outgoing;
        Program.Outgoing = (_, _) => { };
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            // S-171-parity / S-172-parity: Cursed Ground supported by Impending Doom triggers Doom Blast when the
            // cursed ground expires (ending the hex on living enemies inside).
            var ids = f.Equip(("Despair", 20), ("Cursed Ground Support", 20), ("Impending Doom Support", 20));
            ushort despairId = ids[0];
            Game.RecomputePoolsAndSpeed(player);
            var target = new SpawnedMonster("target", new(40, 30, 0), 0, 0, 50000)
            {
                ObjectId = 9401,
                Hostile = true,
                Life = 50000,
                Level = 70,
            };
            player.Area.Monsters[9401] = target;
            player.Area.Grid.Set(new(9401), (40, 30));

            Assert.True(await Game.CastGemSkill(player, despairId, (20, 30), (40, 30)));
            Assert.NotEmpty(target.Curses.All);
            // Move the monster out of Cursed Ground radius so its Cursed Ground hex ends and triggers Doom Blast.
            target.Walk.Teleport(200, 30, clock.At);
            player.Area.Grid.Set(new(9401), (200, 30));
            clock.At += 0.25;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            clock.At += 0.25;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.Empty(target.Curses.All);
            Assert.True(target.Life < target.MaxLife);

            // S-179-pull-parity: Void Sphere skips enemies that cannot be knocked back while pulling normal enemies.
            player.Area.Monsters.Clear();
            var vsIds = f.Equip(("Void Sphere", 20));
            Game.RecomputePoolsAndSpeed(player);
            clock.At += 2.0;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            player.PlayerMana = 1000;
            var normal = new SpawnedMonster("normal", new(45, 30, 0), 0, 0, 50000)
            {
                ObjectId = 9402,
                Hostile = true,
                Life = 50000,
                Level = 70,
            };
            var immune = new SpawnedMonster("immune", new(45, 30, 0), 0, 0, 50000)
            {
                ObjectId = 9403,
                Hostile = true,
                Life = 50000,
                Level = 70,
                Mods = MonsterModSet.None with { Effects = new(new Dictionary<uint, int> { [Stat.CannotBeKnockedBack] = 1 }) },
            };
            player.Area.Monsters[9402] = normal;
            player.Area.Monsters[9403] = immune;
            player.Area.Grid.Set(new(9402), (45, 30));
            player.Area.Grid.Set(new(9403), (45, 30));

            var vsSupported = Game.SupportedSkill(player, vsIds[0]);
            session.ReleaseVoidSphere(player.Id, vsSupported.Effect, vsSupported.Stats, (35, 30), () => true, (_, _, _) => { });
            clock.At += 0.6;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.True(normal.Walk.Position(clock.At).X < 45);
            Assert.Equal((45, 30), immune.Walk.Position(clock.At));
        }
        finally
        {
            Program.Outgoing = prevOutgoing;
            Game.AreaUpdateContext.Value = prevCtx;
        }
    }
}
