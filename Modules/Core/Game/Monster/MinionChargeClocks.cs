public static partial class Game
{
    sealed class MinionChargeClock
    {
        public MonsterModEffects? Effects;
        public IReadOnlyList<ChargeGains.Periodic>? Available;
        public ChargeGains.Periodic[] Rules = [];
        public ChargeGains.Timers? Timers;
        public double HitFrom = double.NegativeInfinity, HitUntil = double.NegativeInfinity;
        public double PowerLostAt = double.NegativeInfinity;

        public void Hit(double now)
        {
            if (now > HitUntil) HitFrom = now;
            HitUntil = now + RecentEvents.WindowSeconds;
        }
    }

    static readonly RuleTable<GolemState.Golem, MinionChargeClock> MinionChargeClocks = new();

    static bool StepMinionChargeClocks(Player player, GolemState.Golem fighter, double from, double now)
    {
        if (now <= from) return false;
        if (!HasMinionChargeSources(fighter))
        {
            if (MinionChargeClocks.TryGetValue(fighter, out var old)) old.Timers?.Reset();
            return false;
        }
        var body = fighter.Monster;
        var state = MinionChargeClocks.GetOrCreateValue(fighter);
        if (fighter.ChargesFollowOwner)
        {
            state.Timers?.Reset();
            return false;
        }
        if (!PrepareChargeClocks(player, state, body)) return false;
        bool channel = GolemActionClocks.TryGetValue(fighter, out var action) && action.Generation == body.ActionGeneration
            && (action.Blight is not null || action.ChannelAim is not null || fighter.Pending?.Ability.Effect == SpectreBlight);
        return AdvanceChargeClocks(player, body, state, from, now, channel, channel,
            (gain, at) => ApplyMinionChargeGain(player, fighter, gain, at));
    }

    static bool PrepareChargeClocks(Player player, MinionChargeClock state, SpawnedMonster body)
    {
        var effects = body.Effects;
        var available = ChargeGains.PeriodicsFor(player);
        if (!ReferenceEquals(effects, state.Effects) || !ReferenceEquals(available, state.Available))
        {
            state.Effects = effects;
            state.Available = available;
            state.Rules = available.Where(rule => effects[rule.Stat] != 0).ToArray();
            if (state.Rules.Length == 0) state.Timers = null;
        }
        return state.Rules.Length != 0;
    }

    static bool AdvanceChargeClocks(Player player, SpawnedMonster body, MinionChargeClock state,
        double from, double now, bool channel, bool channelSpell, Action<ChargeGains.Gain, double> apply)
    {
        var effects = body.Effects;
        var timers = state.Timers ??= new();
        bool changed = false;
        // A step can cross the start or end of a walk, a recent hit or the power-charge lockout.
        // Split before advancing so time spent stationary never completes a moving timer.
        double moving = body.Walk.MovingSeconds(from, now);
        double stop = Math.Min(now, body.Walk.ArrivesAt), start = stop - moving;
        for (double at = from; at < now;)
        {
            double unlocked = state.PowerLostAt + RecentEvents.WindowSeconds;
            double end = now;
            void Split(double t) { if (t > at && t < end) end = t; }
            if (moving > 0) { Split(start); Split(stop); }
            Split(state.HitFrom); Split(state.HitUntil);
            Split(state.PowerLostAt); Split(unlocked);
            bool lost = at >= state.PowerLostAt && at < unlocked;
            var gains = timers.Advance(end - at, key => effects[key], at >= state.HitFrom && at < state.HitUntil,
                at >= start && at < stop, AreaRng(player), false, type => type == ChargeType.Power && lost,
                channel, state.Rules, channelSpell);
            foreach (var gain in gains) apply(gain, end);
            changed |= gains.Count > 0;
            at = end;
        }
        return changed;
    }
}
