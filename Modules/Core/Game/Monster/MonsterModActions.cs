using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static class TemporaryStatState
    {
        internal sealed class Entry
        {
            internal int Generation;
            internal AreaTimer? Timer;
            internal ushort? VisualBuffRow;
        }

        internal static readonly ConditionalWeakTable<SpawnedMonster, ConcurrentDictionary<string, Entry>> Entries = [];
    }

    static int NextTemporaryStatGeneration(SpawnedMonster monster, string sourceKey, ushort? nextVisualBuffRow, out ushort? previousVisualBuffRow)
    {
        var map = TemporaryStatState.Entries.GetOrCreateValue(monster);
        var entry = map.GetOrAdd(sourceKey, static _ => new TemporaryStatState.Entry());
        AreaTimer? oldTimer;
        int gen;
        lock (entry)
        {
            gen = ++entry.Generation;
            oldTimer = entry.Timer;
            entry.Timer = null;
            previousVisualBuffRow = entry.VisualBuffRow;
            entry.VisualBuffRow = nextVisualBuffRow;
        }
        oldTimer?.Cancel();
        return gen;
    }

    static void AttachTemporaryStatTimer(SpawnedMonster monster, string sourceKey, int generation, AreaTimer timer)
    {
        if (!TemporaryStatState.Entries.TryGetValue(monster, out var map) || !map.TryGetValue(sourceKey, out var entry))
        {
            timer.Cancel();
            return;
        }
        bool attached = false;
        lock (entry)
        {
            if (entry.Generation == generation)
            {
                entry.Timer = timer;
                attached = true;
            }
        }
        if (!attached) timer.Cancel();
    }

    static bool TryRemoveTemporaryStatIfGeneration(SpawnedMonster monster, string sourceKey, int generation)
    {
        if (!TemporaryStatState.Entries.TryGetValue(monster, out var map) || !map.TryGetValue(sourceKey, out var entry))
            return false;
        lock (entry)
        {
            if (entry.Generation != generation)
                return false;
            entry.Generation++;
            entry.Timer = null;
            entry.VisualBuffRow = null;
            return monster.RemoveTemporaryStats(sourceKey);
        }
    }

    static bool IsCurrentTemporaryStatGeneration(SpawnedMonster monster, string sourceKey, int generation)
    {
        if (!TemporaryStatState.Entries.TryGetValue(monster, out var map) || !map.TryGetValue(sourceKey, out var entry))
            return false;
        lock (entry) return entry.Generation == generation;
    }

    static Player? ResolveMonsterViewer(GameArea area, Player player, uint monsterId, SpawnedMonster monster)
    {
        if (!ReferenceEquals(monster.ActiveArea, area) || !ReferenceEquals(player.Area, area))
            return null;
        if (!player.Connection.WorldOutput.Closed && MonsterPresent(player, monsterId, monster))
            return player;
        if (player.Frames.View is { } view && MonsterPresent(view, monsterId, monster))
            return view;
        if (player.Instance is not { } instance)
            return null;
        foreach (var peer in instance.PlayersExcept(player.Id))
            if (!peer.Connection.WorldOutput.Closed && MonsterPresent(peer, monsterId, monster))
                return peer;
        return null;
    }

    // A viewer can leave between admission and the send gate. Retry only before committing
    // the action, so a disconnect cannot advance the monster's sequence twice.
    static async Task<bool> SendMonsterModAction(Player player, uint monsterId, SpawnedMonster monster,
        string log, Func<Player, bool> eligible, Func<Player, byte[]?> commit)
    {
        var area = player.Area;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            if (ResolveMonsterViewer(area, player, monsterId, monster) is not { } viewer
                || (viewer.Paused && AreaUpdateContext.Value is null) || !eligible(viewer))
                return false;

            bool? result = null;
            try
            {
                await SendWorldRecord(viewer, monsterId, [], log, atGate: () =>
                {
                    using (ProjectileMutation(viewer, phase: "send"))
                    {
                        if (viewer.Paused || !MonsterPresent(viewer, monsterId, monster)) return null;
                        var packet = eligible(viewer) ? commit(viewer) : null;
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

    static bool CanQueueMonsterAction(Player player, uint monsterId, SpawnedMonster monster, int expectedAction)
    {
        if (!MonsterPresent(player, monsterId, monster) || monster.Dead || monster.Life == 0
            || monster.StageRunning || monster.ActionGeneration != expectedAction
            || MonsterHeld(monster)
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

    /// <summary>Looks up the actor <c>SkillId</c> bound to <paramref name="effect"/> on <paramref name="monster"/>
    /// (checking <see cref="SpawnedMonster.SkillIds"/> first, then <see cref="SpawnedMonster.Kit"/>).</summary>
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
        var kit = monster.Kit;
        for (int i = 0; i < kit.Count; i++)
            if (kit[i].Effect == effect && kit[i].Attack.SkillId != 0)
            {
                skillId = kit[i].Attack.SkillId;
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
        if (!TryGetMonsterSkillId(monster, effect, out ushort skillId))
            return false;

        double duration = durationSeconds ?? ResolveKitDuration(monster, effect) ?? monster.Attack?.Seconds ?? 1.0;
        if (!double.IsFinite(duration) || duration <= 0) duration = 1.0;
        duration = Math.Clamp(duration, 0.1, 30.0);

        int expectedAction = monster.ActionGeneration;
        return await SendMonsterModAction(player, monsterId, monster,
            log ?? $"0x01ab+0x01ac monster 0x{monsterId:x} queued action effect {effect}",
            viewer => CanQueueMonsterAction(viewer, monsterId, monster, expectedAction), Commit);

        byte[]? Commit(Player viewer)
        {
            double now = AreaTime(viewer);
            double sendNow = LockstepOrderStart(viewer, now);
            double factor = MonsterActionFactor(monster, sendNow);
            if (factor <= 0)
                return null;
            double scaledDuration = Math.Clamp(duration / factor, 0.1, 60.0);
            if ((monster.SwingGeneration == monster.ActionGeneration || monster.QueuedActionGeneration == monster.ActionGeneration)
                && !monster.StageRunning)
                monster.BusyUntil = sendNow;
            monster.ActionGeneration++;
            CancelMonsterAction(viewer.Area, monster);
            monster.QueuedActionGeneration = monster.ActionGeneration;
            monster.MeleeClock = null;
            monster.LastTarget = null;
            var here = monster.Walk.Position(sendNow);
            bool wasMoving = monster.Walk.Moving(now) || monster.Walk.Moving(sendNow)
                || monster.Walk.Destination != here || monster.ClientActionWalkStop is not null;
            monster.Walk.Cancel(now);
            monster.Walk.Teleport(here.X, here.Y, now);
            monster.ClientActionWalkStop = null;
            var aim = target ?? here;
            ushort seq = monster.NextSequence();
            ushort flags = (ushort)(viewer.MonsterOrderFlags | 0x0001);
            monster.BusyUntil = Math.Max(monster.BusyUntil, sendNow + scaledDuration + viewer.LockstepActionTail);
            byte[] action = InstanceProtocol.ActionStartedNow(monsterId, here.X, here.Y, aim.X, aim.Y, skillId, seq, flags,
                targetObjectId: targetObjectId);
            return wasMoving
                ? [.. InstanceProtocol.Teleport(monsterId, here.X, here.Y, worldZ: InstanceProtocol.FollowTerrainZ), .. action]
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
            if ((monster.SwingGeneration == monster.ActionGeneration || monster.QueuedActionGeneration == monster.ActionGeneration)
                && !monster.StageRunning)
                monster.BusyUntil = now;
            monster.ActionGeneration++;
            CancelMonsterAction(viewer.Area, monster);
            monster.MeleeClock = null;
            monster.ClientActionWalkStop = null;
            monster.LastTarget = null;
            monster.Walk.Cancel(now);
            monster.FlinchUntil = until;
            var packet = TakeHitPacket(viewer, monsterId, monster, monster.FlinchUntil, now);
            if (monster.FlinchUntil > monster.BusyUntil) monster.BusyUntil = monster.FlinchUntil;
            return packet;
        }
    }

    /// <summary>Applies (or updates) a keyed temporary stat modifier set on a live monster, rebuilds its cached stats,
    /// syncs walk/slow presentation, and optionally publishes a client-visible buff row (such as an enrage aura). When
    /// <paramref name="buffDurationSeconds"/> is specified, both the visual buff and the temporary stat entry expire
    /// together on the monster's <see cref="GameArea"/> frame clock unless refreshed or cleared earlier. Returns
    /// <c>false</c> if the monster is no longer present or is dead.</summary>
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
        if (buffDurationSeconds is double d && (!double.IsFinite(d) || d <= 0 || d > 86400))
            throw new ArgumentOutOfRangeException(nameof(buffDurationSeconds), "Buff duration must be finite and in (0, 86400] seconds (or null for indefinite).");
        if (visualBuffRow is ushort rowCheck and > 0 && global::BuffRows.Of(rowCheck) is null)
            throw new ArgumentOutOfRangeException(nameof(visualBuffRow), $"Unknown BuffDefinitions row {rowCheck}.");
        if (monster.ActiveArea is not { } area || monster.Dead || monster.Life == 0)
            return false;
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
            return false;
        if ((!area.Driven || area.Owned) && !MonsterPresent(player, monsterId, monster))
            return false;

        var initialFrames = player.Frames;
        var rules = CombatLifetime;
        IReadOnlyDictionary<uint, int> snapshot = stats is System.Collections.Immutable.IImmutableDictionary<uint, int>
            or System.Collections.Frozen.FrozenDictionary<uint, int>
            ? stats
            : new Dictionary<uint, int>(stats);

        void Apply(GameArea targetArea)
        {
            if (!CurrentGameWork || rules is not { IsActive: true } || !ReferenceEquals(CombatLifetime, rules)
                || !ReferenceEquals(targetArea.Monsters.GetValueOrDefault(monsterId), monster)
                || monster.Dead || monster.Life == 0)
                return;
            int generation = NextTemporaryStatGeneration(monster, sourceKey, visualBuffRow, out ushort? prevVisualBuffRow);
            int beforeMovementPct = monster.Effects.MovementPct;
            monster.SetTemporaryStats(sourceKey, snapshot);
            monster.RebuildStats();
            SyncMonsterStatEffectsChange(targetArea, initialFrames, monsterId, monster, beforeMovementPct, monster.Effects);
            if (!IsCurrentTemporaryStatGeneration(monster, sourceKey, generation)) return;
            if (prevVisualBuffRow is ushort prevRow and > 0 && prevRow != visualBuffRow
                && targetArea.Buffs.Has(monsterId, prevRow, monsterId))
                targetArea.Buffs.Clear(monsterId, prevRow, monsterId);
            if (visualBuffRow is ushort row and > 0)
                targetArea.Buffs.Set(monsterId, global::BuffRows.Spec(row, monsterId, snapshot, buffDurationSeconds));

            // Indefinite modifiers also need a cancellation callback on module unload.
            void Expire(bool onAreaThread)
            {
                if (!IsCurrentTemporaryStatGeneration(monster, sourceKey, generation))
                    return;
                if (onAreaThread || !targetArea.Driven || targetArea.Owned)
                {
                    ClearMonsterTemporaryStatsOnArea(targetArea, null, monsterId, monster, sourceKey, visualBuffRow,
                        requiredGeneration: generation);
                    return;
                }
                if (CurrentGameWork && rules is { IsActive: true } && ReferenceEquals(CombatLifetime, rules))
                {
                    targetArea.Defer(a => ClearMonsterTemporaryStatsOnArea(a, null, monsterId, monster, sourceKey,
                        visualBuffRow, requiredGeneration: generation));
                    return;
                }
                if (TryRemoveTemporaryStatIfGeneration(monster, sourceKey, generation)
                    && visualBuffRow is ushort unloadRow and > 0)
                    targetArea.Buffs.Clear(monsterId, unloadRow, monsterId);
            }

            long delayFrames = buffDurationSeconds is double duration ? Math.Max(1L, AreaDelayFrames(duration)) : long.MaxValue;
            long endFrame = targetArea.Frame > long.MaxValue - delayFrames ? long.MaxValue : targetArea.Frame + delayFrames;
            var timer = targetArea.Timers.Add(new AreaTimer
            {
                EndFrame = endFrame,
                Owner = targetArea.Entities.Exists(new(monsterId)) ? new EntityId(monsterId) : null,
                OnEnd = _ => Expire(onAreaThread: true),
                OnCancel = () => Expire(onAreaThread: false),
                Source = rules,
            }, targetArea.Frame);
            AttachTemporaryStatTimer(monster, sourceKey, generation, timer);
            if (!rules.IsActive || !ReferenceEquals(CombatLifetime, rules)) timer.Cancel();
            else monster.PresentationChanged?.Invoke();
        }

        if (area.Driven && !area.Owned) area.Defer(Apply);
        else Apply(area);
        return true;
    }

    /// <summary>Removes a keyed temporary stat modifier set from a monster, rebuilds its cached stats and walk/slow
    /// presentation when changed, and clears the paired client-visible buff row. Returns <c>true</c> if stats
    /// or a visual buff were cleared.</summary>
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

        if (monster.ActiveArea is not { } area)
        {
            NextTemporaryStatGeneration(monster, sourceKey, null, out _);
            bool detachedRemoved = monster.RemoveTemporaryStats(sourceKey);
            if (detachedRemoved) monster.RebuildStats();
            return detachedRemoved;
        }

        var initialFrames = ReferenceEquals(player.Area, area) ? player.Frames : null;
        if (area.Driven && !area.Owned)
        {
            var rules = CombatLifetime;
            bool willClear = monster.HasTemporaryStats(sourceKey)
                || (visualBuffRow is ushort row and > 0 && area.Buffs.Has(monsterId, row, monsterId));
            area.Defer(a =>
            {
                if (!CurrentGameWork || rules is not { IsActive: true } || !ReferenceEquals(CombatLifetime, rules))
                    return;
                ClearMonsterTemporaryStatsOnArea(a, initialFrames, monsterId, monster, sourceKey, visualBuffRow);
            });
            return willClear;
        }

        return ClearMonsterTemporaryStatsOnArea(area, initialFrames, monsterId, monster, sourceKey, visualBuffRow);
    }

    static bool ClearMonsterTemporaryStatsOnArea(
        GameArea targetArea,
        AreaFrames? frames,
        uint monsterId,
        SpawnedMonster monster,
        string sourceKey,
        ushort? visualBuffRow,
        int? requiredGeneration = null)
    {
        if (requiredGeneration is int req && !IsCurrentTemporaryStatGeneration(monster, sourceKey, req))
            return false;
        if (!ReferenceEquals(targetArea.Monsters.GetValueOrDefault(monsterId), monster))
            return false;
        if (requiredGeneration is null)
        {
            NextTemporaryStatGeneration(monster, sourceKey, null, out var previousRow);
            if (previousRow is > 0) visualBuffRow = previousRow;
        }
        int beforeMovementPct = monster.Effects.MovementPct;
        bool removed = monster.RemoveTemporaryStats(sourceKey);
        bool hadBuff = false;
        if (visualBuffRow is ushort row and > 0 && targetArea.Buffs.Has(monsterId, row, monsterId))
        {
            targetArea.Buffs.Clear(monsterId, row, monsterId);
            hadBuff = true;
        }
        if (removed)
        {
            monster.RebuildStats();
            SyncMonsterStatEffectsChange(targetArea, frames, monsterId, monster, beforeMovementPct, monster.Effects);
            monster.PresentationChanged?.Invoke();
        }
        return removed || hadBuff;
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
