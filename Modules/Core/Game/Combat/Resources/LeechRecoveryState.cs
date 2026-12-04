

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

    static readonly string[] ClampedGrantInputs = ["amount", "max_per_instance"],
        InstantPortionInputs = ["amount", "instant_pct"],
        InstanceExpiryInputs = ["at", "remaining", "rate"],
        DisplayPerMinuteInputs = ["base_rate", "total_mult", "max_per_sec", "rec_mult"],
        AccruedRecoveryInputs = ["elapsed", "base_rate", "total_mult", "max_per_sec", "rec_mult"];

    static (int Version, Formula? ClampedGrant, Formula? InstantPortion, Formula? InstanceExpiry,
        Formula? DisplayPerMinute, Formula? AccruedRecovery) _formulas = (-1, null, null, null, null, null);

    static (int Version, Formula? ClampedGrant, Formula? InstantPortion, Formula? InstanceExpiry,
        Formula? DisplayPerMinute, Formula? AccruedRecovery) Formulas()
    {
        var cached = _formulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v,
            Quantities.For("leech_clamped_grant", ClampedGrantInputs, inDoubles: true),
            Quantities.For("leech_instant_portion", InstantPortionInputs, inDoubles: true),
            Quantities.For("leech_instance_expiry", InstanceExpiryInputs, inDoubles: true),
            Quantities.For("leech_display_per_minute", DisplayPerMinuteInputs, inDoubles: true),
            Quantities.For("leech_accrued_recovery", AccruedRecoveryInputs, inDoubles: true));
        _formulas = cached;
        return cached;
    }

    public static double ComputeClampedGrant(double amount, double maxPerInstance)
    {
        double a = Positive(amount), m = Positive(maxPerInstance);
        double code = Math.Min(a, m);
        return Formulas().ClampedGrant is { } f ? Quantities.RunDouble(f, code, [a, m]) : code;
    }

    public static double ComputeInstantPortion(double amount, double instantPercent)
    {
        double pct = double.IsFinite(instantPercent) ? instantPercent : 0;
        double code = amount * Math.Clamp(pct, 0, 100) / 100;
        return Formulas().InstantPortion is { } f ? Quantities.RunDouble(f, code, [amount, pct]) : code;
    }

    public static double ComputeInstanceExpiry(double at, double remaining, double rate)
    {
        double code = at + remaining / rate;
        return Formulas().InstanceExpiry is { } f ? Quantities.RunDouble(f, code, [at, remaining, rate]) : code;
    }

    public static int ComputeDisplayPerMinute(double baseRate, double totalMult, double maxPerSec, double recMult)
    {
        double rate = Math.Min(baseRate * totalMult, maxPerSec) * recMult;
        int code = (int)Math.Clamp(Math.Round(rate * 60), 0, int.MaxValue);
        return Formulas().DisplayPerMinute is { } f
            ? (int)Math.Clamp(Quantities.RunDouble(f, code, [baseRate, totalMult, maxPerSec, recMult]), 0, int.MaxValue) : code;
    }

    public static double ComputeAccruedRecovery(double elapsed, double baseRate, double totalMult, double maxPerSec, double recMult)
    {
        double code = elapsed * Math.Min(baseRate * totalMult, maxPerSec) * recMult;
        return Formulas().AccruedRecovery is { } f
            ? Quantities.RunDouble(f, code, [elapsed, baseRate, totalMult, maxPerSec, recMult]) : code;
    }

    // Returns the instant portion. The remaining nominal amount determines duration, not a drainable recovery bank:
    // increased total recovery can recover more than that nominal amount without shortening the instance.
    public double Grant(double now, double amount, uint maximumPool, double maximumPerInstance, double instantPercent = 0,
        bool attack = false)
    {
        if (!double.IsFinite(now)) return 0;
        Settle(now);
        if (maximumPool == 0) return 0;
        amount = ComputeClampedGrant(amount, maximumPerInstance);
        if (amount == 0) return 0;
        double instant = ComputeInstantPortion(amount, instantPercent);
        double remaining = amount - instant;
        if (remaining > 0)
        {
            double rate = maximumPool * LeechLimits.InstanceRateShare;
            expiries.Enqueue(new(rate, attack), ComputeInstanceExpiry(at, remaining, rate));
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
        int perMinute = ComputeDisplayPerMinute(baseRate, settings.TotalMultiplier, settings.MaximumPerSecond, settings.RecoveryMultiplier);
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
            pending += ComputeAccruedRecovery(seconds, baseRate, settings.TotalMultiplier, settings.MaximumPerSecond, settings.RecoveryMultiplier);
        }
        at = end;
    }

    static double Positive(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
