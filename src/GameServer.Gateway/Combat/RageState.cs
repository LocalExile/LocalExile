/// <summary>A transient Rage balance advanced only by the caller's game clock. The caller serializes access.
/// Character.ot supplies 30 maximum and a 2000 ms loss delay; BuffDefinitions 1060 loses one Rage per 0.1 s.
/// Client 3.29.3c 0x14287e680 divides the delay by its recovery rate. No stat getters or wall clocks run here.</summary>
public sealed class RageState
{
    public readonly record struct Inputs(int MaximumBonus = 0, bool HalfMaximum = false, int EffectPercent = 0,
        int LossDelayMilliseconds = 0, int LossDelayRecoveryPercent = 0, bool NoInherentLoss = false,
        bool CannotGain = false, bool CannotGainDuringSoulGainPrevention = false,
        int MaximumOnHitGainChance = 0, int GainOnHit = 0, int GainOnAttackHit = 0,
        int GainOnMeleeHit = 0, int GainOnAttackCritical = 0, int GainOnMeleeCritical = 0, int GainWhenHit = 0,
        int LossRatePercent = 0, int RegenerationPerMinute = 0)
    {
        public double NonDelayingRegenerationPerMinute { get; init; }
        public double ActiveDrainFractionPerUnitPerSecond { get; init; }
        public int AdditionalLossPerMinute { get; init; }
        public int MinimumBonus { get; init; }
        public int Minimum => Math.Clamp(MinimumBonus, 0, Maximum);

        /// <summary>True when a hit can neither gain Rage nor advance any loss/regeneration/drain from these inputs.</summary>
        public static bool HitIsInert(in Inputs inputs) =>
            inputs.MaximumBonus == 0 && !inputs.HalfMaximum && inputs.EffectPercent == 0
            && inputs.LossDelayMilliseconds == 0 && inputs.LossDelayRecoveryPercent == 0
            && !inputs.NoInherentLoss && !inputs.CannotGain && !inputs.CannotGainDuringSoulGainPrevention
            && inputs.MaximumOnHitGainChance == 0 && inputs.GainOnHit == 0 && inputs.GainOnAttackHit == 0
            && inputs.GainOnMeleeHit == 0 && inputs.GainOnAttackCritical == 0 && inputs.GainOnMeleeCritical == 0
            && inputs.GainWhenHit == 0 && inputs.LossRatePercent == 0 && inputs.RegenerationPerMinute == 0
            && inputs.NonDelayingRegenerationPerMinute == 0 && inputs.ActiveDrainFractionPerUnitPerSecond == 0
            && inputs.AdditionalLossPerMinute == 0 && inputs.MinimumBonus == 0;

        static readonly string[] s_rageMaximumInputs = ["maximum_bonus", "half_maximum"];
        static readonly string[] s_rageLossDelaySecondsInputs = ["loss_delay_ms", "recovery_pct"];
        static readonly string[] s_rageLossPerSecondInputs = ["loss_rate_pct"];

        public int Maximum
        {
            get
            {
                long maximum = Math.Clamp(30L + MaximumBonus, 0, int.MaxValue);
                int code = (int)(HalfMaximum ? maximum / 2 : maximum);
                return !Quantities.HasOverrides ? code
                    : (int)Math.Clamp(Quantities.OfDouble("rage_maximum", code, s_rageMaximumInputs,
                        [MaximumBonus, HalfMaximum ? 1 : 0]), 0, int.MaxValue);
            }
        }

        // A nonpositive recovery rate stalls this timer. The native signed division does not define a useful
        // zero-denominator case; callers must not turn that invalid input into immediate resource loss.
        public double LossDelaySeconds
        {
            get
            {
                long rate = 100L + LossDelayRecoveryPercent;
                if (rate <= 0) return double.PositiveInfinity;
                double code = Math.Max(0L, 2000L + LossDelayMilliseconds) / (10.0 * rate);
                return !Quantities.HasOverrides ? code
                    : Quantities.OfDouble("rage_loss_delay_seconds", code, s_rageLossDelaySecondsInputs,
                        [LossDelayMilliseconds, LossDelayRecoveryPercent]);
            }
        }

        // rage_decay_speed_+% changes the loss rate. It is separate from recovery of the delay above.
        public double LossPerSecond
        {
            get
            {
                double code = 10 * Math.Max(0, 1 + LossRatePercent / 100.0);
                return !Quantities.HasOverrides ? code
                    : Quantities.OfDouble("rage_loss_per_second", code, s_rageLossPerSecondInputs, [LossRatePercent]);
            }
        }
    }

    public readonly record struct Value(int Current, int Maximum, int Effective)
    {
        public int Minimum { get; init; }
        public int Spendable => Current - Minimum;
    }
    // Policy v2: a positive accepted gain refreshes activity and consumes the hit interval; a capped or blocked gain
    // from a discrete source does neither, while a regeneration point the maximum caps refreshes activity (continuous
    // regeneration keeps a full bar full). Official behavior for capped discrete gains is still unverified.
    public const int PolicyVersion = 2;
    public sealed record Carried(int Current, double? ActivityAge, double? HitAge, double LossProgress, Inputs Previous,
        double RegenProgress = 0)
    {
        public double NonDelayingRegenProgress { get; init; }
        public double PendingActiveDrain { get; init; }
        public double ActiveDrainCarry { get; init; }
        public double AdditionalLossProgress { get; init; }
    }

    int current;
    double? advancedAt, activityAt, hitGainAt;
    double lossProgress, additionalLossProgress;
    double regenProgress;
    double nonDelayingRegenProgress;
    double pendingActiveDrain, activeDrainCarry;
    public bool HasActiveDrain => pendingActiveDrain > 0 || previous.ActiveDrainFractionPerUnitPerSecond > 0;
    /// <summary>The current Rage balance (read-only).</summary>
    public int Current => current;
    Inputs previous;

    /// <summary>The Rage regeneration from mana and life regeneration that the last advance was given.</summary>
    public double NonDelayingRegenerationPerMinute => previous.NonDelayingRegenerationPerMinute;

    /// <summary>A gain, payment, enemy hit or clear changed the bar or when it next changes (the stat steps that read it run again).</summary>
    public Action? Changed;

    /// <summary>When assigned, reaching the cap through a gain spends the bar and reports the amount and game time.</summary>
    public Action<int, double>? SpentAtMaximum;

    /// <summary>When the bar next changes by itself (a point lost or regenerated), as of the last advance; null when it
    /// holds.</summary>
    public double? NextChangeAt()
    {
        if (advancedAt is not double last) return null;
        double? next = null;
        if (!previous.NoInherentLoss && current > previous.Minimum && previous.LossPerSecond > 0)
            next = LossStarts(last) + Math.Max(0, 1 - lossProgress) / previous.LossPerSecond;
        if (current > previous.Minimum && previous.AdditionalLossPerMinute > 0)
        {
            double loss = last + Math.Max(0, 1 - additionalLossProgress) * 60 / previous.AdditionalLossPerMinute;
            next = next is double n ? Math.Min(n, loss) : loss;
        }
        if (previous.RegenerationPerMinute > 0 && !previous.CannotGain && current < previous.Maximum)
        {
            double regen = last + Math.Max(0, 1 - regenProgress) * 60 / previous.RegenerationPerMinute;
            next = next is double n ? Math.Min(n, regen) : regen;
        }
        if (previous.NonDelayingRegenerationPerMinute > 0 && !previous.CannotGain && current < previous.Maximum)
        {
            double regen = last + Math.Max(0, 1 - nonDelayingRegenProgress) * 60 / previous.NonDelayingRegenerationPerMinute;
            next = next is double n ? Math.Min(n, regen) : regen;
        }
        return next;
    }

    double LossStarts(double last) => activityAt is double active ? Math.Max(last, active + previous.LossDelaySeconds) : last;

    public uint TakeActiveDrain(double now, Inputs inputs, uint maximumPool)
    {
        Advance(now, inputs);
        double total = pendingActiveDrain * maximumPool + activeDrainCarry;
        double whole = Math.Floor(total);
        pendingActiveDrain = 0;
        activeDrainCarry = total - whole;
        return (uint)Math.Min(maximumPool, whole);
    }

    static readonly string[] s_rageEffectiveInputs = ["current", "effect_pct"];

    public Value Read(double now, Inputs inputs)
    {
        Advance(now, inputs);
        int effective = (int)Math.Clamp(decimal.Truncate(current * Math.Max(0m, 100m + inputs.EffectPercent) / 100), 0, int.MaxValue);
        if (Quantities.HasOverrides)
            effective = (int)Math.Clamp(Quantities.Of("rage_effective", effective, s_rageEffectiveInputs,
                [current, inputs.EffectPercent]), 0m, int.MaxValue);
        return new(current, inputs.Maximum, effective) { Minimum = inputs.Minimum };
    }

    /// <summary>Positive gains pass both prohibitions. A failed/zero/capped gain does not reset activity.
    /// Resetting at a capped attempted gain is not established by primary evidence, so it is not assumed here.</summary>
    public bool Gain(long amount, double now, Inputs inputs, bool soulGainPrevention = false)
    {
        now = Advance(now, inputs);
        if (amount <= 0 || Blocked(inputs, soulGainPrevention)) return false;
        int added = (int)Math.Min(amount, (long)inputs.Maximum - current);
        if (added <= 0) return false;
        current += added;
        Activity(now);
        SpendAtMaximum(now, inputs);
        Changed?.Invoke();
        return true;
    }

    /// <summary>A part of a point regenerated since the last step. Like the rate in the inputs, it does not postpone the loss.</summary>
    public void Regenerate(double amount, double now, Inputs inputs)
    {
        int before = current;
        bool spent = false;
        now = Advance(now, inputs);
        if (double.IsFinite(amount) && amount > 0 && !inputs.CannotGain)
        {
            double gain = nonDelayingRegenProgress + amount;
            double whole = Math.Floor(gain + 1e-9);
            int added = (int)Math.Min(whole, Math.Max(0, inputs.Maximum - current));
            current += added;
            nonDelayingRegenProgress = current >= inputs.Maximum ? 0 : gain - whole;
            if (added > 0) spent = SpendAtMaximum(now, inputs);
        }
        if (current != before || spent) Changed?.Invoke();
    }

    public bool Hit(double now, Inputs inputs, bool attack, bool melee, bool critical, int maximumChanceRoll,
        bool soulGainPrevention = false)
    {
        long amount = inputs.GainOnHit + (attack ? (long)inputs.GainOnAttackHit : 0)
            + (melee ? (long)inputs.GainOnMeleeHit : 0)
            + (attack && critical ? (long)inputs.GainOnAttackCritical : 0)
            + (melee && critical ? (long)inputs.GainOnMeleeCritical : 0);
        return GainFromHit(amount, now, inputs, maximumChanceRoll, soulGainPrevention);
    }

    /// <summary>Uses a regeneration rate sampled at contact along with the caller's discrete hit inputs.</summary>
    public bool Hit(double now, Inputs inputs, bool attack, bool melee, bool critical, int maximumChanceRoll,
        bool soulGainPrevention, double nonDelayingRegenerationPerMinute) =>
        Hit(now, inputs with { NonDelayingRegenerationPerMinute = nonDelayingRegenerationPerMinute }, attack, melee, critical,
            maximumChanceRoll, soulGainPrevention);

    /// <summary>Being hit resets inherent-loss activity even without a grant, including during prevention.
    /// The caller excludes evaded events; deciding which incoming events count as hits belongs to combat.</summary>
    public bool EnemyHit(double now, Inputs inputs, int maximumChanceRoll, bool soulGainPrevention = false)
    {
        now = Advance(now, inputs);
        Activity(now);
        // The hit postpones the loss: only a bar with Rage to lose changes when it next changes.
        if (current > inputs.Minimum) Changed?.Invoke();
        return GainFromHit(inputs.GainWhenHit, now, inputs, maximumChanceRoll, soulGainPrevention);
    }

    bool GainFromHit(long amount, double now, Inputs inputs, int maximumChanceRoll, bool soulGainPrevention)
    {
        now = Advance(now, inputs);
        if (amount <= 0 || Blocked(inputs, soulGainPrevention)
            || hitGainAt is double last && now - last < 0.5) return false;
        int chance = Math.Clamp(inputs.MaximumOnHitGainChance, 0, 100);
        if (chance > 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maximumChanceRoll);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(maximumChanceRoll, 100);
            if (maximumChanceRoll < chance) amount = inputs.Maximum;
        }
        if (!Gain(amount, now, inputs, soulGainPrevention)) return false;
        hitGainAt = now;
        return true;
    }

    /// <summary>One up-front payment. Prevention forbids gains, not spending. Insufficient payments change nothing
    /// beyond settling elapsed loss; an accepted payment does not postpone inherent loss.</summary>
    public bool Spend(int amount, double now, Inputs inputs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        Advance(now, inputs);
        if (current - inputs.Minimum < amount) return false;
        current -= amount;
        if (amount > 0) Changed?.Invoke();
        return true;
    }

    static bool Blocked(Inputs inputs, bool prevention) => inputs.CannotGain
        || prevention && inputs.CannotGainDuringSoulGainPrevention;

    void Activity(double now) { activityAt = now; lossProgress = 0; }

    bool SpendAtMaximum(double now, Inputs inputs)
    {
        if (current <= inputs.Minimum || current != inputs.Maximum || SpentAtMaximum is not { } onSpent) return false;
        int spent = current - inputs.Minimum;
        current = inputs.Minimum;
        onSpent(spent, now);
        return true;
    }

    double Advance(double now, Inputs inputs)
    {
        if (!double.IsFinite(now)) throw new ArgumentOutOfRangeException(nameof(now));
        bool regenerated = false;
        if (advancedAt is double last)
        {
            now = Math.Max(last, now);
            if (previous.ActiveDrainFractionPerUnitPerSecond > 0 && current > 0)
            {
                double ends = previous.NoInherentLoss || previous.LossPerSecond <= 0
                    ? now : Math.Min(now, LossStarts(last));
                pendingActiveDrain += (ends - last) * current * previous.ActiveDrainFractionPerUnitPerSecond;
            }
            if (!previous.NoInherentLoss && current > previous.Minimum)
            {
                double from = LossStarts(last);
                if (now > from)
                {
                    double units = lossProgress + (now - from) * previous.LossPerSecond;
                    int lost = (int)Math.Min(current - previous.Minimum, Math.Floor(units + 1e-9));
                    current -= lost;
                    lossProgress = current > previous.Minimum ? units - lost : 0;
                }
            }
            if (current > previous.Minimum && previous.AdditionalLossPerMinute > 0)
            {
                double units = additionalLossProgress + (now - last) * previous.AdditionalLossPerMinute / 60d;
                int lost = (int)Math.Min(current - previous.Minimum, Math.Floor(units + 1e-9));
                current -= lost;
                additionalLossProgress = units - lost;
            }
            if (current <= previous.Minimum || inputs.AdditionalLossPerMinute <= 0) additionalLossProgress = 0;
            // Rage regeneration per minute (Akoya's Leadership) is a continuous gain, independent of the loss delay:
            // it fills toward the maximum while the stat lasts, at the rate the inputs had for this interval (like the
            // loss above). "Cannot gain Rage" blocks it; a soul-gain prevention window is not part of Inputs, so this
            // model does not stop for it. A point it adds refreshes activity like any other positive gain; a point
            // that the maximum caps (no room) refreshes it too (policy v2): the regeneration is continuous, so a full
            // bar does not fall, get refilled and fall again. Other capped or blocked gains still do not refresh.
            if (now > last && previous.RegenerationPerMinute > 0 && !previous.CannotGain)
            {
                double gain = regenProgress + (now - last) * previous.RegenerationPerMinute / 60.0;
                int whole = (int)Math.Floor(gain + 1e-9);
                int added = Math.Min(whole, Math.Max(0, inputs.Maximum - current));
                current += added;
                regenerated = added > 0;
                regenProgress = current >= inputs.Maximum ? 0 : gain - whole;
                // A full bar stays full while regeneration is active, whatever the call cadence: a fraction below one
                // whole point would otherwise let the loss start between two advances (live connections advance Rage
                // on every accepted contact and every full stat snapshot, not only on the 250 ms ticker).
                if (added > 0 || inputs.Maximum > 0 && current >= inputs.Maximum) Activity(now);
            }
            if (now > last && previous.NonDelayingRegenerationPerMinute > 0 && !previous.CannotGain)
            {
                double gain = nonDelayingRegenProgress + (now - last) * previous.NonDelayingRegenerationPerMinute / 60;
                double whole = Math.Floor(gain + 1e-9);
                int added = (int)Math.Min(whole, Math.Max(0, inputs.Maximum - current));
                current += added;
                regenerated |= added > 0;
                nonDelayingRegenProgress = current >= inputs.Maximum ? 0 : gain - whole;
            }
        }
        current = Math.Clamp(current, inputs.Minimum, inputs.Maximum);
        previous = inputs;
        advancedAt = now;
        if (regenerated && SpendAtMaximum(now, inputs)) Changed?.Invoke();
        return now;
    }

    public void Clear()
    {
        bool had = current != 0 || activityAt is not null;
        current = 0;
        advancedAt = activityAt = hitGainAt = null;
        lossProgress = additionalLossProgress = 0;
        regenProgress = nonDelayingRegenProgress = 0;
        pendingActiveDrain = activeDrainCarry = 0;
        previous = default;
        if (had) Changed?.Invoke();
    }

    public Carried Carry(double now, Inputs inputs)
    {
        now = Advance(now, inputs);
        var carried = new Carried(current, activityAt is double activity ? now - activity : null,
            hitGainAt is double hit ? now - hit : null, lossProgress, previous, regenProgress)
        {
            NonDelayingRegenProgress = nonDelayingRegenProgress,
            PendingActiveDrain = pendingActiveDrain,
            ActiveDrainCarry = activeDrainCarry,
            AdditionalLossProgress = additionalLossProgress,
        };
        Clear();
        return carried;
    }

    public void Restore(Carried carried, double now)
    {
        if (!double.IsFinite(now)) throw new ArgumentOutOfRangeException(nameof(now));
        current = carried.Current;
        activityAt = carried.ActivityAge is double activity ? now - activity : null;
        hitGainAt = carried.HitAge is double hit ? now - hit : null;
        lossProgress = carried.LossProgress;
        regenProgress = carried.RegenProgress;
        nonDelayingRegenProgress = carried.NonDelayingRegenProgress;
        pendingActiveDrain = carried.PendingActiveDrain;
        activeDrainCarry = carried.ActiveDrainCarry;
        additionalLossProgress = carried.AdditionalLossProgress;
        previous = carried.Previous;
        advancedAt = now;
        Changed?.Invoke();
    }
}
