using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class CausalCombatEventsTests
{
    const string Owner = "causal-tests";

    [Fact]
    public void Implicit_self_and_explicit_self_are_equal_and_overkill_saturates()
    {
        CombatSourceContext empty = default;
        Assert.Equal(empty, empty with { SourceActor = CombatActors.Self });
        Assert.Equal(empty, empty with { SourceActor = "" });
        Assert.Equal(empty, empty with { SourceActor = null! });
        Assert.Equal(0, CombatSourceContext.ComputeOverkill(1, int.MaxValue, int.MaxValue));
        Assert.Equal(int.MaxValue, CombatSourceContext.ComputeOverkill(int.MaxValue, int.MinValue, int.MinValue));
        var nonNegative = CombatSourceContext.Create(depth: -5, sourceTag: "orig");
        Assert.Equal(0, nonNegative.Depth);
        Assert.False(nonNegative.IsTriggered);
        Assert.Equal("orig", nonNegative.AsDot("").SourceTag);
    }

    [Fact]
    public void Published_constructors_and_idle_dispatch_remain_usable()
    {
        var player = new Player(new(1, "Test", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>([Owner])),
        };
        var target = new SpawnedMonster("target", new PlayerWalk(100, 100, 1), 40, 10, 100);
        var hit = new MonsterHitDealt(player, 1, target, 100, 100, 0, 100, 0, 0, 0, 0, false, true, true, false, 0);
        var dot = new MonsterDamageOverTime(player, 1, target, DamageType.Fire, 100, 100, 0, true, 0);
        var kill = new KillContext(player, target, "test", (100, 100));
        var death = new MonsterKill(player, new("test", "test", 1, MonsterRarity.Normal, 100, 100));
        Assert.Equal(-1, hit.GrantedEffectRow);
        Assert.Equal(85, new MonsterHitDealt(player, 1, target, 125, 25, 15, 125, 0, 0, 0, 0,
            false, true, true, false, 0).Overkill);
        Assert.Equal(85, new MonsterDamageOverTime(player, 1, target, DamageType.Fire, 125, 25, 15, true, 0).Overkill);
        Assert.Equal(CombatActors.Self, dot.SourceActor);
        Assert.Equal(default, kill.Source);
        Assert.Equal(0, death.Overkill);
        Assert.False(new HitLanded(false, true, true, null).Source.HasSkill);
        var sample = new SkillCastEvent(player, default, 0, 0, 1, 0, false, false, 0);
        int seen = 0;
        try
        {
            GameEvents.SkillCastStarted.Add(Owner, _ => throw new InvalidOperationException("isolated"));
            GameEvents.SkillCastStarted.Add("unlisted", _ => seen += 10);
            GameEvents.SkillCastStarted.Add(Owner, _ => seen++);
            GameEvents.RunSkillCastStarted(sample);
            Assert.Equal(1, seen);
        }
        finally
        {
            GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
            GameEventOwners.Release("unlisted", GameEventOwners.ModuleRank);
        }
        GameEvents.RunSkillCastStarted(sample);
        Assert.Equal(1, seen);
        int recursiveCalls = 0;
        try
        {
            GameEvents.SkillCastStarted.Add(Owner, e =>
            {
                recursiveCalls++;
                GameEvents.RunSkillCastStarted(e);
            });
            GameEvents.RunSkillCastStarted(sample);
            Assert.Equal(32, recursiveCalls);
        }
        finally
        {
            GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
        }
        static void Idle()
        {
            GameEvents.RunSkillCastStarted(default);
            GameEvents.RunSkillCastCompleted(default);
            GameEvents.RunSkillCastCancelled(default);
            GameEvents.RunProjectileSpawned(default);
            GameEvents.RunProjectileHit(default);
            GameEvents.RunProjectileExpired(default);
            GameEvents.RunBuffApplied(default);
            GameEvents.RunBuffRemoved(default);
            GameEvents.RunAilmentApplied(default);
        }
        Idle();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) Idle();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public Task Causal_events_cover_damage_delivery_and_deferred_deaths() =>
        ModCastIntegrationTests.WithCastWorld(async () =>
        {
            using var wire = new CaptureWire();
            var (player, session) = ModCastIntegrationTests.CreatePlayer(wire, Owner);
            Assert.NotNull(player.Character.Name);
            try
            {
                Overkill(player, session);
                Buffs(player);
                await BloodBond(player, session);
                GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
                await DebuffCast("Bane");
                await DebuffCast("Contagion");
                await DelayedSpell();
                await ConcurrentChargeObserve();
                GroundShot(player, session);
                await QueuedTrigger(player, session);
            }
            finally
            {
                GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
                session.Invalidate();
                await session.OutputCompleted.WaitAsync(TimeSpan.FromSeconds(5));
                PlayerInventories.Forget(player.Character.Name);
                Game.GemSkillIdsOf.TryRemove(player.Character.Name, out _);
            }
        });

    static SpawnedMonster Target(Player player, uint id, uint life, bool notifyKill = false)
    {
        var m = new SpawnedMonster("test", new PlayerWalk(105, 105, 1), 40, 10, life)
        {
            ObjectId = id, NoRewards = true, Variety = notifyKill ? new(1, "TestMonster", "Test", "Test", null, null) : null,
        };
        player.Area.Monsters.Add(id, m);
        return m;
    }

    static async Task DebuffCast(string effect)
    {
        using var wire = new CaptureWire();
        var (player, session) = ModCastIntegrationTests.CreatePlayer(wire, Owner);
        Assert.NotNull(player.Character.Name);
        using var grant = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "debuff", effect, ManaCostOverride: 0)]);
        var events = new List<(string Stage, SkillCastEvent Cast)>();
        using var start = GameEvents.SkillCastStarted.Add(Owner, e => events.Add(("start", e)));
        using var complete = GameEvents.SkillCastCompleted.Add(Owner, e => events.Add(("complete", e)));
        using var cancel = GameEvents.SkillCastCancelled.Add(Owner, e => events.Add(("cancel", e)));
        var ticks = new List<MonsterDamageOverTime>();
        using var tick = GameEvents.MonsterDamageOverTime.Add(Owner, ticks.Add);
        try
        {
            var victim = Target(player, 51, 1);
            var gem = Assert.Single(Game.GemSkillEffects(player));
            Assert.True(await Game.CastGemSkill(player, gem.Id, (100, 100), (105, 105), 51)
                .WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(["start", "complete"], events.Select(e => e.Stage));
            var source = events[0].Cast.Source;
            Assert.Equal(source, events[1].Cast.Source);
            Assert.Equal(source, (effect == "Bane" ? victim.Bane : victim.Contagion)?.Active?.Origin);
            Advance(player, session, 1);
            await Game.TickContagions(player);
            Assert.Equal(source.AsDot(effect), Assert.Single(ticks).Source);
            Assert.Equal(source.AsDot(effect), victim.KillingBlow.Source);
            events.Clear();
            var interrupted = Game.CastGemSkill(player, gem.Id, (100, 100), (105, 105), actionToken: player.ActionCount);
            Assert.Equal("start", Assert.Single(events).Stage);
            player.ActionCount++;
            await interrupted.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["start", "cancel"], events.Select(e => e.Stage));
        }
        finally
        {
            session.Invalidate();
            await session.OutputCompleted.WaitAsync(TimeSpan.FromSeconds(5));
            PlayerInventories.Forget(player.Character.Name);
            Game.GemSkillIdsOf.TryRemove(player.Character.Name, out _);
        }
    }

    static async Task DelayedSpell()
    {
        using var wire = new CaptureWire();
        var (player, session) = ModCastIntegrationTests.CreatePlayer(wire, Owner);
        using var grant = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "delayed", "Firestorm", ManaCostOverride: 0)]);
        var events = new List<(string Stage, SkillCastEvent Cast)>();
        using var start = GameEvents.SkillCastStarted.Add(Owner, e => events.Add(("start", e)));
        using var complete = GameEvents.SkillCastCompleted.Add(Owner, e => events.Add(("complete", e)));
        using var cancel = GameEvents.SkillCastCancelled.Add(Owner, e => events.Add(("cancel", e)));
        try
        {
            var gem = Assert.Single(Game.GemSkillEffects(player));
            foreach (bool interrupted in new[] { false, true })
            {
                events.Clear();
                Assert.True(await Game.CastGemSkill(player, gem.Id, (100, 100), (105, 105), actionToken: player.ActionCount));
                Assert.Equal("start", Assert.Single(events).Stage);
                if (interrupted) player.ActionCount++;
                AdvancePastRelease(player, session);
                Assert.Equal(["start", interrupted ? "cancel" : "complete"], events.Select(e => e.Stage));
                Assert.Equal(events[0].Cast.Source, events[1].Cast.Source);
            }
        }
        finally
        {
            session.Invalidate();
            await session.OutputCompleted.WaitAsync(TimeSpan.FromSeconds(5));
            PlayerInventories.Forget(player.Character.Name!);
            Game.GemSkillIdsOf.TryRemove(player.Character.Name!, out _);
        }
    }

    static Task ConcurrentChargeObserve()
    {
        // Concurrent ChargeSession.Observe + lock-free reads (e.g. Firestorm RunOutput racing AdvanceTo).
        var charges = new ChargeSession();
        var barrier = new Barrier(2);
        var workers = new[]
        {
            Task.Run(() =>
            {
                barrier.SignalAndWait();
                for (int i = 0; i < 500; i++)
                {
                    int v = i & 3;
                    charges.Observe(stat => (int)(stat & 1) + v);
                }
            }),
            Task.Run(() =>
            {
                barrier.SignalAndWait();
                for (int i = 0; i < 500; i++)
                {
                    int v = (i + 1) & 3;
                    charges.Observe(stat => (int)(stat & 1) + v);
                    _ = charges.ObservedStat(Stat.KeystoneConduit);
                }
            }),
        };
        return Task.WhenAll(workers);
    }

    static void GroundShot(Player player, Game.ProjectileSession session)
    {
        var starts = new List<SkillCastEvent>();
        var releases = new List<SkillCastEvent>();
        var cancelled = new List<SkillCastEvent>();
        var flights = new List<ProjectileLifecycleEvent>();
        bool locked = false;
        using var start = GameEvents.SkillCastStarted.Add(Owner, starts.Add);
        using var complete = GameEvents.SkillCastCompleted.Add(Owner, e =>
        {
            locked |= Game.LevelUpdatesFor(player).Gate.IsHeldByCurrentThread;
            releases.Add(e);
        });
        using var cancel = GameEvents.SkillCastCancelled.Add(Owner, cancelled.Add);
        using var spawn = GameEvents.ProjectileSpawned.Add(Owner, e =>
        {
            locked |= Game.LevelUpdatesFor(player).Gate.IsHeldByCurrentThread;
            flights.Add(e);
        });
        foreach (var projectile in new[] { OrdinaryRangedAttack.Arrow, OrdinaryRangedAttack.Wand })
        {
            var roll = new SkillCriticalRoll(0);
            Game.BeginGroundShot(player, SkillCatalog.FirstSkillId, (125, 100), .5, roll);
            session.Schedule(session.Runtime.Now + 1, () => true,
                () => Game.CaptureOrdinaryRangedProjectile(player, session, (125, 100), projectile, 1, roll, null), null, roll);
            Assert.Equal(starts.Count - 1, releases.Count);
            Advance(player, session, 1);
            Assert.Equal(starts.Count, releases.Count);
            Assert.Equal(starts[^1].Source, releases[^1].Source);
            Assert.Equal(starts[^1].Source.ExecutionId, flights[^1].Source.ExecutionId);
            Assert.True(flights[^1].Source.IsProjectile && flights[^1].Source.IsAttack);
        }
        Assert.False(locked);
        Assert.Empty(cancelled);
        var failed = new SkillCriticalRoll(0);
        Game.BeginGroundShot(player, SkillCatalog.FirstSkillId, (125, 100), .5, failed);
        session.Schedule(session.Runtime.Now + 1, () => true, () => throw new InvalidOperationException("release"), null, failed);
        Advance(player, session, 1);
        Assert.Equal(starts[^1].Source, Assert.Single(cancelled).Source);

        // The launch factory succeeds. Validation inside ReleaseNow fails before a flight exists.
        var invalid = new SkillCriticalRoll(0);
        Game.BeginGroundShot(player, SkillCatalog.FirstSkillId, (125, 100), .5, invalid);
        var shot = Game.CaptureOrdinaryRangedProjectile(player, session, (125, 100),
            OrdinaryRangedAttack.Arrow, 1, invalid, null);
        session.Schedule(session.Runtime.Now + 1, () => true,
            () => shot with { Profile = shot.Profile with { Speed = -1 } }, null, invalid);
        Assert.Throws<ArgumentOutOfRangeException>(() => Advance(player, session, 1));
        Assert.Equal(2, cancelled.Count);
        Assert.Equal((starts[^1].Source, "error"), (cancelled[^1].Source, cancelled[^1].Reason));
        Assert.Equal(2, releases.Count);

        // Closing a player connection with a deferred cast must report area_change (not unload).
        using var closeWire = new CaptureWire();
        var (closingPlayer, closingSession) = ModCastIntegrationTests.CreatePlayer(closeWire, Owner);
        var closingRoll = new SkillCriticalRoll(0);
        Game.BeginGroundShot(closingPlayer, SkillCatalog.FirstSkillId, (125, 100), .5, closingRoll);
        closingSession.Schedule(closingSession.Runtime.Now + 1000, () => true, () => null, null, closingRoll);
        closingPlayer.Closed = true;
        closingSession.Invalidate();
        Assert.Equal("area_change", cancelled[^1].Reason);
        PlayerInventories.Forget(closingPlayer.Character.Name!);
        Game.GemSkillIdsOf.TryRemove(closingPlayer.Character.Name!, out _);
    }

    static async Task QueuedTrigger(Player player, Game.ProjectileSession session)
    {
        using var grant = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "trigger", "IceNova")]);
        var skill = Assert.Single(Game.GemSkillEffects(player));
        var source = Game.SkillSource(player, skill.Id, skill.Effect, depth: 2);
        var began = new TaskCompletionSource<CombatSourceContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource<SkillCastEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var complete = GameEvents.SkillCastCompleted.Add(Owner, e => completed.TrySetResult(e));
        var ctx = new Game.TriggerPayloadContext
        {
            Player = player, Session = session, SkillId = skill.Id, Skill = skill, Gem = Game.SupportedSkill(player, skill.Id),
            Aim = (105, 105), Current = () => true, Family = Game.TriggerSourceFamily.Spell, Source = source,
        };
        ctx.Prepared = () => ctx.Enqueue(() =>
        {
            began.SetResult(CombatSourceScope.Current);
            return delivered.Task;
        });
        ctx.Release();
        Assert.Equal(source, await began.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(completed.Task.IsCompleted);
        delivered.SetResult(true);
        Assert.Equal(source, (await completed.Task.WaitAsync(TimeSpan.FromSeconds(5))).Source);

        var cancelled = new TaskCompletionSource<SkillCastEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = GameEvents.SkillCastCancelled.Add(Owner, e => cancelled.TrySetResult(e));
        ctx.Source = Game.SkillSource(player, skill.Id, skill.Effect, depth: 2);
        ctx.Prepared = () => ctx.Enqueue(() => Task.FromResult(false));
        ctx.Release();
        Assert.Equal(ctx.Source, (await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5))).Source);
    }

    static void Overkill(Player player, Game.ProjectileSession session)
    {
        var hits = new List<MonsterHitDealt>();
        var source = CombatSourceContext.Create(10, "attack", 42, CombatSourceFlags.Attack | CombatSourceFlags.Melee);
        using var scope = new CombatSourceScope(source);
        using (GameEvents.MonsterHitDealt.Add(Owner, hits.Add))
        {
            var life = Target(player, 30, 100);
            Game.ApplyMonsterHitLocked(player, life, 60);
            Game.ApplyMonsterHitLocked(player, life, 125);
            var es = Target(player, 31, 25);
            Game.InitMonsterEnergyShield(player.Area, es, 15);
            Game.ApplyMonsterHitLocked(player, es, 125);
            Game.ApplyMonsterHitLocked(player, Target(player, 32, 100), 91, cull: new(10, 0));
            Assert.Equal([0, 85, 85, 0], hits.Select(h => h.Overkill));
            Assert.Equal((25, 15), (hits[2].LifeLost, hits[2].ShieldLost));
            Assert.True(hits[3].KillingBlow && hits[3].Source.IsCulling);
            foreach (int damage in new[] { 90, 110 })
            {
                var ward = Target(player, (uint)damage, 25);
                ward.Mods = new([], [], new(new Dictionary<uint, int> { [Stat.MonsterGainBaseWardEqualToTotalMaximumLifePct] = 200 }));
                Game.InitMonsterEnergyShield(player.Area, ward, 15);
                Game.ApplyMonsterHitLocked(player, ward, damage);
                Assert.Equal(damage - 90, hits[^1].Overkill);
                Assert.Equal(hits[^1].Overkill, ward.KillingBlow.Overkill);
            }
            var shell = Target(player, 34, 25);
            var field = typeof(Game).GetField("SomaticShells", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var shells = (RuleTable<SpawnedMonster, Game.SomaticShellState>)field.GetValue(null)!;
            shells.AddOrUpdate(shell, new(session, player.Area, shell, null!, new("shell", 5), 100, 50, double.MaxValue, 0));
            Game.ApplyMonsterHitLocked(player, shell, 90);
            Assert.Equal(20, hits[^1].Overkill);
            Assert.Equal(20, shell.KillingBlow.Overkill);
            Assert.All(hits, h => Assert.True(h.Source.IsMelee && h.Source.IsAttack && h.ExecutionId == source.ExecutionId));
        }
        var silent = Target(player, 33, 40);
        Game.ApplyMonsterHitLocked(player, silent, 125);
        var kill = new KillContext(player, silent, "", (0, 0));
        Assert.Equal((125, 85, source), (kill.KillingDamage, kill.Overkill, kill.Source));
        Assert.Equal(kill.Source, kill.ToMonsterKill(Game.ModMonster(silent, kill.At)).Source);

        // Double-disposing a public ProjectileMutationScope must stay idempotent and not underflow LifecycleBatch depth.
        var castEvents = new List<SkillCastEvent>();
        using (GameEvents.SkillCastStarted.Add(Owner, castEvents.Add))
        {
            using (var doubleDisposed = Game.ProjectileMutation(player, advance: false))
                doubleDisposed.Dispose();
            var roll = new SkillCriticalRoll(0);
            Game.BeginGroundShot(player, SkillCatalog.FirstSkillId, (125, 100), .5, roll);
            Assert.Single(castEvents);
        }
    }

    static void Buffs(Player player)
    {
        var changes = new List<BuffLifecycleEvent>();
        using var apply = GameEvents.BuffApplied.Add(Owner, changes.Add);
        using var remove = GameEvents.BuffRemoved.Add(Owner, changes.Add);
        BuffRows.RegisterOverlay(Owner, new(60003, "test-bond", false, false, [], 0, 3, false));
        var origin = CombatSourceContext.Create(1, "bond", 123);
        using var scope = new CombatSourceScope(origin);
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "test-bond", 3, stacks: 2));
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "test-bond", 4));
        Assert.True(SkillModHelpers.RemoveManagedBuff(Owner, player, "test-bond"));
        Assert.Equal(3, changes.Count);
        Assert.Equal((false, 2, 3000), (changes[0].Refreshed, changes[0].Stacks, changes[0].DurationMs));
        Assert.True(changes[1].Refreshed);
        Assert.Equal("removed", changes[2].Reason);
        Assert.All(changes, change => Assert.Equal(origin, change.Source));
        changes.Clear();
        BuffRows.RegisterOverlay(Owner, new(60004, "stack-bond", false, false, [], 1, 3, false));
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "stack-bond", 8, stacks: 2));
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "stack-bond", 4));
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "stack-bond", 6));
        Assert.Equal([2, 3, 1, 3], changes.Select(c => c.Stacks));
        Assert.Equal(("evicted", 8000), (changes[2].Reason, changes[2].DurationMs));
        Assert.True(SkillModHelpers.RemoveManagedBuff(Owner, player, "stack-bond"));
        Assert.Equal(3, changes.Where(c => c.Reason == "removed").Sum(c => c.Stacks));
        Game.GainTimedBuff(player, new("timed-bond", ushort.MaxValue, []), 2);
        using (new CombatSourceScope(default))
            Game.GainTimedBuff(player, new("timed-bond", ushort.MaxValue, []), 3);
        Game.ClearTimedBuffsOnDeath(player);
        Assert.Equal(("timed-bond", "death", origin), (changes[^1].BuffId, changes[^1].Reason, changes[^1].Source));
        int beforeInvalid = changes.Count;
        Game.GainTimedBuff(player, new("nan-bond", ushort.MaxValue, []), double.NaN);
        Game.GainTimedBuff(player, new("inf-bond", ushort.MaxValue, []), double.PositiveInfinity);
        Assert.Equal(beforeInvalid, changes.Count);
    }

    static async Task BloodBond(Player player, Game.ProjectileSession session)
    {
        var casts = new List<(string Stage, SkillCastEvent Event)>();
        var hits = new List<MonsterHitDealt>();
        var deaths = new List<MonsterKill>();
        var kills = new List<KillContext>();
        var landed = new List<HitLanded>();
        GameEvents.SkillCastStarted.Add(Owner, e => casts.Add(("start", e)));
        GameEvents.SkillCastCompleted.Add(Owner, e => casts.Add(("complete", e)));
        GameEvents.SkillCastCancelled.Add(Owner, e => casts.Add(("cancel", e)));
        GameEvents.MonsterHitDealt.Add(Owner, hits.Add);
        GameEvents.Kill.Add(Owner, kills.Add);
        GameEvents.MonsterKilled.Add(Owner, e => { deaths.Add(e); return Task.CompletedTask; });
        GameEvents.Combat.Add(Owner, (_, e) => { if (e is HitLanded hit) landed.Add(hit); });
        using var grant = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "blood-bond", "IceNova", ManaCostOverride: 7)]);
        SkillExecution? use = null;
        Task? delivery = null;
        using var handler = GameHooks.RegisterSkillHandler(Owner, "IceNova", cast =>
        {
            use = cast;
            delivery = SkillModHelpers.DealSkillHit(cast, 42, damageMore: 100);
        });
        var gem = Assert.Single(Game.GemSkillEffects(player));
        var victim = Target(player, 42, 25, true);
        Game.InitMonsterEnergyShield(player.Area, victim, 15);
        Assert.True(await Game.CastGemSkill(player, gem.Id, (100, 100), (105, 105), 42));
        Assert.Equal("start", Assert.Single(casts).Stage);
        AdvancePastRelease(player, session);
        Assert.NotNull(delivery);
        await delivery;
        Assert.NotNull(use);
        Assert.Equal(["start", "complete"], casts.Select(c => c.Stage));
        var hit = Assert.Single(hits);
        Assert.Equal((gem.Id, "IceNova", gem.Effect), (hit.SkillId, hit.EffectId, hit.GrantedEffectRow));
        Assert.True(hit.Source.IsSpell && hit.Source.IsArea && hit.ExecutionId > 0);
        Assert.Equal((25, 15, hit.Damage - 40), (hit.LifeLost, hit.ShieldLost, hit.Overkill));
        Assert.True(hit.Overkill > 0);
        Assert.All(casts, c => Assert.Equal(hit.ExecutionId, c.Event.Source.ExecutionId));
        Assert.Equal(hit.Source, use.Source);
        var kill = Assert.Single(kills);
        var death = Assert.Single(deaths);
        Assert.Equal((hit.Source, hit.Overkill, hit.Damage), (kill.Source, kill.Overkill, kill.KillingDamage));
        Assert.Equal((kill.Source, kill.Overkill, kill.KillingDamage), (death.Source, death.Overkill, death.KillingDamage));
        Assert.Equal(hit.Source, Assert.Single(landed).Source);
        Assert.Equal(hit.Overkill, landed[0].Overkill);
        Assert.Equal(DamageType.Cold, kill.KillingDamageType);
        Assert.False(kill.KillingHitWasDot);

        var durable = Target(player, 43, 50000);
        foreach (var (deliveryKind, actor) in new[] { (SkillDelivery.Trap, CombatActors.Trap),
            (SkillDelivery.Mine, CombatActors.Mine), (SkillDelivery.Totem, CombatActors.Totem), (SkillDelivery.Trigger, CombatActors.Self) })
        {
            var proxy = new SkillExecution(player, gem.Id, use.Skill, use.From, use.Aim, 43, 1, deliveryKind, 90);
            int count = hits.Count;
            await SkillModHelpers.DealSkillHit(proxy, 43, radius: 25, damageMore: 10);
            Assert.Equal(count + 1, hits.Count);
            Assert.Equal((proxy.Source.ExecutionId, actor, deliveryKind == SkillDelivery.Trigger),
                (hits[^1].ExecutionId, hits[^1].SourceActor, hits[^1].Source.IsTriggered));
        }
        await Dots(use, durable, session);
        Assert.True(kills[^1].KillingHitWasDot && deaths[^1].KillingHitWasDot);
        Assert.Equal((125, 85, use.Source.ExecutionId), (deaths[^1].KillingDamage, kills[^1].Overkill, deaths[^1].ExecutionId));
        Projectiles(use, session);
        Assert.Equal(use.Source.ExecutionId, hits[^1].ExecutionId);
        Assert.True(hits[^1].Source.IsProjectile);

        casts.Clear();
        Assert.True(await Game.CastGemSkill(player, gem.Id, (100, 100), (105, 105), 43, actionToken: player.ActionCount));
        Interlocked.Increment(ref player.ActionCount);
        AdvancePastRelease(player, session);
        Assert.Equal(["start", "cancel"], casts.Select(c => c.Stage));
        Assert.Equal("movement", casts[^1].Event.Reason);
        Assert.Equal(casts[0].Event.Source, casts[1].Event.Source);

        // The same granted gem now goes through the native Ice Nova handler.
        handler.Dispose();
        casts.Clear();
        hits.Clear();
        var fresh = Target(player, 45, 1, true);
        Assert.True(await Game.CastGemSkill(player, gem.Id, (100, 100), (105, 105), 45)
            .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["start", "complete"], casts.Select(c => c.Stage));
        var stock = Assert.Single(hits, h => ReferenceEquals(h.Target, fresh));
        Assert.True(stock.Source.IsSpell && stock.Source.IsArea && stock.KillingBlow);
        Assert.Equal((gem.Id, "IceNova", gem.Effect), (stock.SkillId, stock.EffectId, stock.GrantedEffectRow));
        Assert.NotEqual(hit.ExecutionId, stock.ExecutionId);
        Assert.Equal(casts[0].Event.Source.ExecutionId, stock.ExecutionId);
        Assert.Equal((stock.ExecutionId, stock.Damage - 1), (kills[^1].ExecutionId, deaths[^1].Overkill));

        var ally = Target(player, 46, 200);
        var attack = new MonsterAttack(7, 1, 10, DamagePacket.Of(DamageType.Physical, 50, 50));
        Assert.True(Game.ScriptedAllyHitLocked(player, 46, ally, 43, durable, attack, Game.ProjectileWorldTime(player),
            new Random(1), false, 0, default, out _, cannotCrit: true, ignoreEvasion: true));
        Assert.Equal((CombatActors.Minion, attack.SkillId), (hits[^1].SourceActor, hits[^1].SkillId));
        Assert.True(hits[^1].Source.IsMelee);
        await Ground(player, session, use.Source);
    }

    static async Task Ground(Player player, Game.ProjectileSession session, CombatSourceContext source)
    {
        var ticks = new List<MonsterDamageOverTime>();
        var groundKill = new TaskCompletionSource<KillContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = GameEvents.MonsterDamageOverTime.Add(Owner, ticks.Add);
        using var killSub = GameEvents.Kill.Add(Owner, k => { if (k.Monster.ObjectId == 47) groundKill.TrySetResult(k); });
        var victim = Target(player, 47, 5, notifyKill: true);
        var fire = CombatSourceContext.Create(11, "fire", 17, CombatSourceFlags.Area);
        using (new CombatSourceScope(fire))
            session.PlaceDamageGround(new(105, 105), 12, 1, DamageType.Fire, 1000, session.Runtime.Now);
        using (new CombatSourceScope(source))
            session.PlaceDamageGround(new(105, 105), 12, 1, DamageType.Chaos, 100, session.Runtime.Now);
        Advance(player, session, 1);
        Assert.Contains(ticks, d => d.SourceTag == "caustic_cloud" && d.ExecutionId == source.ExecutionId);
        var lethal = Assert.Single(ticks, d => d.KillingBlow && d.Target == victim);
        Assert.Equal(("burning_ground", fire.ExecutionId), (lethal.SourceTag, lethal.ExecutionId));
        Assert.Equal(lethal.Source, victim.KillingBlow.Source);
        Assert.Equal(ticks.Where(t => t.Target == victim).Sum(t => t.Damage) - 5, lethal.Overkill);
        Assert.Equal(lethal.Overkill, victim.KillingBlow.Overkill);
        var committedKill = await groundKill.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((lethal.Source, lethal.Overkill), (committedKill.Source, committedKill.Overkill));
    }

    static void AdvancePastRelease(Player player, Game.ProjectileSession session)
    {
        // Releases use the area clock. Loading skill data on the first cast can take longer than a cast.
        using var mutation = Game.ProjectileMutation(player, advance: false);
        session.AdvanceTo(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(Game.AreaTime(player)))
            + ProjectileRuntime.Time(2));
    }

    static void Advance(Player player, Game.ProjectileSession session, double seconds)
    {
        using var mutation = Game.ProjectileMutation(player, advance: false);
        session.AdvanceTo(session.Runtime.Now + ProjectileRuntime.Time(seconds));
    }

    static async Task Dots(SkillExecution use, SpawnedMonster target, Game.ProjectileSession session)
    {
        var player = use.Player;
        var dots = new List<MonsterDamageOverTime>();
        var ailments = new List<AilmentAppliedEvent>();
        using var tick = GameEvents.MonsterDamageOverTime.Add(Owner, dots.Add);
        using var apply = GameEvents.AilmentApplied.Add(Owner, ailments.Add);
        var victim = Target(player, 44, 25, true);
        Game.InitMonsterEnergyShield(player.Area, victim, 15);
        var defaultTagged = Target(player, 48, 200);
        Assert.True(SkillModHelpers.ApplySkillDamageOverTime(use with { Source = default }, 48, new(DamageType.Lightning, 20, 2)));
        Assert.True(SkillModHelpers.ApplySkillDamageOverTime(use, 44, new(DamageType.Cold, 250, 2)));
        using (new CombatSourceScope(use.Source))
        {
            double now = Game.ProjectileWorldTime(player);
            var settings = new MonsterIgnites.Settings(100, 20, 20, 20, 20, 2);
            Game.IgniteOnHitLocked(player, 43, target, settings, false, now);
            Game.BleedOnHitLocked(player, 43, target, settings, false, now);
            Game.AilmentsOnHitLocked(player, 43, target, DamagePacket.Of(DamageType.Physical, 100, 100),
                false, false, 100, new Dictionary<uint, int> { [Stat.BaseChanceToPoisonOnHitPct] = 100 }, null, now, new Random(123), poison: new(100, 20, 20, 20, 20, 2));
        }
        Advance(player, session, .5);
        await Game.TickSkillDots(player);
        await Game.BurnIgnited(player);
        await Game.BleedMonsters(player);
        await Game.TickPoisons(player);
        var lethal = Assert.Single(dots, d => d.KillingBlow);
        Assert.Equal((125, 25, 15, 85), (lethal.Damage, lethal.LifeLost, lethal.ShieldLost, lethal.Overkill));
        Assert.Equal("IceNova", lethal.SourceTag);
        Assert.Equal(lethal.Source, victim.KillingBlow.Source);
        Assert.Contains(dots, d => d.Target == defaultTagged && d.SourceTag == "IceNova" && d.ExecutionId > 0);
        foreach (string name in new[] { "ignite", "bleed", "poison" })
        {
            Assert.Contains(ailments, a => a.Ailment == name && a.Source.ExecutionId == use.Source.ExecutionId && a.Dps > 0);
            Assert.Contains(dots, d => d.SourceTag == name);
        }
        Assert.All(dots, d => Assert.True(d.Source.IsDamageOverTime
            && (d.Target == defaultTagged || d.ExecutionId == use.Source.ExecutionId)));
    }

    static void Projectiles(SkillExecution use, Game.ProjectileSession session)
    {
        var sequence = new List<(string Kind, long Flight, ulong Execution)>();
        using var spawn = GameEvents.ProjectileSpawned.Add(Owner, e => sequence.Add(("spawn", e.ProjectileId, e.Source.ExecutionId)));
        using var hit = GameEvents.ProjectileHit.Add(Owner, e => sequence.Add((e.Destroyed ? "hit" : "continued", e.ProjectileId, e.Source.ExecutionId)));
        using var expire = GameEvents.ProjectileExpired.Add(Owner, e => sequence.Add(("expire", e.ProjectileId, e.Source.ExecutionId)));
        const string path = "Metadata/Projectiles/TestSkill";
        var profile = new ProjectileProfile(path) { Count = 1, Speed = 100, Range = 30, StopOnEnemy = true };
        using var definition = GameHooks.RegisterProjectileSkill(Owner, "IceNova",
            new(path, new((_, _, _) => profile))
            { ObjectTypeHash = 12345, ClientDrawsPrimaryProjectile = false });
        Assert.True(SkillModHelpers.SpawnSkillProjectile(use) > 0);
        Advance(use.Player, session, 1);
        Assert.Equal(["spawn", "hit", "expire"], sequence.Select(s => s.Kind));
        Assert.All(sequence, s => Assert.Equal((sequence[0].Flight, use.Source.ExecutionId), (s.Flight, s.Execution)));
        foreach (bool fork in new[] { true, false })
        {
            sequence.Clear();
            profile = profile with { StopOnEnemy = false, Fork = fork ? 1 : 0, Split = fork ? 0 : 2, SplitWithoutTargets = true };
            Assert.True(SkillModHelpers.SpawnSkillProjectile(use) > 0);
            Advance(use.Player, session, 1);
            var parent = sequence[0].Flight;
            Assert.Contains(sequence, e => e.Kind == "spawn" && e.Flight != parent);
            Assert.Equal(["spawn", "hit", "expire"], sequence.Where(e => e.Flight == parent).Select(e => e.Kind));
        }
    }
}
