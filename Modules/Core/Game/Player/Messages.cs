using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

public static partial class Game
{
    // Handles the framed messages of one read, ticks taken out (OnClientData):
    // 0x7d (area generated) → the local player id (0x22), the player object (0x2bb), inventories, passive slots, the area transitions,
    // and with Game_GATEWAY_ENTER=1 enter area (0x21) + wake zone; 0x25 (move) → 0x1ab echo;
    // 0x24 on an area transition → change area (0x2b4, then 0x27 with the new instance) or, with Ctrl, the instance chooser (0xae).
    // Anything else is logged in hex: those are the next messages to map.
    // The most a hold on the server has been seen to outlast the client's is 33 ms.
    const double HoldEndGraceSeconds = .06;
    public const double WeaponSwapCooldownSeconds = 0.25;
    static async Task UseDefaultMineDetonation(Player player, (int X, int Y) aim)
    {
        try
        {
            var skills = SkillsFor(player);
            int effect = skills.EffectRow(BuiltInDetonateMinesEffect);
            ushort? skillId = effect >= 0 && GemSkillEffects(player).FirstOrDefault(g => g.Effect == effect) is { Name: not null } granted
                ? granted.Id : null;
            SingleUseCooldown? plan = skillId is ushort sid ? CooldownForSkill(player, sid)
                : effect >= 0 && SingleUseCooldown.ForSkill(skills, Stats, effect, 1, CharacterPlayerStats(player), new Dictionary<uint, int>()) is { } basePlan
                    ? WithAreaCooldown(player,
                        basePlan with { SharedGroup = MineDetonationCooldownGroup },
                        CharacterPlayerStats(player))
                    : null;
            int epoch = player.ProjectileEpoch;
            bool detonated = false;
            CooldownUseTicket? ticket = null;
            bool Admit() => player.ProjectileActive(epoch) && !InTown(player)
                && player.Connection.PlayerSent && player.PendingTransfer is null && CanDetonateMines(player);
            if (effect >= 0 && plan is not null)
            {
                if (!TryBeginCooldownUseCore(player, effect, plan, instant: true, () =>
                    {
                        DetonateMinesLocked(player, AreaTime(player), aim, skillId ?? 0);
                        detonated = true;
                    }, out ticket, actionToken: null, reserve: true, requestedAt: null, skillId: skillId,
                    admit: Admit, reserveAttack: false, triggered: false, advanceProjectiles: false))
                    return;
            }
            else
            {
                using (ProjectileMutation(player, advance: false))
                {
                    if (!Admit() || player.PlayerLife == 0 || player.Paused) return;
                    DetonateMinesLocked(player, AreaTime(player), aim, skillId ?? 0);
                    detonated = true;
                }
            }
            if (!detonated) return;
            bool refreshCooldown = false;
            if (ticket is not null)
            {
                using (ProjectileMutation(player, advance: false))
                {
                    ushort? syncSkill = skillId
                        ?? (GemSkillEffects(player).FirstOrDefault(g => IsMineDetonation(skills.EffectId(g.Effect))) is { Name: not null } gem
                            ? gem.Id : null);
                    if (syncSkill is ushort nativeSkill && ticket.CommitNativeUse(player, nativeSkill, synchronizeProgress: true))
                        refreshCooldown = true;
                }
            }
            if (refreshCooldown) await SendNativeCooldownRefresh(player);
            await EndGracePeriod(player, action: true);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }


    // Predictive sends held Move updates from the old camera until it applies Frostblink (0x1ce).
    // That landing cancels the walk locally. Only consume the next matching update in the landing
    // frame, using socket time so a queued input cannot restart the old walk after the teleport.
    sealed record BlinkWalk(int Epoch, int Action, long Landed, (int X, int Y) Aim);
    static readonly RuleTable<Player, BlinkWalk> BlinkWalks = new();

    static bool StaleBlinkMove(Player player, InstanceProtocol.UseSkillAtLocation use, long readAt)
    {
        if (!BlinkWalks.TryGetValue(player, out var blink)) return false;
        BlinkWalks.Remove(player);
        return readAt != 0 && blink.Epoch == player.ProjectileEpoch && blink.Action == player.ActionCount
            && Stopwatch.GetElapsedTime(blink.Landed, readAt).TotalSeconds <= TickSeconds
            && Math.Abs((long)use.X - blink.Aim.X) <= 1 && Math.Abs((long)use.Y - blink.Aim.Y) <= 1;
    }

    sealed class WeaponSwapState
    {
        public double LastSwapAt = double.NegativeInfinity;
        public int NonInstantAction;
        public int NonInstantRecovery;
        public int NonInstantEpoch;
        public double NonInstantUntil = double.NegativeInfinity;
    }

    static readonly RuleTable<Player, WeaponSwapState> WeaponSwapStates = new();

    internal static void RecordNonInstantSkillBusyLocked(Player player, ushort skillId, int effect, ushort sequence,
        int actionToken, double startedAt, bool overwrite = false)
    {
        var skills = SkillsFor(player);
        if (skills.IsInstant(effect) || skills.IsChannelled(effect)) return;
        var own = SupportedSkill(player, skillId).Stats;
        if (own.GetValueOrDefault(Stat.BaseSkillIsInstant) != 0 || own.GetValueOrDefault(Stat.SkillIsInstant) != 0) return;
        double duration = LockstepActionHold(player, skillId, sequence);
        if (duration <= 0) return;
        var state = WeaponSwapStates.GetOrCreateValue(player);
        bool sameAction = state.NonInstantAction == actionToken
            && state.NonInstantRecovery == player.ActionInterruptionGeneration
            && state.NonInstantEpoch == player.ProjectileEpoch;
        double until = startedAt + duration;
        state.NonInstantAction = actionToken;
        state.NonInstantRecovery = player.ActionInterruptionGeneration;
        state.NonInstantEpoch = player.ProjectileEpoch;
        state.NonInstantUntil = sameAction && !overwrite ? Math.Max(state.NonInstantUntil, until) : until;
    }

    internal static void ClearNonInstantSkillBusyForActionLocked(Player player, int actionToken, int recoveryGeneration, int epoch)
    {
        if (WeaponSwapStates.TryGetValue(player, out var state)
            && state.NonInstantAction == actionToken
            && state.NonInstantRecovery == recoveryGeneration
            && state.NonInstantEpoch == epoch)
            state.NonInstantUntil = double.NegativeInfinity;
    }

    /// <summary>Whether the player is currently performing a non-instant skill (channel, attack swing, or cast/placement windup).</summary>
    public static bool IsPerformingNonInstantSkillLocked(Player player, double now)
    {
        if (player.PaidChannel is { } channel && PaidChannelCurrent(player, channel)) return true;
        if (VaalCycloneHolds(player, now) || ShieldChargeTraveling(player, now)) return true;
        if (player.LockstepAttack is { Open: true }) return true;
        if (now < player.NextAttackAt - 1e-9) return true;
        if (now < player.LockstepBusyUntil - 1e-9) return true;
        if (now < player.LockstepActionBackswingUntil - 1e-9) return true;
        if (WeaponSwapStates.TryGetValue(player, out var state)
            && state.NonInstantAction == player.ActionCount
            && state.NonInstantRecovery == player.ActionInterruptionGeneration
            && state.NonInstantEpoch == player.ProjectileEpoch
            && now < state.NonInstantUntil - 1e-9)
            return true;
        if (SpellWindups.TryGetValue(player, out var windup)
            && windup.Action == player.ActionCount
            && windup.Recovery == player.ActionInterruptionGeneration
            && windup.Epoch == player.ProjectileEpoch
            && now < windup.Until - 1e-9)
            return true;
        if (RetaliationWindups.TryGetValue(player, out var retal)
            && retal.Action == player.ActionCount
            && retal.Recovery == player.ActionInterruptionGeneration
            && retal.Epoch == player.ProjectileEpoch
            && now < retal.Until - 1e-9)
            return true;
        return false;
    }

    /// <summary>Enforces the 0.25 s weapon-swap cooldown and refuses weapon swaps while performing a non-instant skill
    /// (input is discarded rather than buffered).</summary>
    public static bool TryAdmitWeaponSwapLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused) return false;
        if (PlayerActionBlocked(player, now, now)) return false;
        if (IsPerformingNonInstantSkillLocked(player, now)) return false;
        var state = WeaponSwapStates.GetOrCreateValue(player);
        if (now - state.LastSwapAt < WeaponSwapCooldownSeconds - 1e-9) return false;
        state.LastSwapAt = now;
        return true;
    }
    static readonly string MoveMode = Environment.GetEnvironmentVariable("Game_MOVE_MODE") ?? "echo";
    static readonly float MoveSpeed = float.TryParse(Environment.GetEnvironmentVariable("Game_MOVE_SPEED"),
        System.Globalization.CultureInfo.InvariantCulture, out var sp) ? sp : 37f;

    // Where the player appears in the area, with the line that says why. Back through a town portal: where the portal
    // stands (OpenTownPortal). Waypoint travel, and a login into a town as in the real game: next to the destination's
    // waypoint, which a generated area has only from the walk-map recorder's capture for this seed (live.ps1 -Walkmaps).
    // Otherwise next to the exit back; Resurrect at Checkpoint and the monster packs' clearance use it too. Read when 0x1d
    // goes out (the packs' plan) and at 0x7d.
    static (AreaLayout Layout, string? Note) ArrivalLayout(Player player)
    {
        var layout = player.Layout;
        if (player.ArriveAt is var (sx, sy))
            return (layout with { SpawnX = sx, SpawnY = sy }, $"back at the portal ({sx}, {sy})");
        if (player.ArriveAtWaypoint && layout.Waypoint is { } arrival)
        {
            var (ax, ay) = layout.Near((arrival.GridX, arrival.GridY));
            return (layout with { SpawnX = ax, SpawnY = ay }, $"arrived by waypoint: spawn ({ax}, {ay}) next to the waypoint at ({arrival.GridX}, {arrival.GridY})");
        }
        if (player.LoggedIn && WaypointCatalog.Areas.IsTown(layout.Hash) && layout.Waypoint is { } town)
        {
            var (tx, ty) = layout.Near((town.GridX, town.GridY));
            return (layout with { SpawnX = tx, SpawnY = ty }, $"logged in: spawn ({tx}, {ty}) next to the town's waypoint at ({town.GridX}, {town.GridY})");
        }
        if (layout.Arrival(player.CameFrom, player.ArrivalEntrance) is var (ex, ey) && (ex, ey) != (layout.SpawnX, layout.SpawnY))
            return (layout with { SpawnX = ex, SpawnY = ey }, $"arrival from 0x{player.CameFrom:x4}: ({ex}, {ey})");
        if (player.ArriveAtWaypoint)
            return (layout, $"arrived by waypoint, but {layout.Id} seed {player.Seed} has no captured waypoint " +
                $"(run live.ps1 -Walkmaps): spawn ({layout.SpawnX}, {layout.SpawnY}){(layout.Walkable is null ? ", no walk map either: the player may stand outside the map" : "")}");
        return (layout, null);
    }

    // How long the hold on the player still has to run, if it is within limit; else 0.
    static double HoldEndsWithin(Player player, double limit)
    {
        double now = AreaTime(player);
        double held = player.ElementalAilments.ActionFactor(now) > 0 ? now : player.ElementalAilments.ActionHeldUntil(now);
        double left = Math.Max(player.HitRecovery.Until, held) - now;
        return left <= limit ? Math.Max(left, 0) : 0;
    }

    // Temporary lag instrumentation (remove with the investigation): this thread's CPU time tells a slow call from a
    // stall (waiting for a lock or the pool, a collection, the thread descheduled).
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentThread();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);
    // Linux: clock_gettime(CLOCK_THREAD_CPUTIME_ID = 3). Elsewhere the probe reports 0 rather than throwing.
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "clock_gettime")]
    static extern int ClockGetTime(int clock, out Timespec time);
    struct Timespec { public long Seconds, Nanoseconds; }
    static long ThreadCpuMilliseconds() =>
        OperatingSystem.IsWindows()
            ? GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? (kernel + user) / 10_000 : 0
            : OperatingSystem.IsLinux() && ClockGetTime(3, out var time) == 0 ? time.Seconds * 1000 + time.Nanoseconds / 1_000_000
            : 0;

    readonly record struct HeldInput(ushort Id, byte[] Bytes, bool WalkedUp, long ReadAt, WhirlingBladesInput? Whirl);

    sealed class HoldGraceState
    {
        public readonly object Sync = new();
        public int Generation;
        public int InterruptionGeneration;
        public int Epoch;
        public int Retries;
        public bool Scheduled;
        public bool InFlight;
        public readonly List<HeldInput> Pending = [];
    }

    static readonly Store<Player, HoldGraceState> HoldGraceStates = new();
    const int MaxHoldGraceDefers = 3;
    const int MaxHoldGracePending = 16;

    static HeldInput MakeHeldInput(Player player, ushort msgId, byte[] msgBytes, bool msgWalkedUp, long msgReadAt)
    {
        var whirl = msgId == InstanceTransfer.UseSkillOnObjectId
            ? BufferWhirlingBlades(player, InstanceTransfer.ReadUseSkillOnObject(msgBytes), msgReadAt) : null;
        return new(msgId, msgBytes, msgWalkedUp, msgReadAt, whirl);
    }

    static void EnqueueHoldGraceLocked(Player player, HoldGraceState slot, HeldInput input)
    {
        if (slot.Pending.Count >= MaxHoldGracePending)
        {
            // Prefer evicting the oldest redundant Move, then oldest ChannelUpdate, before dropping arbitrary
            // orders (so ChannelEndId is never evicted ahead of redundant moves/aims).
            int evict = -1;
            for (int i = 0; i < slot.Pending.Count; i++)
            {
                if (slot.Pending[i].Id == InstanceProtocol.UseSkillAtLocationId
                    && SkillsFor(player)
                        .ActionName(InstanceProtocol.ReadUseSkillAtLocation(slot.Pending[i].Bytes).SkillId)
                        == "Move")
                { evict = i; break; }
            }
            if (evict < 0)
            {
                for (int i = 0; i < slot.Pending.Count; i++)
                {
                    if (InstanceProtocol.IsChannelUpdate(slot.Pending[i].Id))
                    { evict = i; break; }
                }
            }
            if (evict < 0)
            {
                for (int i = 0; i < slot.Pending.Count; i++)
                {
                    if (slot.Pending[i].Id != InstanceProtocol.ChannelEndId)
                    { evict = i; break; }
                }
            }
            slot.Pending.RemoveAt(evict >= 0 ? evict : 0);
        }
        slot.Pending.Add(input);
    }

    static void ClearHoldGraceSlotLocked(Player player, HoldGraceState slot, bool preserveChannelEnd)
    {
        slot.Generation++;
        if (preserveChannelEnd && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && !player.Connection.LockstepClient
            && slot.Epoch == player.ProjectileEpoch
            && slot.InterruptionGeneration == player.ActionInterruptionGeneration)
            slot.Pending.RemoveAll(static item => item.Id != InstanceProtocol.ChannelEndId);
        else
            slot.Pending.Clear();
        slot.Scheduled = false;
        slot.InFlight = false;
        slot.Retries = 0;
    }

    static void ClearHoldGraceDeferral(Player player, bool preserveChannelEnd = false)
    {
        if (HoldGraceStates.TryGetValue(player, out var slot))
        {
            lock (slot.Sync)
                ClearHoldGraceSlotLocked(player, slot, preserveChannelEnd);
        }
    }

    static void ResumeHoldGraceChannelEnds(Player player)
    {
        if (!HoldGraceStates.TryGetValue(player, out var slot))
            return;
        int epoch = 0, interruption = 0;
        int? replayGen = null;
        lock (slot.Sync)
        {
            if (slot.Scheduled || slot.InFlight || slot.Pending.Count == 0)
                return;
            if (player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
                || player.Connection.LockstepClient
                || slot.Epoch != player.ProjectileEpoch
                || slot.InterruptionGeneration != player.ActionInterruptionGeneration)
            {
                ClearHoldGraceSlotLocked(player, slot, preserveChannelEnd: player.Paused);
                return;
            }
            epoch = slot.Epoch;
            interruption = slot.InterruptionGeneration;
            replayGen = ReserveHoldGraceReplayLocked(slot, 0);
        }
        if (replayGen is int gen)
            DispatchHoldGraceReplay(player, slot, epoch, interruption, 0, gen);
    }

    static bool IsHoldGraceFollowUp(ushort id) =>
        InstanceProtocol.IsChannelUpdate(id)
            || id is InstanceProtocol.ChannelEndId or InstanceProtocol.RetargetActionId;

    static bool HasNonChannelAction(ReadOnlySpan<HeldInput> items)
    {
        for (int i = 0; i < items.Length; i++)
            if (!IsHoldGraceFollowUp(items[i].Id)) return true;
        return false;
    }

    static int? ReserveHoldGraceReplayLocked(HoldGraceState slot, int nextRetry)
    {
        if (slot.Scheduled) return null;
        slot.InFlight = false;
        int gen = ++slot.Generation;
        slot.Scheduled = true;
        slot.Retries = nextRetry;
        return gen;
    }

    static void DispatchHoldGraceReplay(Player player, HoldGraceState slot, int epoch, int interruption,
        double left, int gen)
    {
        AfterAsPlayer(player, left + .001, async p =>
        {
            if (!HoldGraceStates.TryGetValue(p, out var cur) || cur != slot)
                return;
            lock (cur.Sync)
            {
                if (cur.Generation != gen)
                    return;
                if (p.Closed || p.LeavingArea || p.Paused || p.PlayerLife == 0
                    || p.Connection.LockstepClient || p.ProjectileEpoch != epoch
                    || p.ActionInterruptionGeneration != interruption)
                {
                    ClearHoldGraceSlotLocked(p, cur, preserveChannelEnd: p.Paused);
                    return;
                }
                cur.Scheduled = false;
                cur.InFlight = true;
            }
            await DrainHoldGraceAsync(p, cur, gen, epoch, interruption);
        });
    }

    static async Task DrainHoldGraceAsync(Player p, HoldGraceState cur, int gen, int epoch, int interruption)
    {
        void PreserveRemainingChannelEnds(
            ReadOnlySpan<HeldInput> items, int start)
        {
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0
                || p.Connection.LockstepClient
                || p.ProjectileEpoch != epoch || p.ActionInterruptionGeneration != interruption)
                return;
            bool preserved = false;
            lock (cur.Sync)
            {
                if (cur.Epoch != epoch || cur.InterruptionGeneration != interruption)
                    return;
                if (!p.Paused && cur.Generation == gen) return;
                bool hasChannelEnd = false;
                for (int i = start; i < items.Length; i++)
                {
                    if (items[i].Id == InstanceProtocol.ChannelEndId)
                    {
                        hasChannelEnd = true;
                        break;
                    }
                }
                if (!hasChannelEnd) return;
                var newer = cur.Pending.Count > 0 ? cur.Pending.ToArray() : [];
                cur.Pending.Clear();
                for (int i = start; i < items.Length; i++)
                {
                    if (items[i].Id != InstanceProtocol.ChannelEndId) continue;
                    EnqueueHoldGraceLocked(p, cur, items[i]);
                    preserved = true;
                }
                for (int ni = 0; ni < newer.Length; ni++)
                    EnqueueHoldGraceLocked(p, cur, newer[ni]);
            }
            if (preserved && !p.Paused)
                ResumeHoldGraceChannelEnds(p);
        }
        try
        {
            while (true)
            {
                if (p.Closed || p.LeavingArea || p.Paused || p.PlayerLife == 0
                    || p.Connection.LockstepClient || p.ProjectileEpoch != epoch
                    || p.ActionInterruptionGeneration != interruption)
                    return;
                HeldInput[] batch;
                lock (cur.Sync)
                {
                    if (cur.Generation != gen) return;
                    batch = cur.Pending.ToArray();
                    cur.Pending.Clear();
                }
                if (batch.Length == 0) return;
                if (VaalCycloneHolds(p, AreaTime(p))) return;
                if (PlayerActionBlocked(p, p.ClockAt(0), AreaTime(p)))
                {
                    double again = HoldEndsWithin(p, HoldEndGraceSeconds);
                    if (again > 0)
                    {
                        bool shouldReturn = false;
                        int? replayGen = null;
                        lock (cur.Sync)
                        {
                            if (cur.Generation != gen || cur.Epoch != epoch
                                || cur.InterruptionGeneration != interruption)
                                return;
                            if (cur.Retries < MaxHoldGraceDefers)
                            {
                                var newer = cur.Pending.Count > 0 ? cur.Pending.ToArray() : [];
                                cur.Pending.Clear();
                                int nextRetry = cur.Retries + 1;
                                for (int ri = 0; ri < batch.Length; ri++)
                                    EnqueueHoldGraceLocked(p, cur, batch[ri]);
                                for (int ni = 0; ni < newer.Length; ni++)
                                    EnqueueHoldGraceLocked(p, cur, newer[ni]);
                                replayGen = ReserveHoldGraceReplayLocked(cur, nextRetry);
                                shouldReturn = true;
                            }
                        }
                        if (shouldReturn)
                        {
                            if (replayGen is int rgen)
                                DispatchHoldGraceReplay(p, cur, epoch, interruption, again, rgen);
                            return;
                        }
                    }
                    // Scan backward to the last non-follow-up so a trailing aim/release/retarget doesn't drop a Move.
                    for (int k = batch.Length - 1; k >= 0; k--)
                    {
                        if (IsHoldGraceFollowUp(batch[k].Id)) continue;
                        p.HeldMove = batch[k].Id == InstanceProtocol.UseSkillAtLocationId
                            && InstanceProtocol.ReadUseSkillAtLocation(batch[k].Bytes) is var deferredHeld
                            && SkillsFor(p).ActionName(deferredHeld.SkillId) == "Move" ? deferredHeld : null;
                        break;
                    }
                    // If the player had an older channel active before the hold, pressed Move, then released the
                    // channel,
                    // still dispatch any ChannelEndId so the running channel is never left stuck.
                    for (int k = 0; k < batch.Length; k++)
                    {
                        if (batch[k].Id != InstanceProtocol.ChannelEndId) continue;
                        bool genValid;
                        lock (cur.Sync) genValid = cur.Generation == gen;
                        if (!genValid || p.Closed || p.LeavingArea || p.Paused || p.PlayerLife == 0
                            || p.Connection.LockstepClient || p.ProjectileEpoch != epoch
                            || p.ActionInterruptionGeneration != interruption)
                        {
                            PreserveRemainingChannelEnds(batch, k);
                            return;
                        }
                        await OnClientMessagesCore([(batch[k].Id, batch[k].Bytes)], [], p, batch[k].ReadAt,
                            batch[k].WalkedUp, MaxHoldGraceDefers, replayed: true, bufferedWhirl: batch[k].Whirl);
                        lock (cur.Sync) genValid = cur.Generation == gen;
                        if (!genValid || p.Closed || p.LeavingArea || p.Paused || p.PlayerLife == 0
                            || p.Connection.LockstepClient || p.ProjectileEpoch != epoch
                            || p.ActionInterruptionGeneration != interruption)
                        {
                            PreserveRemainingChannelEnds(batch, k + 1);
                            return;
                        }
                    }
                    bool hasMore;
                    lock (cur.Sync) hasMore = cur.Pending.Count > 0;
                    if (!hasMore) return;
                    continue;
                }
                for (int qi = 0; qi < batch.Length; qi++)
                {
                    bool genValid;
                    lock (cur.Sync) genValid = cur.Generation == gen;
                    if (!genValid || p.Closed || p.LeavingArea || p.Paused || p.PlayerLife == 0
                        || p.Connection.LockstepClient || p.ProjectileEpoch != epoch
                        || p.ActionInterruptionGeneration != interruption)
                    {
                        PreserveRemainingChannelEnds(batch, qi);
                        return;
                    }
                    double reLeft = HoldEndsWithin(p, HoldEndGraceSeconds);
                    if (reLeft > 0)
                    {
                        HeldInput[] newer = [];
                        bool shouldReturn = false;
                        int? replayGen = null;
                        lock (cur.Sync)
                        {
                            if (cur.Generation != gen || cur.Epoch != epoch
                                || cur.InterruptionGeneration != interruption)
                                return;
                            if (cur.Retries < MaxHoldGraceDefers)
                            {
                                newer = cur.Pending.Count > 0 ? cur.Pending.ToArray() : [];
                                cur.Pending.Clear();
                                int nextRetry = cur.Retries + 1;
                                for (int ri = qi; ri < batch.Length; ri++)
                                    EnqueueHoldGraceLocked(p, cur, batch[ri]);
                                for (int ni = 0; ni < newer.Length; ni++)
                                    EnqueueHoldGraceLocked(p, cur, newer[ni]);
                                replayGen = ReserveHoldGraceReplayLocked(cur, nextRetry);
                                shouldReturn = true;
                            }
                        }
                        if (shouldReturn)
                        {
                            if (HasNonChannelAction(batch.AsSpan(qi)) || HasNonChannelAction(newer))
                                p.HeldMove = null;
                            if (replayGen is int rgen)
                                DispatchHoldGraceReplay(p, cur, epoch, interruption, reLeft, rgen);
                            return;
                        }
                    }
                    var item = batch[qi];
                    await OnClientMessagesCore([(item.Id, item.Bytes)], [], p, item.ReadAt, item.WalkedUp,
                        MaxHoldGraceDefers, replayed: true, bufferedWhirl: item.Whirl);
                    lock (cur.Sync) genValid = cur.Generation == gen;
                    if (!genValid || p.Closed || p.LeavingArea || p.Paused || p.PlayerLife == 0
                        || p.Connection.LockstepClient || p.ProjectileEpoch != epoch
                        || p.ActionInterruptionGeneration != interruption)
                    {
                        PreserveRemainingChannelEnds(batch, qi + 1);
                        return;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            int? replayGen = null;
            lock (cur.Sync)
            {
                if (cur.Generation == gen && cur.Epoch == epoch
                    && cur.InterruptionGeneration == interruption)
                {
                    cur.InFlight = false;
                    if (!cur.Scheduled)
                    {
                        if (!p.Paused && !p.Closed && !p.LeavingArea && p.PlayerLife > 0
                            && !p.Connection.LockstepClient
                            && p.ProjectileEpoch == epoch
                            && p.ActionInterruptionGeneration == interruption
                            && cur.Pending.Count > 0)
                            replayGen = ReserveHoldGraceReplayLocked(cur, 0);
                        else
                            ClearHoldGraceSlotLocked(p, cur, preserveChannelEnd: p.Paused);
                    }
                }
            }
            if (replayGen is int rgen)
                DispatchHoldGraceReplay(p, cur, epoch, interruption, 0, rgen);
        }
    }

    public static Task OnClientMessages(IReadOnlyList<(ushort Id, byte[] Bytes)> messages, byte[] unknown,
        Player player, long readAt = 0, bool walkedUp = false) =>
        OnClientMessagesCore(messages, unknown, player, readAt, walkedUp, holdGraceRetries: 0);

    static async Task OnClientMessagesCore(IReadOnlyList<(ushort Id, byte[] Bytes)> messages, byte[] unknown,
        Player player, long readAt, bool walkedUp, int holdGraceRetries, bool replayed = false,
        WhirlingBladesInput? bufferedWhirl = null)
    {
        // Replaying after a hold starts the use now, but the aim still belongs to the original socket read.
        long aimReadAt = readAt;
        if (replayed) readAt = 0;
        for (int msgIndex = 0; msgIndex < messages.Count; msgIndex++)
        {
            var (id, bytes) = messages[msgIndex];
            if (player.Closed) return;
            using var timing = player.Connection.Performance.Message(id);
            // One character snapshot for this message: its validation, payment and launch read the same stats instead of
            // rebuilding the whole character five or six times (2026-11-05: 154 builds/s cost a full core).
            using var stats = new PlayerStatScope(player);
            // Temporary lag instrumentation (remove with the investigation): which phase of a cast message takes its time.
            long useStarted = Stopwatch.GetTimestamp(), phaseAt = useStarted, useCpuStarted = ConnectionPerformance.LagProbe ? ThreadCpuMilliseconds() : 0;
            List<string>? phases = ConnectionPerformance.LagProbe ? [] : null;
            void Mark(string name)
            {
                if (phases is null) return;
                long now = Stopwatch.GetTimestamp();
                phases.Add($"{name}={Stopwatch.GetElapsedTime(phaseAt, now).TotalMilliseconds:0}");
                phaseAt = now;
            }
            // A terminal Hardcore owner may only leave for character selection or log in.
            if (HardcoreProgressBlocked(player) && id is not (InstanceProtocol.ExitToCharacterSelectId or InstanceProtocol.ExitToLoginId)
                && !(Volatile.Read(ref player.PendingCharacterSelectExit) && id == InstanceTransfer.LeaveAreaAckId)) continue;
            // While an area change is in flight (0x2b4 sent, pre-generating the destination before 0x27), ignore
            // gameplay, inventory and interaction packets; only transfer acknowledgement, exit and pause control run.
            if (player.LeavingArea && id is not (InstanceTransfer.LeaveAreaAckId or InstanceProtocol.ExitToCharacterSelectId
                or InstanceProtocol.ExitToLoginId or InstancePause.RequestId)) continue;
            // 0x194 asks the client for a non-empty AFK reply. Settle a probe before command hooks can change chat presence,
            // even when a predictive packet established the network mode after the probe went out.
            if (id == InstanceItems.CommandId && Volatile.Read(ref player.Connection.LockstepProbeSentAt) is > 0 and var probeSent
                && (readAt == 0 || readAt >= probeSent)
                && InstanceItems.ReadCommand(bytes) is { Id: InstanceItems.AfkCommand, Argument.Length: > 0 })
            {
                AnswerLockstepProbe(player, readAt);
                continue;
            }
            // Let ClientMessage intercept chat and slash commands before ChatModule consumes 0x0015 at ModuleRank.
            if (!replayed && id == InstanceChat.ChatId && GameEvents.ClientMessage.Any
                && await GameEvents.AnyClientMessage(player, InstanceChat.ReadChat(bytes)))
                continue;
            // A mod may take the message (Program.Mods.cs): then the Gateway's own handler below does not run.
            if (!replayed && GameEvents.WantsPacket(id) && await GameEvents.AnyPacket(player, id, bytes)) continue;
            // Immediate transfer ingress cuts the old epoch off instead of replaying overdue old-world damage.
            // Movement/combat handlers also advance atomically inside their mutation boundaries.
            bool transferIngress = id is InstanceTransfer.ChooseInstanceId or InstanceTransfer.LeaveAreaAckId
                or InstanceWaypoints.TravelId or InstanceWaypoints.VisitHideoutId or InstanceWaypoints.VisitGuildHideoutId
                or InstanceWaypoints.VisitDelveHubId or InstanceWaypoints.VisitMenagerieId or InstanceWaypoints.VisitSanctumId
                or InstanceWaypoints.VisitKingsmarchId or InstanceWaypoints.VisitHeistHubId or InstanceWaypoints.VisitChayulaHubId
                or InstanceHideouts.SelectId
                || id == InstanceProtocol.ResurrectId && InstanceProtocol.ReadResurrectInTown(bytes)
                || id == InstanceItems.CommandId && InstanceItems.ReadCommand(bytes).Id is InstanceItems.WarpToHideoutCommand
                    or InstanceItems.WarpToGuildHideoutCommand or InstanceItems.WarpToMenagerieCommand
                    or InstanceItems.WarpToDelveHubCommand or InstanceItems.WarpToSanctumCommand
                    or InstanceItems.WarpToKingsmarchCommand or InstanceItems.WarpToHeistHubCommand
                    or InstanceItems.WarpToBrequelHubCommand;
            // Projectiles advance on their own 30 Hz pump. Advancing them again before every input message made a
            // Kinetic Blast burst's backlog of contacts (and the kills and loot they enqueue) run inside the input
            // handler: 0x0025 took 100-200 ms and the input queue reached 7 s (2026-11-05). Handlers that need a
            // current simulation use ProjectileMutation, which advances under the same locks.
            // The client's answer to 0x2b4 (0x14214efe0): it is ready to leave, so prepare the destination area and move
            // it off the inbox handler so 0x1b ticks keep getting answered while "Entering <area>" is displayed.
            if (id == InstanceTransfer.LeaveAreaAckId)
            {
                if (Volatile.Read(ref player.PendingCharacterSelectExit))
                {
                    await FinishCharacterSelectExit(player);
                    return;
                }
                if (player.PendingTransfer is { } leaving) _ = AreaFrames.Start(() => RunTransfer(player, leaving));
                continue;
            }
            if (id is InstanceProtocol.UseSkillAtLocationId or InstanceTransfer.UseSkillOnObjectId)
                await WalkOffNpcList(player);
            if (!replayed && !player.Connection.LockstepClient
                && id is InstanceProtocol.ChannelEndId or InstanceProtocol.RetargetActionId
                && HoldGraceStates.TryGetValue(player, out var channelSlot))
            {
                bool handled = false;
                int epoch = 0, interruption = 0;
                int? drainGen = null;
                lock (channelSlot.Sync)
                {
                    bool active = channelSlot.InFlight || channelSlot.Pending.Count > 0;
                    if (active)
                    {
                        epoch = channelSlot.Epoch;
                        interruption = channelSlot.InterruptionGeneration;
                        if (player.ProjectileEpoch == epoch && player.ActionInterruptionGeneration == interruption
                            && !player.Paused && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
                        {
                            EnqueueHoldGraceLocked(player, channelSlot, new(id, bytes, walkedUp, aimReadAt, null));
                            if (HoldEndsWithin(player, HoldEndGraceSeconds) <= 0 && !channelSlot.InFlight)
                            {
                                channelSlot.Scheduled = false;
                                drainGen = ++channelSlot.Generation;
                                channelSlot.InFlight = true;
                            }
                            handled = true;
                        }
                        else
                            ClearHoldGraceSlotLocked(player, channelSlot, preserveChannelEnd: player.Paused);
                    }
                }
                if (handled)
                {
                    if (drainGen is int gen)
                        await DrainHoldGraceAsync(player, channelSlot, gen, epoch, interruption);
                    continue;
                }
            }
            // Native TakeHit blocks predicted action starts too. Buffered normal actions must not restart the server's
            // movement/cast timeline during that same recovery. Flasks and instant skills retain their own paths.
            if (id is InstanceProtocol.UseSkillAtLocationId or InstanceTransfer.UseSkillOnObjectId or InstanceProtocol.ChannelUpdateId
                or InstanceProtocol.ChannelUpdateAltId)
            {
                // The client buffers a click from the last part of a hold and sends it as its own hold ends, which can be a
                // few ms before the server's. On localhost it arrives inside them: dropped, the client acts alone.
                // A paused world never reaches the hold's end, and the resume (C→S 0x1d4 0) queues behind this message.
                // Lockstep already gated admission in StartLockstepActions at frameStart.
                if (!player.Connection.LockstepClient)
                {
                    if (!player.Paused && player.PlayerLife > 0 && holdGraceRetries < MaxHoldGraceDefers
                        && HoldEndsWithin(player, HoldEndGraceSeconds) is > 0 and var left)
                    {
                        var slot = HoldGraceStates.GetOrCreateValue(player);
                        var held = MakeHeldInput(player, id, bytes, walkedUp, aimReadAt);
                        int epoch = player.ProjectileEpoch;
                        int interruption = player.ActionInterruptionGeneration;
                        int? replayGen = null;
                        lock (slot.Sync)
                        {
                            if (slot.Epoch != epoch || slot.InterruptionGeneration != interruption)
                            {
                                slot.Generation++;
                                slot.Pending.Clear();
                                slot.Scheduled = false;
                                slot.InFlight = false;
                                slot.Retries = 0;
                                slot.Epoch = epoch;
                                slot.InterruptionGeneration = interruption;
                            }
                            int nextRetry = Math.Max(slot.Retries, holdGraceRetries) + 1;
                            // Defer only hold-grace-subject action/channel messages so flasks, pause, exit, and chat
                            // run immediately.
                            EnqueueHoldGraceLocked(player, slot, held);
                            if (!slot.Scheduled && !slot.InFlight)
                                replayGen = ReserveHoldGraceReplayLocked(slot, nextRetry);
                        }
                        if (!IsHoldGraceFollowUp(id)) player.HeldMove = null;
                        if (replayGen is int rgen)
                            DispatchHoldGraceReplay(player, slot, epoch, interruption, left, rgen);
                        continue;
                    }
                    // Drain any previously deferred action messages in FIFO order before running the new live action.
                    if (holdGraceRetries == 0 && HoldGraceStates.TryGetValue(player, out var slotToDrain))
                    {
                        bool mayDrain;
                        lock (slotToDrain.Sync)
                            mayDrain = slotToDrain.InFlight || slotToDrain.Pending.Count > 0;
                        if (mayDrain)
                        {
                            var held = MakeHeldInput(player, id, bytes, walkedUp, aimReadAt);
                            bool handled = false;
                            int epoch = 0, interruption = 0;
                            int? drainGen = null;
                            lock (slotToDrain.Sync)
                            {
                                bool active = slotToDrain.InFlight || slotToDrain.Pending.Count > 0;
                                if (active)
                                {
                                    epoch = slotToDrain.Epoch;
                                    interruption = slotToDrain.InterruptionGeneration;
                                    if (player.ProjectileEpoch == epoch
                                        && player.ActionInterruptionGeneration == interruption
                                        && !player.Paused && !player.Closed && !player.LeavingArea
                                        && player.PlayerLife > 0)
                                    {
                                        EnqueueHoldGraceLocked(player, slotToDrain, held);
                                        if (!slotToDrain.InFlight)
                                        {
                                            slotToDrain.Scheduled = false;
                                            drainGen = ++slotToDrain.Generation;
                                            slotToDrain.InFlight = true;
                                        }
                                        handled = true;
                                    }
                                    else
                                        ClearHoldGraceSlotLocked(player, slotToDrain,
                                            preserveChannelEnd: player.Paused);
                                }
                            }
                            if (handled)
                            {
                                if (!IsHoldGraceFollowUp(id)) player.HeldMove = null;
                                if (drainGen is int gen)
                                    await DrainHoldGraceAsync(player, slotToDrain, gen, epoch, interruption);
                                continue;
                            }
                        }
                    }
                    else if (holdGraceRetries == 0)
                        ClearHoldGraceDeferral(player);
                }
                if (VaalCycloneHolds(player, AreaTime(player))) continue;
                if (PlayerActionBlocked(player, player.ClockAt(readAt), AreaTime(player)))
                {
                    // The client starts the newest click when it can again: the server walks it then (ReleaseHeldMove).
                    if (!IsHoldGraceFollowUp(id))
                        player.HeldMove = id == InstanceProtocol.UseSkillAtLocationId && InstanceProtocol.ReadUseSkillAtLocation(bytes) is var held
                            && SkillsFor(player).ActionName(held.SkillId) == "Move" ? held : null;
                    continue;
                }
                player.HeldMove = null;
            }
            if (id == InstanceProtocol.UseSkillAtLocationId) Mark("hold");
            if (id == InstanceProtocol.UseSkillAtLocationId)
            {
                try
                {
                // Echo the action so the client runs it (Move on a ground click); an attack gem is paced and may be movement
                // (below). The client starts the action itself and waits for this echo before sending the next one.
                var use = InstanceProtocol.ReadUseSkillAtLocation(bytes);
                double at = player.ClockAt(readAt);   // when the client applied the click, not when this handler runs
                Mark("read");
                if (use.SkillId == TutorialObjects.WashedUpSkillId)
                {
                    await WakeUpOnBeach(player, (use.X, use.Y), use.Slot, use.Flags, at);
                    continue;
                }
                // A gem skill cast at the ground (Fireball) stops the player where it stands; anything else (Move) walks there.
                var skills = SkillsFor(player);
                string? actionName = skills.ActionName(use.SkillId);
                if (actionName == "Move" && !player.Connection.LockstepClient && StaleBlinkMove(player, use, readAt))
                    continue;
                if (InTown(player) && actionName != "Move") continue;
                if (actionName != "Move")
                    await EndGracePeriod(player, action: true);
                Mark("grace");
                bool cast = skills.IsGemSkill(use.SkillId);
                var gem = cast ? GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId) : default;
                if (cast && gem.Name is null)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4}: unknown dynamic skill id (action not started)");
                    continue;
                }
                Mark("gem");
                if (cast && gem.Name is not null && !ProjectilePathAvailable(player, use.SkillId, gem.Effect)) continue;
                Mark("path");
                // A disabled gem's skill is not confirmed: the client animates the cast and sends the use anyway (it only reds
                // the gem), so without the 0x1ab the action does not run. No projectile, mana or cooldown either.
                if (cast && gem.Name is not null
                    && GemSkillInstanceDisabled(player, gem.Effect, use.SkillId) is { } disabled)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name}: {disabled} (disabled, action not started)");
                    // The client paid the cast before the server heard of it: the pool again gives the cost back.
                    await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (disabled skill, cost back)");
                    continue;
                }
                Mark("disabled");
                // The ordinary bow or wand shot owns its release after any approach to the ground aim.
                // Both bows and wands create their native Projectiles.dat object at the weapon's attack contact.
                if (use.SkillId == SkillCatalog.FirstSkillId
                    && OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) is { } ordinaryProjectile)
                {
                    if (player.Connection.LockstepClient)
                        await UseOrdinaryRangedAtGround(player, use, at, ordinaryProjectile);
                    else
                        _ = UseOrdinaryRangedAtGround(player, use, at, ordinaryProjectile);
                    continue;
                }
                Mark("ordinary");
                // An attack gem (Holy Strike, Ground Slam …) used on the ground with "Always Attack Without Moving" off: a
                // point beyond the weapon's reach is an attack-move (the client walks to it itself and sends no C→S 0x25
                // Move for that walk, so the server walks its own estimate after it), which costs no mana; a point within
                // reach is a swing at the ground that costs the skill's mana even when nothing stands there (live
                // 2026-10-26: standing and swinging with Holy Strike spent no mana, because every empty point was walked).
                // Before 2026-10-25 every use swung, which paid the cost at the click and echoed the server's stale
                // position, and the client snapped the player back onto it (live trace: up to 98 cells).
                // Projectile attacks take their own action range and clearance. A strike that makes projectiles on
                // contact still uses its melee reach. On an attack-move the projectile is released at the swing.
                // An attack thrown as a trap or mine is a throw, not a swing: it takes the throwing time and is paced by
                // the placement itself. Gated on the bow's attack time, every third held throw was ignored (live 2026-11-19:
                // Toxic Rain with Trap Support, throws 0.385 s apart against a 0.45 s attack).
                bool attack = cast && gem.Name is not null && SkillsFor(player).IsAttack(gem.Effect)
                    && PlacedKind(SupportedSkill(player, use.SkillId)) is { Trap: false, Mine: false };
                if (attack && (use.Flags & 1) == 0 && !skills.IsChannelled(gem.Effect)
                    && !IsTotemSkill(player, use.SkillId) && GroundAttackUsesWalkUp(player, gem.Effect))
                {
                    var here = player.Walk.Position(at);
                    var hand = AttackHandFor(player, use.SkillId, use.Slot);
                    var weapon = HandWeapon(player, hand);
                    var projectile = ProjectileApproach(player, use.SkillId, gem.Effect, weapon, use.Slot);
                    var skillStats = SupportedSkill(player, use.SkillId).Stats;
                    int range = projectile?.Range ?? ClassAttackReach(player, gem.Effect, skillStats, hand, targeted: false)
                        ?? HandMeleeSkillReach(player, gem.Effect, hand, use.Slot, skillStats, weapon);
                    int walkRange = Math.Max(range, 1) - 1;
                    var aim = (use.X, use.Y);
                    int tolerance = projectile.HasValue ? ProjectileGroundTolerance(player, gem.Effect, aim) : -1;
                    bool needsWalk = projectile is { } shot
                        ? !ClientPathfinder.InReach(here, aim, 0, walkRange, tolerance, player.Layout.Sight, shot.Precision)
                        : GroundAttackWalks(here, aim, skills.IsProjectile(gem.Effect) ? walkRange : range);
                    if (needsWalk)
                    {
                        int walkAction = 0;
                        double arrive = at;
                        // A predictive client's action walks up to the weapon's range less one of the aim and swings there
                        // by itself (07 §5), so the estimate stops there too and swings on arrival (SwingAtGroundOnArrival).
                        if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
                            CooldownForSkill(player, use.SkillId), false,
                            () =>
                            {
                                at = Math.Max(at, ProjectileWorldTime(player));
                                CancelMeleeRepeats(player, at);
                                walkAction = BumpPlayerAction(player);
                                if (player.Connection.LockstepClient) player.Walk.Order(use.X, use.Y, at);
                                else arrive = player.Walk.Approach(use.X, use.Y, walkRange, at, tolerance, projectile?.Precision ?? 1).At;
                                SetChannelSkill(player, 0, at);
                            },
                            out var approachTicket, reserve: false, requestedAt: at)) continue;
                        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, use.X, use.Y, use.SkillId, use.Slot, use.Flags),
                            $"0x01ab {gem.Name}: attack-move to ({use.X}, {use.Y}) from ({here.X}, {here.Y}) (t={at:0.000})",
                            still: () => approachTicket?.Current(player) ?? PlayerActionCurrent(player, walkAction));
                        // The client spends the attack skill's mana when it starts a use, even a use that only walks (probe
                        // 2026-10-26: 6 mana per attack time while attack-moving), and the server pays only for a swing: the
                        // pool gives the cost back, or the client's orb falls behind and its flasks are refused as "full".
                        // The client repeats this packet every frame while the button is held, so at most four a second.
                        if (AreaTime(player) - player.LastManaResyncAt >= 0.25)
                        {
                            player.LastManaResyncAt = AreaTime(player);
                            await SendPlayerMana(player,
                                $"0x01b1 player mana {player.PlayerMana} (attack-move, cost back)");
                        }
                        if (!player.Connection.LockstepClient)
                            _ = SwingAtGroundOnArrival(player, use, gem, walkAction, arrive, projectile.HasValue ? (walkRange, tolerance) : null);
                        continue;
                    }
                }
                Mark("attackmove");
                // An attack gem swings with the weapon's attack time, while the client keeps aiming it for as long as the
                // button is held. A use before the next attack is not a new action: it must not cancel the swing in progress
                // (its pending hit), pay its cost or get a 0x1ab (live 2026-10-25).
                bool leapSkill = attack && !IsTotemSkill(player, use.SkillId) && IsLeapSlam(player, gem.Effect);
                bool CheckAttackReady(out double seconds)
                {
                    if (!player.Connection.LockstepClient && IsWhirlingBlades(SkillsFor(player).EffectId(gem.Effect)))
                    {
                        var wbFrom = player.Walk.Position(Math.Max(at, ProjectileWorldTime(player)));
                        var wbLanding = MovementLanding(player, gem.Effect, wbFrom, (use.X, use.Y), use.SkillId,
                            use.Flags);
                        seconds = WhirlingBladesDuration(StartingAttackSeconds(player, use.SkillId, use.Slot), wbFrom,
                            wbLanding);
                        return AttackReadyAt(player, LockstepScheduledAt(player, AreaTime(player)), player.NextAttackAt,
                            seconds);
                    }
                    return AttackReady(player, use.SkillId, gem.Effect, gem.Level, out seconds, use.Slot);
                }
                if (attack && !leapSkill && !CheckAttackReady(out double attackSeconds))
                {
                    if (QueueChargeAfterBash(player, use.SkillId, ground: bytes)) continue;
                    ClearShieldChargeFollowUp(player, disable: false);
                    ResyncPredictiveBypassCharge(player, use.SkillId, gem.Effect);
                    Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name}: ignored, the previous attack is still running (attack time {attackSeconds:0.00} s) (t={AreaTime(player):0.000})");
                    continue;
                }
                if (cast && gem.Name is not null && IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
                {
                    if (!TryCommitDashUse(player, use.SkillId, gem.Effect, (use.X, use.Y), out var dashUse, at, flags: use.Flags))
                        continue;
                    await CastGemSkill(player, use.SkillId, dashUse!.From, (use.X, use.Y), sequence: use.Slot, dashReceipt: dashUse);
                    continue;
                }
                Mark("ready");
                int action = 0;
                (int px, int py) = (0, 0);
                CooldownUseTicket? cooldownUse = null;
                int chargeBonus = cast && gem.Name is not null ? ShieldChargeBonusPct(player, use.SkillId, gem.Effect) : 0;
                if (chargeBonus != 0 && !player.Connection.LockstepClient && (use.Flags & 1) == 0
                    && ChargeApproach(player, use.SkillId, (use.X, use.Y), at) is { } approach)
                {
                    _ = StartGroundSpellWalkUp(player, (use.X, use.Y), use.SkillId, use.Slot, use.Flags, approach, at);
                    continue;
                }
                // A lockstep client's forced stationary default attack swings where the player stands. Ordinary ground
                // attack walk-ups run through StartLockstepGroundAttack before reaching this handler.
                bool inPlace = cast || player.Connection.LockstepClient && use.SkillId == SkillCatalog.FirstSkillId;
                // Flicker Strike on the ground goes to the monster in range nearest to the point (FlickerStrike), and is
                // refused when none is; the server teleports the player, which the client does not.
                bool flicker = cast && gem.Name is not null && SkillsFor(player).ActionHash(gem.Effect) == FlickerStrike.Action;
                (uint Id, (int X, int Y) At, (int X, int Y) Landing)? flickerTo = null;
                var moveEffect = cast && gem.Name is not null && chargeBonus == 0 ? SkillsFor(player).EffectId(gem.Effect) : null;
                bool ambush = moveEffect == AmbushEffect;
                bool ravenous = moveEffect == RavenousEffect;
                bool detonateDead = cast && gem.Name is not null && chargeBonus == 0
                    && NeedsDetonateDeadCorpseAdmission(player, use.SkillId, gem.Effect);
                bool illusoryWarp = moveEffect == IllusoryWarpEffect;
                AmbushTarget? ambushTarget = null;
                // A trap, mine or totem owns its travel. Leave the throw aim intact for the placement pipeline.
                bool landsAtAim = moveEffect is not null && LandsAtAim(player, gem.Effect)
                    && PlayerCastsTravelSkill(SupportedSkill(player, use.SkillId));
                bool flameDash = landsAtAim && IsFlameDashEffect(moveEffect);
                bool resolvedTravel = flameDash || moveEffect == MistyReflectionEffect;
                (int X, int Y)? travelTo = null;
                LeapSlam.Use? leap = null;
                bool movedByCast = false;
                double dashMoveDelay = 0;
                double delayActionAt = 0;
                (int X, int Y) moveLanding = default;
                void StartAction()
                {
                    bool lockstep = player.Connection.LockstepClient;
                    double actionAt = lockstep && player.Connection.LockstepFrame is { } frame ? frame.Start
                        : Math.Max(at, player.ProjectileRuntime?.Runtime.Now / 120000d ?? 0);
                    delayActionAt = actionAt;
                    bool movingChannelCast = cast && gem.Name is not null && IsMovingChannel(player, gem.Effect);
                    at = Math.Max(at, player.ProjectileRuntime?.Runtime.Now / 120000d ?? 0);
                    // A held Move replaces the previous path. Check its outstanding steps before
                    // the new start cell can be sampled inside a moving monster.
                    if (lockstep || (actionName == "Move" && IsMonsterRunner(player) && player.Walk.ArrivesAt > player.WalkersSteppedTo))
                        StepWalkers(player, actionAt);
                    AdvanceShieldChargeForUse(player, actionAt, attack);
                    bool canContinueChargeMove = actionName == "Move" && chargeBonus == 0
                        && CanContinueShieldChargeMoveCancel(player);
                    if (chargeBonus == 0) EndShieldChargeIfInterrupted(player, isMove: actionName == "Move");
                    CancelMeleeRepeats(player, at);
                    int previousAction = Volatile.Read(ref player.ActionCount);
                    action = BumpPlayerAction(player);
                    if (canContinueChargeMove)
                        MarkShieldChargeMoveCancel(player, previousAction, action);
                    // Predictive starts a Move at input time. A queued order must see the bodies at
                    // that same time, or it can route around the opposite side of an approaching pack.
                    (px, py) = inPlace ? player.Walk.Position(actionAt)
                        : !lockstep && actionName == "Move" ? player.Walk.Order(use.X, use.Y, actionAt, player.BlockersAt(actionAt))
                        : player.Walk.Order(use.X, use.Y, actionAt);
                    // A predictive moving channel (Cyclone) starts its own walk in SkillCastPipeline; a lockstep one stops
                    // the walk in progress first, and its own path starts a frame later (RepathLockstepCyclone).
                    if (inPlace && chargeBonus == 0)
                    {
                        // A default swing stops the walk at the frame that actually carries its start below.
                        if (lockstep && cast) player.Walk.Cancel(actionAt);
                        else if (!lockstep && !movingChannelCast) player.Walk.Order(px, py, at);
                        if (cast) player.Walk.Face((px, py), (use.X, use.Y));
                    }
                    // Readiness and reservation precede movement: a raw early Dash cannot teleport anyway. Shield Charge walks
                    // there at its own speed instead (ShieldCharge.cs). Flicker Strike commits its server teleport atomically
                    // with its 0x01ab/0x01b7 send gate below so an unacknowledged use never desyncs player.Walk.
                    if (leap is not null) { CommitLeapSlam(player, leap); movedByCast = leap.Landing != leap.From; }
                    else if (flicker && flickerTo is { } to) { movedByCast = to.Landing != (px, py); }
                    else if (resolvedTravel && travelTo is { } fd)
                    {
                        // A Flame Dash that plays its start-up moves at its contact (FlameDashMoveDelay).
                        dashMoveDelay = flameDash ? FlameDashMoveDelay(player, use.SkillId, gem.Effect, use.Slot, actionAt, action) : 0;
                        if (dashMoveDelay > 0)
                        {
                            int moving = action;
                            AfterSeconds(player, dashMoveDelay, () =>
                            {
                                if (PlayerActionCurrent(player, moving)) player.Walk.TeleportForSkill(fd.X, fd.Y, AreaTime(player));
                            });
                        }
                        else player.Walk.TeleportForSkill(fd.X, fd.Y, lockstep ? actionAt : at);
                        if (cast) player.Walk.Face((px, py), (use.X, use.Y));
                        moveLanding = fd;
                        movedByCast = fd != (px, py);
                    }
                    else if (landsAtAim && !IsDashMovementEffect(moveEffect))
                    {
                        var landing = MovementLanding(player, gem.Effect, (px, py), (use.X, use.Y), use.SkillId, use.Flags);
                        player.Walk.TeleportForSkill(landing.X, landing.Y, lockstep ? actionAt : at);
                        moveLanding = landing;
                        movedByCast = landing != (px, py);
                    }
                    SetChannelSkill(player, cast ? use.SkillId : (ushort)0, actionAt);
                    player.ChannelSkillSequence = use.Slot;
                }
                // With no monster in range, Flicker Strike is not used: no cost, cooldown use or charge.
                bool noFlickerTarget = false;
                (int X, int Y)? flickerFrom = null;
                bool FlickerAdmit()
                {
                    // Lockstep samples the action frame's start for admission, stand capture, Walk.Cancel and the 0x01b7
                    // send gate: ProjectileWorldTime can already be inside a later frame and choose a different cell.
                    double t = LockstepFrameStartOr(player, ProjectileWorldTime(player));
                    // Predictive PlayerWalk runs on ClockAt (Move / ApplyMovementSpeed); match that clock for the
                    // player's cell while querying monster positions on AreaTime (swingAt stays clamped to AreaTime).
                    double walkAt = player.Connection.LockstepClient ? t : Math.Max(at, t);
                    var playerAt = player.Walk.Position(walkAt);
                    flickerFrom = playerAt;
                    flickerTo = FlickerDestination(player, gem.Effect, use.SkillId, playerAt, (use.X, use.Y), 0, t);
                    noFlickerTarget = flickerTo is null;
                    return !noFlickerTarget;
                }
                bool AmbushAdmit()
                {
                    double now = ProjectileWorldTime(player);
                    ambushTarget = FindAmbushTarget(player, gem.Effect, 0, (use.X, use.Y), now);
                    return ambushTarget is not null && CanPaySkillCost(player, use.SkillId);
                }
                if (leapSkill)
                {
                    if (!TryBeginAttackUse(player, use.SkillId, gem.Effect, at,
                        acceptedAt => { at = acceptedAt; StartAction(); }, out cooldownUse,
                        acceptedAt => (leap = PlanLeapSlam(player, use.SkillId, gem.Effect, (use.X, use.Y),
                            acceptedAt, use.Slot)) is not null,
                        use.Slot, out var beforeLeap))
                    {
                        await ReconcileRejectedPredictiveLeap(player, gem.Effect, use.Slot, beforeLeap);
                        continue;
                    }
                }
                else if (resolvedTravel)
                {
                    if (!TryBeginResolvedTravelUse(player, use.SkillId, gem.Effect, use.Flags, at, _ => (use.X, use.Y),
                        (acceptedAt, _, _, landing) => { at = acceptedAt; travelTo = landing; StartAction(); }, out cooldownUse))
                        continue;
                }
                else if (cast && gem.Name is not null)
                {
                    if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
                        CooldownForSkill(player, use.SkillId),
                        false, StartAction, out cooldownUse, reserve: !ambush, requestedAt: at,
                        admit: flicker ? FlickerAdmit : ambush ? AmbushAdmit
                            : ravenous ? () => FindRavenousCorpseLocked(player, (use.X, use.Y), 0) is not null
                            : detonateDead ? () =>
                            {
                                double t = ProjectileWorldTime(player);
                                return DetonateDeadCorpseInReachLocked(player, use.SkillId, gem.Effect,
                                    player.Walk.Position(t), (use.X, use.Y), 0, t);
                            }
                            : illusoryWarp ? () => IllusoryWarpLanding(player, player.Walk.Position(ProjectileWorldTime(player)),
                                (use.X, use.Y)) is not null
                            : IsWhirlingBlades(moveEffect) ? () =>
                            {
                                double t = ProjectileWorldTime(player);
                                double walkAt = player.Connection.LockstepClient ? t : Math.Max(at, t);
                                return WhirlingBladesStarts(player, use.SkillId, use.Slot, gem.Effect,
                                    player.Walk.Position(walkAt), (use.X, use.Y), atObject: false);
                            }
                            : null))
                    {
                        ResyncPredictiveBypassCharge(player, use.SkillId, gem.Effect);
                        if (noFlickerTarget) await FlickerRefused(player, gem.Name, flickerFrom);
                        else if (ambush) await SendPlayerMana(player, "Ambush: skill refused, cost back");
                        else if (ravenous) await SendPlayerMana(player, "Ravenous: skill refused, cost back");
                        else if (detonateDead) await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
                        else if (illusoryWarp) await SendPlayerMana(player, "Illusory Warp: skill refused, cost back");
                        continue;
                    }
                }
                else
                {
                    using (ProjectileMutation(player))
                    {
                        if (PlayerActionBlocked(player, at, AreaTime(player))) continue;
                        StartAction();
                        // A lockstep client's default attack at the ground is a swing where it stands (inPlace), which takes
                        // the attack time: the next use waits for it, as after a swing at a monster (Attack).
                        if (inPlace && !cast && use.SkillId == SkillCatalog.FirstSkillId)
                        {
                            var hand = DefaultAttackHand(player, use.Slot);
                            var weapon = HandWeapon(player, hand);
                            if (weapon.Melee) ConsumeAmbush(player, weapon, null);
                            player.NextAttackAt = AttackTiming.After(LockstepScheduledAt(player, at), player.NextAttackAt,
                                Math.Max(TickSeconds, DefaultAttackSeconds(player, hand, CharacterPlayerStats(player)) / PlayerActionFactor(player)));
                        }
                    }
                }
                Mark("begin");
                bool projectileRuntime = cast && gem.Name is not null && (UsesProjectileRuntime(gem.Effect) || leapSkill || chargeBonus != 0);
                // Clamp predictive ground-attack swingAt to AreaTime so wall-clock ClockAt ahead of lagged area frames
                // never schedules hits or NextAttackAt into the future (stalling follow-up attacks).
                double? swingAt = attack || player.Connection.LockstepClient
                    ? LockstepScheduledAt(player, leap?.At ?? Math.Min(at, AreaTime(player))) : null;
                Action? startCharge = null;
                Task<bool>? castTask = projectileRuntime ? CastGemSkillWithAdmission(player,
                    chargeBonus != 0 ? start => startCharge = start : null, use.SkillId,
                    (px, py), (use.X, use.Y), sequence: use.Slot, actionToken: cooldownUse?.ActionToken ?? action, cooldownUse: cooldownUse,
                    swingAt: swingAt, leap: leap, movedByCast: movedByCast) : null;
                if (chargeBonus != 0 && !await castTask!) continue;
                if (castTask is { IsCompletedSuccessfully: true, Result: false }) continue;
                Mark("cast");
                bool acknowledged = false;
                bool predictedMovement = cast
                    && PredictsMovementAction(player, SkillsFor(player).EffectId(gem.Effect), use.Slot,
                        shieldCharge: chargeBonus != 0);
                Func<Task> echo = async () =>
                {
                    // Both lockstep players and observers can discard a raw out-of-range leap
                    // (live 2026-12-01, 128 cells). Use the client's variant-specific aim clamp.
                    byte[] StartRecord()
                    {
                        var (aimX, aimY) = leapSkill ? LeapSlam.Target((px, py), (use.X, use.Y),
                            SkillsFor(player).BehaviourVariation(gem.Effect)) : (use.X, use.Y);
                        return InstanceProtocol.ActionStarted(player.Id, px, py, aimX, aimY, use.SkillId, use.Slot, use.Flags);
                    }
                    string echoPrefix = predictedMovement
                        ? $"0x01ac predicted {gem.Name} acknowledged"
                        : "0x01ab action started";
                    string echoSuffix = cast
                        ? " (gem skill cast)"
                        : $", walk ends at {player.Walk.Destination} in {player.Walk.ArrivesAt - at:0.00} s";
                    string echoLog = $"{echoPrefix} {use} at ({px}, {py}){echoSuffix} (t={at:0.000})";
                    bool EchoStill() => acknowledged = cast
                        ? SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                            () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action))
                        : (cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action));
                    // A walked-up spell's cast: the client's action has run since its walk-up's 0x1ab (StartGroundSpellWalkUp).
                    if (walkedUp)
                    {
                        if (EchoStill())
                            Interlocked.Exchange(ref startCharge, null)?.Invoke();
                    }
                    else if (predictedMovement)
                        await Send(player, [], echoLog, still: EchoStill, atGate: () =>
                        {
                            Interlocked.Exchange(ref startCharge, null)?.Invoke();
                            byte[] reply = [.. StartRecord(), .. cast ? InstanceProtocol.ActionEnded(player.Id) : []];
                            return LeapSlamAcknowledgement(player, reply);
                        });
                    else
                        await SendWorldRecords(player, player.Id, () =>
                        {
                            Interlocked.Exchange(ref startCharge, null)?.Invoke();
                            if (player.Connection.LockstepClient && !cast && inPlace)
                            {
                                if (StopLockstepDefaultAttack(player, action, delayActionAt) is not { } stop) return null;
                                (px, py) = stop.From;
                            }
                            var started = StartRecord();
                            if (flicker && flickerTo is { } to)
                            {
                                using (ProjectileMutation(player, phase: "send"))
                                {
                                    double t = ProjectileWorldTime(player);
                                    double walkAt = player.Connection.LockstepClient ? delayActionAt : Math.Max(at, t);
                                    player.Walk.TeleportForSkill(to.Landing.X, to.Landing.Y, walkAt);
                                    player.Walk.Face(to.Landing, to.At);
                                }
                                return [started, InstanceProtocol.ActionEnded(player.Id),
                                    InstanceProtocol.Teleport(player.Id, to.Landing.X, to.Landing.Y, worldZ: InstanceProtocol.FollowTerrainZ)];
                            }
                            return cast ? [started, InstanceProtocol.ActionEnded(player.Id)] : [started];
                        }, echoLog, still: EchoStill);
                    if (acknowledged) await SendNativeCooldownRefresh(player);
                    else
                    {
                        if (ChargeSessions.TryGetValue(player, out var charges)) charges.ReleasePresentation();
                        if (ServerTrace.Latency)
                            Console.WriteLine($"[gateway] {player.Connection.Remote} action echo refused 0x{use.SkillId:x4}:"
                                + $" ActionCount={player.ActionCount} action={action} life={player.PlayerLife} closed={player.Closed}");
                    }
                };
                // The action acknowledgement is sent here and not queued behind the projectile presentation: it is a
                // state reply that the client needs within this use, and the queue's own records (creates, moves, bursts)
                // took long enough that the next click had already started a new action, so the echo was refused as stale
                // and the client never ran the action (live 2026-11-17: 51 of 59 Kinetic Blast casts, no casting animation).
                await echo();
                Mark("echo");
                if (acknowledged && (leap is not null || flameDash && travelTo is not null))
                    StartMovementSkillDelay(player, use.Slot, delayActionAt,
                        MovementSkillUseSeconds(player, use.SkillId, gem.Effect, use.Slot, leap is not null),
                        cooldownUse?.ActionToken ?? action);
                if (chargeBonus != 0 && !acknowledged) continue;
                if (!projectileRuntime && !acknowledged) continue;
                if (!cast && inPlace && use.SkillId == SkillCatalog.FirstSkillId)
                    TriggerStormCascade(player, (use.X, use.Y));
                if (!cast && HasOpenInteraction(player) && SkillsFor(player).ActionName(use.SkillId) == "Move")
                    await CloseInteractionsIfMovingAway(player, (use.X, use.Y), at);
                if (cooldownUse?.Current(player) == false) continue;
                if (flickerTo is { } flickerDestination)
                    await FlickerArt(player, gem.Gem, (px, py), flickerDestination.Landing);
                if (flicker) await GrantFlickerSpeed(player, use.SkillId);
                if (flameDash && movedByCast)
                {
                    var (fromX, fromY, to, dashSkill, dashEffect, dashSequence, dashAction) =
                        (px, py, moveLanding, use.SkillId, gem.Effect, use.Slot, action);
                    async Task Burn()
                    {
                        await SendWorldRecord(player, player.Id,
                            FlameDashGroundSegment(player, dashSkill, dashEffect, dashSequence, (fromX, fromY), to),
                            $"0x02c8 Flame Dash burning ground ({fromX}, {fromY}) -> ({to.X}, {to.Y})");
                        PlaceFlameDashGround(player, (fromX, fromY), to, dashSkill, dashEffect, AreaTime(player));
                    }
                    if (dashMoveDelay > 0)
                        AfterAsPlayer(player, dashMoveDelay, async p => { if (PlayerActionCurrent(p, dashAction)) await Burn(); });
                    else await Burn();
                }
                // Use the server-approved endpoint for movement contacts and ground effects.
                var (strikeFrom, strikeAt) = flickerTo is { } struck ? (struck.Landing, struck.At)
                    : flameDash || IsWhirlingBlades(moveEffect) ? ((px, py), moveLanding)
                    : ((px, py), (use.X, use.Y));
                if (cast && !projectileRuntime && (!flameDash || movedByCast)) _ = CastGemSkill(player, use.SkillId, strikeFrom, strikeAt, targetId: flickerTo?.Id ?? ambushTarget?.Id ?? 0, sequence: use.Slot,
                    actionToken: cooldownUse?.ActionToken ?? action, cooldownUse: cooldownUse, swingAt: swingAt, movedByCast: movedByCast);
                // Reconcile the skills that use the immediate landing estimate once their action has finished.
                if (leap is { } jump)
                    ResyncAfter(player,
                        Math.Max(0, jump.At + jump.Timing.End - AreaTime(player)), gem.Name!);
                else if (landsAtAim && gem.Name is not null)
                    ResyncAfter(player, MovementSeconds(player, gem.Effect, gem.Level, use.SkillId), gem.Name);
                if (!PlayerActionCurrent(player, action)) continue;
                if (MoveMode == "teleport")
                    await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, use.X, use.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                        $"0x01b7 teleport to ({use.X}, {use.Y})", still: () => PlayerActionCurrent(player, action));
                else if (MoveMode == "move")
                {
                    await SendWorldRecord(player, player.Id, InstanceProtocol.MoveTo(player.Id, use.X, use.Y, MoveSpeed),
                        $"0x01ba move to ({use.X}, {use.Y}) speed {MoveSpeed}", still: () => PlayerActionCurrent(player, action));
                }
                }
                finally
                {
                    Mark("tail");
                    double useTotal = Stopwatch.GetElapsedTime(useStarted).TotalMilliseconds;
                    if (phases is not null && useTotal > 40)
                        Console.WriteLine($"[slow-use] {player.Connection.Remote} total={useTotal:0} cpu={(ThreadCpuMilliseconds() - useCpuStarted):0}"
                            + $" {string.Join(" ", phases)}");
                }
            }
            else if (InstanceProtocol.IsLockstepRequest(id))
            {
                // The client chose lockstep (07 §6): it is served as it asks. Only accepted requests are timed, after
                // the handler decides whether they were ignored/rejected.
                bool accepted = ApplyLockstepRequest(player, id, bytes, out var terminal);
                if (accepted && ConnectionPerformance.TraceLockstep)
                    player.Connection.Performance.LockstepRequest(readAt, id);
                if (!terminal.IsCompletedSuccessfully) await terminal;
                if (id == InstanceProtocol.LockstepMoveUpdateId && !HeldLockstepAimedChannel(player))
                    await AimLockstepChannel(player);
            }
            else if (id == InstancePause.RequestId)
                await SetPaused(player, InstancePause.ReadRequest(bytes));
            else if (id == InstanceWaypoints.LabyrinthChosenId && bytes.Length >= InstanceWaypoints.LabyrinthChosenLength)
                await ChooseLabyrinth(player, bytes[2]);
            else if (id == InstanceWaypoints.AscendancyChosenId && bytes.Length >= InstanceWaypoints.AscendancyChosenLength)
                await ChooseAscendancyClass(player, bytes[2]);
            else if (id == InstanceWaypoints.DescendancyChosenId && bytes.Length >= InstanceWaypoints.DescendancyChosenLength)
                await ChooseDescendancy(player, bytes[2]);
            else if (id == InstanceProtocol.UseInstantSkillAtLocationId)
            {
                var (x, y, skill) = InstanceProtocol.ReadUseInstantSkillAtLocation(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0190 instant skill 0x{skill:x4} at ({x}, {y})");
                if (SkillsFor(player).ActionName(skill) == BuiltInDetonateMinesEffect)
                    _ = UseDefaultMineDetonation(player, ((int)x, (int)y));
                else if (SkillsFor(player).IsGemSkill(skill)) _ = UseInstantSkillAtLocation(player, skill, (x, y));
            }
            else if (id == InstanceProtocol.UseInstantSkillId)
            {
                // An instant skill (skill_is_instant: Haste, Righteous Fire) has no action: the walk and a pending hit go on,
                // and the client waits for no echo.
                var (target, skill) = InstanceProtocol.ReadUseInstantSkill(bytes);
                var spot = player.Walk.Position(AreaTime(player));
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0191 instant skill 0x{skill:x4} on 0x{target:x} at ({spot.X}, {spot.Y})");
                if (SkillsFor(player).ActionName(skill) == BuiltInDetonateMinesEffect)
                    _ = UseDefaultMineDetonation(player, spot);
                else if (SkillsFor(player).IsGemSkill(skill)) _ = UseInstantSkill(player, skill, target, spot);
            }
            else if (id == InstanceTransfer.UseSkillOnObjectId)
            {
                var use = InstanceTransfer.ReadUseSkillOnObject(bytes);
                // In the background: the player may first walk to the target, and the read loop must keep answering ticks.
                _ = OnUseObject(player, use, player.ClockAt(readAt), player.RawClockAt(aimReadAt), bufferedWhirl);
            }
            else if (id == InstanceProtocol.BindSkillId)
            {
                var (slot, skill) = InstanceProtocol.ReadBindSkill(bytes);
                string? entry = BindSkillBar(player, slot, skill);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x004e bind skill 0x{skill:x4} ({(entry is null ? "unknown, not saved" : entry == "" ? "empty" : entry)}) to slot {slot}: {Convert.ToHexString(bytes)}");
                if (entry is not null)
                {
                    // Echo 0x0053 so the client updates its server-authoritative skill bar cache (instance +0xc7d8);
                    // otherwise the next 0x02bc Actor update (e.g. unsocketing a support gem) rebuilds the bar from stale data.
                    await SendSkillBar(player);
                }
            }
            else if (id is InstanceProtocol.AttackInPlaceId or InstanceProtocol.SlotMask52Id)
            {
                // A slot option the client already applied (its bit of instance +0xcfd0 / +0xcfd2); saved so the next
                // 0x53 sends it back instead of clearing it. The first box this character touches starts from the
                // slots' own defaults, so ticking one slot does not untick the attack-in-place skill in another one;
                // from then on the saved mask is the whole truth, as the player left it.
                var (slot, on) = InstanceProtocol.ReadSlotOption(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x{id:x4} {(id == InstanceProtocol.AttackInPlaceId ? "always attack without moving" : "slot option 0x52")} slot {slot} {(on ? "on" : "off")}");
                if (slot < 16)
                {
                    bool attackInPlace = id == InstanceProtocol.AttackInPlaceId;
                    string character = CharacterName(player);
                    byte weaponSet = ItemsOf(player).WeaponSet;
                    ushort? seed = attackInPlace
                        ? AttackInPlaceDefaults(player, SkillBarIds(player, CharacterSaves.SkillBarForSet(CharacterSaves.Load(character), weaponSet)))
                        : null;
                    CharacterSaves.SetSkillBarOption(character, attackInPlace, slot, on, seed, weaponSet);
                }
            }
            else if (id == InstanceEntities.AllocatePassiveId)
            {
                var (u2, node, u6) = InstanceEntities.ReadAllocatePassive(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0034 allocate passive {node} ({PassivesFor(player).Find(node)?.Name ?? "unknown"}), " +
                    $"node high16 {u2}, expansion {u6}");
                if (u2 == 0 && u6 != 0)
                    await ChangeClusterPassive(player, node, allocate: true);
                else if (u2 == 0)
                {
                    string? error = await ChangePassives(player, [node], allocate: true, "Passive Skill Tree");
                    if (error is not null) await player.Commands!.Reply(error);
                }
                else
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} allocation refused: 32-bit passive ids are not supported");
                    await SendPassives(player);
                }
            }
            else if (id == InstanceEntities.MasteryEffectId)
            {
                var (node, effect) = InstanceEntities.ReadMasteryEffect(bytes);
                await ChangePassives(player, [node], allocate: true, "Passive Skill Tree mastery", effect);
            }
            else if (id == InstanceEntities.RefundPassiveId)
            {
                var (node, expansion, gold) = InstanceEntities.ReadRefundPassive(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0036 refund passive {node} ({(node <= ushort.MaxValue ? PassivesFor(player).Find((ushort)node)?.Name : null) ?? "unknown"})" +
                    $"{(expansion ? ", expansion node" : "")}, {(gold ? "gold respec" : "refund points")}: {Convert.ToHexString(bytes)}");
                if (expansion && node <= ushort.MaxValue)
                    await ChangeClusterPassive(player, (ushort)node, allocate: false, goldRespec: gold);
                else if (!expansion && node <= ushort.MaxValue)
                {
                    if (gold)
                    {
                        string? error = await ChangePassives(player, [(ushort)node], allocate: false, "Respecialisation", goldRespec: true);
                        if (error is not null) await player.Commands!.Reply(error);
                    }
                    else
                    {
                        string? error = await ChangePassives(player, [(ushort)node], allocate: false, "Refund points", refundPoints: true);
                        if (error is not null) await player.Commands!.Reply(error);
                    }
                }
                else
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} refund refused: 32-bit passive ids are not supported");
                    await SendPassives(player);
                }
            }
            else if (id == InstanceEntities.RefundAllPassivesId)
            {
                // "Refund All" (after the client's Yes): every passive but the ascendancy ones, for their full gold cost.
                var nodes = PassiveState(player).Nodes.Where(n => PassivesFor(player).Find(n) is not { IsAscendancy: true }).ToList();
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0037 refund all passives ({nodes.Count})");
                string? error = await ChangePassives(player, nodes, allocate: false, "Respecialisation, Refund All",
                    goldRespec: true);
                if (error is not null && player.Commands is { } commands)
                    await commands.Reply(error);
            }
            else if (id == InstanceEntities.PanelToggleId)
            {
                bool opened = bytes.Length >= 3 && bytes[2] != 0;
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0123 panel {(opened ? "opened" : "closed")}");
                if (opened) await SendAchievementProgress(player);
            }
            else if (id == InstanceEntities.CancelBuffId)
            {
                uint raw = InstanceEntities.ReadCancelBuff(bytes);
                if (raw <= ushort.MaxValue) await GameEvents.RunBuffCancel(player, (ushort)raw);
            }
            else if (id == InstanceProtocol.TutorialCompleteId)
                await CompleteTutorial(player, InstanceProtocol.ReadTutorialComplete(bytes));
            else if (id == InstanceItems.DropItemId)
                await DropItem(player);
            else if (id == InstanceItems.CommandId)
            {
                var command = InstanceItems.ReadCommand(bytes);
                if (command.Id == InstanceItems.DestroyCursorItemCommand) await DestroyHeldItem(player);
                else if (command.Id == InstanceItems.WarpToHideoutCommand)
                    await HandleHideoutCommand(player, command.Argument);
                else if (command.Id == InstanceItems.WarpToSanctumCommand)
                {
                    if (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) continue;
                    bool sanctumUnlocked;
                    lock (player.Character.LeagueQuestFlags)
                        sanctumUnlocked = player.Character.LeagueQuestFlags.Contains(Quests.League.SanctumIntroNewGivenTexts);
                    if (!sanctumUnlocked)
                        await Send(player, InstanceChat.ChatLine("You must complete Divinia's quests to unlock the Forbidden Sanctum."), "0x0017 Sanctum locked");
                    else if (AreaTransitionCatalog.HashOf(WaypointCatalog.SanctumHub) is { } sanctum && player.Layout.Hash != sanctum)
                        await ChangeArea(player, new PendingTransfer(sanctum, 0, false, AtSpawn: true) { TransitionType = InstanceTransfer.TransitionWaypoint }, "/sanctum");
                }
                else if (command.Id == InstanceItems.SaveHideoutCommand) await SaveHideoutLayout(player);
                else if (command.Id is InstanceItems.ForceResyncCommand or InstanceItems.ForceResyncPlayerCommand) await SendResync(player, "the client asked");
                else Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0016 command {command} (not handled)");
            }
            else if (id == InstanceWaypoints.VisitHideoutId)
            {
                var visit = InstanceWaypoints.ReadVisitHideout(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x017a visit the hideout of {visit.Character} (from object 0x{visit.Waypoint:x}, u8 {visit.Flag})");
                if (!AtWaypoint(player, visit.Waypoint))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x017a visit hideout refused: waypoint 0x{visit.Waypoint:x} is not in reach");
                    continue;
                }
                await WarpToPlayerHideout(player, visit.Character, "Visit Hideout");
            }
            else if (id == InstanceWaypoints.VisitSanctumId)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x017e World panel Forbidden Sanctum pin");
                if (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) continue;
                bool sanctumUnlocked;
                lock (player.Character.LeagueQuestFlags)
                    sanctumUnlocked = player.Character.LeagueQuestFlags.Contains(Quests.League.SanctumIntroNewGivenTexts);
                if (!sanctumUnlocked)
                    await Send(player, InstanceChat.ChatLine("You must complete Divinia's quests to unlock the Forbidden Sanctum."), "0x0017 Sanctum locked");
                else if (AreaTransitionCatalog.HashOf(WaypointCatalog.SanctumHub) is { } sanctum && player.Layout.Hash != sanctum)
                    await ChangeArea(player, new PendingTransfer(sanctum, 0, false, AtSpawn: true) { TransitionType = InstanceTransfer.TransitionWaypoint }, "World panel Forbidden Sanctum pin");
            }
            else if (id == InstanceItems.UnsocketGemId)
                await UnsocketGem(player, InstanceItems.ReadUnsocketGem(bytes));
            else if (id == InstanceItems.SocketGemId)
                await SocketGem(player, InstanceItems.ReadSocketGem(bytes));
            else if (id == InstanceItems.LevelUpGemId)
            {
                var gem = InstanceItems.ReadLevelUpGem(bytes);
                await LevelUpGem(player, gem);
                await GameEvents.RunGemLevelUpClicked(player, gem);
            }
            else if (id == InstanceItems.LevelUpAllGemsId)
                await LevelUpAllGems(player);
            else if (id == InstanceItems.LockGemId)
                await LockGem(player, InstanceItems.ReadLockGem(bytes));
            else if (id == InstanceItems.PlaceItemId)
                await PlaceItem(player, InstanceItems.ReadPlaceItem(bytes));
            else if (id == InstanceItems.ItemActionId)
                await HeldOntoItem(player, InstanceItems.ReadItemAction(bytes), Convert.ToHexString(bytes));
            else if (id == InstanceItems.SplitStackId)
                await SplitStack(player, InstanceItems.ReadSplitStack(bytes), Convert.ToHexString(bytes));
            else if (id == InstanceItems.UseItemClickId)
                await UseItem(player, InstanceItems.ReadUseItemClick(bytes), Convert.ToHexString(bytes), sendResult: true);
            else if (id == InstanceItems.UseItemId)
                await UseItem(player, InstanceItems.ReadUseItem(bytes), Convert.ToHexString(bytes));
            else if (id == InstanceItems.UseFlaskId)
                await UseFlask(player, InstanceItems.ReadUseFlask(bytes));
            else if (id == InstanceItems.UseItemOnId)
                await UseItemOn(player, InstanceItems.ReadUseItemOn(bytes), Convert.ToHexString(bytes));
            else if (id == InstanceItems.UseItemOnTwoId)
                await UseItemOnTwo(player, InstanceItems.ReadUseItemOnTwo(bytes), Convert.ToHexString(bytes));
            else if (id == InstanceItems.UseItemTypeOnId)
            {
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0) continue;
                // Shift held: the request's trailing source inventory and cell name the stack the client picked up.
                // Alt-click with a held currency swaps it for its alternative (e.g. Orb of Alchemy on a rare item
                // asks for an Orb of Scouring) and sends the type with no source cell (0xffff, 0xffff). Prefer a
                // validated cell; otherwise search by type (same tab, then MainInventory / ExpandedInventory, then
                // open non-public stash tabs).
                var again = InstanceItems.ReadUseItemTypeOn(bytes);
                var items = ItemsOf(player);
                var stash = StashOf(player);
                bool stashUsable = StashItemsUsable(player);
                bool sourceSpecified = again.SourceInventoryId != 0;
                bool altSwap = again.SourceCellX == ushort.MaxValue && again.SourceCellY == ushort.MaxValue;
                uint sourceInventory = again.SourceInventoryId;
                uint sourceItemId = 0;
                if (sourceSpecified)
                {
                    if (LocateCurrencyCell(player, items, stash, stashUsable, again) is { } located)
                    {
                        sourceInventory = located.InventoryId;
                        sourceItemId = located.ItemId;
                    }
                }
                if (sourceItemId == 0 && (!sourceSpecified || altSwap
                    || EmptyRepeatCell(player, items, stash, stashUsable, again)))
                {
                    (int Tab, InventoryItem Item)? inStash = null;
                    if (stashUsable && stash.TabOf(again.TargetInventoryId) is int targetTab
                        && stash.IsShownTab(targetTab) && HasTabSent(player, stash, targetTab) && !stash.IsPublic(targetTab)
                        && stash.TabType(targetTab) is not (StashRules.Trade or StashRules.Folder)
                        && stash.Inventory(targetTab).Items.FirstOrDefault(i => i.Item.TypeHash == again.TypeHash
                            && !i.Item.Stolen && i.Item.Reservation is null && i.Id != again.TargetId) is { } sameTabFound)
                        inStash = (targetTab, sameTabFound);
                    (byte Row, InventoryItem? Item) stack = default;
                    if (inStash is null)
                    {
                        byte[] rows = ExpandedInventoryGranted(player)
                            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
                            : [PlayerInventories.MainInventory];
                        foreach (byte r in rows)
                        {
                            if (items.Items(r).LastOrDefault(i => i.Item.TypeHash == again.TypeHash
                                && !items.IsOffered(i.Id) && !i.Item.Stolen && i.Item.Reservation is null
                                && (PlayerInventories.InventoryId(r) != again.TargetInventoryId || i.Id != again.TargetId)) is { } found)
                            {
                                stack = (r, found);
                                break;
                            }
                        }
                    }
                    if (inStash is null && stack.Item is null && stashUsable)
                        for (int t = 0; t < stash.Count; t++)
                            if (stash.IsShownTab(t) && HasTabSent(player, stash, t) && !stash.IsPublic(t)
                                && stash.TabType(t) is not (StashRules.Trade or StashRules.Folder)
                                && stash.Inventory(t).Items.FirstOrDefault(i => i.Item.TypeHash == again.TypeHash
                                    && !i.Item.Stolen && i.Item.Reservation is null
                                    && (stash.InventoryOf(t) != again.TargetInventoryId || i.Id != again.TargetId)) is { } found)
                            {
                                inStash = (t, found);
                                break;
                            }
                    if (inStash is var (stashTab, stashItem))
                    {
                        sourceInventory = stash.InventoryOf(stashTab);
                        sourceItemId = stashItem.Id;
                    }
                    else if (stack.Item is { } stackItem)
                    {
                        sourceInventory = PlayerInventories.InventoryId(stack.Row);
                        sourceItemId = stackItem.Id;
                    }
                }
                if (sourceItemId == 0)
                {
                    ushort error = ClientStringError("ItemErrorNoItemsOfTypeAreFound");
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0072 use type 0x{again.TypeHash:x8} again: no source stack" +
                        (sourceSpecified ? $" in inventory {again.SourceInventoryId} cell ({again.SourceCellX},{again.SourceCellY})" : "") +
                        (error != 0 ? $" (0x{error:x4})" : ""));
                    if (error != 0)
                        await Send(player, InstanceItems.ItemUsed(again.TypeHash, 0xffffffff, 0xffffffff, result: error),
                            $"0x0263 use type 0x{again.TypeHash:x8} refused: no items of type are found (0x{error:x4})");
                    continue;
                }
                await UseItemOn(player, new InstanceItems.UseItemOn(sourceInventory, sourceItemId,
                    again.TargetInventoryId, again.TargetId), Convert.ToHexString(bytes));
            }
            else if (id == InstanceItems.InventoryRequestId)
                await QuickMoveHeistNpcEquipment(player, InstanceItems.ReadInventoryRequest(bytes));
            else if (id == InstanceItems.InventoryQuickMoveId)
                await QuickMoveHeistNpcEquipment(player, InstanceItems.ReadInventoryQuickMove(bytes));
            else if (id == InstanceSkinTransfers.BindId)
                await NativeSkinTransfer(player, InstanceSkinTransfers.ReadBind(bytes));
            else if (id == InstanceSkinTransfers.ReclaimId)
                await NativeReclaimSkin(player, InstanceSkinTransfers.ReadReclaim(bytes));
            else if (id == InstanceItems.PickUpItemId)
                await PickUpItem(player, InstanceItems.ReadPickUpItem(bytes));
            else if (id == InstanceProtocol.ExitToCharacterSelectId)
            {
                // Esc → "Exit to Character Selection" or the hardcore death screen's Exit.
                // Send S→C 0x02b4 (WorldAreas row 1 CharacterSelect, 0x4884) so the client displays
                // "Entering Character Select" and replies with C→S 0x02cd; then flush & send clean 0x0026.
                if (Volatile.Read(ref player.PendingCharacterSelectExit)) continue;
                Volatile.Write(ref player.PendingCharacterSelectExit, true);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0153 exit to character selection: sending 0x02b4 CharacterSelect (0x{InstanceProtocol.CharacterSelectAreaHash:x4})");
                await Send(player, InstanceTransfer.ChangeArea(InstanceProtocol.CharacterSelectAreaHash, 0),
                    $"0x02b4 entering character select (0x{InstanceProtocol.CharacterSelectAreaHash:x4})");
                _ = Task.Delay(2000).ContinueWith(_ =>
                {
                    if (Volatile.Read(ref player.PendingCharacterSelectExit) && !player.Closed)
                        _ = player.Frames.Run(() => FinishCharacterSelectExit(player));
                });
            }
            else if (id == InstanceProtocol.ExitToLoginId)
            {
                // Fallback when 0x001a reaches the handler before OnClientData's immediate logout path.
                if (Interlocked.Exchange(ref player.ExitToLoginHandled, 1) == 0)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x001a exit to log in screen: flushing progress, closing login and instance connections");
                    player.Connection.SetCloseReasonIfUnset("exit to log in screen (0x001a)");
                    if (player.Ticket != 0)
                        await InstanceControl.CallAsync(new ControlRequest { Op = "logout", Ticket = player.Ticket });
                    FlushAreaProgress(player);
                    player.Closed = true;
                    player.Connection.Disconnect();
                    player.InvalidateIncomingHits();
                }
                return;
            }
            else if (id == InstanceProtocol.ResurrectId)
                _ = Resurrect(player, InstanceProtocol.ReadResurrectInTown(bytes));
            else if (id == InstanceNpcs.DialogueClosedId)
                await CloseNpcDialogue(player);
            else if (id == InstanceStash.RequestTabId)
            {
                var (tab, kind) = InstanceStash.ReadRequestTab(bytes);
                await SendStashTab(player, tab, kind);
            }
            else if (id == InstanceStash.ReorderTabsId)
            {
                // The tab buttons' order, kept with the stash (personal, guild or trade by kind) and sent back in the tab lists.
                var (kind, order) = InstanceStash.ReadReorderTabs(bytes);
                if (!CanManageStashKind(player, kind) || StashByKind(player, kind) is not { } target) continue;
                int moved = target.SetPositions(order);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00cc stash {kind} tab order: {string.Join(", ", order.Select(o => $"{o.Index}->{o.Position}"))} ({moved} moved, saved)");
                if (kind == InstanceStash.Guild && moved > 0)
                {
                    foreach (var peer in GameEvents.ResolveGuildPeers(player))
                    {
                        if (peer is not { HasClient: true, Closed: false, LeavingArea: false, Connection.Outbox: { } outbox }) continue;
                        try
                        {
                            await outbox(InstanceStash.EncodeReorderTabs(InstanceStash.Guild, order),
                                $"0x00cc broadcast guild stash tab order ({order.Count} tab(s))");
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                    }
                }
            }
            else if (InstanceProtocol.IsChannelUpdate(id))
            {
                // A channelled skill (Cyclone, Winter Orb) goes on, aimed at this cell: Cyclone walks toward it
                // (ChannelAimedAt). Its hits run on their own timer (RunChannel), at the skill's attack rate, wherever the
                // player is. Only moving channels rely on regular aim updates (ChannelSilenceSeconds).
                var (cx, cy) = InstanceProtocol.ReadChannelUpdate(bytes);
                double t = player.ClockAt(readAt);
                ushort? changedAim = null;
                using (ProjectileMutation(player))
                {
                    t = Math.Max(t, player.ProjectileRuntime?.Runtime.Now / 120000d ?? 0);
                    if (PlayerActionBlocked(player, t, AreaTime(player))) continue;
                    if (player.Connection.LockstepClient)
                    {
                        UpdateHeldChannelAim(player, (cx, cy));
                        continue;
                    }
                    if (ApplyChannelAim(player, cx, cy, t))
                        changedAim = player.ChannelSkillSequence;
                    player.LastChannelUpdateAt = AreaTime(player);
                }
                if (changedAim is ushort sequence)
                    await SendChannelAim(player, sequence, (cx, cy));
            }
            else if (id == InstanceProtocol.ChannelEndId)
            {
                bool hadChannel;
                int channelGen;
                ushort endedSequence;
                (int X, int Y)? landing;
                lock (LevelUpdatesFor(player).Gate)
                {
                    hadChannel = player.ChannelSkill != 0;
                    channelGen = player.ChannelGeneration;
                    endedSequence = player.ChannelSkillSequence;
                    landing = EndChannel(player, player.ClockAt(readAt));
                }
                if (hadChannel && !player.Connection.LockstepClient)
                    await EmitPredictiveChannelFinished(player, channelGen, endedSequence, landing);
            }
            else if (id == InstanceProtocol.RetargetActionId)
                await RetargetAction(player, InstanceProtocol.ReadRetargetAction(bytes), readAt);
            else if (id == InstanceProtocol.SwapWeaponsId)
            {
                // The weapon swap: the hands' rows and the other set's trade their items (the client shows the active set in
                // the hands' rows), each of the four inventories gets its new contents (0xbf), S→C 0xde gives the set (which
                // also ends the client's wait), then what the hands hold, with the new set's stats and skills (13-items.md).
                var swapItems = ItemsOf(player);
                byte wanted = (byte)(bytes[2] == 1 ? 1 : 0);
                byte finalWeaponSet;
                bool swapped = false;
                List<(byte[] Packet, string Label)> swapOutputs = [];
                // The current-set decision, mutation, qualification and final-set capture share one boundary. Outputs
                // and SendEquipment may suspend after it; the 0xde set below is the one committed by this message.
                using (ProjectileMutation(player, advance: false, phase: "weapon swap"))
                {
                    finalWeaponSet = swapItems.WeaponSet;
                    double swapNow = AreaTime(player);
                    if (wanted != swapItems.WeaponSet && WeaponSwapHistoricRefusal(player) is { } swapRefusal)
                    {
                        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00de weapon swap to set {wanted + 1}: refused ({swapRefusal})");
                    }
                    else if (wanted != swapItems.WeaponSet && !swapItems.HasOfferedWeapon()
                        && TryAdmitWeaponSwapLocked(player, swapNow))
                    {
                        var sourcesBefore = PlayerSkillSourcesLocked(player);
                        var before = new[] { PlayerInventories.Weapon1, PlayerInventories.Offhand1, PlayerInventories.Weapon2, PlayerInventories.Offhand2 }
                            .ToDictionary(r => r, r => swapItems.Items(r).ToArray());
                        swapItems.SwapWeaponSets(wanted);
                        finalWeaponSet = swapItems.WeaponSet;
                        swapped = finalWeaponSet == wanted;
                        if (swapped)
                        {
                            player.Summons.RefreshAt = 0;
                            RemoveRallyingCryOnWeaponSwapLocked(player);
                            using (new PlayerStatScope(player, fresh: true))
                            {
                                if (ReconcileEnergyBlade(player)) EnergyBladeChanged(player);
                                else RecomputePoolsAndSpeed(player);
                                ReconcileBeastCompanionsLocked(player);
                                ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
                                RefreshVaalSouls(player);
                            }
                            foreach (var (row, old) in before)
                            {
                                uint inv = PlayerInventories.InventoryId(row);
                                var now = swapItems.Items(row).ToArray();
                                if (old.Length + now.Length == 0) continue;
                                swapOutputs.Add((InstanceItems.InventoryChange(inv, swapItems.NextRevision(row),
                                    [.. old.Select(i => i.Id)], now),
                                    $"0x00bf inventory {inv}: weapon swap, {old.Length} out, {now.Length} in"));
                            }
                        }
                    }
                }
                foreach (var (packet, label) in swapOutputs) await Send(player, packet, label);
                // Always reply with S→C 0xde carrying the committed set so the client clears its swap wait (+0xcfa4)
                // even when a swap is refused on cooldown or during a non-instant skill (discarded, not buffered).
                await Send(player, InstanceProtocol.WeaponSet(finalWeaponSet == 1),
                    $"0x00de weapon set {finalWeaponSet + 1}");
                if (swapped)
                {
                    await SendEquipment(player, swapItems);
                    await RestoreSkillBarAfterActorUpdate(player, force: true);
                    await RunMinionDeathHits(player);
                }
            }
            else if (id == InstanceStash.RenameTabId)
            {
                // A premium tab renamed in the tab settings; kept with the stash (personal, guild or trade), account-wide.
                var (kind, tab, name) = InstanceStash.ReadRenameTab(bytes);
                if (!CanManageStashKind(player, kind) || StashByKind(player, kind) is not { } target) continue;
                bool done = target.Rename(tab, name);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00cd stash {kind} tab {tab} renamed \"{name}\": {(done ? "saved" : "refused")}");
                await SendTabListAgain(player, kind);
            }
            else if (id == InstanceStash.ColourTabId)
            {
                var (kind, tab, colour) = InstanceStash.ReadColourTab(bytes);
                if (!CanManageStashKind(player, kind) || StashByKind(player, kind) is not { } target) continue;
                bool done = target.SetColour(tab, colour);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00ce stash {kind} tab {tab} colour 0x{colour:x8}: {(done ? "saved" : "refused")} ({Convert.ToHexString(bytes)})");
                await SendTabListAgain(player, kind);
            }
            else if (id == InstanceStash.PublicTabId)
            {
                var (kind, tab, isPublic) = InstanceStash.ReadPublicTab(bytes);
                if (!CanManageStashKind(player, kind) || StashByKind(player, kind) is not { } target) continue;
                bool done = target.SetPublic(tab, isPublic);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00cf stash {kind} tab {tab} public={(isPublic ? "on" : "off")}: {(done ? "saved" : "refused")}");
                await SendTabListAgain(player, kind);
            }
            else if (id == InstanceItems.SetItemNoteId)
            {
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0) continue;
                if (!player.StashOpen && !player.GuildStashOpen && !player.TradeStashOpen) continue;
                var req = InstanceItems.ReadSetItemNote(bytes);
                // C→S 0x01a1 with Flag == true (bit 31 set, sender 0x1402fbbf0): pricing an unpriced held cursor item
                // before C→S 0x002a places it into an async-trade merchant tab (non-SSF, trade stash open only).
                if (req.Flag && player.TradeStashOpen && !player.Character.Ssf)
                {
                    var inv = ItemsOf(player);
                    if (inv.SetItemNote(PlayerInventories.Cursor, req.ItemId, req.Note) is { } updatedCursor)
                    {
                        Console.WriteLine($"[gateway] 0x01a1 cursor item {req.ItemId} note saved");
                        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                            inv.NextRevision(PlayerInventories.Cursor), [updatedCursor.Id], [updatedCursor]),
                            $"0x00bf cursor: item {updatedCursor.Id} note updated");
                        continue;
                    }
                }
                AccountStash? targetStash = null;
                if (player.TradeStashOpen && !player.Character.Ssf && TradeStashOf(player) is var trade && trade.TabOf(req.InventoryId) is int)
                    targetStash = trade;
                else if (player.StashOpen && PersonalStashOf(player) is var personal && personal.TabOf(req.InventoryId) is int)
                    targetStash = personal;
                else if (player.GuildStashOpen && !player.Character.Ssf && GameEvents.CanManageGuildStash(player)
                    && GuildStashOf(player) is var guild && guild.TabOf(req.InventoryId) is int)
                    targetStash = guild;
                if (targetStash is not null && targetStash.TabOf(req.InventoryId) is int noteTab)
                {
                    var updated = targetStash.SetItemNote(noteTab, req.ItemId, req.Note);
                    Console.WriteLine($"[gateway] 0x01a1 stash tab {noteTab} item {req.ItemId} note {(updated is not null ? "saved" : "refused")}");
                    if (updated is not null)
                        await SendTabChange(player, targetStash, noteTab, [updated.Id], [updated],
                            $"0x00bf stash tab {noteTab}: item {updated.Id} note updated");
                }
            }
            else if (id == InstanceItems.ListWithPriceId)
                await ListInMerchantTab(player, InstanceItems.ReadListWithPrice(bytes));
            else if (id == InstanceAsyncTrade.RequestHistoryId)
                await SendAsyncTradeHistory(player);
            else if (id == InstanceAsyncTrade.TakeEarningsId)
                await TakeAsyncTradeEarnings(player, InstanceAsyncTrade.ReadTakeEarnings(bytes));
            else if (id == InstanceStash.MoveToTabId)
                await MoveToStash(player, InstanceStash.ReadMoveToTab(bytes));
            else if (id == InstanceStash.QuickPlaceInTabId)
                await QuickPlaceInStash(player, InstanceStash.ReadQuickPlaceInTab(bytes));
            else if (id == InstanceStash.SubTabClickId)
                await SubTabClickInStash(player, InstanceStash.ReadSubTabClick(bytes));
            else if (id == InstanceStash.MoveToAffinityTabId)
                await MoveToAffinityTab(player, InstanceStash.ReadMoveToAffinityTab(bytes), Convert.ToHexString(bytes));
            else if (id == InstanceStash.SetAffinitiesId)
                await SetTabAffinities(player, InstanceStash.ReadSetAffinities(bytes));
            else if (id == InstanceStash.TakeFromTabId)
            {
                var move = InstanceStash.ReadTakeFromTab(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e3 take item {move.ItemId} from stash tab {move.Tab} " +
                    $"({move.Kind:x2} {move.TokenLo:x2} {move.TokenHi:x2} {move.Bulk:x2}, {(move.Bulk != 0 ? "bulk" : "one stack")})");
                await TakeFromStash(player, move.Tab, move.ItemId, all: move.Bulk != 0, kind: move.Kind);
            }
            else if (id == InstanceStash.TakeBlightOilId)
            {
                if (!player.StashOpen && !player.GuildStashOpen) continue;
                var move = InstanceStash.ReadTakeBlightOil(bytes);
                if (move.Kind == InstanceStash.Guild && (player.Character.Ssf || !player.GuildStashOpen)) continue;
                if (move.Kind == InstanceStash.Personal && !player.StashOpen) continue;
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00f5 take blight oil {move.ItemId} from stash kind {move.Kind} tab {move.Tab} (panelState {move.UiPanelState})");
                if (move.Tab <= int.MaxValue)
                    await TakeBlightOil(player, (int)move.Tab, move.ItemId, move.Kind);
            }
            else if (id == InstanceHarvest.MoveItemId)
            {
                if (!player.StashOpen) continue;
                var move = InstanceHarvest.ReadMoveItem(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00f9 storage take-out item {move.ItemId} from tab {move.Tab} (flags 0x{move.Flags:x2}, into {move.IntoStation})");
                await TakeFromStash(player, move.Tab, move.ItemId, all: false, kind: InstanceStash.Personal);
            }
            else if (id == InstanceStash.MoveTabId && bytes.Length >= InstanceStash.MoveTabLength)
            {
                // A tab into a folder, out of one, or (its own index as the folder) into a new one; the list goes out again.
                var (kind, tab, folder) = InstanceStash.ReadMoveTab(bytes);
                if (!CanManageStashKind(player, kind) || StashByKind(player, kind) is not { } target) continue;
                int? done = target.MoveToFolder(tab, folder);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00d1 stash {kind} tab {tab} into folder {(folder == ushort.MaxValue ? "none" : folder == tab ? "(new)" : folder)}: " +
                    (done is int f ? f == ushort.MaxValue ? "out of its folder" : $"in folder {f}" : "refused"));
                await SendTabListAgain(player, kind);
                if (kind == InstanceStash.Personal && done is int newFolder && folder == tab && newFolder != ushort.MaxValue)
                    await SendPersonalStashTabId(player, (ushort)newFolder, $"{newFolder + 1:x8}");
            }
            else if (id == InstanceStash.DeleteFolderId && bytes.Length >= InstanceStash.DeleteFolderLength)
            {
                var (kind, folder) = InstanceStash.ReadDeleteFolder(bytes);
                if (!CanManageStashKind(player, kind) || StashByKind(player, kind) is not { } target) continue;
                bool done = target.DeleteFolder(folder);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00d2 stash {kind} folder {folder} deleted: {(done ? "its tabs moved out" : "refused")}");
                await SendTabListAgain(player, kind);
            }
            else if (id == InstanceNpcs.OptionId)
                await ChooseNpcOption(player, InstanceNpcs.ReadOption(bytes));
            else if (id == InstanceHideouts.SelectId)
                await SelectHideout(player, InstanceHideouts.ReadSelect(bytes));
            else if (id == InstanceRulesets.ActionId && await Client.DispatchRulesetAsync(player, bytes))
                continue;
            else if (id == InstanceChat.ChatId)
            {
                var chat = InstanceChat.ReadChat(bytes);
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0015 chat \"{chat.Text}\" ({chat.Links.Count} linked)");
                // Plain lines are the Chat module's.
                if (chat.IsCommand)
                {
                    if (Client.IsCommand(chat.Text) && await Client.DispatchCommandAsync(player, chat.Text))
                        continue;
                    // A preceding slash command can finish a Game + Commands reload in this same batch.
                    // Resolve the current league's builders after that wave, retaining Gateway sinks/mod fallback.
                    // Run this table: an unload while the command runs empties conn.Commands (Program.ForgetCommands).
                    var commands = Program.Commands(player);
                    player.Commands = commands;
                    await commands.RunAsync(chat.Text);
                }
            }
            else if (id == InstanceTransfer.ChooseInstanceId)
            {
                byte row = bytes[2];
                if (player.Chooser is not { } chooser) { Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00af row {row} without a list"); continue; }
                player.Chooser = null;
                if (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) continue;
                bool isNew = row == InstanceTransfer.NewInstanceRow;
                if (!isNew && row >= chooser.Ids.Count) { Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00af row {row} out of range"); continue; }
                ulong instance = isNew ? 0 : chooser.Ids[row];
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00af chose {(isNew ? "a new instance" : $"instance {instance}")} of 0x{chooser.Area:x4}");
                await ChangeArea(player,
                    new PendingTransfer(chooser.Area, instance, isNew, AtWaypoint: chooser.AtWaypoint)
                    {
                        ArrivalEntrance = chooser.ArrivalEntrance,
                        TransitionType = chooser.AtWaypoint ? InstanceTransfer.TransitionWaypoint : InstanceTransfer.TransitionExit,
                    }, $"chooser row {row}");
            }
            else if (id == InstanceWaypoints.TravelId)
                _ = TravelByWaypoint(player, InstanceWaypoints.ReadTravel(bytes));
            else if (id == InstanceSocial.FriendAddId)
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0080 add friend \"{InstanceSocial.ReadFriendAdd(bytes).Name}\" (not handled yet)");
            else if (id == InstanceProtocol.AreaGeneratedId)
            {
                var (clientTileHash, clientDoodadHash) = InstanceProtocol.ReadAreaGenerated(bytes);
                player.ClientTileHash = clientTileHash;
                player.ClientDoodadHash = clientDoodadHash;
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x007d area generated: tileHash=0x{clientTileHash:x8} ({clientTileHash}) doodadHash=0x{clientDoodadHash:x8} ({clientDoodadHash})");
                uint serverTileHash = player.Layout.Level?.TileHash ?? 0;
                bool tileHashMismatch = serverTileHash != 0 && clientTileHash != 0 && clientTileHash != serverTileHash;
                if (tileHashMismatch)
                {
                    player.LevelDesynced = true;
                    Console.WriteLine($"[gateway] {player.Connection.Remote} level desync in {player.Layout.Id} seed {player.Seed}: client tileHash={clientTileHash} (0x{clientTileHash:x8}) != server tileHash={serverTileHash} (0x{serverTileHash:x8}) (doodadHash={clientDoodadHash})");
                }
                if (!player.Connection.PlayerSent)
                {
                    // The first player whose client is ready generates the area (its monsters and objects, once); every
                    // player then enters it.
                    bool generates = !player.Area.Generated;
                    player.Area.Generated = true;
                    if (generates) player.Area.GeneratedBy = player;
                    // First visit with scripts/walkmaps running: the map is written while the client generates the area.
                    if (player.Layout.Walkable is null && await AreaLayouts.WaitFor(player.Layout, player.Seed) is { } fresh)
                    {
                        player.Use(fresh);
                        Console.WriteLine($"[gateway] {player.Connection.Remote} walk map captured: {fresh.Describe()}");
                    }
                    if (player.Layout.AreaTransitions.Length == 0 && await AreaLayouts.WaitForTransitions(player.Layout, player.Seed) is { } withTransitions)
                    {
                        player.Use(withTransitions);
                        Console.WriteLine($"[gateway] {player.Connection.Remote} area transitions captured: {withTransitions.Describe()}");
                    }
                    // Waypoint travel: next to the destination's waypoint instead of the area's spawn. A generated area's
                    // waypoint is only known from the walk-map recorder's capture for this seed (live.ps1 -Walkmaps).
                    // Back through a town portal: where the portal stands (OpenTownPortal).
                    if (player.ArriveAt is null) ClearLocalGateCheckpoint(player);
                    var (arrivalLayout, arrivalNote) = ArrivalLayout(player);
                    if (!ReferenceEquals(arrivalLayout, player.Layout)) player.Use(arrivalLayout);
                    if (arrivalNote is not null) Console.WriteLine($"[gateway] {player.Connection.Remote} {arrivalNote}");
                    Sirus.ConfigureArrival(player);
                    MemoryArena.ConfigureArrival(player);
                    // An area with a Trial of Ascendancy gives the Lord's Labyrinth quest, before the player object carries the flags.
                    if (LabyrinthTrials.For(player.Layout.Id) is not null && !player.Character.HasQuestFlag(Quests.LabyrinthQuestReceived))
                        await SetQuestFlags(player, [Quests.LabyrinthQuestReceived]);
                    await SendPlayer(player);
                    if (!player.Connection.PlayerObjectCreated || !player.CanPublishToArea) return;
                    await PlayerEnteredArea(player);
                    // Record the area visit after 0x2bb PlayerObject is sent: the client's CharacterAudioController
                    // (0x140108c80) snapshots the 0x2bb quest flags as its baseline, so the new area's StartQuestFlags
                    // (Visited-*) must transition 0 -> 1 in a subsequent 0x2bc update for Enter* character voice lines
                    // to play once on first entry. Waypoints (0x004c), Gold (0x02aa), WornCosmetics (0x01f3),
                    // SkillBar (0x0053), and initial MonstersRemaining (0x01a0) were sent before 0x0021 in SendPlayer.
                    bool newlyVisited = RecordVisit(player);
                    if (newlyVisited)
                        await SendOwnWorldRecord(player, [], "0x02bc player quest flags (area visit)",
                            atGate: () => QuestFlagPresentation(player));
                    if (newlyVisited && CharacterAudioCatalog.Default.FirstEntryFor(player.Layout.Id) is { } firstEntry)
                        await Send(player, InstanceNpcs.TextAudio(0, firstEntry.NpcRow, firstEntry.TextAudioRow),
                            $"0x01c7 first-entry NPC audio for {player.Layout.Id} (npc {firstEntry.NpcRow}, line {firstEntry.TextAudioRow})");
                    // The equipment again (S→C 0x02bc), as after an equip: the player object's own list does not set how a
                    // two-handed weapon is held, the update does (live 2026-10-22: it was held one-handed after every load).
                    await SendModel(player, Looks(player, ItemsOf(player)), "entering");
                    // The world runs from here: the client shows the player and its area only once the frames start
                    // (S→C 0x2b8 first), so they start before the monsters are placed, which may take a moment, and the
                    // monsters come in while the player already stands there, as a summon or a pack spawned in a fight.
                    ActivateResourceEffects(player, ProjectileWorldTime(player));
                    // Nobody walked while the client was on its loading screen, so the walk history starts here: without this
                    // the first collision pass replayed the whole entry (1.2 s of frames) under the combat lock, 258 ms, and
                    // the player's first movement waited for it (live 2026-11-17).
                    player.WalkersSteppedTo = ProjectileWorldTime(player);
                    StartWorldFrames(player);
                    // Wait until Joining + this player's first frame end before starting periodic updates, so
                    // restored persistent summons and minion rosters never drain to an already-due peer alone.
                    player.Frames.AfterFirstFrame(player, () =>
                    {
                        if (!player.Closed && !player.LeavingArea) Program.ActivatePlayerUpdates(player);
                    });
                    // The Grace Period covers the whole entry: it starts once the player object exists and before the
                    // monsters are spawned (Agents/docs/protocol/11-skills.md, "Grace Period on combat-area entry").
                    await StartGracePeriod(player);
                    await PopulateArea(player);
                    // The map overlay's "X monsters remain" (S→C 0x1a0), once the whole area is placed and long after S→C
                    // 0x21 activated it (SendPlayer, above): a new instance's byte is 0xff, so without this the line
                    // reads "More than 50 monsters remain" everywhere (InstanceProtocol.MonstersRemaining).
                    await SendRemainingMonsters(player, force: true);
                    await SendGroundItems(player, generates);
                    await PlaceStartWeapon(player);
                    await SpawnTownNpcs(player);
                    if (generates) await SpawnTownStash(player);
                    // All stationary objects must exist before validating the arrival cell; PushOutOfCollision
                    // reanchors EntryProtection atomically inside the walk lock before any frame tick can run.
                    await PushOutOfCollision(player, tell: true);
                    await player.Commands!.Reply($"Area generated at Seed: {player.Seed}");
                    if (tileHashMismatch && player.Commands is { } desyncCommands)
                        await desyncCommands.Reply($"Warning: client terrain hash differs from server generation (client {clientTileHash}, server {serverTileHash}); area layout may be desynchronised.");
                    // A prepared layout such as a Delve mine can be generated for just this seed.
                    if (!player.Layout.ServerGenerated && !ServerLevels.IsSupported(player.Layout.Id) && !CaptureTour.Active(CharacterName(player)))
                        await player.Commands!.Reply(ServerLevels.UnsupportedMessage);
                    if (generates) await GameEvents.RunAreaGenerated(player);
                    if (generates) player.Area.GeneratedBy = null;
                    await EnterAreaFixtures(player);
                    if (!player.CanPublishToArea || !player.Instance.Presence.TryJoin(player)) return;
                    await GameEvents.RunPlayerEntered(player);
                    _ = player.RampageWorld;
                    if (player.OwnedCombatState is RampageWorld world) EnsureRampageWorker(player, world);
                    if (!player.Closed && !player.LeavingArea) await GameEvents.RunClientReady(player);
                }
            }
            else if (id == InstanceProtocol.ClientLoadedId)
                await SendWorldRecord(player, player.Id, InstanceProtocol.ClientLoadedAck(player.Id), "0x01f0 client loaded ack");
            else if (id == InstanceItems.CurrencyApplicationForesightRequestId)
            {
                // C→S 0x29d: Hinekora's Lock single-item preview request (20 bytes).
                var req = InstanceItems.ReadCurrencyApplicationForesightRequest(bytes);
                await SendSingleForesightPreview(player, req.Key, req.CurrencyInventory, req.CurrencyId, req.TargetInventory, req.TargetId);
            }
            else if (id == InstanceItems.DualCurrencyApplicationForesightRequestId)
            {
                // C→S 0x29e: Hinekora's Lock dual-item preview request (28 bytes).
                var req = InstanceItems.ReadDualCurrencyApplicationForesightRequest(bytes);
                await SendDualForesightPreview(player, req);
            }
            else if (id == InstanceItems.CurrencyTypeApplicationForesightRequestId)
            {
                // C→S 0x29f: Hinekora's Lock Shift-repeat/type preview request (25 bytes).
                var req = InstanceItems.ReadCurrencyTypeApplicationForesightRequest(bytes);
                var (currencyInv, currencyId) = LocateCurrencyStackByType(player, req.CurrencyTypeHash, req.CurrencyInventory);
                await SendSingleForesightPreview(player, req.Key, currencyInv, currencyId, req.TargetInventory, req.TargetId);
            }
        }
        if (player.Closed || player.LeavingArea) return;
        // a1q5: after a read that moved items, the Medicine Chest's flag (and its removal once Nessa has one), here on the
        // message path so the inventory revisions stay in order.
        if (!replayed) await GameEvents.RunMessagesHandled(player, [.. messages.Select(m => m.Id)]);
        if (unknown.Length > 0)
        {
            ushort uid = unknown.Length > 1 ? (ushort)(unknown[0] << 8 | unknown[1]) : unknown[0];
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= unframed 0x{uid:x4} ({unknown.Length} bytes): {Convert.ToHexString(unknown.AsSpan(0, Math.Min(unknown.Length, 256)))}");
            // Unframed messages have the hooks too.
            if (GameEvents.WantsPacket(uid)) await GameEvents.AnyPacket(player, uid, unknown);
        }
    }

    static GameEvents.PaidCurrencyCraft? PreparePaidCraft(Player player, Item target, uint currency, Random random)
    {
        GameEvents.PaidCurrencyCraft? craft = null;
        foreach (var (owner, run) in GameEvents.CurrencyCraftingWithCost.Subscribers(player))
            if (GameEventOwners.Guard(owner, nameof(GameEvents.CurrencyCraftingWithCost),
                () => { craft = run(player, target, currency, random); }) && craft is not null) return craft;
        return null;
    }
    static async Task<Item?> ComputeForesightPreview(Player player, ItemMoves.Spot usedSpot, InventoryItem? currency, ItemMoves.Spot targetSpot, InventoryItem? target, AccountStash stash)
    {
        if (currency is null || target is null || !target.Item.Foreseeing) return null;
        if ((usedSpot.Tab is not null || targetSpot.Tab is not null) && !StashItemsUsable(player)) return null;
        if (usedSpot.Tab is int pubTab && stash.IsPublic(pubTab)) return null;
        if (target.Item.MercenaryLocked || (targetSpot.Tab is null && targetSpot.Row == PlayerInventories.MercenaryTemporary)) return null;
        if (RefusedOnWorn(player, currency.Item, targetSpot)) return null;
        var currencyType = ItemsFor(player).ByHash(currency.Item.TypeHash);
        if (!target.Item.Identified && currencyType is not null
            && ItemsFor(player).CurrencyAction(currencyType) is { } currencyAction
            && RefusesUnidentifiedTarget.Contains(currencyAction)) return null;
        if (GameEvents.FirstCurrencyRefusal(player, target.Item, currency.Item.TypeHash) is not null) return null;
        var random = ItemRolls.ForeseeRandom(target.Item, currency.Item.TypeHash);
        string? currencyId = currencyType?.Id;
        // Reflecting Mist: the preview is the item the target turns into (poewiki: the Lock previews one of the two).
        if (currencyId == CurrencyEffects.ReflectingMist)
            return RollsFor(player).ReflectRefusal(target.Item) is null
                ? RollsFor(player).Reflect(target.Item, random).Kept : null;
        Item? raw;
        var currencyEvent = target.Item.Mirrored ? GameEvents.MirroredCurrencyUse : GameEvents.CurrencyUse;
        if (currencyId is not (CurrencyEffects.HinekorasLock or CurrencyEffects.MirrorOfKalandra)
            && currencyEvent.Any)
        {
            var currencyContext = new CurrencyUseContext(player, currency.Item, target.Item, random, preview: true);
            bool claimed = target.Item.Mirrored
                ? await GameEvents.RunMirroredCurrencyUse(currencyContext)
                : await GameEvents.RunCurrencyUse(currencyContext);
            if (claimed)
                raw = currencyContext.Refusal is not null ? null : currencyContext.Result;
            else
                raw = RefusedByState(player, currency.Item, target.Item) is not null ? null
                    : PreviewCraft();
        }
        else
            raw = RefusedByState(player, currency.Item, target.Item) is not null ? null
                : PreviewCraft();

        Item? PreviewCraft()
        {
            if (PreparePaidCraft(player, target.Item, currency.Item.TypeHash, random) is not { } craft)
                return CurrencyResult(player, target.Item, currency.Item, random);
            return target.Item.MemoryStrands > 0 && currencyId == CurrencyEffects.OrbOfChance
                ? MemoryStrands.Craft(target.Item, ItemsFor(player).CurrencyAction(currencyType!), random, () => craft.Result)
                : craft.Result;
        }
        // A destruction (a double corruption) has no item to preview.
        if (ReferenceEquals(raw, VaalCorruption.Destroyed)) return null;
        if (raw is not null && currencyId != CurrencyEffects.HinekorasLock)
            raw = GameEvents.ResolveCurrencyCrafted(player, target.Item, raw, currency.Item.TypeHash, random, currency.Item, preview: true);
        return raw is null ? null : ItemRolls.ClearForesee(raw);
    }

    // 1-based ClientStrings row (the S→C 0x0263 result / 0x0018 slot 9 item error code), resolved by Id from
    // data/client.db; 3.30's row numbers differ from 3.29's, so never copy a captured row number.
    static ushort ClientStringError(string id) =>
        GameServer.Core.ClientTables.TableOrNull("ClientStrings")?.First("Id", id) is { } row ? (ushort)(row.Index + 1) : (ushort)0;

    // Shift can keep naming the cell of the last orb after it was consumed. Allow a new
    // source for a vacant backpack cell (stash closed or open) or a vacant usable stash tab cell.
    static bool EmptyRepeatCell(Player player, PlayerInventories items, AccountStash stash,
        bool stashUsable, InstanceItems.UseItemTypeOn use)
    {
        if (PlayerInventories.Row(use.SourceInventoryId) is byte row)
        {
            // A backpack cell, whatever stash is open: refused when it is out of bounds, still holds an item, or is in
            // the expanded backpack without the grant.
            if (row != PlayerInventories.MainInventory
                && (row != PlayerInventories.ExpandedInventory || !ExpandedInventoryGranted(player))) return false;
            var slot = PlayerInventories.SlotFor(row);
            int x = use.SourceCellX, y = use.SourceCellY;
            if (x >= slot.Width || y >= slot.Height) return false;
            foreach (var item in items.Items(row))
            {
                if (x < item.X || y < item.Y) continue;
                if (ShapeOf(item.Item) is not { } shape || x < item.X + shape.Width && y < item.Y + shape.Height)
                    return false;
            }
            return true;
        }
        // A stash tab cell: same guards LocateCurrencyCell applies (usable, shown, sent, non-public,
        // not Trade or Folder), then the vacant in-bounds scan.
        if (!stashUsable || stash.TabOf(use.SourceInventoryId) is not int tab) return false;
        if (!stash.IsShownTab(tab) || !HasTabSent(player, stash, tab) || stash.IsPublic(tab)
            || stash.TabType(tab) is not byte type || type is StashRules.Trade or StashRules.Folder) return false;
        var (tabSlot, tabItems) = stash.Inventory(tab);
        int tx = use.SourceCellX, ty = use.SourceCellY;
        if (tx >= tabSlot.Width || ty >= tabSlot.Height) return false;
        // In a slotted tab an item fills only its own cell, whatever its size (as AccountStash counts it).
        bool slotted = ItemsFor(player).Stash.Slotted(type);
        foreach (var item in tabItems)
        {
            if (slotted)
            {
                if (item.X == tx && item.Y == ty) return false;
                continue;
            }
            if (tx < item.X || ty < item.Y) continue;
            if (ShapeOf(item.Item) is not { } shape || tx < item.X + shape.Width && ty < item.Y + shape.Height)
                return false;
        }
        return true;
    }

    // Resolves C→S 0x72's trailing source inventory and cell (x, y) to a matching usable stack. Validated for type,
    // ownership, accessibility, reservation and target: never the target itself, never offered/reserved/stolen, and a
    // stash tab only while its panel is usable, shown and non-public. Alt-click swaps send no cell (0xffff, 0xffff):
    // then the named source inventory is searched by type.
    static (uint InventoryId, uint ItemId)? LocateCurrencyCell(Player player, PlayerInventories items, AccountStash stash,
        bool stashUsable, InstanceItems.UseItemTypeOn use)
    {
        if (use.SourceInventoryId == 0) return null;
        bool altSwap = use.SourceCellX == ushort.MaxValue && use.SourceCellY == ushort.MaxValue;
        if (stash.TabOf(use.SourceInventoryId) is int tab)
        {
            if (!stashUsable || !stash.IsShownTab(tab) || !HasTabSent(player, stash, tab) || stash.IsPublic(tab)
                || stash.TabType(tab) is StashRules.Trade or StashRules.Folder) return null;
            foreach (var item in stash.Inventory(tab).Items)
                if ((altSwap || item.X == use.SourceCellX && item.Y == use.SourceCellY)
                    && item.Item.TypeHash == use.TypeHash && !item.Item.Stolen && item.Item.Reservation is null
                    && (stash.InventoryOf(tab) != use.TargetInventoryId || item.Id != use.TargetId))
                    return (use.SourceInventoryId, item.Id);
            return null;
        }
        if (PlayerInventories.Row(use.SourceInventoryId) is byte row
            && (row == PlayerInventories.MainInventory
                || row == PlayerInventories.ExpandedInventory && ExpandedInventoryGranted(player)))
            foreach (var item in items.Items(row))
                if ((altSwap || item.X == use.SourceCellX && item.Y == use.SourceCellY)
                    && item.Item.TypeHash == use.TypeHash && !item.Item.Stolen && item.Item.Reservation is null
                    && !items.IsOffered(item.Id)
                    && (PlayerInventories.InventoryId(row) != use.TargetInventoryId || item.Id != use.TargetId))
                    return (PlayerInventories.InventoryId(row), item.Id);
        return null;
    }

    public static (uint InventoryId, uint ItemId) LocateCurrencyStackByType(Player player, uint typeHash, uint preferredInventoryId)
    {
        if (player.Closed || player.LeavingArea) return (0, 0);
        var items = ItemsOf(player);
        var stash = StashOf(player);
        bool stashAllowed = StashItemsUsable(player);
        bool expandedAllowed = ExpandedInventoryGranted(player);
        if (preferredInventoryId != 0)
        {
            if (stash.TabOf(preferredInventoryId) is int prefTab)
            {
                if (stashAllowed && stash.IsShownTab(prefTab) && !stash.IsPublic(prefTab)
                    && stash.TabType(prefTab) is not (StashRules.Trade or StashRules.Folder)
                    && stash.Inventory(prefTab).Items.FirstOrDefault(i => i.Item.TypeHash == typeHash) is { } prefStashHit)
                    return (preferredInventoryId, prefStashHit.Id);
            }
            else if (PlayerInventories.Row(preferredInventoryId) is byte prefRow
                && (prefRow == PlayerInventories.MainInventory || (expandedAllowed && prefRow == PlayerInventories.ExpandedInventory))
                && items.Items(prefRow).LastOrDefault(i => i.Item.TypeHash == typeHash && !items.IsOffered(i.Id)) is { } prefInvHit)
                return (preferredInventoryId, prefInvHit.Id);
        }
        byte[] rows = expandedAllowed
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
            : [PlayerInventories.MainInventory];
        foreach (byte row in rows)
            if (items.Items(row).LastOrDefault(i => i.Item.TypeHash == typeHash && !items.IsOffered(i.Id)) is { } hit)
                return (PlayerInventories.InventoryId(row), hit.Id);
        if (stashAllowed)
            for (int t = 0; t < stash.Count; t++)
                if (stash.IsShownTab(t) && !stash.IsPublic(t) && stash.TabType(t) is not (StashRules.Trade or StashRules.Folder)
                    && stash.Inventory(t).Items.FirstOrDefault(i => i.Item.TypeHash == typeHash) is { } hit)
                    return (stash.InventoryOf(t), hit.Id);
        return (0, 0);
    }

    static async Task SendSingleForesightPreview(Player player, ushort key, uint currencyInventory, uint currencyId,
        uint targetInventory, uint targetId)
    {
        if (player.Closed || player.LeavingArea) return;
        AwakenPreviews.Remove(player);
        var items = ItemsOf(player);
        var stash = StashOf(player);
        var (usedSpot, currency) = currencyId != 0 ? Locate(items, stash, currencyInventory, currencyId) : default;
        var (targetSpot, target) = Locate(items, stash, targetInventory, targetId);
        Item? preview = await ComputeForesightPreview(player, usedSpot, currency, targetSpot, target, stash);
        player.ForesightRequest = (key, currencyInventory, currencyId, targetInventory, targetId,
            target?.Item.ForeseeSeed ?? 0, preview);
        await Send(player, InstanceItems.CurrencyApplicationForesightResult(
            key, preview is null ? InstanceItems.CurrencyApplicationForesightFailure : (ushort)0,
            preview is null ? [] : [preview]),
            $"0x02a0 foresight preview key {key} for item {targetId}: {(preview is null ? "refused" : "preview")}");
    }

    static async Task SendDualForesightPreview(Player player, InstanceItems.DualCurrencyApplicationForesightRequest req)
    {
        if (player.Closed || player.LeavingArea) return;
        AwakenPreviews.Remove(player);
        var items = ItemsOf(player);
        var stash = StashOf(player);
        var (usedSpot, currency) = Locate(items, stash, req.CurrencyInventory, req.CurrencyId);
        var (firstSpot, first) = Locate(items, stash, req.FirstTargetInventory, req.FirstTargetId);
        var (secondSpot, second) = Locate(items, stash, req.SecondTargetInventory, req.SecondTargetId);
        // An Awakener's Orb works on the pair: the donor (first) is destroyed and the target (second) is the preview.
        if (currency is not null && first is not null && second is not null
            && ItemsFor(player).ByHash(currency.Item.TypeHash) is { Id: InfluencedItems.AwakenersOrb })
        {
            Item? awakened = AwakenPreview(player, stash, usedSpot, currency, firstSpot, first, secondSpot, second);
            player.ForesightRequest = null;
            if (awakened is not null)
                AwakenPreviews.AddOrUpdate(player, new(usedSpot, currency.Item, firstSpot, first.Item,
                    secondSpot, second.Item, awakened));
            await Send(player, InstanceItems.CurrencyApplicationForesightResult(req.Key,
                    awakened is null ? InstanceItems.CurrencyApplicationForesightFailure : (ushort)0,
                    awakened is null ? [] : [awakened]),
                $"0x02a0 dual foresight preview key {req.Key} for Awakener's Orb from item {req.FirstTargetId} "
                + $"onto item {req.SecondTargetId}: {(awakened is null ? "refused" : "preview")}");
            return;
        }
        var previews = new List<Item>(2);
        Item? firstPreview = await ComputeForesightPreview(player, usedSpot, currency, firstSpot, first, stash);
        if (firstPreview is not null) previews.Add(firstPreview);
        if (req.SecondTargetId != 0 && (req.SecondTargetId != req.FirstTargetId || req.SecondTargetInventory != req.FirstTargetInventory))
        {
            Item? secondPreview = await ComputeForesightPreview(player, usedSpot, currency, secondSpot, second, stash);
            if (secondPreview is not null) previews.Add(secondPreview);
        }
        Item? primary = firstPreview ?? previews.FirstOrDefault();
        InventoryItem? primaryTarget = firstPreview is not null ? first : second;
        uint primaryInv = firstPreview is not null ? req.FirstTargetInventory : req.SecondTargetInventory;
        uint primaryId = firstPreview is not null ? req.FirstTargetId : req.SecondTargetId;
        player.ForesightRequest = (req.Key, req.CurrencyInventory, req.CurrencyId, primaryInv, primaryId,
            primaryTarget?.Item.ForeseeSeed ?? 0, primary);
        await Send(player, InstanceItems.CurrencyApplicationForesightResult(
            req.Key, previews.Count == 0 ? InstanceItems.CurrencyApplicationForesightFailure : (ushort)0, previews),
            $"0x02a0 dual foresight preview key {req.Key} for items {req.FirstTargetId}/{req.SecondTargetId}: {(previews.Count == 0 ? "refused" : $"{previews.Count} preview(s)")}");
    }

    static async Task FinishCharacterSelectExit(Player player)
    {
        if (!Volatile.Read(ref player.PendingCharacterSelectExit) || player.Closed || !player.Connection.TryBeginCharacterSelectExit()) return;
        player.Connection.SetCloseReasonIfUnset("exit to character selection (0x0153)");
        try
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} finishing exit to character selection: flushing progress and sending clean 0x0026");
            FlushAreaProgress(player);
            try { await Send(player, InstanceProtocol.Disconnect(InstanceProtocol.DisconnectCleanCode), "0x0026 clean disconnect (character select)"); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        }
        finally
        {
            player.Closed = true;
            Volatile.Write(ref player.PendingCharacterSelectExit, false);
            player.Connection.Disconnect();
            player.InvalidateIncomingHits();
        }
    }
}
