using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using System.Collections.Concurrent;

namespace GameServer.Modules.Heist;

/// <summary>
/// Per-<see cref="InstanceState"/> Heist mission lifecycle controller driving Alert Level (S→C <c>0x0164</c> kind 2)
/// and Lockdown Countdown (S→C <c>0x0163</c>, <c>MissionTimerType.Heist == 8</c>). Safe across re-entry, party join,
/// and module hot-reload.
/// </summary>
public sealed class HeistMissionController
{
    static readonly string[] HeistLockdownRemainingInputs = ["remaining", "dt"];

    static double ComputeHeistLockdownRemaining(double remaining, double dt)
    {
        double code = MathF.Max(0, (float)remaining - (float)dt);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_heist_lockdown_tick_live", code, HeistLockdownRemainingInputs,
            [remaining, dt]);
        return Math.Clamp(value, 0, Math.Max(0, remaining));
    }

    static readonly string[] HeistAlertClampInputs = ["current", "delta"];

    static double ComputeHeistAlertClamp(double current, double delta)
    {
        double code = Math.Clamp((float)current + (float)delta, 0f, 1f);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_heist_alert_clamp_live", code, HeistAlertClampInputs,
            [current, delta]);
        return Math.Clamp(value, 0, 1);
    }

    const string StateKey = "Heist.Mission";

    readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<int, MissionState>> _missions = new();
    readonly JsonSerializerOptions _json = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };

    public sealed class MissionState
    {
        public float AlertLevel { get; set; }
        public double PassiveSeconds { get; set; }
        public bool LockdownActive { get; set; }
        public bool LockdownFinished { get; set; }
        public float LockdownRemaining { get; set; }
        /// <summary>The whole seconds last counted, so the state is saved once per second; the timer itself goes out
        /// when the countdown starts, a player enters, or the deadline moves (<see cref="Resend"/>).</summary>
        public int LastWholeSecond { get; set; }
        /// <summary>Kept for compiled mods that read the old name.</summary>
        [Obsolete("Use LastWholeSecond.")]
        [System.Text.Json.Serialization.JsonIgnore]
        public int LastSentTimerSeconds { get => LastWholeSecond; set => LastWholeSecond = value; }
        /// <summary>The time (<see cref="Now"/>) at which the countdown reaches 0. Saved, so a module reload during a
        /// pause keeps the time really left; a save without it is rebuilt from <see cref="LockdownRemaining"/>.
        /// </summary>
        public double? LockdownDeadline { get; set; }
        /// <summary>The deadline the client last got (<see cref="Resend"/>), to tell when it has moved away from it.
        /// </summary>
        public double? SentDeadline { get; set; }
        /// <summary>The highest alert warning the crew has said (event 5 or 6), so each plays once per wing.</summary>
        public int Warned { get; set; }

        [System.Text.Json.Serialization.JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);

        /// <summary>Advances alert level; returns true if this increase crossed <c>1.0</c> and triggered lockdown.</summary>
        public bool AddAlert(float delta, float lockdownDuration = HeistCrew.BaseLockdownSeconds)
        {
            if (LockdownActive || LockdownFinished || !float.IsFinite(delta) || delta == 0f) return false;
            // Don't delay a threshold by a whole second through accumulation of 0.002f ticks.
            AlertLevel = MathF.Round((float)ComputeHeistAlertClamp(AlertLevel, delta), 6);
            if (AlertLevel >= 1f)
            {
                // The time left goes in before the flag, as a player entering reads them without the gate.
                LockdownRemaining = float.IsFinite(lockdownDuration) ? MathF.Max(1f, lockdownDuration)
                    : HeistCrew.BaseLockdownSeconds;
                LastWholeSecond = (int)MathF.Ceiling(LockdownRemaining);
                LockdownActive = true;
                return true;
            }
            return false;
        }

        internal void FinishLockdown()
        {
            AlertLevel = 1;
            LockdownRemaining = 0;
            LockdownActive = false;
            LockdownFinished = true;
            LastWholeSecond = 0;
            LockdownDeadline = null;
            SentDeadline = null;
        }

        /// <summary>A chest takes 3 s off the running countdown; returns the whole seconds to send (0 when finished).
        /// </summary>
        internal int CutForChest(double now)
        {
            Count(3);
            return LockdownActive ? Resend(now) : 0;
        }

        /// <summary>Kept for compiled mods: counts <paramref name="dt"/> off the countdown and moves its deadline with
        /// it, so a tick resends the timer once the moves add up to a second (<see cref="Drifted"/>).</summary>
        [Obsolete("The countdown runs against a deadline, which the mission controller's tick advances.")]
        public int? TickLockdown(float dt)
        {
            float before = LockdownRemaining;
            int? sec = Count(dt);
            if (LockdownActive && LockdownDeadline is double end) LockdownDeadline = end - (before - LockdownRemaining);
            return sec;
        }

        /// <summary>Runs the countdown up to the real time <paramref name="now"/> against its deadline, so a slow tick
        /// cannot delay the lockdown; returns updated whole seconds (0 when finished), or null if unchanged.</summary>
        internal int? TickLockdownAt(double now)
        {
            if (!LockdownActive || LockdownFinished || !double.IsFinite(now)) return null;
            double end = Deadline(now);
            int? sec = Count((float)(LockdownRemaining - Math.Max(0, end - now)));
            // From the counted time left, so an override of wave18_heist_lockdown_tick_live (dt: the seconds since the
            // last tick, not capped, so a whole Escape pause at once) still sets the pace; the client is resent the
            // timer once that moves it (Drifted).
            if (LockdownActive) LockdownDeadline = now + LockdownRemaining;
            return sec;
        }

        /// <summary>The deadline as seen at <paramref name="now"/>, never further off than the time left.</summary>
        double Deadline(double now) => Math.Min(LockdownDeadline is > 0 and double end ? end : double.PositiveInfinity,
            now + LockdownRemaining);

        /// <summary>Whole seconds, to the nearest, for the client's countdown at <paramref name="now"/>: 0 once the
        /// lockdown is finished, else at least 1 (a zero timer means "Escape the Facility"). A player who enters is not
        /// realigned to it, so their 00:00 can be up to half a second off.</summary>
        internal int SecondsLeft(double now) => !LockdownActive || LockdownFinished ? 0
            : Math.Max(1, (int)Math.Round(Deadline(now) - now, MidpointRounding.AwayFromZero));

        /// <summary>Under half a second is left, but no tick has started the lockdown yet.</summary>
        internal bool Overdue(double now) => LockdownActive && !LockdownFinished && Deadline(now) - now < 0.5;

        /// <summary>The deadline has moved a second or more from the one the client counts to, which an override of
        /// wave18_heist_lockdown_tick_live or a mod's TickLockdown does. A resend leaves them
        /// less than a second apart, so it does not repeat at once.</summary>
        internal bool Drifted => LockdownActive && !LockdownFinished && LockdownDeadline is double end
            && SentDeadline is double sent && Math.Abs(end - sent) >= 1;

        /// <summary>Sets the time left the client is sent, to the nearest whole second; returns it, or 0 once finished.
        /// The time left is set to it, so the client's 00:00 meets the lockdown, except after a drift: rounding up
        /// there could hold a slow override's countdown, so its time left is kept and 00:00 may be half a second off.
        /// Under half a second left finishes it, as the client would be shown 1 s; after a drift only a last twentieth
        /// of a second does, so a slow override is not cut short.</summary>
        internal int Resend(double now)
        {
            bool drifted = Drifted;
            if (drifted ? Deadline(now) - now < 0.05 : Overdue(now)) { FinishLockdown(); return 0; }
            int sent = SecondsLeft(now);
            if (!drifted) LockdownRemaining = sent;
            LastWholeSecond = (int)MathF.Ceiling(LockdownRemaining);
            LockdownDeadline = now + LockdownRemaining;
            SentDeadline = now + sent;
            return sent;
        }

        int? Count(float dt)
        {
            if (!LockdownActive || LockdownFinished || dt <= 0f) return null;
            LockdownRemaining = (float)ComputeHeistLockdownRemaining(LockdownRemaining, dt);
            int sec = (int)MathF.Ceiling(LockdownRemaining);
            if (LockdownRemaining <= 0f)
            {
                FinishLockdown();
                return 0;
            }
            if (sec != LastWholeSecond)
            {
                LastWholeSecond = sec;
                return sec;
            }
            return null;
        }
    }

    /// <summary>The lockdown's clock: seconds since the machine started. The client counts its countdown on its UI
    /// clock, which neither the Escape pause nor a slow area frame stops, so the deadline runs on real time and not on
    /// <c>AreaTime</c>, which stands still while the area is paused. This clock does not follow changes to the
    /// system time.</summary>
    static double Now() => Environment.TickCount64 / 1000.0;

    public void Clear() => _missions.Clear();

    static string Key(int wing) => $"{StateKey}.{wing}";

    internal MissionState For(Player p, HeistContractPlan plan) => For(p.Instance, plan);

    internal MissionState For(InstanceState instance, HeistContractPlan plan)
    {
        var map = _missions.GetOrCreateValue(instance);
        if (map.TryGetValue(plan.WingIndex, out var active)) return active;
        return map.GetOrAdd(plan.WingIndex, wing =>
            instance.ContentState.TryGetValue(Key(wing), out var value)
                ? JsonSerializer.Deserialize<MissionState>(value, _json) ?? new() : new());
    }

    void Save(Player p, HeistContractPlan plan, MissionState state) =>
        p.Instance.ContentState[Key(plan.WingIndex)] = JsonSerializer.Serialize(state, _json);

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static IEnumerable<Player> Clients(Player p, HeistContractPlan plan) =>
        p.Frames.Players().Where(c => ReferenceEquals(c.Instance, p.Instance) && Current(c)
            && HeistTrip.WingAt(c)?.WingIndex == plan.WingIndex);

    // These are private HUD updates. Losing one recipient must not cancel the
    // other wing members' timers or the shared lockdown after the alert commits.
    // A send queued after the frame's creates fails later, in the area's flush, which handles it itself.
    static async Task Notify(Player p, HeistContractPlan plan, Func<Player, Task> send)
    {
        foreach (var peer in Clients(p, plan))
        {
            try { await send(peer); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                peer.Connection.CloseReason ??= $"Heist alert failed: {e.Message}";
                peer.Closed = true;
                peer.Connection.Disconnect();
            }
        }
    }

    static Task Timer(Player player, int seconds, bool afterCreates = false)
    {
        var type = InstanceTimers.MissionTimerType.Heist;
        byte[] packet = seconds > 0 ? InstanceTimers.MissionTimer(type, (uint)seconds)
            : InstanceTimers.HideMissionTimer(type);
        string log = $"0x0163 Heist lockdown {seconds}s";
        return afterCreates ? HeistWingEncounter.SendPostCreate(player, player.Instance, true, packet, log)
            : PlayerOf(player).Send(packet, log);
    }

    public Task OnPlayerEntered(Player p) => OnPlayerEntered(p, afterCreates: false);

    internal async Task OnPlayerEntered(Player p, bool afterCreates)
    {
        var plan = HeistTrip.WingAt(p);
        var state = plan is null ? null : For(p, plan);
        // Outside a wing (the entrance, reached again through the escape route) the bar keeps the wing's alert
        // instead of dropping to 0; with several wings it shows the highest.
        float alert = state?.AlertLevel ?? HeistTrip.Current(p)?.Wings
            .Select(w => For(p, w).AlertLevel).DefaultIfEmpty(0).Max() ?? 0;
        await HeistAlertModifiers.Apply(p, plan, state);
        // Outside the wing (the entrance, or after the escape route's teleport) the HUD
        // still follows a wing that locked down, so the bar must not return there either.
        var locked = plan is not null ? Locked(state) ? state : null
            : HeistTrip.Current(p)?.Wings.Select(w => For(p, w)).FirstOrDefault(Locked);
        // Once locked down the HUD shows no alert bar, and any 0x0164 would show it again (0x1404c38d0).
        if (locked is null)
            await HeistWingEncounter.SendPostCreate(p, p.Instance, afterCreates, InstanceHeist.AlertLevel(alert),
                $"0x0164 Heist alert level {alert:0.00} (wing {plan?.WingIndex.ToString() ?? "entrance"})");
        if (locked is null) return;
        // Past the deadline the client is shown 00:01 until the runner's next tick starts the lockdown, so no zero
        // timer ("Escape the Facility") goes out before the lockdown does. Read without the gate, whose wait could
        // push the send past the frame's queued creates; AddAlert sets the time left before the flag it reads, and
        // a read racing the finish is corrected by the queued hide.
        int seconds = locked.SecondsLeft(Now());
        if (p.LeavingArea || p.Closed) return;
        await Timer(p, seconds, afterCreates);
    }

    static bool Locked(MissionState? state) => state is { LockdownActive: true } or { LockdownFinished: true };

    internal async Task RaiseAlert(Player player, HeistContractPlan plan, float delta, bool target = false)
    {
        var state = For(player, plan);
        float before, alert;
        bool triggered, finished, early;
        int startSeconds, warning = 0;
        await state.Gate.WaitAsync();
        try
        {
            if (state.LockdownFinished || state.LockdownActive && !target) return;
            before = state.AlertLevel;
            // Estimated: HeistAlertTriggeredEarly (11) is lockdown starting with
            // no countdown (the target taken, or no grace period); a countdown
            // started by the meter is HeistAlertTriggered (10).
            early = !state.LockdownActive;
            float duration = HeistCrew.Lockdown(player, plan);
            if (!float.IsFinite(duration)) duration = HeistCrew.BaseLockdownSeconds;
            triggered = state.AddAlert(delta, duration);
            startSeconds = triggered && duration > 0 ? state.Resend(Now()) : 0;
            // Taking the target bypasses the grace period even during an existing countdown.
            finished = target || triggered && duration == 0;
            if (finished) state.FinishLockdown();
            alert = state.AlertLevel;
            if (alert == before && !finished) return;
            // The crew warns once as the meter crosses 65% and 90% (events 3
            // and 4, 25% and 50%, have no HeistNPCDialogue rows). Past both at
            // once only the higher plays; the lockdown line replaces them.
            int reached = alert >= .9f ? HeistJobs.Alert90Line : alert >= .65f ? HeistJobs.Alert65Line : 0;
            if (reached > state.Warned && !triggered && !finished) warning = state.Warned = reached;
            Save(player, plan, state);
        }
        finally { state.Gate.Release(); }
        var packet = InstanceHeist.AlertLevel(alert);
        await Notify(player, plan, async peer =>
        {
            // Theft starts and cancels the presentation in the same update.
            // An existing countdown only needs cancellation.
            // Queued after the frame's creates, so an entry's queued timer or alert level cannot follow them.
            if (startSeconds > 0) await Timer(peer, startSeconds, afterCreates: true);
            if (finished) await Timer(peer, 0, afterCreates: true);
            await HeistWingEncounter.SendPostCreate(peer, peer.Instance, true, packet,
                $"0x0164 Heist wing {plan.WingIndex} alert level {alert:0.000}");
            if (triggered || finished) await HeistContractTracker.Refresh(peer, plan);
            if (finished || (int)(before * 4) != (int)(alert * 4)) await HeistAlertModifiers.Apply(peer, plan, state);
        });
        if (warning != 0) await HeistJobs.SayCrew(player, plan, warning);
        if (triggered || finished && early)
            await HeistJobs.SayCrew(player, plan, finished ? HeistJobs.AlarmEarlyLine : HeistJobs.AlarmLine);
        if ((triggered || finished) && LiveAreaPlayer(player, player.Instance) is { } runner)
        {
            if (finished) await Lockdown(runner, plan);
            else await HeistWingEncounter.Alert(runner, plan, 1);
        }
    }

    static async Task Lockdown(Player p, HeistContractPlan plan)
    {
        await HeistWingEncounter.Alert(p, plan, 2);
        await HeistWingGuards.Populate(p, plan, true);
    }

    internal Task OnMonsterKilled(MonsterKill kill)
    {
        var p = kill.Player;
        if (!HeistTables.IsMissionArea(p.Layout.Id, p.Layout.Hash)
            || MapRunOf(p)?.Mods.Get(Stat.HeistAlertLevelGainedOnMonsterDeath) is not int delta || delta == 0
            || HeistTrip.WingAt(p, (kill.Monster.X, kill.Monster.Y)) is not { } plan) return Task.CompletedTask;
        int avoid = HeistCrew.Bonus(p, plan, Stat.HeistContractAvoidAlarmChancePctOnKill);
        if (delta > 0 && avoid > 0 && AreaRng(p).Next(100) < avoid) return Task.CompletedTask;
        int extra = HeistCrew.Bonus(p, plan, Stat.HeistContractAlertLevelFromMonstersPlusPct);
        if (HeistWingGuards.KillAlertStat(p, plan, kill.Monster.ObjectId) is { } kind) extra += HeistCrew.Bonus(p, plan, kind);
        return RaiseAlert(p, plan, HeistCrew.Alert(p, plan, delta / 1000f, extra));
    }

    public async Task OnTick(Player player, double dt)
    {
        // Keep the countdown running even if the party splits, or leaves this
        // particular wing. Only the instance runner advances each clock.
        if (!Current(player) || player.Paused || HeistTrip.Current(player) is not { } run) return;
        if (!HeistAlertModifiers.Loaded(player))
        {
            var wing = HeistTrip.WingAt(player);
            await HeistAlertModifiers.Apply(player, wing, wing is null ? null : For(player, wing));
        }
        if (HeistTrip.WingAt(player) is { } at) await HeistWingEncounter.FinalRoom(player, at);
        if (!IsMonsterRunner(player)) return;
        int passive = MapRunOf(player)?.Mods.Get(Stat.HeistAlertLevelGainedPer10Sec) ?? 0;
        int? soloWing = passive != 0 && player.Frames.MemberCount == 1 ? HeistTrip.WingAt(player)?.WingIndex : null;
        foreach (var plan in run.Wings)
        {
            // Also hydrate an unoccupied wing after a reload, so splitting up
            // cannot freeze a pending lockdown.
            var state = For(player, plan);
            if (!state.LockdownActive)
            {
                // Table units are tenths of one percent per ten seconds. A party
                // advances the same meter once, and only while that wing is occupied.
                if (passive == 0 || state.LockdownFinished) continue;
                if (player.Frames.MemberCount == 1 ? soloWing != plan.WingIndex : !Clients(player, plan).Any()) continue;
                state.PassiveSeconds += Math.Clamp(dt, 0, .5);
                if (state.PassiveSeconds < 1) continue;
                state.PassiveSeconds -= 1;
                await RaiseAlert(player, plan, HeistCrew.Alert(player, plan, passive / 10000f));
                continue;
            }
            await Advance(player, plan, state, chest: false);
        }
    }

    // Since 3.12.3 each further chest costs three seconds of imminent lockdown.
    internal Task ChestOpened(Player p, HeistContractPlan plan) => Advance(p, plan, For(p, plan), chest: true);

    // The client counts down by itself from one timer packet (0x1404c18e0) and restarts from each new one
    // (0x1404c3ad0), so the timer goes out only when the deadline moves (a chest, an override) or the lockdown begins.
    async Task Advance(Player player, HeistContractPlan plan, MissionState state, bool chest)
    {
        int? sec, sent;
        await state.Gate.WaitAsync();
        try
        {
            // While the Escape menu is open OnTick does not run, so a 00 reached then starts the lockdown on resume.
            double now = Now();
            sec = state.TickLockdownAt(now);
            // A countdown no timer was sent for (a save from before it was tracked, or a mod's AddAlert) gets one.
            bool resend = state.LockdownActive && (chest || state.Drifted || state.SentDeadline is null);
            if (resend && chest) sec = state.CutForChest(now);
            else if (resend) sec = state.Resend(now);
            if (sec is not null) Save(player, plan, state);
            sent = resend || sec == 0 ? sec : null;
        }
        finally { state.Gate.Release(); }
        if (sent is not int send) return;
        if (send == 0 && LiveAreaPlayer(player, player.Instance) is { } runner) await Lockdown(runner, plan);
        await Notify(player, plan, async peer =>
        {
            if (send == 0) await HeistAlertModifiers.Apply(peer, plan, state);
            // Queued after the frame's creates, so an entry's older queued timer cannot follow it.
            await Timer(peer, send, afterCreates: true);
            if (send == 0) await HeistContractTracker.Refresh(peer, plan);
        });
    }
}
