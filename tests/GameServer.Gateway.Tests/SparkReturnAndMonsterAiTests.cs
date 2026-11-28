using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class SparkReturnAndMonsterAiTests : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");

    public SparkReturnAndMonsterAiTests()
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }

    public void Dispose()
    {
        lifetime.Stop(ex => throw ex);
        Game.CombatLifetime = previousLifetime;
        if (previousLogic is not null) Program.SetGameLogic(previousLogic);
    }

    sealed class SparkArena : IProjectileWorld
    {
        public List<ProjectileActor> Targets = [];
        public List<(ProjectileEvent Event, int Phase, double Speed, double Remaining)> Events = [];
        public IReadOnlyList<ProjectileActor> Actors(long from, long until) => Targets;
        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) => null;
        public ProjectileHitResult Hit(ProjectileDamage damage) => ProjectileHitResult.Hit;
        public void Publish(ProjectileEvent value) =>
            Events.Add((value, value.Projectile.Phase, value.Projectile.Speed, value.Projectile.Remaining));
    }

    [Fact]
    public async Task Spark_return_wander_monster_ai_cadence_and_coop_minion_broadcast()
    {
        VerifyReturningSparkWandersTowardCaster();
        VerifyMonsterAiContinuesAfterSwingOrInterruption();
        VerifyPeerPlanMonsterAiSkipsOwnersAlliedMinions();
        await VerifyMinionSwingAndConvocationTeleportWorldIds();
    }

    static void VerifyReturningSparkWandersTowardCaster()
    {
        var world = new SparkArena();
        world.Targets.Add(new(new(10, 0), 2, _ => new(15, 0), 2));
        var runtime = new ProjectileRuntime(world);
        var legs = new SparkLegs(5310, 0, 0x1000u, 4.0, 0, 40.0);
        var profile = new ProjectileProfile("spark")
        {
            Speed = 40.0,
            Range = 150,
            Radius = 2,
            LegLeash = 150,
            Returns = true,
            ReturnOnDistance = false,
            StopOnEnemy = false,
            PierceAllOnReturn = true,
            ExcludeTurnaroundTarget = true,
            ReturnSpeedMultiplier = 1.5,
            Legs = _ => legs,
        };
        var use = new ProjectileUse(profile, new(1), new(1), 1, new(0, 0), new(40, 0))
        {
            ReturnPoint = new(0, 0),
        };

        runtime.Release(use);
        for (int step = 1; step <= 40; step++)
            runtime.AdvanceTo(ProjectileRuntime.Time(step * 0.05));

        var returnRedirects = world.Events
            .Where(e => e.Event.Kind == ProjectileEventKind.Redirect && e.Phase == 1)
            .ToList();
        Assert.True(returnRedirects.Count >= 2, $"Expected returning Spark to continue across multiple wander legs, saw {returnRedirects.Count} redirects.");
        Assert.All(returnRedirects, e =>
        {
            Assert.InRange(e.Speed, 0.8 * 40.0 * 1.5 - 1e-3, 1.2 * 40.0 * 1.5 + 1e-3);
            Assert.InRange(e.Remaining, 1.0, 27.0);
        });
    }

    static void VerifyMonsterAiContinuesAfterSwingOrInterruption()
    {
        var melee = new MonsterAttack(0x4000, 0.5, 12, DamagePacket.Empty);
        var ranged = new MonsterAttack(0x4002, 0.5, 40, DamagePacket.Empty) { Ranged = true };
        var longBuff = new MonsterAttack(0x4001, 0.5, 40, DamagePacket.Empty) { Ranged = true };
        var shortSpecial = new MonsterAttack(0x4003, 0.5, 40, DamagePacket.Empty) { Ranged = true };

        // When all kit skills are on cooldown, FallbackCore chooses the soonest-ready skill rather than kit[0].
        var cooldownOnly = new SpawnedMonster("CooldownBoss", new PlayerWalk(105, 100, 8), 60, 2, 100)
        {
            Kit = [new(10, longBuff, 8.0), new(11, shortSpecial, 2.0)],
            Attack = longBuff,
            Aggro = true,
        };
        BossKits.Consume(cooldownOnly, longBuff, 1.0);
        BossKits.Consume(cooldownOnly, shortSpecial, 1.0);
        Assert.Equal(shortSpecial.SkillId, BossKits.Choose(cooldownOnly, 2.0, 10)?.SkillId);

        // When LOS blocks a kit monster's ranged shot in reach of its melee skill, PlanMonsterAi switches to melee,
        // runs lockstep arrived swing + Consume once, and recovers cleanly if a queued walk-up swing is interrupted.
        var layout = new AreaLayout(1, "arena", 300, 300, 100, 100, (_, _) => true, [])
        {
            Sight = (x, _) => x == 103 ? 0 : 1,
        };
        var player = new Player(layout, 1, 1)
        {
            Id = 0x1000,
            Pools = new(1, 1000, 100, 2, 0),
            PlayerLife = 500,
            Connection = { PlayerSent = true, LockstepClient = true },
        };
        var monster = new SpawnedMonster("Hybrid", new PlayerWalk(106, 100, 8), 60, 2, 100)
        {
            Kit = [new(12, ranged, 0), new(13, melee, 0)],
            Attack = ranged,
            Aggro = true,
        };
        player.Area.Monsters[0x3001] = monster;
        var cadence = new MonsterAiCadence();

        var chasePlan = Game.PlanMonsterAi(player, cadence, now: 1.0);
        Assert.Equal(melee.SkillId, monster.Attack?.SkillId);
        var (_, _, chaseAction, _, _) = Assert.Single(chasePlan.Chases);

        Game.PlaceLockstepChase(player, monster, chaseAction, at: 1.0);
        Assert.NotNull(monster.ClientSwingAt);

        var arrivedPlan = Game.PlanMonsterAi(player, cadence, now: 1.1);
        Assert.Null(monster.ClientSwingAt);
        var arrived = Assert.Single(arrivedPlan.ArrivedSwings);
        Assert.True(cadence.SwingPending(monster));

        cadence.CompleteSwing(monster, arrived.Action);
        monster.SwingGeneration = null;
        Assert.False(cadence.SwingPending(monster));

        // Interrupt a later lockstep walk-up swing by advancing ActionGeneration (e.g. flinch/reorder) and verify
        // the next AI pass clears stale ClientSwingAt and schedules another attack once BusyUntil expires.
        monster.ClientSwingAt = 2.0;
        monster.ClientSwingAction = monster.ActionGeneration;
        monster.ActionGeneration++;
        cadence.BeginSwing(monster, monster.ActionGeneration);
        cadence.ClearPendingSwing(monster);

        var followUpPlan = Game.PlanMonsterAi(player, cadence, now: Math.Max(2.5, monster.BusyUntil + 0.5));
        Assert.Null(monster.ClientSwingAt);
        Assert.Single(followUpPlan.Chases);
    }

    static void VerifyPeerPlanMonsterAiSkipsOwnersAlliedMinions()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        using var ownerWire = new PartyFollowerTests.Wire();
        using var peerWire = new PartyFollowerTests.Wire();
        var instance = new InstanceState();
        var owner = runtime.PlayerOf(instance, ownerWire, "Owner", peer: 0x20000010);
        var peer = runtime.PlayerOf(instance, peerWire, "Peer", peer: 0x20000011);

        owner.AiEnabled = true;
        peer.AiEnabled = true;

        // Owner's Elemental Relic-style minion (AlliedMinion + OwnerId = owner.Id, not an OwnedFighter).
        const uint relicId = 0x3051;
        var relic = new SpawnedMonster("ElementalRelic", owner.NewMonsterWalk(relicId, 104, 100, 38, 1, false), 150, 2, 1000)
        {
            Hostile = false,
            Aggro = true,
            AlliedMinion = true,
            OwnerId = owner.Id,
            Attack = new MonsterAttack(0x0102, 0.5, 4, DamagePacket.Of(DamageType.Fire, 10, 10)),
        };
        owner.Area.Monsters[relicId] = relic;
        owner.Minions.Add(new(relicId, relic, "SummonElementalRelic", "Fire") { Fights = true, Until = double.PositiveInfinity });

        // Without enemies, peer still must not drive owner's minion.
        var peerPlan = Game.PlanMonsterAi(peer, new MonsterAiCadence(), 1.0);
        Assert.DoesNotContain(peerPlan.Moves, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan.MoveLegs, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan.Chases, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan.MinionSwings, s => s.Id == relicId);

        // With a hostile monster near the relic, owner plans minion swing while peer still skips it completely.
        const uint enemyId = 0x3052;
        var enemy = new SpawnedMonster("Enemy", owner.NewMonsterWalk(enemyId, 106, 100, 20, 1, false), 60, 2, 1000)
        {
            Hostile = true,
            Aggro = true,
        };
        owner.Area.Monsters[enemyId] = enemy;

        var ownerPlan = Game.PlanMonsterAi(owner, new MonsterAiCadence(), 1.5);
        Assert.Contains(ownerPlan.MinionSwings, s => s.Id == relicId);

        var peerPlan2 = Game.PlanMonsterAi(peer, new MonsterAiCadence(), 1.6);
        Assert.DoesNotContain(peerPlan2.Moves, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan2.MoveLegs, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan2.Chases, m => m.Id == relicId);
        Assert.DoesNotContain(peerPlan2.MinionSwings, s => s.Id == relicId);
    }

    static async Task VerifyMinionSwingAndConvocationTeleportWorldIds()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var owner = fixture.Player;

        const uint minionId = 0x3061, enemyId = 0x3062;
        var minion = new SpawnedMonster("Minion", owner.NewMonsterWalk(minionId, 102, 100, 38, 1, false), 100, 2, 500)
        {
            Hostile = false,
            Aggro = true,
            AlliedMinion = true,
            OwnerId = owner.Id,
            Attack = new MonsterAttack(0x0102, 1.0, 5, DamagePacket.Of(DamageType.Physical, 10, 10)),
        };
        var enemy = new SpawnedMonster("Target", owner.NewMonsterWalk(enemyId, 105, 100, 20, 1, false), 60, 2, 500)
        {
            Hostile = true,
            Aggro = true,
        };
        owner.Area.Monsters[minionId] = minion;
        owner.Area.Monsters[enemyId] = enemy;
        owner.Minions.Add(new(minionId, minion, "RaiseZombie", "Zombie") { Fights = true, Until = double.PositiveInfinity });

        // Convocation teleport output must carry WorldId so PublishMinionOutcomes routes via SendWorldRecord.
        Game.RecallMinionsLocked(owner, new Game.SupportedGem(0, 1, 0, [], new Dictionary<uint, int>()), 1.0);
        var recallTeleport = Assert.Single(owner.Minions.OutputQueue, o => o.Log == "Convocation recall");
        Assert.Equal(minionId, recallTeleport.WorldId);
        owner.Minions.OutputQueue.Clear();

        // Real summon path must assign OwnerId = owner.Id so peers' PlanMonsterAi skips it and JoinArea finds MinionOrigins.
        ushort relicSource = fixture.Equip(("Summon Holy Relic", 20)).Single();
        uint relicId = await Game.SummonFighter(owner, relicSource, Game.SummonData.Find("SummonHolyRelic")!, (104, 100));
        Assert.NotEqual(0u, relicId);
        Assert.Equal(owner.Id, owner.Area.Monsters[relicId].OwnerId);
        Assert.True(owner.MinionOrigins.ContainsKey(relicId));

        // MinionSwing sends 0x01ab ActionStartedNow via SendWorldRecord (attack becomes Started).
        owner.Connection.LockstepClient = false;
        var attack = new PlayerMinions.Attack(minionId, minion, (102, 100), enemyId, enemy, (105, 100), 0.0);
        owner.Minions.Attacks[minionId] = attack;
        await Game.MinionSwing(owner, attack);

        Assert.True(attack.Started);
    }
}
