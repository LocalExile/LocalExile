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
        public readonly List<MonsterBrain> DueBrains = [];
        public Player[] FramePlayers = [];
        public long DueStamp = 1;
        public long Planned;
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
    internal static IntentExecutor ExecutorFor(World area)
    {
        if (area.AiExecutorSlot is IntentExecutor existing) return existing;
        var created = new IntentExecutor();
        area.AiExecutorSlot = created;
        return created;
    }

    internal static AreaAiRuntime RuntimeFor(World area)
    {
        if (area.AiRuntimeSlot is AreaAiRuntime existing) return existing;
        var created = new AreaAiRuntime();
        area.AiRuntimeSlot = created;
        return created;
    }

    /// <summary>Cancels the action a body still owns and its cadence marker, for an interrupt that bumps
    /// <see cref="SpawnedMonster.ActionGeneration"/> or drops the target. Uses only live per-area state: a scripted
    /// actor with no runtime pays nothing.</summary>
    internal static void CancelMonsterAction(World area, SpawnedMonster m, MonsterAiCadence? cadence = null)
    {
        if (area.AiExecutorSlot is IntentExecutor executor) executor.CancelOwned(m);
        if (cadence is null && area.AiRuntimeSlot is AreaAiRuntime runtime) cadence = runtime.Cadence;
        cadence?.ClearPendingSwing(m);
        if (m.SwingGeneration is int swingGen) ClearOrdinaryTotemSwing(m, swingGen);
        m.SwingGeneration = null;
    }

    /// <summary>Releases a body that died or left the area. Uses the live executor only.</summary>
    internal static void ForgetMonsterAction(World area, SpawnedMonster m)
    {
        if (area.AiExecutorSlot is IntentExecutor executor) executor.Forget(m);
    }

    /// <summary>A periodic live proof that the executor's ownership counts add up. It is opt-in through
    /// `Game_TRACE=ai` and runs once per ten seconds at the standard frame rate.</summary>
    static void TraceOwnership(World area)
    {
        if (!ServerTrace.Ai) return;
        var executor = ExecutorFor(area);
        var runtime = RuntimeFor(area);
        var host = HostFor(area);
        long expected = executor.Completed + executor.Cancelled + executor.ActiveCount;
        string invariant = executor.Started == expected ? "ok" : $"BROKEN expected={expected}";
        Console.WriteLine($"[gateway] ai ownership area {area.Frame}: awake={area.EntityManager.AwakeCount} "
            + $"planned={runtime.Planned} "
            + $"budgetHits={runtime.Budget.Overruns} tickMs={runtime.Budget.LastMilliseconds:0.000} "
            + $"paths={runtime.Cadence.Paths.LastServed} pathDeferred={runtime.Cadence.Paths.Deferred} "
            + $"host={host.Pass.Passes} hostSkipped={host.Pass.Skipped} "
            + $"hostMs={host.Pass.LastMs:0.000} hostPeakMs={host.Pass.PeakMs:0.000} "
            + $"started={executor.Started} completed={executor.Completed} rejected={executor.Rejected} "
            + $"cancelled={executor.Cancelled} active={executor.ActiveCount} pending={executor.PendingCount} "
            + $"invariant={invariant}");
    }

    internal static void RegisterForScheduler(World area, uint id, SpawnedMonster monster, double now)
    {
        var brain = MonsterBrains.Of(monster);
        brain.Body = monster;
        brain.ObjectId = id;
        brain.NextThinkAt = now;
        var ai = monster.AiComp;
        ai.Brain = brain;
        ai.NextThinkAt = now;
        ai.ThinkHandler = StepMonsterAiComponent;
    }

    /// <summary>Native per-entity <see cref="MonsterAiComponent.Update(float)"/> handler executed directly inside
    /// <see cref="World.Step"/>'s awake-entity loop (zero external scheduler pass or priority-queue churn).</summary>
    static void StepMonsterAiComponent(Entity entity, double now)
    {
        var area = entity.World;
        if (area.AiRuntimeSlot is not AreaAiRuntime runtime) return;
        if (entity.MonsterComp is not { } mc || entity.MonsterAi is not { } ai) return;
        var body = mc.Body;
        if (body.Dead || body.Life == 0) return;
        var brain = ai.Brain as MonsterBrain ?? MonsterBrains.Find(body);
        if (brain is null || brain.State == MonsterState.Dead) return;
        ai.Brain = brain;

        double dueAt = Math.Min(ai.NextThinkAt, brain.NextThinkAt);
        if (!MonsterAiCadence.Due(now, dueAt)) return;

        brain.DueStamp = runtime.DueStamp;
        runtime.DueBrains.Add(brain);
        runtime.Planned++;

        double next;
        if (!runtime.Timing.LevelOfDetail || brain.Aggro || brain.State is not MonsterState.Idle)
        {
            next = now + MonsterAiCadence.StepSeconds;
        }
        else
        {
            next = now + MonsterAiThink.Interval(brain, NearestPlayerCells(body, runtime.FramePlayers, now), runtime.Timing);
        }
        if (next <= now) next = now + Math.Max(0.001, MonsterAiCadence.StepSeconds);
        brain.NextThinkAt = next;
        ai.NextThinkAt = next;
    }

    sealed class MonsterAreaStatBuffSync
    {
        public bool RebuildPending;
    }
    static readonly ConditionalWeakTable<SpawnedMonster, MonsterAreaStatBuffSync> AreaStatBuffSyncs = new();
    const string AreaStatBuffsKey = "area_stat_buffs";

    public static void StartMonsterAi(World area, Player player, object source)
    {
        var frames = player.Frames;
        var monsters = player.Area.Monsters;
        _ = RuntimeFor(area);
        area.Events.On<StatBuffsChanged>(e => SyncMonsterAreaStatBuffs(area, monsters, frames, e.Entity), source);
        // Pre-entity stage opens this frame's DueStamp + player snapshot so MonsterAiComponent.Update(dt) runs natively inside World.Step!
        area.AddTick("monster ai frame", WorldTickStage.Input, a =>
        {
            var runtime = RuntimeFor(a);
            runtime.DueStamp++;
            runtime.DueBrains.Clear();
            runtime.FramePlayers = frames.Players();
            if (a.Frame % 600 == 0) TraceOwnership(a);
        }, order: -1, source: source);
        area.AddTick("monster ai", WorldTickStage.PostEntities, a => AreaMonsterAiNext(a, frames), order: 0, source: source);
        area.AddTick("encounter host", WorldTickStage.PostEntities, a => AreaEncountersNext(a, frames), order: 1, source: source);
    }

    /// <summary>The area's one AI pass on the new path. The scheduler has already opened the frame's due set; this pass
    /// plans exactly those brains, for the player each monster acts for, and sends each player's plan as that player.</summary>
    static void AreaMonsterAiNext(World area, AreaFrames frames)
    {
        if (!CurrentGameWork) return;
        var runtime = RuntimeFor(area);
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

    /// <summary>Keeps the frame's due brains for the next frame when the area's previous pass still runs.</summary>
    internal static bool DeferAreaPass(World area, AreaAiRuntime runtime)
    {
        if (runtime.Pass.IsCompleted) return false;
        double now = area.Time;
        for (int i = 0; i < runtime.DueBrains.Count; i++)
        {
            var brain = runtime.DueBrains[i];
            brain.NextThinkAt = now;
            if (brain.Body?.Entity?.MonsterAi is { } ai) ai.Defer(now);
        }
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

    static MonsterAiPlan PlanMonsterAiNext(World area, Player peer, PlayerUpdatesState updates, AreaAiRuntime runtime)
    {
        var (context, guard) = (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value);
        AreaUpdateContext.Value = updates;
        Program.ProjectileOutputGuard.Value = () => PlayerUpdatesCurrent(peer, updates);
        double now = Math.Max(ProjectileWorldTime(peer), AreaTime(peer));
        try
        {
            using (ProjectileMutation(peer, phase: "ai"))
                return MonsterAiPass.Run(peer, runtime.Cadence, now, clocked: false,
                    think: (_, m) => AiThinkAllowed(runtime, m, now));
        }
        finally { (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value) = (context, guard); }
    }

    internal static bool AiThinkAllowed(AreaAiRuntime runtime, SpawnedMonster monster, double now)
    {
        if (!ThinkNow(runtime, monster, now)) return false;
        if (runtime.Budget.Allow()) return true;
        if (MonsterBrains.Find(monster) is { } brain)
        {
            brain.NextThinkAt = now;
            if (monster.Entity?.MonsterAi is { } ai) ai.Defer(now);
        }
        return false;
    }

    internal static bool ThinkNow(AreaAiRuntime runtime, SpawnedMonster monster, double now) =>
        MonsterBrains.Find(monster) is not { } brain
        || brain.DueStamp == runtime.DueStamp
        || brain.NextThinkAt <= now;

    internal static bool ThinkNow(World area, SpawnedMonster monster, double now) =>
        ThinkNow(RuntimeFor(area), monster, now);

    static double NearestPlayerCells(SpawnedMonster body, Player[] players, double now)
    {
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
        MonsterBrains.Wake(monster, now);
        if (monster.Entity?.MonsterAi is { } ai) ai.Defer(now);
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
    public static void SyncMonsterAreaStatBuffs(World area, MonsterTable monsters, AreaFrames? frames, EntityId entity)
    {
        if (!monsters.TryGetValue(entity.Value, out var monster)) return;
        var combined = area.CombinedStatBuffs(entity);
        int beforeMovementPct = monster.Effects.MovementPct;
        if (combined is { Count: > 0 })
            monster.SetTemporaryStats(AreaStatBuffsKey, combined);
        else if (!monster.RemoveTemporaryStats(AreaStatBuffsKey))
            return;
        var sync = AreaStatBuffSyncs.GetValue(monster, static _ => new());
        if (!sync.RebuildPending)
        {
            sync.RebuildPending = true;
            monster.AfterStatsRebuild((_, after) =>
            {
                sync.RebuildPending = false;
                if (beforeMovementPct != after.MovementPct && !monster.Dead && monster.Life > 0)
                {
                    double now = area.Time;
                    int speed = (int)Math.Round(100 * (MonsterActionFactor(monster, now, freeze: false) - 1));
                    SyncMonsterWalkLocked(area, entity.Value, monster, now, speed,
                        ToxicWalkFactor(monster), BearTrapWalkFactor(monster, now), EnsnaredWalkFactor(monster, now),
                        MonsterGroundHinder(area, monster, now), StepMonsterGraspingVinesLocked(area, entity.Value, monster, now),
                        MonsterOnLowLife(monster) && after[Stat.MovementVelocityPlusPctWhenOnLowLife] != 0,
                        after.MovementPct != monster.Mods.Effects.MovementPct,
                        tarSlow: BlockTarSlowPct(area, monster, now));
                }
                if (frames?.View is { } swingView && monster.Attack is not null)
                    SendAttackerSlows(swingView, entity.Value);
            });
        }
        monster.PresentationChanged?.Invoke();
    }


    // The plan's records and actions, sent as the AI loop sent them: each order built at its frame's gate.
    internal static async Task SendMonsterAiPlan(Player player, MonsterAiCadence cadence, MonsterAiPlan plan)
    {
        bool swingsDispatched = false;
        try
        {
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
        await ExpireSummonedMonsters(player);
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
        AreaUpdateContext.Value = updates;
        Program.ProjectileOutputGuard.Value = () => PlayerUpdatesCurrent(player, updates);
        Program.ActingPlayer.Value = player;
    }

    // The original aim and action clock survive a party member dying or leaving mid-cast.
    // Retry only the wait, through another live view of that same area. A stun, a dead
    // caster, a new generation or a rules change still cancels the contact.
    internal static async ValueTask<Player?> WaitSharedMonsterAction(Player player, uint id,
        SpawnedMonster monster, int action, double until)
    {
        var frames = player.Frames;
        if (monster.ActionGeneration != action) return null;
        monster.SharedActionGeneration = action;
        while (CurrentGameRules)
        {
            try
            {
                if (await WaitMonsterActionTime(player, id, monster, action, until)) return player;
            }
            catch (OperationCanceledException) when (AreaUpdateContext.Value?.Stop.IsCancellationRequested == true) { }
            if (!CurrentGameRules || monster.Dead || monster.Life == 0 || monster.ActionGeneration != action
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

    // Work of the area's pass that sends, run as the player's: on their frame waits (AreaUpdateContext) and output guard.
    static async Task AsPlayer(Player player, PlayerUpdatesState updates, Func<Task> work)
    {
        UseAiView(player, updates);
        try { await work(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[gateway] {player.Connection.Remote} area AI work failed: {ServerLog.Describe(ex)}"); }
    }
}
