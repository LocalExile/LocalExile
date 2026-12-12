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
    const string StateKey = "Heist.Mission";
    const float DefaultLockdownSeconds = 20f;

    readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<int, MissionState>> _missions = new();
    readonly JsonSerializerOptions _json = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };

    public sealed class MissionState
    {
        public float AlertLevel { get; set; }
        public bool LockdownActive { get; set; }
        public bool LockdownFinished { get; set; }
        public float LockdownRemaining { get; set; }
        public int LastSentTimerSeconds { get; set; }

        [System.Text.Json.Serialization.JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);

        /// <summary>Advances alert level; returns true if this increase crossed <c>1.0</c> and triggered lockdown.</summary>
        public bool AddAlert(float delta, float lockdownDuration = DefaultLockdownSeconds)
        {
            if (LockdownActive || LockdownFinished || !float.IsFinite(delta) || delta <= 0f) return false;
            AlertLevel = Math.Clamp(AlertLevel + delta, 0f, 1f);
            if (AlertLevel >= 1f)
            {
                LockdownActive = true;
                LockdownRemaining = MathF.Max(1f, lockdownDuration);
                LastSentTimerSeconds = (int)MathF.Ceiling(LockdownRemaining);
                return true;
            }
            return false;
        }

        /// <summary>Ticks the lockdown countdown; returns updated whole seconds to send (0 when finished), or null if unchanged.</summary>
        public int? TickLockdown(float dt)
        {
            if (!LockdownActive || LockdownFinished || dt <= 0f) return null;
            LockdownRemaining = MathF.Max(0f, LockdownRemaining - dt);
            int sec = (int)MathF.Ceiling(LockdownRemaining);
            if (LockdownRemaining <= 0f)
            {
                LockdownActive = false;
                LockdownFinished = true;
                LastSentTimerSeconds = 0;
                return 0;
            }
            if (sec != LastSentTimerSeconds)
            {
                LastSentTimerSeconds = sec;
                return sec;
            }
            return null;
        }
    }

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

    static Task Timer(Player player, int seconds)
    {
        var type = InstanceTimers.MissionTimerType.Heist;
        return PlayerOf(player).Send(seconds > 0 ? InstanceTimers.MissionTimer(type, (uint)seconds)
            : InstanceTimers.HideMissionTimer(type), $"0x0163 Heist lockdown {seconds}s");
    }

    public async Task OnPlayerEntered(Player p)
    {
        var plan = HeistTrip.WingAt(p);
        var state = plan is null ? null : For(p, plan);
        float alert = state?.AlertLevel ?? 0;
        await PlayerOf(p).Send(InstanceHeist.AlertLevel(alert),
            $"0x0164 Heist alert level {alert:0.00} (wing {plan?.WingIndex.ToString() ?? "entrance"})");
        // A zero-duration Heist timer tells the HUD to show “Escape the Facility”.
        if (state is { LockdownActive: true } or { LockdownFinished: true })
            await Timer(p, state.LastSentTimerSeconds);
    }

    internal async Task RaiseAlert(Player player, HeistContractPlan plan, float delta, bool target = false)
    {
        var state = For(player, plan);
        float alert;
        bool triggered, finished;
        int seconds;
        await state.Gate.WaitAsync();
        try
        {
            if (state.LockdownFinished) return;
            float duration = target ? 0 : HeistCrew.Lockdown(player, plan);
            triggered = state.AddAlert(delta, duration);
            // Taking the target bypasses the grace period even during an existing countdown.
            finished = target || triggered && duration == 0;
            if (finished) state.TickLockdown(state.LockdownRemaining + 1);
            alert = state.AlertLevel;
            seconds = state.LastSentTimerSeconds;
            Save(player, plan, state);
        }
        finally { state.Gate.Release(); }
        var packet = InstanceHeist.AlertLevel(alert);
        foreach (var peer in Clients(player, plan))
        {
            await PlayerOf(peer).Send(packet, $"0x0164 Heist wing {plan.WingIndex} alert level {alert:0.00}");
            if (triggered || finished) await Timer(peer, seconds);
        }
        if (finished) await Lockdown(player, plan);
    }

    static async Task Lockdown(Player p, HeistContractPlan plan)
    {
        await HeistWingEncounter.Timeout(p, plan);
        await HeistWingGuards.Populate(p, plan, true);
    }

    public async Task OnTick(Player player, double dt)
    {
        // Keep the countdown running even if the party splits, or leaves this
        // particular wing. Only the instance runner advances each clock.
        if (!Current(player) || player.Paused || !IsMonsterRunner(player)
            || HeistTrip.Current(player) is not { } run) return;
        foreach (var plan in run.Wings)
        {
            // Also hydrate an unoccupied wing after a reload, so splitting up
            // cannot freeze a pending lockdown.
            var state = For(player, plan);
            if (!state.LockdownActive) continue;
            int? nextSec;
            await state.Gate.WaitAsync();
            try
            {
                nextSec = state.TickLockdown((float)Math.Clamp(dt, 0.0, 0.5));
                if (nextSec is not null) Save(player, plan, state);
            }
            finally { state.Gate.Release(); }
            if (nextSec is not int sec) continue;
            if (sec == 0) await Lockdown(player, plan);
            foreach (var peer in Clients(player, plan)) await Timer(peer, sec);
        }
    }
}
