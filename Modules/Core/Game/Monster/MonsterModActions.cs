using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MaxModStatSources = 64;
    static int presentationFailureLogged;

    static void NotifyMonsterPresentationChanged(SpawnedMonster monster)
    {
        foreach (var observer in Delegate.EnumerateInvocationList(monster.PresentationChanged))
        {
            try { observer(); }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref presentationFailureLogged, 1) == 0)
                    Console.Error.WriteLine($"[monster] PresentationChanged failed: {ex.GetType().Name}");
            }
        }
    }

    sealed class TemporaryStatEntry(GameArea area, uint id)
    {
        internal static readonly ConditionalWeakTable<SpawnedMonster, Dictionary<string, TemporaryStatEntry>> Entries = new();
        public required AreaTimer Timer;
        public required Action<GameArea, uint> OnLeave;
        public Buff? Visual;
        public long StatsVersion;

        public bool Owns(GameArea owner, uint entity) => ReferenceEquals(area, owner) && id == entity;

        public void Retire(SpawnedMonster monster)
        {
            monster.LeftArea -= OnLeave;
            Timer.Cancel();
            if (Visual is not { } visual) return;

            void Clear(GameArea owner) => owner.Buffs.ClearIfCurrent(id, visual);

            // Unloading rules cannot rely on another frame to drain deferred work.
            if (!area.Driven || area.Owned || CombatLifetime is not { IsActive: true }) Clear(area);
            else area.Defer(Clear);
        }
    }

    static bool RemoveTemporaryEntry(SpawnedMonster monster, string key, TemporaryStatEntry? expected)
    {
        if (!TemporaryStatEntry.Entries.TryGetValue(monster, out var map)) return false;
        lock (map)
        {
            if (!map.TryGetValue(key, out var entry) || expected is not null && entry != expected) return false;
            map.Remove(key);
            entry.Retire(monster);
            monster.RemoveTemporaryStatsIfVersion(key, entry.StatsVersion);
            return true;
        }
    }

    static Player? ResolveMonsterViewer(GameArea area, Player player, uint monsterId, SpawnedMonster monster)
    {
        if (!ReferenceEquals(monster.ActiveArea, area) || !ReferenceEquals(player.Area, area))
            return null;
        if (!player.Connection.WorldOutput.Closed && MonsterPresent(player, monsterId, monster))
            return player;
        if (player.Frames.View is { } view && ReferenceEquals(view.Area, area) && MonsterPresent(view, monsterId, monster))
            return view;
        if (player.Instance is not { } instance)
            return null;
        foreach (var peer in instance.PlayersExcept(player.Id))
            if (ReferenceEquals(peer.Area, area) && !peer.Connection.WorldOutput.Closed && MonsterPresent(peer, monsterId, monster))
                return peer;
        return null;
    }

    // A viewer can leave between admission and the send gate. Retry only before committing
    // the action, so a disconnect cannot advance the monster's sequence twice.
    static async Task<bool> SendMonsterModAction(Player player, uint monsterId, SpawnedMonster monster,
        string log, Func<Player, bool> eligible, Func<Player, byte[]?> commit)
    {
        var area = player.Area;
        var binding = monster.Binding;
        if (binding is null || binding.Id != monsterId || !ReferenceEquals(binding.Area, area)) return false;
        int expectedAction = monster.ActionGeneration;
        bool Current() => ReferenceEquals(monster.Binding, binding) && monster.ActionGeneration == expectedAction;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            if (!Current() || ResolveMonsterViewer(area, player, monsterId, monster) is not { } viewer
                || (viewer.Paused && AreaUpdateContext.Value is null) || !eligible(viewer))
                return false;

            bool? result = null;
            try
            {
                await SendWorldRecord(viewer, monsterId, [], log, atGate: () =>
                {
                    using (ProjectileMutation(viewer, phase: "send"))
                    {
                        if (!Current()) { result = false; return null; }
                        if (!ReferenceEquals(viewer.Area, area) || viewer.Paused || !MonsterPresent(viewer, monsterId, monster))
                            return null;
                        var packet = eligible(viewer) && Current() ? commit(viewer) : null;
                        result = packet is not null;
                        return packet;
                    }
                });
            }
            catch (ObjectDisposedException) when (result is null && viewer.Connection.WorldOutput.Closed)
            {
                continue;
            }
            if (result.HasValue) return result.Value;
            if (viewer.Closed || viewer.LeavingArea || viewer.Connection.WorldOutput.Closed) continue;
            if (viewer.Paused && AreaUpdateContext.Value is null) return false;
            await AreaWait(PlayerUpdateRole.MonsterAction, 16);
        }
        return false;
    }

    static bool MonsterHeld(SpawnedMonster monster) =>
        monster.ScriptHeld || monster.WorldHidden || monster.EntranceGrace || monster.Asleep
        || StagedAttack.HeldGeneral(monster);

    static bool CanQueueMonsterAction(Player player, uint monsterId, SpawnedMonster monster)
    {
        if (!MonsterPresent(player, monsterId, monster) || monster.Dead || monster.Life == 0
            || monster.StageRunning || MonsterHeld(monster)
            || !(monster.Hostile || KingInMists.IsFetish(monster.Variety) || player.Minions.Owns(monsterId, monster)))
            return false;
        double now = AreaTime(player);
        return now >= monster.FlinchUntil && MonsterActionFactor(monster, now) > 0 && MonsterSummonMayAct(player, monster, now);
    }

    static bool CanStaggerMonster(Player player, uint monsterId, SpawnedMonster monster, bool bypassStunImmunity)
    {
        if (!MonsterPresent(player, monsterId, monster) || monster.Dead || monster.Life == 0
            || monster.StageRunning || monster.Invulnerable || MonsterHeld(monster)
            || monster.HitAnimations is not { Count: > 0 })
            return false;
        if (bypassStunImmunity) return true;
        if (monster.CannotBeStunned || monster.Effects.CannotBeStunned) return false;
        double now = AreaTime(player);
        if (now < monster.StunImmuneUntil) return false;
        if (monster.StunImmuneSwing == monster.ActionGeneration && monster.SwingGeneration == monster.ActionGeneration
            && now >= monster.SwingOrderedAt && now < monster.BusyUntil)
            return false;
        return true;
    }

    internal static void ReleaseInterruptedAction(SpawnedMonster monster, double? swingEnd = null)
    {
        if (monster.StageRunning) return;
        if (monster.QueuedActionGeneration == monster.ActionGeneration)
        {
            if (monster.BusyUntil == monster.QueuedActionUntil)
                monster.BusyUntil = monster.BusyBeforeQueuedAction;
        }
        else if (swingEnd is double end && monster.SwingGeneration == monster.ActionGeneration)
            monster.BusyUntil = end;
    }

    /// <summary>Looks up the actor skill ID published for <paramref name="effect"/>.</summary>
    public static bool TryGetMonsterSkillId(SpawnedMonster monster, int effect, out ushort skillId)
    {
        ArgumentNullException.ThrowIfNull(monster);
        var ids = monster.SkillIds;
        for (int i = 0; i < ids.Count; i++)
            if (ids[i].Effect == effect && ids[i].Id != 0)
            {
                skillId = ids[i].Id;
                return true;
            }
        skillId = 0;
        return false;
    }

    /// <summary>Interrupts an autonomous monster's current idle, walk, or swing cycle to play a one-shot skill action
    /// (such as a roar on rage transition) and resumes normal AI after the action-speed-adjusted duration elapses.
    /// Returns <c>true</c> if the action packet was sent to the client.</summary>
    public static async Task<bool> QueueMonsterAction(
        Player player,
        uint monsterId,
        SpawnedMonster monster,
        int effect,
        (int X, int Y)? target = null,
        double? durationSeconds = null,
        uint? targetObjectId = null,
        string? log = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        if (durationSeconds is double d && (!double.IsFinite(d) || d <= 0))
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Duration must be a positive finite number.");
        if (!TryGetMonsterSkillId(monster, effect, out _))
            return false;

        double duration = durationSeconds ?? ResolveKitDuration(monster, effect) ?? monster.Attack?.Seconds ?? 1.0;
        if (!double.IsFinite(duration) || duration <= 0) duration = 1.0;
        duration = Math.Clamp(duration, 0.1, 30.0);

        return await SendMonsterModAction(player, monsterId, monster,
            log ?? $"0x01ab+0x01ac monster 0x{monsterId:x} queued action effect {effect}",
            viewer => CanQueueMonsterAction(viewer, monsterId, monster), Commit);

        byte[]? Commit(Player viewer)
        {
            double now = AreaTime(viewer);
            double sendNow = LockstepOrderStart(viewer, now);
            double factor = MonsterActionFactor(monster, sendNow);
            if (!double.IsFinite(factor) || factor <= 0 || !TryGetMonsterSkillId(monster, effect, out ushort skillId))
                return null;
            double scaledDuration = Math.Clamp(duration / factor, 0.1, 60.0);
            ReleaseInterruptedAction(monster, sendNow);
            // This action retires an order not yet shown; its hold must not become the deadline an interrupt restores.
            monster.ReleaseUnshownHold(monster.ActionGeneration, sendNow);
            monster.ActionGeneration++;
            CancelMonsterAction(viewer.Area, monster);
            monster.QueuedActionGeneration = monster.ActionGeneration;
            monster.MeleeClock = null;
            monster.LastTarget = null;
            var here = GroundedMonsterCell(monster, monster.Walk.Position(sendNow));
            bool wasMoving = monster.Walk.Moving(now) || monster.Walk.Moving(sendNow)
                || monster.Walk.Destination != here || monster.ClientActionWalkStop is not null;
            monster.Walk.Cancel(now);
            monster.Walk.Teleport(here.X, here.Y, now);
            monster.ClientActionWalkStop = null;
            var aim = target ?? here;
            ushort seq = monster.NextSequence();
            ushort flags = (ushort)(viewer.MonsterOrderFlags | 0x0001);
            monster.BusyBeforeQueuedAction = monster.BusyUntil;
            monster.QueuedActionUntil = sendNow + scaledDuration + viewer.LockstepActionTail;
            monster.ExtendBusy(monster.QueuedActionUntil);
            byte[] action = InstanceProtocol.ActionStartedNow(monsterId, here.X, here.Y, aim.X, aim.Y, skillId, seq, flags,
                targetObjectId: targetObjectId);
            return wasMoving
                ? [.. MonsterPositionCorrection(monsterId, monster, here), .. action]
                : action;
        }
    }

    /// <summary>Interrupts an autonomous monster's current idle, walk, or attack cycle with a forced native TakeHit
    /// stagger (<c>0x01d1</c>) for <paramref name="durationSeconds"/> (e.g. on part break or phase stagger), bypassing
    /// normal stun-threshold rolls while keeping standard AI active once recovery ends. Returns <c>true</c> if the
    /// stagger packet was sent.</summary>
    public static async Task<bool> TriggerMonsterStagger(
        Player player,
        uint monsterId,
        SpawnedMonster monster,
        double durationSeconds = 0.65,
        bool bypassStunImmunity = false,
        string? log = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Duration must be a positive finite number.");

        double duration = Math.Clamp(durationSeconds, 0.05, 10.0);
        return await SendMonsterModAction(player, monsterId, monster,
            log ?? $"0x01d1 monster 0x{monsterId:x} stagger {duration:0.000}s",
            viewer => CanStaggerMonster(viewer, monsterId, monster, bypassStunImmunity)
                && AreaTime(viewer) + duration > monster.FlinchUntil, Commit);

        byte[]? Commit(Player viewer)
        {
            double now = AreaTime(viewer);
            double until = now + duration;
            if (until <= monster.FlinchUntil)
                return null;
            ReleaseInterruptedAction(monster, now);
            monster.ActionGeneration++;
            CancelMonsterAction(viewer.Area, monster);
            monster.MeleeClock = null;
            monster.ClientActionWalkStop = null;
            monster.LastTarget = null;
            if (!monster.Walk.OnFrames(now)) InterruptMonsterWalk(monster, now);
            monster.FlinchUntil = until;
            var packet = TakeHitPacket(viewer, monsterId, monster, monster.FlinchUntil, now);
            if (monster.FlinchUntil > monster.BusyUntil) monster.BusyUntil = monster.FlinchUntil;
            return packet;
        }
    }

    /// <summary>Applies (or updates) a keyed temporary stat modifier set on a live monster, rebuilds its cached stats,
    /// syncs walk/slow presentation, and optionally publishes a client-visible buff row (such as an enrage aura). When
    /// <paramref name="buffDurationSeconds"/> is specified, both the visual buff and the temporary stat entry expire
    /// together on the monster's <see cref="GameArea"/> frame clock unless refreshed or cleared earlier.
    /// Direct stat sources cannot be overwritten by this helper.
    /// Up to 64 mod sources may be active per monster. A full source or visual pool rejects new entries.
    /// Off the driven area thread, true means queued. The area checks identity, lifetime and capacity before applying.</summary>
    public static bool SetMonsterTemporaryStats(
        Player player,
        uint monsterId,
        SpawnedMonster monster,
        string sourceKey,
        IReadOnlyDictionary<uint, int> stats,
        ushort? visualBuffRow = null,
        double? buffDurationSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        ArgumentNullException.ThrowIfNull(stats);
        if (stats.Count > 1024) throw new ArgumentException("Too many temporary monster stats.", nameof(stats));
        if (buffDurationSeconds is double d && (!double.IsFinite(d) || d <= 0 || d > 86400))
            throw new ArgumentOutOfRangeException(nameof(buffDurationSeconds), "Buff duration must be finite and in (0, 86400] seconds (or null for indefinite).");
        if (visualBuffRow is ushort rowCheck and > 0 && global::BuffRows.Of(rowCheck) is null)
            throw new ArgumentOutOfRangeException(nameof(visualBuffRow), $"Unknown BuffDefinitions row {rowCheck}.");
        if (monster.Binding is not { Area: var area } binding || monster.Dead || monster.Life == 0)
            return false;
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
            return false;
        if ((!area.Driven || area.Owned) && !MonsterPresent(player, monsterId, monster))
            return false;

        var initialFrames = player.Frames;
        var rules = CombatLifetime;
        var snapshot = SpawnedMonster.SnapshotTemporaryStats(stats, 1024);

        bool Apply(GameArea targetArea)
        {
            if (!CurrentGameWork || rules is not { IsActive: true } || !ReferenceEquals(CombatLifetime, rules)
                || !ReferenceEquals(monster.Binding, binding) || binding.Id != monsterId
                || !ReferenceEquals(targetArea.Monsters.GetValueOrDefault(monsterId), monster)
                || monster.Dead || monster.Life == 0)
                return false;

            int beforeMovementPct = monster.Effects.MovementPct;
            var map = TemporaryStatEntry.Entries.GetOrCreateValue(monster);
            long delay = buffDurationSeconds is double duration ? Math.Max(1L, AreaDelayFrames(duration)) : long.MaxValue;
            TemporaryStatEntry entry = null!;
            entry = new(targetArea, monsterId)
            {
                OnLeave = (departed, id) =>
                {
                    if (ReferenceEquals(departed, targetArea) && id == monsterId && !ReferenceEquals(monster.Binding, binding))
                        RemoveTemporaryEntry(monster, sourceKey, entry);
                },
                Timer = new AreaTimer
                {
                    EndFrame = targetArea.Frame > long.MaxValue - delay ? long.MaxValue : targetArea.Frame + delay,
                    Owner = targetArea.Entities.Exists(new(monsterId)) ? new EntityId(monsterId) : null,
                    OnEnd = _ => Expire(),
                    OnCancel = Expire,
                    Source = rules,
                },
            };

            void Expire()
            {
                lock (map)
                    if (map.GetValueOrDefault(sourceKey) != entry) return;
                if (!targetArea.Driven || targetArea.Owned)
                    ClearMonsterTemporaryStatsOnArea(binding, initialFrames, monsterId, monster, sourceKey, entry);
                else if (CurrentGameWork && rules.IsActive && ReferenceEquals(CombatLifetime, rules))
                    targetArea.Defer(_ => ClearMonsterTemporaryStatsOnArea(binding, initialFrames, monsterId, monster, sourceKey, entry));
                else
                    RemoveTemporaryEntry(monster, sourceKey, entry);
            }

            lock (map)
            {
                if (!ReferenceEquals(monster.Binding, binding)) return false;
                var old = map.GetValueOrDefault(sourceKey);
                if (old is null && (map.Count >= MaxModStatSources || monster.TemporaryStats.ContainsKey(sourceKey))) return false;
                if (visualBuffRow is ushort row and > 0 && global::BuffRows.Of(row) is not null)
                {
                    bool staged = false;
                    if (old?.Visual is { } prior && prior.Row == row && old.Owns(targetArea, monsterId))
                    {
                        var replacement = global::BuffRows.Spec(row, monsterId, snapshot, buffDurationSeconds, prior.Tag);
                        if (targetArea.Buffs.TryReplaceIfCurrent(monsterId, prior, replacement))
                        {
                            entry.Visual = replacement;
                            staged = true;
                        }
                    }
                    if (!staged)
                    {
                        // A countdown can disappear before its owner's expiry callback runs.
                        ushort tag = 0;
                        while (targetArea.Buffs.Has(monsterId, row, monsterId, tag: tag)
                            || map.Values.Any(e => e.Owns(targetArea, monsterId) && e.Visual is { } v && v.Row == row && v.Tag == tag))
                        {
                            if (tag == ushort.MaxValue) return false;
                            tag++;
                        }
                        entry.Visual = global::BuffRows.Spec(row, monsterId, snapshot, buffDurationSeconds, tag);
                        if (!targetArea.Buffs.TrySet(monsterId, entry.Visual)) return false;
                    }
                }
                // Direct writers use the stat graph lock independently of the mod source map.
                if (monster.SetTemporaryStatsVersioned(sourceKey, snapshot, old?.StatsVersion ?? 0) is not long version)
                {
                    if (entry.Visual is { } visual) targetArea.Buffs.ClearIfCurrent(monsterId, visual);
                    if (old is not null) RemoveTemporaryEntry(monster, sourceKey, old);
                    return false;
                }
                entry.StatsVersion = version;
                // The entry itself is the generation, even after a key has been removed and reused.
                targetArea.Timers.Add(entry.Timer, targetArea.Frame);
                map[sourceKey] = entry;
                monster.LeftArea += entry.OnLeave;
                old?.Retire(monster);
            }
            if (!rules.IsActive || !ReferenceEquals(CombatLifetime, rules))
            {
                entry.Timer.Cancel();
                return false;
            }
            monster.RebuildStats();
            if (!ReferenceEquals(monster.Binding, binding)) return false;
            SyncMonsterStatEffectsChange(targetArea, initialFrames, monsterId, monster, beforeMovementPct, monster.Effects);
            NotifyMonsterPresentationChanged(monster);
            return true;
        }

        if (!area.Driven || area.Owned) return Apply(area);
        area.Defer(a => Apply(a));
        return true;
    }

    /// <summary>Retires a tracked mod source and removes only its own stat version and visual, regardless of the supplied row.
    /// Off the driven area thread, true means queued pending identity and lifetime checks.
    /// Otherwise returns true if the source was removed.</summary>
    public static bool ClearMonsterTemporaryStats(
        Player player,
        uint monsterId,
        SpawnedMonster monster,
        string sourceKey,
        ushort? visualBuffRow = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);

        if (monster.Binding is not { Area: var area } binding)
        {
            bool removed = RemoveTemporaryEntry(monster, sourceKey, null);
            if (removed) monster.RebuildStats();
            return removed;
        }

        var frames = ReferenceEquals(player.Area, area) ? player.Frames : null;
        if (!area.Driven || area.Owned)
            return ClearMonsterTemporaryStatsOnArea(binding, frames, monsterId, monster, sourceKey);
        var rules = CombatLifetime;
        area.Defer(_ =>
        {
            if (CurrentGameWork && rules is { IsActive: true } && ReferenceEquals(CombatLifetime, rules))
                ClearMonsterTemporaryStatsOnArea(binding, frames, monsterId, monster, sourceKey);
        });
        return true;
    }

    static bool ClearMonsterTemporaryStatsOnArea(SpawnedMonster.AreaBinding binding, AreaFrames? frames, uint id,
        SpawnedMonster monster, string key, TemporaryStatEntry? expected = null)
    {
        var area = binding.Area;
        if (!ReferenceEquals(monster.Binding, binding) || binding.Id != id
            || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster))
            return expected is not null && RemoveTemporaryEntry(monster, key, expected);
        int beforeMovementPct = monster.Effects.MovementPct;
        if (!ReferenceEquals(monster.Binding, binding) || !RemoveTemporaryEntry(monster, key, expected)) return false;
        monster.RebuildStats();
        if (!ReferenceEquals(monster.Binding, binding)) return true;
        SyncMonsterStatEffectsChange(area, frames, id, monster, beforeMovementPct, monster.Effects);
        NotifyMonsterPresentationChanged(monster);
        return true;
    }

    static double? ResolveKitDuration(SpawnedMonster monster, int effect)
    {
        var kit = monster.Kit;
        for (int i = 0; i < kit.Count; i++)
            if (kit[i].Effect == effect)
                return kit[i].Attack.Seconds;
        return null;
    }
}
