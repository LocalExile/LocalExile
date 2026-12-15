

/// <summary>One resource's timed leech instances. Call under the owner's combat lock with its game clock.
/// An instance stores its base rate/duration at creation; current total-recovery and cap modifiers apply outside
/// those instances. Settling before configuration changes prevents a new modifier from changing elapsed recovery.</summary>
public sealed class LeechRecoveryState(UtilityFlasks.Effects? manaRestrictions)
{
    public LeechRecoveryState() : this(null) { }

    public readonly record struct Settings(double TotalMultiplier, double MaximumPerSecond, double RecoveryMultiplier);
    public readonly record struct DisplayState(int PerMinute, double Expiry);
    readonly record struct Instance(double Rate, bool Attack);
    readonly PriorityQueue<Instance, double> expiries = new();
    Settings settings;
    double at, baseRate, pending;
    bool initialized;
    int attackCount;

    public int Count => expiries.Count;
    public bool Active(double now) { Settle(now); return expiries.Count > 0; }
    /// <summary>When the next instance ends (the shown rate drops); null without one.</summary>
    public double? NextExpiry(double now)
    {
        Settle(now);
        return expiries.TryPeek(out _, out double expires) ? expires : null;
    }
    /// <summary>When the last instance ends (the leech stops unless another is granted); null without one.</summary>
    public double? Until(double now)
    {
        Settle(now);
        return expiries.Count == 0 ? null : expiries.UnorderedItems.Max(instance => instance.Priority);
    }

    public void Configure(double now, Settings value)
    {
        Settle(now);
        settings = new(Positive(value.TotalMultiplier), Positive(value.MaximumPerSecond), Positive(value.RecoveryMultiplier));
    }

    // Returns the instant portion. The remaining nominal amount determines duration, not a drainable recovery bank:
    // increased total recovery can recover more than that nominal amount without shortening the instance.
    static readonly string[] s_leechClampedGrantInputs = ["amount", "max_per_instance"];
    static readonly string[] s_leechInstantPortionInputs = ["amount", "instant_pct"];
    static readonly string[] s_leechInstanceExpiryInputs = ["at", "remaining", "rate"];
    static readonly string[] s_leechDisplayPerMinuteInputs = ["base_rate", "total_mult", "max_per_sec", "rec_mult"];
    static readonly string[] s_leechAccruedRecoveryInputs = ["elapsed", "base_rate", "total_mult", "max_per_sec", "rec_mult"];

    public double Grant(double now, double amount, uint maximumPool, double maximumPerInstance, double instantPercent = 0,
        bool attack = false, int increasedPerSecond = 0)
    {
        if (!double.IsFinite(now)) return 0;
        Settle(now);
        if (maximumPool == 0) return 0;
        bool hasOverrides = Quantities.HasOverrides;
        double posAmount = Positive(amount), posMax = Positive(maximumPerInstance);
        amount = Math.Min(posAmount, posMax);
        if (hasOverrides)
            amount = Quantities.OfDouble("leech_clamped_grant", amount, s_leechClampedGrantInputs, [posAmount, posMax]);
        if (amount == 0) return 0;
        double safeInstantPct = double.IsFinite(instantPercent) ? instantPercent : 0;
        double instant = amount * Math.Clamp(safeInstantPct, 0, 100) / 100;
        if (hasOverrides)
            instant = Quantities.OfDouble("leech_instant_portion", instant, s_leechInstantPortionInputs, [amount, safeInstantPct]);
        double remaining = amount - instant;
        if (remaining > 0)
        {
            double ratePct = !hasOverrides ? 2.0 : Quantities.Constant("leech_instance_rate_%_per_second", 2.0);
            double rate = maximumPool * (ratePct / 100.0);
            if (rate <= 0 || !double.IsFinite(rate)) return instant;
            double expiry = at + remaining / rate;
            if (hasOverrides)
                expiry = Quantities.OfDouble("leech_instance_expiry", expiry, s_leechInstanceExpiryInputs, [at, remaining, rate]);
            if (!double.IsFinite(expiry) || expiry <= at) return instant;
            // A source-specific recovery modifier only affects this instance, for its base duration.
            if (increasedPerSecond != 0)
            {
                rate *= 1 + increasedPerSecond / 100d;
                if (rate <= 0 || !double.IsFinite(rate)) return instant;
            }
            expiries.Enqueue(new(rate, attack), expiry);
            if (attack) attackCount++;
            baseRate += rate;
        }
        return instant;
    }

    public double OfferedPerSecond(double now)
    {
        Settle(now);
        return baseRate * settings.TotalMultiplier;
    }

    public double MaximumPerSecond => settings.MaximumPerSecond;
    public double RecoveryMultiplier => settings.RecoveryMultiplier;

    public double TakeRecovery(double now)
    {
        Settle(now);
        double value = pending;
        pending = 0;
        return value;
    }

    /// <summary>The full current recovery rate and the last instance's expiry, for the invisible leech buff. The
    /// rate is not reduced by Petrified Blood's Low Life cap: the client shows the leech's full potential while the
    /// server caps the actual pool update.</summary>
    public DisplayState Display(double now)
    {
        Settle(now);
        if (expiries.Count == 0) return new(0, now);
        double rate = Math.Min(baseRate * settings.TotalMultiplier, settings.MaximumPerSecond)
            * settings.RecoveryMultiplier;
        int perMinute = (int)Math.Clamp(Math.Floor(rate * 60 + 1e-9), 0, int.MaxValue);
        if (Quantities.HasOverrides)
            perMinute = (int)Math.Clamp(Quantities.OfDouble("leech_display_per_minute", perMinute, s_leechDisplayPerMinuteInputs,
                [baseRate, settings.TotalMultiplier, settings.MaximumPerSecond, settings.RecoveryMultiplier]), 0, int.MaxValue);
        double expiry = expiries.UnorderedItems.Max(instance => instance.Priority);
        return new(perMinute, expiry);
    }

    public void Clear(double now)
    {
        expiries.Clear();
        baseRate = pending = 0;
        attackCount = 0;
        if (double.IsFinite(now)) { at = now; initialized = true; }
    }

    // Full ES can remove spell instances while retaining attack instances. Retained rates/expiries are unchanged,
    // and all instances still use this one capped sum. Recovery accumulated at a full pool cannot be banked.
    public void ClearNonAttack(double now)
    {
        Settle(now);
        pending = 0;
        if (attackCount == expiries.Count) return;
        var retained = expiries.UnorderedItems.Where(i => i.Element.Attack).ToArray();
        expiries.Clear();
        expiries.EnqueueRange(retained);
        baseRate = retained.Sum(i => i.Element.Rate);
    }

    void Settle(double now)
    {
        if (!double.IsFinite(now)) return;
        if (!initialized) { at = now; initialized = true; }
        now = Math.Max(at, now);
        while (expiries.TryPeek(out var instance, out double expires) && expires <= now)
        {
            Accrue(Math.Max(at, expires));
            expiries.Dequeue();
            baseRate = Math.Max(0, baseRate - instance.Rate);
            if (instance.Attack) attackCount--;
        }
        if (expiries.Count == 0) baseRate = 0; // Remove accumulated floating-point residue after the last instance.
        Accrue(now);
    }

    void Accrue(double end)
    {
        if (baseRate > 0)
        {
            double seconds = manaRestrictions?.ManaRecoverySeconds(at, end) ?? end - at;
            double accrued = seconds * Math.Min(baseRate * settings.TotalMultiplier, settings.MaximumPerSecond)
                * settings.RecoveryMultiplier;
            if (Quantities.HasOverrides)
                accrued = Quantities.OfDouble("leech_accrued_recovery", accrued, s_leechAccruedRecoveryInputs,
                    [seconds, baseRate, settings.TotalMultiplier, settings.MaximumPerSecond, settings.RecoveryMultiplier]);
            pending += accrued;
        }
        at = end;
    }

    static double Positive(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
