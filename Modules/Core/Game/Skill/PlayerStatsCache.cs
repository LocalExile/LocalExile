using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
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
        BuildScopeOf(player) is { Building: true, CharacterSnapshot: { } building }
            ? building.GetValueOrDefault(key)
            : FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
                ? graph.Values.GetValueOrDefault(key) : CachedPlayerStats(player, out _).GetValueOrDefault(key);

    // Combat marks schedule the next Stats phase. Between rules, read the same snapshot as graph.Values, unless
    // the build or providers changed (e.g. a projectile landing after a weapon swap).
    static IReadOnlyDictionary<uint, int>? CurrentFrameStatSources(Player player, bool forGems = false)
    {
        if (StatGraph.InRule || !FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame
            || frame.Graph is null) return null;
        var outputs = frame.Outputs;
        var snapshot = Volatile.Read(ref outputs.SourcesState);
        if (snapshot is null) return null;
        // OutsideRuns is thread-local. Gem providers must see any changes made by league or mod code since the sum.
        if (forGems && (IndependentGemSources || snapshot.OutsideRuns != GameEventOwners.OutsideRuns
            || snapshot.Thread != Environment.CurrentManagedThreadId)) return null;
        if (snapshot.TattooRevision != player.Character.TattooRevision || snapshot.Level != player.Pools.Level
            || !ReferenceEquals(snapshot.Clusters, player.Character.ClusterPassives)) return null;
        long clock = SourceRevisionClock.Value;
        if (snapshot.Clock != clock)
        {
            long revision = PlayerSourceInputRevision(player);
            if (revision != snapshot.Revision) return null;
            if (SourceRevisionClock.Value == clock)
            {
                var updated = snapshot with { Clock = clock };
                if (Interlocked.CompareExchange(ref outputs.SourcesState, updated, snapshot) != snapshot) return null;
                snapshot = updated;
            }
            else return null;
        }
        if (SourceRevisionClock.Value != snapshot.Clock) return null;
        var items = ItemsOfUnread(player);
        return ReferenceEquals(items, snapshot.Items) && items.Changes == snapshot.ItemChanges
            && items.GemContent == snapshot.GemContent && Volatile.Read(ref outputs.FlaskUses) == snapshot.FlaskUses
            ? snapshot.Sources : null;
    }

    // Stat rules and off-frame reads always build from current inputs.
    internal static IReadOnlyDictionary<uint, int> RawStatSourceValues(Player player, bool forGems = false)
    {
        if (CurrentFrameStatSources(player, forGems) is { } frameSources) return frameSources;
        if (!StatGraph.InRule && (!forGems || !IndependentGemSources) && BuildScopeOf(player) is { } scope)
        {
            var items = ItemsOfUnread(player);
            long inputRev = PlayerSourceInputRevision(player);
            long flaskUses = FrameStatsOf.TryGetValue(player, out var frame)
                ? Volatile.Read(ref frame.Outputs.FlaskUses) : 0;
            long outsideRuns = GameEventOwners.OutsideRuns;
            int thread = Environment.CurrentManagedThreadId;
            if (scope.RawSources is { } cached && ReferenceEquals(scope.RawSourcesItems, items)
                && scope.RawSourcesItemChanges == items.Changes && scope.RawSourcesGemContent == items.GemContent
                && scope.RawSourcesRevision == inputRev && scope.RawSourcesFlaskUses == flaskUses
                && scope.RawSourcesLevel == player.Pools.Level
                && ReferenceEquals(scope.RawSourcesClusters, player.Character.ClusterPassives)
                && (!forGems || (scope.RawSourcesOutsideRuns == outsideRuns && scope.RawSourcesThread == thread)))
                return cached;
            var built = CharacterStatSources(player).Stats;
            scope.RawSources = built;
            scope.RawSourcesItems = items;
            scope.RawSourcesItemChanges = items.Changes;
            scope.RawSourcesGemContent = items.GemContent;
            scope.RawSourcesRevision = inputRev;
            scope.RawSourcesFlaskUses = flaskUses;
            scope.RawSourcesLevel = player.Pools.Level;
            scope.RawSourcesClusters = player.Character.ClusterPassives;
            scope.RawSourcesOutsideRuns = outsideRuns;
            scope.RawSourcesThread = thread;
            return built;
        }
        return CharacterStatSources(player).Stats;
    }

    // The revisions a Sources step output depends on beyond the conditions the stat graph marks itself.
    internal static long PlayerSourceInputRevision(Player player) =>
        GameEvents.Stats.Revision + GameEvents.PlayerStatSources.Revision + GameEvents.PoolSources.Revision
        + GameEvents.PlayerModifiers.Revision + GameHooks.BeforeCharges.Revision
        + GameEvents.ItemStatSources.Revision + GameEvents.ItemExtraMods.Revision + GameEvents.GrantedPassives.Revision
        + GameEvents.RequirementAttribute.Revision + GameEvents.RequirementExemptions.Revision
        + GameEvents.EquipmentHandRules.Revision + GameEvents.GrantedSkills.Revision + GameEvents.GrantedSkillExecutable.Revision
        + PassiveTree.StatsHookRevision + PassiveTree.MasteryStatsHookRevision + ClusterJewelStats.AlsoGrantHookRevision
        + StatCaps.HookRevision + GameHooks.SkillHooksRevision + EffectRules.Revision
        + GameData.Current.Revision + GameData.OverlayRevision + Quantities.Version
        + StatConditions.TableRevision + ChargeEffects.TableRevision
        + player.Character.TattooRevision + player.PassiveRevision;

    /// <summary>The raw passive and item stats. Uses the current frame's sources when available, otherwise rebuilds them.
    /// Stat rules can read their in-scope <see cref="StatMap"/> for inputs tracked by <see cref="StatGraph"/>.</summary>
    public static IReadOnlyDictionary<uint, int> StatSourceValues(Player player)
    {
        var sources = RawStatSourceValues(player);
        return BuildScopeOf(player) is { Building: true, CurrentTracker: { } tracker }
            ? new TrackedStatMap(sources, tracker) : sources;
    }

    /// <summary>The player's stats, not to be changed: in an area's frames the graph's last step's values, off them a
    /// fresh build.</summary>
    public static IReadOnlyDictionary<uint, int> PlayerStatValues(Player player) =>
        BuildScopeOf(player) is { Building: true, CharacterSnapshot: { } building }
            ? building
            : FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
                ? graph.Values : CharacterPlayerStatsSnapshot(player, out _, out _);

    /// <summary>Monotonic revision of the active frame's <see cref="StatGraph"/> when <paramref name="stats"/> is that
    /// graph's <see cref="StatGraph.Values"/>, or <c>-1</c> for off-frame / standalone snapshots.</summary>
    public static long PlayerStatVersion(Player player, IReadOnlyDictionary<uint, int>? stats = null) =>
        FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
        && (stats is null || ReferenceEquals(graph.Values, stats))
            ? graph.Version : -1L;

    // True only when stats is still the active frame graph's clean, un-invalidated snapshot for this area.
    static bool PlayerStatSnapshotCurrent(Player player, IReadOnlyDictionary<uint, int> stats, long version) =>
        version >= 0
        && FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph
        && ReferenceEquals(graph.Values, stats) && graph.Version == version
        && ReferenceEquals(frame.Area, player.Frames.Area)
        && !graph.MarksPending
        && CurrentFrameStatSources(player) is not null;

    public static Dictionary<uint, int> CachedPlayerStats(Player player, out double baselineLifePerSecond) =>
        CachedPlayerStats(player, out baselineLifePerSecond, out _);

    public static Dictionary<uint, int> CachedPlayerStats(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond) =>
        CachedPlayerStats(player, out baselineLifePerSecond, out baselineEnergyShieldFromLifePerSecond, out _);

    internal static IReadOnlyDictionary<uint, int> CachedPlayerStatsReadOnly(Player player,
        out double baselineLifePerSecond, out double baselineEnergyShieldFromLifePerSecond,
        out (long Flat, long Percent) timedLifeRegeneration)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph)
        {
            baselineLifePerSecond = frame.Outputs.BaselineLifePerSecond;
            baselineEnergyShieldFromLifePerSecond = frame.Outputs.BaselineEnergyShieldFromLifePerSecond;
            timedLifeRegeneration = frame.Outputs.TimedLifeRegeneration;
            return graph.Values;
        }
        return CharacterPlayerStatsSnapshot(player, out baselineLifePerSecond,
            out baselineEnergyShieldFromLifePerSecond, out _, out timedLifeRegeneration);
    }

    static Dictionary<uint, int> CachedPlayerStats(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond, out (long Flat, long Percent) timedLifeRegeneration)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame) && frame.ByFrame && frame.Graph is { } graph)
        {
            baselineLifePerSecond = frame.Outputs.BaselineLifePerSecond;
            baselineEnergyShieldFromLifePerSecond = frame.Outputs.BaselineEnergyShieldFromLifePerSecond;
            timedLifeRegeneration = frame.Outputs.TimedLifeRegeneration;
            return new(graph.Values);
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
            panelSources = capturePanelSources ? PanelSources(player, graph.ValuesBefore((int)PlayerStatStep.TailPanels)) : null;
            return new(graph.Values);
        }
        return CharacterPlayerStatsSnapshot(player, out baselineLifePerSecond, out panelSources, capturePanelSources);
    }

    // ---- stats by frame ----

    // A player's stats in an area's frames: a stat graph with a rule per step (PlayerStatSteps.cs), stepped once in the
    // Stats phase; a step runs again when a stat it read changed before it or a change marks it, and reads in between see
    // the last step. The character panel is published there too, once a frame however many changes asked for it.
    sealed class FrameStats
    {
        public bool ByFrame;
        public StatGraph? Graph;
        public readonly PlayerStepOutputs Outputs = new();
        // Null until the Sources step finishes, so an event racing a rebuild always schedules another pass.
        public volatile RecentEvents.Dependencies? RecentReads;
        public PlayerStatChange? Publish;
        // A Build publication must rebuild the skill list from its current non-stat inputs even if no stat value changed.
        public bool SkillsDirty;
        // The graph's values changed: the stats (and the skills that follow them) go to the client.
        public bool PublishValues;
        public bool RenewedAura;
        // The values or a condition changed: PlayerStatsUpdated runs after the step.
        public volatile bool Updated;
        // The last immutable graph.Values proven to contain no positive curse_on_hit_%_* unique hex stats.
        public volatile IReadOnlyDictionary<uint, int>? NoUniqueCurseOnHitPctFor;
        public Task Publishing = Task.CompletedTask;
        public int Steps, Builds, Published;
        // Game_TRACE=budget: the runs of each step in the window.
        public readonly int[] StepRuns = new int[Enum.GetValues<PlayerStatStep>().Length];
        // The steps whose timed effect changes by itself, and when (connection clock): StatsChangeIn.
        // Now: the clock the time is on (StatsChangeAt); null for the connection's.
        // A step may read effects on several clocks: one time per clock (the connection's, then each other by identity).
        public readonly Dictionary<PlayerStatStep, List<(double At, Func<double>? Now)>> Timed = [];
        public readonly List<(PlayerStatStep Step, double At, Func<double>? Now)> TimedChecks = [];
        // The conditions of life, mana and moving the steps read, as last marked; when moving next changes by itself.
        public long Conditions = -1;
        public double MovingCheckAt = double.PositiveInfinity;
        // Until when the player has hit an enemy recently, as last marked: a hit inside it changes nothing the steps read.
        public double HitRecentlyUntil = double.NegativeInfinity;
        public double Clock;
        // The area the steps last ran in: a new one has none of the last one's stat buffs.
        public GameArea? Area;
        public Player.AreaRegistration? Registration;
        // The items the steps last saw, and their change count (StatInput.Items).
        public PlayerInventories? Items;
        public Action? ItemsChangedHandler;
        public Action? RuleAilmentsChangedHandler;
        public long ItemChanges, GemContent;
        public AreaBuffs.RowChanges? BuffRows;
        public long BuffRowVersion;
        public int WorldRevision;
        public int EffectRulesRevision;
        public int QuantitiesVersion;
        public long FxOverlayRevision = -1;
        public long StatConditionsRevision = -1;
        public long ChargeEffectsRevision = -1;
        public long StatsEventRevision = -1;
        public long DerivedStatsEventRevision = -1;
        public long SourceHooksRevision = -1;
        public long SkillHooksRevision = -1;
        public int BowArrows;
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
        if (frame.ByFrame) lock (frame) frame.Publish ??= PlayerStatChange.Sources;
    }

    internal static void ObserveBuffRows(Player player, bool needed)
    {
        // A rule may build a different player's stats while the outer frame is running.
        if (runningFrame is not { } frame || !FrameStatsOf.TryGetValue(player, out var own)
            || !ReferenceEquals(frame, own)) return;
        frame.BuffRows = needed ? player.Area.Buffs.ObserveRows(player.Id, player, out _, player.Instance?.Presence) : null;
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
        if (!double.IsFinite(at)) return;
        lock (frame.Timed)
        {
            if (!frame.Timed.TryGetValue(runningStep, out var times)) frame.Timed[runningStep] = times = [];
            for (int i = 0; i < times.Count; i++)
            {
                if (times[i].Now != now) continue;
                if (at < times[i].At) times[i] = (at, now);
                return;
            }
            times.Add((at, now));
        }
    }

    // The frame owns the scratch list. Verifiers may run concurrently and take their own copy. A clock
    // can call back into the game, so read it outside the timer lock and only in the Stats phase or a verifier.
    static bool CheckTimedSteps(FrameStats frame, double clock, StatGraph? mark = null)
    {
        var checks = mark is null ? new List<(PlayerStatStep, double, Func<double>?)>() : frame.TimedChecks;
        lock (frame.Timed)
            foreach (var (step, times) in frame.Timed)
                foreach (var (at, now) in times) checks.Add((step, at, now));
        PlayerStatStep? due = null;
        try
        {
            foreach (var (step, at, now) in checks)
            {
                if (step == due) continue;
                double time;
                try { time = now is null ? clock : now(); }
                catch (Exception e)
                {
                    ServerLog.EnqueueDiagnostic($"[stats] timed clock failed for {step}: {ServerLog.Describe(e)}");
                    time = double.PositiveInfinity;
                }
                if (time < at) continue;
                if (mark is null) return true;
                // Running the marked rule clears all its old deadlines and schedules the next ones.
                mark.MarkRule((int)step);
                due = step;
            }
            return due is not null;
        }
        finally { checks.Clear(); }
    }

    static readonly ConditionalWeakTable<Player, FrameStats> FrameStatsOf = new();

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
        readers[(int)PlayerStatChange.IncomingAilments] = [PlayerStatStep.Sources, PlayerStatStep.Recovery, PlayerStatStep.TailOffence];
        readers[(int)PlayerStatChange.God] = [PlayerStatStep.Sources, PlayerStatStep.God];
        readers[(int)PlayerStatChange.Panel] = [];
        readers[(int)PlayerStatChange.Resonance] = [PlayerStatStep.Resonance];
        return readers;
    }

    // What a build change changes that the steps read as tracked inputs: whatever step read them runs again.
    static readonly StatInput[] BuildInputs = [StatInput.Items, StatInput.Passives, StatInput.Pools];

    static void InvalidateBuild(Player player, FrameStats frame)
    {
        Volatile.Write(ref frame.Outputs.SourcesState, null);
        ActiveSkillSets.Remove(player);
    }

    // In an area's frames: marks the steps that read the change and asks the Stats phase to publish the panel
    // (SendCharacterStats); false off the frames, which publish at once.
    static bool PublishByFrame(Player player, PlayerStatChange change, bool renewedAura = false)
    {
        if (!FrameStatsOf.TryGetValue(player, out var frame) || !frame.ByFrame || frame.Graph is not { } graph) return false;
        if (change is PlayerStatChange.Build or PlayerStatChange.God) InvalidateBuild(player, frame);
        foreach (var step in PlayerStatChangeReaders[(int)change]) graph.MarkRule((int)step);
        if (change == PlayerStatChange.Build)
            foreach (var input in BuildInputs) graph.MarkInput((int)input);
        // A build or an aura may change skills, reservations or the bar. A renewal can omit an unchanged
        // skill list only when no other change has requested the full resync.
        lock (frame)
        {
            if (change == PlayerStatChange.Build) frame.SkillsDirty = true;
            if (change == PlayerStatChange.Build || change == PlayerStatChange.Auras && !renewedAura) frame.Publish ??= change;
            else
            {
                frame.PublishValues = true;
                frame.RenewedAura |= renewedAura;
            }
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
    static readonly ulong WalkDynamicKeys =
        (1UL << (int)SkillDynamicKey.StationaryWalk) | (1UL << (int)SkillDynamicKey.DoubleStrikeStages)
        | (1UL << (int)SkillDynamicKey.Intensity) | (1UL << (int)SkillDynamicKey.Momentum)
        | (1UL << (int)SkillDynamicKey.ActionFactor) | (1UL << (int)SkillDynamicKey.NearbyEnemies);

    internal static void PlayerStatInputChanged(Player player, StatInput input)
    {
        if (input == StatInput.Walk) SkillDynamic.MarkChanged(player, WalkDynamicKeys);
        if (input == StatInput.Mana)
            SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.PlayerMana)
                | (1UL << (int)SkillDynamicKey.UnreservedMana));
        if (input == StatInput.Pools)
        {
            SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.EnergyShieldMaximum)
                | (1UL << (int)SkillDynamicKey.ReservedMana) | (1UL << (int)SkillDynamicKey.UnreservedMana)
                | (1UL << (int)SkillDynamicKey.PlayerMana) | (1UL << (int)SkillDynamicKey.UnreservedLife)
                | (1UL << (int)SkillDynamicKey.ActionFactor));
            RefreshBloodRageDegen(player);
        }
        if (input == StatInput.EnergyShield)
            SkillDynamic.MarkChanged(player, SkillDynamicKey.EnergyShieldMaximum);
        if (input == StatInput.Life)
        {
            SkillDynamic.MarkChanged(player, SkillDynamicKey.UnreservedLife);
            GrantLowLifeElusiveLocked(player);
        }
        if (!FrameStatsOf.TryGetValue(player, out var frame) || frame.Graph is not { } graph) return;
        switch (input)
        {
            case StatInput.Pools or StatInput.Items or StatInput.Passives:
                // Charges and temporary buffs replace Pools too. Only a level change is structural.
                if (input != StatInput.Pools) InvalidateBuild(player, frame);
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
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PetrifiedBlood);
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
    internal static void StepPlayerStats(Player player) => StepPlayerStats(player, null);

    /// <summary>For an unframed peer the caller supplies the area whose roster it just read.</summary>
    internal static void StepPlayerStats(Player player, GameArea? currentArea)
    {
        if (!CurrentGameWork || !player.CanPublishToArea || !player.Connection.PlayerSent) return;
        // A transfer can invalidate that roster. Use the same area as PlayerStatSnapshotCurrent, never a
        // foreign area's clock or Life component. Timed marks are still consumed only by the Stats phase.
        if (currentArea is not null && !ReferenceEquals(currentArea, player.Frames.Area)) return;
        if (player.PlayerUpdatesState is null && !player.HasClient
            && InterruptedUpdates.TryGetValue(player.Registration.Entity, out _))
            EnsurePlayerUpdates(player);
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates))
            return;
        var frame = FrameStatsOf.GetValue(player, static _ => new());
        StepOwnAuras(player);
        double clock = AreaTime(player);
        frame.Clock = clock;
        var graph = frame.Graph ??= PlayerStatGraph(player, frame);
        CheckMomentumPresentation(player, clock);
        RefreshDoubleStrikeMomentum(player, clock);
        var area = player.Frames.Area;
        if (currentArea is not null && !ReferenceEquals(currentArea, area)) return;
        var registration = player.Registration;
        if (frame.Registration != registration)
        {
            if (frame.Registration is not null)
            {
                // The previous list may still be staged under the old registration.
                // Publish the current values once even if no threshold changed.
                lock (frame) frame.PublishValues = true;
                // An unframed player can miss stat-buff changes while off the roster.
                if (ReferenceEquals(frame.Area, area)) PlayerStatBuffsChanged(player);
                area?.Life.Changed(player);
                PresentReave(player);
                RestoreCycloneStages(player);
                graph.MarkRule((int)PlayerStatStep.Resonance);
                PresentStats(player);
            }
            frame.Registration = registration;
        }
        if (!ReferenceEquals(frame.Area, area))
        {
            if (frame.Area is not null)
            {
                frame.Area.Buffs.StopObservingRows(player.Id, player);
                if (frame.BuffRows is not null) graph.MarkRule((int)PlayerStatStep.Recovery);
                PlayerStatBuffsChanged(player);
            }
            frame.Area = area;
        }
        CheckTimedSteps(frame, clock, graph);
        if (clock >= frame.MovingCheckAt) PlayerStatInputChanged(player, StatInput.Walk);
        var items = ItemsOfUnread(player);
        // A world reload, mod fx overlay, or quantity formula change can affect granted skills, panel derivations, and kill rolls on identical equipment.
        int worldRevision = GameData.Current.Revision;
        int effectRevision = EffectRules.Revision;
        int quantitiesVersion = Quantities.Version;
        long fxOverlayRev = GameData.OverlayRevision;
        long condRev = StatConditions.TableRevision;
        long chargeRev = ChargeEffects.TableRevision;
        bool quantitiesChanged = frame.Items is not null && frame.QuantitiesVersion != quantitiesVersion;
        bool effectsChanged = frame.Items is not null && frame.EffectRulesRevision != effectRevision;
        bool fxChanged = frame.Items is not null
            && (frame.FxOverlayRevision != fxOverlayRev || frame.StatConditionsRevision != condRev || frame.ChargeEffectsRevision != chargeRev);
        // A batch level-up can change supports without persisting the inventory. Ordinary gem XP keeps its layout.
        bool itemsChanged = !ReferenceEquals(items, frame.Items) || items.Changes != frame.ItemChanges
            || items.GemContent != frame.GemContent;
        if (itemsChanged || frame.WorldRevision != worldRevision || effectsChanged || quantitiesChanged || fxChanged)
        {
            if (frame.Items is not null) graph.MarkInput((int)StatInput.Items);
            if (quantitiesChanged)
                for (int i = 0; i < PlayerSteps.Length; i++) graph.MarkRule(i);
            else if (effectsChanged || fxChanged)
            {
                graph.MarkRule((int)PlayerStatStep.Sources);
                graph.MarkRule((int)PlayerStatStep.ActiveEffectRules);
                if (frame.FxOverlayRevision != fxOverlayRev) graph.MarkRule((int)PlayerStatStep.Auras);
            }
            // Reconfigure cached effects even when a world rule, overlay, or quantity override changed while source stats stayed the same.
            if (frame.WorldRevision != worldRevision || effectsChanged || quantitiesChanged || fxChanged) frame.Updated = true;
            (frame.Items, frame.ItemChanges, frame.GemContent, frame.WorldRevision, frame.EffectRulesRevision, frame.QuantitiesVersion,
                frame.FxOverlayRevision, frame.StatConditionsRevision, frame.ChargeEffectsRevision) =
                (items, items.Changes, items.GemContent, worldRevision, effectRevision, quantitiesVersion, fxOverlayRev, condRev, chargeRev);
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
        long sourcesRev = PlayerSourceInputRevision(player);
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
        // The effect rules keep a granted skill's cooldown, which is no stat.
        if (skillHooksChanged) frame.Updated = true;
        int bowArrows = NextBowArrows(player, graph.Values);
        bool bowArrowsChanged = frame.BowArrows != bowArrows;
        frame.BowArrows = bowArrows;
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
            graph.MarkRule((int)PlayerStatStep.Recovery);
        frame.Outputs.PassTailHands = null;
        var outer = runningFrame;
        runningFrame = frame;
        bool built;
        long statProbe = ConnectionPerformance.ProbeStart();
        long previousRuns = statProbe == 0 ? 0 : graph.RuleRuns;
        try { built = graph.Step(); }
        finally
        {
            runningFrame = outer;
            frame.Outputs.PassTailHands = null;
            // Step's result only reports published changes. A recomputation can produce the same values.
            if (statProbe != 0 && graph.RuleRuns != previousRuns)
                player.Connection.Performance.StatBuild(statProbe);
        }
        if (built || !frame.ByFrame)
            frame.NoUniqueCurseOnHitPctFor = HasAnyUniqueCurseOnHitPct(graph.Values) ? null : graph.Values;
        // The first skill build can already use this step, including when CheckConditions marks the next one.
        frame.ByFrame = true;
        if (frame.Conditions < 0 || built) CheckConditions(player, frame, graph);
        if (built || frame.Updated)
        {
            bool forced = frame.Updated;
            frame.Updated = false;
            PlayerStatsUpdated(player, graph.Values, forced ? null : graph.Changed);
        }
        // The skills follow the stats in the same phase (ActiveSkills): a use in the next frame reads them. Dynamic
        // inputs that are not stats (charges, buff state, timed windows) are checked too, so a dynamic-only change or
        // a time-based expiry refreshes records and the cached SupportedGem without waiting for an unrelated stat change.
        bool skillsFollow;
        lock (frame) skillsFollow = frame.SkillsDirty || frame.Publish == PlayerStatChange.Build;
        bool skillsRevisionDirty = false, skillsDynamicChanged = false;
        if (!built && !skillHooksChanged && !quantitiesChanged && !fxChanged && !bowArrowsChanged && !skillsFollow
            && PlayerSkillsStates.TryGetValue(player, out var skillState))
        {
            bool revisionMoved = Volatile.Read(ref player.SkillDynamicRevision)
                != Volatile.Read(ref skillState.DynamicRevision);
            ulong marks = Volatile.Read(ref player.SkillDynamicChangedMask);
            // Marks for keys no cached skill reads do not invalidate the skill cache or rebuild it.
            bool relevantMarks = marks == 0 || (marks & skillState.Inputs.Dynamic.Mask) != 0;
            skillsRevisionDirty = revisionMoved && relevantMarks;
            // Cheap keys are polled every Stats phase; expensive state readers only when their key was marked.
            ulong check = SkillDynamic.CheapPollMask | skillState.Inputs.Dynamic.Conflicts;
            if (skillsRevisionDirty) check |= marks != 0 ? marks : SkillDynamic.AllKeysMask;
            skillsDynamicChanged = skillState.Inputs.Dynamic.ChangedMask(player, check) != 0;
        }
        bool skillsExpired = !built && !skillsFollow && ActiveSkillsExpired(player);
        if (skillsExpired)
        {
            // A timed dynamic input expired: validate every tracked key once when PlayerSkills refreshes.
            SkillDynamic.MarkChanged(player);
            skillsDynamicChanged = true;
        }
        if (built || itemsChanged || skillHooksChanged || quantitiesChanged || fxChanged || bowArrowsChanged || skillsFollow
            || skillsRevisionDirty || skillsDynamicChanged || skillsExpired)
        {
            // Maxima and reservations follow the stats: the Life component compares the pools at the frame's end.
            if (built) area?.Life.Changed(player);
            PlayerSkills(player);
            ReadyActiveSkills(player);
        }
        if (VerifyFrameStats) VerifyFrame(player, frame);
        if (built) frame.Builds++;
        if (++frame.Steps == 300)
        {
            // Game_TRACE=budget: how often the phase changed them and published them (300 frames, about 10 s).
            if (ServerTrace.Budget)
            {
                var busiest = frame.StepRuns.Select((runs, step) => (runs, step: (PlayerStatStep)step)).Where(r => r.runs > 0)
                    .OrderByDescending(r => r.runs).Take(6).Select(r => $"{r.step} {r.runs}");
                ServerLog.EnqueueDiagnostic($"[stats] {player.Connection.Remote} {frame.Builds} change(s), {graph.RuleRuns} step run(s) so far, {frame.Published} panel(s) in {frame.Steps} frames; {string.Join(", ", busiest)}");
            }
            Array.Clear(frame.StepRuns);
            frame.Steps = frame.Builds = frame.Published = 0;
        }
        // Presenters also drive buffs, quests, minions and flask triggers. Only the discarded private bytes
        // are optional. Check again in their gated builders, where the sink may have changed since this step.
        RunStatPresentations(player);
        bool dropPrivate = PrivateStatOutputUnobserved(player);
        if (player.SkillBarPending && !player.SkillListPending && !Program.HasDroppedOutbox(player)
            && frame.Publishing.IsCompleted)
        {
            player.SkillBarPending = false;
            _ = RestoreSkillBarAfterActorUpdate(player, force: true);
        }
        // Momentum requests a refresh on release. Keep the missing list pending without forcing a panel
        // each frame or queuing a second refresh while the first waits at the send gate.
        bool restoreSkills = !dropPrivate && frame.Publishing.IsCompleted && player.SkillListPending
            && !DeferMomentumChannelSkills(player);
        PlayerStatChange? why;
        bool renewedAura, soulsOnly;
        lock (frame)
        {
            // A stat-only presenter ahead of us at the gate can already have restored the list.
            if (restoreSkills || built || skillHooksChanged || quantitiesChanged || fxChanged || bowArrowsChanged || skillsDynamicChanged)
                frame.PublishValues = true;
            if (!frame.Publishing.IsCompleted) return;
            // Soul balances are independent of the skill list. A channel can defer that list for
            // many frames, but its balance can still use the single in-flight publication slot.
            soulsOnly = frame.Publish is null && !frame.PublishValues;
            if (soulsOnly && (dropPrivate || player.HasClient || !VaalSoulsUnpresented(player))) return;
            renewedAura = frame.RenewedAura && frame.Publish is null;
            why = renewedAura ? PlayerStatChange.Auras : frame.Publish;
            frame.Publish = null;
            frame.RenewedAura = frame.PublishValues = false;
            if (!dropPrivate && !soulsOnly) frame.Published++;
        }
        frame.Publishing = AsPlayer(player, updates, () => soulsOnly ? SendVaalSouls(player) : why is { } asked
            ? PublishCharacterStats(player, asked, renewedAura)
            : PublishStatValues(player));
    }

    static StatGraph PlayerStatGraph(Player player, FrameStats frame)
    {
        var graph = new StatGraph();
        var reader = new RecentEvents.ReadScope(player.RecentEvents);
        foreach (var step in Enum.GetValues<PlayerStatStep>())
            graph.AddRule(view =>
            {
                // A run reports its timed effects again (StatsChangeIn), so the last run's go.
                lock (frame.Timed) frame.Timed.Remove(step);
                frame.StepRuns[(int)step]++;
                var outer = runningStep;
                runningStep = step;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    if (step == PlayerStatStep.Sources)
                    {
                        frame.RecentReads = null;
                        using var reads = reader.Begin();
                        RunPlayerStep(step, player, view, frame.Outputs);
                        frame.RecentReads = reads.IncludingSnapshot(player.StatSourcesCache?.Key.Recent);
                    }
                    else RunPlayerStep(step, player, view, frame.Outputs);
                }
                finally
                {
                    runningStep = outer;
                    double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    // A step this slow is a frame the client waits for.
                    if (ms >= 10) ServerLog.EnqueueDiagnostic($"[stats] {player.Connection.Remote} step {step} took {ms:0} ms");
                }
            });
        // The first step builds them all.
        for (int i = 0; i < PlayerSteps.Length; i++) graph.MarkRule(i);
        // The connection's timed states report their changes; the steps that read them report when they change by
        // themselves (StatsChangeIn, StatsChangeAt).
        void On(PlayerStatStep[] steps, Action<Action> wire) => wire(() => { foreach (var s in steps) MarkPlayerStats(player, s); });
        const ulong RecentDynamicKeys =
            (1UL << (int)SkillDynamicKey.RecentShatteredEnemy) | (1UL << (int)SkillDynamicKey.RecentConsumedCorpse)
            | (1UL << (int)SkillDynamicKey.RecentDetonatedMine) | (1UL << (int)SkillDynamicKey.RecentTriggeredTrap)
            | (1UL << (int)SkillDynamicKey.RecentChangedStance)
            | (1UL << (int)SkillDynamicKey.ElementalOverloadWindows);
        // Replace the player's catch-all notification with the keyed ones. Skill windows are independent
        // of the item and passive conditions, including when no stat source reads the event.
        player.RecentEvents.Changed = null;
        player.RecentEvents.HistoryChanged = () =>
        {
            if (frame.RecentReads?.ReadsHistory != false) MarkPlayerStats(player, PlayerStatStep.Sources);
        };
        player.RecentEvents.SkillCritChanged = () =>
        {
            if (frame.RecentReads?.ReadsSkillCrit != false) MarkPlayerStats(player, PlayerStatStep.Sources);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.ElementalOverloadWindows);
        };
        player.RecentEvents.WindowChanged = key =>
        {
            if (key is null || frame.RecentReads?.ReadsWindow(key) != false)
                MarkPlayerStats(player, PlayerStatStep.Sources);
            ulong dynamicKeys = key switch
            {
                null => RecentDynamicKeys,
                StatConditions.ShatteredEnemy => 1UL << (int)SkillDynamicKey.RecentShatteredEnemy,
                StatConditions.ConsumedCorpse => 1UL << (int)SkillDynamicKey.RecentConsumedCorpse,
                StatConditions.DetonatedMine => 1UL << (int)SkillDynamicKey.RecentDetonatedMine,
                StatConditions.ChangedStance => 1UL << (int)SkillDynamicKey.RecentChangedStance,
                _ => 0,
            };
            if (dynamicKeys != 0) SkillDynamic.MarkChanged(player, dynamicKeys);
        };
        player.RecentEvents.AmountChanged = key =>
        {
            if (key == StatConditions.UsedSkill && MapSkillActionSpeedPerUse(player) != 0)
            {
                SkillDynamic.MarkChanged(player, SkillDynamicKey.ActionFactor);
                MarkPlayerStats(player, PlayerStatStep.TailCritical);
            }
            if (key == StatConditions.UsedSkill && MapSkillCostPerUse(player) != 0
                || frame.RecentReads?.ReadsAmount(key) != false
                || player.StatSourcesCache?.Key.Amounts?.WasRead(key) == true
                || key == StatConditions.ConsumedCorpse
                    && (graph.Values.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctPerCorpseConsumedRecently) > 0
                        || graph.Values.GetValueOrDefault(Stat.CastSpeedPlusPctPerCorpseConsumedRecently) != 0))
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
        On([PlayerStatStep.TotemAura], a => player.Totems.Changed = () =>
        {
            a();
            SkillDynamic.MarkChanged(player, SkillDynamicKey.TotemLiving);
        });
        On([PlayerStatStep.Recovery, PlayerStatStep.Rampage], a => player.Rampage.Changed = () =>
        {
            a();
            SkillDynamic.MarkChanged(player, SkillDynamicKey.RampageStacks);
        });
        On(PlayerStatChangeReaders[(int)PlayerStatChange.Leech], a => LeechOf(player).Changed = a);
        LeechOf(player).DisplayChanged = () => PresentStats(player);
        player.PetrifiedBlood.Changed = () => PresentStats(player);
        player.PhysicalAegis.Changed = () => PresentStats(player);
        player.BlockersChanged = () => PresentNearby(player);
        const ulong AuraDynamicKeys =
            (1UL << (int)SkillDynamicKey.AuraSummary) | (1UL << (int)SkillDynamicKey.BloodAndSand)
            | (1UL << (int)SkillDynamicKey.Phasing) | (1UL << (int)SkillDynamicKey.ActionFactor)
            | (1UL << (int)SkillDynamicKey.MadnessActive) | (1UL << (int)SkillDynamicKey.PetrifiedBlood)
            | (1UL << (int)SkillDynamicKey.ReservedMana) | (1UL << (int)SkillDynamicKey.UnreservedMana)
            | (1UL << (int)SkillDynamicKey.PlayerMana) | (1UL << (int)SkillDynamicKey.UnreservedLife);
        player.AuraStatsDirtied = () =>
        {
            PresentNearby(player);
            SkillDynamic.MarkChanged(player, AuraDynamicKeys);
        };
        var items = ItemsOf(player);
        // Inventories are cached by character name and can outlive a discarded player.
        static Action OnItemsChanged(WeakReference<Player> owner) => () =>
        {
            if (owner.TryGetTarget(out var current)) PresentStats(current);
        };
        Action onItemsChanged = OnItemsChanged(new(player));
        frame.ItemsChangedHandler = onItemsChanged;
        items.Changed = onItemsChanged;
        On(PlayerStatChangeReaders[(int)PlayerStatChange.IncomingAilments],
            a => player.IncomingAilments.Changed = () => { a(); PresentStats(player); });
        On(PlayerStatChangeReaders[(int)PlayerStatChange.ElementalAilments],
            a => player.ElementalAilments.Changed = () =>
            {
                a();
                SkillDynamic.MarkChanged(player, SkillDynamicKey.ActionFactor);
                PresentStats(player);
            });
        On([PlayerStatStep.Sources, PlayerStatStep.ClassAttributes, PlayerStatStep.OvercapCrit, PlayerStatStep.BlockDamage, PlayerStatStep.TailCritical], a =>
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
        // Creation can subscribe before the player has a registration or a Stats frame.
        var area = player.Frames.Area;
        area?.Buffs.StopObservingRows(player.Id, player);
        AuraBuffPublishCaches.Remove(player);
        if (!FrameStatsOf.TryGetValue(player, out var frame)) return;
        if (frame.ItemsChangedHandler is { } handler && ItemsOfUnread(player) is { } items
            && ReferenceEquals(items.Changed, handler))
            items.Changed = null;
        frame.ItemsChangedHandler = null;
        if (frame.RuleAilmentsChangedHandler is { } ruleHandler
            && ReferenceEquals(player.RuleAilments.Changed, ruleHandler))
            player.RuleAilments.Changed = null;
        frame.RuleAilmentsChangedHandler = null;
        if (!ReferenceEquals(frame.Area, area)) frame.Area?.Buffs.StopObservingRows(player.Id, player);
        frame.Items = null;
        Volatile.Write(ref frame.Outputs.SourcesState, null);
        frame.RecentReads = null;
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

    /// <summary>A flask was used by the player or a minion of theirs. Reads before the next Stats phase see its effect and
    /// the use itself (the "during flask effect" and "used a flask recently" conditions): the raw sources and the
    /// after-kill rules are worked out again. The skills stay; spent charges are not in
    /// <see cref="PlayerInventories.Changes"/>.</summary>
    internal static void FlaskUsed(Player player)
    {
        if (FrameStatsOf.TryGetValue(player, out var frame))
        {
            Interlocked.Increment(ref frame.Outputs.FlaskUses);
            frame.Graph?.MarkRule((int)PlayerStatStep.Sources);
        }
    }

    /// <summary>For the key of an answer kept from the raw sources and the after-kill rules: moves with each
    /// <see cref="FlaskUsed"/>.</summary>
    internal static long FlaskUsesOf(Player player) =>
        FrameStatsOf.TryGetValue(player, out var frame) ? Volatile.Read(ref frame.Outputs.FlaskUses) : 0;

    static void ReservedLifeLimitsChanged(Player player)
    {
        SkillDynamic.MarkChanged(player, SkillDynamicKey.UnreservedLife);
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
        return CheckTimedSteps(frame, AreaTime(player));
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
        if (CheckTimedSteps(frame, AreaTime(player))) return;
        var wrong = fresh.Keys.Union(kept.Keys).Where(k => fresh.GetValueOrDefault(k) != kept.GetValueOrDefault(k))
            .Select(k => $"{Stats.Name(k)} {kept.GetValueOrDefault(k)}->{fresh.GetValueOrDefault(k)}").Order().ToArray();
        if (wrong.Length == 0) return;
        string names = string.Join(" ", wrong.Take(12));
        int seen = FrameStatsMisses.AddOrUpdate(string.Join(" ", wrong.Take(12).Select(w => w[..w.IndexOf(' ')])), 1, (_, n) => n + 1);
        if (seen is 1 or 10 or 100 or 1000)
            ServerLog.EnqueueDiagnostic($"[stats-verify] {player.Connection.Remote} {wrong.Length} stat(s) changed unmarked (x{seen}): {names}");
    }

    // ---- the skill list ----

    // World output starts before a player joins the frames. Both it and the outbox survive a Game
    // reload, so the first hidden refresh can be recognized even before the new Stats phase runs.
    static bool PrivateStatOutputUnobserved(Player player) =>
        !player.Connection.WorldOutput.Started && Program.HasDroppedOutbox(player);

    // A scoped builder may need records even when the ordinary outbox drops them.
    enum StatOutput { Discard, Scoped, Publish }

    static StatOutput StatOutputAtGate(Player player)
    {
        if (!PrivateStatOutputUnobserved(player)) return StatOutput.Publish;
        return VerifyPresentations || QuestKillCommitOutput is not null || Program.ViewOf.Value is not null
            ? StatOutput.Scoped : StatOutput.Discard;
    }

    static StatOutput BeginSkillList(Player player)
    {
        var output = StatOutputAtGate(player);
        if (output == StatOutput.Publish || player.SkillListPending) return output;
        player.PublishedSkillIds ??= player.ClientSkillIds;
        // Invalidate in place. Removing and recreating the component registers another weak holder each time.
        if (SentSkillLists.TryGetValue(player, out var sent))
            lock (sent) (sent.Bytes, sent.Skills) = (null, null);
        player.SkillListPending = true;
        return output;
    }

    // The last full skill list (0x2bc, no removals) this client was sent: the Rage, charge, aura, Fortification, Onslaught,
    // Rampage and Antiquarian refreshes resend it whole, about 32 KB, at every change of theirs, also when not one skill
    // changed. An unchanged list is left out. The full refresh (SendCharacterStats) always sends and records it.
    // Skills is what the client holds, by reference (the lists the stat graph built): the 0x1b4 gate (SkillStatDeltas)
    // compares against it. Bytes is null after a 0x1b4 update: the client then holds Skills, not the last whole list.
    sealed class SentSkillList { public byte[]? Bytes; public IReadOnlyList<GrantedSkill>? Skills; public bool Detonate; }
    static readonly Store<Player, SentSkillList> SentSkillLists = new();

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
        var output = BeginSkillList(player);
        if (output == StatOutput.Discard) return [];
        if (SkillStatDeltasAtGate(player, skills, out bool detonate) is { } deltas)
        {
            if (deltas.Length == 0 || !Program.AfterWireBatchProjection(player, () => RecordSkillDeltas(player, skills, detonate)))
                RecordSkillDeltas(player, skills, detonate);
            // Unlike SendSkills, stat-only callers have no separate cooldown send after this batch.
            foreach (var state in player.SingleUseCooldowns.Values)
                if (state.NativeRefreshDue(player.Connection.ServerFrame))
                    return DueCooldownRecord(player, player.ProjectileEpoch) is { } cooldown ? [.. deltas, cooldown] : deltas;
            return deltas;
        }
        var batches = InstanceEntities.PlayerSkillsChangeBatches(player.Id, skills, [], canDetonateMines: detonate = CanDetonateMines(player));
        byte[] flat = batches.Length == 1 ? batches[0] : [.. batches.SelectMany(p => p)];
        bool membershipChanged = !player.ClientSkillIds.SetEquals(skills.Select(s => s.Id));
        var sent = SentSkillLists.GetOrCreateValue(player);
        lock (sent)
        {
            if (sent.Bytes is { } last ? last.AsSpan().SequenceEqual(flat)
                : ReferenceEquals(sent.Skills, skills) && sent.Detonate == detonate) return [];
            if (!membershipChanged && DeferMomentumChannelSkills(player)) return [];
            if (output == StatOutput.Publish && !Program.AfterWireBatchProjection(player, Commit)) Commit();
        }
        if (!player.HasClient && output == StatOutput.Publish)
        {
            // A stat-only list adds skills but never removes an omitted ID. Only a recovery explicitly
            // removes missing IDs. Keep one-shot removals and soul changes out of the cached list.
            if (player.SkillListPending)
            {
                // Gameplay may already have applied a hidden change. A held guard
                // needs the restore when the observer's membership changes too.
                forceRestore |= !player.PublishedSkillIds!.SetEquals(skills.Select(s => s.Id));
                var removals = player.PublishedSkillIds.Except(skills.Select(s => s.Id)).Order().ToList();
                batches = PlayerSkillsBatchesWithVaalSouls(player, skills, removals);
                player.PublishedSkillIds = membershipChanged ? [.. skills.Select(s => s.Id)] : null;
                player.SkillListPending = false;
            }
            else if (membershipChanged || player.PublishedSkillIds is not null)
            {
                player.PublishedSkillIds ??= new(player.ClientSkillIds);
                player.PublishedSkillIds.UnionWith(skills.Select(s => s.Id));
            }
        }

        void Commit()
        {
            lock (sent) (sent.Bytes, sent.Skills, sent.Detonate) = (flat, skills, detonate);
        }

        wholeList = true;
        // Any 0x02bc Actor skill-list update can reset client-side skill bar bindings; schedule a coalesced 0x0053 restore.
        // A skill really joining or leaving can empty a bound slot, so that restore goes out even when the bar reads the
        // same; a list whose skills are all the ones the client holds only changed their stats (live 2026-11-26: those
        // restores replayed the guard's ring several times a second).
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
        player.PublishedSkillIds = null;
        player.SkillListPending = false;
    }

    /// <summary>A stat of the skill as the client last received it in the skill list (0 when the skill went without it),
    /// null when the skill was not sent. The client times some effects by the skill's stats it holds, not the
    /// character's current ones (Hammerfalls' waves).</summary>
    public static int? SentSkillStat(Player player, ushort skillId, uint stat) =>
        SentSkillStat(player, skillId, stat, effect: null);

    static int? SentSkillStat(Player player, ushort skillId, uint stat, int? effect)
    {
        if (!SentSkillLists.TryGetValue(player, out var sent)) return null;
        var catalog = effect.HasValue ? SkillsFor(player) : null;
        lock (sent)
        {
            if (sent.Skills is not { } skills) return null;
            for (int i = 0; i < skills.Count; i++)
            {
                var skill = skills[i];
                if (skill.Id != skillId) continue;
                if (catalog is not null && catalog.EffectsPerLevel((int)skill.EffectsPerLevelRow)?.Effect != effect) return null;
                if (skill.Stats is { } stats)
                    for (int j = 0; j < stats.Count; j++)
                        if (stats[j] is var pair && pair.Key == stat) return pair.Value;
                return 0;
            }
            return null;
        }
    }
}
