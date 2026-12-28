using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The monsters' AI as the area's system: every frame, for each player in the
/// order they joined, the pass of the monsters that act for that player (a monster acts for its target,
/// MonsterTargetsLocked), decided on the area's frame instead of each player's own AI loop. The plan is then sent as the
/// loop sent it, as the player's task: each order is built at its frame's gate (SendMonsterAction), one after another,
/// and the next pass waits until the last one is sent. The plan runs on the player's frame time (AreaTime), which the area
/// step shares since the frame begins before it (AreaFrames.BeginStep): planned a frame ahead (live 2026-11-18), a chase
/// that followed a monster's walk-up swing reached the client while its swing still ran, and the monster stood for about
/// 2 s on the client while the server walked it, up to 11 cells apart.
/// </summary>
public static partial class Game
{
    // The area-owned pass: one timing snapshot, one cadence, one budget, and one serialized send per area.
    internal sealed class AreaAiRuntime
    {
        /// <summary>This area's immutable timing snapshot, taken when the runtime was created.</summary>
        public readonly AiTimingOptions Timing;
        public readonly MonsterAiCadence Cadence;
        public readonly AiTickBudget Budget;
        public Task Pass = Task.CompletedTask;

        public void StartPass(Task pass)
        {
            if (pass.IsCompleted)
            {
                Volatile.Write(ref Pass, Task.CompletedTask);
                return;
            }
            Volatile.Write(ref Pass, pass);
            _ = pass.ContinueWith(static (done, state) =>
            {
                var rt = (AreaAiRuntime)state!;
                Interlocked.CompareExchange(ref rt.Pass, Task.CompletedTask, done);
            }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        public AreaAiRuntime()
        {
            Timing = AiTiming;
            Cadence = new(Timing);
            Budget = new() { Milliseconds = Timing.TickMilliseconds };
        }
    }
    static readonly Store<GameArea, AreaAiRuntime> AreaRuntimes = new();
    // One scheduler and one executor per area.
    static readonly Store<GameArea, AreaAiScheduler> AreaSchedulers = new();
    static readonly Store<GameArea, IntentExecutor> AreaExecutors = new();

    internal static AreaAiScheduler SchedulerFor(GameArea area) =>
        AreaSchedulers.GetValue(area, static a => new AreaAiScheduler(a));

    internal static IntentExecutor ExecutorFor(GameArea area) =>
        AreaExecutors.GetOrCreateValue(area);

    internal static AreaAiRuntime RuntimeFor(GameArea area) => AreaRuntimes.GetOrCreateValue(area);

    /// <summary>Cancels the action a body still owns and its cadence marker, for an interrupt that bumps
    /// <see cref="SpawnedMonster.ActionGeneration"/> or drops the target. Uses only live per-area state: a scripted
    /// actor with no runtime pays nothing.</summary>
    internal static void CancelMonsterAction(GameArea area, SpawnedMonster m, MonsterAiCadence? cadence = null)
    {
        MonsterSkills.InterruptTravel(m, area.Time);
        if (ClearKosisBeam(m) is { } beam)
        {
            if (!m.StageRunning) m.BusyUntil = area.Time;
            // King in the Mists ends a non-flinching channel with both 0x01ae and 0x01ac: a flinch packet (0x01d1,
            // sent separately when a stun lands) owns the actor and ends it without these. The beam's skill cannot be
            // stunned/knocked back while active, so an Energy Shield depletion interrupt is this non-flinch path.
            area.Delta.Add(m.ObjectId, InstanceProtocol.ChannelFinished(m.ObjectId, beam.Sequence), null);
            area.Delta.Add(m.ObjectId, InstanceProtocol.ActionEnded(m.ObjectId), null);
        }
        if (AreaExecutors.TryGetValue(area, out var executor)) executor.CancelOwned(m);
        if (cadence is null && AreaRuntimes.TryGetValue(area, out var runtime)) cadence = runtime.Cadence;
        cadence?.ClearPendingSwing(m);
        if (m.SwingGeneration is int swingGen) ClearOrdinaryTotemSwing(m, swingGen);
        m.SwingGeneration = null;
        m.QueuedActionGeneration = null;
    }

    /// <summary>Releases a body that died or left the area. Uses the live executor only.</summary>
    internal static void ForgetMonsterAction(GameArea area, SpawnedMonster m)
    {
        ClearKosisBeam(m);
        if (AreaExecutors.TryGetValue(area, out var executor)) executor.Forget(m);
    }

    /// <summary>A periodic live proof that the executor's ownership counts add up. It is opt-in through
    /// `Game_TRACE=ai` and runs once per ten seconds at the standard frame rate.</summary>
    static void TraceOwnership(GameArea area)
    {
        if (!ServerTrace.Ai) return;
        var scheduler = SchedulerFor(area);
        var executor = ExecutorFor(area);
        var runtime = RuntimeFor(area);
        var host = HostFor(area);
        long expected = executor.Completed + executor.Cancelled + executor.ActiveCount;
        string invariant = executor.Started == expected ? "ok" : $"BROKEN expected={expected}";
        Console.WriteLine($"[gateway] ai ownership area {area.Frame}: scheduler={scheduler.Count} "
            + $"planned={scheduler.Planned} "
            + $"budgetHits={runtime.Budget.Overruns} tickMs={runtime.Budget.LastMilliseconds:0.000} "
            + $"paths={runtime.Cadence.Paths.LastServed} pathDeferred={runtime.Cadence.Paths.Deferred} "
            + $"host={host.Pass.Passes} hostSkipped={host.Pass.Skipped} "
            + $"hostMs={host.Pass.LastMs:0.000} hostPeakMs={host.Pass.PeakMs:0.000} "
            + $"started={executor.Started} completed={executor.Completed} rejected={executor.Rejected} "
            + $"cancelled={executor.Cancelled} active={executor.ActiveCount} pending={executor.PendingCount} "
            + $"invariant={invariant}");
    }

    internal static void RegisterForScheduler(GameArea area, uint id, SpawnedMonster monster, double now) =>
        SchedulerFor(area).Register(MonsterBrains.Of(monster), monster, id, now);

    sealed class MonsterAreaStatBuffSync
    {
        public bool RebuildPending;
    }
    static readonly ConditionalWeakTable<SpawnedMonster.AreaBinding, MonsterAreaStatBuffSync> AreaStatBuffSyncs = new();
    const string AreaStatBuffsKey = "area_stat_buffs";

    public static void StartMonsterAi(GameArea area, Player player, object source)
    {
        var frames = player.Frames;
        var monsters = player.Area.Monsters;
        // The area's timing snapshot: a settings reload reaches areas created after it, not this one.
        var timing = RuntimeFor(area).Timing;
        area.Events.On<StatBuffsChanged>(e => SyncMonsterAreaStatBuffs(area, monsters, frames, e.Entity), source);
        area.Systems.Add("monster scheduler", AreaPhase.Ai, a =>
        {
            var scheduler = SchedulerFor(a);
            if (scheduler.Count > 0)
            {
                scheduler.PruneParked();
                if (scheduler.HasDue(a.Time))
                {
                    var players = frames.Players();
                    if (!timing.LevelOfDetail)
                        scheduler.Tick(a.Time, static (brain, now) => brain.NextThinkAt = now + MonsterAiCadence.StepSeconds, players);
                    else
                    {
                        scheduler.Tick(a.Time, (brain, now) =>
                            brain.NextThinkAt = now + (brain.Aggro || brain.State is not MonsterState.Idle
                                ? MonsterAiCadence.StepSeconds
                                : MonsterAiThink.Interval(brain, NearestPlayerCells(scheduler, brain, players, now), timing)), players);
                    }
                }
                else
                {
                    scheduler.ClearDue();
                }
            }
            if (a.Frame % 600 == 0) TraceOwnership(a);
        }, order: -1, source: source);
        area.Systems.Add("monster ai", AreaPhase.Ai, a => AreaMonsterAiNext(a, frames), source: source);
        area.Systems.Add("encounter host", AreaPhase.Ai, a => AreaEncountersNext(a, frames), order: 1, source: source);
    }

    /// <summary>The area's one AI pass on the new path. The scheduler has already opened the frame's due set; this pass
    /// plans exactly those brains, for the player each monster acts for, and sends each player's plan as that player.
    /// A player the area's rules no longer step is left out, as the per-player pass left it out.</summary>
    static void AreaMonsterAiNext(GameArea area, AreaFrames frames)
    {
        if (!CurrentGameWork) return;
        var runtime = RuntimeFor(area);
        // One pass at a time per area: its orders wait at their frame's gates, and the next pass waits for the last.
        if (DeferAreaPass(area, runtime)) return;
        List<(Player Player, PlayerUpdatesState Updates, MonsterAiPlan Plan)>? plans = null;
        runtime.Budget.Begin();
        runtime.Cadence.Paths.Begin();
        try
        {
            foreach (var peer in frames.Players())
            {
                if (!AreaAiPlayerCurrent(peer, out var updates)) continue;
                (plans ??= []).Add((peer, updates, PlanMonsterAiNext(area, peer, updates, runtime)));
            }
        }
        finally
        {
            runtime.Cadence.Paths.End();
            runtime.Budget.End();
        }
        if (plans is not null) runtime.StartPass(SendMonsterAiArea(runtime, plans));
    }

    /// <summary>Keeps the frame's due brains for the next frame when the area's previous pass still runs. Returns true
    /// when this frame is deferred; false when the pass may run.</summary>
    internal static bool DeferAreaPass(GameArea area, AreaAiRuntime runtime)
    {
        if (runtime.Pass.IsCompleted) return false;
        // The scheduler already moved these deadlines; keep the due set for the next frame.
        SchedulerFor(area).DeferDue(area.Time);
        return true;
    }

    static bool AreaAiPlayerCurrent(Player peer, out PlayerUpdatesState updates)
    {
        updates = null!;
        if (peer.Instance is null || peer.Closed || peer.LeavingArea || peer.PendingTransfer is not null || !peer.Connection.PlayerSent
            || peer.PlayerUpdatesState is not PlayerUpdatesState state || !PlayerUpdatesCurrent(peer, state)) return false;
        updates = state;
        return true;
    }

    // Planned as the player's loop planned: on their frame time (AreaTime) and output guard.
    static MonsterAiPlan PlanMonsterAiNext(GameArea area, Player peer, PlayerUpdatesState updates, AreaAiRuntime runtime)
    {
        var (context, guard) = (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value);
        AreaUpdateContext.Value = updates;
        Program.ProjectileOutputGuard.Value = () => PlayerUpdatesCurrent(peer, updates);
        double now = Math.Max(ProjectileWorldTime(peer), AreaTime(peer));
        var scheduler = SchedulerFor(area);
        try
        {
            using (ProjectileMutation(peer, phase: "ai"))
                return MonsterAiPass.Run(peer, runtime.Cadence, now, clocked: false,
                    think: (_, m) => AiThinkAllowed(runtime.Budget, scheduler, m, now));
        }
        finally { (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value) = (context, guard); }
    }

    /// <summary>Whether the scheduler has this monster's think this frame and the frame's budget can still plan it. A
    /// budget-denied brain is put back at <paramref name="now"/>, so it keeps its place for the next frame instead of
    /// waiting out its LOD interval.</summary>
    internal static bool AiThinkAllowed(AiTickBudget budget, AreaAiScheduler scheduler, SpawnedMonster monster, double now)
    {
        if (!ThinkNow(scheduler, monster, now)) return false;
        if (budget.Allow()) return true;
        if (MonsterBrains.Find(monster) is { } brain) scheduler.Defer(brain, now);
        return false;
    }

    /// <summary>Whether the area scheduler has this monster's think this frame. Monsters without a brain entry (minions,
    /// scripted actors, anything spawned before registration) keep thinking, as they did before the scheduler.</summary>
    internal static bool ThinkNow(AreaAiScheduler scheduler, SpawnedMonster monster, double now) =>
        MonsterBrains.Find(monster) is not { } brain || scheduler.IsDue(brain, now);

    internal static bool ThinkNow(GameArea area, SpawnedMonster monster, double now) =>
        ThinkNow(SchedulerFor(area), monster, now);

    /// <summary>The Chebyshev distance from a brain's body to the nearest player, or infinity when the body is gone.
    /// Chebyshev matches the wake zone's square.</summary>
    static double NearestPlayerCells(AreaAiScheduler scheduler, MonsterBrain brain, Player[] players, double now)
    {
        if (!scheduler.TryBody(brain, out var body)) return double.PositiveInfinity;
        var at = body.Walk.Position(now);
        double best = double.PositiveInfinity;
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i].PlayerLife == 0) continue;
            var pos = players[i].Walk.Position(now);
            double d = Math.Max(Math.Abs((long)at.X - pos.X), Math.Abs((long)at.Y - pos.Y));
            if (d < best) best = d;
        }
        return best;
    }

    /// <summary>A player hit lands on a monster: an idle LOD brain thinks now, as a damage event wakes a sleeping body.</summary>
    internal static void MonsterHitWakes(Player player, uint id, SpawnedMonster monster, double now)
    {
        // The hit can apply a debuff after this frame's movement snapshot.
        if (Activities.TryGetValue(player.Area, out var activity)) activity.HitTargets.Add(id);
        MonsterBrains.Wake(monster, now);
        if (MonsterBrains.Find(monster) is { } brain && AreaSchedulers.TryGetValue(player.Area, out var scheduler))
            scheduler.Resume(brain, now);
    }

    static async Task SendMonsterAiArea(AreaAiRuntime runtime,
        List<(Player Player, PlayerUpdatesState Updates, MonsterAiPlan Plan)> plans)
    {
        try
        {
            foreach (var (peer, updates, plan) in plans)
                await AsPlayer(peer, updates, async () =>
                {
                    await SendMonsterAiPlan(peer, runtime.Cadence, plan);
                    // The next pass's upkeep, before its plan as in the AI loop.
                    await MonsterAiUpkeep(peer);
                });
        }
        finally
        {
            plans.Clear();
        }
    }

    /// <summary>Projects <see cref="AreaStatBuffs"/> changes onto a monster's temporary stat layer.
    /// Monsters without active <see cref="AreaStatBuffs"/> never receive <see cref="StatBuffsChanged"/> (zero-alloc hot path).</summary>
    public static void SyncMonsterAreaStatBuffs(GameArea area, MonsterTable monsters, AreaFrames? frames, EntityId entity)
    {
        if (!monsters.TryGetValue(entity.Value, out var monster) || monster.Binding is not { } binding
            || !ReferenceEquals(binding.Area, area) || binding.Id != entity.Value) return;
        var combined = area.CombinedStatBuffs(entity);
        int beforeMovementPct = monster.Effects.MovementPct;
        if (combined is { Count: > 0 })
            monster.SetTemporaryStats(AreaStatBuffsKey, combined);
        else if (!monster.RemoveTemporaryStats(AreaStatBuffsKey))
            return;
        var sync = AreaStatBuffSyncs.GetValue(binding, static _ => new());
        if (!sync.RebuildPending)
        {
            sync.RebuildPending = true;
            monster.AfterStatsRebuild((_, after) =>
            {
                sync.RebuildPending = false;
                if (!ReferenceEquals(monster.Binding, binding)) return;
                SyncMonsterStatEffectsChange(area, frames, entity.Value, monster, beforeMovementPct, after);
            });
        }
        NotifyMonsterPresentationChanged(monster);
    }

    internal static void SyncMonsterStatEffectsChange(GameArea area, AreaFrames? frames, uint monsterId, SpawnedMonster monster,
        int beforeMovementPct, MonsterModEffects after)
    {
        if (beforeMovementPct != after.MovementPct && !monster.Dead && monster.Life > 0)
        {
            double now = area.Time;
            int speed = (int)Math.Round(100 * (MonsterActionFactor(monster, now, freeze: false) - 1));
            var (groundTar, groundOil) = ProjectileSession.GroundSlow(area, monster, now);
            SyncMonsterWalkLocked(area, monsterId, monster, now, speed,
                ToxicWalkFactor(monster), BearTrapWalkFactor(monster, now), EnsnaredWalkFactor(monster, now),
                MonsterGroundHinder(area, monster, now), StepMonsterGraspingVinesLocked(area, monsterId, monster, now),
                MonsterLifeMovementPct(monster) != 0,
                after.MovementPct != monster.Mods.Effects.MovementPct,
                tarSlow: Math.Max(BlockTarSlowPct(area, monster, now), groundTar) + groundOil);
        }
        if (monster.Attack is not null && ResolveAreaView(area, frames) is { } swingView && ReferenceEquals(swingView.Area, area))
            SendAttackerSlows(swingView, monsterId);
    }

    static Player? ResolveAreaView(GameArea area, AreaFrames? frames)
    {
        if (frames is not null)
            return ReferenceEquals(frames.Area, area) ? frames.View : null;
        foreach (var (liveArea, liveView) in AreaFrames.LiveAreas())
            if (ReferenceEquals(liveArea, area))
                return liveView;
        return null;
    }


    // The plan's records and actions, sent as the AI loop sent them: each order built at its frame's gate.
    internal static async Task SendMonsterAiPlan(Player player, MonsterAiCadence cadence, MonsterAiPlan plan)
    {
        bool swingsDispatched = false;
        try
        {
            if (plan.Knockbacks is { } knockbacks)
                foreach (var (id, monster, at, log) in knockbacks)
                    await Send(player, [], log, atGate: () => ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), monster)
                        ? MonsterPositionCorrection(id, monster, at) : null);
            if (plan.Slides is { } slides)
                foreach (var (id, monster, at, seconds, generation, log) in slides)
                    await SendWorldRecord(player, id, () => ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), monster)
                        && !monster.Dead && monster.Life > 0
                        && monster.ActionGeneration == generation
                        && monster.KnockbackPending is null && monster.NativeKnockbackPending is null
                        ? InstanceProtocol.MoveTo(id, at.X, at.Y, seconds, InstanceProtocol.FollowTerrain) : null, log);
            foreach (var intent in MonsterIntents.PreludeFromPlan(plan))
            {
                if (intent.Kind == MonsterActionIntentKind.Ailment)
                    await Send(player, intent.Packet!, intent.Log);
                else
                    await SendWorldRecord(player, intent.Id, InstanceProtocol.ActionEnded(intent.Id),
                        ServerTrace.Ai ? $"0x01ac monster 0x{intent.Id:x} action ended" : null);
            }
            await SendMonsterAiOrders(player, plan);
            await SendMonsterTrails(player, plan);
            if (plan.TricksterWalls is { } walls)
                foreach (var (id, monster, from, aim) in walls)
                {
                    using var mutation = ProjectileMutation(player);
                    if (MonsterPresent(player, id, monster))
                    {
                        var attack = BossKits.AttackFor(player, monster.Variety!, monster.Level, TricksterFrostWall, 0);
                        PlaceMonsterFrostWall(player, id, monster, attack, TricksterFrostWall, from, aim, monster.NextSequence());
                    }
                }
            swingsDispatched = await MonsterAiActions(player, cadence, plan);
        }
        finally
        {
            if (!swingsDispatched) CompletePendingPlanSwings(cadence, plan);
        }
    }

    static void CompletePendingPlanSwings(MonsterAiCadence cadence, MonsterAiPlan plan)
    {
        foreach (var (_, m, action) in plan.Swings) CompleteInterruptedPlannedSwing(cadence, m, action);
        foreach (var (_, m, action, _) in plan.ArrivedSwings) CompleteInterruptedPlannedSwing(cadence, m, action);
        foreach (var (_, m, action, _, _) in plan.WeaponSwings) CompleteInterruptedPlannedSwing(cadence, m, action);
        foreach (var (_, m, action, _) in plan.DecoySwings) CompleteInterruptedPlannedSwing(cadence, m, action);
    }

    static void CompleteInterruptedPlannedSwing(MonsterAiCadence cadence, SpawnedMonster m, int action)
    {
        ClearOrdinaryTotemSwing(m, action);
        cadence.CompleteSwing(m, action);
        if (m.SwingGeneration == action) m.SwingGeneration = null;
        if (m.QueuedActionGeneration == action) m.QueuedActionGeneration = null;
    }

    static async Task SendMonsterTrails(Player player, MonsterAiPlan plan)
    {
        if (plan.ArcticTrails is not { } trails) return;
        foreach (var (owner, at, seconds) in trails)
            await MonsterSkills.PlaceArcticTrail(player, owner, at, seconds);
    }

    // The pass's upkeep, before its plan as in the AI loop: summons running out, traps, markers, grounds, debuffs.
    static async Task MonsterAiUpkeep(Player player)
    {
        var roster = Roster(player.Area);
        if (Math.Min(roster.NextExpiry, roster.DormantNextExpiry) <= AreaTime(player))
            await ExpireSummonedMonsters(player);
        await TickMercenaryWitheringStep(player);
        if (IsMonsterRunner(player)) TickMercenaryOfferings(player.Area, AreaTime(player));
        MonsterSkills.TickHostileFlameLinks(player);
        await MonsterTrapsTick(player);
        await MonsterMarkersTick(player);
        await HostileGroundsTick(player);
        await PlayerDebuffsTick(player);
        if (IncomingHitTriggersPending(player))
            ReleaseDamageTakenTriggers(player, ProjectilesFor(player));
        player.Connection.Performance.MaybeLog(player.Connection.Remote);
    }

    // What the pass starts besides its orders: boss bars, swings (each waits for its contact on the player's frames).
    static async Task<bool> MonsterAiActions(Player player, MonsterAiCadence cadence, MonsterAiPlan plan)
    {
        var actions = MonsterIntents.ActionsFromPlan(plan);
        if (actions.Length == 0) return true;
        var executor = ExecutorFor(player.Area);
        bool checkedAfterBossBars = false;
        foreach (var intent in actions)
        {
            if (intent.Kind != MonsterActionIntentKind.BossBar && !checkedAfterBossBars)
            {
                if (!CurrentGameWork) return false;
                checkedAfterBossBars = true;
            }
            switch (intent.Kind)
            {
                case MonsterActionIntentKind.BossBar:
                    var (bossId, boss) = (intent.Id, intent.Monster!);
                    if (!MonsterPresent(player, bossId, boss)) continue;
                    BossBars(player).Add(bossId);
                    await ShowBossLifeBar(bossId, boss, player);
                    break;
                case MonsterActionIntentKind.Swing:
                    var (swingId, swingMonster, swingAction) = (intent.Id, intent.Monster!, intent.Action);
                    if (executor.Start(swingMonster, swingAction,
                            () => RunPlannedMonsterSwing(player, cadence, swingId, swingMonster, swingAction)) is null)
                        CompleteInterruptedPlannedSwing(cadence, swingMonster, swingAction);
                    break;
                case MonsterActionIntentKind.ArrivedSwing:
                    var (arrivedId, arrivedMonster, arrivedAction, begunAt) =
                        (intent.Id, intent.Monster!, intent.Action, intent.BegunAt);
                    if (executor.Start(arrivedMonster, arrivedAction,
                            () => RunPlannedMonsterSwing(player, cadence, arrivedId, arrivedMonster, arrivedAction, begunAt)) is null)
                        CompleteInterruptedPlannedSwing(cadence, arrivedMonster, arrivedAction);
                    break;
                case MonsterActionIntentKind.MinionSwing:
                    StartMinionSwing(player, intent.Minion!);
                    break;
                case MonsterActionIntentKind.WeaponSwing:
                    _ = RunPlannedRampageWeaponSwing(player, cadence, intent.Id, intent.Monster!, intent.Action,
                        intent.Target, intent.Weapon!);
                    break;
                case MonsterActionIntentKind.DecoySwing:
                    _ = RunDecoySwing(player, cadence, intent.Id, intent.Monster!, intent.Action, intent.Totem!);
                    break;
            }
        }
        return true;
    }

    static void UseAiView(Player player, PlayerUpdatesState updates)
    {
        var guard = updates.OutputGuard ??= () => PlayerUpdatesCurrent(player, updates);
        if (!ReferenceEquals(AreaUpdateContext.Value, updates)) AreaUpdateContext.Value = updates;
        if (!ReferenceEquals(Program.ProjectileOutputGuard.Value, guard)) Program.ProjectileOutputGuard.Value = guard;
        if (!ReferenceEquals(Program.ActingPlayer.Value, player)) Program.ActingPlayer.Value = player;
    }

    // The original aim and action clock survive a party member dying or leaving mid-cast.
    // Retry only the wait, through another live view of that same area. A stun, a dead
    // caster, a new generation or a rules change still cancels the contact.
    internal static async ValueTask<Player?> WaitSharedMonsterAction(Player player, uint id,
        SpawnedMonster monster, int action, double until, SpawnedMonster.AreaBinding? binding = null)
    {
        var frames = player.Frames;
        bool Bound() => binding is null || ReferenceEquals(binding, monster.Binding);
        if (monster.ActionGeneration != action || !Bound()) return null;
        monster.SharedActionGeneration = action;
        while (CurrentGameRules)
        {
            try
            {
                if (await WaitMonsterActionTime(player, id, monster, action, until)) return Bound() ? player : null;
            }
            catch (OperationCanceledException) when (AreaUpdateContext.Value?.Stop.IsCancellationRequested == true) { }
            if (!CurrentGameRules || !Bound() || monster.Dead || monster.Life == 0 || monster.ActionGeneration != action
                || player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && player.PendingTransfer is null)
                break;
            var previous = player;
            foreach (var peer in frames.Players())
                if (!ReferenceEquals(peer, previous) && peer.PlayerLife > 0 && ReferenceEquals(peer.Frames, frames)
                    && ContinueMonsterAction(ref player, peer)) break;
            if (ReferenceEquals(previous, player)) break;
        }
        return null;
    }

    // The frame schedule and output guard are async-local. Bind them in the caller
    // as well as in the wait so subsequent contacts use the same live connection.
    internal static bool ContinueMonsterAction(ref Player player, Player? next)
    {
        if (next is null) return false;
        if (ReferenceEquals(player, next)) return true;
        if (!AreaAiPlayerCurrent(next, out var updates)) return false;
        player = next;
        UseAiView(next, updates);
        return true;
    }

    // A replacement view keeps the clock running, but join order cannot decide who
    // the landing hits. Only after a handoff, use the nearest eligible player at contact.
    // The skill still checks its own reach and applies ground at the original aim.
    internal static void SelectTravelRecipient(ref Player player, uint originalTarget, SpawnedMonster monster,
        (int X, int Y) landing)
    {
        if (player.Id == originalTarget) return;
        Player? nearest = null;
        double best = double.PositiveInfinity;
        foreach (var peer in player.Frames.Players())
        {
            if (!ReferenceEquals(peer.Frames, player.Frames) || !AreaAiPlayerCurrent(peer, out _)
                || !ReferenceEquals(peer.Area, player.Area) || peer.PlayerLife == 0 || peer.Paused || peer.Immune
                || !monster.CanFight(peer) || InGracePeriod(peer)) continue;
            double distance = Dist(landing, peer.Walk.Position(AreaTime(peer)));
            if (nearest is null || distance < best || distance == best && peer.Id < nearest.Id)
                (nearest, best) = (peer, distance);
        }
        if (nearest is not null) ContinueMonsterAction(ref player, nearest);
    }

    // Work of the area's pass that sends, run as the player's: on their frame waits (AreaUpdateContext) and output guard.
    static async Task AsPlayer(Player player, PlayerUpdatesState updates, Func<Task> work)
    {
        UseAiView(player, updates);
        try { await work(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[gateway] {player.Connection.Remote} area AI work failed: {ServerLog.Describe(ex)}"); }
    }
}
