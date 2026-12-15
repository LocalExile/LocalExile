

/// <summary>
/// Connection-owned Fortification on a supplied game clock. Explicit grants expire independently; excess stacks
/// remain stored and can become effective after an earlier grant expires. Those lifetime/overflow choices are an
/// explicit LocalExile policy, not a claim that the unavailable official server algorithm has been reproduced.
/// </summary>
public sealed class FortificationState
{
    static readonly string[] MaxInputs = ["added_maximum"],
        BonusInputs = ["stacks", "per_stack"],
        HitFactorInputs = ["stacks"],
        DurationInputs = ["base_seconds", "increased"];

    public const int BaseMaximum = 20;
    public const double BaseDurationSeconds = 6;
    public const double HitGainIntervalSeconds = .1;
    public const uint MaximumStat = Stat.BaseMaxFortification;
    public const uint DurationStat = Stat.FortifyDurationPlusPct;
    public const uint LifeRegenPerStack = Stat.LifeRegenerationPerMinutePctPerFortification;
    public const uint AttackSpeedPerStack = Stat.AttackSpeedPlusPctPerFortification;

    readonly List<Grant> grants = [];
    public double ExpiryRate { get; private set; } = 1;
    public void SetExpiryRate(double now, double rate)
    {
        Advance(now);
        now = lastTime;
        rate = Math.Max(.25, rate);
        for (int i = 0; i < grants.Count; i++)
            grants[i] = grants[i] with { ExpiresAt = RecipientEffectTime.RetimedDeadline(grants[i].ExpiresAt, now, ExpiryRate, rate) };
        ExpiryRate = rate;
    }
    double lastTime = double.NegativeInfinity, nextHitGain = double.NegativeInfinity;
    int activeMaximum = BaseMaximum, recoveryAdditiveFloor, recoveryMinimum;
    int expiredStacks, timesEnded;

    internal int TakeEnds()
    {
        int count = timesEnded;
        timesEnded = 0;
        return count;
    }
    public double StackSeconds { get; private set; }
    internal double Time => lastTime;
    internal Action<double, double, long>? RecoveryInterval;
    public int TakeExpiredStacks()
    {
        int lost = expiredStacks;
        expiredStacks = 0;
        return lost;
    }
    readonly record struct Grant(int Count, double ExpiresAt);
    public readonly record struct Carried(int Count, double Remaining);
    public sealed record Transfer(IReadOnlyList<Carried> Grants, double HitDelay);

    public readonly record struct Value(int Current, long Uncapped, int Maximum, double? NextExpiry)
    {
        public double? LatestExpiry { get; init; }
        public int LifeRegenerationPerMinutePercent(int perStack) => Product(Current, perStack);
        public int IncreasedAttackSpeedPercent(int perStack) => Product(Current, perStack);
        public double HitDamageFactor
        {
            get
            {
                double code = Math.Max(0d, 1d - Current / 100d);
                return !Quantities.HasOverrides ? code : Quantities.OfDouble("fortification_hit_damage_factor", code, HitFactorInputs, [Current]);
            }
        }
        static int Product(int count, int perStack)
        {
            int code = (int)Math.Clamp((long)count * perStack, int.MinValue, int.MaxValue);
            return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("fortification_stack_bonus", code, BonusInputs, [count, perStack]), int.MinValue, int.MaxValue);
        }
    }

    public static int Maximum(int addedMaximum)
    {
        int code = (int)Math.Clamp((long)BaseMaximum + addedMaximum, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("fortification_maximum", code, MaxInputs, [addedMaximum]), 0, int.MaxValue);
    }

    public Value Read(double now, int addedMaximum = 0, int additiveFloor = 0, int minimumOverride = 0)
    {
        Advance(now);
        long grantsCount = 0;
        double? nextExpiry = null, latestExpiry = null;
        foreach (var grant in grants)
        {
            grantsCount += grant.Count;
            nextExpiry = nextExpiry is null ? grant.ExpiresAt : Math.Min(nextExpiry.Value, grant.ExpiresAt);
            latestExpiry = latestExpiry is null ? grant.ExpiresAt : Math.Max(latestExpiry.Value, grant.ExpiresAt);
        }
        int maximum = Maximum(addedMaximum);
        if (maximum == 0 && activeMaximum > 0 && recoveryMinimum == 0 && (grantsCount > 0 || recoveryAdditiveFloor > 0))
            timesEnded++;
        activeMaximum = maximum;
        long uncapped = grantsCount + Math.Max(0, additiveFloor);
        int current = (int)Math.Clamp(Math.Max(Math.Min(uncapped, maximum), minimumOverride), 0, int.MaxValue);
        return new(current, Math.Max(uncapped, minimumOverride), Math.Max(maximum, minimumOverride), nextExpiry)
        {
            LatestExpiry = latestExpiry,
        };
    }

    public void SetRecoveryFloors(double now, int additiveFloor, int minimumOverride)
    {
        Advance(now);
        if ((grants.Count == 0 || activeMaximum == 0) && Effective(0) > 0
            && minimumOverride <= 0 && (activeMaximum == 0 || additiveFloor <= 0))
            timesEnded++;
        recoveryAdditiveFloor = Math.Max(0, additiveFloor);
        recoveryMinimum = Math.Max(0, minimumOverride);
    }

    /// <summary>Each separately timed grant counts as one buff, regardless of its number of stacks.</summary>
    public int ActiveGrantCount(double now)
    {
        int count = 0;
        foreach (var grant in grants)
            if (grant.ExpiresAt > now) count++;
        return count;
    }

    /// <summary>No hit damage formula is hidden here. The caller has explicitly supplied the number of stacks.</summary>
    public bool GrantExplicitStacks(double now, int count, int durationIncreasePercent = 0) =>
        GrantExplicitStacks(now, count, durationIncreasePercent, BaseDurationSeconds);

    /// <summary>Grants explicit stacks using the source's base duration before duration modifiers.</summary>
    public bool GrantExplicitStacks(double now, int count, int durationIncreasePercent, double baseDurationSeconds)
    {
        Advance(now);
        if (!double.IsFinite(baseDurationSeconds) || baseDurationSeconds <= 0) return false;
        double duration = baseDurationSeconds * Math.Max(0d, 1d + durationIncreasePercent / 100d);
        if (Quantities.HasOverrides)
            duration = Quantities.OfDouble("fortification_duration_seconds", duration, DurationInputs, [baseDurationSeconds, durationIncreasePercent]);
        if (count <= 0 || duration <= 0) return false;
        grants.Add(new(count, now + duration / ExpiryRate));
        return true;
    }

    /// <summary>
    /// Applies the shared .1s hit-gain throttle to an already calculated count. A zero-stack result consumes no
    /// cooldown under the LocalExile model. Rejected/dead/stale contacts must be filtered by the caller before here.
    /// </summary>
    public bool TryGrantFromHit(double now, int calculatedCount, int durationIncreasePercent = 0) =>
        TryGrantFromHit(now, calculatedCount, durationIncreasePercent, BaseDurationSeconds);

    /// <summary>Applies the hit-gain throttle using the source's base duration.</summary>
    public bool TryGrantFromHit(double now, int calculatedCount, int durationIncreasePercent, double baseDurationSeconds)
    {
        Advance(now);
        // One ULP admits the representational .2 + .1 versus .3 boundary without a gameplay-sized tolerance.
        if (Math.BitIncrement(now) < nextHitGain
            || !GrantExplicitStacks(now, calculatedCount, durationIncreasePercent, baseDurationSeconds)) return false;
        nextHitGain = now + HitGainIntervalSeconds;
        return true;
    }

    public void Clear()
    {
        grants.Clear();
        lastTime = nextHitGain = double.NegativeInfinity;
        StackSeconds = 0;
        expiredStacks = timesEnded = 0;
        activeMaximum = BaseMaximum;
        recoveryAdditiveFloor = recoveryMinimum = 0;
    }

    public Transfer Carry(double now)
    {
        Advance(now);
        now = lastTime;
        return new(grants.Select(g => new Carried(g.Count, (g.ExpiresAt - now) * ExpiryRate)).ToArray(), Math.Max(0, nextHitGain - now));
    }

    public void Restore(Transfer carried, double now)
    {
        Clear();
        Advance(now);
        foreach (var grant in carried.Grants)
            if (grant.Count > 0 && double.IsFinite(grant.Remaining) && grant.Remaining > 0)
                grants.Add(new(grant.Count, now + grant.Remaining / ExpiryRate));
        nextHitGain = now + Math.Max(0, carried.HitDelay);
    }

    // Overheat consumes grants only. Keep the hit interval, ally floors and already earned recovery.
    internal void ConsumeGrants()
    {
        if (grants.Count != 0 && activeMaximum > 0 && Effective(0) == 0) timesEnded++;
        grants.Clear();
    }

    long Effective(long count) =>
        Math.Max(Math.Min(count + recoveryAdditiveFloor, activeMaximum), recoveryMinimum);

    internal long RecoveryStacksAt(double at)
    {
        long count = 0;
        for (int i = 0; i < grants.Count; i++)
            if (grants[i].ExpiresAt > at) count += grants[i].Count;
        return Effective(count);
    }

    void Advance(double now)
    {
        if (!double.IsFinite(now) || now < 0) throw new ArgumentOutOfRangeException(nameof(now));
        // The projectile runtime's time can run a little ahead of the area's frame time: an earlier read is no time passing.
        now = Math.Max(now, lastTime);
        if (double.IsFinite(lastTime) && now > lastTime)
        {
            double from = lastTime;
            bool hasInnerBoundary = false;
            for (int i = 0; i < grants.Count; i++)
            {
                double t = grants[i].ExpiresAt;
                if (t > from && t < now) { hasInnerBoundary = true; break; }
            }
            if (!hasInnerBoundary)
            {
                long effective = RecoveryStacksAt(from);
                StackSeconds += effective * (now - from);
                RecoveryInterval?.Invoke(from, now, effective);
            }
            else
            {
                foreach (double boundary in grants.Select(g => g.ExpiresAt).Where(t => t > from && t < now)
                    .Distinct().Order().Append(now))
                {
                    long effective = RecoveryStacksAt(from);
                    StackSeconds += effective * (boundary - from);
                    if (boundary > from) RecoveryInterval?.Invoke(from, boundary, effective);
                    from = boundary;
                }
            }
        }
        lastTime = now;
        bool anyExpired = false;
        for (int i = 0; i < grants.Count; i++)
            if (grants[i].ExpiresAt <= now) { anyExpired = true; break; }
        if (anyExpired)
        {
            long beforeCount = 0, afterCount = 0;
            for (int i = 0; i < grants.Count; i++)
            {
                var g = grants[i];
                beforeCount += g.Count;
                if (g.ExpiresAt > now) afterCount += g.Count;
            }
            long lost = Effective(beforeCount) - Effective(afterCount);
            if (lost > 0 && Effective(afterCount) == 0) timesEnded++;
            if (lost > 0) expiredStacks = (int)Math.Clamp((long)expiredStacks + lost, 0, int.MaxValue);
            grants.RemoveAll(g => g.ExpiresAt <= now);
        }
    }
}
