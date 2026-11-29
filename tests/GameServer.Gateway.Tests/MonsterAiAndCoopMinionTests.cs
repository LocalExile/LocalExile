using System.Net;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class MonsterAiAndCoopMinionTests : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");

    public MonsterAiAndCoopMinionTests()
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

    [Fact]
    public async Task Monster_ai_kit_interrupted_swing_recovery_and_coop_minion_broadcast()
    {
        await VerifyMonsterAiContinuesAfterSwingOrSendFailureAsync();
        VerifyPeerPlanMonsterAiSkipsOwnersAlliedMinions();
        await VerifyCoopMinionSwingAndConvocationTeleportBroadcastAsync();
    }

    static async Task VerifyMonsterAiContinuesAfterSwingOrSendFailureAsync()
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
        // runs lockstep arrived swing + Consume once, and SendMonsterAiPlan recovers pending swings if an order send
        // fails between PlanMonsterAi reservation and swing task start.
        var layout = new AreaLayout(1, "arena", 300, 300, 100, 100, (_, _) => true, [])
        {
            Sight = (x, _) => x == 103 ? 0 : 1,
        };
        using var initialWire = new PartyFollowerTests.Wire();
        var player = new Player(layout, 1, 1)
        {
            Id = 0x1000,
            Pools = new(1, 1000, 100, 2, 0),
            PlayerLife = 500,
            Connection = { PlayerSent = true, LockstepClient = true, Session = new("ai-recovery", initialWire.Stream, initialWire.Ciphers) },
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

        // Simulate an order-send failure inside SendMonsterAiPlan after PlanMonsterAi reserves a swing and before
        // MonsterAiActions starts the swing task (no manual ClearPendingSwing call).
        player.Connection.LockstepClient = false;
        var distantChaser = new SpawnedMonster("Chaser", new PlayerWalk(120, 100, 8), 60, 2, 100)
        {
            Attack = melee,
            Aggro = true,
        };
        player.Area.Monsters[0x3002] = distantChaser;

        double interruptAt = Math.Max(2.0, monster.BusyUntil + 0.2);
        var interruptedPlan = Game.PlanMonsterAi(player, cadence, interruptAt);
        Assert.Contains(interruptedPlan.Swings, s => s.Id == 0x3001u);
        Assert.NotEmpty(interruptedPlan.Chases);
        Assert.True(cadence.SwingPending(monster));
        Assert.NotNull(monster.SwingGeneration);

        initialWire.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => Game.SendMonsterAiPlan(player, cadence, interruptedPlan));

        Assert.False(cadence.SwingPending(monster));
        Assert.Null(monster.SwingGeneration);

        using var recoveredWire = new PartyFollowerTests.Wire();
        player.Connection.Session = new("ai-recovered", recoveredWire.Stream, recoveredWire.Ciphers);
        double retryAt = Math.Max(interruptAt + 1.0, monster.BusyUntil + 0.5);
        var followUpPlan = Game.PlanMonsterAi(player, cadence, retryAt);
        Assert.Null(monster.ClientSwingAt);
        Assert.Contains(followUpPlan.Swings, s => s.Id == 0x3001u);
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

    sealed class FixedSchedule(double now) : IPlayerUpdateSchedule
    {
        public double Now(Player player) => now;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    sealed class ObserverWire : IAsyncDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly TcpClient writer = new();
        readonly TcpClient reader;
        readonly ConnectionCiphers decrypt = new(new byte[64], isClient: true);
        readonly MemoryStream captured = new();
        readonly Task drain;
        public readonly ConnectionCiphers Ciphers = new(new byte[64], isClient: false);
        public NetworkStream Stream => writer.GetStream();

        public ObserverWire()
        {
            listener.Start();
            var accepting = listener.AcceptTcpClientAsync();
            writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            reader = accepting.GetAwaiter().GetResult();
            drain = Task.Run(async () =>
            {
                byte[] buf = new byte[4096];
                try
                {
                    int n;
                    while ((n = await reader.GetStream().ReadAsync(buf)) > 0)
                    {
                        decrypt.Receive.Process(buf.AsSpan(0, n));
                        lock (captured) captured.Write(buf, 0, n);
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            });
        }

        public async Task<byte[]> FinishAsync()
        {
            try { writer.Client.Shutdown(SocketShutdown.Send); } catch { }
            await drain;
            lock (captured) return captured.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            writer.Dispose();
            await drain;
            reader.Dispose();
            listener.Stop();
        }
    }

    static async Task VerifyCoopMinionSwingAndConvocationTeleportBroadcastAsync()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        await using var observerWire = new ObserverWire();
        var owner = fixture.Player;
        owner.AiEnabled = true;
        owner.Connection.LockstepClient = false;

        var observer = new Player(owner.Layout, 1, 2)
        {
            Id = 0x20000022,
            Character = { Name = "CoopObserver" },
            Instance = owner.Instance,
            PlayerLife = 1000,
            AiEnabled = true,
            Connection =
            {
                PlayerSent = true,
                LockstepClient = false,
                Session = new("coop-observer", observerWire.Stream, observerWire.Ciphers),
            },
        };

        var previousContext = Game.AreaUpdateContext.Value;
        var previousOwner = GameArea.Own(owner.Area);
        owner.Instance.AddPlayer(owner);
        owner.Instance.AddPlayer(observer);
        Program.InGame.TryAdd(owner, 0);
        Program.InGame.TryAdd(observer, 0);
        try
        {
            Game.AreaUpdateContext.Value = new(fixture.Lifetime, new FixedSchedule(2.0));
            double frameSeconds = Program.FrameMs / 1000d;
            await Program.BeginWorldFrames(owner, frameSeconds);
            await Program.BeginWorldFrames(observer, frameSeconds);

            // Real summon path must assign OwnerId = owner.Id so peers' PlanMonsterAi skips it and JoinArea finds MinionOrigins.
            ushort relicSource = fixture.Equip(("Summon Holy Relic", 20)).Single();

            uint relicId = await Game.SummonFighter(owner, relicSource, Game.SummonData.Find("SummonHolyRelic")!, (104, 100));
            Assert.NotEqual(0u, relicId);
            var relic = owner.Area.Monsters[relicId];
            Assert.Equal(owner.Id, relic.OwnerId);
            Assert.True(owner.MinionOrigins.ContainsKey(relicId));

            ushort convocationSource = fixture.Equip(("Convocation", 20)).Single();
            var convocationGem = Game.SupportedSkill(owner, convocationSource);

            const uint fighterId = 0x3061, enemyId = 0x3062;
            var fighter = new SpawnedMonster("Minion", owner.NewMonsterWalk(fighterId, 102, 100, 38, 1, false), 100, 2, 500)
            {
                Hostile = false,
                Aggro = true,
                AlliedMinion = true,
                OwnerId = owner.Id,
                Attack = new MonsterAttack(0x0102, 0.2, 5, DamagePacket.Of(DamageType.Physical, 10, 10)),
            };
            var enemy = new SpawnedMonster("Target", owner.NewMonsterWalk(enemyId, 105, 100, 20, 1, false), 60, 2, 500)
            {
                Hostile = true,
                Aggro = true,
            };
            owner.Area.Monsters[fighterId] = fighter;
            owner.Area.Monsters[enemyId] = enemy;
            owner.Minions.Add(new(fighterId, fighter, "RaiseZombie", "Zombie") { Fights = true, Until = double.PositiveInfinity });

            // End frame 1 so the summoned relic's birth completes and enters observer's received stream.
            owner.Area.Step(1, frameSeconds);
            var frame1Delta = owner.Area.Delta.Take();
            await Program.EndWorldFrame(owner, (frameSeconds, 2 * frameSeconds), frame1Delta);
            await Program.EndWorldFrame(observer, (frameSeconds, 2 * frameSeconds), frame1Delta);

            // Observer's AI pass must skip owner's minions while owner plans the fighting minion's swing.
            var observerPlan = Game.PlanMonsterAi(observer, new MonsterAiCadence(), 1.4);
            Assert.DoesNotContain(observerPlan.MinionSwings, s => s.Id == fighterId || s.Id == relicId);

            var ownerPlan = Game.PlanMonsterAi(owner, new MonsterAiCadence(), 1.5);
            var swingAttack = Assert.Single(ownerPlan.MinionSwings, s => s.Id == fighterId);
            await Game.MinionSwing(owner, swingAttack);
            Assert.True(swingAttack.Started);

            // Convocation teleport output must carry WorldId so PublishMinionOutcomes routes via SendWorldRecord to the area delta.
            Game.RecallMinionsLocked(owner, convocationGem, 2.0);
            var recallTeleport = Assert.Single(owner.Minions.OutputQueue, o => o.Log == "Convocation recall" && o.TargetId == relicId);
            Assert.Equal(relicId, recallTeleport.WorldId);
            var recalledAt = relic.Walk.Position(2.0);
            await Game.PublishMinionOutcomes(owner);

            owner.Area.Step(2, 2 * frameSeconds);
            var frame2Delta = owner.Area.Delta.Take();
            await Program.EndWorldFrame(owner, (2 * frameSeconds, 3 * frameSeconds), frame2Delta);
            await Program.EndWorldFrame(observer, (2 * frameSeconds, 3 * frameSeconds), frame2Delta);

            byte[] observerReceived = await observerWire.FinishAsync();
            byte[] expectedSwingPacket = InstanceProtocol.ActionStartedNow(
                fighterId, swingAttack.From.X, swingAttack.From.Y, swingAttack.To.X, swingAttack.To.Y,
                0x0102, 0xffff, owner.MonsterOrderFlags, enemyId);
            byte[] expectedTeleportPacket = InstanceProtocol.Teleport(relicId, recalledAt.X, recalledAt.Y);

            Assert.True(observerReceived.AsSpan().IndexOf(expectedSwingPacket) >= 0,
                $"Observer's decrypted stream did not contain the minion swing 0x01ab broadcast ({Convert.ToHexString(expectedSwingPacket)}).");
            Assert.True(observerReceived.AsSpan().IndexOf(expectedTeleportPacket) >= 0,
                $"Observer's decrypted stream did not contain the Convocation teleport 0x01b7 broadcast ({Convert.ToHexString(expectedTeleportPacket)}).");
        }
        finally
        {
            observer.Closed = true;
            owner.Instance.RemovePlayer(observer.Id);
            owner.Instance.RemovePlayer(owner.Id);
            Program.InGame.TryRemove(observer, out _);
            Program.InGame.TryRemove(owner, out _);
            GameArea.Own(previousOwner);
            Game.AreaUpdateContext.Value = previousContext;
        }
    }
}
