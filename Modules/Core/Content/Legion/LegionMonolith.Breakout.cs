using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Legion;

/// <summary>
/// Damage on a frozen army member and its break-out. While revealed and unbroken, a frozen member takes normal combat damage
/// (hits, crits, resistances, armour, energy shield, damage over time, minions, totems, brands, traps, mines, culling strike)
/// with a non-lethal life floor (<see cref="SpawnedMonster.OnNonLethalZero"/>): when damage would drop life to 0, life stops
/// at 1, Contagion and Bino's/Master Toxicist poison spread if active, EntranceGrace re-engages so no further hits
/// apply, and BreakOut sends state 3 (shards, breaking_free, 3 s ramp) and refills life/ES so the client hides the
/// bar. It stays where it stands, still without AI,
/// until the encounter ends (ReleaseArmy wakes it).
/// </summary>
static partial class LegionMonolith
{
    /// <summary>The chest's break-out reach, from the client's code 0x141c496f0 (R11 section 5): a square query of 45 cells scaled by
    /// map_legion_chests_break_out_range_+%, plus 5 cells. Whether the 45 is the half side is a GUESS (live check).</summary>
    const double ChestRadius = 45, ChestMargin = 5;
    /// <summary>How long a one-shot effect object stays before it is removed.</summary>
    const double FlashSeconds = 3;
    /// <summary>GUESS: the rolls an opened chest and an opened War Hoard drop.</summary>
    const int ChestRolls = 3, HoardRolls = 6;
    /// <summary>MiscAnimated 3326 LegionChestBreakoutExplode.</summary>
    const int ChestExplodeKey = 3326;
    /// <summary>Official-capture floating height for chest reward symbols: Positioned fixedHeight (25, -195.3125f = 25 * -7.8125).</summary>
    const uint ChestSymbolHeightSteps = 25;
    const float ChestSymbolHeightZ = -195.3125f;

    /// <summary>The openable chest that a broken-out war chest became (kept in the save; its id changes when it is opened). Rewards are its
    /// LegionRewardTypeVisuals rows; Faction is the LegionFactions ROW of its army (-1: unknown, an old save); SymbolIds are the floating
    /// 3D reward symbols hovering above it until opened.</summary>
    public sealed record Box(uint Id, string Type, int X, int Y, float Rotation, float? Z, string? Model, bool Hoard, bool Opened,
        int[]? Rewards = null, int Faction = -1, uint[]? SymbolIds = null);

    /// <summary>What the server keeps of one frozen member: whether it broke out (its life is the monster's own).</summary>
    sealed class Hold(Encounter e, GameArea area, InstanceState? instance, LegionStasis.Member member)
    {
        public readonly Encounter E = e;
        public readonly GameArea Area = area;
        public readonly InstanceState? Instance = instance;
        public LegionStasis.Member Member = member;
        public bool Broken;
        /// <summary>True once <see cref="MarkBrokenShell"/> has applied broken-shell stats to avoid duplicate
        /// rebuilds.</summary>
        public bool ShellMarked;
        /// <summary>True while queued for Eternal Conflict re-freeze on <see cref="Encounter.RearmQueue"/>.</summary>
        public bool RearmPending;
        /// <summary>Set when the reveal (0x2c8 state 2) was sent; until then the member takes no hits (it is hidden and has no body).</summary>
        public bool Revealed;
        /// <summary>Damaging player and hit ordering captured at the non-lethal floor for deferred breakout credit.</summary>
        public uint BreakerId;
        public uint BreakOrderKey;
        public ushort BreakCheckpoint;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, Hold> Holds = new();
    /// <summary>Client stats for a broken-out stasis shell: no life bar, no hover/name/target and no chain target
    /// selection. The model and its LegionBreakout state stay until release; a late joiner gets these through
    /// AreaStats.Join.</summary>
    static readonly (uint Key, int Value)[] BrokenShellStats =
        [(Stat.HideMiniLifeBar, 1), (Stat.VirtualIsHiddenMonster, 1), (Stat.IgnoredByEnemyTargetSelection, 1)];
    static readonly Dictionary<uint, int> BrokenShellEffects = new() { [Stat.IgnoredByEnemyTargetSelection] = 1 };
    const string BrokenShellStatsKey = "LegionStasisBroken";

    /// <summary>Marks a frozen member that has broken out as an inert shell: it stays in the area for release, but is no
    /// longer a target and shows no life bar. Returns it to the normal targetable state with <see cref="ClearBrokenShell"/>
    /// on an Eternal Conflict re-arm or a failed break-out.</summary>
    static void MarkBrokenShell(Player player, uint id, SpawnedMonster monster, Hold? hold = null)
    {
        if (hold is not null)
        {
            lock (hold)
            {
                if (hold.ShellMarked) return;
                hold.ShellMarked = true;
            }
        }
        monster.OnNonLethalZero = null;
        monster.EntranceGrace = true;
        monster.ScriptHeld = true;
        monster.Aggro = false;
        monster.NoRewards = true;
        monster.NonTargetable = true;
        monster.SetTemporaryStats(BrokenShellStatsKey, BrokenShellEffects);
        monster.RebuildStats();
        global::Game.SetStats(player, id, BrokenShellStats);
    }

    static void ClearBrokenShell(Player player, uint id, SpawnedMonster monster, Hold? hold = null) =>
        ClearBrokenShell(player.Area, id, monster, hold);

    static void ClearBrokenShell(GameArea area, uint id, SpawnedMonster monster, Hold? hold = null)
    {
        if (hold is not null) lock (hold) hold.ShellMarked = false;
        monster.NonTargetable = false;
        if (monster.RemoveTemporaryStats(BrokenShellStatsKey)) monster.RebuildStats();
        area.Stats.Set(id, Stat.HideMiniLifeBar, 0);
        area.Stats.Set(id, Stat.VirtualIsHiddenMonster, 0);
        area.Stats.Set(id, Stat.IgnoredByEnemyTargetSelection, 0);
    }

    static void RollbackBreakout(IModuleContext module, Player fallback, Hold hold, SpawnedMonster monster)
    {
        if (!module.Lifetime.IsActive || monster.Dead) return;
        var area = hold.Area;
        void Restore(GameArea world)
        {
            if (!module.Lifetime.IsActive || monster.Dead
                || !world.Monsters.TryGetValue(hold.Member.Id, out var live)
                || !ReferenceEquals(live, monster)
                || !Holds.TryGetValue(monster, out var currentHold)
                || !ReferenceEquals(currentHold, hold)) return;
            bool revealed;
            lock (hold.E)
            {
                if (hold.E.Phase != Phase.Running
                    || hold.E.Army is not { } currentArmy
                    || !hold.E.ArmyIndex.TryGetValue(hold.Member.Id, out int i)
                    || currentArmy[i].Broken) return;
                lock (hold)
                {
                    if (!hold.Broken) return;
                    hold.Broken = false;
                    hold.BreakerId = 0;
                    hold.BreakOrderKey = 0;
                    hold.BreakCheckpoint = 0;
                    revealed = hold.Revealed;
                }
            }
            ClearBrokenShell(world, hold.Member.Id, monster, hold);
            if (revealed)
                ArmFloor(module, ResolveRunner(fallback, hold.Instance, area: world) ?? fallback, hold, monster);
        }
        if (!area.Driven || area.Owned) Restore(area);
        else area.Defer(Restore);
    }

    static bool Multiple(Player player) => AreaStats(player).GetValueOrDefault(Stat.MapLegionMultipleBreakout) > 0;

    static string? ModelOf(int key) => LegionData.Current.MiscAnimatedModels.GetValueOrDefault(key);

    static Player? ResolveRunner(
        Player fallback, InstanceState? instance, Player? exclude = null, GameArea? area = null)
    {
        if (!ReferenceEquals(fallback, exclude)
            && !fallback.Closed && !fallback.LeavingArea && !fallback.Connection.WorldOutput.Closed
            && ReferenceEquals(fallback.Instance, instance)
            && (area is null || ReferenceEquals(fallback.Area, area))) return fallback;
        if (instance is null) return null;
        foreach (var p in instance.PlayersExcept(0))
            if (!ReferenceEquals(p, exclude)
                && !p.Closed && !p.LeavingArea && !p.Connection.WorldOutput.Closed
                && ReferenceEquals(p.Instance, instance)
                && (area is null || ReferenceEquals(p.Area, area))) return p;
        return null;
    }

    static Player? ResolveBreaker(uint breakerId, InstanceState? instance, GameArea area) =>
        (breakerId != 0 ? instance?.Player(breakerId) : null)
            is
            {
                Closed: false,
                LeavingArea: false,
                Connection.PlayerSent: true,
                Connection.WorldOutput.Closed: false
            } p
            && ReferenceEquals(p.Instance, instance)
            && ReferenceEquals(p.Area, area)
            ? p : null;

    static void ScheduleBreakout(IModuleContext module, Player runner, Hold hold, SpawnedMonster target)
    {
        var area = hold.Area;
        var instance = hold.Instance;
        var rules = global::Game.CombatLifetime;
        void Dispatch(GameArea world)
        {
            if (!module.Lifetime.IsActive) return;
            if (!global::Game.CurrentGameWork || !ReferenceEquals(global::Game.CombatLifetime, rules)
                || ResolveRunner(runner, instance, area: world) is not { } live)
            {
                RollbackBreakout(module, runner, hold, target);
                return;
            }
            _ = AreaFrames.Start(async () =>
            {
                try { await BreakOut(module, live, hold, target); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                { }
            });
        }
        if (area.Driven || runner.Frames.Running) global::Game.CommitAfter(area, 0, Dispatch);
        else
        {
            var stopping = rules?.Stopping ?? default;
            _ = AreaFrames.Start(async () =>
            {
                try { await global::Game.AreaDelay(runner, 0, stopping); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException
                    or InvalidOperationException or OperationCanceledException) { }
                Dispatch(area);
            });
        }
    }

    internal static Player? LiveRunner(Player fallback, InstanceState? instance) => ResolveRunner(fallback, instance);

    /// <summary>Arms the non-lethal floor and clears EntranceGrace so every combat damage path (hits, DoTs, minions, totems,
    /// traps, mines, brands, culling strike) can damage this revealed frozen member and break it out at 1 life.</summary>
    static void ArmFloor(IModuleContext module, Player player, Hold hold, SpawnedMonster monster)
    {
        var instance = hold.Instance;
        monster.OnNonLethalZero = target =>
        {
            var runner = ResolveRunner(player, instance, area: hold.Area);
            // Leave the stasis member armed at 1 life with no live runner so a later entrant can break it out.
            if (runner is null) return;
            lock (hold)
            {
                if (hold.Broken) return;
                hold.Broken = true;
            }
            target.OnNonLethalZero = null;
            target.EntranceGrace = true;
            target.ScriptHeld = true;
            MarkBrokenShell(runner, hold.Member.Id, target, hold);
            global::Game.SpreadContagionAtFloorLocked(runner, target);
            var floorCredit = global::Game.SpreadPoisonAtFloorLocked(runner, target);
            var attacker = floorCredit ?? runner;
            uint breakerId = attacker.Id;
            var hitOrder = global::Game.HitOrder(attacker, breakerId);
            lock (hold)
            {
                hold.BreakerId = breakerId;
                hold.BreakOrderKey = hitOrder.Key;
                hold.BreakCheckpoint = hitOrder.Hit;
            }
            ScheduleBreakout(module, runner, hold, target);
        };
        monster.EntranceGrace = false;
        monster.ScriptHeld = false;
    }

    /// <summary>Registers a frozen member's hold. Hidden and already-broken members stay under EntranceGrace; revealed unbroken
    /// members (e.g. restored after a module reload) get their non-lethal floor armed immediately.</summary>
    static void Arm(IModuleContext module, Player player, Encounter e, LegionStasis.Member member)
    {
        if (!player.Area.Monsters.TryGetValue(member.Id, out var monster)) return;
        // GetValue keeps an existing hold if two restores race.
        var hold = Holds.GetValue(monster, _ =>
            new Hold(e, player.Area, player.Instance, member) { Broken = member.Broken, Revealed = member.Revealed });
        LegionStasis.ScaleFrozen(player, member.Id, monster, LegionScarabs.FrozenStats(e.FrozenDamageTakenPct, member), refill: false);
        monster.NoRewards = true;
        monster.ProjectileUntargetable = !hold.Revealed;
        if (hold.Broken)
        {
            MarkBrokenShell(player, member.Id, monster, hold);
            global::Game.ClearMonsterPoisonOnBreakout(player.Area, member.Id, monster);
        }
        else if (hold.Revealed)
        {
            ClearBrokenShell(player, member.Id, monster, hold);
            ArmFloor(module, player, hold, monster);
        }
        else { monster.OnNonLethalZero = null; monster.EntranceGrace = true; monster.ScriptHeld = true; }
    }

    static async Task BreakOut(IModuleContext module, Player player, Hold hold, SpawnedMonster monster)
    {
        // The break-out is queued as a frame task; if it fails or the runner left, re-arm so a later hit/tick can break it out.
        var instance = hold.Instance;
        bool done = false;
        try
        {
            var runner = ResolveRunner(player, instance, area: hold.Area);
            if (!module.Lifetime.IsActive || runner is null || monster.Dead
                || !hold.Area.Monsters.TryGetValue(hold.Member.Id, out var liveMonster)
                || !ReferenceEquals(liveMonster, monster)) return;
            var (x, y) = monster.Walk.Position(global::Game.AreaTime(runner));
            uint capturedBreaker, capturedOrderKey;
            ushort capturedCheckpoint;
            lock (hold)
                (capturedBreaker, capturedOrderKey, capturedCheckpoint) =
                    (hold.BreakerId, hold.BreakOrderKey, hold.BreakCheckpoint);
            var resolvedBreaker = ResolveBreaker(capturedBreaker, instance, hold.Area);
            var credit = resolvedBreaker ?? runner;
            uint sourceId = credit.Id;
            WorldOrder order;
            if (resolvedBreaker is not null && capturedOrderKey != 0 && capturedCheckpoint != 0)
                order = new(capturedOrderKey, capturedCheckpoint);
            else
            {
                var liveOrder = global::Game.HitOrder(credit, sourceId);
                order = new(liveOrder.Key, liveOrder.Hit);
            }
            var presenter = ReferenceEquals(credit, runner) || credit.Connection.WorldOutput.Started
                ? credit : runner;
            if (ReferenceEquals(presenter, runner))
                await global::Game.PresentBreakout(runner, hold.Member.Id, monster, sourceId, order);
            else
            {
                try { await global::Game.PresentBreakout(presenter, hold.Member.Id, monster, sourceId, order); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                { }
            }
            if (!module.Lifetime.IsActive || monster.Dead
                || !hold.Area.Monsters.TryGetValue(hold.Member.Id, out var postPresent)
                || !ReferenceEquals(postPresent, monster)
                || ResolveRunner(runner, instance, area: hold.Area) is not { } afterPresent) return;
            runner = afterPresent;
            if (hold.Member.Chest) await BreakChest(module, runner, hold, monster, x, y);
            else await Free(module, runner, hold.E, [(hold, monster)]);
            done = true;
            if (module.Lifetime.IsActive
                && ResolveRunner(runner, instance, area: hold.Area) is { } endRunner)
                await EarlyEnd(module, endRunner, hold.E);   // once per break-out, not per hit
        }
        finally
        {
            if (!done) RollbackBreakout(module, player, hold, monster);
        }
    }

    /// <summary>The saved members are marked broken in O(1) via ArmyIndex (incrementing Breakouts for Eternal Conflict
    /// and advancing the Timeless Conflict Alert gauge when active); tracks dual Generals (Face Off) and returns whether Schism triggered.</summary>
    static (bool GeneralBroken, uint NextGeneralId, bool AlertChanged, bool TriggerSchism, uint SchismPulse) MarkBroken(Player player, Encounter e, HashSet<uint> ids)
    {
        lock (e)
        {
            if (e.Army is not { } army) return (false, 0, false, false, 0);
            bool general = false;
            bool multiple = e.MultipleBreakout || Multiple(player);
            int alertAdded = 0;
            foreach (uint id in ids)
            {
                if (!e.ArmyIndex.TryGetValue(id, out int idx)) continue;
                var m = army[idx];
                if (m.Tier == 3 && !m.Chest && !m.Broken) general = true;
                if (e.AlertMode) alertAdded += LegionArmy.RankAlertValue(LegionData.Current, e.Level, m.Tier, m.Chest, m.WarHoard);
                army[idx] = m with { Broken = true, Breakouts = m.Breakouts + (multiple && !m.Chest ? 1 : 0) };
            }
            uint nextGen = 0;
            if (general)
            {
                foreach (var m in army)
                    if (m.Tier == 3 && !m.Chest && !m.Broken) { nextGen = m.Id; break; }
                e.GeneralId = nextGen;
            }
            bool alertChanged = false;
            bool triggerSchism = false;
            uint schismPulse = 0;
            if (e.AlertMode && alertAdded > 0)
            {
                int prevGauge = e.AlertGauge;
                e.AlertGauge = Math.Min(e.AlertMax, e.AlertGauge + alertAdded);
                alertChanged = e.AlertGauge != prevGauge;
                if (e.Phase == Phase.Running && e.AlertGauge >= e.AlertMax)
                {
                    e.Phase = Phase.Frozen;
                    e.Releasing = true;
                    ClearRearmQueueLocked(e);
                    e.StageAt = global::Game.AreaTime(player);
                    e.RuleStage = 1;
                    e.RuleStep = 3;
                    schismPulse = e.Pulse;
                    triggerSchism = true;
                }
            }
            // Flush immediately on Schism phase change; coalesce per-monster breakouts in Tick to avoid AoE frame stalls.
            Keep(player, e, flush: triggerSchism);
            return (general, nextGen, alertChanged, triggerSchism, schismPulse);
        }
    }

    /// <summary>Breaks the monsters out: a 0x2c8 state 3 (the client plays the threshold shards, breaking_free, a general's shell break and the 3 s
    /// ramp itself, R10), crystal off (present=1, breakout=1) for everyone now and for players who enter later.
    /// Under Eternal Conflict, non-chest monsters receive buff 2459 and enqueue into the coalesced re-freeze queue.
    /// </summary>
    static async Task Free(IModuleContext module, Player player, Encounter e, List<(Hold Hold, SpawnedMonster Monster)> items,
        Func<Hold, uint>? source = null, bool clearPoisons = true)
    {
        if (items.Count == 0) return;
        var area = items[0].Hold.Area;
        var instance = items[0].Hold.Instance;
        if (!module.Lifetime.IsActive
            || ResolveRunner(player, instance, area: area) is not { } activeRunner) return;
        player = activeRunner;
        List<(Hold Hold, SpawnedMonster Monster)> live = new(items.Count);
        foreach (var item in items)
            if (!item.Monster.Dead
                && area.Monsters.TryGetValue(item.Hold.Member.Id, out var current)
                && ReferenceEquals(current, item.Monster))
                live.Add(item);   // none that ReleaseArmy removed
        if (live.Count == 0) return;
        items = live;
        var brokenIds = new HashSet<uint>(items.Count);
        foreach (var item in items) brokenIds.Add(item.Hold.Member.Id);
        var (general, nextGeneralId, alertChanged, triggerSchism, schismPulse) = MarkBroken(player, e, brokenIds);
        // A member the reveal has not reached yet (a chest broke within the reveal's 0.8 s) is shown first: state 3 follows 2.
        List<LegionStasis.Member>? unrevealed = null;
        foreach (var item in items)
            if (!item.Hold.Revealed) (unrevealed ??= []).Add(item.Hold.Member);
        if (unrevealed is not null)
        {
            await RevealMembers(module, player, e, unrevealed);
            if (!module.Lifetime.IsActive
                || ResolveRunner(player, instance, area: area) is not { } liveRunner) return;
            player = liveRunner;
            live = new(items.Count);
            foreach (var item in items)
                if (!item.Monster.Dead
                    && area.Monsters.TryGetValue(item.Hold.Member.Id, out var current)
                    && ReferenceEquals(current, item.Monster))
                    live.Add(item);
            if (live.Count == 0) return;
            items = live;
        }
        bool multipleBreakout;
        lock (e) multipleBreakout = e.MultipleBreakout || Multiple(player);
        if (clearPoisons)
        {
            if (items.Count == 1)
                global::Game.ClearMonsterPoisonOnBreakout(area, items[0].Hold.Member.Id, items[0].Monster);
            else
            {
                var toClearPoison = new (uint Id, SpawnedMonster Monster)[items.Count];
                for (int i = 0; i < items.Count; i++) toClearPoison[i] = (items[i].Hold.Member.Id, items[i].Monster);
                global::Game.ClearMonstersPoisonOnBreakout(area, toClearPoison);
            }
        }
        double rearmAt = global::Game.AreaTime(player) + 3.0;
        var batch = new List<(uint EntityId, byte[] Bytes)>(items.Count * (LegionStasis.SendFreezeBuff ? 5 : 4));
        var pendingRearms = multipleBreakout && !triggerSchism
            ? new List<(uint Id, double RearmAt, Hold Hold, SpawnedMonster Monster, int Component)>(items.Count)
            : null;
        foreach (var (hold, monster) in items)
        {
            uint id = hold.Member.Id;
            uint capturedBreaker, capturedOrderKey;
            ushort capturedCheckpoint;
            lock (hold)
                (capturedBreaker, capturedOrderKey, capturedCheckpoint) =
                    (hold.BreakerId, hold.BreakOrderKey, hold.BreakCheckpoint);
            var liveBreaker = ResolveBreaker(capturedBreaker, instance, hold.Area);
            uint defaultSource = liveBreaker?.Id ?? player.Id;
            uint sourceId = source?.Invoke(hold) ?? defaultSource;
            if (sourceId == 0) sourceId = defaultSource;
            bool hasCapturedOrder = liveBreaker is not null && capturedOrderKey != 0 && capturedCheckpoint != 0;
            var liveOrder = hasCapturedOrder ? default : global::Game.HitOrder(liveBreaker ?? player, defaultSource);
            uint orderKey = hasCapturedOrder ? capturedOrderKey : liveOrder.Key;
            ushort checkpoint = hasCapturedOrder ? capturedCheckpoint : liveOrder.Hit;
            lock (e)
                if (e.Army is { } current && e.ArmyIndex.TryGetValue(id, out int idx)) hold.Member = current[idx];
            MarkBrokenShell(player, id, monster, hold);
            // The break-out carries the life percent the client reads its threshold shards from; 1 at least, as the last hit left 1 life.
            uint percent = (uint)Math.Max(1, (long)monster.Life * 100 / Math.Max(1, monster.MaxLife));
            LegionStasis.SetOriginState(player, id, LegionStasis.BreakingOut);
            if (multipleBreakout && !hold.Member.Chest)
                area.Buffs.Set(id, new Buff(LegionStasis.EnhancedBuff, Tag: 1));
            // Keep the shell at full life/ES for the client's LegionBreakout shard thresholds; MarkBrokenShell hides its
            // life bar and takes it out of target selection until release or the Eternal Conflict re-arm.
            monster.Life = monster.MaxLife;
            global::Game.RefillMonsterEnergyShieldLocked(area, id, monster);
            var states = (monster.States ?? monster.Variety?.StateMachine)?.Set("present", 1).Set("breakout", 1);
            if (states is not null)
            {
                monster.States = states;
                if (instance?.World.MonsterOrigins.TryGetValue(id, out var origin) == true)
                    instance.World.MonsterOrigins[id] = origin with
                    {
                        Object = origin.Object with { StateMachine = states }
                    };
            }
            int component = StateMachineComponentIndex(monster);
            // breakout=1 stays: the client draws the crystal from the StateMachine (R10 says the action handles it;
            // LIVE CHECK whether it is needed).
            if (states is not null && component >= 0)
                batch.Add((id, InstanceEntities.StateMachineUpdate(id, (byte)component, states)));
            batch.Add((id, LegionStasis.StatePacket(id, hold.Member.Sequence, LegionStasis.BreakingOut, percent)));
            if (LegionStasis.SendFreezeBuff)
                batch.Add((id, InstanceEntities.RemoveBuff(id, hold.Member.Buff)));
            // Flag-1 breakout credit and its paired 0x0262 source event are presentation only:
            // never touch the real-death ActorOnKillSent guard or the kill/loot/XP pipeline.
            batch.Add((sourceId, InstanceProtocol.ActorOnKill(sourceId, id, sourceId,
                flag: true, orderKey: orderKey, checkpoint: checkpoint)));
            batch.Add((id, InstanceLegion.BreakoutPropagation(id, sourceId, orderKey, checkpoint)));
            if (pendingRearms is not null && !hold.Member.Chest)
                pendingRearms.Add((id, rearmAt, hold, monster, component));
        }
        var members = LegionOutput.Members(player).ToList();
        if (batch.Count > 0 && members.Count > 0)
            await LegionOutput.ToArea(members, async p =>
            {
                var viewer = PlayerOf(p);
                foreach (var (entityId, bytes) in batch)
                    await global::Game.SendWorldRecord(viewer, entityId, bytes, null);
            });
        if (pendingRearms is { Count: > 0 })
            lock (e)
                if (e.Phase == Phase.Running && !e.Releasing)
                    foreach (var item in pendingRearms)
                        lock (item.Hold)
                            if (!item.Hold.RearmPending)
                            {
                                item.Hold.RearmPending = true;
                                e.RearmQueue.Add(item);
                            }
        if (alertChanged) lock (e) e.AlertGaugeDirty = true;
        if (general)
        {
            if (!module.Lifetime.IsActive
                || ResolveRunner(player, instance, area: area) is not { } postSend) return;
            player = postSend;
            if (nextGeneralId != 0 && InArea(player, e.Id))
            {
                // Face Off: another General still stands frozen — retarget monolith lightning onto it.
                await LegionOutput.ToArea(player, p => global::Game.SendWorldRecord(PlayerOf(p), e.Id,
                    InstanceEntities.BaseDataUpdate(e.Id, [EntityVariable.Entity(GeneralPropertyKey, nextGeneralId)]),
                    $"0x02c1 Legion monolith 0x{e.Id:x} general=0x{nextGeneralId:x} (retarget)"));
            }
            else
            {
                Phase phase;
                lock (e) phase = e.Phase;
                await ToAll(player, e, StatesOf(phase, e), "spawn_lightning=0");
            }
        }
        if (triggerSchism)
        {
            if (!module.Lifetime.IsActive
                || ResolveRunner(player, instance, area: area) is not { } schismRunner) return;
            await SendAlertGauge(schismRunner, e);
            await Finish(module, schismRunner, e, schismPulse, "schism");
        }
    }

    static int StateMachineComponentIndex(SpawnedMonster monster)
    {
        if (monster.Variety?.ComponentsOrBase is not { } comps) return -1;
        for (int i = 0; i < comps.Count; i++)
            if (comps[i] == "StateMachine") return i;
        return -1;
    }

    /// <summary>Empties the Eternal Conflict re-freeze queue under <c>lock (e)</c> and clears pending flags.</summary>
    static void ClearRearmQueueLocked(Encounter e)
    {
        if (e.RearmQueue.Count == 0) return;
        foreach (var item in e.RearmQueue)
            lock (item.Hold) item.Hold.RearmPending = false;
        e.RearmQueue.Clear();
    }

    /// <summary>Processes due Eternal Conflict re-freezes in one coalesced batch per Tick instead of per-monster
    /// timers.</summary>
    static async Task DrainRearmQueue(IModuleContext module, Player player, Encounter e, double now)
    {
        List<(uint Id, Hold Hold, SpawnedMonster Monster, int Component)>? due = null;
        lock (e)
        {
            if (e.Phase != Phase.Running || e.Releasing)
            {
                ClearRearmQueueLocked(e);
                return;
            }
            if (e.RearmQueue.Count == 0 || e.Army is null) return;
            for (int i = e.RearmQueue.Count - 1; i >= 0; i--)
            {
                var item = e.RearmQueue[i];
                if (item.RearmAt > now) continue;
                int last = e.RearmQueue.Count - 1;
                e.RearmQueue[i] = e.RearmQueue[last];
                e.RearmQueue.RemoveAt(last);
                if (item.Monster.Dead || !player.Area.Monsters.ContainsKey(item.Id)
                    || !e.ArmyIndex.ContainsKey(item.Id))
                {
                    lock (item.Hold) item.Hold.RearmPending = false;
                    continue;
                }
                (due ??= []).Add((item.Id, item.Hold, item.Monster, item.Component));
            }
        }
        if (due is not { Count: > 0 }) return;
        var batch = new List<(uint EntityId, byte[] Bytes)>(due.Count * 2);
        foreach (var (id, rearmHold, rearmMonster, component) in due)
        {
            bool active;
            lock (e)
            {
                active = e.Phase == Phase.Running && !e.Releasing
                    && !rearmMonster.Dead && player.Area.Monsters.ContainsKey(id);
                if (active && e.Army is { } currentArmy && e.ArmyIndex.TryGetValue(id, out int idx))
                {
                    currentArmy[idx] = currentArmy[idx] with { Broken = false };
                    rearmHold.Member = currentArmy[idx];
                    Keep(player, e, flush: false);
                }
                else
                {
                    active = false;
                }
            }
            if (!active)
            {
                lock (rearmHold) rearmHold.RearmPending = false;
                continue;
            }
            lock (rearmHold)
            {
                rearmHold.RearmPending = false;
                rearmHold.Broken = false;
                rearmHold.BreakerId = 0;
                rearmHold.BreakOrderKey = 0;
                rearmHold.BreakCheckpoint = 0;
            }
            ClearBrokenShell(player, id, rearmMonster, rearmHold);
            var reset = (rearmMonster.States ?? rearmMonster.Variety?.StateMachine)?.Set("breakout", 0);
            if (reset is not null)
            {
                rearmMonster.States = reset;
                if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    player.Instance.World.MonsterOrigins[id] = origin with
                    {
                        Object = origin.Object with { StateMachine = reset },
                    };
                if (component >= 0) batch.Add((id, InstanceEntities.StateMachineUpdate(id, (byte)component, reset)));
            }
            LegionStasis.SetOriginState(player, id, LegionStasis.Revealed);
            batch.Add((id, LegionStasis.StatePacket(id, rearmHold.Member.Sequence, LegionStasis.Revealed, 100)));
            LegionStasis.ScaleFrozen(
                player, id, rearmMonster, LegionScarabs.FrozenStats(e.FrozenDamageTakenPct, rearmHold.Member));
            ArmFloor(module, player, rearmHold, rearmMonster);
        }
        bool canSend;
        lock (e) canSend = e.Phase == Phase.Running && !e.Releasing;
        if (!canSend || batch.Count == 0) return;
        var members = LegionOutput.Members(player).ToList();
        if (members.Count > 0)
            await LegionOutput.ToArea(members, async p =>
            {
                var viewer = PlayerOf(p);
                foreach (var (entityId, bytes) in batch)
                    await global::Game.SendWorldRecord(viewer, entityId, bytes, null);
            });
    }

    /// <summary>A one-shot effect object at a cell, removed after <see cref="FlashSeconds"/>.</summary>
    static async Task Flash(Player player, string? model, int x, int y)
    {
        if (model is null) return;
        uint id = player.TakeObjectId();
        var instance = player.Instance;
        bool created = false;
        await LegionOutput.ToArea(player, async p =>
        {
            if (!await global::Game.SendWorldCreate(PlayerOf(p), id, InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(x, y, model).Blob()), null)) return;
            created = true;
            await global::Game.SendWorldRecord(PlayerOf(p), id, InstanceProtocol.EnterWakeZone(id));
        });
        // One area timer resolving a live runner from the instance so portal-out by the activator cannot target a stale area.
        if (created)
            global::Game.SendAfter(player, FlashSeconds, () =>
                ResolveRunner(player, instance) is { } runner ? LegionOutput.Remove(runner, id) : Task.CompletedTask);
    }

    static Dictionary<(int CellX, int CellY), List<int>> EnsureArmyGridLocked(Encounter e, Player player, double now)
    {
        var army = e.Army!;
        if (e.ArmyGrid is { } grid && e.ArmyGridCount == army.Count) return grid;
        grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < army.Count; i++)
        {
            var m = army[i];
            if (m.Chest || m.Tier > 2) continue;
            if (!player.Area.Monsters.TryGetValue(m.Id, out var monster)) continue;
            var (mx, my) = monster.Walk.Position(now);
            var cell = (
                (int)Math.Floor((double)mx / Encounter.ArmyGridCell),
                (int)Math.Floor((double)my / Encounter.ArmyGridCell));
            if (!grid.TryGetValue(cell, out var bucket)) grid[cell] = bucket = [];
            bucket.Add(i);
        }
        e.ArmyGrid = grid;
        e.ArmyGridCount = army.Count;
        return grid;
    }

    static int[] MergeDistinctRewards(int[]? existing, int[] added)
    {
        if (existing is null || existing.Length == 0) return added;
        bool missing = false;
        for (int i = 0; i < added.Length; i++)
        {
            if (Array.IndexOf(existing, added[i]) < 0) { missing = true; break; }
        }
        if (!missing) return existing;
        var merged = new List<int>(existing.Length + added.Length);
        for (int i = 0; i < existing.Length; i++)
            if (!merged.Contains(existing[i])) merged.Add(existing[i]);
        for (int i = 0; i < added.Length; i++)
            if (!merged.Contains(added[i])) merged.Add(added[i]);
        return [.. merged];
    }

    static async Task BreakChest(IModuleContext module, Player player, Hold hold, SpawnedMonster chestMonster, int x, int y)
    {
        var e = hold.E;
        double radius = ChestRadius * Math.Max(0, 100 + AreaStats(player).GetValueOrDefault(Stat.MapLegionChestsBreakOutRangePlusPct)) / 100.0 + ChestMargin;
        double now = global::Game.AreaTime(player);
        uint chestBreakerId, chestOrderKey;
        ushort chestCheckpoint;
        lock (hold) (chestBreakerId, chestOrderKey, chestCheckpoint) = (hold.BreakerId, hold.BreakOrderKey, hold.BreakCheckpoint);
        var liveChestBreaker = ResolveBreaker(chestBreakerId, hold.Instance, hold.Area);
        if (liveChestBreaker is null)
        {
            chestBreakerId = player.Id;
            chestOrderKey = 0;
            chestCheckpoint = 0;
        }
        if (chestOrderKey == 0 || chestCheckpoint == 0)
        {
            var liveOrder = global::Game.HitOrder(liveChestBreaker ?? player, chestBreakerId);
            chestOrderKey = liveOrder.Key;
            chestCheckpoint = liveOrder.Hit;
        }
        var near = new List<(Hold Hold, SpawnedMonster Monster)> { (hold, chestMonster) };
        int spreadChance;
        int minCx = (int)Math.Floor((x - radius) / Encounter.ArmyGridCell);
        int maxCx = (int)Math.Floor((x + radius) / Encounter.ArmyGridCell);
        int minCy = (int)Math.Floor((y - radius) / Encounter.ArmyGridCell);
        int maxCy = (int)Math.Floor((y + radius) / Encounter.ArmyGridCell);
        List<(Hold Hold, SpawnedMonster Monster)>? candidates = null;
        lock (e)
        {
            spreadChance = e.ChestSpreadChancePct;
            if (e.Army is { Count: > 0 } army)
            {
                var grid = EnsureArmyGridLocked(e, player, now);
                for (int cx = minCx; cx <= maxCx; cx++)
                    for (int cy = minCy; cy <= maxCy; cy++)
                    {
                        if (!grid.TryGetValue((cx, cy), out var bucket)) continue;
                        for (int b = 0; b < bucket.Count; b++)
                        {
                            var m = army[bucket[b]];
                            if (m.Chest || m.Tier > 2 || m.Broken) continue;
                            if (!player.Area.Monsters.TryGetValue(m.Id, out var monster) || monster.Dead
                                || !Holds.TryGetValue(monster, out var h)) continue;
                            var (mx, my) = monster.Walk.Position(now);
                            // Square query (0x141c496f0).
                            if (Math.Abs(mx - x) > radius || Math.Abs(my - y) > radius) continue;
                            (candidates ??= []).Add((h, monster));
                        }
                    }
            }
        }
        if (candidates is not null)
        {
            foreach (var (h, monster) in candidates)
            {
                lock (h)
                {
                    if (h.Broken) continue;
                    h.Broken = true;
                    h.BreakerId = chestBreakerId;
                    h.BreakOrderKey = chestOrderKey;
                    h.BreakCheckpoint = chestCheckpoint;
                }
                MarkBrokenShell(player, h.Member.Id, monster, h);
                near.Add((h, monster));
            }
        }
        if (near.Count > 1)
        {
            var toClear = new (uint Id, SpawnedMonster Monster)[near.Count - 1];
            for (int i = 1; i < near.Count; i++) toClear[i - 1] = (near[i].Hold.Member.Id, near[i].Monster);
            global::Game.ClearMonstersPoisonOnBreakout(player.Area, toClear);
        }
        // Legion Scarab of Treasures (map_legion_%_chance_chests_break_out_spread_rewards):
        // makes one roll per chest, then shares the rewards with the monsters that the chest frees.
        int spreadCount = 0;
        if (near.Count > 1 && hold.Member.Rewards is { Length: > 0 } chestRewards
            && RandomRolls.Chance(spreadChance, 100, global::Game.AreaRng(player)))
        {
            var spreadTargets = new List<(Hold Hold, SpawnedMonster Monster)>(near.Count - 1);
            for (int i = 1; i < near.Count; i++)
            {
                var (h, monster) = near[i];
                int[] merged = MergeDistinctRewards(h.Member.Rewards, chestRewards);
                if (ReferenceEquals(merged, h.Member.Rewards) && h.Member.Spread) continue;
                h.Member = h.Member with { Rewards = merged, Spread = true };
                spreadTargets.Add((h, monster));
                spreadCount++;
            }
            if (spreadTargets.Count > 0)
            {
                lock (e)
                {
                    if (e.Army is { } current)
                    {
                        foreach (var (h, _) in spreadTargets)
                            if (e.ArmyIndex.TryGetValue(h.Member.Id, out int idx))
                                current[idx] = current[idx] with { Rewards = h.Member.Rewards, Spread = true };
                        Keep(player, e, flush: false);
                    }
                }
                foreach (var (h, target) in spreadTargets)
                {
                    LegionStasis.ScaleFrozen(player, h.Member.Id, target, LegionScarabs.FrozenStats(e.FrozenDamageTakenPct, h.Member));
                    LegionStasis.ShowRewards(player, h.Member.Id, h.Member.Rewards, true);
                }
            }
        }
        // During the timer a broken-out War Chest explodes, frees nearby normal/elite soldiers and stays as a broken-out
        // silhouette (state 3, breakout=1, overhead reward symbols intact); it becomes clickable only at release (ReleaseArmy).
        await Flash(player, ModelOf(ChestExplodeKey), x, y);
        await Free(module, player, e, near,
            h => ReferenceEquals(h, hold) ? 0u : chestMonster.ObjectId, clearPoisons: false);
        module.Log($"chest broke out at ({x}, {y}), freed {near.Count - 1}" + (spreadCount > 0 ? $" (spread rewards to {spreadCount})" : ""));
    }

    /// <summary>The early end: every member still frozen breaks out as a hit would break it (the 0x2c8 state 3, the crystal off), so ReleaseArmy then wakes it.
    /// The rule only ends the encounter when every chest, sergeant and general is out already, so what is left is plain and elite soldiers.</summary>
    static async Task BreakRemaining(IModuleContext module, Player player, Encounter e)
    {
        LegionStasis.Member[] army;
        lock (e) army = e.Army is { Count: > 0 } a ? [.. a] : [];
        var left = new List<(Hold Hold, SpawnedMonster Monster)>();
        List<(uint Id, SpawnedMonster Monster)>? toClear = null;
        var inFlight = new HashSet<uint>();
        foreach (var m in army)
        {
            if (m.Broken || m.Chest || !player.Area.Monsters.TryGetValue(m.Id, out var monster) || monster.Dead || !Holds.TryGetValue(monster, out var hold)) continue;
            bool queued;
            lock (hold) { queued = hold.Broken; hold.Broken = true; }
            MarkBrokenShell(player, m.Id, monster, hold);
            (toClear ??= []).Add((m.Id, monster));
            // A hit already broke it and queued its BreakOut, which has not marked the saved member yet: mark it here, or the release would take it for
            // unbroken and remove it. The queued BreakOut then finds the member gone or sends its state 3 itself, so it is not freed twice.
            if (queued) inFlight.Add(m.Id); else left.Add((hold, monster));
        }
        if (toClear is not null) global::Game.ClearMonstersPoisonOnBreakout(player.Area, toClear);
        if (inFlight.Count > 0) MarkBroken(player, e, inFlight);
        await Free(module, player, e, left, clearPoisons: false);
    }

    // ---- the openable chest ----

    /// <summary>Resolves a Legion chest's QuestObjectTypes.Info via its own type or its Chests.InheritsFrom base
    /// (<c>Metadata/Chests/LegionChests/LegionChestBase</c>), allowing its empty StateMachine component.</summary>
    internal static QuestObjectTypes.Info? ResolveChestInfo(string type)
    {
        var info = QuestObjectTypes.Find(type);
        if (info is null && LegionData.Current.ChestInherits.TryGetValue(type, out var parent) && parent is not null)
            info = QuestObjectTypes.Find(parent);
        info ??= ChestBaseInfo;
        return info is not null && QuestObject.CanSerialize(info.Components, ChestBaseStates is not null) ? info : null;
    }

    /// <summary>Builds the QuestObject for a Legion chest (with empty StateMachine when inherited from LegionChestBase,
    /// minimap icon stat and primary floating reward symbol reference 0xf3a80181 while closed).</summary>
    internal static QuestObject BuildChestObject(Box box, QuestObjectTypes.Info info) =>
        new(box.X, box.Y, info.Components, box.Rotation, box.Z, box.Model,
            TransitionState: (byte)(box.Opened ? info.States : 1), Opened: box.Opened)
        {
            StateMachine = info.Components.Contains("StateMachine") ? ChestBaseStates : null,
            Stats = !box.Opened && LegionStasis.RewardIcon(box.Rewards) is int icon ? [(Stat.MonsterMinimapIcon, icon)] : [],
            EntityVariables = !box.Opened && box.SymbolIds is { Length: > 0 }
                ? new Dictionary<uint, uint> { [ChestSymbolPropertyKey] = box.SymbolIds[0] }
                : new Dictionary<uint, uint>(),
        };

    /// <summary>The floating 3D symbol art (.ao path and scale) for each of a chest's reward rows.</summary>
    static List<(string Ao, double Scale)> ChestSymbolsFor(int[]? rewards)
    {
        var list = new List<(string, double)>();
        if (rewards is not { Length: > 0 }) return list;
        var byRow = LegionData.Current.RewardTypesByRow;
        foreach (int row in rewards)
        {
            if (byRow.TryGetValue(row, out var rt) && ModelOf(rt.MiscAnimatedKey) is { Length: > 0 } ao)
                list.Add((ao, rt.Scale));
        }
        return list;
    }

    /// <summary>Creates the floating 3D reward symbol EffectObject(s) hovering above a closed Legion chest, matching official
    /// capture height (25, -195.3125f) and scale; War Hoards with 2-3 rewards fan them slightly apart laterally.</summary>
    static async Task ShowChestSymbols(Player player, Box box)
    {
        if (box.Opened || box.SymbolIds is not { Length: > 0 } ids) return;
        var visuals = ChestSymbolsFor(box.Rewards);
        int count = Math.Min(ids.Length, visuals.Count);
        for (int i = 0; i < count; i++)
        {
            uint symId = ids[i];
            if (symId == 0 || InArea(player, symId)) continue;
            int sx = count == 1 ? box.X : box.X + (int)Math.Round((i - (count - 1) / 2.0) * 5);
            var (ao, scale) = visuals[i];
            var effect = new EffectObject(sx, box.Y, ao)
            {
                Awake = true,
                Flags0 = 0x04,
                Scale = (float)scale,
                AnimationWord = ChestSymbolHeightSteps,
                AnimationValue = ChestSymbolHeightZ,
            };
            var create = InstanceEntities.CreateObject(symId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            await LegionOutput.ToArea(player, p => global::Game.SendWorldCreate(PlayerOf(p), symId, create,
                $"0x02bb Legion chest symbol 0x{symId:x} at ({sx}, {box.Y})"));
        }
    }

    /// <summary>The chest the war chest becomes at release (the plan's Chests row, or HardmodeChest in Ruthless; the War Hoard's for a hoard), standing where it was.</summary>
    static async Task SpawnBox(IModuleContext module, Player player, Encounter e, LegionStasis.Member member, int x, int y)
    {
        var planned = e.Plan is { } plan && member.Faction < plan.Factions.Length
            ? plan.Factions[member.Faction].Chests.FirstOrDefault(c => c.WarHoard == member.WarHoard) : null;
        bool ruthless = Program.LeagueFor(player).HardMode;
        int row = planned is null ? -1 : ruthless && planned.HardmodeChest >= 0 ? planned.HardmodeChest : planned.Chest;
        static (string Type, QuestObjectTypes.Info Info)? ResolveChest(int chestRow) =>
            LegionData.Current.ChestsByRow.TryGetValue(chestRow, out var entry) && ResolveChestInfo(entry.Id) is { } info
                ? (entry.Id, info) : null;
        var resolved = ResolveChest(row) ?? (planned is not null && row != planned.Chest ? ResolveChest(planned.Chest) : null);
        if (resolved is not var (type, info))
        {
            module.Log($"chest row {row} cannot be shown: no chest at ({x}, {y})");
            return;
        }
        var visuals = ChestSymbolsFor(member.Rewards);
        uint[]? symbolIds = visuals.Count > 0 ? [.. Enumerable.Range(0, visuals.Count).Select(_ => player.TakeObjectId())] : null;
        // Official captures send Animated = 0 (null model override) for Legion chests: the client resolves AOFiles[0] from Chests.dat.
        var box = new Box(player.TakeObjectId(), type, x, y, 0, null, null, member.WarHoard, false, member.Rewards,
            e.Plan is { } fp && member.Faction < fp.Factions.Length ? fp.Factions[member.Faction].Faction : -1, symbolIds);
        lock (e) { e.Boxes = [.. e.Boxes ?? [], box]; Keep(player, e); }
        // Create the floating symbol(s) first so the chest's 0xf3a80181 reference resolves on the client immediately.
        await ShowChestSymbols(player, box);
        if (await ShowBox(player, box, info))
            foreach (var p in Members(player)) BlockBox(p, box, info);
    }

    /// <summary>The chest for the area, created once; true when the area has it.</summary>
    static async Task<bool> ShowBox(Player player, Box box, QuestObjectTypes.Info info)
    {
        if (InArea(player, box.Id)) return true;
        var create = InstanceEntities.CreateObject(box.Id, InstanceEntities.ObjectTypeHash(box.Type), BuildChestObject(box, info).Blob());
        bool created = false;
        await LegionOutput.ToArea(player, async p =>
        {
            if (!await global::Game.SendWorldCreate(PlayerOf(p), box.Id, create, $"0x02bb Legion chest 0x{box.Id:x} at ({box.X}, {box.Y}), opened={box.Opened}")) return;
            created = true;
            await global::Game.SendWorldRecord(PlayerOf(p), box.Id, InstanceProtocol.EnterWakeZone(box.Id));
        });
        return created;
    }

    /// <summary>The chest blocks the player's own walk.</summary>
    static void BlockBox(Player player, Box box, QuestObjectTypes.Info info)
    {
        if (info.Blocking) player.SetObjectBlocker(box.Id, box.X, box.Y, Math.Max(1, info.Size), info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: true);
    }

    /// <summary>A player who enters later: the area gives its client the chests and floating symbols as they are; the player's walk is blocked by them.</summary>
    static async Task ShowBoxes(Player player, Encounter e)
    {
        Box[] boxes;
        lock (e) boxes = e.Boxes ?? [];
        foreach (var box in boxes)
        {
            await ShowChestSymbols(player, box);
            if (ResolveChestInfo(box.Type) is { } info && await ShowBox(player, box, info)) BlockBox(player, box, info);
        }
    }

    /// <summary>A click on one of the chests: walk up, open it once (it is created again opened under a new id, as a Chest
    /// has no update reader), remove its floating reward symbols and drop its items.</summary>
    static async Task<bool> OpenBox(IModuleContext module, Player player, Encounter e, uint targetId, double requestedAt)
    {
        Box? box;
        lock (e) box = e.Boxes?.FirstOrDefault(b => b.Id == targetId);
        if (box is null) return false;
        if (box.Opened || player.Closed || player.LeavingArea || player.PlayerLife == 0 || ResolveChestInfo(box.Type) is not { } info) return true;
        if (!await WorldOf(player).WalkUpTo(box.X, box.Y, Math.Max(1, info.Size), requestedAt)) return true;
        Box opened;
        uint[]? oldSymbols;
        lock (e)
        {
            int i = Array.FindIndex(e.Boxes ?? [], b => b.Id == targetId);
            if (i < 0 || e.Boxes![i].Opened) return true;
            oldSymbols = e.Boxes[i].SymbolIds;
            opened = e.Boxes[i] with { Opened = true, SymbolIds = null };
            e.Boxes = [.. e.Boxes.Select((b, n) => n == i ? opened : b)];
            Keep(player, e);
        }
        if (oldSymbols is { Length: > 0 })
            foreach (uint symId in oldSymbols)
                if (symId != 0 && InArea(player, symId)) await LegionOutput.Remove(player, symId);
        await LegionOutput.ToArea(player, member => ChestAnimations.Open(member, targetId, openerId: player.Id));
        var placed = PlaceBox(player, e, opened, info.Size);
        if (placed.Count > 0)
            await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds, async viewer =>
            {
                foreach (var (id, ground, log) in placed)
                    await global::Game.SendGroundItem(viewer, id, ground, log, justDropped: true);
            });
        return true;
    }

    /// <summary>Commits the chest's items onto the ground in a ring around it: by its reward types and its faction's
    /// splinters (LegionRewards.Chest); an old save without rewards keeps the server's container roll at the area level
    /// (GUESS for the number of rolls; no per-chest drop table is known).</summary>
    static List<(uint Id, WorldItemObject Ground, string Log)> PlaceBox(Player player, Encounter e, Box box, int size)
    {
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return [];
        var rng = global::Game.AreaRng(player);
        int level = Math.Clamp(e.Level, 1, 100);
        List<(Item Item, string Name)> items;
        if (box.Rewards is { Length: > 0 } rewards)
        {
            string? faction = e.Plan is { } plan && plan.Factions.FirstOrDefault(f => f.Faction == box.Faction) is { } fp ? fp.Id : null;
            items = [.. LegionRewards.Chest(player, rewards, faction, box.Hoard, level, rng).Select(i => (i, global::Game.ItemsFor(player).ByHash(i.TypeHash)?.Name ?? "item"))];
        }
        else items = [.. global::Game.DropsFor(player).Container(level, box.Hoard ? HoardRolls : ChestRolls, 0, rng).Select(d => (d.Item, d.Type.Name))];
        int ring = Math.Max(2, size / 2 + 2);
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            double angle = i * 2.399963229728653 + rng.NextDouble();
            var at = player.Layout.Near((box.X + (int)Math.Round(Math.Cos(angle) * ring), box.Y + (int)Math.Round(Math.Sin(angle) * ring)));
            var ground = new WorldItemObject(at.X, at.Y, items[i].Item);
            uint id = player.Instance.Ground.Add(ground, player);
            string name = global::Game.ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? items[i].Name;
            placed.Add((id, ground, $"Legion chest 0x{box.Id:x} drops {name} x{ground.Item.StackSize}"));
        }
        return placed;
    }
}
