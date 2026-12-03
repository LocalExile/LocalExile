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
    // Each player's pass: its cadence, and the sending of the last plan (never two at once).
    sealed class AreaAi
    {
        public readonly MonsterAiCadence Cadence = new();
        public Task Pass = Task.CompletedTask;
    }
    static readonly ConditionalWeakTable<Player, AreaAi> AreaAis = new();
    // The new path's area-owned pass: one AI cadence and one serialized send per area, not per player.
    sealed class AreaAiRuntime
    {
        public readonly MonsterAiCadence Cadence = new();
        public readonly AiTickBudget Budget = new();
        public Task Pass = Task.CompletedTask;
    }
    static readonly RuleTable<GameArea, AreaAiRuntime> AreaRuntimes = new();
    // One scheduler per area. It is a shadow path until the first action wiring: it exercises cadence and body
    // ownership without changing a decision or a packet.
    static readonly RuleTable<GameArea, AreaAiScheduler> AreaSchedulers = new();
    static readonly RuleTable<GameArea, IntentExecutor> AreaExecutors = new();

    internal static AreaAiScheduler SchedulerFor(GameArea area) =>
        AreaSchedulers.GetValue(area, static a => new AreaAiScheduler(a));

    internal static IntentExecutor ExecutorFor(GameArea area) =>
        AreaExecutors.GetOrCreateValue(area);

    static AreaAiRuntime RuntimeFor(GameArea area) => AreaRuntimes.GetOrCreateValue(area);

    /// <summary>A periodic live proof that the executor's ownership counts add up. It is opt-in through
    /// `Game_TRACE=ai` and runs once per ten seconds at the standard frame rate.</summary>
    static void TraceOwnership(GameArea area)
    {
        if (!ServerTrace.Ai) return;
        var scheduler = SchedulerFor(area);
        var executor = ExecutorFor(area);
        var runtime = RuntimeFor(area);
        long expected = executor.Completed + executor.Cancelled + executor.ActiveCount;
        string invariant = executor.Started == expected ? "ok" : $"BROKEN expected={expected}";
        Console.WriteLine($"[gateway] ai ownership area {area.Frame}: scheduler={scheduler.Count} "
            + $"planned={scheduler.Planned} lod={(MonsterAiLodEnabled ? 1 : 0)} "
            + $"budgetHits={runtime.Budget.Overruns} tickMs={runtime.Budget.LastMilliseconds:0.000} "
            + $"paths={runtime.Cadence.Paths.LastServed} pathDeferred={runtime.Cadence.Paths.Deferred} "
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
    static readonly ConditionalWeakTable<SpawnedMonster, MonsterAreaStatBuffSync> AreaStatBuffSyncs = new();
    const string AreaStatBuffsKey = "area_stat_buffs";

    public static void StartMonsterAi(GameArea area, Player player, object source)
    {
        var frames = player.Frames;
        var monsters = player.Area.Monsters;
        area.Events.On<StatBuffsChanged>(e => SyncMonsterAreaStatBuffs(area, monsters, frames, e.Entity), source);
        area.Systems.Add("monster scheduler", AreaPhase.Ai, a =>
        {
            if (!MonsterAiNextEnabled) return;
            var scheduler = SchedulerFor(a);
            var players = frames.Players();
            scheduler.Tick(a.Time, (brain, now) =>
                brain.NextThinkAt = now + MonsterAiThink.Interval(brain, NearestPlayerCells(scheduler, brain, players, now)));
            if (a.Frame % 600 == 0) TraceOwnership(a);
        }, order: -1, source: source);
        area.Systems.Add("monster ai", AreaPhase.Ai, a =>
        {
            if (MonsterAiNextEnabled) AreaMonsterAiNext(a, frames);
            else foreach (var peer in frames.Players()) AreaMonsterAi(a, peer);
        }, source: source);
    }

    /// <summary>The area's one AI pass on the new path. The scheduler has already opened the frame's due set; this pass
    /// plans exactly those brains, for the player each monster acts for, and sends each player's plan as that player.
    /// A player the area's rules no longer step is left out, as the per-player pass left it out.</summary>
    static void AreaMonsterAiNext(GameArea area, AreaFrames frames)
    {
        if (!CurrentGameWork) return;
        var runtime = RuntimeFor(area);
        // One pass at a time per area: its orders wait at their frame's gates, and the next pass waits for the last.
        if (!runtime.Pass.IsCompleted) return;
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
        if (plans is not null) runtime.Pass = SendMonsterAiArea(runtime, plans);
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
                    think: (_, m) => ThinkNow(scheduler, m, now) && runtime.Budget.Allow());
        }
        finally { (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value) = (context, guard); }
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
    internal static void MonsterHitWakes(Player player, uint id, SpawnedMonster monster, double now) =>
        MonsterBrains.Wake(monster, now);

    static async Task SendMonsterAiArea(AreaAiRuntime runtime,
        List<(Player Player, PlayerUpdatesState Updates, MonsterAiPlan Plan)> plans)
    {
        foreach (var (peer, updates, plan) in plans)
            await AsPlayer(peer, updates, async () =>
            {
                await SendMonsterAiPlan(peer, runtime.Cadence, plan);
                // The next pass's upkeep, before its plan as in the AI loop.
                await MonsterAiUpkeep(peer);
            });
    }

    /// <summary>Projects <see cref="AreaStatBuffs"/> changes onto a monster's temporary stat layer.
    /// Monsters without active <see cref="AreaStatBuffs"/> never receive <see cref="StatBuffsChanged"/> (zero-alloc hot path).</summary>
    public static void SyncMonsterAreaStatBuffs(GameArea area, MonsterTable monsters, AreaFrames? frames, EntityId entity)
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
                        after.MovementPct != monster.Mods.Effects.MovementPct);
                }
                if (frames?.View is { } swingView && monster.Attack is not null)
                    SendAttackerSlows(swingView, entity.Value);
            });
        }
        monster.PresentationChanged?.Invoke();
    }


    static void AreaMonsterAi(GameArea area, Player peer)
    {
        if (!CurrentGameWork || peer.Instance is null || peer.Closed || peer.LeavingArea || peer.PendingTransfer is not null || !peer.Connection.PlayerSent
            || peer.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(peer, updates)) return;
        var ai = AreaAis.GetValue(peer, _ => new());
        // The last pass is still sending (each order waits for its frame's gate): as in the AI loop, the next waits.
        if (!ai.Pass.IsCompleted) return;
        MonsterAiPlan plan;
        // Planned as the player's loop planned: on their frame time (AreaTime) and output guard.
        var (context, guard) = (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value);
        AreaUpdateContext.Value = updates;
        Program.ProjectileOutputGuard.Value = () => PlayerUpdatesCurrent(peer, updates);
        try
        {
            using (ProjectileMutation(peer, phase: "ai"))
                plan = PlanMonsterAi(peer, ai.Cadence, Math.Max(ProjectileWorldTime(peer), AreaTime(peer)));
        }
        finally { (AreaUpdateContext.Value, Program.ProjectileOutputGuard.Value) = (context, guard); }
        ai.Pass = AsPlayer(peer, updates, async () =>
        {
            await SendMonsterAiPlan(peer, ai.Cadence, plan);
            // The next pass's upkeep, before its plan as in the AI loop.
            await MonsterAiUpkeep(peer);
        });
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
        cadence.CompleteSwing(m, action);
        if (m.SwingGeneration == action) m.SwingGeneration = null;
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
        IntentExecutor? executor = MonsterAiNextEnabled ? ExecutorFor(player.Area) : null;
        bool checkedAfterBossBars = false;
        foreach (var intent in MonsterIntents.ActionsFromPlan(plan))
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
                    if (executor is not null)
                    {
                        var (swingId, swingMonster, swingAction) = (intent.Id, intent.Monster!, intent.Action);
                        executor.Start(swingMonster, swingAction,
                            () => RunPlannedMonsterSwing(player, cadence, swingId, swingMonster, swingAction));
                    }
                    else
                    {
                        _ = RunPlannedMonsterSwing(player, cadence, intent.Id, intent.Monster!, intent.Action);
                    }
                    break;
                case MonsterActionIntentKind.ArrivedSwing:
                    if (executor is not null)
                    {
                        var (arrivedId, arrivedMonster, arrivedAction, begunAt) =
                            (intent.Id, intent.Monster!, intent.Action, intent.BegunAt);
                        executor.Start(arrivedMonster, arrivedAction,
                            () => RunPlannedMonsterSwing(player, cadence, arrivedId, arrivedMonster, arrivedAction, begunAt));
                    }
                    else
                    {
                        _ = RunPlannedMonsterSwing(player, cadence, intent.Id, intent.Monster!, intent.Action, intent.BegunAt);
                    }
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

    // Work of the area's pass that sends, run as the player's: on their frame waits (AreaUpdateContext) and output guard.
    static async Task AsPlayer(Player player, PlayerUpdatesState updates, Func<Task> work)
    {
        AreaUpdateContext.Value = updates;
        Program.ProjectileOutputGuard.Value = () => PlayerUpdatesCurrent(player, updates);
        Program.ActingPlayer.Value = player;
        try { await work(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[gateway] {player.Connection.Remote} area AI work failed: {ServerLog.Describe(ex)}"); }
    }
}
