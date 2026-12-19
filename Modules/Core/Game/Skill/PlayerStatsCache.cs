using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

// The player's stats. In an area's frames they are the player's stat graph, stepped once a frame in the Stats phase (below):
// a read between two steps sees the last one. Off the frames (tests, tools) a read builds them in full.
public static partial class Game
{
    // What the stats read of mana is its conditions (ItemConditionFlags: full, half or less) and empty: a change of the
    // amount alone marks nothing (CheckConditions).
    static long ManaState(Player player)
    {
        long mana = player.PlayerMana, pool = player.Pools.Mana;
        return (mana >= pool ? 1 : 0) | (mana * 2 <= pool ? 2 : 0) | (mana == 0 ? 4 : 0);
    }

    /// <summary>One of the player's stats: in an area's frames a read of the graph's last step, no copy; off them a build.
    /// For a per-hit or per-kill read of a few stats.</summary>
    public static int PlayerStat(Player player, uint key) =>
        FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
            ? graph.Values.GetValueOrDefault(key) : CachedPlayerStats(player, out _).GetValueOrDefault(key);

    // The last Sources step is usable between rules while its inventory is current. A weapon swap can change it mid-frame.
    static IReadOnlyDictionary<uint, int>? CurrentFrameStatSources(Player player)
    {
        if (StatGraph.InRule || !FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame
            || frame.Outputs.Sources is not { } sources) return null;
        var items = ItemsOfUnread(player);
        return ReferenceEquals(items, frame.Items) && items.Changes == frame.ItemChanges ? sources : null;
    }

    /// <summary>The raw passive and item stats. Uses the current frame's sources when available, otherwise rebuilds them.
    /// Stat rules can read their in-scope <see cref="StatMap"/> for inputs tracked by <see cref="StatGraph"/>.</summary>
    public static IReadOnlyDictionary<uint, int> StatSourceValues(Player player) =>
        CurrentFrameStatSources(player) ?? CharacterStatSources(player).Stats;

    /// <summary>The player's stats, not to be changed: in an area's frames the graph's last step's values, off them a
    /// fresh build.</summary>
    public static IReadOnlyDictionary<uint, int> PlayerStatValues(Player player) =>
        FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
            ? graph.Values : CharacterPlayerStatsSnapshot(player, out _, out _);

    public static Dictionary<uint, int> CachedPlayerStats(Player player, out double baselineLifePerSecond) =>
        CachedPlayerStats(player, out baselineLifePerSecond, out _);

    public static Dictionary<uint, int> CachedPlayerStats(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond)
    {
        var values = RecoveryStatValues(player, out baselineLifePerSecond, out baselineEnergyShieldFromLifePerSecond, out _);
        return values as Dictionary<uint, int> ?? new(values);
    }

    static IReadOnlyDictionary<uint, int> RecoveryStatValues(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond, out (long Flat, long Percent) timedLifeRegeneration)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph)
        {
            baselineLifePerSecond = frame.Outputs.BaselineLifePerSecond;
            baselineEnergyShieldFromLifePerSecond = frame.Outputs.BaselineEnergyShieldFromLifePerSecond;
            timedLifeRegeneration = frame.Outputs.TimedLifeRegeneration;
            return graph.Values;
        }
        return CharacterPlayerStatsSnapshot(player, out baselineLifePerSecond, out baselineEnergyShieldFromLifePerSecond,
            out _, out timedLifeRegeneration);
    }

    /// <summary>The stats as of the graph's last step in an area's frames, else a fresh build; with
    /// <paramref name="capturePanelSources"/>, the panel's sources too (what the tail's first step saw).</summary>
    public static Dictionary<uint, int> CachedPlayerStats(Player player, out double baselineLifePerSecond,
        out PanelSourceSnapshot? panelSources, bool capturePanelSources = false)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph)
        {
            baselineLifePerSecond = frame.Outputs.BaselineLifePerSecond;
            panelSources = capturePanelSources ? PanelSources(player, graph.ValuesBeforeMap((int)PlayerStatStep.TailPanels)) : null;
            var copy = new Dictionary<uint, int>(graph.ValuesMap.OwnCount);
            graph.ValuesMap.CopyTo(copy);
            return copy;
        }
        return CharacterPlayerStatsSnapshot(player, out baselineLifePerSecond, out panelSources, capturePanelSources);
    }

    /// <summary>Zero-copy read-only view of the player's current stats and cached pre-tail panel sources.</summary>
    internal static IReadOnlyDictionary<uint, int> CachedPlayerStatValues(Player player,
        out PanelSourceSnapshot? panelSources, bool capturePanelSources = false)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph)
        {
            panelSources = capturePanelSources ? PanelSources(player, graph.ValuesBeforeMap((int)PlayerStatStep.TailPanels)) : null;
            return graph.ValuesMap;
        }
        return CharacterPlayerStatsSnapshot(player, out _, out panelSources, capturePanelSources);
    }

    // ---- stats by frame ----

    // A player's stats in an area's frames: a stat graph with a rule per step (PlayerStatSteps.cs), stepped once in the
    // Stats phase; a step runs again when a stat it read changed before it or a change marks it, and reads in between see
    // the last step. The character panel is published there too, once a frame however many changes asked for it.
    sealed class FrameStats
    {
        public bool ByFrame;
        public StatGraph? Graph;
        public readonly Lock PublishGate = new();
        public readonly PlayerStepOutputs Outputs = new();
        public PlayerStatChange? Publish;
        // The graph's values changed: the stats (and the skills that follow them) go to the client.
        public bool PublishValues;
        public bool RenewedAura;
        // The values or a condition changed: PlayerStatsUpdated runs after the step.
        public volatile bool Updated;
        // The last immutable graph.Values proven to contain no positive curse_on_hit_%_* unique hex stats.
        public volatile IReadOnlyDictionary<uint, int>? NoUniqueCurseOnHitPctFor;
        public IReadOnlyDictionary<uint, int>? CachedHitRollsFor;
        public HitRollModifiers CachedHitRolls;
        public Task Publishing = Task.CompletedTask;
        public int Steps, Builds, Published;
        // Game_TRACE=budget: the runs of each step in the window.
        public readonly int[] StepRuns = new int[Enum.GetValues<PlayerStatStep>().Length];
        // The steps whose timed effect changes by itself, and when (connection clock): StatsChangeIn.
        // Now: the clock the time is on (StatsChangeAt); null for the connection's.
        // A step may read effects on several clocks: one time per clock (the connection's, then each other by identity).
        public readonly Lock TimedGate = new();
        public readonly Dictionary<PlayerStatStep, List<(double At, Func<double>? Now)>> Timed = [];
        public readonly List<PlayerStatStep> DueTimedScratch = [];
        public volatile int TimedCount;
        public double NextTimedAt = double.PositiveInfinity;
        public bool HasCustomTimedClock;
        // The conditions of life, mana and moving the steps read, as last marked; when moving next changes by itself.
        public long Conditions = -1;
        public double MovingCheckAt = double.PositiveInfinity;
        // Until when the player has hit an enemy recently, as last marked: a hit inside it changes nothing the steps read.
        public double HitRecentlyUntil = double.NegativeInfinity;
        public double Clock;
        // The area the steps last ran in: a new one has none of the last one's stat buffs.
        public World? Area;
        // The items the steps last saw, and their change count (StatInput.Items).
        public PlayerInventories? Items;
        public Action? ItemsChangedHandler;
        public Action? RuleAilmentsChangedHandler;
        public long ItemChanges;
        public AreaBuffs.RowChanges? BuffRows;
        public long BuffRowVersion;
        public int WorldRevision;
        public int EffectRulesRevision;
        public int QuantitiesVersion;
        public long FxOverlayRevision = -1;
        public long StatConditionsRevision = -1;
        public long StatsEventRevision = -1;
        public long DerivedStatsEventRevision = -1;
        public long SourceHooksRevision = -1;
        public long SkillHooksRevision = -1;
        // Exact RecentEvents keys read directly by the last PlayerStatStep.Sources run (outside StatSourcesCache.Key).
        public readonly HashSet<string> SourcesRecentEvents = new(StringComparer.Ordinal);
        public readonly HashSet<string> SourcesRecentAmounts = new(StringComparer.Ordinal);
        public bool SourcesRecentTracked;
    }

    // The pools from what they are built of now (a new Pools marks the steps that read them). Smaller pools hold no more
    // than they can; a larger one is not refilled.
    static void RebuildPools(Player player)
    {
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.PlayerLife = Math.Min(player.PlayerLife, player.PlayerUnreservedLife);
        player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
        player.ApplyMovementSpeedAt(AreaTime(player));
    }

    /// <summary>The area's stat buffs on a player's entity changed (AreaStatBuffs): its pools and sources are built again.</summary>
    internal static void PlayerStatBuffsChanged(Player player)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || frame.Graph is not { } graph)
        {
            if (!player.Closed && !player.LeavingArea && player.Pools.Level > 0 && player.Area is not null)
                RebuildPools(player);
            return;
        }
        RebuildPools(player);
        graph.MarkRule((int)PlayerStatStep.Sources);
        // The client's panel and skills follow them, once for the frame.
        if (frame.ByFrame) lock (frame.PublishGate) frame.Publish ??= PlayerStatChange.Sources;
    }

    internal static void ObserveBuffRows(Player player, bool needed)
    {
        if (runningFrame is not { } frame) return;
        frame.BuffRows = needed ? player.Area.Buffs.ObserveRows(player.Id) : null;
        frame.BuffRowVersion = frame.BuffRows?.Version ?? 0;
    }

    // The step being run and its frame, for StatsChangeIn.
    [ThreadStatic] static FrameStats? runningFrame;
    [ThreadStatic] static PlayerStatStep runningStep;

    /// <summary>For what a stat step reads that runs out or changes by itself (a buff's end, a "recently" window): it
    /// changes in <paramref name="seconds"/>, and the step runs again in the Stats phase then.</summary>
    public static void StatsChangeIn(double seconds)
    {
        if (runningFrame is not { } frame) return;
        double at = frame.Clock + Math.Max(0, seconds);
        AddTimed(frame, at, null);
    }

    // StatsChangeIn inside a condition.
    static bool StatsChangeInAnd(double seconds) { StatsChangeIn(seconds); return true; }

    /// <summary>As <see cref="StatsChangeIn"/>, for an effect timed on another clock than the connection's (the
    /// projectile runtime's): the step runs again once <paramref name="now"/> reaches <paramref name="at"/>.</summary>
    public static void StatsChangeAt(double at, Func<double> now)
    {
        if (runningFrame is not { } frame) return;
        AddTimed(frame, at, now);
    }

    // The earliest time for the running step on that clock.
    static void AddTimed(FrameStats frame, double at, Func<double>? now)
    {
        lock (frame.TimedGate)
        {
            if (!frame.Timed.TryGetValue(runningStep, out var times))
            {
                frame.Timed[runningStep] = times = [];
                frame.TimedCount = frame.Timed.Count;
            }
            int i = times.FindIndex(t => t.Now == now);
            if (i < 0) times.Add((at, now));
            else if (at < times[i].At) times[i] = (at, now);
            if (now is not null) frame.HasCustomTimedClock = true;
            else if (at < frame.NextTimedAt) frame.NextTimedAt = at;
        }
    }

    static void RecomputeNextTimedLocked(FrameStats frame)
    {
        double earliest = double.PositiveInfinity;
        bool custom = false;
        foreach (var times in frame.Timed.Values)
            for (int i = 0; i < times.Count; i++)
            {
                var t = times[i];
                if (t.Now is not null) custom = true;
                else if (t.At < earliest) earliest = t.At;
            }
        frame.NextTimedAt = earliest;
        frame.HasCustomTimedClock = custom;
        frame.TimedCount = frame.Timed.Count;
    }
    // Direct field-backed slot on Player.FrameStatsComponent: 1-instruction load, zero ConditionalWeakTable hashing,
    // and automatically invalidated on hot module reload (different runtime FrameStats type).
    readonly struct FrameStatsAccessor
    {
        public bool TryGetValue(Player player, out FrameStats frame)
        {
            if (player.FrameStatsComponent is FrameStats existing) { frame = existing; return true; }
            frame = null!;
            return false;
        }
        public FrameStats GetValue(Player player, Func<Player, FrameStats> create)
        {
            if (player.FrameStatsComponent is FrameStats existing) return existing;
            var created = create(player);
            player.FrameStatsComponent = created;
            return created;
        }
    }
    static readonly FrameStatsAccessor FrameStatsOf = default;

    // The steps each change marks (PlayerStatChange).
    static readonly PlayerStatStep[][] PlayerStatChangeReaders = BuildPlayerStatChangeReaders();

    static PlayerStatStep[][] BuildPlayerStatChangeReaders()
    {
        var readers = new PlayerStatStep[Enum.GetValues<PlayerStatChange>().Length][];
        // The items, passives and pools are tracked inputs (MarkBuild); these read the rest of a build.
        readers[(int)PlayerStatChange.Build] = [PlayerStatStep.Sources, PlayerStatStep.Subscribers];
        readers[(int)PlayerStatChange.Sources] = [PlayerStatStep.Sources, PlayerStatStep.SelfVulnerability];
        readers[(int)PlayerStatChange.Auras] =
        [
            PlayerStatStep.Sources, PlayerStatStep.Auras, PlayerStatStep.AuraPenetration,
            PlayerStatStep.CatAspect, PlayerStatStep.AvianCrab, PlayerStatStep.SelfVulnerability, PlayerStatStep.VaalAura,
            PlayerStatStep.SpiritLeadership, PlayerStatStep.TotemAura, PlayerStatStep.AuraRestriction,
        ];
        readers[(int)PlayerStatChange.Flasks] =
            [PlayerStatStep.Sources, PlayerStatStep.UtilityFlasks, PlayerStatStep.SelfVulnerability,
             PlayerStatStep.Onslaught, PlayerStatStep.UsingFlask, PlayerStatStep.AuraRestriction];
        readers[(int)PlayerStatChange.Minions] = [PlayerStatStep.Sources, PlayerStatStep.Golems, PlayerStatStep.Offerings];
        readers[(int)PlayerStatChange.Leech] =
            [PlayerStatStep.Sources, PlayerStatStep.AttackSpeed, PlayerStatStep.Recovery, PlayerStatStep.LeechingDefences];
        readers[(int)PlayerStatChange.ElementalAilments] =
            [PlayerStatStep.Sources, PlayerStatStep.Recovery, PlayerStatStep.TailOffence, PlayerStatStep.TailCritical];
        readers[(int)PlayerStatChange.IncomingAilments] = [PlayerStatStep.Sources, PlayerStatStep.TailOffence];
        readers[(int)PlayerStatChange.God] = [PlayerStatStep.Sources, PlayerStatStep.God];
        readers[(int)PlayerStatChange.Panel] = [];
        readers[(int)PlayerStatChange.Resonance] = [PlayerStatStep.Resonance];
        return readers;
    }

    // What a build change changes that the steps read as tracked inputs: whatever step read them runs again.
    static readonly StatInput[] BuildInputs = [StatInput.Items, StatInput.Passives, StatInput.Pools];

    // In an area's frames: marks the steps that read the change and asks the Stats phase to publish the panel
    // (SendCharacterStats); false off the frames, which publish at once.
    static bool PublishByFrame(Player player, PlayerStatChange change, bool renewedAura = false)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph) return false;
        foreach (var step in PlayerStatChangeReaders[(int)change]) graph.MarkRule((int)step);
        if (change == PlayerStatChange.Build)
            foreach (var input in BuildInputs) graph.MarkInput((int)input);
        // A build or an aura may change skills, reservations or the bar. A renewal can omit an unchanged
        // skill list only when no other change has requested the full resync.
        lock (frame.PublishGate)
            if (change == PlayerStatChange.Build || change == PlayerStatChange.Auras && !renewedAura) frame.Publish ??= change;
            else
            {
                frame.PublishValues = true;
                frame.RenewedAura |= renewedAura;
            }
        return true;
    }

    // What reads the pools, and what reads the conditions of life, mana, Energy Shield and moving (the sources' "while"
    // conditions, the conditional pools, recovery and leech, the tail's low life and recharge rows), and what death ends.
    static readonly PlayerStatStep[] ConditionReaders =
    [
        PlayerStatStep.Sources, PlayerStatStep.CryMovement, PlayerStatStep.SpiritLeadership,
        PlayerStatStep.ClassAttributes, PlayerStatStep.Onslaught, PlayerStatStep.VaalPrevention, PlayerStatStep.TotemAura,
        PlayerStatStep.Rage, PlayerStatStep.Blind, PlayerStatStep.Recovery, PlayerStatStep.Rampage,
        PlayerStatStep.TailPanels, PlayerStatStep.TailOffence, PlayerStatStep.TailCritical, PlayerStatStep.Resonance,
    ];

    /// <summary>The framework's hand-over (Player.StatsChanged): marks the steps that read the input.</summary>
    internal static void PlayerStatInputChanged(Player player, StatInput input)
    {
        if (input == StatInput.Pools) RefreshBloodRageDegen(player);
        if (input == StatInput.Life) GrantLowLifeElusiveLocked(player);
        if (!FrameStatsOf.TryGetValue(player, out var frame) || frame.Graph is not { } graph) return;
        switch (input)
        {
            case StatInput.Pools or StatInput.Items or StatInput.Passives:
                graph.MarkInput((int)input);
                break;
            case StatInput.EnergyShield:
                foreach (var step in ConditionReaders) graph.MarkRule((int)step);
                if (graph.Values.GetValueOrDefault(Stat.UnholyMightWhileYouHaveNoEnergyShield) != 0)
                    graph.MarkRule((int)PlayerStatStep.UtilityFlasks);
                break;
            case StatInput.VaalPrevention:
                graph.MarkRule((int)PlayerStatStep.VaalPrevention);
                break;
            case StatInput.RecentEnemyHits:
                if (graph.Values.GetValueOrDefault(RecentEnemyHits.PerHit) != 0
                    || graph.Values.GetValueOrDefault(RecentEnemyHits.GenericChance) != 0
                    || graph.Values.GetValueOrDefault(Stat.WardDelayRecoveryPlusPctPerEnemyHitTakenRecently) != 0)
                    graph.MarkRule((int)PlayerStatStep.RecentHits);
                break;
            case StatInput.FlaskEffects:
                foreach (var step in PlayerStatChangeReaders[(int)PlayerStatChange.Flasks]) graph.MarkRule((int)step);
                break;
            case StatInput.RecentEvents:
                graph.MarkRule((int)PlayerStatStep.Sources);
                break;
            case StatInput.EnemyHit:
                // "Hit an enemy recently" (the Spell Suppression chance): only a start marks; the step times its end.
                if (player.LastEnemyHitAt > frame.HitRecentlyUntil) graph.MarkRule((int)PlayerStatStep.TailCritical);
                frame.HitRecentlyUntil = player.LastEnemyHitAt + RecentlySeconds;
                break;
            case StatInput.Walk:
                graph.MarkRule((int)PlayerStatStep.TotemAura);
                double clock = AreaTime(player);
                frame.MovingCheckAt = player.Walk.MovingChangesIn(clock) is double next ? clock + next : double.PositiveInfinity;
                CheckConditions(player, frame, graph);
                break;
            default:
                CheckConditions(player, frame, graph);
                break;
        }
    }

    // Life, mana and moving change often (regeneration, every step of a walk); what the steps read of them is a few
    // conditions, and only a change of one marks them.
    static void CheckConditions(Player player, FrameStats frame, StatGraph graph)
    {
        var stats = graph.Values;
        long conditions = ManaState(player)
            | (player.PlayerLife == 0 ? 8L : 0) | (CriticalOnLowLife(player, stats) ? 16L : 0)
            | (CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats) ? 32L : 0)
            | (LifeRecoveryCapped(player, stats) ? 64L : 0)
            | (player.Walk.Moving(AreaTime(player)) ? 128L : 0);
        if (Interlocked.Exchange(ref frame.Conditions, conditions) == conditions) return;
        frame.Updated = true;
        foreach (var step in ConditionReaders) graph.MarkRule((int)step);
    }

    // Life at Petrified Blood's Low Life boundary or a "cannot recover above X%" ceiling (Valdo's Ritual, Executioner's
    // Presence), within the snapshot's margin: crossing either changes the life_recovery_per_minute the snapshot sends.
    static bool LifeRecoveryCapped(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0) return false;
        int ceilingPct = PetrifiedBlood.RecoveryCeilingPct(stats);
        if (!player.PetrifiedBlood.Active && ceilingPct >= 100) return false;
        var recoveryGet = PanelStats.WhileMoving(name => name is var key ? stats.GetValueOrDefault(key) : 0,
            player.Walk.Moving(AreaTime(player)));
        var (lifeRegenPerMinute, _) = PanelStats.LifeRegeneration(
            recoveryGet, player.Pools.Life, player.Pools.EnergyShield,
            LifeRegenerationKeystoneFactor(name => stats.GetValueOrDefault(name)));
        uint margin = PetrifiedBlood.RecoveryMargin(lifeRegenPerMinute / 60);
        return player.PetrifiedBlood.Active
                && (long)player.PlayerLife + margin >= (uint)((long)player.PlayerMaxLife * LowLifeThresholdPct(stats) / 100)
            || PetrifiedBlood.LifeCeilingReached(player, player.PlayerLife, ceilingPct, margin);
    }

    static readonly bool VerifyFrameStats = Environment.GetEnvironmentVariable("Game_STATS_FRAME_VERIFY") == "1";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> FrameStatsMisses = new();

    /// <summary>The player's part of the Stats phase.</summary>
    /// <summary>Pre-builds and steps the player's <see cref="StatGraph"/> off-frame (e.g. during off-frame
    /// character preparation or bot construction) so neither <c>0x007d</c> <c>SendPlayer</c> nor the first
    /// on-frame <see cref="StepPlayerStats"/> stalls a 33 ms area frame.</summary>
    public static void WarmStatGraphOffFrame(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        var frame = FrameStatsOf.GetValue(player, _ => new());
        if (frame.Graph is not null) return;
        double clock = AreaTime(player);
        frame.Clock = clock;
        frame.Area = player.Frames.Area;
        var items = ItemsOfUnread(player);
        (frame.Items, frame.ItemChanges, frame.WorldRevision, frame.EffectRulesRevision, frame.QuantitiesVersion,
            frame.FxOverlayRevision, frame.StatConditionsRevision) =
            (items, items.Changes, GameData.Current.Revision, EffectRules.Revision, Quantities.Version,
                GameData.OverlayRevision, StatConditions.TableRevision);
        long statsRev = GameEvents.Stats.Revision;
        frame.StatsEventRevision = statsRev;
        frame.DerivedStatsEventRevision = GameEvents.DerivedStats.Revision;
        frame.SourceHooksRevision = statsRev + GameEvents.PlayerStatSources.Revision + GameEvents.PoolSources.Revision
            + GameEvents.ItemStatSources.Revision + GameEvents.ItemExtraMods.Revision + GameEvents.GrantedPassives.Revision
            + GameEvents.RequirementAttribute.Revision + GameEvents.RequirementExemptions.Revision
            + GameEvents.EquipmentHandRules.Revision;
        frame.SkillHooksRevision = GameHooks.SkillHooksRevision;
        var graph = frame.Graph = PlayerStatGraph(player, frame);
        runningFrame = frame;
        try { _ = graph.Step(); }
        finally { runningFrame = null; }
        frame.NoUniqueCurseOnHitPctFor = HasAnyUniqueCurseOnHitPct(graph.Values) ? null : graph.Values;
        frame.CachedHitRollsFor = null;
        player.StatsComp.Graph = graph;
        player.StatsComp.UpdateFromSorted(graph.ValuesMap.OwnSpan);
        // Leave frame.ByFrame = false and frame.Updated = true so the first on-frame StepPlayerStats runs
        // PlayerStatsUpdated, KeepActiveSkills, and initial presentations without recomputing the graph.
        frame.Updated = true;
    }

    internal static void StepPlayerStats(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
        StepOwnAuras(player);
        var frame = FrameStatsOf.GetValue(player, _ => new());
        double clock = AreaTime(player);
        frame.Clock = clock;
        var graph = frame.Graph ??= PlayerStatGraph(player, frame);
        CheckMomentumPresentation(player, clock);
        RefreshDoubleStrikeMomentum(player, clock);
        if (!ReferenceEquals(frame.Area, player.Frames.Area))
        {
            if (frame.Area is not null) PlayerStatBuffsChanged(player);
            frame.Area = player.Frames.Area;
        }
        if (frame.TimedCount > 0 && (frame.HasCustomTimedClock || clock >= frame.NextTimedAt))
        {
            lock (frame.TimedGate)
            {
                frame.DueTimedScratch.Clear();
                foreach (var (step, times) in frame.Timed)
                {
                    for (int ti = 0; ti < times.Count; ti++)
                    {
                        var t = times[ti];
                        if ((t.Now?.Invoke() ?? clock) >= t.At)
                        {
                            frame.DueTimedScratch.Add(step);
                            break;
                        }
                    }
                }
                if (frame.DueTimedScratch.Count > 0)
                {
                    for (int di = 0; di < frame.DueTimedScratch.Count; di++)
                    {
                        var step = frame.DueTimedScratch[di];
                        frame.Timed.Remove(step);
                        graph.MarkRule((int)step);
                    }
                    frame.DueTimedScratch.Clear();
                    RecomputeNextTimedLocked(frame);
                }
            }
        }
        if (clock >= frame.MovingCheckAt) PlayerStatInputChanged(player, StatInput.Walk);
        var items = ItemsOfUnread(player);
        // A world reload, mod fx overlay, or quantity formula change can affect granted skills, panel derivations, and kill rolls on identical equipment.
        int worldRevision = GameData.Current.Revision;
        int effectRevision = EffectRules.Revision;
        int quantitiesVersion = Quantities.Version;
        long fxOverlayRev = GameData.OverlayRevision;
        long condRev = StatConditions.TableRevision;
        bool quantitiesChanged = frame.Items is not null && frame.QuantitiesVersion != quantitiesVersion;
        bool effectsChanged = frame.Items is not null && frame.EffectRulesRevision != effectRevision;
        bool fxChanged = frame.Items is not null && (frame.FxOverlayRevision != fxOverlayRev || frame.StatConditionsRevision != condRev);
        if (!ReferenceEquals(items, frame.Items) || items.Changes != frame.ItemChanges
            || frame.WorldRevision != worldRevision || effectsChanged || quantitiesChanged || fxChanged)
        {
            if (frame.Items is not null) graph.MarkInput((int)StatInput.Items);
            if (quantitiesChanged)
                for (int i = 0; i < PlayerSteps.Length; i++) graph.MarkRule(i);
            else if (effectsChanged || fxChanged)
            {
                graph.MarkRule((int)PlayerStatStep.Sources);
                if (frame.FxOverlayRevision != fxOverlayRev) graph.MarkRule((int)PlayerStatStep.Auras);
            }
            // Reconfigure cached effects even when a world rule, overlay, or quantity override changed while source stats stayed the same.
            if (frame.WorldRevision != worldRevision || effectsChanged || quantitiesChanged || fxChanged) frame.Updated = true;
            (frame.Items, frame.ItemChanges, frame.WorldRevision, frame.EffectRulesRevision, frame.QuantitiesVersion,
                frame.FxOverlayRevision, frame.StatConditionsRevision) =
                (items, items.Changes, worldRevision, effectRevision, quantitiesVersion, fxOverlayRev, condRev);
        }
        long statsRev = GameEvents.Stats.Revision;
        if (frame.StatsEventRevision != statsRev)
        {
            if (frame.StatsEventRevision >= 0) graph.MarkRule((int)PlayerStatStep.Subscribers);
            frame.StatsEventRevision = statsRev;
        }
        long derivedRev = GameEvents.DerivedStats.Revision;
        if (frame.DerivedStatsEventRevision != derivedRev)
        {
            if (frame.DerivedStatsEventRevision >= 0) graph.MarkRule((int)PlayerStatStep.TailOffence);
            frame.DerivedStatsEventRevision = derivedRev;
        }
        // Pools are built outside the graph. Stats can also change which items count (the third ring slot).
        // Revisions only increase, so reloading several providers together needs just one rebuild.
        long sourcesRev = statsRev + GameEvents.PlayerStatSources.Revision + GameEvents.PoolSources.Revision
            + GameEvents.ItemStatSources.Revision + GameEvents.ItemExtraMods.Revision + GameEvents.GrantedPassives.Revision
            + GameEvents.RequirementAttribute.Revision + GameEvents.RequirementExemptions.Revision
            + GameEvents.EquipmentHandRules.Revision;
        if (frame.SourceHooksRevision != sourcesRev)
        {
            if (frame.SourceHooksRevision >= 0)
            {
                RebuildPools(player);
                graph.MarkRule((int)PlayerStatStep.Sources);
            }
            frame.SourceHooksRevision = sourcesRev;
        }
        long skillHooksRev = GameHooks.SkillHooksRevision;
        bool skillHooksChanged = frame.SkillHooksRevision >= 0 && frame.SkillHooksRevision != skillHooksRev;
        frame.SkillHooksRevision = skillHooksRev;
        // A moving or newly spawned enemy can cross the radius while the player stands still.
        if (player.StatSourcesCache?.Key.Flags is ReadFlags watched)
        {
            if (watched.TryGetValueUnrecorded(NearbyRareOrUniqueFlag, out bool wasNearby)
                && wasNearby != (player.PlayerLife > 0 && RareOrUniqueForStatSnapshot(player, clock)))
                graph.MarkRule((int)PlayerStatStep.Sources);
            if (watched.TryGetValueUnrecorded(StatConditions.UniqueEnemyInPresence, out bool wasUniqueInPresence)
                && wasUniqueInPresence != (player.PlayerLife > 0 && UniqueInPresenceForStatSnapshot(player, clock)))
                graph.MarkRule((int)PlayerStatStep.Sources);
        }
        if (frame.BuffRows is { } buffRows && buffRows.Version != frame.BuffRowVersion)
            graph.MarkRule((int)PlayerStatStep.TailOffence);
        runningFrame = frame;
        bool built;
        long statProbe = ConnectionPerformance.ProbeStart();
        long previousRuns = statProbe == 0 ? 0 : graph.RuleRuns;
        try { built = graph.Step(); }
        finally
        {
            runningFrame = null;
            // Step's result only reports published changes. A recomputation can produce the same values.
            if (statProbe != 0 && graph.RuleRuns != previousRuns)
                player.Connection.Performance.StatBuild(statProbe);
        }
        if (built || !frame.ByFrame)
        {
            frame.NoUniqueCurseOnHitPctFor = HasAnyUniqueCurseOnHitPct(graph.Values) ? null : graph.Values;
            frame.CachedHitRollsFor = null;
            player.StatsComp.Graph = graph;
            player.StatsComp.UpdateFromSorted(graph.ValuesMap.OwnSpan);
        }
        if (frame.Conditions < 0 || built) CheckConditions(player, frame, graph);
        // Mark frame.ByFrame = true and align ActiveSkillSet with graph.Values BEFORE PlayerStatsUpdated so
        // EnsureOwnAuraPools -> RepriceOwnAuras -> SupportedSkill hits the O(1) ActiveSkillSet cache instead of
        // rebuilding ResolveSupportedSkill from scratch on every stat change.
        frame.ByFrame = true;
        if (player.HasClient) KeepActiveSkills(player);
        else KeepServerDrivenActiveSkills(player, graph);
        if (built || frame.Updated)
        {
            frame.Updated = false;
            PlayerStatsUpdated(player, graph.Values);
        }
        // The skills follow the stats in the same phase (ActiveSkills): a use in the next frame reads them.
        // Server-driven actors with no client (!player.HasClient) have no UI skill bar or tooltip panel to serialize
        // (0x01b4 / 0x01b3 panel snapshots are discarded by HasNoWire); they still step the full stat graph, update
        // gameplay rules and pools, and publish movement/action speed to Area.Stats for peer viewers.
        if (built || skillHooksChanged || quantitiesChanged)
        {
            // Maxima and reservations follow the stats: the Life component compares the pools at the frame's end.
            if (built) player.Frames.Area?.Life.Changed(player);
            if (player.HasClient)
            {
                PlayerSkills(player);
                ReadyActiveSkills(player);
            }
            else
            {
                if (built)
                {
                    var vals = graph.Values;
                    var areaStats = player.Area.Stats;
                    areaStats.Set(player.Id, Stat.MovementVelocityPlusPct, vals.GetValueOrDefault(Stat.MovementVelocityPlusPct));
                    areaStats.Set(player.Id, Stat.VirtualActionSpeedPlusPct, vals.GetValueOrDefault(Stat.VirtualActionSpeedPlusPct));
                    areaStats.Set(player.Id, Stat.MovementVelocityCap, vals.GetValueOrDefault(Stat.MovementVelocityCap));
                    areaStats.Set(player.Id, 0x7b5, vals.GetValueOrDefault(0x7b5u));
                    player.ApplyMovementSpeedAt(clock);
                }
            }
        }
        if (VerifyFrameStats) VerifyFrame(player, frame);
        if (built) frame.Builds++;
        if (++frame.Steps == 300)
        {
            // Game_TRACE=budget: how often the phase changed them and published them (300 frames, about 10 s).
            if (GameServer.Core.Diagnostics.ServerTrace.Budget)
            {
                var busiest = frame.StepRuns.Select((runs, step) => (runs, step: (PlayerStatStep)step)).Where(r => r.runs > 0)
                    .OrderByDescending(r => r.runs).Take(6).Select(r => $"{r.step} {r.runs}");
                Console.WriteLine($"[stats] {player.Connection.Remote} {frame.Builds} change(s), {graph.RuleRuns} step run(s) so far, {frame.Published} panel(s) in {frame.Steps} frames; {string.Join(", ", busiest)}");
            }
            Array.Clear(frame.StepRuns);
            frame.Steps = frame.Builds = frame.Published = 0;
        }
        RunStatPresentations(player);
        if (!player.HasClient)
        {
            lock (frame.PublishGate)
            {
                frame.Publish = null;
                frame.RenewedAura = frame.PublishValues = false;
            }
            return;
        }
        PlayerStatChange? why;
        bool renewedAura;
        lock (frame.PublishGate)
        {
            if (built || skillHooksChanged || quantitiesChanged) frame.PublishValues = true;
            if (!frame.Publishing.IsCompleted || frame.Publish is null && !frame.PublishValues) return;
            renewedAura = frame.RenewedAura && frame.Publish is null;
            why = renewedAura ? PlayerStatChange.Auras : frame.Publish;
            frame.Publish = null;
            frame.RenewedAura = frame.PublishValues = false;
            frame.Published++;
        }
        frame.Publishing = AsPlayer(player, updates, () => why is { } asked
            ? PublishCharacterStats(player, asked, renewedAura)
            : PublishStatValues(player));
    }

    static bool SourcesWatchesRecentEvent(Player player, FrameStats frame, string key)
    {
        if (frame.SourcesRecentEvents.Contains(key)) return true;
        if (player.StatSourcesCache is not { } cache) return true;
        if (cache.Key.Recent is not ReadSet recentReads) return true;
        return recentReads.WasRead(key);
    }

    static bool SourcesWatchesRecentAmount(Player player, FrameStats frame, string key)
    {
        if (frame.SourcesRecentAmounts.Contains(key)) return true;
        if (player.StatSourcesCache is not { } cache) return true;
        if (cache.Key.Amounts is not { } amountReads) return false;
        return amountReads.WasRead(key);
    }

    static void ScheduleSourcesRecentExpiry(Player player, FrameStats frame, double now)
    {
        double? expiry = player.RecentEvents.NextExpiryFor(now,
            key => SourcesWatchesRecentEvent(player, frame, key),
            key => SourcesWatchesRecentAmount(player, frame, key));
        if (expiry is double at) StatsChangeIn(at - now);
    }

    static StatGraph PlayerStatGraph(Player player, FrameStats frame)
    {
        var graph = new StatGraph();
        foreach (var step in Enum.GetValues<PlayerStatStep>())
            graph.AddRule(view =>
            {
                // A run reports its timed effects again (StatsChangeIn), so the last run's go.
                if (frame.TimedCount > 0)
                    lock (frame.TimedGate)
                        if (frame.Timed.Remove(step)) RecomputeNextTimedLocked(frame);
                frame.StepRuns[(int)step]++;
                var outer = runningStep;
                runningStep = step;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                var recentTrack = default((RecentEvents? PrevTarget, HashSet<string>? PrevEvents, HashSet<string>? PrevAmounts));
                bool trackingRecent = step == PlayerStatStep.Sources;
                if (trackingRecent)
                {
                    frame.SourcesRecentEvents.Clear();
                    frame.SourcesRecentAmounts.Clear();
                    recentTrack = RecentEvents.BeginReadTracking(player.RecentEvents, frame.SourcesRecentEvents, frame.SourcesRecentAmounts);
                }
                try { RunPlayerStep(step, player, view, frame.Outputs); }
                finally
                {
                    if (trackingRecent)
                    {
                        RecentEvents.EndReadTracking(recentTrack);
                        frame.SourcesRecentTracked = true;
                        ScheduleSourcesRecentExpiry(player, frame, frame.Clock);
                    }
                    runningStep = outer;
                    double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    // A step this slow is a frame the client waits for.
                    if (ms >= 10) Console.WriteLine($"[stats] {player.Connection.Remote} step {step} took {ms:0} ms");
                }
            });
        // The first step builds them all.
        for (int i = 0; i < PlayerSteps.Length; i++) graph.MarkRule(i);
        // The connection's timed states report their changes; the steps that read them report when they change by
        // themselves (StatsChangeIn, StatsChangeAt).
        void On(PlayerStatStep[] steps, Action<Action> wire) => wire(() => { foreach (var s in steps) MarkPlayerStats(player, s); });
        player.RecentEvents.KeyChanged = key =>
        {
            if (key is null || !frame.SourcesRecentTracked || SourcesWatchesRecentEvent(player, frame, key))
                MarkPlayerStats(player, PlayerStatStep.Sources);
        };
        player.RecentEvents.AmountChanged = key =>
        {
            if (key == StatConditions.UsedSkill && MapSkillActionSpeedPerUse(player) != 0)
                MarkPlayerStats(player, PlayerStatStep.TailCritical);
            if (key == StatConditions.UsedSkill && MapSkillCostPerUse(player) != 0
                || player.StatSourcesCache?.Key.Amounts?.WasRead(key) == true
                || key == StatConditions.ConsumedCorpse
                    && graph.Values.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctPerCorpseConsumedRecently) > 0
                || key == ShockedUnshockedEnemy
                    && graph.Values.GetValueOrDefault(Stat.BurningDamagePlusPctPerNonShockedEnemyShockedRecentlyUpTo120Pct) > 0)
                MarkPlayerStats(player, PlayerStatStep.Sources);
            if (key == StatConditions.TakenFireHitDamage
                && graph.Values.GetValueOrDefault(Stat.AttackBlockPctPer200FireHitDamageTakenRecently) != 0)
                MarkPlayerStats(player, PlayerStatStep.BlockDamage);
        };
        On([PlayerStatStep.Rage], a => player.Rage.Changed = a);
        // A soul eaten at the cap changes no stat, but its beam is shown.
        On([PlayerStatStep.SoulEater, PlayerStatStep.AttackSpeed], a => player.SoulEater.Changed = () => { a(); PresentStats(player); });
        On([PlayerStatStep.SpiritLeadership], a => player.SpiritChieftains.Changed = a);
        On([PlayerStatStep.Ward, PlayerStatStep.Sources], a => player.Ward.Changed = a);
        On([PlayerStatStep.Sources, PlayerStatStep.TimedRecovery], a => player.WardBreak.Changed = a);
        On([PlayerStatStep.TotemAura], a => player.Totems.Changed = a);
        On([PlayerStatStep.Rampage], a => player.Rampage.Changed = a);
        On(PlayerStatChangeReaders[(int)PlayerStatChange.Leech], a => LeechOf(player).Changed = a);
        LeechOf(player).DisplayChanged = () => PresentStats(player);
        player.PetrifiedBlood.Changed = () => PresentStats(player);
        player.PhysicalAegis.Changed = () => PresentStats(player);
        player.BlockersChanged = () => PresentNearby(player);
        player.AuraStatsDirtied = () => PresentNearby(player);
        var items = ItemsOf(player);
        Action onItemsChanged = () => PresentStats(player);
        frame.ItemsChangedHandler = onItemsChanged;
        items.Changed = onItemsChanged;
        On(PlayerStatChangeReaders[(int)PlayerStatChange.IncomingAilments],
            a => player.IncomingAilments.Changed = () => { a(); PresentStats(player); });
        On(PlayerStatChangeReaders[(int)PlayerStatChange.ElementalAilments],
            a => player.ElementalAilments.Changed = () => { a(); PresentStats(player); });
        On([PlayerStatStep.Sources, PlayerStatStep.OvercapCrit, PlayerStatStep.BlockDamage, PlayerStatStep.TailCritical], a =>
        {
            Action onRuleAilmentsChanged = () => { a(); PresentStats(player); };
            frame.RuleAilmentsChangedHandler = onRuleAilmentsChanged;
            player.RuleAilments.Changed = onRuleAilmentsChanged;
        });
        return graph;
    }

    /// <summary>A change that one step reads: that step runs again in the next Stats phase (and what it changes, after it).</summary>
    /// <summary>For a step whose result a later step reads as state (not as stats): that step runs in this pass. Only
    /// a run in the graph marks; the steps run in order on a plain map (a fresh build, the verifier) reach it anyway.</summary>
    internal static void MarkLaterStep(Player player, PlayerStatStep step)
    {
        if (runningFrame is not null) MarkPlayerStats(player, step);
    }

    internal static void ReleaseFrameStats(Player player)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame)) return;
        if (frame.ItemsChangedHandler is { } handler && ItemsOfUnread(player) is { } items
            && ReferenceEquals(items.Changed, handler))
            items.Changed = null;
        frame.ItemsChangedHandler = null;
        if (frame.RuleAilmentsChangedHandler is { } ruleHandler
            && ReferenceEquals(player.RuleAilments.Changed, ruleHandler))
            player.RuleAilments.Changed = null;
        frame.RuleAilmentsChangedHandler = null;
        frame.Items = null;
    }

    /// <summary>Whether the area's Stats phase publishes the player's stats when they change: a send of them after a change
    /// would carry the last phase's values, so it sends nothing (<see cref="PlayerStatsOffFrames"/>).</summary>
    public static bool StatsPublishedByFrame(Player player) =>
        FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is not null;

    /// <summary>The player's stats as a 0x1b3 after a change, off an area's frames (empty when the frame publishes them).</summary>
    public static byte[] PlayerStatsOffFrames(Player player) =>
        StatsPublishedByFrame(player) ? [] : PublishPlayerStats(player);

    /// <summary>Marks <paramref name="step"/> and is true: for a condition that started an effect the step reads.</summary>
    internal static bool Marked(Player player, PlayerStatStep step) { MarkPlayerStats(player, step); return true; }

    public static void MarkPlayerStats(Player player, PlayerStatStep step)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.Graph is { } graph) graph.MarkRule((int)step);
    }

    /// <summary>A source changed during combat. Further reads must see it before the next Stats phase.</summary>
    public static void InvalidatePlayerStatSources(Player player)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame)) return;
        frame.Graph?.MarkRule((int)PlayerStatStep.Sources);
        frame.ByFrame = false;
    }

    static void ReservedLifeLimitsChanged(Player player)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || frame.Graph is not { } graph
            || graph.Values.GetValueOrDefault(Stat.MaximumLifeLeechAmountPerLeechPlusPctPer5PctLifeReserved) == 0) return;
        graph.MarkRule((int)PlayerStatStep.TailPanels);
        // Combat keeps fractions even when the rounded panel result is unchanged.
        frame.Updated = true;
    }

    internal static int PlayerStatStepRuns(Player player, PlayerStatStep step) =>
        FrameStatsOf.TryGetValue(player, out var frame) ? frame.StepRuns[(int)step] : 0;

    // A mark or a timed end waits for the next Stats phase (the verifiers compare only once it ran).
    static bool StatsUnsettled(Player player)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || frame.Graph is not { } graph) return false;
        if (graph.MarksPending) return true;
        double clock = AreaTime(player);
        lock (frame.TimedGate)
            return frame.Timed.Values.Any(times => times.Any(t => (t.Now?.Invoke() ?? clock) >= t.At));
    }

    // Game_STATS_FRAME_VERIFY=1: the graph's values against every step run in order now; what differs is a change no
    // mark reached.
    static void VerifyFrame(Player player, FrameStats frame)
    {
        if (frame.Graph is not { } graph) return;
        var kept = graph.Values;
        var fresh = CharacterPlayerStatsSnapshot(player, out _, out _);
        // A change made on another thread after the step, or a timed end reached since, is the next step's: its mark waits.
        if (graph.MarksPending) return;
        double clock = AreaTime(player);
        lock (frame.TimedGate)
            if (frame.Timed.Values.Any(times => times.Any(t => (t.Now?.Invoke() ?? clock) >= t.At))) return;
        var wrong = fresh.Keys.Union(kept.Keys).Where(k => fresh.GetValueOrDefault(k) != kept.GetValueOrDefault(k))
            .Select(k => $"{Stats.Name(k)} {kept.GetValueOrDefault(k)}->{fresh.GetValueOrDefault(k)}").Order().ToArray();
        if (wrong.Length == 0) return;
        string names = string.Join(" ", wrong.Take(12));
        int seen = FrameStatsMisses.AddOrUpdate(string.Join(" ", wrong.Take(12).Select(w => w[..w.IndexOf(' ')])), 1, (_, n) => n + 1);
        if (seen is 1 or 10 or 100 or 1000)
            Console.WriteLine($"[stats-verify] {player.Connection.Remote} {wrong.Length} stat(s) changed unmarked (x{seen}): {names}");
    }

    // ---- the skill list ----

    // The last full skill list (0x2bc, no removals) this client was sent: the Rage, charge, aura, Fortification, Onslaught,
    // Rampage and Antiquarian refreshes resend it whole, about 32 KB, at every change of theirs, also when not one skill
    // changed. An unchanged list is left out. The full refresh (SendCharacterStats) always sends and records it.
    // Skills is what the client holds, by reference (the lists the stat graph built): the 0x1b4 gate (SkillStatDeltas)
    // compares against it. Bytes is null after a 0x1b4 update: the client then holds Skills, not the last whole list.
    sealed class SentSkillList { public byte[]? Bytes; public IReadOnlyList<GrantedSkill>? Skills; public bool Detonate; }
    readonly struct SentSkillListAccessor
    {
        public bool TryGetValue(Player player, out SentSkillList sent)
        {
            if (player.ActorComp.SentSkillList is SentSkillList existing) { sent = existing; return true; }
            sent = null!;
            return false;
        }
        public SentSkillList GetOrCreateValue(Player player)
        {
            if (player.ActorComp.SentSkillList is SentSkillList existing) return existing;
            var created = new SentSkillList();
            player.ActorComp.SentSkillList = created;
            return created;
        }
    }
    static readonly SentSkillListAccessor SentSkillLists = default;

    /// <summary>Records a mine-detonation flag (Actor flag0 bit7) published apart from the skill list: on the minion roster
    /// change of a throw or a removal, or on an empty skill update. The client applies the flag on its own (#1963), so the
    /// skill list it holds now carries it too; left unrecorded, the next stat refresh saw the flag differ and resent every
    /// skill (0x2bc), which replaces the client's skill instances and drops a held Detonate Mines (D) until it is pressed
    /// again. The last whole-list bytes carry the old flag, so they are dropped.</summary>
    internal static void RecordDetonationPublished(Player player, bool detonate)
    {
        player.Placed.DetonationPublished = detonate;
        if (!SentSkillLists.TryGetValue(player, out var sent)) return;
        lock (sent)
            if (sent.Detonate != detonate) (sent.Detonate, sent.Bytes) = (detonate, null);
    }

    public static byte[] PlayerSkillsIfChanged(Player player, IReadOnlyList<GrantedSkill> skills) =>
        [.. PlayerSkillsBatchesIfChanged(player, skills).SelectMany(p => p)];

    public static byte[][] PlayerSkillsBatchesIfChanged(Player player, IReadOnlyList<GrantedSkill> skills) =>
        PlayerSkillsBatchesIfChanged(player, skills, out _);

    /// <summary>As the overload below, forcing the skill-bar restore: a change that can empty a bound slot (an aura
    /// turning on or off) sends the bar even when it reads the same as the last one.</summary>
    public static byte[][] PlayerSkillsBatchesIfChanged(Player player, IReadOnlyList<GrantedSkill> skills, bool forceRestore) =>
        PlayerSkillsBatchesIfChanged(player, skills, out _, forceRestore);

    /// <summary>The skill records to send for a refresh: the changed stats as 0x1b4 records when nothing but stat values
    /// changed (SkillStatDeltas), otherwise the whole list. <paramref name="wholeList"/> is true when the whole list is
    /// what goes out, which replaces the client's skill records.</summary>
    public static byte[][] PlayerSkillsBatchesIfChanged(Player player, IReadOnlyList<GrantedSkill> skills, out bool wholeList) =>
        PlayerSkillsBatchesIfChanged(player, skills, out wholeList, forceRestore: false);

    public static byte[][] PlayerSkillsBatchesIfChanged(Player player, IReadOnlyList<GrantedSkill> skills, out bool wholeList,
        bool forceRestore)
    {
        wholeList = false;
        if (SkillStatDeltasAtGate(player, skills, out bool detonate) is { } deltas)
        {
            RecordSkillDeltas(player, skills, detonate);
            // Unlike SendSkills, stat-only callers have no separate cooldown send after this batch.
            foreach (var state in player.SingleUseCooldowns.Values)
                if (state.NativeRefreshDue(player.Connection.ServerFrame))
                    return DueCooldownRecord(player, player.ProjectileEpoch) is { } cooldown ? [.. deltas, cooldown] : deltas;
            return deltas;
        }
        var batches = InstanceEntities.PlayerSkillsChangeBatches(player.Id, skills, [], canDetonateMines: detonate = CanDetonateMines(player));
        byte[] flat = batches.Length == 1 ? batches[0] : [.. batches.SelectMany(p => p)];
        var sent = SentSkillLists.GetOrCreateValue(player);
        lock (sent)
        {
            if (sent.Bytes is { } last ? last.AsSpan().SequenceEqual(flat)
                : ReferenceEquals(sent.Skills, skills) && sent.Detonate == detonate) return [];
            if (DeferMomentumChannelSkills(player) && player.ClientSkillIds.SetEquals(skills.Select(s => s.Id))) return [];
            (sent.Bytes, sent.Skills, sent.Detonate) = (flat, skills, detonate);
        }
        wholeList = true;
        // Any 0x02bc Actor skill-list update can reset client-side skill bar bindings; schedule a coalesced 0x0053 restore.
        // A skill really joining or leaving can empty a bound slot, so that restore goes out even when the bar reads the
        // same; a list whose skills are all the ones the client holds only changed their stats (live 2026-11-26: those
        // restores replayed the guard's ring several times a second).
        bool membershipChanged = !player.ClientSkillIds.SetEquals(skills.Select(s => s.Id));
        _ = RestoreSkillBarAfterActorUpdate(player, force: forceRestore || membershipChanged);
        // The replacement also refreshes a held guard's zero-rate entry into counting (0x141ef1573, 11-skills §9), and
        // a re-held entry a couple of frames later still leaves the ring counting for that gap (live 2026-11-26). The
        // held entry rides in the same flush, directly behind the list, so the bar never counts during the buff (#1127).
        return HeldGuardCooldownRefresh(player) is { Length: > 0 } held ? [.. batches, held] : batches;
    }

    // What the full refresh sent: the base the next partial refresh compares with.
    public static void RecordPlayerSkills(Player player, IReadOnlyList<GrantedSkill> skills)
    {
        var batches = InstanceEntities.PlayerSkillsChangeBatches(player.Id, skills, [], canDetonateMines: CanDetonateMines(player));
        byte[] flat = batches.Length == 1 ? batches[0] : [.. batches.SelectMany(p => p)];
        var sent = SentSkillLists.GetOrCreateValue(player);
        lock (sent) (sent.Bytes, sent.Skills, sent.Detonate) = (flat, skills, CanDetonateMines(player));
    }

    /// <summary>A stat of the skill as the client last received it in the skill list (0 when the skill went without it),
    /// null when the skill was not sent. The client times some effects by the skill's stats it holds, not the
    /// character's current ones (Hammerfalls' waves).</summary>
    public static int? SentSkillStat(Player player, ushort skillId, uint stat)
    {
        if (!(stat is var key) || !SentSkillLists.TryGetValue(player, out var sent)) return null;
        lock (sent)
        {
            if (sent.Skills?.FirstOrDefault(s => s.Id == skillId) is not { } skill) return null;
            foreach (var (k, value) in skill.Stats ?? []) if (k == key) return value;
            return 0;
        }
    }
}
