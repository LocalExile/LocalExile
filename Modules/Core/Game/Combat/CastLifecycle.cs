public static partial class Game
{
    // Only observed casts need an outstanding notification. Repeats and cascade centres race to settle
    // the same use. The actual source lives on the use regardless of whether anyone listens.
    internal sealed class CastLifecycle
    {
        readonly SkillCastEvent start;
        int finished;
        public bool Deferred { get; private set; }
        public bool Defer()
        {
            if (Deferred || !Pending) return false;
            Deferred = true;
            return true;
        }

        public void CancelUnscheduled(string reason = "error")
        {
            if (!Deferred) Finish(false, reason);
        }

        public bool Pending => Volatile.Read(ref finished) == 0;
        public CombatSourceContext Source => start.Source;

        CastLifecycle(SkillCastEvent start) => this.start = start;

        internal static CastLifecycle? Begin(Player player, CombatSourceContext source, (int X, int Y) aim,
            uint target, int ms, bool channel = false, bool repeat = false)
        {
            if (!GameEvents.SkillCastStarted.Any && !GameEvents.SkillCastCompleted.Any && !GameEvents.SkillCastCancelled.Any)
                return null;
            var cast = new CastLifecycle(new(player, source, aim.X, aim.Y, target, ms, channel, repeat, AreaTime(player)));
            if (GameEvents.SkillCastStarted.Any) PublishLifecycle(cast.start, GameEvents.RunSkillCastStarted);
            return cast;
        }

        public void Finish(bool released, string? reason = null)
        {
            if (Interlocked.Exchange(ref finished, 1) != 0) return;
            var player = start.Player;
            if (released)
            {
                if (!GameEvents.SkillCastCompleted.Any) return;
                PublishLifecycle(start with { Now = AreaTime(player) }, GameEvents.RunSkillCastCompleted);
                return;
            }
            if (!GameEvents.SkillCastCancelled.Any) return;
            reason ??= player.PlayerLife == 0 ? "death" : player.LeavingArea || player.Closed ? "area_change"
                : player.HitRecovery.Active(AreaTime(player)) ? "stun" : "movement";
            PublishLifecycle(start with { Now = AreaTime(player), Reason = reason }, GameEvents.RunSkillCastCancelled);
        }
    }

    // These synchronous scopes surround the gate, including nested advances during a mutation.
    // Snapshot the payload at the event and drain in order after the outermost scope unlocks.
    [ThreadStatic] static int lifecycleDepth;
    [ThreadStatic] static List<Action>? lifecycleEvents;

    struct LifecycleBatch : IDisposable
    {
        bool active;

        public LifecycleBatch()
        {
            active = true;
            lifecycleDepth++;
        }

        public void Dispose()
        {
            if (!active) return;
            active = false;
            if (lifecycleDepth <= 0)
            {
                lifecycleDepth = 0;
                return;
            }
            if (--lifecycleDepth != 0 || lifecycleEvents is not { } events) return;
            lifecycleEvents = null;
            for (int i = 0; i < events.Count; i++)
                GameEventOwners.Guard(nameof(LifecycleBatch), nameof(PublishLifecycle), events[i]);
        }
    }

    delegate void LifecycleHandler<T>(in T payload);

    static void PublishLifecycle<T>(T payload, LifecycleHandler<T> publish)
    {
        if (lifecycleDepth == 0) publish(payload);
        else (lifecycleEvents ??= []).Add(() => publish(payload));
    }

    [ThreadStatic] static CastLifecycle? schedulingCast;

    static Task<bool> DispatchWithSource(GemCastExecutionState state, IntensityCast? intensity)
    {
        using var scope = new CombatSourceScope(state.Source);
        var previous = schedulingCast;
        schedulingCast = state.ChannelGeneration is null ? state.Cast : null;
        try { return DispatchGemSkillDeliveryAsync(state, intensity); }
        finally { schedulingCast = previous; }
    }

    static void BeginCast(GemCastExecutionState state)
    {
        var player = state.Player;
        var context = state.Context;
        string actor = state.PlacedAdmission is { } placed ? placed.Mine ? CombatActors.Mine : CombatActors.Trap
            : IsTotemSkill(player, state.SkillId) ? CombatActors.Totem : CombatActors.Self;
        int depth = context.TriggeredCurrent is null ? TriggerDepth : Math.Max(1, TriggerDepth);
        state.Source = SkillSource(player, state.SkillId, state.Gem.Effect, actor, depth);
        if (GameEvents.SkillCastStarted.Any || GameEvents.SkillCastCompleted.Any || GameEvents.SkillCastCancelled.Any)
        {
            int ms = context.Immediate || context.LocationInstant ? 0 : state.SpellCastMs
                ?? (state.Source.IsAttack ? DurationMs(SupportedAttackSeconds(player, state.SkillId, state.Sequence)) : 0);
            state.Cast = CastLifecycle.Begin(player, state.Source, state.To, state.TargetId, ms,
                state.ChannelGeneration is not null, context.Repeat > 0);
        }
        if (state.CriticalRoll is { } roll)
        {
            roll.Source = state.Source;
            if (state.ChannelGeneration is null) roll.Cast = state.Cast;
        }
        if (state.ChannelGeneration is int generation)
        {
            player.ChannelCombatSource = (generation, state.Source);
            if (state.Cast is not null) ChannelSources.AddOrUpdate(player, new(generation, state.Cast));
        }
    }

    // The compiler emits a finally for this guard even when an attack exits during an await.
    readonly struct AttackWindup(CastLifecycle? cast) : IDisposable
    {
        public void Dispose() => cast?.CancelUnscheduled("cancelled");
    }

    sealed record ChannelSource(int Generation, CastLifecycle Cast);
    static readonly RuleTable<Player, ChannelSource> ChannelSources = new();

    static void FinishChannelSource(Player player, int generation, bool release, string? reason = null)
    {
        if (player.ChannelCombatSource.Generation == generation) player.ChannelCombatSource = default;
        if (!ChannelSources.TryGetValue(player, out var channel) || channel.Generation != generation) return;
        ChannelSources.Remove(player);
        channel.Cast.Finish(release, reason);
    }
}
